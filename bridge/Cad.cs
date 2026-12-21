using System;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using NXOpen;
using NXOpen.Features;
using NXOpen.UF;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        internal static bool Known(string op) {return Tools.Contains(op);}
        static Session S {get{return Session.GetSession();}}
        static Part P {get{return S.Parts.Work;}}
        static UFSession U {get{return UFSession.GetUFSession();}}
        static string lastId,lastWork,workId,activePath;
        static partial void Checkpoint(JObject args,string stage);
        static Part active;
        static Session.UndoMarkId lastMark, lastTop;
        static long modelRevision;
        static bool lastModelEdit;
        static string creatingRequest;

        static string Work() {
            var p=P;
            if (p==null) {active=null;workId=null;}
            else if (active!=p || workId==null || !Same(p.FullPath,activePath)) {active=p;activePath=p.FullPath;workId=Guid.NewGuid().ToString("N");}
            return workId ?? "empty";
        }
        static void Changed() { workId=null;lastId=null; }
        static Fault Invalid(string field) { return new Fault("GEOMETRY_INVALID","Invalid "+field,"Check type, limits, refs, units and geometry"); }
        static string Text(JObject a,string key,int max=64) {
            JToken v=a[key];
            if(v==null || v.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)v) || ((string)v).Length>max) throw Invalid(key);
            return (string)v;
        }
        static string Name(JObject a,string key) {
            var s=Text(a,key,40);
            if(!Regex.IsMatch(s,@"\A[A-Za-z][A-Za-z0-9_]{0,39}\z")) throw Invalid(key);
            return s;
        }
        static double Number(JToken v,string field,double min=0.1,double max=10000) {
            if(v==null || (v.Type!=JTokenType.Integer && v.Type!=JTokenType.Float)) throw Invalid(field);
            double n=(double)v;
            return InRange(n,field,min,max);
        }
        static double[] Vector(JToken v,string field,int count,bool positive=false) {
            var arr=v as JArray;
            if(arr==null || arr.Count!=count) throw Invalid(field);
            return arr.Select(x=>positive?Number(x,field):Number(x,field,-100000,100000)).ToArray();
        }
        static string Dim(double n) {return n.ToString("0.############",CultureInfo.InvariantCulture);}
        static string Attr(NXObject obj,string key) {
            return obj.HasUserAttribute(key,NXObject.AttributeType.String,-1)? obj.GetStringUserAttribute(key,-1):null;
        }
        static string Ref(Feature f) {return Attr(f,"AI_REF");}
        static Feature[] Features() {return P.Features.ToArray();}
        static Feature Find(string name,bool optional=false) {
            var features=Features().Where(f=>string.Equals(Ref(f),name,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if(features.Length>1) throw new Fault("REF_AMBIGUOUS","Duplicate AI_REF "+name,"Inspect get_model_tree and resolve duplicates in NX");
            if(features.Length==0 && !optional) throw new Fault("REF_NOT_FOUND",name,"Read get_model_tree on the current work part");
            return features.FirstOrDefault();
        }
        static Body Solid(string name) {
            var f=Find(name);
            var bodies=f.GetBodies().Where(b=>b.IsSolidBody).ToArray();
            if(f.Suppressed || bodies.Length!=1) throw new Fault("BODY_AMBIGUOUS",name,"Select an unsuppressed single-solid feature");
            return bodies[0];
        }
        static Body[] Solids(JObject a) {
            var list=a["ref"]==null ? DesignBodies(P).Where(b=>b.IsSolidBody).ToArray() : new[]{Solid(Name(a,"ref"))};
            if(list.Length==0) throw new Fault("NO_SOLID","No solid body","Read list_bodies");
            return list;
        }
        static object SketchState(SketchFeature feature) {
            if(feature==null || feature.Suppressed || Attr(feature,"AI_PLANE")==null) return null;
            var sk=feature.Sketch;int dof;var state=sk.GetStatus(out dof);
            return new {status=state.ToString(),degrees_of_freedom=dof,origin=XYZ(sk.Origin),axes=Axes(sk.Orientation.Element),
                fixed_points=sk.GetAllConstraintsOfType(Sketch.ConstraintClass.Geometric,Sketch.ConstraintType.Fixed).Length,
                dimensions=new[]{Sketch.ConstraintType.HorizontalDim,Sketch.ConstraintType.VerticalDim}
                    .SelectMany(type=>sk.GetAllConstraintsOfType(Sketch.ConstraintClass.Dimension,type)).OfType<SketchDimensionalConstraint>()
                    .Select(d=>new {state=d.DimensionState.ToString(),expression=d.AssociatedExpression==null?null:ExprInfo(d.AssociatedExpression)}).ToArray(),
                horizontal=sk.GetAllConstraintsOfType(Sketch.ConstraintClass.Geometric,Sketch.ConstraintType.Horizontal).Length,
                vertical=sk.GetAllConstraintsOfType(Sketch.ConstraintClass.Geometric,Sketch.ConstraintType.Vertical).Length,
                coincident=sk.GetAllConstraintsOfType(Sketch.ConstraintClass.Geometric,Sketch.ConstraintType.Coincident).Length};
        }
        static object FeatureInfo(Feature f) {
            return new { @ref=Ref(f),name=f.Name,type=f.FeatureType,id=f.JournalIdentifier,suppressed=f.Suppressed,
                parents=f.GetParents().Select(FeatureName).ToArray(),spline=SplineData(f),sketch=SketchState(f as SketchFeature),thread=ThreadInfo(f),
                expressions=f.GetExpressions().Select(x=>x.Name).ToArray(),errors=f.GetFeatureErrorMessages(),warnings=f.GetFeatureWarningMessages() };
        }
        static object ExprInfo(Expression e) {
            return new {name=e.Name,rhs=e.RightHandSide,unit=e.Units==null?null:e.Units.TypeName,type=e.Type};
        }
        static object PartInfo(Part p) {
            if(p==null) return null;
            return new {name=p.Leaf,path=p.FullPath,units=p.PartUnits.ToString(),modified=p.IsModified,work=p==P,display=p==S.Parts.Display};
        }
        static object Status() {
            return new {release=S.ReleaseNumber, protocol=1, session=Entry.SessionId, pid=System.Diagnostics.Process.GetCurrentProcess().Id,
                ui_thread=Entry.Owner, dispatch_thread=System.Threading.Thread.CurrentThread.ManagedThreadId, startup_ms=Entry.StartupMs, work=Work(),part=PartInfo(P),
                feature_count=P==null?0:Features().Length, tools=Tools,output=Entry.Output,last_undo=lastId};
        }
        static void RequireMm() {
            if(P.PartUnits!=BasePart.Units.Millimeters) throw new Fault("UNITS_MISMATCH","Only millimeter parts are supported for this operation","Create a millimeter part with new_part");
        }
        internal static object Run(Job j) {
            var a=j.Args;
            if(j.Op=="cam_capabilities" || j.Op=="cae_capabilities") return ModuleStatus(j.Op,a);
            if(j.Op=="nx_capabilities") return Capabilities(a);
            if (j.Op=="sys.status") return Status();
            if (j.Op=="list_parts") return new {parts=S.Parts.ToArray().OfType<Part>().Select(PartInfo).ToArray()};
            if (Text(a,"work")!=Work()) {
                if(a["expected_checkpoint"]!=null) throw ContextChanged();
                throw new Fault("WORK_CHANGED","Active part changed","Call nx_status and confirm the target");
            }
            if(a["expected_checkpoint"]!=null) {
                if(P==null || P!=S.Parts.Display || Text(a,"expected_checkpoint")!=ContextKey()) throw ContextChanged();
                RequireMm();
                if(j.Op=="export_pdf" && (P.DrawingSheets.CurrentDrawingSheet==null || P.DrawingSheets.CurrentDrawingSheet.Name!=SheetName(a)))
                    throw new Fault("WORKFLOW_CONTEXT_CHANGED","PDF would switch active sheet","Select the intended sheet before planning");
                if(j.Op=="set_work" || j.Op=="new_part" || j.Op=="save_as") return WorkflowFileStep(j);
            }
            if(j.Op=="set_work") {
                Fields(a,"work filename");
                bool saved;var leaf=Text(a,"filename",100);
                var path=Paths.LoadedPart(Entry.Output,leaf,out saved);
                var hits=S.Parts.ToArray().OfType<Part>().Where(p=>Same(p.FullPath,path)).Take(2).ToArray();
                if(hits.Length>1) throw Ambiguous();
                if(hits.Length==0) throw new Fault(saved?"PART_NOT_FOUND":"FILE_NOT_FOUND",leaf,"Read list_parts or use open_part on a saved file");
                var part=hits[0];
                PartLoadStatus load;
                j.Check();
                Changed();
                var result=S.Parts.SetActiveDisplay(part,DisplayPartOption.ReplaceExisting,PartDisplayPartWorkPartOption.SameAsDisplay,out load);
                using(load) {if(P!=part || S.Parts.Display!=part || (load!=null && load.NumberUnloadedParts>0))
                    throw new Fault("DISPLAY_FAILED",result.ToString(),"Inspect nx_status and list_parts before further edits");}
                return Status();
            }
            if(j.Op=="new_part" || j.Op=="open_part") return Load(j.Op,a);
            if(P==null) throw new Fault("NO_PART","No work part","Call new_part first");
            switch(j.Op) {
                case "get_model_tree": return new {features=Features().Select(FeatureInfo).ToArray()};
                case "get_feature": return FeatureInfo(Find(Name(a,"ref")));
                case "get_expressions": return new {expressions=P.Expressions.ToArray().Select(ExprInfo).ToArray()};
                case "get_attr": return new {value=Attr(Find(Name(a,"ref")),Name(a,"key"))};
                case "list_bodies": return new {bodies=DesignBodies(P).Select(b=>new {solid=b.IsSolidBody,features=b.GetFeatures().Select(Ref).Where(r=>r!=null).ToArray()}).ToArray()};
                case "check_update_status":
                    var bad=Features().Where(f=>!f.Suppressed && f.GetFeatureErrorMessages().Length>0).Select(FeatureInfo).ToArray();
                    return new {healthy=bad.Length==0 && S.UpdateManager.ErrorList.Length==0,failed=bad,update_errors=S.UpdateManager.ErrorList.Length};
            }
            RequireMm();
            if(GeometryOps.Contains(j.Op) && j.Op!="preview_operation") return Geometry(j);
            if(j.Op=="check_solid_validity" || j.Op=="analyze_surface") return SurfaceRead(j.Op,a);
            if(j.Op=="analyze_surface_gap") return GapRead(a);
            if(j.Op=="analyze_continuity") return ContinuityRead(j);
            if(j.Op=="analyze_face_intersections") return FaceIntersections(j);
            if(j.Op=="cam_query_toolpath") return PathInfo(a);
            if(DesignOps.Contains(j.Op)) return DesignCheck(j.Op,a);
            if(AssemblyQueries.Contains(j.Op)) return AssemblyRead(j.Op,a);
            switch(j.Op) {
                case "list_components":return new {components=Children().Select(ComponentInfo).ToArray()};
                case "check_interference":return Interference(a);
                case "list_sheets":return new {sheets=P.DrawingSheets.ToArray().Select(SheetInfo).ToArray()};
                case "get_title_block":return ReadTitle(a);
                case "get_sheet_layout":return InspectLayout(Sheet(a));
                case "create_drawing_plan":return PlanDrawing(a,false);
                case "check_drawing_completeness":return CheckDrawing(a);
                case "get_dimension_candidates":
                    var points=DimensionPoints(ViewByRef(Sheet(a),Name(a,"view"))).Take(1025).ToArray();
                    return new {candidates=points.Take(1024).ToArray(),truncated=points.Length>1024,generation=Generation()};
                case "list_drafting_symbols":return ListSymbols(Sheet(a));
                case "list_dimensions":
                    var sheet=a["sheet"]==null?null:Sheet(a);
                    return new {dimensions=P.Dimensions.ToArray().Where(d=>sheet==null || OnDrawing(d.Tag,sheet)).Select(DimensionInfo).ToArray()};
            }
            if (j.Op=="list_edges") return Candidates(a);
            if (j.Op=="measure_distance") {
                double gap;var p=new double[3];var q=new double[3];
                U.Modl.AskMinimumDist(Solid(Name(a,"first")).Tag,Solid(Name(a,"second")).Tag,0,new double[3],0,new double[3],out gap,p,q);
                return new {distance_mm=gap,first=p,second=q};
            }
            if (j.Op=="bbox") return Box(Solids(a));
            if (j.Op=="mass_props") return Mass(Solids(a));
            if(P!=S.Parts.Display) throw new Fault("DISPLAY_MISMATCH","Work and display parts differ","Activate the part by itself");
            if(j.Op=="undo") return Undo(a);
            if(j.Op=="cae_solve_mesh") return SolveTet(j);
            if(j.Op=="cae_solve_native") return SolveNative(j);
            if(j.Op=="cae_create_mesh") return CreateFemMesh(j);
            if(j.Op=="cae_query_mesh_quality") return MeshQuality(a);
            if(j.Op=="cae_solve" || j.Op=="cae_solve_distributed" || j.Op=="cae_query_status") return Simulate(j);
            if(j.Op=="cam_check_remaining_stock") return RemainingStock(j);
            if(CamOps.Contains(j.Op) || SurfaceOps.Contains(j.Op) || j.Op=="batch" || j.Op=="preview_operation" || EditOps.Contains(j.Op) || DrawingOps.Contains(j.Op) || AssemblyOps.Contains(j.Op)) return Transaction(j);
            var output=FileOp(j.Op,a);
            if(j.Op=="import_step") modelRevision++;
            return output;
        }
        static object Undo(JObject a) {
            if(Text(a,"request_id")!=lastId || Work()!=lastWork || !S.DoesUndoMarkExist(lastMark,null)
                || !S.NewestVisibleUndoMark.Equals(lastMark) || !S.GetNewestUndoMark(Session.MarkVisibility.AnyVisibility).Equals(lastTop))
                throw new Fault("UNDO_CONFLICT","Undo target is no longer the latest bridge edit","Inspect the part and undo manually in NX");
            lastId=null;
            try {Checkpoint(a,"undo");S.UndoToMark(lastMark,null);if(lastModelEdit) modelRevision++;S.DeleteUndoMark(lastMark,null);}
            catch(Exception ex) {throw new Fault("UNDO_FAILED",ex.Message,"Inspect the NX undo stack before any further action");}
            return new {undone=(string)a["request_id"],feature_count=Features().Length};
        }
        static object Transaction(Job j) {
            bool preview=j.Op=="preview_operation";
            bool batch=j.Op=="batch" || preview;
            if(preview) Fields(j.Args,"work ops expected_checkpoint expected_model");
            var ops=batch ? j.Args["ops"] as JArray : new JArray(new JObject{{"op",j.Op},{"params",j.Args}});
            if(ops==null || ops.Count<1 || ops.Count>32 || (batch && !preview && !JToken.DeepEquals(j.Args["atomic"],new JValue(true)))) throw Invalid("atomic batch (1..32)");
            int step=0;
            foreach(var item in ops) {
                if(!(item is JObject) || (batch && !EditOps.Contains((string)item["op"])) || !(item["params"] is JObject)) {
                    var fail=new Fault("BATCH_FORBIDDEN","Only registered edits may run in a batch");
                    fail.Error["step"]=step;fail.Error["rollback"]="not_started";throw fail;
                }
                if(batch) {
                    Fields((JObject)item,"op params");
                    Fields((JObject)item["params"],PreviewFields[(string)item["op"]]);
                }
                step++;
            }
            step=0;
            bool drawingPreview=j.Op=="preview_drawing_plan";
            var mark=S.SetUndoMark(preview || drawingPreview?Session.MarkVisibility.Invisible:Session.MarkVisibility.Visible,"MCP "+j.Op+" "+j.Id.Substring(0,Math.Min(8,j.Id.Length)));
            creatingRequest=j.Id;
            long previousRevision=modelRevision;
            try {
                var results=new JArray();
                for(step=0;step<ops.Count;step++) {
                    j.Check();
                    var item=ops[step];
                    string op=(string)item["op"];
                    var input=(JObject)item["params"];
                    string affected=null;
                    object detail=null;
                    double initialArea=op=="trim_surface"?SheetArea(SheetBody(Text(input,"target",140))):0;
                    if(CamOps.Contains(op)) detail=CamEdit(op,input,mark);
                    else if(AssemblyOps.Contains(op)) detail=AssemblyEdit(op,input,mark);
                    else if(DrawingOps.Contains(op)) detail=DrawingEdit(op,input,j,mark);
                    else affected=Edit(op,input);
                    Checkpoint(j.Args,"commit");
                    int count=S.UpdateManager.DoUpdate(mark);
                    Checkpoint(j.Args,"update");
                    if(count!=0) throw new Fault("FEATURE_UPDATE_FAILED",count+" errors","Check the feature and its dependencies");
                    if(op=="rearrange_drawing_leaders") detail=VerifyLeaderMoves((LeaderMoves)detail);
                    if(IsConstraintEdit(op)) detail=VerifyConstraints(op,input,detail as OccurrenceGuard);
                    var result=new JObject{{"step",step},{"op",op},{"updated",true}};
                    if(detail!=null) result["detail"]=JToken.FromObject(detail);
                    if(affected!=null) {
                        var feature=Find(affected);
                        if(!feature.Suppressed && feature.GetFeatureErrorMessages().Length>0) throw new Fault("FEATURE_UPDATE_FAILED",string.Join(", ",feature.GetFeatureErrorMessages()));
                        result["feature"]=JToken.FromObject(FeatureInfo(feature));
                        if(SurfaceOps.Contains(op) && !op.Contains("spline_curve")) {
                            var bodies=feature.GetBodies();
                            if(bodies.Length!=1 || ((op=="thicken_surface" || op=="replace_face" || op=="create_lofted_body")!=bodies[0].IsSolidBody)) throw Invalid("surface result");
                            if(op=="trim_surface") result["trim"]=JToken.FromObject(TrimReadback(bodies[0],initialArea,input));
                        }
                    }
                    if(op=="set_expression" || op=="create_expression") result["expression"]=JToken.FromObject(ExprInfo(GetExpr(Name(input,"name"))));
                    Checkpoint(j.Args,"read");
                    results.Add(result);
                }
                j.Check();
                if(drawingPreview) {
                    S.UndoToMark(mark,null);S.DeleteUndoMark(mark,null);
                    return new {preview=true,committed=false,rollback="succeeded",detail=results[0]["detail"]};
                }
                var brep=batch && j.Args["expected_model"]!=null ? VerifyModel(j.Args["expected_model"] as JObject,j) : null;
                if(preview) {
                    var projected=JObject.FromObject(ModelMeasures());
                    if(brep!=null) projected["brep"]=brep;
                    var holes=Entities("hole",Generation()).Select(e=>new {e.legacy_ref,e.world_point,e.geometric_size}).ToArray();
                    S.UndoToMark(mark,null);
                    S.DeleteUndoMark(mark,null);
                    return new {preview=true,committed=false,rollback="succeeded",projected=projected,holes=holes,results=results};
                }
                bool modelEdit=batch || SurfaceOps.Contains(j.Op) || EditOps.Contains(j.Op) || AssemblyOps.Contains(j.Op);
                if(modelEdit) modelRevision++;
                var resultData=batch?new JObject{{"results",results}}:(JObject)results[0];
                if(SurfaceOps.Contains(j.Op)) {
                    var feature=Find(Name(j.Args,"ref"));
                    VerifyProfileEdit(j.Op,j.Args,feature,resultData);
                    if(!j.Op.Contains("spline_curve")) {
                        resultData["health"]=JToken.FromObject(BodyCheck(feature.GetBodies().Single(),true));
                        if(j.Op=="create_lofted_body" && !(bool)resultData["health"]["valid_solid"]) throw Invalid("loft consistency");
                    }
                    j.Check();
                }
                if(j.Args["expected_checkpoint"]!=null) {
                    resultData["checkpoint"]=ContextKey();
                    resultData["created_entities"]=CreatedEntities(j.Id);
                    j.Check();
                }
                lastMark=mark;lastTop=S.GetNewestUndoMark(Session.MarkVisibility.AnyVisibility);lastWork=Work();lastId=j.Id;
                lastModelEdit=modelEdit;
                return resultData;
            } catch(Exception ex) {
                var f=new Fault("TRANSACTION_FAILED",ex.Message);
                var error=Fault.Describe(ex);
                f.Error.Merge(error);
                f.Error["step"]=Math.Min(step,ops.Count-1);
                try {
                    Checkpoint(j.Args,"rollback");
                    S.UndoToMark(mark,null);
                    modelRevision=previousRevision;
                    f.Error["rollback"]="succeeded";
                    try {S.DeleteUndoMark(mark,null);} catch(Exception cleanup) { f.Error["cleanup"]=cleanup.Message; }
                } catch(Exception undo) {
                    lastId=null;modelRevision++;
                    f.Error["rollback"]="failed";f.Error["undo_error"]=Fault.Describe(undo);f.Error["hint"]="Stop editing. Inspect NX manually";
                }
                throw f;
            } finally {creatingRequest=null;}
        }
    }
}







