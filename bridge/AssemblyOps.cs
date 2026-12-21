using System.Linq;
using NXOpen;
using NXOpen.Assemblies;
using NXOpen.GeometricAnalysis;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static Component[] Children() {
            var root=P.ComponentAssembly.RootComponent;
            return root==null ? new Component[0] : root.GetChildren();
        }
        static string ComponentRef(Component c) {
            return c.HasInstanceUserAttribute("AI_REF",NXObject.AttributeType.String,-1)
                ? c.GetInstanceStringUserAttribute("AI_REF",-1) : null;
        }
        static Component ComponentByRef(string id,bool optional=false) {
            var hits=Children().Where(c=>Same(ComponentRef(c),id)).ToArray();
            if(hits.Length>1 || (!optional && hits.Length!=1)) throw new Fault("COMPONENT_NOT_UNIQUE",id,"Read list_components for unique direct children");
            return hits.FirstOrDefault();
        }
        static object ComponentInfo(Component child) {
            Point3d origin; Matrix3x3 orientation;
            child.GetPosition(out origin,out orientation);
            return new { @ref=ComponentRef(child),name=child.DisplayName,position=new[]{origin.X,origin.Y,origin.Z},
                is_fixed=child.IsFixed,suppressed=child.IsSuppressed,constraints=child.GetConstraints().Select(c=>new {type=c.ConstraintType.ToString(),status=c.GetConstraintStatus().ToString()}).ToArray()};
        }
        static object AssemblyEdit(string op,JObject a,Session.UndoMarkId mark) {
            if(IsConstraintEdit(op)) return SolveAssembly(op,a,mark);
            if(op=="transform_component" || op=="replace_component") return PositionComponent(op,a,mark);
            if(op=="add_constraint") {
                Fields(a,"work ref kind expected_checkpoint");
                var target=AssemblyComponent(a,"ref");
                if(Text(a,"kind")!="fix" || target.IsFixed) throw Invalid("fix constraint");
                var guard=Deep(target)?new OccurrenceGuard(null):null;
                PrepareOccurrence(target,mark);
                var fix=FixOccurrence(target,mark);
                if(guard!=null) guard.Verify();
                return new {component=ComponentRef(target),kind="fix",occurrence_path=OccurrencePath(target),constraint_ref=Attr(fix,"AI_CONSTRAINT")};
            }
            var assembly=P.ComponentAssembly;
            var id=Name(a,"ref");
            var child=ComponentByRef(id,true);
            if(op=="add_component") {
                if(child!=null || Find(id,true)!=null) throw new Fault("REF_EXISTS",id);
                string path=FilePath(a,"filename",".prt",true);
                if(Same(path,P.FullPath)) throw Invalid("recursive component");
                var basis=new Matrix3x3{Xx=1,Yy=1,Zz=1};
                PartLoadStatus st;
                child=assembly.AddComponent(path,"Entire Part",id,PointAt(a["origin"]),basis,-1,out st);
                using(st) {
                    if(child==null || st.NumberUnloadedParts>0) throw new Fault("LOAD_FAILED","Component load incomplete");
                }
                var prototype=child.Prototype as Part;
                if(prototype==null || prototype.PartUnits!=BasePart.Units.Millimeters) throw new Fault("UNITS_MISMATCH","Millimeter components only");
                child.SetInstanceUserAttribute("AI_REF",-1,id,Update.Option.Now);
                child.SetInstanceUserAttribute("AI_REQUEST",-1,creatingRequest,Update.Option.Now);
                return ComponentInfo(child);
            }
            if(child==null) throw new Fault("COMPONENT_NOT_FOUND",id,"Read list_components");
            if(op=="remove_component") {
                if(BranchConstrained(child)) throw new Fault("HAS_DEPENDENTS","Component branch has constraints");
                assembly.RemoveComponent(child);
                return new {removed=id};
            }
            throw Invalid("assembly operation");
        }
        static Body OccurrenceBody(Component c) {
            var part=c.Prototype as Part;
            if(part==null || c.IsSuppressed) throw Invalid("active component");
            var solids=DesignBodies(part).Where(b=>b.IsSolidBody).ToArray();
            if(solids.Length!=1) throw Invalid("single solid component");
            var occ=c.FindOccurrence(solids[0]) as Body;
            if(occ==null) throw Invalid("loaded occurrence");
            return occ;
        }
        static Component InspectionComponent(JObject a,string key) {
            var c=AssemblyComponent(a,key);
            if(c.GetChildren().Length!=0) throw Invalid("single solid leaf occurrence");
            return c;
        }
        static object Interference(JObject a) {
            Fields(a,"work first second");
            return Interference(InspectionComponent(a,"first"),InspectionComponent(a,"second"));
        }
        static object Interference(Component c1,Component c2) {
            if(c1==c2) throw Invalid("distinct components");
            var check=P.AnalysisManager.CreateSimpleInterferenceObject();
            try {
                check.InterferenceType=SimpleInterference.InterferenceMethod.InterferingFaces;
                check.FirstBody.Value=OccurrenceBody(c1);check.SecondBody.Value=OccurrenceBody(c2);
                var result=check.PerformCheck();
                if(result==SimpleInterference.Result.CanNotPerformCheck) throw new Fault("CHECK_FAILED","Interference unavailable");
                return new {result=result.ToString(),overlap=result==SimpleInterference.Result.InterferenceExists};
            } finally {check.Destroy();}
        }
    }
}
