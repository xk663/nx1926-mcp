using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        // NX Nastran 1926 warns (4699) and can round free-field reals longer than 8 characters.
        static void LargeCard(StreamWriter w,string card,params object[] fields) {
            for(int offset=0;offset<fields.Length || offset%8!=0;offset+=4) {
                w.Write((offset==0?card+"*":"*").PadRight(8));
                for(int k=offset;k<offset+4;k++) {
                    string field=k>=fields.Length?"":fields[k] is double?Real((double)fields[k]):fields[k].ToString();
                    if(field.Length>16) throw Invalid("Nastran large field");
                    w.Write(field.PadLeft(16));
                }
                w.WriteLine(offset+4<fields.Length || offset%8==0?"*":"");
            }
        }
        static Entity TetBoundary(JObject args,string key,string kind,FemSnapshot mesh,double x) {
            string match;var item=Resolve(Text(args,key,140),mesh.entity.generation,out match);
            if(match!="native" || item.kind!=kind || item.parent_ref!=mesh.entity.parent_ref || item.world_point==null ||
                Math.Abs(item.world_point[0]-x)>1e-6 || (kind=="face" && (item.normal==null || Math.Abs(item.normal[0])<.999999)))
                throw Invalid(key+" on specified X end of current meshed body");
            return item;
        }
        // Consistent nodal forces for a constant traction on a linear triangle.
        static Dictionary<int,double> TopPressure(FemSnapshot mesh,double pressure) {
            var b=mesh.bounds;var loads=new Dictionary<int,double>();
            double area=0;
            foreach(var element in mesh.elements.Values) {
                var face=element.Where(id=>Math.Abs(mesh.nodes[id].Z-b[5])<1e-6).ToArray();
                if(face.Length!=3) continue;
                var p=mesh.nodes[face[0]];var q=mesh.nodes[face[1]];var r=mesh.nodes[face[2]];
                double a=Math.Abs((p.X-q.X)*(p.Y-r.Y)-(p.Y-q.Y)*(p.X-r.X))/2;
                if(!(a>0)) throw MeshError("Degenerate top triangle");
                area+=a;
                foreach(int id in face) {
                    double previous;loads.TryGetValue(id,out previous);loads[id]=previous+pressure*a/3;
                }
            }
            double expected=(b[3]-b[0])*(b[4]-b[1]);
            if(Math.Abs(area-expected)>expected*1e-7 || loads.Count<4 ||
                Math.Abs(loads.Sum(x=>x.Value*(mesh.nodes[x.Key].X-b[0]))/(pressure*expected)-(b[3]-b[0])/2)>1e-6 ||
                Math.Abs(loads.Sum(x=>x.Value*(mesh.nodes[x.Key].Y-b[1]))/(pressure*expected)-(b[4]-b[1])/2)>1e-6)
                throw MeshError("Pressure face area or center of pressure mismatch");
            return loads;
        }
        static object SolveTet(Job j) {
            var a=j.Args;Fields(a,"work ref fixed_face material load");ModuleStatus("cae_capabilities",new JObject());
            var gen=Generation();var meshRef=Text(a,"ref",140);var mesh=FemSnapshots.SingleOrDefault(r=>r.entity.@ref==meshRef);
            if(mesh==null || !mesh.Live(gen)) throw Stale();
            var bb=mesh.bounds;double modulus,nu,rho,alpha;
            var material=StaticMaterial(a,out modulus,out nu,out rho,out alpha);
            var clamp=TetBoundary(a,"fixed_face","face",mesh,bb[0]);
            var load=a["load"] as JObject;if(load==null) throw Invalid("load");
            var kind=Text(load,"kind");bool imposed=kind=="displacement",gravity=kind=="gravity",pressure=kind=="pressure";
            Entity end=null;double value,acceleration=0;Dictionary<int,double> loads=null;
            string boundary;
            if(pressure) {
                Fields(load,"kind face pressure_z_mpa");string how;
                var face=Resolve(Text(load,"face",140),gen,out how);
                if(how!="native" || face.kind!="face" || face.parent_ref!=mesh.entity.parent_ref || face.normal==null ||
                    face.normal[2]<.999999 || Math.Abs(face.world_point[2]-bb[5])>1e-6) throw Invalid("pressure requires the meshed Zmax plane");
                double p=Number(load["pressure_z_mpa"],"pressure_z_mpa",-1e4,1e4);
                value=p*(bb[3]-bb[0])*(bb[4]-bb[1]);
                if(Math.Abs(value)<1e-5 || Math.Abs(value)>1e7) throw Invalid("pressure resultant");
                loads=TopPressure(mesh,p);boundary="Zmax signed Z pressure, consistent linear triangle nodal forces";
            } else if(gravity) {
                Fields(load,"kind acceleration_z_mm_s2");
                acceleration=Number(load["acceleration_z_mm_s2"],"acceleration_z_mm_s2",-1e6,1e6);
                value=acceleration*rho*1e-12*(bb[3]-bb[0])*(bb[4]-bb[1])*(bb[5]-bb[2]);
                boundary="GRAV uniform Z acceleration on CTETRA mass";
            } else {
                if(!imposed && kind!="force") throw Invalid("load.kind");
                Fields(load,imposed?"kind face z_mm":"kind vertex force_z_n");
                value=imposed?Number(load["z_mm"],"z_mm",-100,100):Number(load["force_z_n"],"force_z_n",-1e7,1e7);
                end=TetBoundary(load,imposed?"face":"vertex",imposed?"face":"vertex",mesh,bb[3]);
                boundary=imposed?"Xmax face Z displacement":"Xmax vertex Z force";
            }
            if(Math.Abs(value)<1e-5 || Math.Abs(value)>1e7) throw Invalid("absolute resultant 1e-5 to 1e7 N or imposed displacement >= 1e-5 mm");
            var fixedIds=mesh.nodes.Where(n=>Math.Abs(n.Value.X-bb[0])<1e-6).Select(n=>n.Key).ToArray();
            var driven=mesh.nodes.Where(n=>Math.Abs(n.Value.X-bb[3])<1e-6 && (kind!="force" ||
                (Math.Abs(n.Value.Y-end.world_point[1])<1e-6 && Math.Abs(n.Value.Z-end.world_point[2])<1e-6))).Select(n=>n.Key).ToArray();
            if(fixedIds.Length<4 || (kind=="force"?driven.Length!=1:driven.Length<4) || driven.Intersect(fixedIds).Any()) throw MeshError("Ambiguous or missing boundary grids");
            string uid=Guid.NewGuid().ToString("N"),stem="nx"+uid;
            var folder=Paths.Check(Entry.Output,stem,"");Directory.CreateDirectory(folder);
            var dat=Paths.Check(folder,stem+".dat",".dat");var f06=Paths.Check(folder,stem+".f06",".f06");
            var log=Paths.Check(folder,stem+".log",".log");var report=Paths.Check(folder,stem+".json",".json");
            try {
                using(var w=new StreamWriter(new FileStream(dat,FileMode.CreateNew,FileAccess.Write),Encoding.ASCII)) {
                    w.WriteLine("SOL 101\nCEND\nTITLE = NX MCP TET\nSUBCASE 1");if(!imposed) w.WriteLine(" LOAD=1");
                    w.WriteLine(" SPC=2\n DISPLACEMENT(PRINT)=ALL\n SPCFORCES(PRINT)=ALL\n STRESS(PRINT,VONMISES)=ALL\nBEGIN BULK\nPARAM,POST,-1");
                    foreach(var n in mesh.nodes.OrderBy(k=>k.Key)) LargeCard(w,"GRID",n.Key,"",n.Value.X,n.Value.Y,n.Value.Z);
                    foreach(var e in mesh.elements.OrderBy(k=>k.Key)) w.WriteLine("CTETRA,"+e.Key+",1,"+string.Join(",",e.Value));
                    w.WriteLine("PSOLID,1,1");LargeCard(w,"MAT1",1,modulus,"",nu,rho*1e-12,alpha);
                    foreach(int id in fixedIds) w.WriteLine("SPC1,2,123,"+id);
                    if(imposed) foreach(int id in driven) LargeCard(w,"SPC",2,id,3,value);
                    else if(gravity) LargeCard(w,"GRAV",1,0,Math.Abs(acceleration),0.0,0.0,acceleration<0?-1.0:1.0);
                    else if(pressure) foreach(var pair in loads.OrderBy(x=>x.Key)) LargeCard(w,"FORCE",1,pair.Key,0,Math.Abs(pair.Value),0.0,0.0,pair.Value<0?-1.0:1.0);
                    else LargeCard(w,"FORCE",1,driven[0],0,Math.Abs(value),0.0,0.0,value<0?-1.0:1.0);
                    w.WriteLine("ENDDATA");
                }
                RunStatic(j,uid,folder,stem,log);
                var result=ReadTet(j,f06,mesh,fixedIds,driven,imposed,value);j.Check();
                if(!mesh.Live(Generation())) throw Stale();
                var data=JObject.FromObject(new {solution_id=uid,request_id=j.Id,work=Work(),generation=gen,body=mesh.entity.parent_ref,mesh_ref=meshRef,
                    state="solved",solver="Simcenter Nastran SOL 101",material,mesh=mesh.entity.geometric_size,load,fixed_face=clamp.@ref,
                    boundary="Xmin XYZ translations fixed. "+boundary,fixed_nodes=fixedIds.Length,loaded_nodes=gravity?mesh.nodes.Count:pressure?loads.Count:driven.Length,
                    displacement_scope=kind=="force"?"loaded vertex":"mean Z displacement of Xmax nodes",displacement_sample_nodes=driven.Length,
                    result,dat,f06,log,report});
                using(var w=new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false))) w.Write(data.ToString());
                if(SimResults.Count>=64) SimResults.Remove(SimResults.Keys.First());SimResults.Add(uid,data);return data;
            } catch(Exception ex) {
                var fault=ex as Fault ?? SimError(ex.Message);fault.Error["solution_id"]=uid;fault.Error["folder"]=folder;
                fault.Error["rollback"]="CAD and FEM unchanged; solver files retained";throw fault;
            }
        }
        static object ReadTet(Job j,string file,FemSnapshot mesh,int[] fixedIds,int[] driven,bool imposed,double value,double forceScale=1) {
            string section="";int eid=0,lines=0;bool done=false;
            var displ=new Dictionary<int,double>();var spc=new Dictionary<int,double>();var stress=new Dictionary<int,double>();var warnings=new List<string>();
            foreach(var line in File.ReadLines(file)) {
                if(++lines%4096==0) j.Check();
                if(line.Contains("FATAL MESSAGE")) throw SimError("Fatal solver message");
                if(line.Contains("WARNING MESSAGE")) warnings.Add(line.Trim());
                if(line.Contains("END OF JOB")) done=true;
                if(line.StartsWith("1 ")) section="";
                if(line.Contains("D I S P L A C E M E N T   V E C T O R")) section="u";
                if(line.Contains("F O R C E S   O F   S I N G L E - P O I N T")) section="r";
                if(line.Contains("T E T R A H E D R O N   S O L I D   E L E M E N T S")) section="s";
                if(section=="" || (section=="s" && !line.Contains("0GRID CS") && !line.Contains("CENTER  X"))) continue;
                var row=Regex.Split(line.Trim(),@"\s+");int id;
                if(section=="s") {
                    if(line.Contains("0GRID CS")) {
                        if(!int.TryParse(row[1],out eid) || !mesh.elements.ContainsKey(eid)) throw SimError("Unknown CTETRA label");
                    } else {
                        if(eid<=0 || stress.ContainsKey(eid)) throw SimError("Duplicate CTETRA stress");
                        stress.Add(eid,SolverValue(row.Last())*forceScale);eid=0;
                    }
                } else if(row.Length==8 && row[1]=="G" && int.TryParse(row[0],out id)) {
                    var dest=section=="u"?displ:spc;
                    if(!mesh.nodes.ContainsKey(id) || dest.ContainsKey(id)) throw SimError("Unknown or duplicate grid");
                    dest.Add(id,SolverValue(row[4])*(section=="r"?forceScale:1));
                }
            }
            var supports=imposed?fixedIds.Concat(driven).ToArray():fixedIds;
            if(!done || displ.Count!=mesh.nodes.Count || stress.Count!=mesh.elements.Count || spc.Count!=supports.Length || supports.Any(n=>!spc.ContainsKey(n)))
                throw SimError("Incomplete F06 nodes, elements or supports: "+displ.Count+", "+stress.Count+", "+spc.Count);
            double reaction=fixedIds.Sum(n=>spc[n]),force=imposed?driven.Sum(n=>spc[n]):value;
            if(force*value<=0 || fixedIds.Any(n=>Math.Abs(displ[n])>1e-9) || driven.Any(n=>displ[n]*value<=0 || (imposed && Math.Abs(displ[n]-value)>Math.Abs(value)*1e-6)))
                throw SimError("SPC or load direction mismatch");
            var residual=Math.Abs(reaction+force)/Math.Abs(force);
            var peak=stress.OrderByDescending(s=>s.Value).First();
            return new {load_point_z_mm=driven.Average(n=>displ[n]),max_abs_z_mm=displ.Values.Max(z=>Math.Abs(z)),max_von_mises_mpa=peak.Value,
                peak_element=peak.Key,stress_elements=stress.Count,displacement_nodes=displ.Count,reaction_z_n=reaction,force_z_n=force,
                relative_force_residual=residual,force_balanced=residual<=.001,balance_tolerance=.001,warning_count=warnings.Count,warnings=warnings.Distinct().Take(64).ToArray(),
                stress_scope="Linear CTETRA centers. Review mesh convergence, bending stiffness and stress singularities"};
        }
    }
}
