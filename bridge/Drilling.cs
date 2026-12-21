using System;
using System.Linq;
using NXOpen;
using NXOpen.CAM;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static bool HoleTemplate() {return Installed(@"MACH\resource\template_part\metric\hole_making.prt");}
        static void CheckDrillTemplate() {
            if(!HoleTemplate() || !S.CAMSession.GetTemplateSubtypes("hole_making",CAMSession.ObjectSubtype.Tool).Contains("STD_DRILL") ||
                !S.CAMSession.GetTemplateSubtypes("hole_making",CAMSession.ObjectSubtype.Operation).Contains("DRILLING"))
                throw new Fault("CAPABILITY_UNAVAILABLE","hole_making / STD_DRILL / DRILLING","Check NX metric CAM templates");
        }
        // NX 1926 maintains a hidden NXHOLE cylinder on its internal layer, including after CAD updates.
        // Keep the CAM object in NX. Exclude only the matching operation's in-process feature from design queries.
        static Body[] DesignBodies(Part part) {
            var all=part.Bodies.ToArray();
            return all.Where(b=>!DrillHelper(b,part)).ToArray();
        }
        static bool DrillHelper(Body b,Part part) {
            if(b.Layer!=257 || !b.IsBlanked || !b.IsSolidBody || b.IsOccurrence || b.IsConvergentBody ||
                !b.Name.EndsWith("_solid1",StringComparison.OrdinalIgnoreCase) || b.GetFeatures().Length!=0) return false;
            var faces=b.GetFaces();
            if(faces.Length!=3) return false;
            bool drill=faces.Any(f=>f.SolidFaceType==Face.FaceType.Cylindrical),chamfer=faces.Any(f=>f.SolidFaceType==Face.FaceType.Conical);
            bool blind=drill && chamfer;
            if((!drill && !chamfer) || faces.Count(f=>f.SolidFaceType==Face.FaceType.Planar)!=(blind?1:2)) return false;
            // Read persistent operation attributes without starting CAM for a CAD-only query.
            Tag tag=Tag.Null;
            while(true) {
                U.Obj.CycleObjsInPart(part.Tag,NXOpen.UF.UFConstants.UF_machining_operation_type,ref tag);
                if(tag==Tag.Null) return false;
                var op=NXOpen.Utilities.NXObjectManager.Get(tag) as NXObject;
                if(op!=null && Attr(op,"AI_HOLE")!=null && blind==(Attr(op,"AI_BLIND_DEPTH")!=null) &&
                    (drill?Attr(op,"AI_DRILL_DATA"):Attr(op,"AI_CHAMFER_DATA"))!=null && Same(op.Name+"_solid1",b.Name)) return true;
            }
        }
        static void CheckDrillBodies(Body[] before,Session.UndoMarkId mark,string fingerprint) {
            var extra=DesignBodies(P).Where(b=>!before.Any(old=>old.Tag==b.Tag)).ToArray();
            var part=before.Single(x=>x.IsSolidBody && (before.Length==1 || x.GetFaces().Length==8));
            if(extra.Length>0) {
                var copy=extra[0];
                if(extra.Length!=1 || !copy.IsSolidBody || !copy.IsConvergentBody || copy.IsOccurrence || copy.OwningPart.Tag!=P.Tag ||
                    !string.IsNullOrEmpty(copy.Name) || copy.GetFeatures().Length!=0 || copy.GetFaces().Length!=part.GetFaces().Length ||
                    copy.GetFaces().Any(f=>f.SolidFaceType!=Face.FaceType.Convergent) ||
                    Bounds(copy).Zip(Bounds(part),(x,y)=>Math.Abs(x-y)).Any(d=>d>1e-6) ||
                    S.UpdateManager.AddObjectsToDeleteList(new TaggedObject[]{copy})!=0 || S.UpdateManager.DoUpdate(mark)!=0)
                    throw new Fault("CAM_BODY_CHANGED","Unexpected CAM geometry","Review CAM workpiece and NXHOLE geometry");
            }
            if(!DesignBodies(P).Select(b=>b.Tag).SequenceEqual(before.Select(b=>b.Tag)) || fingerprint!=CamFingerprint())
                throw new Fault("CAM_BODY_CHANGED","Drilling changed design bodies","Inspect the workpiece before continuing");
        }
        class DrillSize {
            public double diameter_mm,flute_length_mm,length_mm,point_angle_deg;
            public double tip_mm {get{return ConeDepth(diameter_mm,point_angle_deg);}}
        }
        static DrillSize ReadDrill(CAMSetup setup,NCGroup tool) {
            var drill=tool as Tool;
            if(drill==null || Attr(drill,"AI_DRILL_TOOL")!="STD_DRILL") throw Invalid("STD_DRILL tool");
            Tool.Types kind;Tool.Subtypes type;drill.GetTypeAndSubtype(out kind,out type);
            if(kind!=Tool.Types.Drill || type!=Tool.Subtypes.DrillStandard) throw Invalid("standard drill");
            var b=setup.CAMGroupCollection.CreateDrillStdToolBuilder(drill);
            try {return new DrillSize{diameter_mm=b.TlDiameterBuilder.Value,flute_length_mm=b.TlFluteLnBuilder.Value,
                length_mm=b.TlHeightBuilder.Value,point_angle_deg=b.TlPointAngBuilder.Value};} finally {b.Destroy();}
        }
        static object CreateDrillTool(CAMSetup setup,string id,double diameter,double flute,double length,double angle) {
            CheckDrillTemplate();var groups=setup.CAMGroupCollection;
            if(flute<=ConeDepth(diameter,angle)) throw Invalid("flute length beyond drill point");
            var tool=groups.CreateTool(setup.GetRoot(CAMSetup.View.MachineTool),"hole_making","STD_DRILL",NCGroupCollection.UseDefaultName.False,id);
            var b=groups.CreateDrillStdToolBuilder(tool);
            try {
                b.TlDiameterBuilder.Value=diameter;b.TlHeightBuilder.Value=length;b.TlFluteLnBuilder.Value=flute;b.TlPointAngBuilder.Value=angle;b.Commit();
            } finally {b.Destroy();}
            tool.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);tool.SetUserAttribute("AI_DRILL_TOOL",-1,"STD_DRILL",Update.Option.Now);Stamp(tool);
            var size=ReadDrill(setup,tool);
            if(Math.Abs(size.diameter_mm-diameter)>1e-6 || Math.Abs(size.flute_length_mm-flute)>1e-6 || Math.Abs(size.length_mm-length)>1e-6 ||
                Math.Abs(size.point_angle_deg-angle)>1e-6) throw Invalid("STD_DRILL dimensions");
            return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==tool.Tag),size.diameter_mm,size.length_mm,size.flute_length_mm,size.point_angle_deg,size.tip_mm};
        }
        // 1926's generic CuttingParameters does not expose the drill-specific BottomOffset.
        static HoleDrillingCutParameters DrillParameters(HoleDrillingBuilder b) {
#pragma warning disable 618
            return b.CutParameters;
#pragma warning restore 618
        }
        static Fault DrillMismatch(string detail) {return new Fault("CAM_DRILL_MISMATCH",detail,"Review drill, template MCS, cycle offsets and regenerated path in NX");}
        static object Drilling(JObject a,CAMSetup setup,Session.UndoMarkId mark) {
            Fields(a,"work ref tool target hole rpm feed_mm_min clearance_mm approach_mm breakthrough_mm tolerance_mm");
            var ops=setup.CAMOperationCollection;var groups=setup.CAMGroupCollection;
            if(ops.ToArray().Length!=0) throw new Fault("CAM_SETUP_OCCUPIED","Nonempty CAM setup","Use a fresh setup");
            CheckDrillTemplate();string id=Name(a,"ref"),name=Name(a,"tool"),how;
            if(groups.ToArray().Any(g=>Same(g.Name,id) || Same(Attr(g,"AI_CAM_REF"),id))) throw new Fault("REF_EXISTS",id,"Use a unique operation reference");
            var tools=groups.ToArray().Where(g=>Same(Attr(g,"AI_CAM_REF"),name)).ToArray();
            var part=groups.ToArray().SingleOrDefault(g=>g.Name=="WORKPIECE");
            if(tools.Length>1) throw Ambiguous();
            if(tools.Length==0 || part==null || Attr(part,"AI_SETUP")==null) throw Stale();
            var size=ReadDrill(setup,tools[0]);var gen=Generation();var target=Resolve(Text(a,"target",140),gen,out how);
            var h=Resolve(Text(a,"hole",140),gen,out how);var solid=target.native as Body;
            var feature=h.native as NXOpen.Features.Feature;var before=DesignBodies(P);
            if(target.kind!="body" || solid==null || !solid.IsSolidBody || before.Length!=1 || h.kind!="hole" || feature==null ||
                feature.FeatureType!="SIMPLE HOLE" || h.created_by_request==null || h.direction[2]>-.99999999)
                throw Invalid("one solid and a bridge SIMPLE HOLE along -Z");
            bool blind=Attr(feature,"AI_DRILL")=="blind";
            if(!blind && Attr(feature,"AI_DRILL")!=null) throw Invalid("plain drilled hole");
            var box=Bounds(solid);var wall=feature.GetFaces().Single(f=>f.SolidFaceType==Face.FaceType.Cylindrical);
            var info=JObject.FromObject(h.geometric_size);double d=(double)info["diameter_mm"],height=box[5]-box[2];
            if(Math.Abs(d-size.diameter_mm)>1e-6) throw DrillMismatch("Tool diameter differs from bore");
            double depth=height;
            if(blind) {
                var profile=info["profile"] as JObject;
                if(profile==null || Math.Abs((double)profile["tip_angle_deg"]-size.point_angle_deg)>1e-6) throw DrillMismatch("Blind tip angle differs from drill");
                depth=(double)profile["depth_mm"];
                if(depth+size.tip_mm>=height || !feature.GetFaces().Any(f=>f.SolidFaceType==Face.FaceType.Conical)) throw DrillMismatch("Blind hole bottom");
            }
            var rim=wall.GetEdges().Where(e=>e.SolidEdgeType==Edge.EdgeType.Circular).OrderBy(EdgeHeight).ToArray();
            double removed=Math.PI*d*d/4*(depth+(blind?size.tip_mm/3:0));
            if(wall.GetBody().Tag!=solid.Tag || rim.Length!=2 || rim.Any(e=>Math.Abs(e.GetLength()-Math.PI*d)>1e-5) ||
                Math.Abs(EdgeHeight(rim[0])-(box[5]-depth))>1e-6 || Math.Abs(EdgeHeight(rim[1])-box[5])>1e-6 || Math.Abs(h.world_point[2]-box[5])>1e-6 ||
                solid.GetFaces().Length!=(blind?8:7) || solid.GetFaces().Count(f=>f.SolidFaceType==Face.FaceType.Planar)!=6 ||
                Math.Abs((double)JObject.FromObject(Mass(new[]{solid}))["volume_mm3"]-((box[3]-box[0])*(box[4]-box[1])*height-removed))>1e-4)
                throw Invalid("rectangular plate with a single plain bore");
            double rpm=Number(a["rpm"],"rpm",1,100000),feed=Number(a["feed_mm_min"],"feed_mm_min",1,50000),safe=Number(a["clearance_mm"],"clearance_mm",1,1000);
            double approach=Number(a["approach_mm"],"approach_mm",.1,100),over=Number(a["breakthrough_mm"],"breakthrough_mm",0,20),tol=Number(a["tolerance_mm"],"tolerance_mm",.001,.1);
            if(approach>=safe) throw Invalid("approach below safety plane");
            if(blind && over!=0) throw Invalid("zero breakthrough for blind bore");
            if(depth+over+size.tip_mm>size.flute_length_mm || size.length_mm<size.flute_length_mm)
                throw new Fault("CAM_REACH","Insufficient drill flute length","Include plate, breakthrough and drill tip");
            string fingerprint=CamFingerprint();SetWorkpiece(setup,part,solid,box[5]+safe,0,0);
            var op=ops.Create(groups.ToArray().Single(g=>g.Name=="PROGRAM"),groups.ToArray().Single(g=>g.Name=="MILL_ROUGH"),tools[0],part,
                "hole_making","DRILLING",OperationCollection.UseDefaultName.False,id);
            var b=ops.CreateHoleDrillingBuilder(op);
            try {
                var geo=b.GetFeatureGeometry();geo.InitializeData(false);var set=geo.CreateFeatureSet();
                set.CreateFeature(new NXObject[]{wall});geo.GeometryList.Append(set);
                var cut=DrillParameters(b);
                cut.TopOffset.OffsetType=VerticalPosition.OffsetTypes.Distance;cut.TopOffset.Distance=approach;
                cut.BottomOffset.OffsetType=VerticalPosition.OffsetTypes.Distance;cut.BottomOffset.Distance=over;
                cut.Tolerances.Value0=tol;cut.Tolerances.Value1=tol;
                b.FeedsBuilder.SpindleRpmBuilder.Value=rpm;b.FeedsBuilder.FeedCutBuilder.Unit=FeedRateUnit.PerMinute;b.FeedsBuilder.FeedCutBuilder.Value=feed;b.Commit();
            } finally {b.Destroy();}
            op.SetUserAttribute("AI_HOLE",-1,h.@ref,Update.Option.Now);op.SetUserAttribute("AI_TARGET",-1,target.@ref,Update.Option.Now);
            op.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);op.SetUserAttribute("AI_CAD",-1,fingerprint,Update.Option.Now);Stamp(op);
            if(blind) op.SetUserAttribute("AI_BLIND_DEPTH",-1,Dim(depth),Update.Option.Now);
            op.SetUserAttribute("AI_DRILL_DATA",-1,DrillKey(size,h.world_point,depth,approach,over,safe,rpm,feed,tol),Update.Option.Now);
            setup.GenerateToolPath(new CAMObject[]{op});CheckDrillBodies(before,mark,fingerprint);
            return PathInfo(new JObject{{"ref",id}});
        }
        static string DrillKey(DrillSize s,double[] entry,params double[] data) {
            return Digest(entry.Concat(data).Concat(new[]{s.diameter_mm,s.length_mm,s.flute_length_mm,s.point_angle_deg}).Select(x=>Math.Round(x,6)));
        }
        static object DrillCycle(NXOpen.CAM.Operation op) {
            var setup=CurrentSetup();var drill=ReadDrill(setup,op.GetParent(CAMSetup.View.MachineTool));
            var path=op.GetPath();var e=path.GetFirstEvent();double[] start=null,entry=null;
            if(path.NumberOfToolpathEvents!=3) throw DrillMismatch("Expected a single drill cycle");
            for(int i=0;i<3;i++) {
                CamPathMotionType type;CamPathMotionShapeType shape;
                if(path.IsToolpathEventAMotion(e,out type,out shape)) {
                    if(shape!=CamPathMotionShapeType.Linear) throw DrillMismatch("Motion type");
                    using(var line=path.GetLinearMotion(e)) {
                        if(Math.Abs(line.ToolAxis.Z-1)>1e-9) throw DrillMismatch("Tool axis");
                        if(i==0 && type==CamPathMotionType.Rapid) start=XYZ(line.EndPoint);
                        else if(i==2 && type==CamPathMotionType.Cycle) entry=XYZ(line.EndPoint);
                        else throw DrillMismatch("Cycle sequence");
                    }
                }
                if(i<2) e=e.GetNext();
            }
            if(entry==null || start==null || Math.Abs(start[0]-entry[0])>1e-6 || Math.Abs(start[1]-entry[1])>1e-6) throw DrillMismatch("Cycle position");
            var box=Bounds(DesignBodies(P).Single(x=>x.IsSolidBody));double height=box[5]-box[2],safe=start[2]-entry[2];
            var stored=Attr(op,"AI_BLIND_DEPTH");bool blind=stored!=null;double depth=height;
            if(blind) {
                var holes=Entities("hole",Generation()).ToArray();
                var profile=holes.Length==1?JObject.FromObject(holes[0].geometric_size)["profile"] as JObject:null;
                if(profile==null || profile["depth_mm"]==null || Dim((double)profile["depth_mm"])!=stored ||
                    Math.Abs((double)profile["tip_angle_deg"]-drill.point_angle_deg)>1e-6 || Gap3(holes[0].world_point,entry)>1e-6)
                    throw DrillMismatch("Blind hole geometry changed");
                depth=(double)profile["depth_mm"];
            }
            var b=setup.CAMOperationCollection.CreateHoleDrillingBuilder(op);
            try {
                var cut=DrillParameters(b);double approach=cut.TopOffset.Distance,over=cut.BottomOffset.Distance,tol=cut.Tolerances.Value0;
                double feed=b.FeedsBuilder.FeedCutBuilder.Value,rpm=b.FeedsBuilder.SpindleRpmBuilder.Value;
                if(b.CycleTable.CycleType!="Drill" || b.GetToolDrivePoint()!="SYS_CL_TIP" || b.FeedsBuilder.FeedCutBuilder.Unit!=FeedRateUnit.PerMinute ||
                    cut.TopOffset.OffsetType!=VerticalPosition.OffsetTypes.Distance || cut.BottomOffset.OffsetType!=VerticalPosition.OffsetTypes.Distance ||
                    Math.Abs(cut.Tolerances.Value1-tol)>1e-6 || Attr(op,"AI_DRILL_DATA")!=DrillKey(drill,entry,depth,approach,over,safe,rpm,feed,tol))
                    throw DrillMismatch("Cycle, tool, position, tolerance, feed, spindle or offsets changed");
                double tipDepth=depth+over+drill.tip_mm,travel=op.GetToolpathCuttingLength();
                if(blind && (over!=0 || tipDepth>=height || Math.Abs(travel-2*(approach+tipDepth))>1e-5)) {
                    var error=DrillMismatch("Blind cycle travel or bottom clearance");
                    error.Error["nx_cut_travel_mm"]=travel;error.Error["expected_mm"]=2*(approach+tipDepth);throw error;
                }
                if(Math.Abs(travel-2*(approach+tipDepth))>1e-5 || Math.Abs(op.GetToolpathLength()-2*(safe+tipDepth))>1e-5 ||
                    Math.Abs(op.GetToolpathCuttingTime()*feed-travel/2)>1e-5 || tipDepth>drill.flute_length_mm+1e-6) throw DrillMismatch("Travel, time or reach");
                return new {hole_at_creation=Attr(op,"AI_HOLE"),entry_mm=entry,rapid_mm=start,through_depth_mm=blind?(double?)null:height,approach_mm=approach,breakthrough_mm=over,
                    kind=blind?"blind":"through",straight_depth_mm=depth,bottom_web_mm=blind?(double?)(height-tipDepth):null,
                    clearance_mm=safe,tolerance_mm=tol,rpm,feed_mm_min=feed,drill,calculated_tip_depth_mm=tipDepth,nx_cut_travel_mm=travel,
                    nx_cut_time=op.GetToolpathCuttingTime(),flute_reach_ok=true,depth_basis="Straight wall plus bottom offset and conical point, checked against NX round-trip travel. Cycle event is the entry."};
            } finally {b.Destroy();}
        }
    }
}
