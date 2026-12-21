using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NXOpen;
using NXOpen.CAE;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        // Only accept constant properties with the metric units actually supplied by NX.
        static double MaterialValue(PhysicalMaterial material,string key,string unit,double scale) {
            var wrapper=material.GetPropTable().GetScalarFieldWrapperPropertyValue(key);
            var e=wrapper==null?null:wrapper.GetExpression();
            if(e==null || (e.Units==null?null:e.Units.TypeName)!=unit) throw SimError("Unsupported material property or unit: "+key);
            return InRange(e.Value*scale,key,key=="PoissonsRatio"?-.99:1e-6,key=="PoissonsRatio"?.499:1e7);
        }
        static JObject NativeMaterial(FemPart fem,string name) {
            var mat=fem.MaterialManager.PhysicalMaterials.LoadFromNxmatmllibrary(name);
            if(mat==null || mat.Name!=name) throw SimError("Material not found in NX MatML library");
            const string stress="StressMilliNewtonPerSquareMilliMeter";
            var info=JObject.FromObject(new {name,source="NX MatML",e_mpa=MaterialValue(mat,"YoungsModulus",stress,.001),
                yield_mpa=MaterialValue(mat,"Yield",stress,.001),nu=MaterialValue(mat,"PoissonsRatio",null,1),
                density_kg_m3=MaterialValue(mat,"MassDensity","KilogramPerCubicMilliMeter",1e9)});
            var table=fem.PhysicalPropertyTables.ToArray().Single().PropertyTable;
            table.SetMaterialPropertyValue("material",false,mat);
            bool inherit;PhysicalMaterial read;table.GetMaterialPropertyValue("material",out inherit,out read);
            if(read!=mat || inherit) throw SimError("PSOLID material mismatch");
            return info;
        }
        sealed class NativeLoad {
            internal string descriptor;
            internal int[] supports,driven;
            internal double value,expected;
            internal bool Imposed {get{return descriptor=="UserDefinedDisplacementConstraint";}}
        }
        static NativeLoad LoadCase(FemSnapshot mesh,JObject load) {
            var b=mesh.bounds;var gen=mesh.entity.generation;var kind=Text(load,"kind");
            var spec=new NativeLoad{supports=mesh.nodes.Where(n=>Math.Abs(n.Value.X-b[0])<1e-6).Select(n=>n.Key).ToArray(),
                driven=mesh.nodes.Where(n=>Math.Abs(n.Value.X-b[3])<1e-6).Select(n=>n.Key).ToArray()};
            if(spec.supports.Length<4 || spec.driven.Length<4) throw MeshError("Missing end grids");
            switch(kind) {
                case "force":
                    Fields(load,"kind vertex force_z_n");spec.descriptor="ComponentForce";
                    var tip=TetBoundary(load,"vertex","vertex",mesh,b[3]);
                    spec.driven=spec.driven.Where(n=>Gap3(XYZ(mesh.nodes[n]),tip.world_point)<1e-6).ToArray();
                    if(spec.driven.Length!=1) throw MeshError("Ambiguous force node");
                    spec.expected=spec.value=Number(load["force_z_n"],"force_z_n",-1e7,1e7);break;
                case "displacement":
                    Fields(load,"kind face z_mm");spec.descriptor="UserDefinedDisplacementConstraint";
                    TetBoundary(load,"face","face",mesh,b[3]);spec.expected=spec.value=Number(load["z_mm"],"z_mm",-100,100);break;
                case "pressure":
                    Fields(load,"kind face pressure_z_mpa");spec.descriptor="2D3DFaceNormalPressure";string how;
                    var face=Resolve(Text(load,"face",140),gen,out how);
                    if(how!="native" || face.kind!="face" || face.parent_ref!=mesh.entity.parent_ref || face.normal==null || face.normal[2]<.999999 || Math.Abs(face.world_point[2]-b[5])>1e-6) throw Invalid("pressure on Zmax");
                    spec.value=Number(load["pressure_z_mpa"],"pressure_z_mpa",-1e4,1e4);
                    spec.expected=spec.value*(b[3]-b[0])*(b[4]-b[1]);break;
                case "gravity":
                    Fields(load,"kind acceleration_z_mm_s2");spec.descriptor="componentAcceleration";
                    spec.value=Number(load["acceleration_z_mm_s2"],"acceleration_z_mm_s2",-1e6,1e6);if(spec.value==0) throw Invalid("nonzero gravity");break;
                default:throw Invalid("load kind");
            }
            if(kind!="gravity") InRange(Math.Abs(spec.expected),"resultant or imposed motion",1e-5,1e7);
            if(kind=="pressure") TopPressure(mesh,spec.value);
            return spec;
        }
        static void NativePressure(SimPart sim,SimBCBuilder load,double z,double pressure) {
            Tag[] tags;int count;U.Sf.BodyAskFaces(((FemPart)sim.FemPart).Bodies.ToArray().Single().Tag,out count,out tags);
            var top=tags.Single(t=>{var box=new double[6];U.Sf.FaceAskBoundingBox(t,box);return Math.Abs(box[2]-z)<1e-6 && Math.Abs(box[5]-z)<1e-6;});
            var face=sim.Simulation.Femodel.GetComponent().FindOccurrence((CAEFace)NXOpen.Utilities.NXObjectManager.Get(top));
            if(face==null || count!=6) throw MeshError("Expected unique Zmax FEM occurrence");
            // Positive Nastran pressure points into the element. The MCP argument is signed in +Z.
            var expr=sim.Expressions.CreateSystemExpressionWithUnits(Real(-1000*pressure),sim.UnitCollection.FindObject("StressMilliNewtonPerSquareMilliMeter"));
            load.PropertyTable.SetScalarFieldWrapperPropertyValue("TotalPressure",sim.FieldManager.CreateScalarFieldWrapperWithExpression(expr));
            load.PropertyTable.SetIntegerPropertyValue("CSYSOption",10);load.PropertyTable.SetIntegerPropertyValue("distributionType",5);
            load.TargetSetManager.SetTargetSetMembers(0,new[]{new SetObject(face,CaeSetObjectSubType.None,0)});
        }
        static void NativeCase(SimPart sim,NativeLoad spec,double z) {
            var m=sim.Simulation;
            var sol=m.CreateSolution("NX NASTRAN","Structural","SESTATIC 101 - Single Constraint","SOL",SimSimulation.AxisymAbstractionType.None);
            var step=sol.CreateStep(0,true,"Case");
            using(var nm=((IFEModel)m.Femodel).FenodeLabelMap) {
                var clamp=m.CreateBcBuilderForConstraintDescriptor("fixedConstraint","Clamp");
                try {
                    clamp.TargetSetManager.SetTargetSetMembers(0,spec.supports.Select(n=>new SetObject(nm.GetNode(n),CaeSetObjectSubType.None,0)).ToArray());
                    sol.AddBc(clamp.CommitBc());
                } finally {clamp.Destroy();}
                var load=spec.Imposed?m.CreateBcBuilderForConstraintDescriptor(spec.descriptor,"End"):m.CreateBcBuilderForLoadDescriptor(spec.descriptor,"Load");
                try {
                    if(spec.descriptor=="2D3DFaceNormalPressure") NativePressure(sim,load,z,spec.value);
                    else if(spec.descriptor=="componentAcceleration") {
                        load.TargetSetManager.SetTargetSetMembers(0,new[]{new SetObject(null,CaeSetObjectSubType.Part,0)});
                        foreach(var k in new[]{"Ax","Ay","Az"}) load.PropertyTable.SetScalarWithDataPropertyValue(k,k=="Az"?spec.value:0,sim.UnitCollection.FindObject("MilliMeterPerSquareSecond"));
                    } else {
                        load.TargetSetManager.SetTargetSetMembers(0,spec.driven.Select(n=>new SetObject(nm.GetNode(n),CaeSetObjectSubType.None,0)).ToArray());
                        if(spec.Imposed) {
                            foreach(var k in new[]{"DOF1","DOF2","DOF4","DOF5","DOF6"}) load.PropertyTable.SetTablePropertyWithoutValue(k);
                            load.PropertyTable.SetScalarWithDataPropertyValue("DOF3",spec.value,sim.UnitCollection.FindObject("MilliMeter"));
                        } else foreach(var k in new[]{"Fx","Fy","Fz"}) load.PropertyTable.SetScalarWithDataPropertyValue(k,k=="Fz"?spec.value:0,sim.UnitCollection.FindObject("Newton"));
                    }
                    if(spec.Imposed) sol.AddBc(load.CommitBc());else step.AddBc(load.CommitBc());
                } finally {load.Destroy();}
            }
            var output=sim.ModelingObjectPropertyTables.CreateModelingObjectPropertyTable("Structural Output Requests","NX NASTRAN - Structural","NX NASTRAN","Results",0);
            foreach(var key in new[]{"Displacement","SPC Forces","Stress"}) {
                output.PropertyTable.SetBooleanPropertyValue(key+" - Enable",true);
                output.PropertyTable.SetIntegerPropertyValue(key+" - Medium",0); // PRINT to F06
            }
            sol.PropertyTable.SetNamedPropertyTablePropertyValue("Output Requests",output);
        }
        static void CloseStudy(ref SimPart sim,ref FemPart fem,Part cad) {
            try {
                if(sim!=null) {sim.Close(BasePart.CloseWholeTree.False,BasePart.CloseModified.CloseModified,null);sim=null;}
            } finally {CloseFem(ref fem,cad);}
        }
        static void SaveStudyPart(BasePart part) {
            using(var status=part.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False))
                if(status.NumberUnsavedParts!=0 || status.NumberUnsavedObjects!=0) throw SimError("Native part save incomplete");
        }
        static void NativeInput(Job j,FemSnapshot mesh,string folder,NativeLoad spec,string material,JObject level) {
            var cad=P;FemPart fem=null;SimPart sim=null;PartLoadStatus load;
            string source=Paths.Check(Entry.Output,mesh.leaf,".fem",true),copy=Paths.Check(folder,"mesh.fem",".fem"),path=Paths.Check(folder,"study.sim",".sim");
            File.Copy(source,copy,false);
            if(FileDigest(copy)!=mesh.hash) throw Stale();
            try {
                lastId=null;fem=(FemPart)S.Parts.OpenBaseDisplay(copy,out load);
                using(load) {if(load.NumberUnloadedParts!=0 || !Same(fem.FullPath,copy) || !Same(fem.FullPathForAssociatedCadPart,cad.FullPath)) throw Stale();}
                level["material"]=NativeMaterial(fem,material);
                if(spec.descriptor=="componentAcceleration") {
                    var box=mesh.bounds;spec.expected=spec.value*(double)level["material"]["density_kg_m3"]*1e-12*(box[3]-box[0])*(box[4]-box[1])*(box[5]-box[2]);
                    InRange(Math.Abs(spec.expected),"gravity resultant",1e-5,1e7);
                }
                SaveStudyPart(fem);j.Check();
                var b=S.Parts.FileNew();
                try {
                    b.ApplicationName="CaeSimTemplate";b.UseBlankTemplate=false;b.TemplateFileName="SimNxNastranMetric.sim";
                    b.Units=Part.Units.Millimeters;b.TemplatePresentationName="Simcenter Nastran";b.NewFileName=path;b.MakeDisplayedPart=true;
                    sim=(SimPart)b.Commit();
                } finally {b.Destroy();}
                if(sim!=S.Parts.BaseWork || !Same(sim.FullPath,path)) throw SimError("SIM work part mismatch");
                sim.FinalizeCreation(fem,new string[0]);
                var mark=S.SetUndoMark(Session.MarkVisibility.Visible,"NX MCP native statics");
                try {NativeCase(sim,spec,mesh.bounds[5]);j.Check();SaveStudyPart(sim);}
                catch {if(S.DoesUndoMarkExist(mark,null)) S.UndoToMark(mark,null);throw;}
                CloseStudy(ref sim,ref fem,cad);
                Paths.Check(folder,"study.sim",".sim",true);Paths.Check(folder,"mesh.fem",".fem",true);
                sim=(SimPart)S.Parts.OpenBaseDisplay(path,out load);
                using(load) {if(load.NumberUnloadedParts!=0 || !Same(sim.FullPath,path)) throw SimError("SIM reopen incomplete");}
                fem=(FemPart)sim.FemPart;
                if(!Same(fem.FullPath,copy) || !Same(fem.FullPathForAssociatedCadPart,cad.FullPath)) throw Stale();
                var sol=sim.Simulation.Solutions.ToArray().Single();
                if(sol.Name!="SOL" || sol.StepCount!=1 || !sol.GetBcs().Concat(sol.GetStepByIndex(0).GetBcs()).Select(x=>x.DescriptorName).OrderBy(x=>x)
                    .SequenceEqual(new[]{"fixedConstraint",spec.descriptor}.OrderBy(x=>x))) throw SimError("Reopened SIM boundary conditions changed");
                bool inherit;PhysicalMaterial read;fem.PhysicalPropertyTables.ToArray().Single().PropertyTable.GetMaterialPropertyValue("material",out inherit,out read);
                if(inherit || read==null || read.Name!=material) throw SimError("Reopened PSOLID material changed");
                Paths.Check(folder,"study-sol.dat",".dat");j.Check();
                sol.Solve(SimSolution.SolveOption.WriteSolverInputFile,SimSolution.SetupCheckOption.CheckAndStopAtFirstError);
                level["reopened"]=true;
            } finally {
                if(sim==null) sim=S.Parts.ToArray().OfType<SimPart>().SingleOrDefault(x=>Same(x.FullPath,path));
                if(fem==null) fem=S.Parts.ToArray().OfType<FemPart>().SingleOrDefault(x=>Same(x.FullPath,copy));
                CloseStudy(ref sim,ref fem,cad);
            }
            var dat=Paths.Check(folder,"study-sol.dat",".dat",true);
            var lines=File.ReadAllLines(dat);
            var bulk=lines.SkipWhile(x=>x!="BEGIN BULK").Skip(1).ToArray();
            var fixedRows=bulk.Where(x=>x.StartsWith("SPC ") && CardNumber(x,3)==123456).ToArray();
            if(!lines.Contains("SOL 101") || !bulk.Contains("PARAM    UNITSYS   MN-MM") || !lines.Any(x=>x.StartsWith("STRESS(PRINT,REAL,VONMISES,CENTER)")) ||
                bulk.Count(x=>x.StartsWith("CTETRA "))!=mesh.elements.Count || bulk.Count(x=>x.StartsWith("GRID* "))!=mesh.nodes.Count ||
                !fixedRows.Select(x=>CardNumber(x,2)).OrderBy(x=>x).SequenceEqual(spec.supports.OrderBy(x=>x).Select(x=>(double)x)) ||
                fixedRows.Any(x=>CardNumber(x,4)!=0))
                throw SimError("Unexpected native input units, result requests, mesh or loads");
            var mat=bulk.Single(x=>x.StartsWith("MAT1 "));
            if(Math.Abs(CardNumber(mat,2)/1000/(double)level["material"]["e_mpa"]-1)>.0001 ||
               Math.Abs(CardNumber(mat,4)-(double)level["material"]["nu"])>.00001 ||
               Math.Abs(CardNumber(mat,5)*1e9/(double)level["material"]["density_kg_m3"]-1)>.0001)
                throw SimError("Exported material mismatch");
            level["load_cards"]=CheckNativeLoad(bulk,mesh,spec);
            level["fem"]=copy;level["sim"]=path;level["dat"]=dat;level["input_sha256"]=FileDigest(dat);
        }
        static int CheckNativeLoad(string[] bulk,FemSnapshot mesh,NativeLoad spec) {
            var rows=bulk.Where(x=>x.StartsWith("FORCE ") || x.StartsWith("GRAV ") || x.StartsWith("PLOAD4 ") || (x.StartsWith("SPC ") && CardNumber(x,3)!=123456)).ToArray();
            if(spec.Imposed) {
                if(!rows.All(x=>x.StartsWith("SPC ") && CardNumber(x,3)==3 && Math.Abs(CardNumber(x,4)/spec.value-1)<.0001) ||
                    !rows.Select(x=>CardNumber(x,2)).OrderBy(x=>x).SequenceEqual(spec.driven.Select(n=>(double)n).OrderBy(n=>n))) throw SimError("Exported displacement mismatch");
            } else if(spec.descriptor=="2D3DFaceNormalPressure") {
                Func<int,bool> top=n=>Math.Abs(mesh.nodes[n].Z-mesh.bounds[5])<1e-6;
                var targets=mesh.elements.Where(e=>e.Value.Count(top)==3).ToDictionary(e=>e.Key,e=>e.Value);
                foreach(var row in rows) {
                    if(!row.StartsWith("PLOAD4 ") || Math.Abs(CardNumber(row,3)/(-1000*spec.value)-1)>.0001) throw SimError("Exported pressure mismatch");
                    int id=(int)CardNumber(row,2),on=(int)CardNumber(row,7),opposite=(int)CardNumber(row,8);int[] nodes;
                    if(!targets.TryGetValue(id,out nodes) || !nodes.Contains(on) || !nodes.Contains(opposite) || !top(on) || top(opposite)) throw SimError("PLOAD4 not on Zmax");
                    targets.Remove(id);
                }
                if(targets.Count!=0 || rows.Length==0) throw SimError("Incomplete pressure patch");
            } else {
                var f=rows.Single();bool gravity=spec.descriptor=="componentAcceleration";int i=gravity?2:3;
                if(!f.StartsWith(gravity?"GRAV ":"FORCE ") || (!gravity && CardNumber(f,2)!=spec.driven.Single()) || CardNumber(f,i)!=0 ||
                    CardNumber(f,i+2)!=0 || CardNumber(f,i+3)!=0 || Math.Abs(CardNumber(f,i+1)*CardNumber(f,i+4)/(gravity?1:1000)/spec.value-1)>.0001)
                    throw SimError("Exported force or acceleration mismatch");
            }
            return rows.Length;
        }
        static bool NativeFilesLive(JObject data,string gen) {
            try {
                foreach(var level in data["levels"]) {
                    if(!FemSnapshots.Any(m=>m.entity.@ref==(string)level["mesh_ref"] && m.Live(gen))) return false;
                    var folder=Path.Combine(Entry.Output,(string)level["folder"]);
                    foreach(var prop in ((JObject)level["sha256"]).Properties()) {
                        var leaf=Path.GetFileName((string)level[prop.Name]);var path=Paths.Check(folder,leaf,Path.GetExtension(leaf),true);
                        if(!Same(path,(string)level[prop.Name]) || FileDigest(path)!=(string)prop.Value || S.Parts.ToArray().Any(p=>Same(p.FullPath,path))) return false;
                    }
                }
                return true;
            } catch(IOException) {return false;} catch(UnauthorizedAccessException) {return false;} catch(Fault) {return false;}
        }
        static object SolveNative(Job j) {
            var a=j.Args;Fields(a,"work mesh_refs fixed_face load material_name relative_tolerance undo_history");
            var keys=a["mesh_refs"] as JArray;var load=a["load"] as JObject;var material=Text(a,"material_name");
            if(keys==null || keys.Count<1 || keys.Count>5 || load==null || Text(a,"undo_history")!="allow_reset" ||
                !Regex.IsMatch(material,@"\A[A-Za-z][A-Za-z0-9_ -]{0,63}\z")) throw Invalid("native static study");
            double tol=Number(a["relative_tolerance"],"relative_tolerance",.0001,.2);
            var cad=P;var gen=Generation();var meshes=keys.Select(k=>FemSnapshots.SingleOrDefault(m=>m.entity.@ref==(string)k)).ToArray();
            if(meshes.Any(m=>m==null || !m.Live(gen))) throw Stale();
            if(S.Parts.ToArray().Length!=1 || HasCamSetup()) throw new Fault("CAE_MESH_CONTEXT","Use a dedicated session with only the saved source CAD part");
            ModuleStatus("cae_capabilities",new JObject());
            var first=meshes[0];var clamp=TetBoundary(a,"fixed_face","face",first,first.bounds[0]);
            var sizes=meshes.Select(m=>(double)JObject.FromObject(m.entity.geometric_size)["size_mm"]).ToArray();
            for(int i=1;i<meshes.Length;i++) if(meshes[i].entity.parent_ref!=first.entity.parent_ref || sizes[i]>=sizes[i-1] || meshes[i].elements.Count<=meshes[i-1].elements.Count)
                throw Invalid("same body, strictly finer meshes with increasing element counts");
            var cases=meshes.Select(mesh=>LoadCase(mesh,load)).ToArray();
            string uid=Guid.NewGuid().ToString("N");var levels=new JArray();var changes=new JArray();string folder=null;
            try {
                for(int i=0;i<meshes.Length;i++) {
                    j.Check();var mesh=meshes[i];var leaf="nx"+uid+"_"+i;folder=Paths.Check(Entry.Output,leaf,"");Directory.CreateDirectory(folder);
                    var spec=cases[i];
                    var level=JObject.FromObject(new {folder=leaf,mesh_ref=mesh.entity.@ref,size_mm=sizes[i],elements=mesh.elements.Count,nodes=mesh.nodes.Count,fixed_nodes=spec.supports.Length,
                        displacement_probe=spec.descriptor=="ComponentForce"?"loaded vertex":"Xmax node mean",sample_nodes=spec.driven.Length,bc=spec.descriptor});
                    NativeInput(j,mesh,folder,spec,material,level);
                    if(!mesh.Live(Generation()) || Generation()!=gen) throw Stale();
                    if(i>0 && !JToken.DeepEquals(level["material"],levels[0]["material"])) throw SimError("Material changed during study");
                    var log=Paths.Check(folder,"study-sol.log",".log");var f06=Paths.Check(folder,"study-sol.f06",".f06");
                    RunStatic(j,uid,folder,"study-sol",log);
                    var result=JObject.FromObject(ReadTet(j,f06,mesh,spec.supports,spec.driven,spec.Imposed,spec.expected,.001));
                    if(!(bool)result["force_balanced"] || !((double)result["max_von_mises_mpa"]>0)) throw SimError("Force balance or stress mismatch");
                    level["f06"]=f06;level["log"]=log;level["result"]=result;
                    level["von_mises_to_yield"]=(double)result["max_von_mises_mpa"]/(double)level["material"]["yield_mpa"];
                    var hashes=new JObject();foreach(var key in new[]{"sim","fem","dat","f06"}) hashes[key]=FileDigest((string)level[key]);
                    if((string)hashes["dat"]!=(string)level["input_sha256"]) throw Stale();level.Remove("input_sha256");level["sha256"]=hashes;
                    if(i>0) {
                        var prev=levels[i-1]["result"];
                        double u=RefinementChange((double)prev["load_point_z_mm"],(double)result["load_point_z_mm"]),
                            stress=RefinementChange((double)prev["max_von_mises_mpa"],(double)result["max_von_mises_mpa"]);
                        changes.Add(JObject.FromObject(new {displacement_relative_change=u,peak_stress_relative_change=stress,within_tolerance=u<=tol && stress<=tol}));
                    }
                    levels.Add(level);
                }
                j.Check();var report=Paths.Check(folder,"study.json",".json");
                var data=JObject.FromObject(new {solution_id=uid,request_id=j.Id,work=Work(),generation=gen,body=first.entity.parent_ref,state="solved",solver="Simcenter Nastran SOL 101",input_source="SimPart / FemPart",undo_history="reset",
                    fixed_face=clamp.@ref,load,levels,changes,relative_tolerance=tol,comparison=changes.Count<2?"insufficient_levels":levels.Any(l=>(int)l["result"]["warning_count"]>0)?"review_warnings":changes.Skip(changes.Count-2).All(c=>(bool)c["within_tolerance"])?"last_two_within_tolerance":"refine_or_review",
                    criterion="CTETRA center peak von Mises / NX library yield stress",disclaimer="仅供线弹性静力筛查。点载荷和固定端可能产生应力奇异。相邻网格变化不能证明收敛，材料、载荷及许用值须工程复核，不得用于强度签发。",report});
                if(Generation()!=gen || !NativeFilesLive(data,gen)) throw Stale();
                using(var w=new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false))) w.Write(data.ToString());
                if(SimResults.Count>=64) SimResults.Remove(SimResults.Keys.First());SimResults.Add(uid,data);return data;
            } catch(Exception ex) {
                var fault=ex as Fault ?? SimError(ex.Message);fault.Error["solution_id"]=uid;fault.Error["folder"]=folder;
                fault.Error["completed_levels"]=levels;fault.Error["display_restored"]=S.Parts.BaseWork==cad && S.Parts.Display==cad;
                fault.Error["undo_history"]="may_be_reset";fault.Error["files"]="retained";throw fault;
            }
        }
    }
}
