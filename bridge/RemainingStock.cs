using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.CAM;
using NXOpen.UF;
using Operation=NXOpen.CAM.Operation;

namespace NxCad {
    internal static partial class Cad {
        static Fault IpwError(string detail) {
            return new Fault("CAM_IPW_INCOMPLETE",detail,"Inspect the 3D IPW, stock and toolpath in NX before retrying");
        }

        // GetInputIpw returns a caller-owned faceted body. Never delete a pre-existing object.
        static double ReadIpw(Operation op,Job job,Session.UndoMarkId mark,HashSet<Tag> original,
                              Body target,double threshold,out int count,out object deviations) {
            var body=op.GetInputIpw() as NXOpen.Facet.FacetedBody;
            if(body==null || original.Contains(body.Tag)) throw IpwError("No independent IPW body");
            try {
                U.Facet.AskNFacetsInModel(body.Tag,out count);
                if(count<4 || count>50000) throw IpwError("Expected 4 to 50000 facets, found "+count);
                double volume=body.Volume;
                if(!(volume>0) || double.IsInfinity(volume)) throw IpwError("Invalid IPW volume");
                deviations=null;
                if(target!=null) deviations=SampleIpw(job,body.Tag,target.Tag,count,threshold);
                return volume;
            } finally {
                if(S.UpdateManager.AddObjectsToDeleteList(new TaggedObject[]{body})!=0 || S.UpdateManager.DoUpdate(mark)!=0)
                    throw IpwError("Could not release the IPW body");
            }
        }

        static object SampleIpw(Job job,Tag ipw,Tag target,int count,double threshold) {
            int maxVertices;U.Facet.AskMaxFacetVerts(ipw,out maxVertices);
            if(maxVertices<3 || maxVertices>32) throw IpwError("Invalid facet size");
            var vertices=new double[maxVertices,3];
            int id=UFConstants.UF_FACET_NULL_FACET_ID,excess=0,outside=0;
            double worst=0;double[] sample=null,nearest=null;
            for(int i=0;i<count;i++) {
                if(i%64==0) job.Check();
                U.Facet.CycleFacets(ipw,ref id);
                if(id==UFConstants.UF_FACET_NULL_FACET_ID) throw IpwError("Truncated facet data");
                int n;U.Facet.AskVerticesOfFacet(ipw,id,out n,vertices);
                if(n!=3) throw IpwError("Expected triangular IPW");
                var point=new double[3];
                for(int k=0;k<3;k++) point[k]=(vertices[0,k]+vertices[1,k]+vertices[2,k])/3;
                int location;U.Modl.AskPointContainment(point,target,out location);
                if(location==1 || location==3) continue;
                if(location!=2) throw IpwError("Unknown point containment");
                outside++;
                double gap;var hit=new double[3];
                U.Modl.AskMinimumDist(Tag.Null,target,1,point,0,new double[3],out gap,new double[3],hit);
                if(!(gap>=0) || double.IsInfinity(gap)) throw IpwError("Invalid sample distance");
                if(gap>threshold) excess++;
                if(gap>worst) {worst=gap;sample=point;nearest=hit;}
            }
            return new {method="IPW triangle centroids to design solid",samples=count,outside_samples=outside,
                threshold_mm=threshold,threshold_source="user",above_threshold=excess,
                status=excess>0?"possible_undercut":"no_sample_above_threshold",max_sampled_mm=worst,
                ipw_point_mm=sample,nearest_target_mm=nearest,
                limitations="Includes intentional stock and unmachined faces. Facet error and unsampled areas may affect findings. Check gouges separately."};
        }

