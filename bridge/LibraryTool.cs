using System;
using System.Linq;
using System.Text.RegularExpressions;
using NXOpen;
using NXOpen.CAM;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static Fault ToolMismatch() {
            return new Fault("CAM_TOOL_MISMATCH","Library cutter or holder differs from the requested assembly","Check the tool ID, paired holder, dimensions and active metric NX library");
        }
        static JObject LibraryDimensions(NCGroup tool) {
            var b=P.CAMSetup.CAMGroupCollection.CreateMillToolBuilder(tool);
            try {
                var holder=b.HolderSectionBuilder;var sections=new JArray();
                if(holder.NumberOfSections<1 || holder.NumberOfSections>32 || b.UseTaperedShank || b.TlHolderLibref!=b.HolderLibraryReference ||
                    Math.Abs(holder.TlHolderOffsetBuilder.Value)>1e-8 || Math.Abs(b.TlZOffsetBuilder.Value)>1e-8) throw ToolMismatch();
                for(int i=0;i<holder.NumberOfSections;i++) {
                    double lo,len,angle,hi,corner;
                    holder.GetAllParameters(holder.GetSection(i),out lo,out len,out angle,out hi,out corner);
                    if(!(lo>0 && hi>0 && len>0 && corner>=0 && Math.Abs(angle)<90)) throw ToolMismatch();
                    sections.Add(JObject.FromObject(new {diameter_mm=lo,upper_diameter_mm=hi,length_mm=len,taper_deg=angle,corner_radius_mm=corner}));
                }
                double diameter=b.TlDiameterBuilder.Value,length=b.TlHeightBuilder.Value,flute=b.TlFluteLnBuilder.Value;
                if(!(diameter>0 && flute>0 && length>=flute && length<=1000)) throw ToolMismatch();
                return JObject.FromObject(new {tool_id=b.TlLibref,holder_id=b.TlHolderLibref,description=b.TlDescription,diameter_mm=diameter,
                    length_mm=length,flute_length_mm=flute,shank_mm=b.TlShankDiaBuilder.Value,corner_radius_mm=b.TlLowCorRadBuilder.Value,sections});
            } finally {b.Destroy();}
        }
        static JObject CheckedLibraryTool(NCGroup tool) {
            var saved=Attr(tool,"AI_LIBRARY_TOOL");if(saved==null) return null;
            var data=LibraryDimensions(tool);
            if(Digest(data)!=saved) throw ToolMismatch();
            return data;
        }
        static JObject OperationTool(NXOpen.CAM.Operation op) {
            var expected=Attr(op,"AI_TOOL_SNAPSHOT");var tool=op.GetParent(CAMSetup.View.MachineTool);
            if(expected==null && (tool==null || Attr(tool,"AI_LIBRARY_TOOL")==null)) return null;
            if(tool==null || expected==null) throw ToolMismatch();
            var data=CheckedLibraryTool(tool);
            if(data==null || Digest(data)!=expected) throw ToolMismatch();
            return data;
        }
        static object LoadLibraryTool(CAMSetup setup,JObject a) {
            Fields(a,"work ref tool_id holder_id");var id=Name(a,"ref");var key=Name(a,"tool_id");var holder=Name(a,"holder_id");
            if(!Regex.IsMatch(key,@"\ANXT0201_[0-9]{3}\z") || !Regex.IsMatch(holder,@"\AHLD001_[0-9]{5}\z")) throw Invalid("library IDs");
            var before=setup.CAMGroupCollection.ToArray();
            if(!before.Any(g=>g.Name=="WORKPIECE" && Attr(g,"AI_SETUP")!=null) || setup.CAMOperationCollection.ToArray().Length!=0)
                throw new Fault("CAM_SETUP_OCCUPIED","Use an empty bridge setup");
            if(before.Any(g=>Same(g.Name,id) || Same(g.Name,key) || Same(Attr(g,"AI_CAM_REF"),id))) throw new Fault("REF_EXISTS",id);
            bool ok;var tool=setup.RetrieveTool(key,out ok) as Tool;
            if(!ok || tool==null || before.Any(g=>g.Tag==tool.Tag)) throw ToolMismatch();
            Tool.Types type;Tool.Subtypes subtype;tool.GetTypeAndSubtype(out type,out subtype);
            if(type!=Tool.Types.Mill) throw ToolMismatch();
            var data=LibraryDimensions(tool);
            if((string)data["tool_id"]!=key || (string)data["holder_id"]!=holder) throw ToolMismatch();
            tool.SetUserAttribute("AI_LIBRARY_TOOL",-1,Digest(data),Update.Option.Now);
            tool.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);Stamp(tool);
            return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==tool.Tag),library_tool=data};
        }
        // An interior point proves overlap with the modeled rotational envelope at this pose.
        // A missed sample never clears a conservative box candidate.
        static void FixturePoint(JObject record,Body[] solids,double[] delta,double[] box,double[] start,double[] end,
                                 bool arc,double low,double high,string key,int motion,ref int budget) {
            if(record[key]!=null || budget<=0) return;
            for(int i=arc?4:0;i<=4;i++) {
                var pt=new double[3];for(int k=0;k<3;k++) pt[k]=start[k]+(end[k]-start[k])*i/4;
                if(pt[0]<=box[0] || pt[0]>=box[3] || pt[1]<=box[1] || pt[1]>=box[4]) continue;
                double bottom=Math.Max(pt[2]+low,box[2]),top=Math.Min(pt[2]+high,box[5]);
                if(top-bottom<1e-5) continue;
                var world=new[]{pt[0],pt[1],(top+bottom)/2};var local=world.Zip(delta,(v,d)=>v-d).ToArray();
                foreach(var solid in solids) {
                    if(budget<=0) return;
                    budget--;int state;U.Modl.AskPointContainment(local,solid.Tag,out state);
                    if(state==1) {
                        record[key]=JObject.FromObject(new {motion,tip_mm=pt,point_mm=world,fixture_point_mm=local,axial_mm=world[2]-pt[2]});return;
                    }
                }
            }
        }
        static JObject FixtureCheck(NXOpen.CAM.Operation op,JObject assembly,JArray inputs) {
            if(inputs==null || inputs.Count<1 || inputs.Count>8 || assembly==null) throw Invalid("fixtures require a library milling assembly");
            var fixtures=new JArray();var solids=new Body[inputs.Count][];var offsets=new double[inputs.Count][];int budget=2048;
            foreach(var token in inputs) {
                var item=token as JObject;if(item==null) throw Invalid("fixture");Fields(item,"filename sha256 translation_mm");
                var path=FilePath(item,"filename",".prt",true);var delta=Vector(item["translation_mm"],"translation_mm",3);
                var part=S.Parts.ToArray().OfType<Part>().SingleOrDefault(p=>Same(p.FullPath,path));
                if(part==null || part==P || part.IsModified || part.PartUnits!=BasePart.Units.Millimeters || !Same(SavedHash(part),Text(item,"sha256")))
                    throw new Fault("CAM_STALE","Fixture not loaded, modified, or hash mismatch","Load the saved metric fixture separately and verify its SHA256 and placement");
                var root=part.ComponentAssembly.RootComponent;var bodies=part.Bodies.ToArray();
                if((root!=null && root.GetChildren().Length!=0) || bodies.Length<1 || bodies.Length>32 || bodies.Any(b=>!b.IsSolidBody || b.IsOccurrence || b.IsConvergentBody))
                    throw Invalid("standalone fixture with 1 to 32 solid bodies");
                solids[fixtures.Count]=bodies;offsets[fixtures.Count]=delta;var bounds=bodies.Select(Bounds).ToArray();
                var box=Enumerable.Range(0,6).Select(i=>delta[i%3]+(i<3?bounds.Min(p=>p[i]):bounds.Max(p=>p[i]))).ToArray();
                var record=(JObject)item.DeepClone();record["bounds_mm"]=JArray.FromObject(box);record["body_count"]=bodies.Length;fixtures.Add(record);
            }
            var boxes=fixtures.Select(f=>f["bounds_mm"].ToObject<double[]>()).ToArray();
            var cutter=new int[boxes.Length];var holderHits=new int[boxes.Length];
            double length=(double)assembly["length_mm"],radius=Math.Max((double)assembly["diameter_mm"],(double)assembly["shank_mm"])/2;
            var sections=assembly["sections"].Select(t=>new[]{Math.Max((double)t["diameter_mm"],(double)t["upper_diameter_mm"])/2,(double)t["length_mm"]}).ToArray();
            var pathEvents=op.GetPath();int count=pathEvents.NumberOfToolpathEvents,motions=0;
            if(count>100000 || (long)count*boxes.Length*sections.Length>3000000) throw Invalid("fixture screen size");
            var ev=pathEvents.GetFirstEvent();double[] previous=null;
            for(int i=0;i<count;i++) {
                CamPathMotionType kind;CamPathMotionShapeType shape;
                if(pathEvents.IsToolpathEventAMotion(ev,out kind,out shape)) {
                    if(shape!=CamPathMotionShapeType.Linear && shape!=CamPathMotionShapeType.Circular && shape!=CamPathMotionShapeType.Helical) throw Invalid("unsupported fixture motion");
                    using(PathLinearMotion move=shape==CamPathMotionShapeType.Linear?pathEvents.GetLinearMotion(ev):
                        shape==CamPathMotionShapeType.Circular?pathEvents.GetCircularMotion(ev):pathEvents.GetHelixMotion(ev)) {
                        if(Math.Abs(move.ToolAxis.Z-1)>1e-9) throw Invalid("fixture screen requires +Z axis");
                        var end=XYZ(move.EndPoint);var from=previous??end;var to=end;var arc=move as PathCircularMotion;
                        if(arc!=null) {
                            if(previous==null || Math.Abs(Math.Abs(arc.ArcAxis.Z)-1)>1e-9) throw Invalid("XY arc with known start");
                            var center=arc.ArcCenter;double r=Math.Abs(arc.ArcRadius);
                            from=new[]{center.X-r,center.Y-r,previous[2]};to=new[]{center.X+r,center.Y+r,end[2]};
                        }
                        for(int k=0;k<boxes.Length;k++) {
                            if(SweptBoxHit(from,to,boxes[k],radius,0,length)) {
                                cutter[k]++;
                                FixturePoint((JObject)fixtures[k],solids[k],offsets[k],boxes[k],previous??end,end,arc!=null,0,length,"cutter_overlap_sample",motions,ref budget);
                            }
                            double z=length;
                            foreach(var section in sections) {
                                if(SweptBoxHit(from,to,boxes[k],section[0],z,z+section[1])) {
                                    holderHits[k]++;
                                    FixturePoint((JObject)fixtures[k],solids[k],offsets[k],boxes[k],previous??end,end,arc!=null,z,z+section[1],"holder_overlap_sample",motions,ref budget);break;
                                }
                                z+=section[1];
                            }
                        }
                        previous=end;motions++;
                    }
                }
                if(pathEvents.IsLastEvent(ev)!=(i==count-1)) throw Invalid("incomplete motion sequence");
                if(i+1<count) ev=ev.GetNext();
            }
            if(motions<2) throw Invalid("insufficient motion data");
            for(int k=0;k<boxes.Length;k++) {fixtures[k]["cutter_candidates"]=cutter[k];fixtures[k]["holder_candidates"]=holderHits[k];}
            return JObject.FromObject(new {fixtures,motions,possible_contact=cutter.Any(x=>x>0)||holderHits.Any(x=>x>0),
                containment_tests=2048-budget,sample_limit_reached=budget==0,
                method="Conservative +Z motion bounds from the first recorded pose, full XY circles for arcs. Axis samples inside fixture solids indicate modeled overlap. No continuous solid or machine verification."});
        }
    }
}
