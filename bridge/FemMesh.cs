using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using NXOpen;
using NXOpen.CAE;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        // Closed FEM objects have no live tag. Bind the verified readback to both files and this generation.
        sealed class FemSnapshot {
            internal Entity entity;
            internal Dictionary<int,Point3d> nodes;
            internal Dictionary<int,int[]> elements=new Dictionary<int,int[]>();
            internal double[] bounds;
            internal string cadHash,leaf,hash;
            internal bool Live(string gen) {
                if(entity.generation!=gen || !Same(entity.model_path,P.FullPath) || P.IsModified) return false;
                try {
                    var file=Paths.Check(Entry.Output,leaf,".fem",true);
                    return !S.Parts.ToArray().Any(p=>Same(p.FullPath,file)) && cadHash==SavedHash(P) && hash==FileDigest(file);
                } catch(IOException) {return false;} catch(UnauthorizedAccessException) {return false;} catch(Fault) {return false;}
            }
        }
        static readonly List<FemSnapshot> FemSnapshots=new List<FemSnapshot>();
        static object MeshQuality(JObject a) {
            Fields(a,"work ref");string match;
            var entity=Resolve(Text(a,"ref",140),Generation(),out match);
            if(entity.kind!="cae_object") throw Invalid("ref");
            return new {entity.@ref,match,mesh=entity.geometric_size,solved=false};
        }
        static Fault MeshError(string message) {
            return new Fault("CAE_MESH_INVALID",message,"Inspect FEM association, mesh size, connectivity, element volumes and NX messages");
        }
        static double TetVolume(Point3d a,Point3d b,Point3d c,Point3d d) {
            return ((b.X-a.X)*((c.Y-a.Y)*(d.Z-a.Z)-(c.Z-a.Z)*(d.Y-a.Y))+
                (b.Y-a.Y)*((c.Z-a.Z)*(d.X-a.X)-(c.X-a.X)*(d.Z-a.Z))+
                (b.Z-a.Z)*((c.X-a.X)*(d.Y-a.Y)-(c.Y-a.Y)*(d.X-a.X)))/6;
        }
        static int Root(int[] parents,int i) {
            while(parents[i]!=i) {parents[i]=parents[parents[i]];i=parents[i];}
            return i;
        }
        static JObject InspectTet(Job j,FemPart fem,Part cad,double volume,int limit,FemSnapshot snapshot) {
            if(!Same(fem.FullPathForAssociatedCadPart,cad.FullPath) || fem.PartUnits!=BasePart.Units.Millimeters) throw MeshError("CAD link or FEM units");
            var model=(FEModel)fem.BaseFEModel;var meshes=model.MeshManager.GetMeshes();
            if(meshes.Length!=1 || !(meshes[0] is Mesh3d) || Attr(meshes[0],"AI_REQUEST")!=j.Id) throw MeshError("Mesh identity");
            using(var nm=model.FenodeLabelMap) using(var em=model.FeelementLabelMap) {
                int count=em.NumElements,nodes=nm.NumNodes,label=0;
                if(count>limit) throw new Fault("CAE_MESH_LIMIT",count+" elements exceed "+limit,"Review max_elements or increase size_mm up to the shortest side");
                if(count<1 || nodes<4 || nodes>4*count) throw MeshError("Node or element count");
                var used=snapshot.nodes=new Dictionary<int,Point3d>();var parents=Enumerable.Range(0,count).ToArray();
                var faces=new Dictionary<Tuple<int,int,int>,int>();
                double min=double.MaxValue,total=0,worst=1;
                for(int i=0;i<count;i++) {
                    if(i%64==0) j.Check();
                    int next=em.AskNextElementLabel(label);if(next<=label) throw MeshError("Element label sequence");
                    label=next;var e=em.GetElement(label);var corners=e.GetNodes();
                    if(e.Label!=label || e.Shape.ToString()!="Tet" || corners.Length!=4 || e.NumberOfCornerNodes!=4) throw MeshError("Expected four-node tetrahedra");
                    var ids=corners.Select(n=>n.Label).ToArray();var p=new Point3d[4];
                    double lo=double.MaxValue,hi=0;
                    for(int r=0;r<4;r++) {
                        if(!used.TryGetValue(ids[r],out p[r])) used.Add(ids[r],p[r]=corners[r].Coordinates);
                        for(int k=0;k<r;k++) {
                            double x=p[k].X-p[r].X,y=p[k].Y-p[r].Y,z=p[k].Z-p[r].Z;
                            double len=x*x+y*y+z*z;lo=Math.Min(lo,len);hi=Math.Max(hi,len);
                        }
                    }
                    var v=TetVolume(p[0],p[1],p[2],p[3]);
                    if(!(v>0) || !(lo>0)) throw MeshError("Inverted or collapsed element "+label);
                    min=Math.Min(min,v);total+=v;worst=Math.Max(worst,Math.Sqrt(hi/lo));
                    snapshot.elements.Add(label,(int[])ids.Clone());
                    Array.Sort(ids);
                    for(int k=0;k<4;k++) {
                        var key=Tuple.Create(ids[k==0?1:0],ids[k<2?2:1],ids[k<3?3:2]);int other;
                        if(!faces.TryGetValue(key,out other)) faces.Add(key,i);
                        else {
                            if(other<0) throw MeshError("Non-manifold tetrahedron face");
                            parents[Root(parents,i)]=Root(parents,other);faces[key]=-1;
                        }
                    }
                }
                int groups=Enumerable.Range(0,count).Count(i=>parents[i]==i);
                if(used.Count!=nodes || groups!=1 || Math.Abs(total-volume)>volume*1e-7) throw MeshError("Disconnected nodes, isolated elements or CAD volume mismatch");
                return JObject.FromObject(new {name=meshes[0].Name,nodes,elements=count,element_type="CTETRA(4)",volume_mm3=total,
                    min_signed_volume_mm3=min,max_edge_ratio=worst,unused_nodes=nodes-used.Count,face_connected_groups=groups,cad_volume_mm3=volume});
            }
        }
        static void RestoreCad(Part cad) {
            if(S.Parts.BaseWork==cad && S.Parts.Display==cad) return;
            PartLoadStatus load;
            S.Parts.SetActiveDisplay(cad,DisplayPartOption.ReplaceExisting,PartDisplayPartWorkPartOption.SameAsDisplay,out load);
            using(load) {if(P!=cad || S.Parts.Display!=cad) throw MeshError("CAD display restore failed");}
        }
        static void CloseFem(ref FemPart fem,Part cad) {
            if(fem!=null) {fem.Close(BasePart.CloseWholeTree.False,BasePart.CloseModified.CloseModified,null);fem=null;}
            RestoreCad(cad);
        }
        static void BuildTet(Job j,FemPart fem,Part cad,Body solid,double size) {
            string solver,analysis;fem.GetSolverAndAnalysisType(out solver,out analysis);
            if(solver!="NX NASTRAN" || analysis!="Structural") throw new Fault("CAPABILITY_UNAVAILABLE","Missing structural FEM template data","Check Simcenter Nastran metric templates");
            using(var options=fem.NewFemCreationOptions()) using(var sync=fem.NewFemSynchronizeOptions()) {
                options.SetCadData(cad,"");options.SetAutoGenIdeal(false);
                options.SetGeometryOptions(FemCreationOptions.UseBodiesOption.SelectedBodies,new[]{solid},sync);
                options.SetSolverOptions(solver,analysis,BaseFemPart.AxisymAbstractionType.None);fem.FinalizeCreation(options);
            }
            var model=(FEModel)fem.BaseFEModel;model.UpdateFemodel();j.Check();
            var manager=(MeshManager)model.MeshManager;var mb=manager.CreateMesh3dTetBuilder(null);
            try {
                mb.ElementType.DestinationCollector.AutomaticMode=true;mb.ElementType.ElementTypeName="CTETRA(4)";
                mb.SelectionList.Add(fem.Bodies.ToArray().Single());
                mb.PropertyTable.SetBaseScalarWithDataPropertyValue("quad mesh overall edge size",size,fem.UnitCollection.FindObject("MilliMeter"));
                mb.CommitMesh().Single().SetUserAttribute("AI_REQUEST",-1,j.Id,Update.Option.Now);
            } finally {mb.Destroy();}
        }
        static object CreateFemMesh(Job j) {
            var a=j.Args;Fields(a,"work ref size_mm max_elements undo_history");
            if(Text(a,"undo_history")!="allow_reset" || a["max_elements"]==null) throw Invalid("undo_history or max_elements");
            var size=Number(a["size_mm"],"size_mm",.1,100);int limit=PageNumber(a,"max_elements",1,20000,0);
            var cad=P;RequireSaved();
            if(S.Parts.ToArray().Length!=1 || cad.DrawingSheets.ToArray().Length!=0 || HasCamSetup() || Children().Any() || cad.Bodies.ToArray().Length!=1)
                throw new Fault("CAE_MESH_CONTEXT","Requires one saved CAD part, one solid, no drawing, assembly or CAM","Use a dedicated NX session. FEM creation clears undo history");
            string gen=Generation(),match;var body=Resolve(Text(a,"ref",140),gen,out match);var solid=body.native as Body;
            if(body.kind!="body" || match!="native" || solid==null || !solid.IsSolidBody) throw Invalid("current body reference");
            var box=Bounds(solid);var dims=Enumerable.Range(0,3).Select(k=>box[k+3]-box[k]).ToArray();double volume=dims[0]*dims[1]*dims[2];
            if(!CamBox(solid,box) || size>dims.Min()+1e-7 || volume/Math.Pow(size,3)>2500 || dims.Max()/size>200)
                throw Invalid("axis-aligned block, size <= shortest side, longest/size <= 200, volume/size^3 <= 2500");
            ModuleStatus("cae_capabilities",new JObject());
            string cadHash=SavedHash(cad),leaf="nx"+Guid.NewGuid().ToString("N")+".fem";
            var path=Paths.Check(Entry.Output,leaf,".fem");FemPart fem=null;string rollback="not_started";
            Session.UndoMarkId mark=default(Session.UndoMarkId);bool marked=false;
            try {
                const string template="FemNxNastranMetric.fem";var b=S.Parts.FileNew();
                try {
                    if(!b.GetAvailableTemplates().Contains(template)) throw new Fault("CAPABILITY_UNAVAILABLE",template,"Check metric Simcenter Nastran template installation");
                    b.ApplicationName="CaeFemTemplate";b.UseBlankTemplate=false;b.TemplateFileName=template;b.Units=Part.Units.Millimeters;
                    b.TemplatePresentationName="Simcenter Nastran";b.NewFileName=path;b.MakeDisplayedPart=true;
                    j.Check();lastId=null;fem=(FemPart)b.Commit();
                } finally {try {b.Destroy();} catch(NXException) {if(fem!=null) throw;}}
                if(fem!=S.Parts.BaseWork || !Same(fem.FullPath,path)) throw MeshError("Unexpected FEM work part");
                mark=S.SetUndoMark(Session.MarkVisibility.Visible,"NX MCP FEM");marked=true;
                BuildTet(j,fem,cad,solid,size);
                var first=new FemSnapshot();var info=InspectTet(j,fem,cad,volume,limit,first);j.Check();
                Paths.Check(Entry.Output,leaf,".fem");
                using(var st=fem.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False)) {
                    if(st.NumberUnsavedParts>0 || st.NumberUnsavedObjects>0) throw MeshError("FEM save incomplete");
                }
                marked=false;rollback="saved_file_retained";CloseFem(ref fem,cad);
                string hash=FileDigest(Paths.Check(Entry.Output,leaf,".fem",true));PartLoadStatus load;
                if(!Same(path,Paths.Check(Entry.Output,leaf,".fem",true)) || SavedHash(cad)!=cadHash) throw Stale();
                fem=(FemPart)S.Parts.OpenBaseDisplay(path,out load);
                using(load) {if(load.NumberUnloadedParts!=0 || !Same(fem.FullPath,path)) throw MeshError("FEM reopen incomplete");}
                var snapshot=new FemSnapshot{leaf=leaf,hash=hash,cadHash=cadHash,bounds=box};
                var verified=InspectTet(j,fem,cad,volume,limit,snapshot);
                if(first.nodes.Any(n=>!snapshot.nodes[n.Key].Equals(n.Value)) || first.elements.Any(e=>!snapshot.elements[e.Key].SequenceEqual(e.Value)))
                    throw MeshError("Node positions or connectivity changed after reopen");
                if(!JToken.DeepEquals(verified,info)) throw MeshError("FEM readback changed after reopen");
                CloseFem(ref fem,cad);
                var entity=new Entity("cae_object",null,"Mesh3d",gen,new {path,sha256=hash,cad_sha256=cadHash,size_mm=size,quality=verified}){
                    parent_ref=body.@ref,source_feature=body.source_feature,created_by_request=j.Id}.Finish(hash);
                snapshot.entity=entity;
                if(!snapshot.Live(Generation())) throw Stale();
                FemSnapshots.Add(snapshot);if(FemSnapshots.Count>32) FemSnapshots.RemoveAt(0);
                return new {work=Work(),entity,path,reopened=true,undo_history="reset",solved=false};
            } catch(Exception ex) {
                var fault=ex as Fault ?? new Fault("CAE_MESH_FAILED",ex.Message,"Check NX messages, FEM template and license. Verify display and retained file before retrying");
                if(marked) {
                    rollback="unverified";
                    try {
                        if(S.DoesUndoMarkExist(mark,null)) {
                            S.UndoToMark(mark,null);var model=(FEModel)fem.BaseFEModel;
                            using(var nodes=model.FenodeLabelMap) using(var elements=model.FeelementLabelMap)
                                if(nodes.NumNodes==0 && elements.NumElements==0 && model.MeshManager.GetMeshes().Length==0) rollback="mesh_undone";
                        }
                    } catch(Exception err) {fault.Error["rollback_error"]=err.Message;}
                }
                try {
                    if(fem==null) fem=S.Parts.ToArray().OfType<FemPart>().SingleOrDefault(p=>Same(p.FullPath,path));
                    CloseFem(ref fem,cad);
                } catch(Exception err) {fault.Error["restore_error"]=err.Message;}
                fault.Error["rollback"]=rollback;fault.Error["display_restored"]=S.Parts.BaseWork==cad && S.Parts.Display==cad;
                fault.Error["undo_history"]="may_be_reset";fault.Error["path"]=path;fault.Error["file_exists"]=File.Exists(path);
                throw fault;
            }
        }

    }
}
