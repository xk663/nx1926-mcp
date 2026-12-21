using System;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NXOpen;

namespace NxCad {
    internal static partial class Cad {
        static Fault Stale() {return new Fault("REFERENCE_STALE","Part, suppression state or geometry changed","Refresh query_geometry on the intended work part");}
        static Fault Ambiguous() {return new Fault("REFERENCE_AMBIGUOUS","Multiple matching objects","Inspect parent_ref and query_geometry. Supply a fresh unique reference");}
        static Fault ContextChanged() {return new Fault("WORKFLOW_CONTEXT_CHANGED","NX state differs from the checkpoint","Inspect nx_status, model, sheets and assembly. Create a new plan");}
        static Entity Resolve(string reference,string gen,out string match) {
            Entity[] hits;
            if(!reference.StartsWith("NX1.",StringComparison.Ordinal)) {
                if(!Regex.IsMatch(reference,@"\A[A-Za-z][A-Za-z0-9_]{0,39}\z")) throw Invalid("ref");
                hits=Entities("feature",gen).Where(e=>Same(e.legacy_ref,reference)).Take(2).ToArray();
                match="AI_REF";
            } else {
                if(!Regex.IsMatch(reference,@"\ANX1\.[a-z_]{3,24}(\.[A-F0-9]{20}){4}\z")) throw Invalid("ref");
                var key=reference.Split('.');
                if(key[2]!=ModelKey()) throw Stale();
                if(key[1]=="cae_object") {
                    var mesh=FemSnapshots.SingleOrDefault(r=>r.entity.@ref==reference);
                    if(mesh==null || !mesh.Live(gen)) throw Stale();
                    match="verified_snapshot";return mesh.entity;
                }
                hits=Entities(key[1],gen).Where(e=>e.topology_signature==key[5]).ToArray();
                if(key[3]==gen) {
                    var native=hits.Where(e=>e.identity==key[4]).ToArray();
                    if(native.Length==1) {match="native";return native[0];}
                }
                match="signature";
            }
            if(hits.Length==0) throw Stale();
            if(hits.Length>1) throw Ambiguous();
            if(match=="signature") hits[0].confidence=Math.Min(0.9,hits[0].confidence);
            return hits[0];
        }
        static object Measure(Entity entity) {
            var body=entity.native as Body;
            if(entity.kind=="body" && body.IsSolidBody) return new {bbox=Box(new[]{body}),mass_props=Mass(new[]{body})};
            if(entity.kind=="face" || entity.kind=="occurrence_face") {
                using(var m=P.MeasureManager.NewFaceProperties(P.UnitCollection.GetBase("Area"),P.UnitCollection.GetBase("Length"),
                    0.999999,new IParameterizedSurface[]{(Face)entity.native})) return new {area_mm2=m.Area,perimeter_mm=m.Perimeter};
            }
            if(entity.kind=="feature") {
                var solids=((NXOpen.Features.Feature)entity.native).GetBodies().Where(b=>b.IsSolidBody).ToArray();
                if(solids.Length>0) return new {scope="current_result_bodies",bbox=Box(solids),mass_props=Mass(solids)};
            }
            if(entity.geometric_size==null && entity.world_point==null) throw new Fault("CAPABILITY_UNAVAILABLE","No geometric measure","Select a measurable face, edge, body or hole");
            return new {entity.world_point,entity.direction,entity.normal,entity.geometric_size};
        }
        static object ModelMeasures() {
            var solids=DesignBodies(P).Where(b=>b.IsSolidBody).ToArray();
            var bad=Features().Where(f=>!f.Suppressed && f.GetFeatureErrorMessages().Length>0).Select(FeatureInfo).ToArray();
            return new {bbox=solids.Length==0?null:Box(solids),mass_props=solids.Length==0?null:Mass(solids),
                healthy=bad.Length==0 && S.UpdateManager.ErrorList.Length==0,failed=bad,update_errors=S.UpdateManager.ErrorList.Length};
        }
        static object TitleDigest(NXOpen.Drawings.DrawingSheet sheet) {
            var blocks=SheetBlocks(sheet);
            var fields=DiscoverFields(blocks,SheetTables(sheet,blocks),true);
            return new {sheet=sheet.Name,count=fields.Count,signature=Digest(fields)};
        }
        // Re-read on the UI thread immediately before every guarded transaction.
        static JObject Evidence() {
            // A saved setup can load CAM templates. Capture the checkpoint after initialization.
            ReadCamSetup();
            var gen=Generation();var current=P.DrawingSheets.CurrentDrawingSheet;
            var data=JObject.FromObject(new {session=Entry.SessionId,work=Work(),part=PartInfo(P),generation=gen,
                parts=S.Parts.ToArray().OfType<Part>().Select(PartInfo).ToArray(),features=Features().Select(FeatureInfo).ToArray(),
                feature_attributes_digest=Digest(Features().Select(f=>f.GetUserAttributes().Select(x=>new {x.Title,x.Type,x.ArrayElementIndex,
                    x.StringValue,x.IntegerValue,x.RealValue,x.BooleanValue,x.TimeValue,x.Locked}).OrderBy(x=>x.Title,StringComparer.Ordinal))),
                expressions=P.Expressions.ToArray().Select(ExprInfo).ToArray(),bodies=Entities("body",gen).ToArray(),
                wcs=new {origin=XYZ(P.WCS.Origin),axes=Axes(P.WCS.CoordinateSystem.Orientation.Element)},
                measures=ModelMeasures(),holes=Entities("hole",gen).ToArray(),components=Entities("component_occurrence",gen).ToArray(),
                datums=Entities("datum_plane",gen).Concat(Entities("axis",gen).Where(e=>e.geometric_type=="DatumAxis")).ToArray(),
                cam_objects=CamEntities(gen).ToArray(),
                active_sheet=current==null?null:current.Name,sheets=P.DrawingSheets.ToArray().Select(SheetInfo).ToArray(),
                title_fields=P.DrawingSheets.ToArray().Select(TitleDigest).ToArray(),
                parts_lists=P.Annotations.PartsLists.ToArray().Where(t=>Attr(t,"AI_TABLE_REF")!=null).Select(PartsListInfo).ToArray(),
                hole_tables=P.Annotations.HoleTables.ToArray().Select(HoleTableInfo).ToArray(),
                views=Entities("drafting_view",gen).ToArray(),dimensions=Entities("dimension",gen).ToArray(),symbols=Entities("drafting_symbol",gen).ToArray()});
            // UF mass integration can differ at the last binary digit on an unchanged body.
            // Only normalize numeric measurements in the comparison copy. Keep original readback.
            var stable=(JObject)data.DeepClone();
            foreach(var value in stable["measures"].OfType<JProperty>().SelectMany(p=>p.Descendants()).OfType<JValue>())
                if(value.Type==JTokenType.Float) value.Value=((double)value).ToString("G12",System.Globalization.CultureInfo.InvariantCulture);
            data["checkpoint"]=Digest(stable);
            return data;
        }
        static string ContextKey() {return (string)Evidence()["checkpoint"];}
        // A restart loses NX tags and undo marks. Only a complete, unchanged on-disk model can be rebound.
        static string SavedHash(Part part) {
            if(part==null || part.IsModified || part.PartUnits!=BasePart.Units.Millimeters) throw ContextChanged();
            var name=System.IO.Path.GetFileName(part.FullPath);
            var file=Paths.Check(Entry.Output,name,".prt",true);
            if(!Same(file,part.FullPath)) throw ContextChanged();
            return FileDigest(file);
        }
        static string FileDigest(string file) {
            using(var stream=System.IO.File.OpenRead(file)) using(var sha=System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
        }
        static object WorkflowFileStep(Job j) {
            var a=j.Args;var op=j.Op;
            Fields(a,op=="set_work"?"work filename expected_checkpoint saved_hash":"work filename expected_checkpoint");
            var path=FilePath(a,"filename",".prt",op=="set_work");
            var target=S.Parts.ToArray().OfType<Part>().SingleOrDefault(p=>Same(p.FullPath,path));
            if(op=="set_work") {
                if(target==null || target==P || SavedHash(target)!=Text(a,"saved_hash")) throw ContextChanged();
            } else if(target!=null) throw new Fault("ALREADY_OPEN",path,"Choose an unused part name");
            var original=P;bool applied=false;
            try {
                j.Check();
                if(op=="save_as") FileOp(op,a);
                else if(op=="new_part") Load(op,a);
                else {
                    PartLoadStatus load;Changed();S.Parts.SetActiveDisplay(target,DisplayPartOption.ReplaceExisting,PartDisplayPartWorkPartOption.SameAsDisplay,out load);
                    using(load) {if(P!=target || (load!=null && load.NumberUnloadedParts>0)) throw ContextChanged();}
                }
                applied=true;
                if(P!=S.Parts.Display || !Same(path,P.FullPath)) throw ContextChanged();
                var evidence=Evidence();
                return new {work=Work(),path=P.FullPath,session=Entry.SessionId,checkpoint=(string)evidence["checkpoint"],created_entities=new object[0],
                    saved_hash=op=="new_part"?null:SavedHash(P),portable=op=="save_as" && PortablePart(),
                    model_digest=PortableDigest(evidence),file_boundary=true};
            } catch(Exception ex) {
                bool restored=P==original && S.Parts.Display==original && !applied && op!="save_as";
                if(!restored && op!="save_as") try {
                    PartLoadStatus load;Changed();S.Parts.SetActiveDisplay(original,DisplayPartOption.ReplaceExisting,PartDisplayPartWorkPartOption.SameAsDisplay,out load);
                    using(load) {restored=P==original && S.Parts.Display==original;}
                } catch(Exception) {restored=false;}
                var f=new Fault("WORKFLOW_FILE_FAILED",ex.Message,"Inspect list_parts and the destination before replanning. Never replay a file request");
                f.Error["rollback"]=restored?"display_restored":"unconfirmed";f.Error["path"]=path;f.Error["work"]=Work();
                f.Error["file_exists"]=System.IO.File.Exists(path);throw f;
            }
        }
        static bool PortablePart() {
            return Children().Length==0 && !HasCamSetup() && P==S.Parts.Display && !P.IsModified;
        }
        static string PortableDigest(JObject evidence) {
            var core=new JObject();
            foreach(var key in new[]{"features","feature_attributes_digest","expressions","wcs","measures","sheets","active_sheet","title_fields","hole_tables","parts_lists"})
                core[key]=evidence[key].DeepClone();
            foreach(var key in new[]{"bodies","holes","datums","views","dimensions","symbols"})
                core[key]=new JArray(evidence[key].Select(x=>(string)x["topology_signature"]).OrderBy(x=>x,StringComparer.Ordinal));
            foreach(var v in core.Descendants().OfType<JValue>().Where(x=>x.Type==JTokenType.Float))
                v.Value=((double)v).ToString("G12",System.Globalization.CultureInfo.InvariantCulture);
            return Digest(core);
        }
        // Guard the model before the visible mark can be committed. File evidence follows separately.
        static JObject VerifyModel(JObject expected,Job job) {
            if(expected==null) throw Invalid("expected_model");
            Fields(expected,"min max volume_mm3 mass_kg holes brep");
            var actual=JObject.FromObject(ModelMeasures());
            var holes=expected["holes"] as JArray;
            if(holes==null || holes.Count>32) throw Invalid("expected holes");
            var mismatch=new Fault("MODEL_MISMATCH","NX result differs from the model plan","Check stock, cuts, measures and hole references before replanning");
            if(!(bool)actual["healthy"] || actual["mass_props"].Type==JTokenType.Null || (int)actual["mass_props"]["solid_count"]!=1) throw mismatch;
            foreach(var key in new[]{"min","max"}) if(Vector(expected[key],key,3).Zip(actual["bbox"][key].Values<double>(),(a,b)=>Math.Abs(a-b)).Max()>0.001) throw mismatch;
            foreach(var key in new[]{"volume_mm3","mass_kg"}) if(expected[key]!=null) {
                double value=Number(expected[key],key,0,1e15);
                if(Math.Abs((double)actual["mass_props"][key]-value)>Math.Max(key=="mass_kg"?1e-9:0.01,value*1e-7)) throw mismatch;
            }
            var found=Entities("hole",Generation()).ToArray();
            if(found.Length!=holes.Count) throw mismatch;
            foreach(JObject item in holes) {
                Fields(item,"ref center diameter kind direction profile");
                var name=Name(item,"ref");var hit=found.SingleOrDefault(h=>h.legacy_ref==name);
                if(item["direction"]!=null && (hit==null || Vector(item["direction"],"direction",3).Zip(hit.direction,(a,b)=>Math.Abs(a-b)).Max()>1e-6)) throw mismatch;
                if(hit==null || Vector(item["center"],"center",3).Zip(hit.world_point,(a,b)=>Math.Abs(a-b)).Max()>0.001 ||
                    Math.Abs(Number(item["diameter"],"diameter")-(double)JObject.FromObject(hit.geometric_size)["diameter_mm"])>0.001) throw mismatch;
                var size=(JObject)hit.geometric_size;
                if(item["kind"]!=null && Text(item,"kind")!=((string)size["drill"]??"through")) throw mismatch;
                if(item["profile"]==null) continue;
                var target=item["profile"] as JObject;var measured=size["profile"] as JObject;
                if(target==null || !target.HasValues) throw Invalid("hole profile");
                Fields(target,"depth_mm tip_angle_deg recess_diameter_mm recess_depth_mm included_angle_deg");
                if(measured==null) throw new Fault("API_UNVERIFIED","Incomplete drill profile: "+name,"Inspect drilled faces and full circular rims");
                foreach(var dim in target.Properties()) {
                    double requested=Number(dim.Value,dim.Name,0,dim.Name.EndsWith("_deg")?180:10000);
                    if(measured[dim.Name]==null || Math.Abs((double)measured[dim.Name]-requested)>.001) {
                        mismatch.Error["field"]=name+"."+dim.Name;mismatch.Error["expected"]=requested;
                        mismatch.Error["actual"]=measured[dim.Name];throw mismatch;
                    }
                }
            }
            if(expected["brep"]==null) return null;
            var fingerprint=BrepFingerprint(job,new JObject());
            VerifyBrep(expected["brep"] as JObject,fingerprint,mismatch);
            return fingerprint;
        }
        static JArray CreatedEntities(string rid) {
            var gen=Generation();var result=new JArray();
            foreach(var kind in new[]{"feature","body","hole","axis","datum_plane","component_occurrence","drafting_view","dimension","drafting_symbol"})
                foreach(var e in Entities(kind,gen).Where(e=>e.created_by_request==rid && (kind!="axis" || e.geometric_type=="DatumAxis")))
                    result.Add(JObject.FromObject(new {e.kind,e.@ref,e.legacy_ref,e.parent_ref}));
            foreach(var table in P.Annotations.HoleTables.ToArray().Where(t=>Attr(t,"AI_REQUEST")==rid))
                result.Add(new JObject{{"kind","hole_table"},{"ref",Attr(table,"AI_TABLE_REF")}});
            return result;
        }
        static int PageNumber(JObject a,string key,int min,int max,int fallback) {
            if(a[key]==null) return fallback;
            if(a[key].Type!=JTokenType.Integer) throw Invalid(key);
            return (int)Number(a[key],key,min,max);
        }
        static object Geometry(Job j) {
            var a=j.Args;
            if(j.Op=="get_brep_fingerprint") {
                Fields(a,"work expected_checkpoint ref");
                return BrepFingerprint(j,a);
            }
            if(j.Op=="collect_model_evidence") {
                Fields(a,"work expected_checkpoint saved_hash new_files");
                if(a["new_files"]!=null) {
                    var files=a["new_files"] as JArray;
                    if(files==null || files.Count<1 || files.Count>32) throw Invalid("new_files");
                    foreach(var file in files) {
                        if(file.Type!=JTokenType.String) throw Invalid("new_files");
                        var path=Paths.Check(Entry.Output,(string)file,".prt");
                        if(S.Parts.ToArray().OfType<Part>().Any(p=>Same(p.FullPath,path)))
                            throw new Fault("ALREADY_OPEN",path,"Choose an unused part name");
                    }
                }
                var data=Evidence();
                if(a["saved_hash"]!=null) {
                    if(!PortablePart() || Text(a,"saved_hash")!=SavedHash(P)) throw ContextChanged();
                    data["saved_hash"]=a["saved_hash"];
                    data["model_digest"]=PortableDigest(data);
                }
                return data;
            }
            string gen=Generation();
            if(j.Op=="resolve_entity" || j.Op=="measure_entity" || j.Op=="get_entity_signature") {
                Fields(a,"work ref expected_checkpoint");string match;
                var entity=Resolve(Text(a,"ref",140),gen,out match);
                return new {entity=entity,match=match,possibly_stale=match=="signature",topology_signature=entity.topology_signature,
                    measurement=j.Op=="measure_entity"?Measure(entity):null};
            }
            Fields(a,j.Op=="query_geometry"?"work kind offset limit generation":"work offset limit generation");
            if(a["generation"]!=null && Text(a,"generation")!=gen) throw Stale();
            string kind;
            switch(j.Op) {
                case "query_geometry":kind=Text(a,"kind");break;
                case "list_axes":kind="axis";break;
                case "list_faces":kind="face";break;
                case "list_holes":kind="hole";break;
                case "list_datum_planes":kind="datum_plane";break;
                case "list_coordinate_systems":kind="coordinate_system";break;
                default:throw Invalid("geometry operation");
            }
            if(kind=="cae_object" && !FemSnapshots.Any(r=>Same(r.entity.model_path,P.FullPath)))
                throw new Fault("API_UNVERIFIED",kind,"Only meshes created and reopened by cae_create_mesh in this session can be queried");
            int offset=PageNumber(a,"offset",0,1000000,0),limit=PageNumber(a,"limit",1,256,64);
            var items=Entities(kind,gen).Select(e=>{j.Check();return e;}).Skip(offset).Take(limit+1).ToArray();
            return new {kind=kind,generation=gen,offset=offset,entities=items.Take(limit).ToArray(),next_offset=items.Length>limit?(int?)(offset+limit):null};
        }
    }
}