        static object InspectStock(Job job,CAMSetup setup,Operation op,Session.UndoMarkId mark,HashSet<Tag> original,double threshold) {
            var program=op.GetParent(CAMSetup.View.ProgramOrder);var workpiece=op.GetParent(CAMSetup.View.Geometry);
            if(program==null || workpiece==null || Attr(workpiece,"AI_SETUP")==null ||
               !program.GetMembers().Select(m=>m.Tag).SequenceEqual(new[]{op.Tag})) throw IpwError("Expected one program operation on a bridge workpiece");
            var geom=setup.CAMGroupCollection.CreateMillGeomBuilder(workpiece);Body target;
            try {
                var geo=geom.PartGeometry;geo.InitializeData(false);
                var objects=geo.GeometryList.GetContents().SelectMany(g=>g.ScCollector.GetObjects()).ToArray();
                target=objects.Length==1?objects[0] as Body:null;
                if(target==null || !target.IsSolidBody || !DesignBodies(P).Any(item=>item.Tag==target.Tag)) throw IpwError("Ambiguous or missing target");
            } finally {geom.Destroy();}
            var targetRef=BodyEntity(target,Generation()).@ref;
            double design=(double)JObject.FromObject(Mass(new[]{target}))["volume_mm3"];
            int inputCount,outputCount;object unused,samples;
            double blank=ReadIpw(op,job,mark,original,null,threshold,out inputCount,out unused);
            job.Check();op.GenerateIpw(false,false);job.Check();
            // NX 1926 exposes only the input. Read it on a temporary 3D IPW consumer
            // immediately after the original operation. Never generate a second path.
            var ops=setup.CAMOperationCollection;
            var next=ops.Create(program,op.GetParent(CAMSetup.View.MachineMethod),op.GetParent(CAMSetup.View.MachineTool),
                workpiece,"mill_contour","CAVITY_MILL",OperationCollection.UseDefaultName.True,"TEMP");
            var b=ops.CreateCavityMillingBuilder(next);
            try {b.CutParameters.IpwType=CutParametersIpwTypes.ThreeDimension;b.Commit();}
            finally {b.Destroy();}
            if(!program.GetMembers().Select(m=>m.Tag).SequenceEqual(new[]{op.Tag,next.Tag})) throw IpwError("Unexpected program order");
            Checkpoint(job.Args,"ipw_consumer");
            double cut=ReadIpw(next,job,mark,original,target,threshold,out outputCount,out samples);
            if(cut>=blank) throw IpwError("No measurable stock removal");
            return new {operation=Attr(op,"AI_CAM_REF"),target_ref=targetRef,target_at_creation=Attr(op,"AI_TARGET"),
                source="NX GenerateIpw and next operation GetInputIpw",input_facets=inputCount,output_facets=outputCount,
                input_ipw_mm3=blank,output_ipw_mm3=cut,removed_mm3=blank-cut,design_mm3=design,net_vs_design_mm3=cut-design,
                volume_scope="Signed net difference includes faceting error. Local excess and missing material can cancel.",
                remaining_stock=samples,collision="not_checked",gouge="not_checked",nc_output=false};
        }

        static object RemainingStock(Job job) {
            var a=job.Args;
#if TEST_HARNESS
            Fields(a,"work ref threshold_mm test_fault");
#else
            Fields(a,"work ref threshold_mm");
#endif
            double threshold=Number(a["threshold_mm"],"threshold_mm",.001,1000);
            ModuleStatus("cam_capabilities",new JObject());
            var op=CurrentPath(new JObject{{"ref",Name(a,"ref")}});var setup=CurrentSetup();
            if(!Installed(@"MACH\resource\template_part\metric\mill_contour.prt") ||
               !S.CAMSession.GetTemplateSubtypes("mill_contour",CAMSession.ObjectSubtype.Operation).Contains("CAVITY_MILL"))
                throw new Fault("CAPABILITY_UNAVAILABLE","mill_contour/CAVITY_MILL","Check metric CAM templates");
            if(setup.CAMOperationCollection.ToArray().Length!=1) throw IpwError("Single-operation setup required");
            var status=op.GetStatus();
            if(status==CAMObject.Status.Regen) throw new Fault("CAM_STALE",op.Name,"Regenerate the path in NX and review the setup");
            var modified=P.IsModified;var length=op.GetToolpathLength();var tag=op.Tag;
            var gouge=op.GougeCheckStatus;var events=op.GetPath().NumberOfToolpathEvents;
            var original=new HashSet<Tag>(P.FacetedBodies.ToArray().Select(x=>x.Tag));
            var solids=new HashSet<Tag>(P.Bodies.ToArray().Select(x=>x.Tag));
            var fingerprint=CamFingerprint();
            var mark=S.SetUndoMark(Session.MarkVisibility.Invisible,"Inspect remaining stock");
            Fault failure=null;object result=null;
            try {
                result=InspectStock(job,setup,op,mark,original,threshold);job.Check();
            } catch(Exception ex) {
                failure=ex as Fault ?? IpwError(ex.Message);
                if(ex is NXException) failure.Error["nx_code"]=((NXException)ex).ErrorCode;
            } finally {
                try {
                    S.UndoToMark(mark,null);S.DeleteUndoMark(mark,null);
                    if(!setup.CAMOperationCollection.ToArray().Select(x=>x.Tag).SequenceEqual(new[]{tag}) ||
                       !original.SetEquals(P.FacetedBodies.ToArray().Select(x=>x.Tag)) || !solids.SetEquals(P.Bodies.ToArray().Select(x=>x.Tag)) ||
                       length!=op.GetToolpathLength() || events!=op.GetPath().NumberOfToolpathEvents || gouge!=op.GougeCheckStatus ||
                       status!=op.GetStatus() || fingerprint!=CamFingerprint() || modified!=P.IsModified)
                        throw IpwError("State changed after IPW inspection");
                } catch(Exception ex) {
                    lastId=null;modelRevision++;
                    var error=new Fault("CAM_IPW_RESTORE_FAILED",ex.Message,"Stop editing and inspect the NX workpiece and undo history");
                    error.Error["rollback"]="failed";if(failure!=null) error.Error["cause"]=failure.Error;throw error;
                }
            }
            if(failure!=null) {failure.Error["rollback"]="succeeded";throw failure;}
            return new {committed=false,rollback="succeeded",detail=result};
        }
    }
}

