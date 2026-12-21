using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using NXOpen;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static readonly Dictionary<string,JObject> SimResults=new Dictionary<string,JObject>();
        static Fault SimError(string msg) {return new Fault("CAE_RESULT_INVALID",msg,"Inspect solver log and mesh, loads, constraints and material. Do not reuse a partial solution");}
        static object ReadStatic(string file,int nx,int ny,double force) {
            string section="";bool done=false;var displacement=new Dictionary<int,double>();var reactions=new Dictionary<int,double>();
            var stress=new List<double>();var warnings=new List<string>();
            foreach(string line in File.ReadLines(file)) {
                if(line.Contains("FATAL MESSAGE")) throw SimError("Solver fatal message");
                if(line.Contains("WARNING MESSAGE")) warnings.Add(line.Trim());
                if(line.Contains("END OF JOB")) done=true;
                if(line.StartsWith("1 ")) section="";
                if(line.Contains("D I S P L A C E M E N T   V E C T O R")) section="displacement";
                if(line.Contains("F O R C E S   O F   S I N G L E - P O I N T")) section="reaction";
                if(line.Contains("S T R E S S E S   I N   Q U A D R I L A T E R A L")) section="stress";
                if(section=="") continue;
                var row=Regex.Split(line.Trim(),@"\s+");int id;
                if(row.Length==8 && row[1]=="G" && int.TryParse(row[0],out id) && section!="stress") {
                    var dict=section=="displacement"?displacement:reactions;dict[id]=SolverValue(row[4]);
                }
                if(section=="stress" && (row.Length==8 || row.Length==10) && row.Last().Contains("E") && row.Last().Any(char.IsDigit)) stress.Add(SolverValue(row.Last()));
            }
            if(!done || displacement.Count!=(nx+1)*(ny+1) || reactions.Count!=ny+1 || stress.Count!=nx*ny*2) throw SimError("Incomplete F06 rows: "+displacement.Count+","+reactions.Count+","+stress.Count+",end="+done);
            double sum=reactions.Values.Sum();double residual=Math.Abs(sum+force)/Math.Abs(force);
            return new {load_point_z_mm=displacement[(ny/2)*(nx+1)+nx+1],max_abs_z_mm=displacement.Values.Max(v=>Math.Abs(v)),
                max_von_mises_mpa=stress.Max(),reaction_z_n=sum,force_z_n=force,relative_force_residual=residual,force_balanced=residual<=.001,
                balance_tolerance=.001,warnings=warnings.ToArray(),stress_scope="CQUAD4 element center, both fibers. Point load and clamp require mesh refinement review"};
        }
        static JObject StaticMaterial(JObject a,out double modulus,out double nu,out double rho,out double alpha) {
            var mat=a["material"] as JObject;if(mat==null) throw Invalid("material");Fields(mat,"name e_mpa nu density_kg_m3 yield_mpa alpha_per_k");
            Text(mat,"name",64);modulus=Number(mat["e_mpa"],"e_mpa",1,1e7);nu=Number(mat["nu"],"nu",-.99,.499);rho=Number(mat["density_kg_m3"],"density_kg_m3",.001,1e5);
            Number(mat["yield_mpa"],"yield_mpa",.001,1e6);alpha=Number(mat["alpha_per_k"],"alpha_per_k",-.01,.01);
            return mat;
        }
        static void RunStatic(Job j,string uid,string folder,string stem,string log) {
            j.Check();
            var psi=new ProcessStartInfo(Settings(@"NXNASTRAN\bin","nastran.exe"),stem+".dat bat=no scr=yes old=no"){WorkingDirectory=folder,CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden};
            psi.EnvironmentVariables["TEMP"]=folder;psi.EnvironmentVariables["TMP"]=folder;
            if(j.RemainingMs<=5000) throw new Fault("CANCELLED","Insufficient solver time","Solver did not start");
            using(var process=Process.Start(psi)) {
                if(!process.WaitForExit(Math.Min(Budgets.SolverMs,Math.Max(1,j.RemainingMs-5000)))) throw new Fault("CAE_SOLVER_PENDING",uid,"Solver may still be active. Inspect "+folder+" and request_status. Do not resubmit");
            }
            Paths.Check(folder,stem+".log",".log",true);var details=File.ReadAllText(log);
            if(!details.Contains("NSEXIT: EXIT(0)")) throw new Fault(details.IndexOf("license",StringComparison.OrdinalIgnoreCase)>=0?"CAPABILITY_UNAVAILABLE":"CAE_SOLVER_FAILED",uid,"Review solver messages in "+folder);
            Paths.Check(folder,stem+".f06",".f06",true);
        }
        static bool SolutionStale(JObject data,string gen) {
            return (string)data["generation"]!=gen || (string)data["work"]!=Work() ||
                (data["levels"]!=null && !NativeFilesLive(data,gen)) ||
                (data["mesh_ref"]!=null && !FemSnapshots.Any(r=>r.entity.@ref==(string)data["mesh_ref"] && r.Live(gen)));
        }
        static object Simulate(Job j) {
            var a=j.Args;
            if(j.Op=="cae_query_status") {
                Fields(a,"work solution_id");var id=Text(a,"solution_id",32);JObject saved;
                if(!SimResults.TryGetValue(id,out saved)) throw new Fault("CAE_NOT_FOUND",id,"Use the solution ID from this NX session");
                if(SolutionStale(saved,Generation())) throw new Fault("CAE_STALE",id,"Geometry or work changed. Remesh and solve with current body reference");
                return saved;
            }
            bool distributed=j.Op=="cae_solve_distributed";
            Fields(a,distributed?"work ref nx ny material load":"work ref nx ny material force_z_n");ModuleStatus("cae_capabilities",new JObject());
            string match;var gen=Generation();var entity=Resolve(Text(a,"ref",140),gen,out match);var body=entity.native as Body;
            if(entity.kind!="body" || body==null || !body.IsSolidBody || body.GetFaces().Length!=6 || body.GetFaces().Any(f=>f.SolidFaceType!=Face.FaceType.Planar)) throw Invalid("rectangular plate body");
            var bb=Bounds(body);double x=bb[3]-bb[0],y=bb[4]-bb[1],t=bb[5]-bb[2];
            double vol=(double)JObject.FromObject(Mass(new[]{body}))["volume_mm3"];
            if(x<=0 || y<=0 || t<=0 || Math.Abs(vol-x*y*t)>vol*1e-7 || t>Math.Min(x,y)/4) throw Invalid("axis-aligned thin XY block");
            if(a["nx"]==null || a["ny"]==null) throw Invalid("mesh size");
            int nx=PageNumber(a,"nx",2,40,10),ny=PageNumber(a,"ny",2,20,4);
            if(ny%2!=0) throw Invalid("even ny to place central force node");
            double aspect=Math.Max((x/nx)/(y/ny),y/ny/(x/nx));if(aspect>10) throw Invalid("grid aspect ratio above 10");
            double modulus,nu,rho,alpha;var mat=StaticMaterial(a,out modulus,out nu,out rho,out alpha);
            var load=distributed?a["load"] as JObject:new JObject{{"kind","force"},{"force_z_n",a["force_z_n"]}};
            if(load==null) throw Invalid("load");
            var kind=Text(load,"kind");double value,force;string loadCard,location;
            if(distributed && kind=="pressure") {
                Fields(load,"kind pressure_z_mpa");value=Number(load["pressure_z_mpa"],"pressure_z_mpa",-1e4,1e4);
                force=value*x*y;loadCard="PLOAD2,1,"+Real(value)+",1,THRU,"+(nx*ny);location="uniform Z pressure over all CQUAD4 elements";
            } else if(distributed && kind=="gravity") {
                Fields(load,"kind acceleration_z_mm_s2");value=Number(load["acceleration_z_mm_s2"],"acceleration_z_mm_s2",-1e6,1e6);
                force=value*rho*1e-12*x*y*t;loadCard="GRAV,1,0,"+Real(Math.Abs(value))+",0.,0.,"+(value<0?"-1.":"1.");location="uniform Z acceleration on structural mass";
            } else if(!distributed) {
                force=Number(a["force_z_n"],"force_z_n",-1e7,1e7);
                loadCard="FORCE,1,"+((ny/2+1)*(nx+1))+",0,"+Real(Math.Abs(force))+",0.,0.,"+(force<0?"-1.":"1.");location="concentrated Z force at Xmax edge midpoint";
            } else throw Invalid("pressure or gravity");
            if(Math.Abs(force)<1e-5 || Math.Abs(force)>1e7) throw Invalid("absolute resultant Z force 1e-5 to 1e7 N");
            string uid=Guid.NewGuid().ToString("N"),stem="nx"+uid;
            string folder=Paths.Check(Entry.Output,stem,"");Directory.CreateDirectory(folder);
            var dat=Paths.Check(folder,stem+".dat",".dat");var f06=Paths.Check(folder,stem+".f06",".f06");var log=Paths.Check(folder,stem+".log",".log");
            var report=Paths.Check(folder,stem+".json",".json");
            using(var w=new StreamWriter(new FileStream(dat,FileMode.CreateNew,FileAccess.Write),Encoding.ASCII)) {
                w.WriteLine("SOL 101\nCEND\nTITLE = NX MCP PLATE\nSUBCASE 1\n LOAD=1\n SPC=2\n DISPLACEMENT(PRINT)=ALL\n SPCFORCES(PRINT)=ALL\n STRESS(PRINT)=ALL\nBEGIN BULK\nPARAM,POST,-1");
                for(int r=0;r<=ny;r++) for(int col=0;col<=nx;col++) {
                    int n=r*(nx+1)+col+1;w.WriteLine("GRID,{0},,{1},{2},0.",n,Real(x*col/nx),Real(y*r/ny));
                    if(col==0) w.WriteLine("SPC1,2,123456,"+n);
                    if(col<nx && r<ny) w.WriteLine("CQUAD4,{0},1,{1},{2},{3},{4}",r*nx+col+1,n,n+1,n+nx+2,n+nx+1);
                }
                w.WriteLine("PSHELL,1,1,"+Real(t)+",1,,1");w.WriteLine("MAT1,1,"+Real(modulus)+",,"+Real(nu)+","+Real(rho*1e-12)+","+Real(alpha));
                w.WriteLine(loadCard);w.WriteLine("ENDDATA");
            }
            RunStatic(j,uid,folder,stem,log);
            var result=ReadStatic(f06,nx,ny,force);j.Check();if(Generation()!=gen) throw Stale();
            var data=JObject.FromObject(new {solution_id=uid,request_id=j.Id,work=Work(),generation=gen,body=entity.@ref,state="solved",solver="Simcenter Nastran SOL 101",material=mat,
                mesh=new {type="CQUAD4",nx,ny,elements=nx*ny,nodes=(nx+1)*(ny+1),aspect_ratio=aspect,isolated_nodes=0,thickness_mm=t,bounds_mm=bb},
                load,boundary="All six DOF fixed at Xmin, "+location,displacement_probe="Xmax edge midpoint",result,dat,f06,log,report});
            using(var w=new StreamWriter(new FileStream(report,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false))) w.Write(data.ToString());
            if(SimResults.Count>=64) SimResults.Remove(SimResults.Keys.First());SimResults.Add(uid,data);return data;
        }
    }
}

