using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Features;

namespace NxCad {
    internal static partial class Cad {
        static readonly Dictionary<string,JObject> Baselines=new Dictionary<string,JObject>();
        static object CompareRead(string op,JObject a) {
            Fields(a,"work baseline_id");var data=Evidence();var current=new JObject();
            string[] keys=op=="compare_parts"?new[]{"features","expressions","bodies","holes","measures"}:
                op=="compare_drawings"?new[]{"sheets","title_fields","views","dimensions","symbols","hole_tables","parts_lists"}:new[]{"components"};
            foreach(var key in keys) {
                var items=data[key] as JArray;
                current[key]=items==null?data[key].DeepClone():new JArray(items.Select(item=>item["topology_signature"]!=null?
                    (JToken)new JObject{{"key",item["legacy_ref"]},{"path",item["occurrence_path"]},{"signature",item["topology_signature"]}}:item.DeepClone()));
            }
            if(op=="compare_assemblies") current["constraints"]=JToken.FromObject(ConstraintReport());
            var findings=new List<object>();string baseline=null;JObject prior=null;
            if(a["baseline_id"]!=null) {
                baseline=Text(a,"baseline_id",32);
                if(!Baselines.TryGetValue(baseline,out prior) || (string)prior["op"]!=op) throw new Fault("BASELINE_NOT_FOUND",baseline,"Capture the same comparison type in this NX session");
                foreach(var item in current.Properties()) {
                    var old=prior["values"][item.Name];if(JToken.DeepEquals(old,item.Value)) continue;
                    findings.Add(Finding(item.Name,Digest(item.Value),Digest(old),baseline,"NX readback changed","Review changed objects before release",
                        new {previous=old,current=item.Value}));
                }
            }
            string id=Guid.NewGuid().ToString("N");
            if(Baselines.Count>=32) Baselines.Remove(Baselines.Keys.First());
            Baselines[id]=new JObject{{"op",op},{"values",current},{"path",P.FullPath}};
            return new {snapshot_id=id,baseline_id=baseline,previous_path=prior==null?null:(string)prior["path"],path=P.FullPath,findings,
                scope=current.Properties().Select(x=>x.Name).ToArray(),comparison="NX readback only, no shape equivalence claim"};
        }
        static object ChangeImpact(JObject a) {
            Fields(a,"work expression");var src=GetExpr(Name(a,"expression"));var pending=new Queue<Expression>();pending.Enqueue(src);
            var expressions=new HashSet<string>();var features=new HashSet<string>();
            while(pending.Count>0) {
                var e=pending.Dequeue();if(!expressions.Add(e.Name)) continue;
                foreach(var other in e.GetReferencingExpressions()) pending.Enqueue(other);
                var owner=e.GetOwningFeature();var direct=e.GetUsingFeatures().ToList();if(owner!=null) direct.Add(owner);
                foreach(var f in direct) {features.Add(FeatureName(f));foreach(var child in f.GetAllChildren()) features.Add(FeatureName(child));}
            }
            foreach(var f in Features().Where(f=>f.GetExpressions().Any(e=>expressions.Contains(e.Name)))) {
                features.Add(FeatureName(f));foreach(var child in f.GetAllChildren()) features.Add(FeatureName(child));
            }
            var gen=Generation();var affected=features.Select(name=>Finding(name,src.RightHandSide,"expression dependency","NXOpen",
                "Direct use or descendant","Recheck resulting geometry and attached objects",expressions.ToArray())).ToArray();
            var review=new[]{"drafting_view","dimension","drafting_symbol","component_occurrence","cam_object"}.SelectMany(k=>Entities(k,gen)).Select(e=>e.@ref).ToArray();
            return new {expression=src.Name,expressions,features,findings=affected,review_candidates=review,
                fem_review=FemSnapshots.Where(r=>Same(r.entity.model_path,P.FullPath)).Select(r=>new {r.entity.@ref,stale=!r.Live(gen)}).ToArray(),
                cae_review=SimResults.Values.Where(s=>(string)s["work"]==Work()).Select(s=>new {solution_id=s["solution_id"],stale=SolutionStale(s,gen)}).ToArray(),
                scope="NX expression and feature dependencies. Review candidates are not proven dependencies. Other work parts not traversed."};
        }
        static Fault UnsupportedBores(string detail) {
            return new Fault("API_UNVERIFIED",detail,"Use a single rectangular plate or round blank with complete, parallel bores normal to one entry face");
        }
        // Identify the original outside faces by topology. A counterbore seat or a flat
        // drill tip is also planar and must never be used as the rear of the plate.
        class BoreStock {
            internal Face front,back;
            internal Edge[] outline;
            internal double thickness;
        }
        static BoreStock ReadBoreStock(Body body,Entity[] holes,Face[][] holeFaces) {
            var axis=holes[0].direction;var origin=holes[0].world_point;
            if(Math.Abs(Dot3(axis,axis)-1)>1e-8 || holes.Any(h=>Gap3(h.direction,axis)>1e-8 ||
                Math.Abs(Dot3(h.world_point,axis)-Dot3(origin,axis))>1e-6)) throw UnsupportedBores("Mixed hole directions or entry planes");
            var tags=new HashSet<Tag>(holeFaces.SelectMany(f=>f).Select(f=>f.Tag));
            var outside=body.GetFaces().Where(f=>!tags.Contains(f.Tag)).ToArray();
            bool round=outside.Length==3 && outside.Count(f=>f.SolidFaceType==Face.FaceType.Cylindrical)==1;
            var planes=outside.Where(f=>f.SolidFaceType==Face.FaceType.Planar).Select(f=>{
                int type,sense;double r,t;var n=new double[3];var p=new double[3];
                U.Modl.AskFaceData(f.Tag,out type,p,n,new double[6],out r,out t,out sense);
                return new {face=f,n,offset=Dot3(p,axis)-Dot3(origin,axis)};
            }).ToArray();
            if(planes.Length!=(round?2:6) || (!round && outside.Length!=6)) throw UnsupportedBores("Unexpected outside faces");
            var reverse=axis.Select(x=>-x).ToArray();
            var near=planes.Where(p=>Gap3(p.n,reverse)<1e-8 && Math.Abs(p.offset)<1e-6).ToArray();
            var far=planes.Where(p=>Gap3(p.n,axis)<1e-8 && p.offset>1e-6).ToArray();
            if(near.Length!=1 || far.Length!=1) throw UnsupportedBores("Cannot isolate the entry and rear planes");
            var sides=planes.Where(p=>Math.Abs(Dot3(p.n,axis))<1e-8).ToArray();
            if(!round && (sides.Length!=4 || sides.Any(p=>sides.Count(q=>Math.Abs(Dot3(p.n,q.n))<1e-8)!=2 ||
                sides.Count(q=>Gap3(p.n,q.n.Select(x=>-x).ToArray())<1e-8)!=1))) throw UnsupportedBores("Non-rectangular side walls");
            var front=near[0].face;var back=far[0].face;
            var outline=front.GetEdges().Where(e=>!e.GetFaces().Any(f=>tags.Contains(f.Tag))).ToArray();
            if(round) {
                var side=outside.Single(f=>f.SolidFaceType==Face.FaceType.Cylindrical);
                var rims=side.GetEdges().Select(FullCircleCenter).ToArray();
                if(outline.Length!=1 || rims.Length!=2 || rims.Any(p=>p==null) || Math.Abs(Gap3(rims[0],rims[1])-far[0].offset)>1e-6)
                    throw UnsupportedBores("Incomplete circular stock");
            } else if(outline.Length!=4 || outline.Any(e=>e.SolidEdgeType!=Edge.EdgeType.Linear)) throw UnsupportedBores("Incomplete plate perimeter");
            return new BoreStock{front=front,back=back,outline=outline,thickness=far[0].offset};
        }
        static double BoreDepth(Entity h,Face[] faces,BoreStock stock,string drill,out double radius,out double? bottom) {
            var front=faces.SelectMany(f=>f.GetEdges()).Where(e=>e.GetFaces().Any(f=>f.Tag==stock.front.Tag)).ToArray();
            if(front.Length!=1 || front[0].SolidEdgeType!=Edge.EdgeType.Circular) throw UnsupportedBores("Missing opening rim");
            var rim=CircularArc(front[0]);radius=rim.radius;
            if(!FullCircle(rim) || Gap3(rim.center,h.world_point)>1e-6) throw UnsupportedBores("Opening is split or off-center");
            var walls=faces.Where(f=>f.SolidFaceType==Face.FaceType.Cylindrical).ToArray();
            var levels=walls.SelectMany(w=>{
                var ends=w.GetEdges().Select(FullCircleCenter).ToArray();
                if(ends.Length!=2 || ends.Any(p=>p==null)) throw UnsupportedBores("Incomplete cylindrical section");
                return ends.Select(p=>{
                    double level=Dot3(p,h.direction)-Dot3(h.world_point,h.direction);
                    if(Gap3(p,h.world_point.Zip(h.direction,(x,y)=>x+level*y).ToArray())>1e-6) throw UnsupportedBores("Non-coaxial hole rims");
                    return level;
                });
            }).OrderBy(x=>x).ToArray();
            double start=levels.First(),end=levels.Last();bottom=null;
            if(start< -1e-6 || end>stock.thickness+1e-6 || end<=start || (drill!="countersink" && Math.Abs(start)>1e-6) ||
                (levels.Length==4 && Math.Abs(levels[1]-levels[2])>1e-6)) throw UnsupportedBores("Discontinuous or out-of-stock bore");
            if(drill=="blind") {
                var tips=faces.Where(f=>f.SolidFaceType==Face.FaceType.Conical || f.SolidFaceType==Face.FaceType.Planar).ToArray();
                if(tips.Length!=1) throw UnsupportedBores("Cannot isolate blind hole bottom");
                double gap;U.Modl.AskMinimumDist(tips[0].Tag,stock.back.Tag,0,new double[3],0,new double[3],out gap,new double[3],new double[3]);
                if(!(gap>0 && gap<=stock.thickness-end+1e-6)) throw UnsupportedBores("Invalid blind tip clearance");
                bottom=gap;
            } else if(Math.Abs(end-stock.thickness)>1e-6 || !walls.Any(w=>w.GetEdges().Any(e=>e.GetFaces().Any(f=>f.Tag==stock.back.Tag))))
                throw UnsupportedBores("Cannot verify through exit");
            return end-start;
        }
        static object PlanarWalls(JObject a) {
            Fields(a,"work ref pull_direction min_draft_deg tool_radius_mm");
            string gen=Generation(),match;var entity=Resolve(Text(a,"ref",140),gen,out match);
            var solid=entity.native as Body;
            if(entity.kind!="body" || solid==null || !solid.IsSolidBody) throw Invalid("solid body reference");
            var pull=Vector(a["pull_direction"],"pull_direction",3);
            if(Math.Abs(Dot3(pull,pull)-1)>1e-8) throw Invalid("unit pull direction");
            double minimum=Number(a["min_draft_deg"],"min_draft_deg",0,45),radius=Number(a["tool_radius_mm"],"tool_radius_mm",.001,1000);
            var faces=solid.GetFaces();var edges=solid.GetEdges();
            if(faces.Length>128 || edges.Length>256 || faces.Any(f=>f.SolidFaceType!=Face.FaceType.Planar) ||
               edges.Any(e=>e.SolidEdgeType!=Edge.EdgeType.Linear)) throw new Fault("API_UNVERIFIED","Expected a planar solid with straight edges","Use at most 128 planar faces and 256 straight edges");
            var planes=faces.ToDictionary(f=>f.Tag,f=>FaceEntity(f,entity,gen));
            var walls=new List<object>();var corners=new List<object>();var findings=new List<object>();
            const double eps=1e-7;
            foreach(var face in planes.Values) {
                double dot=Dot3(face.normal,pull);
                if(Math.Abs(dot)>=1-1e-10) continue;
                double draft=Math.Asin(dot)*180/Math.PI;
                var sample=new {face.@ref,face.normal,draft_deg=draft,pull_direction=pull};walls.Add(sample);
                if(draft<minimum-eps) findings.Add(Finding(face.@ref,draft,minimum,"user.min_draft_deg","Signed draft below requested minimum","Check pull direction, parting surface and wall angle",sample));
            }
            foreach(var edge in edges) {
                var adj=edge.GetFaces();if(adj.Length!=2) throw Invalid("two adjacent planes");
                var p=planes[adj[0].Tag];var q=planes[adj[1].Tag];
                if(Math.Abs(Dot3(p.normal,pull))>eps || Math.Abs(Dot3(q.normal,pull))>eps || Math.Abs(Dot3(p.normal,q.normal))>eps) continue;
                var item=EdgeEntity(edge,entity,gen,"edge");
                // Bound each containment probe by the nearest unrelated face, even on a thin wall.
                double step=Math.Min(.05,edge.GetLength()/8);
                foreach(var other in faces.Where(f=>f.Tag!=adj[0].Tag && f.Tag!=adj[1].Tag)) {
                    double gap;U.Modl.AskMinimumDist(Tag.Null,other.Tag,1,item.world_point,0,new double[3],out gap,new double[3],new double[3]);
                    step=Math.Min(step,gap/4);
                }
                if(!(step>=.001)) throw new Fault("API_UNVERIFIED","Insufficient corner probe clearance","Inspect close faces manually");
                int inside=0;
                foreach(int i in new[]{-1,1}) foreach(int j in new[]{-1,1}) {
                    var point=Enumerable.Range(0,3).Select(k=>item.world_point[k]+step*(i*p.normal[k]+j*q.normal[k])).ToArray();
                    int state;U.Modl.AskPointContainment(point,solid.Tag,out state);
                    if(state==1) inside++;
                    else if(state!=2) throw new Fault("API_UNVERIFIED","Unresolved corner containment","Check tolerances and adjacent faces");
                }
                if(inside!=1 && inside!=3) throw new Fault("API_UNVERIFIED","Inconsistent corner topology","Inspect edge and its neighboring planes");
                var sample=new {item.@ref,item.world_point,faces=new[]{p.@ref,q.@ref},inside_quadrants=inside,probe_mm=step,concave=inside==3,radius_mm=0};
                corners.Add(sample);
                if(inside==3) findings.Add(Finding(item.@ref,0,radius,"user.tool_radius_mm","Sharp internal right angle along tool axis","Review inner radius or alternate finishing process",sample));
            }
            return new {entity.@ref,match,walls,corners,findings,angular_epsilon_deg=eps,
                scope="Signed asin(outward normal dot pull) excluding end planes. Sharp 90 degree corners parallel to pull only. No global access or mold release proof."};
        }
        static object DesignCheck(string op,JObject a) {
            if(op=="check_planar_walls") return PlanarWalls(a);
            if(op.StartsWith("compare_",StringComparison.Ordinal)) return CompareRead(op,a);
            if(op=="analyze_change_impact") return ChangeImpact(a);
            string gen=Generation();var review=new DesignReview();
            if(op=="check_design_intent") {
                Fields(a,"work");var features=Features();var bodies=Entities("body",gen).ToArray();
                if(bodies.Length==0) review.NoBodies(Work());
                foreach(var f in features) {
                    if(f.Suppressed) review.Suppressed(FeatureName(f));
                    else review.ActiveFeature(FeatureName(f),f.GetFeatureErrorMessages(),f.GetParents().Where(x=>x.Suppressed).Select(FeatureName));
                }
                foreach(var group in bodies.GroupBy(b=>b.topology_signature).Where(g=>g.Count()>1)) review.MatchingBodies(group.Select(b=>b.@ref).ToArray());
                return new {review.findings,review.levels,feature_sequence=features.Select(FeatureInfo).ToArray(),bodies=bodies.Length,
                    dependencies=P.Expressions.ToArray().Select(e=>new {e.Name,used_by=e.GetReferencingExpressions().Select(other=>other.Name).ToArray()}).ToArray(),
                    scope="Current work part only. Feature and parent suppression, NX feature errors, expression uses and matching body signatures. Design intent requires engineering review."};
            }
            if(op!="check_manufacturability") throw Invalid("operation");
            Fields(a,"work min_edge_mm max_depth_diameter min_web_mm min_bottom_mm");
            double? minBottom=a["min_bottom_mm"]==null?(double?)null:Number(a["min_bottom_mm"],"min_bottom_mm",0,1e4);
            var bodiesAll=DesignBodies(P).Where(b=>b.IsSolidBody).ToArray();
            var stockFeatures=Features().Where(f=>!f.Suppressed && !KnownHole(f) && f.FeatureType!="SKETCH" && f.FeatureType!="DATUM_CSYS").ToArray();
            if(bodiesAll.Length!=1 || stockFeatures.Length!=1 || !new[]{"BLOCK","EXTRUDE","CYLINDER"}.Contains(stockFeatures[0].FeatureType))
                throw UnsupportedBores("Expected a single blank and supported hole features");
            double edge=Number(a["min_edge_mm"],"min_edge_mm",0,10000),ratio=Number(a["max_depth_diameter"],"max_depth_diameter",.001,1e4),web=Number(a["min_web_mm"],"min_web_mm",0,1e4);
            var holes=Entities("hole",gen).ToArray();var samples=new List<object>();var radii=new List<double>();
            if(holes.Length==0) {
                if(stockFeatures[0].FeatureType!="BLOCK") throw UnsupportedBores("No classified bores");
                review.NoBores(FeatureName(stockFeatures[0]));
                return new {review.findings,review.levels,samples,scope="Unmodified block. No bores to check"};
            }
            var faces=holes.Select(h=>((Feature)h.native).GetFaces()).ToArray();
            var stock=ReadBoreStock(bodiesAll[0],holes,faces);
            for(int i=0;i<holes.Length;i++) {
                var h=holes[i];var info=JObject.FromObject(h.geometric_size);var drill=(string)info["drill"];
                var pos=h.world_point;double d=(double)info["diameter_mm"],radius;double? bottom;
                double depth=BoreDepth(h,faces[i],stock,drill,out radius,out bottom);
                radii.Add(radius);
                double wall=stock.outline.Min(e=>{
                    double distance;U.Modl.AskMinimumDist(Tag.Null,e.Tag,1,pos,0,new double[3],out distance,new double[3],new double[3]);
                    return distance;
                })-radius;
                var sample=new {h.@ref,h.legacy_ref,h.direction,h.world_point,drill,rim_diameter_mm=2*radius,bottom_web_mm=bottom,diameter_mm=d,depth_mm=depth,plate_mm=stock.thickness,min_outer_web_mm=wall,depth_diameter=depth/d};samples.Add(sample);
                if(bottom.HasValue) review.BoreLimit(BoreRule.min_bottom_mm,h.@ref,bottom.Value,minBottom,sample);
                review.BoreLimit(BoreRule.min_edge_mm,h.@ref,wall,edge,sample);
                review.BoreLimit(BoreRule.max_depth_diameter,h.@ref,depth/d,ratio,sample);
                for(int k=0;k<i;k++) {
                    double gap=Gap3(pos,holes[k].world_point)-radius-radii[k];
                    review.BoreLimit(BoreRule.min_web_mm,h.@ref,gap,web,sample,holes[k].@ref);
                }
            }
            return new {review.findings,review.levels,samples,comparison_epsilon=DesignReview.Epsilon,scope="Normal bores on one rectangular or circular end face. Projected rims, axial span of cylindrical walls and blind tip to rear plane. Tool accessibility untested"};
        }
    }
}
