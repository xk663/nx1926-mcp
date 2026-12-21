using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Features;
using NXOpen.Utilities;

namespace NxCad {
    internal static partial class Cad {
        static Point3d PointAt(JToken value) {
            var pt=Vector(value,"point",3);
            return new Point3d(pt[0],pt[1],pt[2]);
        }
        static Feature Datum(JObject a,bool plane) {
            var key=plane?"normal":"direction";
            Fields(a,"work ref origin expected_checkpoint "+key);
            var v=Vector(a[key],key,3);
            if(Math.Abs(v.Sum(t=>t*t)-1)>1e-8) throw Invalid("unit "+key);
            var p=PointAt(a["origin"]);var point=P.Points.CreatePoint(p);
            var vector=P.Directions.CreateDirection(p,new Vector3d(v[0],v[1],v[2]),SmartObject.UpdateOption.WithinModeling);
            if(plane) {
                var b=P.Features.CreateDatumPlaneBuilder(null);
                try {b.SetPointAndDirection(point,vector);return b.CommitFeature();} finally {b.Destroy();}
            } else {
                var b=P.Features.CreateDatumAxisBuilder(null);
                try {b.SetPointAndDirection(point,vector);return b.CommitFeature();} finally {b.Destroy();}
            }
        }
        static void DriveSide(Sketch sk,Line line,Sketch.ConstraintType type,Point3d location,string name,double size) {
            var first=new Sketch.DimensionGeometry{Geometry=line,AssocType=Sketch.AssocType.StartPoint,HelpPoint=line.StartPoint};
            var last=new Sketch.DimensionGeometry{Geometry=line,AssocType=Sketch.AssocType.EndPoint,HelpPoint=line.EndPoint};
            var expr=P.Expressions.CreateWithUnits(name+"="+Dim(size),P.UnitCollection.FindObject("MilliMeter"));
            var d=sk.CreateDimension(type,first,last,location,expr,Sketch.DimensionOption.CreateAsDriving);
            if(d.DimensionState!=SketchDimensionalConstraint.DimensionStateType.Driving || d.AssociatedExpression!=expr)
                throw Invalid("driving expression");
        }
        static Feature RectangleSketch(JObject args) {
            Fields(args,"work expected_checkpoint "+PreviewFields["create_rectangle_sketch"]);
            var a=(JObject)args.DeepClone();var w=Number(a["width"],"width");var h=Number(a["height"],"height");
            var width=Name(a,"width_expression");var height=Name(a,"height_expression");
            if(Same(width,height) || P.Expressions.ToArray().Any(e=>Same(width,e.Name) || Same(height,e.Name))) throw Invalid("unused expression names");
            a["points"]=new JArray(new JArray(0,0),new JArray(w,0),new JArray(w,h),new JArray(0,h),new JArray(0,0));
            a["constrain_axes"]=true;
            return Profile(a,true);
        }
        static Feature Profile(JObject a,bool rectangle=false) {
            var input=a["points"] as JArray;
            if(input==null || input.Count<4 || input.Count>65) throw Invalid("polygon size");
            var pts=input.Select(pt=>Vector(pt,"point",2)).ToArray();
            int n=pts.Length-1;
            ValidateProfile(pts);
            bool framed=a["x_axis"]!=null;
            var origin=framed?PointAt(a["origin"]):new Point3d(0,0,Number(a["z"],"z",-100000,100000));
            var x=framed?Vector(a["x_axis"],"x_axis",3):new[]{1d,0,0};
            var y=framed?Vector(a["y_axis"],"y_axis",3):new[]{0d,1,0};
            ValidateFrame(x,y);
            Func<double[],Point3d> convert=p=>new Point3d(origin.X+p[0]*x[0]+p[1]*y[0],origin.Y+p[0]*x[1]+p[1]*y[1],origin.Z+p[0]*x[2]+p[1]*y[2]);
            if(pts.Any(p=>XYZ(convert(p)).Any(v=>Math.Abs(v)>100000))) throw Invalid("world point");
            var builder=P.Sketches.CreateSketchInPlaceBuilder2(null);
            try {
                builder.Csystem=P.CoordinateSystems.CreateCoordinateSystem(origin,new Vector3d(x[0],x[1],x[2]),new Vector3d(y[0],y[1],y[2]));
                var sketch=(Sketch)builder.Commit();
                sketch.Activate(Sketch.ViewReorient.False);
                try {
                    var lines=new Line[n];
                    for(int i=0;i<n;i++) {
                        var line=P.Curves.CreateLine(convert(pts[i]),convert(pts[i+1]));
                        lines[i]=line;
                        sketch.AddGeometry(line,Sketch.InferConstraintsOption.InferCoincidentConstraints);
                        if(framed && (bool)a["constrain_axes"]) {
                            var segment=new Sketch.ConstraintGeometry(line,Sketch.ConstraintPointType.None,0);
                            if(pts[i][0]==pts[i+1][0]) sketch.CreateVerticalConstraint(segment);
                            else if(pts[i][1]==pts[i+1][1]) sketch.CreateHorizontalConstraint(segment);
                        }
                    }
                    if(rectangle) {
                        var w=pts[2][0];var h=pts[2][1];
                        sketch.CreateFixedConstraint(new Sketch.ConstraintGeometry(lines[0],Sketch.ConstraintPointType.StartVertex,0));
                        DriveSide(sketch,lines[0],Sketch.ConstraintType.HorizontalDim,convert(new[]{w/2,-5d}),Name(a,"width_expression"),w);
                        DriveSide(sketch,lines[1],Sketch.ConstraintType.VerticalDim,convert(new[]{w+5,h/2}),Name(a,"height_expression"),h);
                    }
                    sketch.Update();
                } finally {sketch.Deactivate(Sketch.ViewReorient.False,Sketch.UpdateLevel.Model);}
                if(framed) {
                    sketch.Feature.SetUserAttribute("AI_PLANE",-1,"local",Update.Option.Now);
                    int dof;var state=sketch.GetStatus(out dof);
                    if(rectangle && (dof!=0 || state!=Sketch.Status.WellConstrained)) throw Invalid("rectangle status "+state+" dof="+dof);
                    if(state!=Sketch.Status.UnderConstrained && state!=Sketch.Status.WellConstrained) throw Invalid("sketch status "+state);
                }
                return sketch.Feature;
            } finally {builder.Destroy();}
        }
        static Feature Sweep(JObject a,bool revolve) {
            var source=Find(Name(a,"sketch")) as SketchFeature;
            if(source==null || source.Suppressed) throw Invalid("active sketch ref");
            var profile=source.Sketch;
            var curves=profile.GetAllGeometry().OfType<Curve>().ToArray();
            if(curves.Length<3 || curves.Length>64) throw Invalid("sketch segments");
            Feature feature;
            if(revolve) {
                Tag[] tags;
                var angle=Dim(Number(a["angle"],"angle",0.1,360));
                U.Modl.CreateRevolved(curves.Select(c=>c.Tag).ToArray(),new[]{"0",angle},Vector(a["axis_origin"],"axis_origin",3),
                    new[]{1d,0d,0d},NXOpen.UF.FeatureSigns.Nullsign,out tags);
                if(tags.Length!=1) throw Invalid("single revolved solid");
                feature=(Feature)NXObjectManager.Get(tags[0]);
            } else {
                var section=P.Sections.CreateSection(0.0095,0.01,0.5);
                var rule=P.ScRuleFactory.CreateRuleCurveDumb(curves);
                section.AddToSection(new SelectionIntentRule[]{rule},curves[0],null,null,new Point3d(),Section.Mode.Create,false);
                var b=P.Features.CreateExtrudeBuilder(null);
                try {
                    b.Section=section;
                    var m=profile.Orientation.Element;
                    var direction=Attr(source,"AI_PLANE")=="local"?new Vector3d(m.Zx,m.Zy,m.Zz):new Vector3d(0,0,1);
                    b.Direction=P.Directions.CreateDirection(profile.Origin,direction,SmartObject.UpdateOption.WithinModeling);
                    b.Limits.StartExtend.Value.RightHandSide="0";
                    b.Limits.EndExtend.Value.RightHandSide=Dim(Number(a["height"],"height"));
                    feature=b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(!feature.GetBodies().Any(x=>x.IsSolidBody)) throw Invalid("sweep did not produce a solid");
            profile.Blank();
            return feature;
        }
        static double[] Middle(Edge e) {
            Point3d a,b;e.GetVertices(out a,out b);
            return new[]{(a.X+b.X)*0.5,(a.Y+b.Y)*0.5,(a.Z+b.Z)*0.5};
        }
        static Edge[] Straight(Body b) {return b.GetEdges().Where(e=>e.SolidEdgeType==Edge.EdgeType.Linear).ToArray();}
        static object Candidates(JObject a) {
            var body=Solid(Name(a,"target"));
            var gen=Generation();var parent=BodyEntity(body,gen);
            return new {generation=gen,edges=Straight(body).Select(e=>new {midpoint=Middle(e),length=e.GetLength(),entity_ref=EdgeEntity(e,parent,gen,"edge").@ref}).ToArray()};
        }
        static Feature Corner(JObject a,bool fillet) {
            var body=Solid(Name(a,"target"));
            var pt=Vector(a["midpoint"],"midpoint",3);
            var matches=Straight(body).Where(e=>Middle(e).Zip(pt,(x,y)=>Math.Abs(x-y)).Max()<0.001).ToArray();
            if(matches.Length!=1) throw new Fault("EDGE_AMBIGUOUS","Matching edges: "+matches.Length,"Refresh list_edges and select a unique straight midpoint");
            double d=Number(a["size"],"size");
            var box=Bounds(body);
            if(Enumerable.Range(0,3).Any(i=>box[i+3]-box[i]<=d)) throw Invalid("edge size");
            Tag tag;
            if(fillet) U.Modl.CreateBlend(Dim(d),new[]{matches[0].Tag},0,0,0,0.01,out tag);
            else U.Modl.CreateChamfer(1,Dim(d),Dim(d),"45",new[]{matches[0].Tag},out tag);
            return (Feature)NXObjectManager.Get(tag);
        }
        static Feature Pattern(JObject a,bool circular) {
            if(a["count"]==null || a["count"].Type!=JTokenType.Integer) throw Invalid("count");
            var count=Number(a["count"],"count",2,50);
            var source=Find(Name(a,"seed"));
            if(source.Suppressed || source.FeatureType!="SIMPLE HOLE") throw Invalid("seed must be an active SIMPLE HOLE");
            Tag tag;
            if(circular) {
                double pitch=Number(a["angle"],"angle",0.1,180);
                if(pitch*(count-1)>=360) throw Invalid("angular span");
                U.Modl.CreateCircularIset(0,Vector(a["center"],"center",3),new[]{0.0,0.0,1.0},Dim(count),Dim(pitch),new[]{source.Tag},out tag);
            } else {
                Bounds(Solid(Name(a,"seed")));
                U.Modl.CreateLinearIset(0,Dim(count),Dim(Number(a["pitch"],"pitch")),"1","0",new[]{source.Tag},out tag);
            }
            return (Feature)NXObjectManager.Get(tag);
        }
        static Feature Combine(JObject a) {
            var target=Solid(Name(a,"target"));var tool=Solid(Name(a,"tool"));
            return CombineBodies(target,tool,Text(a,"mode"));
        }
        static Feature CombineBodies(Body target,Body tool,string mode) {
            if(target==tool) throw Invalid("distinct target and tool");
            var b=P.Features.CreateBooleanBuilder(null);
            try {
                switch(mode) {
                    case "unite": b.Operation=Feature.BooleanType.Unite;break;
                    case "intersect": b.Operation=Feature.BooleanType.Intersect;break;
                    case "subtract": b.Operation=Feature.BooleanType.Subtract;break;
                    default: throw Invalid("mode");
                }
                b.Targets.Add(target);
                var collector=P.ScCollectors.CreateCollector();
                collector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleBodyDumb(new[]{tool})},false);
                b.ToolBodyCollector=collector;
                return b.CommitFeature();
            } finally {b.Destroy();}
        }
        static Feature Advanced(string op,JObject a) {
            switch(op) {
                case "create_datum_plane": case "create_datum_axis":return Datum(a,op=="create_datum_plane");
                case "create_rectangle_sketch":return RectangleSketch(a);
                case "create_sketch": Fields(a,"work ref points z expected_checkpoint");return Profile(a);
                case "create_plane_sketch":
                    Fields(a,"work ref points origin x_axis y_axis constrain_axes expected_checkpoint");
                    if(a["x_axis"]==null || a["constrain_axes"]==null || a["constrain_axes"].Type!=JTokenType.Boolean) throw Invalid("sketch plane");
                    return Profile(a);
                case "create_extrude": case "create_revolve": return Sweep(a,op=="create_revolve");
                case "create_chamfer": case "create_fillet": return Corner(a,op=="create_fillet");
                case "pattern_linear": case "pattern_circular": return Pattern(a,op=="pattern_circular");
                case "boolean": return Combine(a);
                case "create_sphere":
                    var sphere=P.Features.CreateSphereBuilder(null);
                    try {
                        sphere.CenterPoint=P.Points.CreatePoint(PointAt(a["center"]));
                        sphere.Diameter.RightHandSide=Dim(Number(a["diameter"],"diameter"));
                        return sphere.CommitFeature();
                    } finally {sphere.Destroy();}
                case "create_cone":
                    var cone=P.Features.CreateConeBuilder(null);
                    try {
                        cone.Type=ConeBuilder.Types.DiametersAndHeight;
                        cone.Axis=P.Axes.CreateAxis(PointAt(a["origin"]),new Vector3d(0,0,1),SmartObject.UpdateOption.WithinModeling);
                        cone.BaseDiameter.RightHandSide=Dim(Number(a["base_diameter"],"base_diameter"));
                        cone.TopDiameter.RightHandSide=Dim(Number(a["top_diameter"],"top_diameter",0));
                        cone.Height.RightHandSide=Dim(Number(a["height"],"height"));
                        return cone.CommitFeature();
                    } finally {cone.Destroy();}
                default: throw Invalid("op");
            }
        }
    }
}

