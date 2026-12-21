using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Features;
using NXOpen.UF;
using NXOpen.Assemblies;

namespace NxCad {
    internal static partial class Cad {
        const string Kinds="feature body face edge vertex circle hole axis datum_plane coordinate_system component component_occurrence occurrence_face occurrence_edge occurrence_datum_plane occurrence_axis occurrence_hole drafting_view dimension drafting_symbol cam_object cae_object";
        static void Fields(JObject a,string allowed) {
            var keys=allowed.Split(' ');
            if(a.Properties().Any(p=>!keys.Contains(p.Name))) throw Invalid("unknown argument");
        }
        static object Capabilities(JObject a) {
            Fields(a,"");
            return new {release=S.ReleaseNumber,nxopen=typeof(Session).Assembly.GetName().Version.ToString(),
                uf=typeof(UFSession).Assembly.GetName().Version.ToString(),protocol=1,session=Entry.SessionId,
                tools=Tools,batch_session=S.IsBatch,atomic_batch=EditOps,assembly_transactions=AssemblyOps,drawing_transactions=DrawingOps,
                reference_kinds=Kinds.Split(' '),limits=new {batch=32,page=256,history=128,request_bytes=262144,reply_bytes=4194304,
                    request_ms=Budgets.NormalMs,solve_ms=Budgets.SolveMs,solver_ms=Budgets.SolverMs,deduplication="session"},
                holes="Active SIMPLE HOLE and bridge drilled features. Pattern copies and imported bores are not classified.",
                model_verification=1,drill_profile_verification=1,brep_verification=1,surface_transactions=SurfaceOps,cam_transactions=CamOps,design_checks=DesignOps,
                cae_object="session snapshots of reopened bridge FEM meshes",unavailable=new {machine_simulation="API_UNVERIFIED"},license_check="cam_capabilities / cae_capabilities"};
        }
        static void Stamp(NXObject obj) {obj.SetUserAttribute("AI_REQUEST",-1,creatingRequest,Update.Option.Now);}
        static string Digest(object value) {return GeometryKey(JsonConvert.SerializeObject(value));}
        static string ModelKey() {return GeometryKey(P.FullPath.ToUpperInvariant());}
        static string Generation() {
            return Digest(new {work=Work(),revision=modelRevision,features=Features().Select(f=>new {tag=f.Tag.ToString(),f.Suppressed,spline=SplineData(f)}),
                expressions=P.Expressions.ToArray().Select(e=>new {e.Name,e.RightHandSide}),
                bodies=DesignBodies(P).Select(b=>new {tag=b.Tag.ToString(),geometry=BodySize(b)})});
        }
        static double[] XYZ(Point3d p) {return new[]{p.X,p.Y,p.Z};}
        static double[] XYZ(Vector3d p) {return new[]{p.X,p.Y,p.Z};}
        static double[] Axes(Matrix3x3 m) {return new[]{m.Xx,m.Xy,m.Xz,m.Yx,m.Yy,m.Yz,m.Zx,m.Zy,m.Zz};}
        static string FeatureName(Feature f) {return Ref(f)??f.JournalIdentifier;}
        // No Tag supplied by the caller is ever dereferenced. Re-enumerate the current part.
        class Entity {
            public string kind,@ref,parent_ref,source_feature,model_path,occurrence_path,generation,geometric_type,
                topology_signature,created_by_request,legacy_ref;
            public double[] world_point,direction,normal;
            public object geometric_size;
            public double confidence=1;
            internal NXObject native;
            internal string identity;
            internal Entity(string type,NXObject obj,string geometry,string gen,object size=null) {
                kind=type;native=obj;geometric_type=geometry;generation=gen;geometric_size=size;model_path=P.FullPath;
            }
            internal Entity Finish(string id=null) {
                identity=GeometryKey(id??native.Tag.ToString());
                topology_signature=Digest(new {kind,geometric_type,world_point,direction,normal,geometric_size,occurrence_path});
                @ref=string.Join(".","NX1",kind,ModelKey(),generation,identity,topology_signature);
                return this;
            }
        }
        static string Boundary(Edge[] edges) {
            return Digest(edges.Select(edge=>{
                var box=new double[6];U.Modl.AskBoundingBox(edge.Tag,box);
                return Digest(new {type=edge.SolidEdgeType,box,length=Math.Round(edge.GetLength(),7)});
            }).OrderBy(x=>x,StringComparer.Ordinal));
        }
        static object BodySize(Body body) {
            var box=new double[6];U.Modl.AskBoundingBox(body.Tag,box);
            var edges=body.GetEdges();
            return new {bounds_mm=box,faces=body.GetFaces().Length,edges=edges.Length,boundary=Boundary(edges)};
        }
        static Entity BodyEntity(Body body,string gen) {
            var f=body.GetFeatures().FirstOrDefault();
            return new Entity("body",body,body.IsSolidBody?"solid":"sheet",gen,BodySize(body)){source_feature=f==null?null:FeatureName(f),
                parent_ref=f==null?null:FeatureName(f),created_by_request=f==null?null:Attr(f,"AI_REQUEST")}.Finish();
        }
        static Feature Owner(Tag tag,bool face) {
            Tag[] tags;
            if(face) U.Modl.AskFaceFeats(tag,out tags); else U.Modl.AskEdgeFeats(tag,out tags);
            return tags.Length==1?NXOpen.Utilities.NXObjectManager.Get(tags[0]) as Feature:null;
        }
        static Entity FaceEntity(Face face,Entity body,string gen) {
            int type,sense;double radius,minor;var p=new double[3];var dir=new double[3];var box=new double[6];
            U.Modl.AskFaceData(face.Tag,out type,p,dir,box,out radius,out minor,out sense);
            var f=face.IsOccurrence?null:Owner(face.Tag,true);
            var size=new {bounds_mm=box,radius_mm=(type>=16 && type<=19)?(double?)radius:null,
                boundary=Boundary(face.GetEdges())};
            return new Entity("face",face,face.SolidFaceType.ToString(),gen,size){parent_ref=body.@ref,
                source_feature=f==null?null:FeatureName(f),created_by_request=f==null?null:Attr(f,"AI_REQUEST"),
                world_point=(type>=16 && type<=19)||type==22?p:null,direction=type==16||type==17||type==19?dir:null,
                normal=type==22?dir:null}.Finish();
        }
        static double[][] EndPoints(Edge edge) {
            var ends=new[]{new double[3],new double[3]};int count;
            U.Modl.AskEdgeVerts(edge.Tag,ends[0],ends[1],out count);
            return ends.Take(count).ToArray();
        }
        static NXOpen.UF.UFEval.Arc CircularArc(Edge edge) {
            IntPtr ev;U.Eval.Initialize2(edge.Tag,out ev);
            try { UFEval.Arc arc;U.Eval.AskArc(ev,out arc);return arc; }
            finally {U.Eval.Free(ev);}
        }
        static bool FullCircle(UFEval.Arc arc) {return Math.Abs(Math.Abs(arc.limits[1]-arc.limits[0])-2*Math.PI)<1e-6;}
        static double[] FullCircleCenter(Edge edge) {
            if(edge.SolidEdgeType!=Edge.EdgeType.Circular) return null;
            var arc=CircularArc(edge);return FullCircle(arc)?arc.center:null;
        }
        static Entity EdgeEntity(Edge edge,Entity body,string gen,string kind) {
            var ends=EndPoints(edge);var f=edge.IsOccurrence?null:Owner(edge.Tag,false);
            var data=new Entity(kind,edge,edge.SolidEdgeType.ToString(),gen){parent_ref=body.@ref,
                source_feature=f==null?null:FeatureName(f),created_by_request=f==null?null:Attr(f,"AI_REQUEST")};
            double? radius=null;bool full=false;
            if(kind=="circle" && edge.SolidEdgeType!=Edge.EdgeType.Circular) return null;
            if(edge.SolidEdgeType==Edge.EdgeType.Circular) {
                var arc=CircularArc(edge);radius=arc.radius;data.world_point=arc.center;
                data.normal=Cross3(arc.x_axis,arc.y_axis);full=FullCircle(arc);
            } else if(edge.SolidEdgeType==Edge.EdgeType.Linear && ends.Length==2) {
                data.world_point=Middle(edge);double length=edge.GetLength();
                if(length>0) data.direction=ends[1].Zip(ends[0],(x,y)=>(x-y)/length).ToArray();
            } else {
                IntPtr ev;U.Eval.Initialize2(edge.Tag,out ev);
                try {
                    var limits=new double[2];U.Eval.AskLimits(ev,limits);
                    data.world_point=new double[3];
                    U.Eval.Evaluate(ev,0,(limits[0]+limits[1])/2,data.world_point,new double[3]);
                } finally {U.Eval.Free(ev);}
            }
            if(kind=="circle" && !full) return null;
            data.geometric_size=new {length_mm=edge.GetLength(),endpoints=ends,radius_mm=radius,full_circle=full,
                adjacent_faces=edge.GetFaces().Select(x=>x.SolidFaceType.ToString()).OrderBy(x=>x).ToArray()};
            return data.Finish();
        }
        static bool KnownHole(Feature f) {return f.FeatureType=="SIMPLE HOLE" || Attr(f,"AI_DRILL")!=null;}
        // Read the finished faces, independent of expression names, feature order and WCS.
        static JObject DrillProfile(string kind,Face[] faces,double[] entry,double[] axis,double diameter) {
            var cones=faces.Where(f=>f.SolidFaceType==Face.FaceType.Conical).ToArray();
            bool flat=kind=="blind" && cones.Length==0 && faces.Count(f=>f.SolidFaceType==Face.FaceType.Planar)==1;
            bool stepped=kind=="counterbore";
            if(cones.Length!=(flat || stepped?0:1) || Math.Abs(Dot3(axis,axis)-1)>1e-7) return null;
            double angle=180;
            if(cones.Length==1) {
                int type,sense;double r,half;
                U.Modl.AskFaceData(cones[0].Tag,out type,new double[3],new double[3],new double[6],out r,out half,out sense);
                angle=Math.Abs(half)*360/Math.PI;
                if(type!=17 || !(angle>0 && angle<180)) return null;
            }
            var rims=new List<UFEval.Arc>();
            foreach(var edge in faces.SelectMany(f=>f.GetEdges()).GroupBy(e=>e.Tag).Select(g=>g.First())) {
                if(edge.SolidEdgeType!=Edge.EdgeType.Circular) return null;
                var arc=CircularArc(edge);
                double level=Dot3(arc.center,axis)-Dot3(entry,axis);
                if(!FullCircle(arc) || level< -1e-6 || Gap3(arc.center,entry.Zip(axis,(p,n)=>p+n*level).ToArray())>1e-6) return null;
                rims.Add(arc);
            }
            var ordered=rims.OrderBy(r=>Dot3(r.center,axis)).ToArray();
            if(ordered.Length!=(kind=="blind"?2:stepped?4:3) || Gap3(entry,ordered[0].center)>1e-6) return null;
            double outer=2*ordered[0].radius,depth=Gap3(entry,ordered[1].center);
            if(!(depth>0) || Math.Abs(diameter-2*ordered.Last().radius)>1e-6) return null;
            if(kind=="blind" && Math.Abs(outer-diameter)<1e-6)
                return new JObject{{"depth_mm",depth},{"tip_angle_deg",angle}};
            if(!(outer>diameter)) return null;
            if(stepped && Gap3(ordered[1].center,ordered[2].center)<1e-6)
                return new JObject{{"recess_diameter_mm",outer},{"recess_depth_mm",depth}};
            if(kind=="countersink" && Math.Abs((outer-diameter)/2-depth*Math.Tan(angle*Math.PI/360))<1e-5)
                return new JObject{{"recess_diameter_mm",outer},{"included_angle_deg",angle},{"recess_depth_mm",depth}};
            return null;
        }
        static Entity HoleEntity(Feature f,string gen) {
            var center=new double[3];var dir=new double[3];
            U.Modl.AskFeatLocation(f.Tag,center);U.Modl.AskFeatDirection(f.Tag,dir,new double[3]);
            var faces=f.GetFaces();var walls=faces.Where(face=>face.SolidFaceType==Face.FaceType.Cylindrical).ToArray();
            var drill=Attr(f,"AI_DRILL");
            if(walls.Length!=(drill=="counterbore"?2:1)) throw new Fault("API_UNVERIFIED","Cannot isolate hole walls","Inspect query_geometry faces; do not infer a diameter");
            var sections=walls.Select(w=>{
                double radius,minor;int type,sense;var box=new double[6];
                U.Modl.AskFaceData(w.Tag,out type,new double[3],new double[3],box,out radius,out minor,out sense);
                return new {diameter_mm=2*radius,bounds_mm=box};
            }).OrderBy(x=>x.diameter_mm).ToArray();
            var size=JObject.FromObject(new {diameter_mm=sections[0].diameter_mm,sections=sections,drill=drill});
            if(drill!=null) size["profile"]=DrillProfile(drill,faces,center,dir,sections[0].diameter_mm);
            return new Entity("hole",f,f.FeatureType,gen,size){world_point=center,direction=dir,
                legacy_ref=Ref(f),parent_ref=FeatureName(f),source_feature=FeatureName(f),created_by_request=Attr(f,"AI_REQUEST")}.Finish();
        }
        static Entity OccurrenceHole(Entity parent,Part part,Feature feature,string gen) {
            var component=(Component)parent.native;var hole=HoleEntity(feature,gen);
            Point3d origin;Matrix3x3 m;component.GetPosition(out origin,out m);
            var axes=Axes(m);var direction=PositionedVector(hole.direction,axes);
            var entry=PositionedVector(hole.world_point,axes).Zip(XYZ(origin),(x,y)=>x+y).ToArray();
            var walls=feature.GetFaces().Where(f=>f.SolidFaceType==Face.FaceType.Cylindrical).Select(f=>{
                var face=component.FindOccurrence(f) as Face;
                if(face==null || !face.IsOccurrence || face.OwningComponent.Tag!=component.Tag || face.SolidFaceType!=Face.FaceType.Cylindrical) throw Stale();
                int type,sense;double r,t;var n=new double[3];var p=new double[3];var bounds=new double[6];
                U.Modl.AskFaceData(face.Tag,out type,p,n,bounds,out r,out t,out sense);
                double along=Dot3(p,direction)-Dot3(entry,direction);
                if(type!=16 || Math.Abs(Math.Abs(Dot3(n,direction))-1)>1e-8 ||
                    Gap3(p,entry.Zip(direction,(x,y)=>x+along*y).ToArray())>1e-5) throw Stale();
                return new {face,diameter_mm=2*r,bounds_mm=bounds};
            }).OrderBy(x=>x.diameter_mm).ToArray();
            var size=JObject.FromObject(hole.geometric_size);
            if(walls.Length!=size["sections"].Count() || walls.Where((w,i)=>Math.Abs(w.diameter_mm-(double)size["sections"][i]["diameter_mm"])>1e-6).Any()) throw Stale();
            // Resolve the minor cylinder for concentric constraints. Retain the larger
            // section and the native feature identity in the occurrence signature.
            var measured=JObject.FromObject(new {prototype=part.FullPath,hole.source_feature,
                drill=(string)size["drill"],walls[0].diameter_mm,sections=walls.Select(w=>new {w.diameter_mm,w.bounds_mm}).ToArray()});
            if(size["profile"]!=null) measured["profile"]=size["profile"];
            return new Entity("occurrence_hole",walls[0].face,feature.FeatureType,gen,measured){
                occurrence_path=parent.occurrence_path,parent_ref=parent.@ref,source_feature=hole.source_feature,legacy_ref=parent.legacy_ref,
                world_point=entry,direction=direction,created_by_request=hole.created_by_request}.Finish();
        }
        static IEnumerable<Entity> Entities(string kind,string gen) {
            if(kind=="feature" || kind=="hole") {
                foreach(var f in Features()) {
                    if(f.Suppressed) continue;
                    if(kind=="hole") {if(KnownHole(f)) yield return HoleEntity(f,gen);continue;}
                    yield return new Entity(kind,f,f.FeatureType,gen,new {id=f.JournalIdentifier,ai_ref=Ref(f),
                        expressions=f.GetExpressions().Select(ExprInfo).ToArray(),spline=SplineData(f)}){legacy_ref=Ref(f),source_feature=FeatureName(f),
                        created_by_request=Attr(f,"AI_REQUEST")}.Finish();
                }
            } else if(kind=="axis" || kind=="datum_plane") {
                foreach(var d in P.Datums.ToArray()) {
                    var plane=d as DatumPlane;var axis=d as DatumAxis;
                    if(kind=="axis"?axis==null:plane==null) continue;
                    Feature owner=plane!=null?plane.Feature:axis.Feature;
                    if(owner!=null && owner.Suppressed) continue;
                    var datum=plane!=null?new Entity(kind,d,"DatumPlane",gen){world_point=XYZ(plane.Origin),normal=XYZ(plane.Normal)}:
                        new Entity(kind,d,"DatumAxis",gen){world_point=XYZ(axis.Origin),direction=XYZ(axis.Direction)};
                    if(owner!=null) {datum.source_feature=FeatureName(owner);datum.legacy_ref=Ref(owner);datum.created_by_request=Attr(owner,"AI_REQUEST");}
                    if(datum.legacy_ref!=null) datum.geometric_size=new {ai_ref=datum.legacy_ref};
                    yield return datum.Finish();
                }
                if(kind=="axis") foreach(var f in Features().Where(x=>!x.Suppressed && KnownHole(x))) {
                    var hole=HoleEntity(f,gen);hole.kind="axis";hole.geometric_type=f.FeatureType+" axis";hole.parent_ref=hole.@ref;
                    yield return hole.Finish();
                }
            } else if(kind=="coordinate_system") {
                var wcs=P.WCS.CoordinateSystem;
                foreach(var cs in P.CoordinateSystems.ToArray().Where(c=>c.Tag!=wcs.Tag).Concat(new CoordinateSystem[]{wcs}))
                    yield return new Entity(kind,cs,cs.Tag==wcs.Tag?"WCS":cs.GetType().Name,gen,
                        new {axes=Axes(cs.Orientation.Element)}){world_point=XYZ(cs.Origin)}.Finish();
            } else if(kind.StartsWith("occurrence_",StringComparison.Ordinal)) {
                foreach(var e in Entities("component_occurrence",gen)) {
                    var component=(Component)e.native;var part=component.Prototype as Part;
                    if(kind=="occurrence_hole" && !component.IsSuppressed) {
                        if(part==null || part.PartUnits!=BasePart.Units.Millimeters) throw new Fault("API_UNVERIFIED","Missing or non-metric prototype","Fully load millimeter components");
                        foreach(var f in part.Features.ToArray().Where(f=>!f.Suppressed && KnownHole(f))) yield return OccurrenceHole(e,part,f,gen);
                        continue;
                    }
                    if(component.IsSuppressed || part==null) continue;
                    if(kind=="occurrence_datum_plane" || kind=="occurrence_axis") {
                        foreach(var d in part.Datums.ToArray()) {
                            var plane=d as DatumPlane;var axis=d as DatumAxis;
                            if(kind=="occurrence_axis"?axis==null:plane==null) continue;
                            var owner=axis==null?plane.Feature:axis.Feature;
                            if(owner==null || owner.Suppressed || Ref(owner)==null) continue;
                            var occ=component.FindOccurrence(d) as NXObject;if(occ==null) continue;
                            var item=new Entity(kind,occ,occ.GetType().Name,gen,new {datum=Ref(owner),prototype=part.FullPath}){
                                occurrence_path=e.occurrence_path,parent_ref=e.@ref,source_feature=Ref(owner),legacy_ref=e.legacy_ref,created_by_request=Attr(owner,"AI_REQUEST")};
                            if(plane!=null) {item.world_point=XYZ(((DatumPlane)occ).Origin);item.normal=XYZ(((DatumPlane)occ).Normal);}
                            else {item.world_point=XYZ(((DatumAxis)occ).Origin);item.direction=XYZ(((DatumAxis)occ).Direction);}
                            yield return item.Finish();
                        }
                        continue;
                    }
                    foreach(var prototype in DesignBodies(part).Where(b=>b.IsSolidBody)) {
                        var body=component.FindOccurrence(prototype) as Body;
                        if(body==null) continue;
                        if(kind=="occurrence_edge") {
                            foreach(var edge in body.GetEdges().Where(x=>x.SolidEdgeType==Edge.EdgeType.Linear)) {
                                var item=EdgeEntity(edge,e,gen,kind);item.occurrence_path=e.occurrence_path;
                                item.legacy_ref=e.legacy_ref;yield return item.Finish();
                            }
                            continue;
                        }
                        foreach(var face in body.GetFaces()) {
                            var item=FaceEntity(face,e,gen);item.kind=kind;item.occurrence_path=e.occurrence_path;
                            item.legacy_ref=e.legacy_ref;yield return item.Finish();
                        }
                    }
                }
            } else if(kind=="component" || kind=="component_occurrence") {
                foreach(var e in Occurrences(Children(),kind,gen,"",null,0)) yield return e;
            } else if(kind=="drafting_view" || kind=="dimension" || kind=="drafting_symbol") {
                foreach(var sheet in P.DrawingSheets.ToArray()) {
                    if(kind=="drafting_view") foreach(var v in sheet.GetDraftingViews())
                        yield return new Entity(kind,v,v.GetType().Name,gen,new {sheet=sheet.Name,v.Name,Scale=DraftScale(v),origin=XYZ(v.Origin),axes=Axes(v.Matrix)}){
                            parent_ref=sheet.Name,legacy_ref=Attr(v,"AI_REF"),created_by_request=Attr(v,"AI_REQUEST")}.Finish();
                    if(kind=="dimension") foreach(var d in P.Dimensions.ToArray().Where(x=>OnDrawing(x.Tag,sheet)))
                        yield return new Entity(kind,d,d.GetType().Name,gen,new {sheet=sheet.Name,dimension=DimensionInfo(d)}){
                            parent_ref=sheet.Name,legacy_ref=DimensionRef(d),created_by_request=Attr(d,"AI_REQUEST")}.Finish();
                    if(kind=="drafting_symbol") foreach(var s in SheetSymbols(sheet))
                        yield return new Entity(kind,s,s.GetType().Name,gen,new {sheet=sheet.Name,symbol=SymbolInfo(s)}){
                            parent_ref=sheet.Name,legacy_ref=Attr(s,"AI_SYMBOL_REF"),created_by_request=Attr(s,"AI_REQUEST")}.Finish();
                }
            } else if(kind=="cam_object") {foreach(var entity in CamEntities(gen)) yield return entity;
            } else if(kind=="cae_object") {
                foreach(var record in FemSnapshots.Where(r=>r.Live(gen))) yield return record.entity;
            } else {
                if(!Kinds.Split(' ').Contains(kind)) throw Invalid("kind");
                foreach(var b in DesignBodies(P)) {
                    var body=BodyEntity(b,gen);
                    if(kind=="body") yield return body;
                    if(kind=="face") foreach(var face in b.GetFaces()) yield return FaceEntity(face,body,gen);
                    if(kind=="edge" || kind=="circle") foreach(var edge in b.GetEdges()) {
                        var e=EdgeEntity(edge,body,gen,kind);if(e!=null) yield return e;
                    }
                    if(kind=="vertex") foreach(var group in b.GetEdges().SelectMany(EndPoints).GroupBy(pt=>Digest(pt)))
                        yield return new Entity(kind,b,"edge_endpoint",gen,new {incidence=group.Count()}){
                            parent_ref=body.@ref,world_point=group.First(),confidence=0.95}.Finish(b.Tag+"|"+group.Key);
                }
            }
        }
        static IEnumerable<Entity> Occurrences(Component[] children,string kind,string gen,string path,string parent,int depth) {
            if(depth>64) throw Invalid("assembly depth");
            foreach(var child in children) {
                var next=path+"/"+Uri.EscapeDataString(child.JournalIdentifier);
                var prototype=child.Prototype as Part;Point3d origin;Matrix3x3 axes;child.GetPosition(out origin,out axes);
                var item=new Entity(kind,child,"Component",gen,new {component=ComponentInfo(child),axes=Axes(axes),prototype=prototype==null?null:prototype.FullPath}){
                    occurrence_path=next,world_point=depth==0?XYZ(origin):null,parent_ref=parent,legacy_ref=ComponentRef(child),
                    created_by_request=child.HasInstanceUserAttribute("AI_REQUEST",NXObject.AttributeType.String,-1)?child.GetInstanceStringUserAttribute("AI_REQUEST",-1):null}.Finish();
                // GetPosition on an occurrence already includes the parent transform.
                // The same world position is in component.position in the original NX1 signature.
                if(depth>0) item.world_point=XYZ(origin);
                yield return item;
                if(kind=="component_occurrence" && !child.IsSuppressed)
                    foreach(var desc in Occurrences(child.GetChildren(),kind,gen,next,item.@ref,depth+1)) yield return desc;
            }
        }
    }
}



