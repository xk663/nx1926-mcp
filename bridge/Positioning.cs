using System;
using System.Linq;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.Positioning;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static bool IsConstraintEdit(string op) {
            return op=="align_component_frames" || op=="add_assembly_constraint" || op=="suppress_assembly_constraint" || op=="delete_assembly_constraint" || op=="solve_assembly";
        }
        static Constraint[] Relations() {
            // Constraints between two deep occurrences can be absent from every direct child.
            return P.ComponentAssembly.Positioner.Constraints.ToArray().OfType<Constraint>().ToArray();
        }
        static string RelationState(Constraint c) {
            if(c.Suppressed) return "suppressed";
            switch(c.GetConstraintStatus()) {
                case Constraint.SolverStatus.Solved:return "solved";
                case Constraint.SolverStatus.OverConstrained:return "over_constrained";
                case Constraint.SolverStatus.UnloadedGeometry:return "invalid_reference";
                case Constraint.SolverStatus.Suppressed:return "suppressed";
                case Constraint.SolverStatus.OutOfDate:case Constraint.SolverStatus.NotSolved:return "not_solved";
                default:return "conflicting";
            }
        }
        static object RelationInfo(Constraint c) {
            return new {@ref=Attr(c,"AI_CONSTRAINT"),type=c.ConstraintType.ToString(),status=RelationState(c),
                native_status=c.GetConstraintStatus().ToString(),direction=c.ConstraintAlignment.ToString(),kind=Attr(c,"AI_KIND"),
                components=c.GetReferences().Select(r=>r.GetMovableObject() as Component).Where(m=>m!=null).Select(ComponentRef).ToArray(),
                occurrence_paths=c.GetReferences().Select(r=>r.GetMovableObject() as Component).Where(m=>m!=null).Select(OccurrencePath).ToArray(),
                value=c.Expression==null?(double?)null:c.Expression.Value,created_by_request=Attr(c,"AI_REQUEST")};
        }
        static bool BadRelation(Constraint c) {var state=RelationState(c);return state!="solved" && state!="suppressed";}
        static object ConstraintReport() {
            var all=Relations();var bad=all.Where(BadRelation).ToArray();
            return new {constraints=all.Select(RelationInfo).ToArray(),conflicts=bad.Select(RelationInfo).ToArray(),
                recommendation=bad.Length>0?"Review missing geometry and conflicting dimensions. No constraints removed.":"Check component degrees of freedom separately"};
        }
        static object Freedom(Component c) {
            var d=c.GetDegreesOfFreedom();var ok=d.Result==DegreesOfFreedomResult.Success;
            return new {component=ComponentRef(c),result=d.Result.ToString(),translation=ok?(int?)d.NumTranslational:null,
                rotation=ok?(int?)d.NumRotational:null,instantaneous_translation=ok?(int?)d.NumInstantaneousTranslational:null,
                instantaneous_rotation=ok?(int?)d.NumInstantaneousRotational:null,status=!ok?"unknown":
                c.GetConstraints().Any(BadRelation)?"conflicting":d.NumTranslational+d.NumRotational==0?"fully_constrained":"under_constrained"};
        }
        static object AssemblyRead(string op,JObject a) {
            if(op=="check_clearance") {
                Fields(a,"work first second");var first=InspectionComponent(a,"first");var second=InspectionComponent(a,"second");
                if(first==second) throw Invalid("distinct components");
                var x=new double[3];var y=new double[3];double gap;
                var left=OccurrenceBody(first);var right=OccurrenceBody(second);
                U.Modl.AskMinimumDist(left.Tag,right.Tag,0,new double[3],0,new double[3],out gap,x,y);
                var raw=new int[1];U.Modl.CheckInterference(left.Tag,1,new[]{right.Tag},raw);
                var lo=Bounds(left);var hi=Bounds(right);
                var spans=Enumerable.Range(0,3).Select(i=>Math.Min(lo[i+3],hi[i+3])-Math.Max(lo[i],hi[i])).ToArray();
                // A separating axis rules out positive volume overlap even when NX reports the touching faces.
                bool external=raw[0]==3 && Math.Abs(gap)<1e-7 && Math.Abs(spans.Min())<1e-7;
                return new {distance_mm=gap,first_point=x,second_point=y,interference=Interference(first,second),
                    uf_interference=raw[0],axis_overlap_mm=spans,external_contact=external,contact_tolerance_mm=1e-7};
            }
            Fields(a,"work");
            if(op=="analyze_constraint_conflicts") return ConstraintReport();
            if(op=="analyze_degrees_of_freedom") return new {components=Children().Where(c=>!c.IsSuppressed).Select(Freedom).ToArray(),solver=ConstraintReport()};
            if(op!="create_bom") throw Invalid("operation");
            var items=Entities("component_occurrence",Generation()).Where(e=>!((Component)e.native).IsSuppressed).ToArray();
            if(items.Any(e=>!(((Component)e.native).Prototype is Part))) throw new Fault("LOAD_FAILED","Incomplete BOM","Fully load all components");
            return new {scope="active leaf occurrences",rows=items.Where(e=>((Component)e.native).GetChildren().Length==0)
                .GroupBy(e=>((Part)((Component)e.native).Prototype).FullPath,StringComparer.OrdinalIgnoreCase)
                .Select(g=>new {prototype=g.Key,quantity=g.Count(),occurrences=g.Select(e=>new {e.@ref,e.occurrence_path,e.legacy_ref}).ToArray()}).ToArray()};
        }
        static object PositionComponent(string op,JObject a,Session.UndoMarkId mark) {
            var id=Text(a,"ref",65536);var c=op=="replace_component"?ComponentByRef(Name(a,"ref")):AssemblyComponent(a,"ref");
            if(Deep(c)) LoadBranch(c);
            if(c.IsFixed || c.IsSuppressed || BranchConstrained(c)) throw new Fault("HAS_DEPENDENTS",id,"Select an active unconstrained branch");
            if(op=="replace_component") {
                Fields(a,"work ref filename expected_checkpoint");var path=FilePath(a,"filename",".prt",true);
                if(Same(path,P.FullPath) || Same(path,((Part)c.Prototype).FullPath)) throw Invalid("replacement part");
                var b=P.AssemblyManager.CreateReplaceComponentBuilder();
                try {
                    b.ComponentsToReplace.Add(c);b.ReplaceAllOccurrences=false;b.MaintainRelationships=true;
                    b.ComponentNameType=ReplaceComponentBuilder.ComponentNameOption.Maintain;b.ReplacementPart=path;
                    using(var status=b.RegisterReplacePartLoadStatus()) {
                        b.Commit();if(status.NumberUnloadedParts!=0) throw new Fault("LOAD_FAILED",id);
                    }
                } finally {b.Destroy();}
                c=ComponentByRef(id);var part=c.Prototype as Part;
                if(part==null || part.PartUnits!=BasePart.Units.Millimeters || !Same(part.FullPath,path)) throw Invalid("replacement prototype");
            } else {
                Fields(a,"work ref translation axis angle_deg expected_checkpoint");var v=Vector(a["translation"],"translation",3);
                var axis=Vector(a["axis"],"axis",3);var angle=Number(a["angle_deg"],"angle_deg",-360,360);
                if(Math.Abs(axis.Sum(x=>x*x)-1)>1e-8) throw Invalid("unit rotation axis");
                // MoveComponent and Network.DragByTransform expect transposed matrices.
                var r=new double[9];U.Mtx3.RotateAboutAxis(axis,(Deep(c)?angle:-angle)*Math.PI/180,r);
                var m=new Matrix3x3{Xx=r[0],Xy=r[1],Xz=r[2],Yx=r[3],Yy=r[4],Yz=r[5],Zx=r[6],Zy=r[7],Zz=r[8]};
                var delta=new Vector3d(v[0],v[1],v[2]);
                if(Deep(c)) MoveOccurrence(c,delta,m,axis,angle*Math.PI/180,mark);
                else P.ComponentAssembly.MoveComponent(c,delta,m);
            }
            Point3d pos;Matrix3x3 axes;c.GetPosition(out pos,out axes);
            return new {component=ComponentInfo(c),axes=Axes(axes),prototype=((Part)c.Prototype).FullPath,occurrence_path=OccurrencePath(c)};
        }
        // Count fixed links from the geometry owner to its driving instance.
        static int FixedLeafDepth(Component root,Component leaf) {
            int depth=0;bool rigid=true;
            for(var node=leaf;node!=null && depth<=64;node=node.Parent,depth++) {
                if(node.IsSuppressed) throw Stale();
                if(node.Tag==root.Tag) {
                    if(!rigid) throw new Fault("CONSTRAINT_CONFLICT","The constrained geometry no longer follows its driver");
                    return depth;
                }
                if(node.Parent==null) break;
                rigid=rigid && node.IsFixed && !RootOverride(node);
            }
            throw Stale();
        }
        static NXObject OccurrenceGeometry(JObject a,string key) {
            string how;var e=Resolve(Text(a,key,140),Generation(),out how);
            if(!e.kind.StartsWith("occurrence_",StringComparison.Ordinal) || e.native.OwningComponent==null) throw Stale();
            return e.native;
        }
        static NXObject OccGeometry(Component c,JObject a,string key) {
            var geometry=OccurrenceGeometry(a,key);
            if(geometry.OwningComponent.Tag!=c.Tag) throw Stale();
            return geometry;
        }
        static Constraint CreateRelation(ComponentPositioner p,JObject a,OccurrenceGuard pair=null) {
            Fields(a,"work ref component_a component_b entity_a entity_b kind offset_mm angle_deg direction reference_coordinate_system expected_checkpoint fix_reference");
            string id=Name(a,"ref"),kind=Text(a,"kind"),direction=Text(a,"direction");
            if(Relations().Any(c=>Same(Attr(c,"AI_CONSTRAINT"),id))) throw new Fault("REF_EXISTS",id);
            var first=pair==null?ComponentByRef(Name(a,"component_a")):pair.first;
            var second=pair==null?ComponentByRef(Name(a,"component_b")):pair.second;
            if(first==second || first.IsSuppressed || second.IsSuppressed || Text(a,"reference_coordinate_system")!="assembly") throw Invalid("assembly pair");
            if(kind!="concentric" && new[]{"entity_a","entity_b"}.Any(k=>Text(a,k,140).StartsWith("NX1.occurrence_hole.",StringComparison.Ordinal)))
                throw Invalid("occurrence hole for concentric constraint only");
            var left=pair==null?OccGeometry(first,a,"entity_a"):pair.left;
            var right=pair==null?OccGeometry(second,a,"entity_b"):pair.right;
            bool nested=pair!=null && pair.nested;
            var f=left as Face;var g=right as Face;
            var distance=Number(a["offset_mm"],"offset_mm",0,10000);var angle=Number(a["angle_deg"],"angle_deg",0,180);
            if((kind!="distance" && distance!=0) || (kind!="angle" && angle!=0)) throw Invalid("unused offset or angle");
            bool axes=kind=="concentric";
            if(left is Edge && right is Edge) {
                if(kind!="parallel") throw Invalid("parallel straight edges");
            } else if(left is DatumPlane && right is DatumPlane) {
                if(kind!="align" && kind!="distance") throw Invalid("datum alignment or distance");
            } else if(left is DatumAxis && right is DatumAxis) {
                if(!axes) throw Invalid("coaxial datum axes");
                axes=false; // The datum is already an axis, no cylinder extraction.
            } else {
                if(f==null || g==null) throw Invalid("two compatible occurrence objects");
                bool plane=f.SolidFaceType==Face.FaceType.Planar && g.SolidFaceType==Face.FaceType.Planar;
                bool tangent=(f.SolidFaceType==Face.FaceType.Planar && g.SolidFaceType==Face.FaceType.Cylindrical) ||
                             (g.SolidFaceType==Face.FaceType.Planar && f.SolidFaceType==Face.FaceType.Cylindrical);
                if(kind=="tangent") {
                    if(!tangent || direction!="opposite") throw Invalid("one cylinder, one plane and opposite normals");
                } else if(axes?(f.SolidFaceType!=Face.FaceType.Cylindrical || g.SolidFaceType!=Face.FaceType.Cylindrical):!plane) throw Invalid("cylinders for concentric or planes for planar constraints");
            }
            Constraint.Type type;
            switch(kind) {
                case "mate":case "align":case "coincident":case "concentric":case "tangent":type=Constraint.Type.Touch;break;
                case "distance":type=Constraint.Type.Distance;break;
                case "parallel":type=Constraint.Type.Parallel;break;
                case "perpendicular":type=Constraint.Type.Perpendicular;break;
                case "angle":type=Constraint.Type.Angle;break;
                default:throw Invalid("constraint kind");
            }
            if(direction!="same" && direction!="opposite" && direction!="infer") throw Invalid("direction");
            if((kind=="mate" && direction=="same") || (kind=="align" && direction=="opposite")) throw Invalid("direction conflicts with kind");
            var relation=p.CreateConstraint(true);relation.ConstraintType=type;
            relation.ConstraintAlignment=kind=="mate" || direction=="opposite"?Constraint.Alignment.ContraAlign:
                kind=="align" || direction=="same"?Constraint.Alignment.CoAlign:Constraint.Alignment.InferAlign;
            relation.CreateConstraintReference(first,left,axes,false);relation.CreateConstraintReference(second,right,axes,false);
            if(kind=="tangent") {
                relation.SetAlignmentHint(Constraint.Alignment.ContraAlign);
                relation.ConstraintAlignment=Constraint.Alignment.ContraAlign;
            }
            if(kind=="distance" || kind=="angle") relation.SetExpression(Dim(kind=="distance"?distance:angle));
            relation.SetUserAttribute("AI_CONSTRAINT",-1,id,Update.Option.Later);
            relation.SetUserAttribute("AI_KIND",-1,kind,Update.Option.Later);
            if(nested) relation.SetUserAttribute("AI_NESTED",-1,kind=="align"?"same_planes":"opposite_planes",Update.Option.Later);
            relation.SetUserAttribute("AI_REQUEST",-1,creatingRequest,Update.Option.Later);
            return relation;
        }
        static DatumPlane[] FramePlanes(Component component,JToken input) {
            var refs=input as JArray;
            if(refs==null || refs.Count!=3) throw Invalid("three datum plane references in X,Y,Z order");
            var planes=refs.Select(r=>OccGeometry(component,new JObject{{"plane",r}},"plane") as DatumPlane).ToArray();
            if(planes.Any(plane=>plane==null)) throw Invalid("occurrence datum planes");
            var axes=planes.Select(plane=>XYZ(plane.Normal)).ToArray();
            if(Math.Abs(Dot3(axes[0],axes[1]))>1e-8 || Gap3(Cross3(axes[0],axes[1]),axes[2])>1e-8)
                throw Invalid("right-handed orthogonal datum plane normals");
            return planes;
        }
        static void AlignFrames(ComponentPositioner p,Network network,JObject a) {
            Fields(a,"work expected_checkpoint ref component_a component_b planes_a planes_b");
            var id=Name(a,"ref");var first=ComponentByRef(Name(a,"component_a"));var second=ComponentByRef(Name(a,"component_b"));
            if(id.Length>38 || first==second || first.IsSuppressed || second.IsSuppressed) throw Invalid("frame id and active component pair");
            FramePlanes(first,a["planes_a"]);FramePlanes(second,a["planes_b"]);
            for(int i=0;i<3;i++) {
                var pair=new JObject{{"ref",id+"_"+"xyz"[i]},{"component_a",ComponentRef(first)},{"component_b",ComponentRef(second)},
                    {"entity_a",a["planes_a"][i]},{"entity_b",a["planes_b"][i]},{"reference_coordinate_system","assembly"},
                    {"direction","same"},{"offset_mm",0},{"angle_deg",0},{"kind","align"}};
                network.AddConstraint(CreateRelation(p,pair));
            }
        }
        static object VerifyFrameAlignment(Constraint[] all,string id) {
            var measurements=new JArray();
            foreach(var axis in "xyz") {
                var key=id+"_"+axis;
                var hits=all.Where(c=>Same(Attr(c,"AI_CONSTRAINT"),key)).ToArray();
                if(hits.Length!=1 || hits[0].Suppressed || Attr(hits[0],"AI_REQUEST")!=creatingRequest) throw Invalid("frame constraint readback");
                var planes=hits[0].GetReferences().Select(r=>r.GetGeometry() as DatumPlane).ToArray();
                if(planes.Length!=2 || planes.Any(d=>d==null || !d.IsOccurrence)) throw Stale();
                var n=XYZ(planes[0].Normal);var error=Gap3(n,XYZ(planes[1].Normal));
                var distance=Math.Abs(Dot3(n,XYZ(planes[0].Origin).Zip(XYZ(planes[1].Origin),(x,y)=>x-y).ToArray()));
                if(distance>1e-5 || error>1e-7) throw new Fault("CONSTRAINT_CONFLICT","Frame alignment residual too large","Inspect datum directions and existing constraints");
                measurements.Add(new JObject{{"ref",key},{"gap_mm",distance},{"normal_error",error}});
            }
            var result=JObject.FromObject(ConstraintReport());result["alignment"]=measurements;return result;
        }
        static object SolveAssembly(string op,JObject a,Session.UndoMarkId mark) {
            if(op=="solve_assembly") Fields(a,"work expected_checkpoint");
            if(op=="delete_assembly_constraint" || op=="suppress_assembly_constraint") {
                bool remove=op=="delete_assembly_constraint";
                Fields(a,remove?"work ref expected_checkpoint":"work ref suppressed expected_checkpoint");var id=Name(a,"ref");
                var matches=Relations().Where(c=>Same(Attr(c,"AI_CONSTRAINT"),id)).ToArray();
                if(matches.Length!=1) throw Stale();
                if(remove) {
                    if(S.UpdateManager.AddToDeleteList(matches[0])!=0) throw Invalid("delete constraint");
                    return null;
                }
                if(a["suppressed"]==null || a["suppressed"].Type!=JTokenType.Boolean) throw Invalid("suppressed");
                matches[0].Suppressed=(bool)a["suppressed"];
            }
            var pair=op=="add_assembly_constraint"?PreparePair(a,mark):null;
            var p=P.ComponentAssembly.Positioner;p.BeginAssemblyConstraints();
            try {
                var network=p.EstablishNetwork();
                try {
                    network.MoveObjectsState=true;
                    if(op=="align_component_frames") AlignFrames(p,network,a);
                    if(op=="add_assembly_constraint") network.AddConstraint(CreateRelation(p,a,pair));
                    network.Solve();network.ApplyToModel();
                } finally {p.ClearNetwork();}
            } finally {p.EndAssemblyConstraints();}
            return pair;
        }
        static object VerifyNestedDistance(Constraint relation) {
            var refs=relation.GetReferences();var origins=new double[2][];var normals=new double[2][];
            var depths=new int[2];
            bool distance=Attr(relation,"AI_KIND")=="distance";
            bool same=Attr(relation,"AI_NESTED")=="same_planes";
            if(refs.Length!=2 || (distance && relation.Expression==null)) throw Stale();
            var paths=new string[2];var drivers=new string[2];
            for(int i=0;i<2;i++) {
                var parent=refs[i].GetMovableObject() as Component;var face=refs[i].GetGeometry() as Face;
                if(parent==null || face==null || !face.IsOccurrence || face.SolidFaceType!=Face.FaceType.Planar) throw Stale();
                var owner=face.OwningComponent;
                if(owner==null) throw Stale();
                LoadBranch(owner);
                if(Deep(parent) && !RootOverride(parent)) throw Stale();
                paths[i]=OccurrencePath(owner);drivers[i]=OccurrencePath(parent);
                depths[i]=FixedLeafDepth(parent,owner);
                int type,sense;double r,minor;origins[i]=new double[3];normals[i]=new double[3];
                U.Modl.AskFaceData(face.Tag,out type,origins[i],normals[i],new double[6],out r,out minor,out sense);
                if(type!=22) throw Stale();
            }
            var error=Gap3(normals[0],normals[1].Select(v=>same?v:-v).ToArray());
            var gap=Math.Abs(Dot3(normals[0],origins[1].Zip(origins[0],(x,y)=>x-y).ToArray()));
            var expected=distance?relation.Expression.Value:0;
            if(!(error<=1e-7 && Math.Abs(gap-expected)<=1e-5))
                throw new Fault("CONSTRAINT_CONFLICT","Nested plane distance or normals disagree with the constraint","Check fixed leaf positions, orientation and offset");
            return new {@ref=Attr(relation,"AI_CONSTRAINT"),plane_distance_mm=gap,expected_mm=expected,normal_error=error,fixed_depths=depths,occurrence_paths=paths,driver_paths=drivers};
        }
        static object VerifyConstraints(string op,JObject a,OccurrenceGuard pair) {
            var all=Relations();var bad=all.Where(BadRelation).ToArray();
            if(bad.Length>0) {
                var fault=new Fault("CONSTRAINT_CONFLICT",string.Join(",",bad.Select(c=>c.GetConstraintStatus().ToString())),"Inspect references, alignment, fixed components and existing distances");
                fault.Error["conflicts"]=JArray.FromObject(bad.Select(RelationInfo));throw fault;
            }
            if(op!="solve_assembly" && op!="align_component_frames") {
                var hit=all.Where(c=>Same(Attr(c,"AI_CONSTRAINT"),Name(a,"ref"))).ToArray();
                if(hit.Length!=(op=="delete_assembly_constraint"?0:1) || (hit.Length==1 && hit[0].Suppressed!=((bool?)a["suppressed"]??false))) throw Invalid("constraint readback");
            }
            foreach(var relation in all.Where(c=>!c.Suppressed && Attr(c,"AI_KIND")=="tangent")) {
                var components=relation.GetReferences().Select(r=>r.GetMovableObject() as Component).ToArray();
                if(components.Length!=2 || components.Any(x=>x==null)) throw Stale();
                var contactPair=new JObject{{"first",ComponentRef(components[0])},{"second",ComponentRef(components[1])}};
                var contact=JObject.FromObject(AssemblyRead("check_clearance",contactPair));
                if(!(bool)contact["external_contact"]) {
                    var failure=new Fault("CONSTRAINT_CONFLICT","Tangency failed external contact check","Review contact side, finite faces and assembly interference");
                    failure.Error["contact"]=contact;failure.Error["relation"]=JObject.FromObject(RelationInfo(relation));
                    failure.Error["positions"]=JArray.FromObject(components.Select(ComponentInfo));throw failure;
                }
            }
            if(pair!=null) {
                pair.Verify();
                if((bool?)a["fix_reference"]==true && !pair.first.IsFixed) throw Stale();
                var added=all.Single(c=>Same(Attr(c,"AI_CONSTRAINT"),Name(a,"ref")));
                if(Attr(added,"AI_REQUEST")!=creatingRequest) throw Stale();
                if(pair.nested) {
                    var refs=added.GetReferences();
                    if(refs.Length!=2 || refs[0].GetMovableObject().Tag!=pair.first.Tag || refs[1].GetMovableObject().Tag!=pair.second.Tag ||
                       refs[0].GetGeometry().Tag!=pair.left.Tag || refs[1].GetGeometry().Tag!=pair.right.Tag) throw Stale();
                }
            }
            var nested=all.Where(c=>!c.Suppressed && Attr(c,"AI_NESTED")!=null).Select(VerifyNestedDistance).ToArray();
            var result=op=="align_component_frames"?VerifyFrameAlignment(all,Name(a,"ref")):ConstraintReport();
            if(nested.Length==0 && (pair==null || (bool?)a["fix_reference"]!=true)) return result;
            var report=JObject.FromObject(result);report["nested_distances"]=JArray.FromObject(nested);
            if(pair!=null && (bool?)a["fix_reference"]==true) report["reference_fix"]=JObject.FromObject(new {
                created=pair.fixedRef!=null,@ref=pair.fixedRef,occurrence_path=OccurrencePath(pair.first),is_fixed=pair.first.IsFixed});
            return report;
        }
    }
}
