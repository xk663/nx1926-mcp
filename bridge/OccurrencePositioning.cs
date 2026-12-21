using System;
using System.Collections.Generic;
using System.Linq;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Positioning;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static bool Deep(Component c) {return c.Parent.Tag!=P.ComponentAssembly.RootComponent.Tag;}
        static string OccurrencePath(Component c) {
            var names=new Stack<string>();var root=P.ComponentAssembly.RootComponent;
            while(c!=null && c.Tag!=root.Tag) {
                if(names.Count==64) throw Invalid("assembly depth");
                names.Push(Uri.EscapeDataString(c.JournalIdentifier));c=c.Parent;
            }
            if(c==null || names.Count==0) throw Stale();
            return "/"+string.Join("/",names);
        }
        static Component AssemblyComponent(JObject a,string key) {
            string value=Text(a,key,65536);Component c;
            if(value.StartsWith("/",StringComparison.Ordinal)) {
                c=P.ComponentAssembly.RootComponent;
                foreach(var segment in OccurrenceSegments(value)) {
                    if(c==null || c.IsSuppressed) throw Stale();
                    var hits=c.GetChildren().Where(x=>Uri.EscapeDataString(x.JournalIdentifier)==segment).Take(2).ToArray();
                    if(hits.Length==0) throw Stale();
                    if(hits.Length!=1) throw Ambiguous();
                    c=hits[0];
                }
            } else if(value.StartsWith("NX1.component_occurrence.",StringComparison.Ordinal)) {
                string how;c=Resolve(value,Generation(),out how).native as Component;
            } else c=ComponentByRef(Name(a,key));
            if(c==null || c.IsSuppressed || !(c.Prototype is Part)) throw Stale();
            return c;
        }
        static void LoadBranch(Component node) {
            var root=P.ComponentAssembly.RootComponent;
            var chain=new Stack<Component>();
            for(;node!=null && node.Tag!=root.Tag;node=node.Parent) {
                if(chain.Count==64) throw Invalid("assembly depth");
                chain.Push(node);
            }
            if(node==null) throw Stale();
            foreach(var item in chain) {
                var part=item.Prototype as Part;
                if(item.IsSuppressed || part==null) throw Stale();
                if(part.PartUnits!=BasePart.Units.Millimeters) throw new Fault("UNITS_MISMATCH","Millimeter component required");
                // Partial loading can temporarily make an inherited Fix look absent.
                if(!part.IsFullyLoaded) using(var load=part.LoadFully()) {
                    if(!part.IsFullyLoaded || load.NumberUnloadedParts!=0) throw new Fault("LOAD_FAILED","Incomplete component path");
                }
            }
        }
        static bool RootOverride(Component c) {
            var parent=c.GetPositionOverrideParent();
            return parent!=null && parent.Tag==P.ComponentAssembly.RootComponent.Tag && c.GetPositionOverrideType()==PositionOverrideType.Explicit;
        }
        static bool BranchConstrained(Component c) {
            if(c.GetConstraints().Length!=0) return true;
            if(c.GetChildren().Length==0) return false;
            var path=OccurrencePath(c);
            return Relations().SelectMany(r=>r.GetReferences()).Select(r=>r.GetMovableObject()).OfType<Component>()
                .Any(node=>UnderPath(OccurrencePath(node),path));
        }
        static void PrepareOccurrence(Component c,Session.UndoMarkId mark) {
            if(!Deep(c)) return;
            LoadBranch(c);
            if(RootOverride(c)) return;
            if(c.GetPositionOverrideType()!=PositionOverrideType.None || c.IsFixed || c.GetConstraints().Length!=0)
                throw new Fault("HAS_DEPENDENTS",OccurrencePath(c),"Choose a free instance without inherited constraints or overrides");
            c.EstablishPositionOverride(P.ComponentAssembly.RootComponent);
            if(S.UpdateManager.DoUpdate(mark)!=0 || !RootOverride(c)) throw Stale();
        }
        static Constraint FixOccurrence(Component c,Session.UndoMarkId mark) {
            if(c.IsFixed || c.IsSuppressed) throw Invalid("active floating reference");
            var p=P.ComponentAssembly.Positioner;Constraint fix;
            string key="fix_"+GeometryKey(creatingRequest);
            if(Relations().Any(x=>Same(Attr(x,"AI_CONSTRAINT"),key))) throw new Fault("REF_EXISTS",key);
            p.BeginAssemblyConstraints();
            try {
                fix=p.CreateConstraint(true);fix.ConstraintType=Constraint.Type.Fix;
                fix.CreateConstraintReference(c,c,false,false);
                fix.SetUserAttribute("AI_CONSTRAINT",-1,key,Update.Option.Later);
                fix.SetUserAttribute("AI_KIND",-1,"fix",Update.Option.Later);
                fix.SetUserAttribute("AI_REQUEST",-1,creatingRequest,Update.Option.Later);
            } finally {p.EndAssemblyConstraints();}
            if(S.UpdateManager.DoUpdate(mark)!=0 || !c.IsFixed || BadRelation(fix) || fix.OwningPart!=P ||
               fix.GetReferences().Length!=1 || fix.GetReferences()[0].GetMovableObject().Tag!=c.Tag)
                throw new Fault("CONSTRAINT_CONFLICT","Reference fix failed", "Review existing constraints and the selected occurrence");
            return fix;
        }
        static double[] Pose(Component c) {
            Point3d o;Matrix3x3 m;c.GetPosition(out o,out m);return XYZ(o).Concat(Axes(m)).ToArray();
        }
        sealed class OccurrenceGuard {
            internal Component first,second;
            internal NXObject left,right;
            internal string fixedRef;
            internal bool nested;
            readonly Dictionary<Component,double[]> stationary=new Dictionary<Component,double[]>();
            readonly Part[] originals;
            internal OccurrenceGuard(Component moving,bool isolate=true) {
                if(!isolate) {originals=new Part[0];return;}
                var prefix=moving==null?null:OccurrencePath(moving);
                foreach(var e in Entities("component_occurrence",Generation())) {
                    var c=(Component)e.native;
                    if(!c.IsSuppressed && (prefix==null || !UnderPath(e.occurrence_path,prefix))) stationary.Add(c,Pose(c));
                }
                originals=S.Parts.ToArray().OfType<Part>().Where(p=>p!=P && !p.IsModified).ToArray();
            }
            internal void Verify() {
                if(originals.Any(p=>p.IsModified) || stationary.Any(kv=>Gap3(kv.Value,Pose(kv.Key))>1e-6))
                    throw new Fault("CONSTRAINT_CONFLICT","Unexpected change outside selected branch","Check shared prototypes and other driving constraints");
            }
        }
        static Component Driver(Component selected,Component owner) {
            if(!UnderPath(OccurrencePath(owner),OccurrencePath(selected))) throw Stale();
            LoadBranch(owner);
            // A locally fixed leaf follows its parent. An explicit root override
            // terminates the chain even if its own root-level Fix is active.
            while(Deep(owner) && owner.IsFixed && !RootOverride(owner)) owner=owner.Parent;
            return owner;
        }
        static OccurrenceGuard PreparePair(JObject a,Session.UndoMarkId mark) {
            var first=AssemblyComponent(a,"component_a");var second=AssemblyComponent(a,"component_b");
            if(a["fix_reference"]!=null && a["fix_reference"].Type!=JTokenType.Boolean) throw Invalid("fix_reference");
            bool pin=(bool?)a["fix_reference"]??false;
            string kind=Text(a,"kind");
            var left=OccurrenceGeometry(a,"entity_a");var right=OccurrenceGeometry(a,"entity_b");
            bool nested=Deep(left.OwningComponent) || Deep(right.OwningComponent);
            var x=Driver(first,left.OwningComponent);var y=Driver(second,right.OwningComponent);
            string ax=OccurrencePath(x),by=OccurrencePath(y);
            if(UnderPath(ax,by) || UnderPath(by,ax)) throw Invalid("independent movable branches");
            if(nested) {
                string dir=Text(a,"direction");
                if(!(left is Face && right is Face) || ((Face)left).SolidFaceType!=Face.FaceType.Planar ||
                   ((Face)right).SolidFaceType!=Face.FaceType.Planar || !(kind=="distance" && dir=="opposite" ||
                    kind=="mate" && dir!="same" || kind=="align" && dir!="opposite"))
                    throw new Fault("API_UNVERIFIED","Nested constraint geometry", "Use opposing plane distance, mate or same-direction align");
                if(!pin && (Deep(x) && !RootOverride(x) || Deep(y) && !RootOverride(y) || !x.IsFixed && (Deep(x) || Deep(y))))
                    throw new Fault("API_UNVERIFIED","Floating component path","Set fix_reference=true to anchor the reference and position the selected branch");
            }
            var guard=new OccurrenceGuard(y,pin || (nested && x.IsFixed)){first=x,second=y,left=left,right=right,nested=nested};
            if(pin && !x.IsFixed) {
                PrepareOccurrence(x,mark);guard.fixedRef=Attr(FixOccurrence(x,mark),"AI_CONSTRAINT");
            }
            if(Deep(y)) PrepareOccurrence(y,mark);
            return guard;
        }
        static void MoveOccurrence(Component c,Vector3d delta,Matrix3x3 matrix,double[] axis,double angle,Session.UndoMarkId mark) {
            LoadBranch(c);var guard=new OccurrenceGuard(c);var initial=Pose(c);
            PrepareOccurrence(c,mark);
            var p=P.ComponentAssembly.Positioner;p.BeginMoveComponent();
            try {
                var net=p.EstablishNetwork();
                try {
                    net.MoveObjectsState=true;net.SetMovingGroup(new NXObject[]{c});net.BeginDrag();
                    try {net.DragByTransform(delta,matrix);} finally {net.EndDrag();}
                    net.Solve();net.ApplyToModel();
                } finally {p.ClearNetwork();}
            } finally {p.EndMoveComponent();}
            if(S.UpdateManager.DoUpdate(mark)!=0 || !RootOverride(c)) throw Stale();
            // Independently verify the public right-hand convention with Rodrigues' formula.
            var expected=Enumerable.Range(0,4).SelectMany(i=>
                RotateAssemblyPoint(initial.Skip(3*i).Take(3).ToArray(),axis,angle)).ToArray();
            expected[0]+=delta.X;expected[1]+=delta.Y;expected[2]+=delta.Z;
            if(Gap3(expected,Pose(c))>1e-6) throw new Fault("CONSTRAINT_CONFLICT","Occurrence transform readback failed");
            guard.Verify();
        }
    }
}
