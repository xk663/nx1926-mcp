using System;
using System.Linq;
using System.Collections.Generic;
using NXOpen;
using NXOpen.CAM;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static bool Licensed(string name) {
            try {return S.LicenseManager.CheckPresence(name);}
            catch(NXException ex) {throw new Fault("CAPABILITY_UNAVAILABLE",ex.Message,"Check NX license service for "+name);}
        }
        static bool Installed(string relative) {
            var root=Environment.GetEnvironmentVariable("UGII_BASE_DIR");
            return !string.IsNullOrEmpty(root) && System.IO.File.Exists(System.IO.Path.Combine(root,relative));
        }
        static object ModuleStatus(string op,JObject a) {
            Fields(a,"");
            if(op=="cam_capabilities") {
                bool license=Licensed("cam_base"),template=Installed(@"MACH\resource\template_part\metric\mill_planar.prt");
                if(!license || !template) throw new Fault("CAPABILITY_UNAVAILABLE",!license?"cam_base":"mill_planar.prt","Check NX CAM license and metric milling templates");
                return new {cam_base=license,mill_planar=template,session_initialized=S.IsCamSessionInitialized(),
                    api=typeof(CAMSetup).FullName,operations=CamOps,toolpath="CAVITY_MILL",hole_making=HoleTemplate(),toolpath_types=new[]{"CAVITY_MILL","FLOOR_FACING","ZLEVEL_PROFILE_STEEP"}.Concat(HoleTemplate()?new[]{"DRILLING","HOLE_CHAMFER_MILLING"}:new string[0]).ToArray(),verification="GougeAndHolderCollisions",postprocessing=false,
                    drilling_kinds=HoleTemplate()?new[]{"through","blind"}:new string[0],
                    remaining_stock=Installed(@"MACH\resource\template_part\metric\mill_contour.prt"),remaining_stock_method="single operation, 3D IPW and facet center sampling"};
            }
            bool fem=Licensed("nx_masterfem"),sim=Licensed("nx_design_sim"),solver=Installed(@"NXNASTRAN\bin\nastran.exe");
            if((!fem && !sim) || !solver) throw new Fault("CAPABILITY_UNAVAILABLE",!solver?"NX Nastran":"nx_masterfem or nx_design_sim","Check Simcenter installation and solver license");
            return new {nx_masterfem=fem,nx_design_sim=sim,nastran_executable=solver,solver_license="checked on solve",
                fem_metric_template=Installed(@"SIMULATION\templates\FemNxNastranMetric.fem"),mesh_type="CTETRA(4)",mesh_resets_undo=true,
                mesh_loads=new[]{"force","displacement","pressure","gravity"},
                api=typeof(NXOpen.CAE.SimPart).FullName,material_library=Installed(@"UGII\materials\physicalmateriallibrary.xml"),static_solution="SOL 101 CQUAD4 plate"};
        }
        static CAMSetup CurrentSetup() {
            if(!S.IsCamSessionInitialized()) return null;
            Tag setup;U.Setup.AskSetup(out setup);return setup==Tag.Null?null:P.CAMSetup;
        }
        // UF can see persisted setups before the first CAM call in a new NX process.
        // Context guards must not rely on CAM session initialization or take a license.
        static bool HasCamSetup() {
            Tag saved=Tag.Null;
            U.Obj.CycleObjsInPart(P.Tag,NXOpen.UF.UFConstants.UF_machining_setup_type,ref saved);
            return saved!=Tag.Null || CurrentSetup()!=null;
        }
        static CAMSetup ReadCamSetup() {
            var setup=CurrentSetup();
            if(setup!=null || !HasCamSetup()) return setup;
            if(!S.IsCamSessionInitialized()) {
                if(!Licensed("cam_base")) throw new Fault("CAPABILITY_UNAVAILABLE","cam_base","Check the NX CAM license to inspect saved CAM objects");
                S.CreateCamSession();
            }
            setup=CurrentSetup();
            if(setup==null) throw new Fault("CAPABILITY_UNAVAILABLE","Saved setup unavailable","Check CAM initialization and the active part");
            return setup;
        }
        static IEnumerable<Entity> CamEntities(string gen) {
            var setup=ReadCamSetup();if(setup==null) yield break;
            foreach(var group in setup.CAMGroupCollection.ToArray()) {
                var id=Attr(group,"AI_CAM_REF");
                yield return new Entity("cam_object",group,group.GetType().Name,gen,new {name=group.Name,ai_ref=id}){
                    legacy_ref=id,created_by_request=Attr(group,"AI_REQUEST")}.Finish();
            }
            foreach(var operation in setup.CAMOperationCollection.ToArray()) {
                yield return new Entity("cam_object",operation,operation.GetType().Name,gen,new {name=operation.Name,
                    cad_changed=Attr(operation,"AI_CAD")==null?(bool?)null:Attr(operation,"AI_CAD")!=CamFingerprint(),status=operation.GetStatus().ToString(),has_path=operation.AskPathExists()}){legacy_ref=Attr(operation,"AI_CAM_REF"),created_by_request=Attr(operation,"AI_REQUEST")}.Finish();
            }
        }
        static string CamFingerprint() {
            return Digest(DesignBodies(P).Where(b=>b.IsSolidBody).Select(b=>new {geometry=BodySize(b),volume=JObject.FromObject(Mass(new[]{b}))["volume_mm3"].Value<double>().ToString("G12",System.Globalization.CultureInfo.InvariantCulture)}));
        }
        static NXOpen.CAM.Operation CurrentPath(JObject a) {
            Fields(a,"work ref");var id=Name(a,"ref");
            var setup=ReadCamSetup();if(setup==null) throw Stale();
            var candidates=setup.CAMOperationCollection.ToArray().Where(o=>Same(Attr(o,"AI_CAM_REF"),id)).ToArray();
            if(candidates.Length>1) throw new Fault("REFERENCE_AMBIGUOUS",id,"Review duplicated operations in NX");
            if(candidates.Length==0 || Attr(candidates[0],"AI_TARGET")==null || Attr(candidates[0],"AI_REQUEST")==null) throw Stale();
            var operation=candidates[0];
            if(Attr(operation,"AI_CAD")!=CamFingerprint()) throw new Fault("CAM_STALE",id,"CAD changed. Review stock, tool and clearance and regenerate in a fresh setup");
            if(!operation.AskPathExists()) throw new Fault("CAM_PATH_MISSING",id,"Inspect NX generation messages and machining geometry");
            var path=operation.GetPath();
            if(path.NumberOfToolpathEvents<=0 || operation.GetToolpathLength()<=0) throw Invalid("nonempty toolpath");
            return operation;
        }
        static object ContourCuts(NXOpen.CAM.Operation op) {
            var path=op.GetPath();int count=path.NumberOfToolpathEvents;
            var box=Bounds(DesignBodies(P).Single(b=>b.IsSolidBody));
            double depth=op.GetRealUserAttribute("AI_CUT_DEPTH",-1),offset=op.GetRealUserAttribute("AI_CUT_OFFSET",-1);
            int expected=(int)Math.Round((box[5]-box[2])/depth);
            var pts=new List<double[]>();var levels=new HashSet<double>();
            if(count>100000 || expected<1 || expected>128) throw Invalid("contour event limit");
            var e=path.GetFirstEvent();
            for(int i=0;i<count;i++) {
                CamPathMotionType motion;CamPathMotionShapeType shape;
                if(path.IsToolpathEventAMotion(e,out motion,out shape) && shape==CamPathMotionShapeType.Linear &&
                   (motion==CamPathMotionType.Cut || motion==CamPathMotionType.FirstCut || motion==CamPathMotionType.SideCut)) {
                    using(var line=path.GetLinearMotion(e)) {
                        var pt=XYZ(line.EndPoint);pts.Add(pt);levels.Add(Math.Round(pt[2],6));
                    }
                }
                if(path.IsLastEvent(e)) break;
                e=e.GetNext();
            }
            var layers=pts.GroupBy(pt=>Math.Round(pt[2],6)).OrderBy(g=>g.Key).ToArray();
            if(layers.Length!=expected || layers.Where((layer,i)=>Math.Abs(layer.Key-(box[2]+i*depth))>1e-5 ||
                Enumerable.Range(0,2).Any(axis=>Math.Abs(layer.Min(pt=>pt[axis])-box[axis]+offset)>1e-4 ||
                    Math.Abs(layer.Max(pt=>pt[axis])-box[axis+3]-offset)>1e-4)).Any())
                throw new Fault("CAM_CONTOUR_MISMATCH","Cut levels or XY limits differ from wall offsets","Review MCS, depth, tool diameter and stock");
            return new {linear_cut_endpoints=pts.Count,level_count=levels.Count,levels_mm=levels.OrderBy(z=>z).ToArray(),depth_mm=depth,offset_mm=offset,
                wall_refs_at_creation=Enumerable.Range(0,4).Select(i=>Attr(op,"AI_WALL_"+i)).ToArray(),
                min=Enumerable.Range(0,3).Select(k=>pts.Min(pt=>pt[k])).ToArray(),max=Enumerable.Range(0,3).Select(k=>pts.Max(pt=>pt[k])).ToArray()};
        }
        // Opening a hole builder in 1926 may dirty a saved part even without Commit.
        // Scope the temporary builder to a private undo mark and return detached values only.
        static object ReadHolePath(NXOpen.CAM.Operation op) {
            var mark=S.SetUndoMark(Session.MarkVisibility.Invisible,"Inspect drilling cycle");
            try {return Attr(op,"AI_CHAMFER_DATA")!=null?ChamferPath(op):DrillCycle(op);}
            finally {S.UndoToMark(mark,null);S.DeleteUndoMark(mark,null);}
        }
        static object PathInfo(JObject a) {
            var operation=CurrentPath(a);var path=operation.GetPath();
            return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==operation.Tag),status=operation.GetStatus().ToString(),
                drilling=Attr(operation,"AI_DRILL_DATA")==null?null:ReadHolePath(operation),
                chamfer=Attr(operation,"AI_CHAMFER_DATA")==null?null:ReadHolePath(operation),
                contour=Attr(operation,"AI_CONTOUR")==null?null:ContourCuts(operation),
                cut_face_at_creation=Attr(operation,"AI_CUT_FACE"),events=path.NumberOfToolpathEvents,length_mm=operation.GetToolpathLength(),time_nx=operation.GetToolpathTime(),
                nx_gouge_check_status=operation.GougeCheckStatus,verification_performed_by_query=false,
                target_at_creation=Attr(operation,"AI_TARGET"),collision="not_checked",gouge="not_checked",remaining_stock="not_checked",nc_output=false};
        }
        static bool CamBox(Body body,double[] box,bool copy=false) {
            var faces=body.GetFaces();var bounds=Bounds(body);
            if(faces.Length!=6 || faces.Any(f=>f.SolidFaceType!=(copy?Face.FaceType.Convergent:Face.FaceType.Planar)) || body.GetEdges().Length!=12 ||
                bounds.Zip(box,(x,y)=>Math.Abs(x-y)).Any(d=>d>1e-6)) return false;
            double volume=(box[3]-box[0])*(box[4]-box[1])*(box[5]-box[2]);
            return Math.Abs((double)JObject.FromObject(Mass(new[]{body}))["volume_mm3"]-volume)<volume*1e-9;
        }
        // NX 1926 may leave a temporary convergent solid (facing) or a single convergent sheet (contouring).
        // Only handle a new object from this synchronous call. Never touch a pre-existing body.
        static void CheckFaceBodies(Body[] before,Session.UndoMarkId mark,string fingerprint,bool contour) {
            var after=DesignBodies(P);var extra=after.Where(b=>!before.Any(old=>old.Tag==b.Tag)).ToArray();
            if(extra.Length!=0) {
                var original=before.Single(b=>b.IsSolidBody);
                var temp=extra[0];var box=Bounds(original);
                bool expected=contour?!temp.IsSolidBody && temp.GetFaces().Length==1 && temp.GetFaces()[0].SolidFaceType==Face.FaceType.Convergent &&
                    Bounds(temp).Zip(box,(x,y)=>Math.Abs(x-y)).All(d=>d<1e-6):temp.IsSolidBody && CamBox(temp,box,true);
                if(extra.Length!=1 || !expected || extra[0].GetFeatures().Length!=0 || extra[0].IsOccurrence ||
                    extra[0].OwningPart.Tag!=P.Tag || !string.IsNullOrEmpty(extra[0].Name) || !after.Any(b=>b.Tag==original.Tag) ||
                    !CamBox(original,box) ||
                    S.UpdateManager.AddObjectsToDeleteList(new TaggedObject[]{extra[0]})!=0 || S.UpdateManager.DoUpdate(mark)!=0)
                    throw new Fault("CAM_BODY_CHANGED","Unexpected CAM geometry","Check the workpiece and template before generating a path");
            }
            if(!new HashSet<Tag>(DesignBodies(P).Select(b=>b.Tag)).SetEquals(before.Select(b=>b.Tag)) || fingerprint!=CamFingerprint())
                throw new Fault("CAM_BODY_CHANGED","Workpiece changed during CAM operation","Inspect the original and generated bodies");
        }
        static object VerifyPath(JObject a,Session.UndoMarkId mark) {
            Fields(a,"work ref fixtures");
            var operation=CurrentPath(new JObject{{"ref",Name(a,"ref")}});
            var assembly=OperationTool(operation);
            if(assembly!=null && operation.GetStatus()==CAMObject.Status.Regen) throw new Fault("CAM_STALE","Library toolpath needs regeneration");
            var fixtures=a["fixtures"]==null?null:FixtureCheck(operation,assembly,a["fixtures"] as JArray);
            if(Attr(operation,"AI_CONTOUR")!=null) ContourCuts(operation);
            bool drilling=Attr(operation,"AI_HOLE")!=null;
            if(drilling) ReadHolePath(operation);
            var before=DesignBodies(P);var facing=Attr(operation,"AI_CUT_FACE")!=null;
            const GougeCheckResults.Option option=GougeCheckResults.Option.GougeAndHolderCollisions;
            using(var result=operation.PerformGougeCheck(option)) {
                if(drilling) CheckDrillBodies(before,mark,Attr(operation,"AI_CAD"));
                if(facing || Attr(operation,"AI_CONTOUR")!=null) CheckFaceBodies(before,mark,Attr(operation,"AI_CAD"),!facing);
                if(result==null || result.GougeOption!=option || result.NumberGouges<0 || result.NumberHolderCollisions<0)
                    throw new Fault("CAM_CHECK_INCOMPLETE","No complete check result","Check operation and license in NX");
                return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==operation.Tag),
                    option=result.GougeOption.ToString(),gouges=result.NumberGouges,holder_collisions=result.NumberHolderCollisions,
                    nx_gouge_check_status=operation.GougeCheckStatus,remaining_stock="not_checked",nc_output=false,
                    library_tool=assembly,fixture_screen=fixtures,
                    scope=assembly==null?"NX operation geometry only. Production holder, fixtures and machine not verified. Zero counts do not authorize machining.":
                        "NX gouge and holder counts cover operation geometry with the recorded library holder. Separate fixture bounds can overreport. Verify actual stickout, clamping and machine before use."};
            }
        }
        static void SetWorkpiece(CAMSetup setup,NCGroup part,Body solid,double planeZ,double top,double side,Body stock=null) {
            var groups=setup.CAMGroupCollection;
            var mcs=groups.CreateMillOrientGeomBuilder(groups.ToArray().Single(g=>g.Name=="MCS_MAIN"));
            try {
                var clearance=mcs.TransferClearanceBuilder;
                clearance.ClearanceType=NcmClearanceBuilder.ClearanceTypes.Plane;
                clearance.PlaneXform=P.Planes.CreatePlane(new Point3d(0,0,planeZ),new Vector3d(0,0,1),SmartObject.UpdateOption.WithinModeling);
                mcs.Commit();
            } finally {mcs.Destroy();}
            var geom=groups.CreateMillGeomBuilder(part);
            try {
                var geo=geom.PartGeometry;geo.InitializeData(false);var gs=geo.CreateGeometrySet();
                gs.ScCollector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleBodyDumb(new[]{solid})},false);geo.GeometryList.Append(gs);
                var blank=geom.BlankGeometry;
                if(stock!=null) {
                    blank.BlankDefinitionType=GeometryGroup.BlankDefinitionTypes.FromGeometry;blank.InitializeData(false);
                    var set=blank.CreateGeometrySet();set.ScCollector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleBodyDumb(new[]{stock})},false);
                    blank.GeometryList.Append(set);
                } else {
                blank.BlankDefinitionType=GeometryGroup.BlankDefinitionTypes.AutoBlock;
                blank.AutoBlockOffsetPositiveZ=top;blank.AutoBlockOffsetNegativeZ=0;blank.AutoBlockOffsetNegativeX=blank.AutoBlockOffsetPositiveX=side;
                blank.AutoBlockOffsetNegativeY=blank.AutoBlockOffsetPositiveY=side;
                }
                geom.Commit();
            } finally {geom.Destroy();}
        }
        static object Milling(JObject a,CAMSetup setup,bool facing,Session.UndoMarkId mark,bool contour=false) {
            Fields(a,"work ref tool target stock_top_mm depth_mm rpm feed_mm_min allowance_mm tolerance_mm clearance_mm"+(facing?" face":contour?" faces stock_side_mm":""));
            var groups=setup.CAMGroupCollection;var ops=setup.CAMOperationCollection;
            if(ops.ToArray().Length!=0) throw new Fault("CAM_SETUP_OCCUPIED","Only new setups without operations are supported","Do not alter an existing CAM program");
            string id=Name(a,"ref"),toolName=Name(a,"tool"),how;
            var target=Resolve(Text(a,"target",140),Generation(),out how);var solid=target.native as Body;
            if(target.kind!="body" || !solid.IsSolidBody || DesignBodies(P).Count(x=>x.IsSolidBody)!=1) throw Invalid("single solid");
            var part=groups.ToArray().SingleOrDefault(g=>g.Name=="WORKPIECE");var tool=groups.ToArray().SingleOrDefault(g=>Same(Attr(g,"AI_CAM_REF"),toolName));
            if(part==null || tool==null || Attr(part,"AI_SETUP")==null) throw Stale();
            double top=Number(a["stock_top_mm"],"stock_top_mm",.01,100),depth=Number(a["depth_mm"],"depth_mm",.01,100),rpm=Number(a["rpm"],"rpm",1,100000);
            double feed=Number(a["feed_mm_min"],"feed_mm_min",1,50000),allowance=Number(a["allowance_mm"],"allowance_mm",0,10),tol=Number(a["tolerance_mm"],"tolerance_mm",.001,.1);
            double safe=Number(a["clearance_mm"],"clearance_mm",1,1000);var bounds=Bounds(solid);
            Face area=null;Face[] walls=null;double side=0;
            if(contour) {
                if(!CamBox(solid,bounds)) throw Invalid("axis-aligned rectangular block for contour milling");
                side=Number(a["stock_side_mm"],"stock_side_mm",.01,100);
                double levelCount=(bounds[5]-bounds[2])/depth;
                if(levelCount>128.000001 || Math.Abs(levelCount-Math.Round(levelCount))>1e-6) throw Invalid("1 to 128 equal depth levels");
                if(side<=allowance || depth>bounds[5]-bounds[2]) throw Invalid("side stock, allowance or cut depth");
                var keys=SourceArray(a,"faces");if(keys.Length!=4) throw Invalid("four vertical walls");
                walls=keys.Select(k=>SurfaceFace(new JObject{{"face",k}},"face")).ToArray();
                if(walls.Select(f=>f.Tag).Distinct().Count()!=4 || walls.Any(f=>f.GetBody().Tag!=solid.Tag || Math.Abs(FaceEntity(f,target,Generation()).normal[2])>1e-8))
                    throw Invalid("all four vertical faces on selected block");
                if(!S.CAMSession.GetTemplateSubtypes("mill_contour",CAMSession.ObjectSubtype.Operation).Contains("ZLEVEL_PROFILE_STEEP"))
                    throw new Fault("CAPABILITY_UNAVAILABLE","ZLEVEL_PROFILE_STEEP","Check mill_contour template");
            }
            if(facing) {
                if(!CamBox(solid,bounds)) throw Invalid("axis-aligned rectangular block for face milling");
                area=SurfaceFace(a,"face");var info=FaceEntity(area,target,Generation());
                if(area.GetBody().Tag!=solid.Tag || info.normal==null || info.normal[2]<.99999999 || Math.Abs(info.world_point[2]-bounds[5])>1e-6 || allowance>=top)
                    throw Invalid("horizontal top face and allowance smaller than blank stock");
                if(!S.CAMSession.GetTemplateSubtypes("mill_planar",CAMSession.ObjectSubtype.Operation).Contains("FLOOR_FACING"))
                    throw new Fault("CAPABILITY_UNAVAILABLE","FLOOR_FACING","Check the NX mill_planar template");
            }
            if(Attr(tool,"AI_DRILL_TOOL")!=null || Attr(tool,"AI_CHAMFER_TOOL")!=null) throw Invalid("MILL tool");
            var library=CheckedLibraryTool(tool);
            var toolBuilder=groups.CreateMillToolBuilder(tool);double flute,diameter;
            try {diameter=toolBuilder.TlDiameterBuilder.Value;flute=toolBuilder.TlFluteLnBuilder.Value;}finally{toolBuilder.Destroy();}
            if(flute<bounds[5]-bounds[2]+top || depth>flute) throw new Fault("CAM_REACH","Insufficient flute length for full stock height","Select a longer verified cutter");
            SetWorkpiece(setup,part,solid,bounds[5]+top+safe,top,side);
            var op=ops.Create(groups.ToArray().Single(g=>g.Name=="PROGRAM"),groups.ToArray().Single(g=>g.Name=="MILL_ROUGH"),tool,part,facing?"mill_planar":"mill_contour",facing?"FLOOR_FACING":contour?"ZLEVEL_PROFILE_STEEP":"CAVITY_MILL",OperationCollection.UseDefaultName.False,id);
            if(facing) {
                var b=ops.CreateFaceMillingBuilder(op);
                try {
                    var geo=b.CutAreaGeometry;geo.InitializeData(false);var select=geo.CreateGeometrySet();
                    SelectSurface(select.ScCollector,new[]{area});geo.GeometryList.Append(select);
                    b.CutParameters.IpwType=CutParametersIpwTypes.Thickness;b.CutParameters.BlankThickness=top;
                    b.DepthPerCut.Value=depth;b.FeedsBuilder.SpindleRpmBuilder.Value=rpm;
                    b.FeedsBuilder.FeedCutBuilder.Unit=FeedRateUnit.PerMinute;b.FeedsBuilder.FeedCutBuilder.Value=feed;
                    // FLOOR_FACING resets FloorSameAsPartStock on commit in NX 1926.
                    b.CutParameters.PartStock.Value=allowance;b.CutParameters.FloorSameAsPartStock=false;
                    b.CutParameters.FloorStock.Value=allowance;
                    b.CutParameters.Tolerances.Value0=tol;b.CutParameters.Tolerances.Value1=tol;b.Commit();
                } finally {b.Destroy();}
                var read=ops.CreateFaceMillingBuilder(op);
                try {
                    if(Math.Abs(read.CutParameters.FloorStock.Value-allowance)>1e-7)
                        throw new Fault("CAM_FLOOR_MISMATCH","NX floor stock differs from allowance","Review FLOOR_FACING stock settings");
                } finally {read.Destroy();}
                op.SetUserAttribute("AI_CUT_FACE",-1,Text(a,"face",140),Update.Option.Now);
            } else if(contour) {
                var b=ops.CreateZlevelMillingBuilder(op);
                try {
                    var geo=b.CutAreaGeometry;geo.InitializeData(false);var select=geo.CreateGeometrySet();
                    SelectSurface(select.ScCollector,walls);geo.GeometryList.Append(select);
                    var step=b.CutLevel.GlobalDepthPerCut;
                    step.StepoverType=StepoverBuilder.StepoverTypes.Constant;
                    step.DistanceBuilder.Intent=ParamValueIntent.PartUnits;step.DistanceBuilder.Value=depth;b.CutLevel.ApplyGlobalDepthPerCut();
                    b.DepthPerCut.Value=depth;b.FeedsBuilder.SpindleRpmBuilder.Value=rpm;
                    b.FeedsBuilder.FeedCutBuilder.Unit=FeedRateUnit.PerMinute;b.FeedsBuilder.FeedCutBuilder.Value=feed;
                    b.CutParameters.PartStock.Value=allowance;
                    b.CutParameters.Tolerances.Value0=tol;b.CutParameters.Tolerances.Value1=tol;b.Commit();
                } finally {b.Destroy();}
                op.SetUserAttribute("AI_CUT_DEPTH",-1,depth,Update.Option.Now);
                op.SetUserAttribute("AI_CUT_OFFSET",-1,diameter/2+allowance,Update.Option.Now);
                for(int i=0;i<4;i++) op.SetUserAttribute("AI_WALL_"+i,-1,(string)a["faces"][i],Update.Option.Now);
                op.SetUserAttribute("AI_CONTOUR",-1,"ZLEVEL_PROFILE_STEEP",Update.Option.Now);
            } else {
            var builder=ops.CreateCavityMillingBuilder(op);
            try {
                builder.DepthPerCut.Value=depth;builder.FeedsBuilder.SpindleRpmBuilder.Value=rpm;
                builder.FeedsBuilder.FeedCutBuilder.Unit=FeedRateUnit.PerMinute;builder.FeedsBuilder.FeedCutBuilder.Value=feed;
                builder.CutParameters.PartStock.Value=allowance;builder.CutParameters.FloorSameAsPartStock=true;
                builder.CutParameters.Tolerances.Value0=tol;builder.CutParameters.Tolerances.Value1=tol;builder.Commit();
            } finally {builder.Destroy();}
            }
            op.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);op.SetUserAttribute("AI_TARGET",-1,target.@ref,Update.Option.Now);
            if(library!=null) op.SetUserAttribute("AI_TOOL_SNAPSHOT",-1,Digest(library),Update.Option.Now);
            op.SetUserAttribute("AI_CAD",-1,CamFingerprint(),Update.Option.Now);Stamp(op);
            var before=DesignBodies(P);setup.GenerateToolPath(new CAMObject[]{op});
            if(facing || contour) CheckFaceBodies(before,mark,Attr(op,"AI_CAD"),contour);
            return PathInfo(new JObject{{"ref",id}});
        }
        static object CamEdit(string op,JObject a,Session.UndoMarkId mark) {
            ModuleStatus("cam_capabilities",new JObject());
            if(!S.IsCamSessionInitialized()) S.CreateCamSession();
            var setup=CurrentSetup();
            if(op=="cam_create_setup") {
                Fields(a,"work template");if(Text(a,"template")!="mill_planar") throw Invalid("template");
                if(setup!=null) throw new Fault("CAM_SETUP_EXISTS","Setup already present","Inspect query_geometry cam_object");
                setup=P.CreateCamSetup("mill_planar");
                if(CurrentSetup()==null || !setup.CAMGroupCollection.ToArray().Any(g=>g.Name=="WORKPIECE")) throw Invalid("CAM setup readback");
                setup.CAMGroupCollection.ToArray().Single(g=>g.Name=="WORKPIECE").SetUserAttribute("AI_SETUP",-1,creatingRequest,Update.Option.Now);
                return new {template="mill_planar",groups=CamEntities(Generation()).ToArray()};
            }

            if(setup==null) throw new Fault("CAM_SETUP_REQUIRED","No active setup","Call cam_create_setup on a new work part");
            if(op=="cam_load_library_tool") return LoadLibraryTool(setup,a);
            if(op=="cam_verify_toolpath") return VerifyPath(a,mark);
            if(op=="cam_create_pocket_milling") return Milling(a,setup,false,mark);
            if(op=="cam_create_contour_milling") return Milling(a,setup,false,mark,true);
            if(op=="cam_create_face_milling") return Milling(a,setup,true,mark);
            if(op=="cam_create_drilling") return Drilling(a,setup,mark);
            if(op=="cam_create_chamfer_milling") return ChamferMilling(a,setup,mark);
            bool drill=op=="cam_create_drill_tool",chamfer=op=="cam_create_chamfer_tool";
            if(!drill && !chamfer && op!="cam_create_tool") throw Invalid("operation");
            Fields(a,"work ref diameter_mm flute_length_mm length_mm"+(drill?" point_angle_deg":chamfer?" chamfer_length_mm":""));
            string id=Name(a,"ref");var groups=setup.CAMGroupCollection;
            if(groups.ToArray().Any(g=>Same(g.Name,id) || Same(Attr(g,"AI_CAM_REF"),id))) throw new Fault("REF_EXISTS",id);
            var diameter=Number(a["diameter_mm"],"diameter_mm",.1,300);var length=Number(a["length_mm"],"length_mm",1,1000);
            var flute=Number(a["flute_length_mm"],"flute_length_mm",.1,length);
            if(chamfer) return CreateChamferTool(setup,id,diameter,flute,length,Number(a["chamfer_length_mm"],"chamfer_length_mm",.1,100));
            if(drill) return CreateDrillTool(setup,id,diameter,flute,length,Number(a["point_angle_deg"],"point_angle_deg",90,150));
            var tool=groups.CreateTool(setup.GetRoot(CAMSetup.View.MachineTool),"mill_planar","MILL",NCGroupCollection.UseDefaultName.False,id);
            var b=groups.CreateMillToolBuilder(tool);
            try {b.TlDiameterBuilder.Value=diameter;b.TlFluteLnBuilder.Value=flute;b.TlHeightBuilder.Value=length;b.Commit();}
            finally {b.Destroy();}
            tool.SetUserAttribute("AI_CAM_REF",-1,id,Update.Option.Now);Stamp(tool);
            b=groups.CreateMillToolBuilder(tool);
            try {
                if(Math.Abs(diameter-b.TlDiameterBuilder.Value)>1e-6 || Math.Abs(flute-b.TlFluteLnBuilder.Value)>1e-6 || Math.Abs(length-b.TlHeightBuilder.Value)>1e-6) throw Invalid("CAM tool dimensions");
                return new {entity=CamEntities(Generation()).Single(e=>e.native.Tag==tool.Tag),diameter_mm=b.TlDiameterBuilder.Value,
                    flute_length_mm=b.TlFluteLnBuilder.Value,length_mm=b.TlHeightBuilder.Value};
            } finally {b.Destroy();}
        }
    }
}




