using System;
using System.Linq;
using NXOpen;
using NXOpen.CAM;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static Fault ChamferMismatch(string why) {
            return new Fault("CAM_CHAMFER_MISMATCH",why,"Check the 90 degree countersink, coaxial pilot stock, cutter and path in NX");
        }
        static void ChamferTemplate() {
            if(!HoleTemplate() || !S.CAMSession.GetTemplateSubtypes("hole_making",CAMSession.ObjectSubtype.Tool).Contains("CHAMFER_MILL") ||
                !S.CAMSession.GetTemplateSubtypes("hole_making",CAMSession.ObjectSubtype.Operation).Contains("HOLE_CHAMFER_MILLING"))
                throw new Fault("CAPABILITY_UNAVAILABLE","CHAMFER_MILL / HOLE_CHAMFER_MILLING","Check the metric hole_making template");
        }
        class ChamferSize {
            public double diameter_mm,chamfer_length_mm,length_mm,flute_length_mm,taper_deg;
        }
        static ChamferSize ReadChamferTool(CAMSetup setup,NCGroup group) {
            var tool=group as Tool;
            if(tool==null || Attr(tool,"AI_CHAMFER_TOOL")!="CHAMFER_MILL") throw Invalid("CHAMFER_MILL tool");
            Tool.Types kind;Tool.Subtypes shape;tool.GetTypeAndSubtype(out kind,out shape);
            if(kind!=Tool.Types.Mill || shape!=Tool.Subtypes.MillChamfer) throw Invalid("chamfer tool subtype");
            var b=setup.CAMGroupCollection.CreateMillToolBuilder(tool);
            try {
                if(Math.Abs(b.TlTaperAngBuilder.Value-45)>1e-6 || Math.Abs(b.TlLowCorRadBuilder.Value)>1e-6 || Math.Abs(b.TlTipAngBuilder.Value)>1e-6)
                    throw ChamferMismatch("45 degree flat tip tool required");
                return new ChamferSize{diameter_mm=b.TlDiameterBuilder.Value,chamfer_length_mm=b.ChamferLengthBuilder.Value,
                    length_mm=b.TlHeightBuilder.Value,flute_length_mm=b.TlFluteLnBuilder.Value,taper_deg=b.TlTaperAngBuilder.Value};
            } finally {b.Destroy();}
        }
        static object CreateChamferTool(CAMSetup setup,string id,double diameter,double flute,double length,double chamfer) {
            ChamferTemplate();if(chamfer>=diameter/2 || chamfer>flute) throw Invalid("chamfer length below radius and within flute");
            var groups=setup.CAMGroupCollection;
            var tool=groups.CreateTool(setup.GetRoot(CAMSetup.View.MachineTool),"hole_making","CHAMFER_MILL",NCGroupCollection.UseDefaultName.False,id);
            var b=groups.CreateMillToolBuilder(tool);
            try {
                b.ChamferLengthBuilder.Value=chamfer;b.TlDiameterBuilder.Value=diameter;b.TlHeightBuilder.Value=length;b.TlFluteLnBuilder.Value=flute;
                b.TlTaperAngBuilder.Value=45;b.Commit();
            } finally {b.Destroy();}
            tool.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);tool.SetUserAttribute("AI_CHAMFER_TOOL",-1,"CHAMFER_MILL",Update.Option.Now);Stamp(tool);
            var size=ReadChamferTool(setup,tool);
            if(Math.Abs(diameter-size.diameter_mm)>1e-6 || Math.Abs(chamfer-size.chamfer_length_mm)>1e-6 ||
                Math.Abs(length-size.length_mm)>1e-6 || Math.Abs(flute-size.flute_length_mm)>1e-6) throw ChamferMismatch("Cutter dimensions changed");
            return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==tool.Tag),size.diameter_mm,size.chamfer_length_mm,size.length_mm,size.flute_length_mm,size.taper_deg};
        }
        static string ChamferKey(ChamferSize size,double[] entry,params double[] parameters) {
            return Digest(entry.Concat(parameters).Concat(new[]{size.diameter_mm,size.chamfer_length_mm,size.flute_length_mm,size.length_mm}).Select(v=>Math.Round(v,6)));
        }
        static object ChamferMilling(JObject a,CAMSetup setup,Session.UndoMarkId mark) {
            Fields(a,"work ref tool target stock hole clearance_mm rpm feed_mm_min tolerance_mm");
            var ops=setup.CAMOperationCollection;var groups=setup.CAMGroupCollection;
            if(ops.ToArray().Length!=0) throw new Fault("CAM_SETUP_OCCUPIED","Nonempty CAM setup","Use a fresh setup");
            ChamferTemplate();string id=Name(a,"ref"),name=Name(a,"tool"),how;
            var tools=groups.ToArray().Where(g=>Same(Attr(g,"AI_CAM_REF"),name)).ToArray();
            if(groups.ToArray().Any(g=>Same(g.Name,id) || Same(Attr(g,"AI_CAM_REF"),id))) throw new Fault("REF_EXISTS",id,"Use a unique operation reference");
            var part=groups.ToArray().SingleOrDefault(g=>g.Name=="WORKPIECE");
            if(tools.Length>1) throw Ambiguous();
            if(tools.Length==0 || part==null || Attr(part,"AI_SETUP")==null) throw Stale();
            var size=ReadChamferTool(setup,tools[0]);var gen=Generation();var target=Resolve(Text(a,"target",140),gen,out how);
            var raw=Resolve(Text(a,"stock",140),gen,out how);var hole=Resolve(Text(a,"hole",140),gen,out how);
            var solid=target.native as Body;var stock=raw.native as Body;var feature=hole.native as NXOpen.Features.Feature;
            var before=DesignBodies(P);
            if(before.Length!=2 || target.kind!="body" || raw.kind!="body" || solid.Tag==stock.Tag || !solid.IsSolidBody || !stock.IsSolidBody ||
                hole.kind!="hole" || hole.created_by_request==null || Attr(feature,"AI_DRILL")!="countersink" || hole.direction[2]>-.99999999)
                throw Invalid("two distinct solids and a bridge countersink along -Z");
            var cones=feature.GetFaces().Where(f=>f.SolidFaceType==Face.FaceType.Conical && f.GetBody().Tag==solid.Tag).ToArray();
            var pilots=stock.GetFeatures().Where(f=>f.FeatureType=="SIMPLE HOLE" && Attr(f,"AI_REQUEST")!=null && Attr(f,"AI_DRILL")==null).ToArray();
            if(cones.Length!=1 || pilots.Length!=1 || stock.GetFaces().Length!=7 || solid.GetFaces().Length!=8 ||
                new[]{stock,solid}.Any(b=>b.GetFaces().Count(f=>f.SolidFaceType==Face.FaceType.Planar)!=6)) throw Invalid("single countersink and pre-drilled plate");
            var pilot=HoleEntity(pilots[0],gen);var box=Bounds(solid);double height=box[5]-box[2];
            var edges=cones[0].GetEdges().Where(e=>e.SolidEdgeType==Edge.EdgeType.Circular).OrderBy(EdgeHeight).ToArray();
            if(edges.Length!=2 || pilot.direction[2]>-.99999999 || Bounds(stock).Zip(box,(x,y)=>Math.Abs(x-y)).Any(d=>d>1e-6) ||
                pilot.world_point.Zip(hole.world_point,(x,y)=>Math.Abs(x-y)).Any(d=>d>1e-6) || Math.Abs(hole.world_point[2]-box[5])>1e-6)
                throw ChamferMismatch("Plate or pilot location mismatch");
            double r=edges[0].GetLength()/(2*Math.PI),outer=edges[1].GetLength()/(2*Math.PI),depth=outer-r;
            double volume=((box[3]-box[0])*(box[4]-box[1])-Math.PI*r*r)*height,removed=Math.PI*depth*depth*(r+depth/3);
            if(depth<=0 || Math.Abs(EdgeHeight(edges[1])-box[5])>1e-6 || Math.Abs(EdgeHeight(edges[0])+depth-box[5])>1e-6 ||
                new[]{hole,pilot}.Any(h=>Math.Abs((double)JObject.FromObject(h.geometric_size)["diameter_mm"]-2*r)>1e-6) ||
                Math.Abs((double)JObject.FromObject(Mass(new[]{stock}))["volume_mm3"]-volume)>1e-4 ||
                Math.Abs((double)JObject.FromObject(Mass(new[]{solid}))["volume_mm3"]-volume+removed)>1e-4) throw ChamferMismatch("Pilot diameter, angle or material volume mismatch");
            double rpm=Number(a["rpm"],"rpm",1,100000),feed=Number(a["feed_mm_min"],"feed_mm_min",1,50000);
            double safe=Number(a["clearance_mm"],"clearance_mm",1,1000),tol=Number(a["tolerance_mm"],"tolerance_mm",.001,.1);
            if(size.diameter_mm>=2*r || size.chamfer_length_mm<=depth || size.chamfer_length_mm>=height || size.chamfer_length_mm>size.flute_length_mm ||
                size.chamfer_length_mm>=size.diameter_mm/2) throw new Fault("CAM_REACH","Chamfer cutter does not fit","Choose a diameter below the pilot and taper length exceeding the chamfer depth");
            string fingerprint=CamFingerprint();SetWorkpiece(setup,part,solid,box[5]+safe,0,0,stock);
            var op=ops.Create(groups.ToArray().Single(g=>g.Name=="PROGRAM"),groups.ToArray().Single(g=>g.Name=="MILL_ROUGH"),tools[0],part,
                "hole_making","HOLE_CHAMFER_MILLING",OperationCollection.UseDefaultName.False,id);
            var builder=ops.CreateChamferMillingBuilder(op);
            try {
                var geo=builder.GetFeatureGeometry();geo.InitializeData(false);var set=geo.CreateFeatureSet();set.CreateFeature(new NXObject[]{cones[0]});geo.GeometryList.Append(set);
                builder.ChamferReference=ChamferMillingBuilder.ChamferReferenceType.MinDiameter;builder.ChamferOffset=0;
                builder.CuttingParameters.Tolerances.Value0=tol;builder.CuttingParameters.Tolerances.Value1=tol;
                builder.FeedsBuilder.SpindleRpmBuilder.Value=rpm;builder.FeedsBuilder.FeedCutBuilder.Unit=FeedRateUnit.PerMinute;builder.FeedsBuilder.FeedCutBuilder.Value=feed;builder.Commit();
            } finally {builder.Destroy();}
            op.SetUserAttribute("AI_HOLE",-1,hole.@ref,Update.Option.Now);op.SetUserAttribute("AI_TARGET",-1,target.@ref,Update.Option.Now);
            op.SetUserAttribute("AI_STOCK",-1,raw.@ref,Update.Option.Now);op.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);
            op.SetUserAttribute("AI_CAD",-1,fingerprint,Update.Option.Now);Stamp(op);
            op.SetUserAttribute("AI_CHAMFER_DATA",-1,ChamferKey(size,hole.world_point,outer,safe,rpm,feed,tol),Update.Option.Now);
            setup.GenerateToolPath(new CAMObject[]{op});CheckDrillBodies(before,mark,fingerprint);
            return PathInfo(new JObject{{"ref",id}});
        }
        static object ChamferPath(NXOpen.CAM.Operation op) {
            var setup=CurrentSetup();var size=ReadChamferTool(setup,op.GetParent(CAMSetup.View.MachineTool));
            var path=op.GetPath();if(path.NumberOfToolpathEvents!=13) throw ChamferMismatch("Unexpected path structure");
            var e=path.GetFirstEvent();double[] start=null,entry=null,previous=null;double radius=0,z=0;
            for(int i=0;i<13;i++) {
                CamPathMotionType m;CamPathMotionShapeType shape;
                if(!path.IsToolpathEventAMotion(e,out m,out shape)) throw ChamferMismatch("Missing motion");
                if(i<3 || i>=11) {
                    if(shape!=CamPathMotionShapeType.Linear) throw ChamferMismatch("Approach or departure");
                    using(var line=path.GetLinearMotion(e)) {
                        var p=XYZ(line.EndPoint);
                        if(i==0) start=p;
                        if(i==1) entry=p;
                        if(Math.Abs(line.ToolAxis.Z-1)>1e-8 || Math.Abs(p[0]-start[0])+Math.Abs(p[1]-start[1])>1e-6 ||
                            (i==0 && m!=CamPathMotionType.Rapid) || (i==1 && m!=CamPathMotionType.Approach) ||
                            (i==2 && (m!=CamPathMotionType.Engage || Math.Abs(p[2]-entry[2]+size.chamfer_length_mm)>1e-6)) ||
                            (i==11 && (m!=CamPathMotionType.Retract || Math.Abs(p[2]-entry[2])>1e-6)) ||
                            (i==12 && (m!=CamPathMotionType.Departure || Math.Abs(p[2]-start[2])>1e-6))) throw ChamferMismatch("Axial motion");
                        if(i==2) z=p[2];previous=p;
                    }
                } else {
                    using(var arc=shape==CamPathMotionShapeType.Circular?path.GetCircularMotion(e):null) {
                        if(arc==null || Math.Abs(arc.ToolAxis.Z-1)>1e-8 || Math.Abs(arc.ArcAxis.Z-1)>1e-8) throw ChamferMismatch("Arc axis");
                        var p=XYZ(arc.EndPoint);var center=XYZ(arc.ArcCenter);if(i==3) radius=arc.ArcRadius*2;
                        bool cut=i>=5 && i<=8;double r=cut?radius:radius/2;
                        if(m!=(cut?CamPathMotionType.Cut:i<5?CamPathMotionType.Engage:CamPathMotionType.Retract) || r<=0 ||
                            Math.Abs(arc.ArcRadius-r)>1e-6 || Math.Abs(center[0]-entry[0]-(cut?0:r))>1e-6 || Math.Abs(center[1]-entry[1])>1e-6 ||
                            Math.Abs(center[2]-z)+Math.Abs(p[2]-z)>1e-6 || Math.Abs(p[0]-center[0]+previous[1]-center[1])>1e-6 ||
                            Math.Abs(p[1]-center[1]-previous[0]+center[0])>1e-6) throw ChamferMismatch("Expected tangent quarter circles and one full cutting circle");
                        previous=p;
                    }
                }
                if(i<12) e=e.GetNext();
            }
            var builder=setup.CAMOperationCollection.CreateChamferMillingBuilder(op);
            try {
                double rpm=builder.FeedsBuilder.SpindleRpmBuilder.Value,feed=builder.FeedsBuilder.FeedCutBuilder.Value,tol=builder.CuttingParameters.Tolerances.Value0;
                double outer=radius+size.diameter_mm/2,safe=start[2]-entry[2],travel=2*size.chamfer_length_mm+3*Math.PI*radius;
                if(builder.DrivePoint!="SYS_OD_TIP" || builder.ChamferReference!=ChamferMillingBuilder.ChamferReferenceType.MinDiameter ||
                    Math.Abs(builder.ChamferOffset)>1e-6 || builder.FeedsBuilder.FeedCutBuilder.Unit!=FeedRateUnit.PerMinute ||
                    Math.Abs(builder.CuttingParameters.Tolerances.Value1-tol)>1e-6 || Math.Abs(op.GetToolpathLength()-2*safe-travel)>1e-5 ||
                    Math.Abs(op.GetToolpathCuttingLength()-travel)>1e-5 || Attr(op,"AI_CHAMFER_DATA")!=ChamferKey(size,entry,outer,safe,rpm,feed,tol))
                    throw ChamferMismatch("Cutter, feed, tolerance, circle diameter or path length changed");
                return new {tool=size,hole_at_creation=Attr(op,"AI_HOLE"),stock_at_creation=Attr(op,"AI_STOCK"),rpm,feed_mm_min=feed,tolerance_mm=tol,
                    entry_mm=entry,clearance_mm=safe,cut_z_mm=z,cut_radius_mm=radius,cut_arcs=4,outer_diameter_mm=2*outer,flute_reach_ok=true,
                    stock_type="FromGeometry",nx_cut_travel_mm=op.GetToolpathCuttingLength()};
            } finally {builder.Destroy();}
        }
    }
}
