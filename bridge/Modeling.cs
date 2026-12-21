using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Features;
using NXOpen.Utilities;
using BooleanType=NXOpen.GeometricUtilities.BooleanOperation.BooleanType;

namespace NxCad {
    internal static partial class Cad {
        static double[] Bounds(Body b) {return ExactBounds(b.Tag);}
        static double[] ExactBounds(Tag tag) {
            var min=new double[3]; var size=new double[3];
            var matrix=P.WCS.CoordinateSystem.Orientation.Element;
            if (Math.Abs(matrix.Xx-1)>1e-10 || Math.Abs(matrix.Yy-1)>1e-10 || Math.Abs(matrix.Zz-1)>1e-10)
                throw new Fault("WCS_ROTATED","Expected world axes","Align WCS to absolute axes");
            U.Modl.AskBoundingBoxExact(tag,Tag.Null,min,new double[3,3],size);
            return min.Concat(min.Zip(size,(a,d)=>a+d)).ToArray();
        }
        static object Box(Body[] bodies) {
            var all=bodies.Select(Bounds).ToArray();
            var min=Enumerable.Range(0,3).Select(i=>all.Min(b=>b[i])).ToArray();
            var max=Enumerable.Range(0,3).Select(i=>all.Max(b=>b[i+3])).ToArray();
            return new {min=min,max=max,size=max.Zip(min,(x,y)=>x-y).ToArray(),unit="mm"};
        }
        static object Mass(Body[] bodies) {
            var values=new double[47];var accuracy=new double[11];accuracy[0]=0.999999;
            // uf_modl_mass_props.h system 4 uses kg and metres. Density comes from NX solids.
            U.Modl.AskMassProps3d(bodies.Select(b=>b.Tag).ToArray(),bodies.Length,1,4,1,1,accuracy,values,new double[13]);
            return new {area_mm2=values[0]*1e6,volume_mm3=values[1]*1e9,mass_kg=values[2],solid_count=bodies.Length};
        }
        static Expression GetExpr(string name) {
            var e=P.Expressions.ToArray().SingleOrDefault(x=>string.Equals(x.Name,name,StringComparison.OrdinalIgnoreCase));
            if(e==null) throw new Fault("EXPRESSION_NOT_FOUND",name,"Read get_expressions");
            return e;
        }
        static string Edit(string op,JObject a) {
            if(op=="update_model") return null;
            if(op=="create_expression" || op=="set_expression") {
                var name=Name(a,"name");var value=Number(a["value"],"value");
                var mm=P.UnitCollection.FindObject("MilliMeter");
                if(op=="create_expression") P.Expressions.CreateWithUnits(name+"="+Dim(value),mm);
                else {
                    var e=GetExpr(name);
                    if(e.Units!=mm || e.IsRightHandSideLockedFromEdit) throw new Fault("EXPRESSION_LOCKED","Requires an editable millimeter expression","Read get_expressions");
                    P.Expressions.Edit(e,Dim(value));
                }
                return null;
            }
            string id=Name(a,"ref");
            if(op=="edit_spline_curve") {StudioSpline(a,Find(id));return id;}
            if(op=="set_attr" || op=="rename_feature" || op=="suppress_ref" || op=="delete_ref") {
                var target=Find(id);
                if(op=="set_attr") {
                    string key=Name(a,"key");
                    if(key.StartsWith("AI_",StringComparison.OrdinalIgnoreCase)) throw new Fault("RESERVED_ATTRIBUTE",key);
                    target.SetUserAttribute(key,-1,Text(a,"value",120),Update.Option.Now);
                } else if(op=="rename_feature") target.SetName(Text(a,"name"));
                else if(op=="suppress_ref") {
                    if(a["suppressed"]==null || a["suppressed"].Type!=JTokenType.Boolean) throw Invalid("suppressed");
                    if((bool)a["suppressed"]) target.Suppress(); else target.Unsuppress();
                } else {
                    if(target.GetChildren().Length>0) throw new Fault("HAS_DEPENDENTS","Delete child features first");
                    if(S.UpdateManager.AddToDeleteList(target)!=0) throw new Fault("DELETE_FAILED",id);
                    return null;
                }
                return id;
            }
            if(Find(id,true)!=null || ComponentByRef(id,true)!=null) throw new Fault("REF_EXISTS",id,"Choose a unique ref");
            Feature f;
            switch(op) {
                case "create_block": f=Block(a);break;
                case "create_cylinder": f=Cylinder(a,new Vector3d(0,0,1));break;
                case "create_oriented_cylinder":
                    Fields(a,"work expected_checkpoint "+PreviewFields[op]);
                    var axis=Vector(a["direction"],"direction",3);
                    if(Math.Abs(axis.Sum(v=>v*v)-1)>1e-8) throw Invalid("unit direction");
                    f=Cylinder(a,new Vector3d(axis[0],axis[1],axis[2]));break;
                case "create_oriented_hole": f=DirectedHole(a);break;
                case "create_hole": f=Hole(a);break;
                case "create_oriented_drilled_hole": f=DrilledHole(a,true);break;
                case "create_drilled_hole": f=DrilledHole(a,false);break;
                case "create_plate_draft": f=PlateDraft(a);break;
                case "create_internal_thread": f=InternalThread(a);break;
                default: f=SurfaceOps.Contains(op)?SurfaceEdit(op,a):Advanced(op,a);break;
            }
            if(f==null) throw new Fault("BUILDER_FAILED",op);
            f.SetUserAttribute("AI_REF",-1,id,Update.Option.Now);
            Stamp(f);
            return id;
        }
        static Feature Block(JObject a) {
            var o=Vector(a["origin"],"origin",3);
            var d=Vector(a["size"],"size",3,true);
            var b=P.Features.CreateBlockFeatureBuilder(null);
            try {
                b.Type=BlockFeatureBuilder.Types.OriginAndEdgeLengths;
                b.BooleanOption.Type=BooleanType.Create;
                b.SetOriginAndLengths(new Point3d(o[0],o[1],o[2]),Dim(d[0]),Dim(d[1]),Dim(d[2]));
                return b.CommitFeature();
            } finally {b.Destroy();}
        }
        static Feature Cylinder(JObject a,Vector3d axis) {
            var o=Vector(a["origin"],"origin",3);
            var b=P.Features.CreateCylinderBuilder(null);
            try {
                b.Type=CylinderBuilder.Types.AxisDiameterAndHeight;
                b.Origin=new Point3d(o[0],o[1],o[2]);b.Direction=axis;
                b.Diameter.RightHandSide=Dim(Number(a["diameter"],"diameter"));
                b.Height.RightHandSide=Dim(Number(a["height"],"height"));
                b.BooleanOption.Type=BooleanType.Create;
                return b.CommitFeature();
            } finally {b.Destroy();}
        }
        static Face EndFace(Body body,double x,double y,double z) {
            var matches=body.GetFaces().Where(face=>{
                if (face.SolidFaceType!=Face.FaceType.Planar) return false;
                var p=new double[3];var dir=new double[3];int type,sense,inside;double r,t;
                U.Modl.AskFaceData(face.Tag,out type,p,dir,new double[6],out r,out t,out sense);
                if(Math.Abs(dir[2])<0.999999 || Math.Abs(p[2]-z)>0.0001) return false;
                U.Modl.AskPointContainment(new[]{x,y,z},face.Tag,out inside);
                return inside==1;
            }).ToArray();
            if(matches.Length!=1) throw new Fault("FACE_AMBIGUOUS","Found "+matches.Length+" candidate faces at Z="+Dim(z),"Choose a center inside one planar top and bottom face");
            return matches[0];
        }
        static Face PlanarEntry(Body body,double[] center,double[] inward,double radius) {
            var hits=body.GetFaces().Where(face=>{
                if(face.SolidFaceType!=Face.FaceType.Planar) return false;
                int type,sense,inside;double r,t;var dir=new double[3];var pt=new double[3];
                U.Modl.AskFaceData(face.Tag,out type,pt,dir,new double[6],out r,out t,out sense);
                if(dir.Zip(inward,(x,y)=>x*y).Sum()>-0.99999999 ||
                    Math.Abs(center.Zip(pt,(x,y)=>x-y).Zip(dir,(x,y)=>x*y).Sum())>1e-6) return false;
                U.Modl.AskPointContainment(center,face.Tag,out inside);
                return inside==1;
            }).ToArray();
            if(hits.Length!=1) throw new Fault("FACE_AMBIGUOUS","Expected one perpendicular end face","Check entry, exit, direction and depth");
            foreach(var edge in hits[0].GetEdges()) {
                double gap;U.Modl.AskMinimumDist(Tag.Null,edge.Tag,1,center,0,new double[3],out gap,new double[3],new double[3]);
                if(gap<=radius+1e-6) throw Invalid("hole edge clearance");
            }
            return hits[0];
        }
        static Feature DirectedHole(JObject a) {
            Fields(a,"work expected_checkpoint "+PreviewFields["create_oriented_hole"]);
            var body=Solid(Name(a,"target"));var entry=Vector(a["entry"],"entry",3);var dir=Vector(a["direction"],"direction",3);
            if(Math.Abs(dir.Sum(x=>x*x)-1)>1e-8) throw Invalid("unit direction");
            double depth=Number(a["depth"],"depth"),diameter=Number(a["diameter"],"diameter");
            var exit=entry.Zip(dir,(x,y)=>x+depth*y).ToArray();
            var start=PlanarEntry(body,entry,dir,diameter/2);var end=PlanarEntry(body,exit,dir.Select(v=>-v).ToArray(),diameter/2);
            var name=Name(a,"expression");
            P.Expressions.CreateWithUnits(name+"="+Dim(diameter),P.UnitCollection.FindObject("MilliMeter"));
            Tag tag;U.Modl.CreateSimpleHole(entry,dir,name,Dim(depth),"118",start.Tag,end.Tag,out tag);
            return (Feature)NXObjectManager.Get(tag);
        }
        static Feature Hole(JObject a) {
            var body=Solid(Name(a,"target"));
            var box=Bounds(body);
            var xy=Vector(a["center"],"center",2);
            double d=Number(a["diameter"],"diameter");
            for(int i=0;i<2;i++) if(xy[i]-d/2<=box[i] || xy[i]+d/2>=box[i+3]) throw Invalid("hole clearance");
            var top=EndFace(body,xy[0],xy[1],box[5]);
            var bottom=EndFace(body,xy[0],xy[1],box[2]);
            var expr=Name(a,"expression");
            P.Expressions.CreateWithUnits(expr+"="+Dim(d),P.UnitCollection.FindObject("MilliMeter"));
            Tag tag;
            U.Modl.CreateSimpleHole(new[]{xy[0],xy[1],box[5]},new[]{0.0,0.0,-1.0},expr,Dim(box[5]-box[2]),"118",top.Tag,bottom.Tag,out tag);
            return (Feature)NXObjectManager.Get(tag);
        }
        static Feature PlateDraft(JObject a) {
            Fields(a,"work expected_checkpoint ref target angle");
            var target=Name(a,"target");var body=Solid(target);var source=Find(target);
            double angle=Number(a["angle"],"angle",0.1,30);
            var faces=body.GetFaces();
            if(faces.Length!=6 || body.GetFeatures().Length!=1 || faces.Any(f=>f.SolidFaceType!=Face.FaceType.Planar))
                throw Invalid("unmodified rectangular stock");
            double[] origin;double[][] axes;
            if(source.FeatureType=="BLOCK") {
                origin=Bounds(body).Take(3).ToArray();
                axes=new[]{new[]{1d,0,0},new[]{0d,1,0},new[]{0d,0,1}};
            } else {
                var profiles=source.GetParents().OfType<SketchFeature>().Where(f=>Attr(f,"AI_PLANE")=="local").ToArray();
                if(source.FeatureType!="EXTRUDE" || profiles.Length!=1) throw Invalid("rectangular extrusion from a local sketch");
                var sketch=profiles[0].Sketch;origin=XYZ(sketch.Origin);
                var m=Axes(sketch.Orientation.Element);
                axes=new[]{m.Take(3).ToArray(),m.Skip(3).Take(3).ToArray(),m.Skip(6).ToArray()};
            }
            var planes=faces.Select(face=>{
                int type,sense;double r,t;var dir=new double[3];var pt=new double[3];
                U.Modl.AskFaceData(face.Tag,out type,pt,dir,new double[6],out r,out t,out sense);
                var axis=Array.FindIndex(axes,v=>Gap3(v,dir)<1e-8 || Gap3(v,dir.Select(x=>-x).ToArray())<1e-8);
                if(axis<0) throw Invalid("faces perpendicular to local axes");
                return new {face.Tag,axis,offset=Dot3(axes[axis],pt.Zip(origin,(x,y)=>x-y).ToArray())};
            }).ToArray();
            var pairs=Enumerable.Range(0,3).Select(i=>planes.Where(f=>f.axis==i).Select(f=>f.offset).OrderBy(x=>x).ToArray()).ToArray();
            if(pairs.Any(p=>p.Length!=2) || Math.Abs(pairs[2][0])>1e-6 || pairs[2][1]<=0 ||
                2*pairs[2][1]*Math.Tan(angle*Math.PI/180)>=pairs.Take(2).Min(p=>p[1]-p[0])) throw Invalid("rectangular stock and draft angle");
            var sides=planes.Where(f=>f.axis!=2).Select(f=>f.Tag).ToArray();
            Tag tag;U.Modl.CreateFaceTaper(origin,axes[2],Dim(angle),sides,out tag);
            return (Feature)NXObjectManager.Get(tag);
        }
        static object ThreadInfo(Feature feature) {
            var hole=Attr(feature,"AI_THREAD");
            if(feature.Suppressed || hole==null) return null;
            // Opening a 1926 thread edit builder during reads creates an unused expression.
            var depth=feature.GetExpressions().SingleOrDefault(e=>e.Name==Attr(feature,"AI_THREAD_DEPTH"));
            var parent=feature.GetParents().SingleOrDefault(f=>Same(Ref(f),hole) && !f.Suppressed);
            return new {hole=hole,creation_size=Attr(feature,"AI_THREAD_SIZE"),creation_hand=Attr(feature,"AI_THREAD_HAND"),
                depth_mm=depth==null?(double?)null:depth.Value,kind=feature.FeatureType,attached=parent!=null,
                parameters=feature.GetExpressions().Select(ExprInfo).ToArray()};
        }
        static Feature InternalThread(JObject a) {
            Fields(a,"work expected_checkpoint ref target size depth");
            string target=Name(a,"target"),size=Text(a,"size");var hole=Find(target);
            if(hole.Suppressed || hole.FeatureType!="SIMPLE HOLE" || Features().Any(f=>Same(Attr(f,"AI_THREAD"),target))) throw Invalid("unthreaded active SIMPLE HOLE");
            var entity=HoleEntity(hole,Generation());var center=entity.world_point;
            var wall=hole.GetFaces().Single(f=>f.SolidFaceType==Face.FaceType.Cylindrical);
            double bore=(double)JObject.FromObject(entity.geometric_size)["diameter_mm"];
            double depth=Number(a["depth"],"depth",1);
            var edges=wall.GetEdges();
            if(size!="M6 x 1.0" || Math.Abs(bore-5)>1e-6 || edges.Length!=2) throw Invalid("M6 x 1.0, uninterrupted 5 mm tap drill");
            var rims=edges.Select(edge=>{
                var arc=FullCircleCenter(edge);
                if(arc==null) throw Invalid("full circular thread rims");
                double distance=Dot3(entity.direction,arc.Zip(center,(x,y)=>x-y).ToArray());
                if(Gap3(arc,center.Zip(entity.direction,(x,y)=>x+y*distance).ToArray())>1e-6) throw Invalid("coaxial thread rims");
                return new {edge,distance};
            }).OrderBy(r=>r.distance).ToArray();
            if(Math.Abs(rims[0].distance)>1e-6 || depth>rims[1].distance+1e-6) throw Invalid("thread entry and axial depth");
            var start=rims[0].edge.GetFaces().Where(f=>f.SolidFaceType==Face.FaceType.Planar).ToArray();
            if(start.Length!=1) throw Invalid("unique thread start face");
            NXOpen.Features.Thread feature;string depthName,hand,creationSize;
            var t=P.Features.CreateThreadBuilder(null);
            try {
                t.ThreadType=ThreadBuilder.Type.Symbolic;t.CylindricalFace.Value=wall;t.StartObject.Value=start[0];
                t.ThreadStandard="Metric Coarse";t.ThreadSize=size;t.RadialEngage="0.75";t.ThreadMethod="CUT";
                t.HolePreference=ThreadBuilder.HoleSizePreference.TapDrillDiameter;
                t.ThreadHandedness=ThreadBuilder.Handedness.RightHand;t.ThreadLimit=ThreadBuilder.LimitOption.Value;
                t.ThreadLength.RightHandSide=Dim(depth);
                if(!t.Validate()) throw Invalid("thread selection");
                feature=(NXOpen.Features.Thread)t.CommitFeature();
                if(t.CylindricalFace.Value.Tag!=wall.Tag || t.StartObject.Value.Tag!=start[0].Tag || t.ThreadStandard!="Metric Coarse" || t.ThreadSize!=size ||
                    Math.Abs(t.ThreadLength.Value-depth)>1e-6 || Math.Abs(t.TapDrillDiameter-bore)>1e-6 || t.ThreadHandedness!=ThreadBuilder.Handedness.RightHand)
                    throw new Fault("MODEL_MISMATCH","Thread association or dimensions changed","Inspect thread, wall and entry face");
                depthName=t.ThreadLength.Name;hand=t.ThreadHandedness.ToString();creationSize=t.ThreadSize;
            } finally {t.Destroy();}
            feature.SetUserAttribute("AI_THREAD",-1,target,Update.Option.Now);
            feature.SetUserAttribute("AI_THREAD_DEPTH",-1,depthName,Update.Option.Now);
            feature.SetUserAttribute("AI_THREAD_SIZE",-1,creationSize,Update.Option.Now);
            feature.SetUserAttribute("AI_THREAD_HAND",-1,hand,Update.Option.Now);
            return feature;
        }
        static double EdgeHeight(Edge edge) {var box=new double[6];U.Modl.AskBoundingBox(edge.Tag,box);return box[2];}
        static Feature DrilledHole(JObject a,bool oriented) {
            Fields(a,"work expected_checkpoint "+PreviewFields[oriented?"create_oriented_drilled_hole":"create_drilled_hole"]);
            var drill=a["drill"] as JObject;
            if(drill==null) throw Invalid("drill");
            string group=Text(drill,"kind");
            Fields(drill,group=="blind"?"kind depth tip_angle":group=="counterbore"?"kind recess_diameter recess_depth":"kind recess_diameter included_angle");
            a=(JObject)a.DeepClone();a.Remove("drill");a.Merge(drill);
            string kind=Text(a,"kind");
            var body=Solid(Name(a,"target"));double height;double[] at,down;Face top,bottom=null;
            double d=Number(a["diameter"],"diameter");
            double outer=kind=="blind"?d:Number(a["recess_diameter"],"recess_diameter",d+0.001);
            if(oriented) {
                height=Number(a["thickness"],"thickness");at=Vector(a["entry"],"entry",3);down=Vector(a["direction"],"direction",3);
                if(Math.Abs(down.Sum(x=>x*x)-1)>1e-8) throw Invalid("unit direction");
                top=PlanarEntry(body,at,down,outer/2);
                bottom=PlanarEntry(body,at.Zip(down,(x,y)=>x+height*y).ToArray(),down.Select(v=>-v).ToArray(),d/2);
            } else {
                var box=Bounds(body);height=box[5]-box[2];var xy=Vector(a["center"],"center",2);
                at=new[]{xy[0],xy[1],box[5]};down=new[]{0d,0d,-1d};
                for(int i=0;i<2;i++) if(xy[i]-outer/2<=box[i] || xy[i]+outer/2>=box[i+3]) throw Invalid("hole clearance");
                top=EndFace(body,xy[0],xy[1],box[5]);
                if(kind!="blind") bottom=EndFace(body,xy[0],xy[1],box[2]);
            }
            var expr=Name(a,"expression");Tag tag;
            P.Expressions.CreateWithUnits(expr+"="+Dim(d),P.UnitCollection.FindObject("MilliMeter"));
            if(kind=="blind") {
                double depth=Number(a["depth"],"depth"),tip=Number(a["tip_angle"],"tip_angle",30,180);
                if(depth+ConeDepth(d,tip)>=height) throw Invalid("blind hole tip clearance");
                // UF uses 0 for a flat bottom. The model spec describes the included angle.
                U.Modl.CreateSimpleHole(at,down,expr,Dim(depth),tip==180?"0":Dim(tip),top.Tag,Tag.Null,out tag);
            } else {
                if(kind=="counterbore") {
                    double depth=Number(a["recess_depth"],"recess_depth");
                    if(depth>=height) throw Invalid("recess depth");
                    U.Modl.CreateCBoreHole(at,down,expr,Dim(height),Dim(outer),Dim(depth),"118",top.Tag,bottom.Tag,out tag);
                } else if(kind=="countersink") {
                    double angle=Number(a["included_angle"],"included_angle",30,170);
                    if(ConeDepth(outer-d,angle)>=height) throw Invalid("countersink depth");
                    U.Modl.CreateCSunkHole(at,down,expr,Dim(height),Dim(outer),Dim(angle),"118",top.Tag,bottom.Tag,out tag);
                } else throw Invalid("hole kind");
            }
            var f=(Feature)NXObjectManager.Get(tag);
            f.SetUserAttribute("AI_DRILL",-1,kind,Update.Option.Now);
            return f;
        }
    }
}

