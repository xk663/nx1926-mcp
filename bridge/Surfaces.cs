using System;
using System.Linq;
using NXOpen;
using NXOpen.Features;
using NXOpen.UF;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {

        static Spline FeatureSpline(Feature f) {
            var splines=f.GetEntities().OfType<Spline>().ToArray();
            if(splines.Length!=1 || f.Suppressed) throw Invalid("active single spline");
            return splines[0];
        }
        static object SplineData(Feature f) {
            if(f.Suppressed || Attr(f,"AI_SPLINE")==null) return null;
            var spline=FeatureSpline(f);var poles=spline.Get3DPoles().Select(XYZ).ToArray();
            if(spline.Periodic) return new {poles,length_mm=spline.GetLength(),closed=true};
            return new {poles,length_mm=spline.GetLength()};
        }
        static Feature StudioSpline(JObject a,Feature current) {
            Fields(a,current==null?"work ref poles closed expected_checkpoint":"work ref poles expected_checkpoint");var poles=a["poles"] as JArray;
            if(poles==null || poles.Count<4 || poles.Count>32) throw Invalid("4 to 32 poles");
            var pts=poles.Select(PointAt).ToArray();
            if(pts.Distinct().Count()!=pts.Length) throw Invalid("distinct poles");
            if(current!=null && (Attr(current,"AI_SPLINE")==null || current.Suppressed)) throw Invalid("bridge spline");
            if(a["closed"]!=null && a["closed"].Type!=JTokenType.Boolean) throw Invalid("closed");
            bool closed=current==null?((bool?)a["closed"]??false):FeatureSpline(current).Periodic;
            if(closed) SectionNormal(pts.Select(XYZ).ToArray());
            var b=P.Features.CreateStudioSplineBuilderEx(current);
            try {
                var constraints=b.ConstraintManager;
                if(current==null) {
                    b.Type=StudioSplineBuilderEx.Types.ByPoles;b.Degree=3;b.IsAssociative=true;b.IsPeriodic=closed;
                    foreach(var pt in pts) {
                        var data=constraints.CreateGeometricConstraintData();data.Point=P.Points.CreatePoint(pt);constraints.Append(data);
                    }
                } else {
                    var data=constraints.GetContents();if(data.Length!=pts.Length) throw Invalid("unchanged number of poles");
                    for(int i=0;i<data.Length;i++) data[i].Point.SetCoordinates(pts[i]);
                }
                var f=b.CommitFeature();
                if(current==null) f.SetUserAttribute("AI_SPLINE",-1,closed?"periodic":"cubic",Update.Option.Now);
                return f;
            } finally {b.Destroy();}
        }
        static Feature SurfaceSource(string key) {
            string match;var e=Resolve(key,Generation(),out match);
            if(e.kind!="feature") throw Invalid("feature reference");return (Feature)e.native;
        }
        static void FillCurveSection(Section section,Feature f) {
            var spline=FeatureSpline(f);var rule=P.ScRuleFactory.CreateRuleCurveFeature(new[]{f});
            section.AddToSection(new SelectionIntentRule[]{rule},spline,null,null,spline.Get3DPoles()[0],Section.Mode.Create,false);
        }
        static Body SheetBody(string key) {
            string match;var e=Resolve(key,Generation(),out match);
            var bodies=e.kind=="body"?new[]{(Body)e.native}:e.kind=="feature"?((Feature)e.native).GetBodies():new Body[0];
            if(bodies.Length!=1 || bodies[0].IsSolidBody) throw Invalid("single sheet body");return bodies[0];
        }
        static double SheetArea(Body sheet) {
            var faces=sheet.GetFaces().Cast<IParameterizedSurface>().ToArray();
            using(var m=P.MeasureManager.NewFaceProperties(P.UnitCollection.GetBase("Area"),P.UnitCollection.GetBase("Length"),.999999,faces))
                return m.Area;
        }
        static object TrimReadback(Body sheet,double initial,JObject a) {
            double area=SheetArea(sheet),distance;var point=Vector(a["keep_point"],"keep_point",3);
            U.Modl.AskMinimumDist(Tag.Null,sheet.Tag,1,point,0,new double[3],out distance,new double[3],new double[3]);
            if(!(area>0 && area<initial && distance<=.001)) throw new Fault("SURFACE_INVALID","Trim did not reduce the sheet or retain the requested point","Check the projected curve and select a point on the retained surface");
            return new {original_area_mm2=initial,area_mm2=area,removed_area_mm2=initial-area,keep_distance_mm=distance,tolerance_mm=.001};
        }
        static string[] SourceArray(JObject a,string key) {
            var list=a[key] as JArray;
            if(list==null || list.Count<2 || list.Count>16 || list.Any(s=>s.Type!=JTokenType.String) || list.Values<string>().Distinct().Count()!=list.Count) throw Invalid(key);
            return list.Values<string>().ToArray();
        }
        static void AddProfiles(SectionList list,Feature[] curves) {
            foreach(var f in curves) {
                var section=P.Sections.CreateSection(0.0095,0.01,0.5);list.Append(section);FillCurveSection(section,f);
            }
        }
        static void SelectSurface(ScCollector collector,Face[] faces) {
            collector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleFaceDumb(faces)},false);
        }
        static Face SurfaceFace(JObject a,string key) {
            string method;var e=Resolve(Text(a,key,140),Generation(),out method);
            if(e.kind!="face") throw Invalid(key);return (Face)e.native;
        }
        static Feature LoftSegment(Feature[] sections,ref double previous,ref double expected) {
            var sizes=new double[2,2];var origins=new double[2][];double[] axes=null;int index=0;
            var b=P.Features.CreateThroughCurvesBuilder(null);
            try {
                b.BodyPreference=ThroughCurvesBuilder.BodyPreferenceTypes.Solid;
                b.Alignment.AlignType=NXOpen.GeometricUtilities.AlignmentMethodBuilder.Type.Parameter;
                foreach(var profile in sections) {
                    var sf=profile as SketchFeature;
                    if(sf==null || Attr(sf,"AI_PLANE")!="local") throw Invalid("closed plane sketch");
                    var lines=sf.Sketch.GetAllGeometry().OfType<Line>().ToArray();
                    if(lines.Length!=4 || lines.Length!=sf.Sketch.GetAllGeometry().Length) throw Invalid("four sketch sides");
                    var section=P.Sections.CreateSection(.0095,.01,.5);b.SectionsList.Append(section);
                    var rule=P.ScRuleFactory.CreateRuleCurveFeature(new Feature[]{sf});
                    var start=sf.Sketch.Origin;var m=sf.Sketch.Orientation.Element;
                    var orientation=Axes(m);int dof;
                    if(sf.Sketch.GetStatus(out dof)!=Sketch.Status.WellConstrained || dof!=0 ||
                        (axes!=null && Gap3(orientation,axes)>1e-7)) throw Invalid("parallel fully constrained rectangles with matching axes");
                    axes=orientation;origins[index]=XYZ(start);
                    var corner=XYZ(start);Line line=null;
                    for(int i=0;i<4;i++) {
                        var adjacent=lines.Where(l=>Gap3(XYZ(l.StartPoint),corner)<1e-6).ToArray();
                        if(adjacent.Length!=1) throw Invalid("rectangle start and winding");
                        var side=adjacent[0];if(i==0) line=side;
                        double length=Gap3(corner,XYZ(side.EndPoint));
                        if(i<2) sizes[index,i]=length;
                        var end=corner.Select((v,k)=>v+(i<2?1:-1)*sizes[index,i%2]*axes[(i%2)*3+k]).ToArray();
                        if(length<.001 || Gap3(end,XYZ(side.EndPoint))>1e-6) throw Invalid("rectangle side alignment");
                        corner=XYZ(side.EndPoint);
                    }
                    index++;
                    section.AddToSection(new SelectionIntentRule[]{rule},line,null,null,start,Section.Mode.Create,false);
                    section.SetStartAndDirection(line,start,new Vector3d(m.Xx,m.Xy,m.Xz));
                }
                double h=Dot3(origins[1].Zip(origins[0],(x,y)=>x-y).ToArray(),axes.Skip(6).ToArray());
                if(Math.Abs(h)<.001 || previous*h<0) throw Invalid("strictly ordered section planes");
                previous=h;
                expected+=Math.Abs(h)*(2*sizes[0,0]*sizes[0,1]+sizes[0,0]*sizes[1,1]+sizes[1,0]*sizes[0,1]+2*sizes[1,0]*sizes[1,1])/6;
                var segment=b.CommitFeature();
                if(segment.GetBodies().Length!=1 || !segment.GetBodies()[0].IsSolidBody) throw Invalid("solid loft segment");
                return segment;
            } finally {b.Destroy();}
        }
        static Feature SurfaceEdit(string op,JObject a) {
            if(op=="create_spline_curve") return StudioSpline(a,null);
            if(op=="create_mesh_surface") {
                Fields(a,"work ref primary cross");var primary=SourceArray(a,"primary").Select(SurfaceSource).ToArray();
                var cross=SourceArray(a,"cross").Select(SurfaceSource).ToArray();
                if(primary.Concat(cross).Select(f=>f.Tag).Distinct().Count()!=primary.Length+cross.Length) throw Invalid("distinct mesh curves");
                var mesh=P.Features.CreateThroughCurveMeshBuilder(null);
                try {
                    mesh.BodyPreference=ThroughCurveMeshBuilder.BodyPreferenceTypes.Sheet;
                    AddProfiles(mesh.PrimaryCurvesList,primary);AddProfiles(mesh.CrossCurvesList,cross);
                    return mesh.CommitFeature();
                } finally {mesh.Destroy();}
            }
            if(op=="offset_surface") {
                Fields(a,"work ref target offset_mm");var sheet=SheetBody(Text(a,"target",140));
                double offset=Number(a["offset_mm"],"offset_mm",-1000,1000);if(Math.Abs(offset)<.01) throw Invalid("offset_mm");
                var b=P.Features.CreateOffsetSurfaceBuilder(null);
                try {
                    var collector=P.ScCollectors.CreateCollector();SelectSurface(collector,sheet.GetFaces());
                    b.FaceSets.Append(P.FaceSetOffsets.CreateFaceSet(Dim(Math.Abs(offset)),collector,offset<0,0));b.Tolerance=.0001;
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op=="replace_face") {
                Fields(a,"work ref target replacement");var solidFace=SurfaceFace(a,"target");var toolFace=SurfaceFace(a,"replacement");
                if(!solidFace.GetBody().IsSolidBody || toolFace.GetBody().IsSolidBody) throw Invalid("solid face and sheet face");
                var b=P.Features.CreateReplaceFaceBuilder(null);
                try {
                    b.Type=ReplaceFaceBuilder.ReplaceTypes.Replace;SelectSurface(b.ReplaceFaces,new[]{solidFace});
                    SelectSurface(b.ReplacementFaces,new[]{toolFace});b.OffsetDistance.RightHandSide="0";
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op=="extend_surface") {
                Fields(a,"work ref edge distance_mm");string method;var e=Resolve(Text(a,"edge",140),Generation(),out method);
                if(e.kind!="edge") throw Invalid("edge");var edge=(Edge)e.native;
                if(edge.GetFaces().Length!=1 || edge.GetBody().IsSolidBody) throw Invalid("sheet boundary");
                var b=P.Features.CreateTrimExtendBuilder(null);
                try {
                    b.Type=TrimExtendBuilder.CreationTypes.ByDistance;b.ExtensionMethod=TrimExtendBuilder.ExtensionMethods.NaturalTangent;
                    b.TargetCollector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleEdgeDumb(new[]{edge})},false);
                    b.TargetExtendDistance.RightHandSide=Dim(Number(a["distance_mm"],"distance_mm",.01,1000));
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op=="trim_surface") {
                Fields(a,"work ref target boundary keep_point direction expected_checkpoint");var sheet=SheetBody(Text(a,"target",140));
                var dir=Vector(a["direction"],"direction",3);if(Math.Abs(dir.Sum(x=>x*x)-1)>1e-6) throw Invalid("unit direction");
                var boundary=SurfaceSource(Text(a,"boundary",140));var point=PointAt(a["keep_point"]);
                var b=P.Features.CreateTrimsheetBuilder(null);
                try {
                    var section=P.Sections.CreateSection(.0095,.01,.5);FillCurveSection(section,boundary);
                    b.TargetBodies.Add(sheet);b.BoundaryObjects.Add(section);
                    b.ProjectionDirection.ProjectDirectionMethod=NXOpen.GeometricUtilities.ProjectionOptions.DirectionType.Vector;
                    b.ProjectionDirection.ProjectVector=P.Directions.CreateDirection(point,new Vector3d(dir[0],dir[1],dir[2]),SmartObject.UpdateOption.WithinModeling);
                    b.Tolerance=.001;
                    b.KeepDiscardMethod=TrimSheetBuilder.KeepDiscardOption.Keep;
                    b.Regions.Append(P.CreateRegionPoint(P.Points.CreatePoint(point),sheet));
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op=="create_lofted_body") {
                Fields(a,"work ref sections expected_checkpoint");
                var sections=SourceArray(a,"sections").Select(SurfaceSource).ToArray();
                if(sections.Length>3 || sections.Select(f=>f.Tag).Distinct().Count()!=sections.Length) throw Invalid("two or three distinct rectangular sections");
                if(sections.Any(f=>Attr(f,"AI_SPLINE")!=null)) return PeriodicLoft(sections);
                double previous=0,expected=0;
                var loft=LoftSegment(sections.Take(2).ToArray(),ref previous,ref expected);
                if(sections.Length==3) {
                    Stamp(loft);
                    var next=LoftSegment(sections.Skip(1).ToArray(),ref previous,ref expected);Stamp(next);
                    loft=CombineBodies(loft.GetBodies().Single(),next.GetBodies().Single(),"unite");
                }
                var bodies=loft.GetBodies();
                if(bodies.Length!=1 || !bodies[0].IsSolidBody || Math.Abs((double)JObject.FromObject(Mass(bodies))["volume_mm3"]-expected)>Math.Max(.001,expected*1e-7))
                    throw Invalid("loft volume or alignment");
                return loft;
            }
            if(op=="create_through_curves_surface") {
                Fields(a,"work ref sections expected_checkpoint");var sections=SourceArray(a,"sections").Select(SurfaceSource).ToArray();
                var b=P.Features.CreateThroughCurvesBuilder(null);
                try {
                    b.BodyPreference=ThroughCurvesBuilder.BodyPreferenceTypes.Sheet;
                    AddProfiles(b.SectionsList,sections);
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op=="create_swept_surface") {
                Fields(a,"work ref profile guide second_guide third_guide expected_checkpoint");var profile=SurfaceSource(Text(a,"profile",140));var guide=SurfaceSource(Text(a,"guide",140));
                if(profile.Tag==guide.Tag || FeatureSpline(profile).Periodic || FeatureSpline(guide).Periodic) throw Invalid("different open profile and guide");
                if(a["third_guide"]!=null && a["second_guide"]==null) throw Invalid("third_guide requires second_guide");
                if(a["second_guide"]!=null) {
                    var other=SurfaceSource(Text(a,"second_guide",140));
                    var rails=a["third_guide"]==null?new[]{guide,other}:new[]{guide,other,SurfaceSource(Text(a,"third_guide",140))};
                    CheckGuides(profile,rails);
                    var swept=P.Features.CreateSweptBuilder(null);
                    try {
                        AddProfiles(swept.SectionList,new[]{profile});AddProfiles(swept.GuideList,rails);
                        if(rails.Length==2) swept.ScalingMethod.ScalingOption=NXOpen.GeometricUtilities.ScalingMethodBuilder.ScalingOptions.Uniform;
                        swept.G0Tolerance=.001;
                        var result=swept.CommitFeature();
                        if(rails.Length==3) result.SetUserAttribute("AI_RAILS",-1,string.Join(",",new[]{profile}.Concat(rails).Select(Ref)),Update.Option.Now);
                        return result;
                    } finally {swept.Destroy();}
                }
                var b=P.Features.CreateSweepAlongGuideBuilder(null);
                try {FillCurveSection(b.Section,profile);FillCurveSection(b.Guide,guide);return b.CommitFeature();} finally {b.Destroy();}
            }
            if(op=="sew_surfaces") {
                Fields(a,"work ref sheets tolerance_mm expected_checkpoint");var sheets=SourceArray(a,"sheets").Select(SheetBody).ToArray();
                if(sheets.Select(x=>x.Tag).Distinct().Count()!=sheets.Length) throw Invalid("different sheets");
                var b=P.Features.CreateSewBuilder(null);
                try {
                    b.BodyPreference=SewBuilder.BodyPreferenceTypes.Sheet;b.Tolerance=Number(a["tolerance_mm"],"tolerance_mm",.0001,.1);
                    b.TargetBodies.Add(sheets[0]);foreach(var sheet in sheets.Skip(1)) b.ToolBodies.Add(sheet);
                    return b.CommitFeature();
                } finally {b.Destroy();}
            }
            if(op!="thicken_surface") throw Invalid("operation");
            Fields(a,"work ref target thickness_mm expected_checkpoint");var source=SheetBody(Text(a,"target",140));
            var thick=P.Features.CreateThickenBuilder(null);
            try {
                thick.FaceCollector.ReplaceRules(new SelectionIntentRule[]{P.ScRuleFactory.CreateRuleFaceDumb(source.GetFaces())},false);
                thick.FirstOffset.RightHandSide=Dim(Number(a["thickness_mm"],"thickness_mm",.01,1000));
                thick.SecondOffset.RightHandSide="0";thick.Tolerance=.0001;
                thick.BooleanOperation.Type=NXOpen.GeometricUtilities.BooleanOperation.BooleanType.Create;
                return thick.CommitFeature();
            } finally {thick.Destroy();}
        }
        static object BodyCheck(Body body,bool enforce) {
            int count;int[] faults;Tag[] tags;U.Modl.AskBodyConsistency(body.Tag,out count,out faults,out tags);
            var faces=body.GetFaces();var gen=Generation();var entity=BodyEntity(body,gen);
            // UF requires a successful body consistency check before the face-face pass.
            bool checkedPairs=count==0 && faces.Length>0;
            var badFaces=new Tag[0];int found=0;
            if(checkedPairs) U.Modl.AskFaceFaceIntersect(body.Tag,out found,out badFaces);
            // NX 1926 can allocate more entries than it reports. Only the first found tags are defined.
            if(found<0 || (found>0 && (badFaces==null || found>badFaces.Length))) throw Invalid("face-face results");
            var hits=(badFaces??new Tag[0]).Take(found).Distinct().Select(tag=>{
                var face=faces.SingleOrDefault(f=>f.Tag==tag);if(face==null) throw Stale();
                return FaceEntity(face,entity,gen).@ref;
            }).ToArray();
            var intersections=faces.Select(face=>{
                var p=new double[3];int token;U.Modl.AskFaceSelfIntersect(face.Tag,out token,p);return new {token,point=p};
            }).Where(x=>x.token!=0).ToArray();
            int openings=body.GetEdges().Count(e=>e.GetFaces().Length<2);
            bool healthy=checkedPairs && hits.Length==0 && intersections.Length==0;
            if(enforce && !healthy) {
                var error=new Fault("SURFACE_INVALID","NX geometry check failed","Inspect profiles, face intersections and tolerance");
                error.Error["consistency_fault_count"]=count;error.Error["self_intersection_count"]=intersections.Length;
                error.Error["face_face_checked"]=checkedPairs;error.Error["intersecting_face_count"]=hits.Length;
                throw error;
            }
            return new {entity,is_solid=body.IsSolidBody,valid_solid=healthy && body.IsSolidBody,
                healthy,open_edges=openings,consistency_faults=faults,self_intersections=intersections,
                face_face_checked=checkedPairs,face_face_intersections=hits,
                mass_props=body.IsSolidBody && healthy?Mass(new[]{body}):null};
        }
        // Express a unit tangent in the surface basis, then evaluate the second fundamental form.
        static double NormalCurvature(ModlSrfValue s,double[] n,double[] tangent) {
            var u=s.srf_du;var v=s.srf_dv;var d=Normalize3(Cross3(n,Cross3(tangent,n)));
            var det=Dot3(n,Cross3(u,v));if(Math.Abs(det)<1e-12) throw Invalid("degenerate parametrization");
            double a=Dot3(n,Cross3(d,v))/det,b=Dot3(n,Cross3(u,d))/det;
            return a*a*Dot3(n,s.srf_d2u)+2*a*b*Dot3(n,s.srf_dudv)+b*b*Dot3(n,s.srf_d2v);
        }
        static object GapRead(JObject a) {
            Fields(a,"work first second samples gap_mm");string how;var gen=Generation();
            var pair=new[]{"first","second"}.Select(k=>Resolve(Text(a,k,140),gen,out how)).ToArray();
            if(pair.Any(e=>e.kind!="edge") || pair[0].native.Tag==pair[1].native.Tag) throw Invalid("different boundary edges");
            var edges=pair.Select(e=>(Edge)e.native).ToArray();
            if(edges.Any(e=>e.GetFaces().Length!=1) || edges[0].GetBody()==edges[1].GetBody()) throw Invalid("two separate sheet boundaries");
            int count=PageNumber(a,"samples",3,31,9);var tolerance=Number(a["gap_mm"],"gap_mm",0,100);
            var samples=new JArray();double maximum=0;
            for(int side=0;side<2;side++) {
                IntPtr ev;U.Eval.Initialize2(edges[side].Tag,out ev);
                try {
                    var limits=new double[2];U.Eval.AskLimits(ev,limits);
                    for(int i=0;i<count;i++) {
                        double t=limits[0]+(limits[1]-limits[0])*i/(count-1);var point=new double[3];var closest=new double[3];double distance;
                        U.Eval.Evaluate(ev,0,t,point,new double[3]);
                        U.Modl.AskMinimumDist(Tag.Null,edges[1-side].Tag,1,point,0,new double[3],out distance,new double[3],closest);
                        maximum=Math.Max(maximum,distance);samples.Add(JObject.FromObject(new {source=side,point,closest,distance_mm=distance}));
                    }
                } finally {U.Eval.Free(ev);}
            }
            return new {first=pair[0].@ref,second=pair[1].@ref,samples,threshold_mm=tolerance,max_sampled_gap_mm=maximum,
                within_sampled_limit=maximum<=tolerance,scope="both directions including endpoints; unsampled intervals unverified"};
        }
        static object ContinuityRead(Job job) {
            var a=job.Args;
            Fields(a,"work edge samples gap_mm angle_deg curvature_per_mm");string match;var gen=Generation();
            var e=Resolve(Text(a,"edge",140),gen,out match);if(e.kind!="edge") throw Invalid("edge");
            var edge=(Edge)e.native;var faces=edge.GetFaces();
            if(faces.Length!=2 || faces[0].Tag==faces[1].Tag) throw Invalid("shared edge with two distinct adjacent faces");
            int count=PageNumber(a,"samples",3,1025,129);
            double gap=Number(a["gap_mm"],"gap_mm",0,1),angle=Number(a["angle_deg"],"angle_deg",0,10);
            double curvature=Number(a["curvature_per_mm"],"curvature_per_mm",0,10);
            IntPtr ev;U.Eval.Initialize2(edge.Tag,out ev);
            try {
                var limits=new double[2];U.Eval.AskLimits(ev,limits);
                if(!(limits[1]>limits[0])) throw Invalid("edge parameter range");
                var values=Enumerable.Range(0,count).Select(i=>{
                    if(i%16==0) job.Check();
                    double t=ParameterAt(limits,i,count);var point=new double[3];var derivative=new double[3];
                    U.Eval.Evaluate(ev,1,t,point,derivative);var along=Normalize3(derivative);
                    var srfs=faces.Select(f=>{
                        var uv=new double[2];U.Modl.AskFaceParm(f.Tag,point,uv,new double[3]);
                        ModlSrfValue s;U.Modl.EvaluateFace(f.Tag,UFConstants.UF_MODL_EVAL_DERIV2,uv,out s);return s;
                    }).ToArray();
                    var normals=srfs.Select(s=>Normalize3(Cross3(s.srf_du,s.srf_dv))).ToArray();
                    double dot=Dot3(normals[0],normals[1]);if(dot<0) normals[1]=normals[1].Select(x=>-x).ToArray();
                    var cross=Cross3(normals[0],normals[1]);
                    double deg=Math.Atan2(Math.Sqrt(Dot3(cross,cross)),Math.Abs(dot))*180/Math.PI;
                    double distance=Math.Max(Gap3(srfs[0].srf_pos,srfs[1].srf_pos),srfs.Max(s=>Gap3(point,s.srf_pos)));
                    double? jump=null;
                    if(deg<=angle) {
                        var across=Normalize3(Cross3(normals[0],along));
                        var dirs=new[]{along,across,along.Zip(across,(x,y)=>x+y).ToArray()};
                        var k=dirs.Select(d=>NormalCurvature(srfs[0],normals[0],d)-NormalCurvature(srfs[1],normals[1],d)).ToArray();
                        // Maximum absolute eigenvalue of the difference of the two curvature forms.
                        double mean=(k[0]+k[1])/2,delta=(k[0]-k[1])/2,mixed=k[2]-mean;
                        jump=Math.Abs(mean)+Math.Sqrt(delta*delta+mixed*mixed);
                    }
                    if(double.IsNaN(deg+distance+(jump??0)) || double.IsInfinity(deg+distance+(jump??0))) throw Invalid("undefined derivative");
                    return new {parameter=t,fraction=(double)i/(count-1),point,gap_mm=distance,angle_deg=deg,curvature_jump_per_mm=jump};
                }).ToArray();
                bool g0=values.All(v=>v.gap_mm<=gap),g1=g0 && values.All(v=>v.angle_deg<=angle);
                bool g2=g1 && values.All(v=>v.curvature_jump_per_mm<=curvature);
                var body=BodyEntity(edge.GetBody(),gen);
                return new {edge=e.@ref,faces=faces.Select(f=>FaceEntity(f,body,gen).@ref).ToArray(),samples=values,
                    parameter_range=limits,includes_endpoints=true,sample_count=count,
                    max_gap_mm=values.Max(v=>v.gap_mm),max_angle_deg=values.Max(v=>v.angle_deg),
                    max_curvature_jump_per_mm=values.All(v=>v.curvature_jump_per_mm.HasValue)?values.Max(v=>v.curvature_jump_per_mm):null,
                    sampled_g0=g0,sampled_g1=g1,sampled_g2=g2,limits=new {gap_mm=gap,angle_deg=angle,curvature_per_mm=curvature},
                    scope="Uniform parameter samples including both endpoints. Unsampled intervals are unverified. Tangent planes are unoriented. Curvature comparison is approximate within angle tolerance."};
            } finally {U.Eval.Free(ev);}
        }
        static object SurfaceRead(string op,JObject a) {
            if(op=="check_solid_validity") {
                Fields(a,"work ref");string m;var item=Resolve(Text(a,"ref",140),Generation(),out m);
                if(item.kind!="body") throw Invalid("body");return BodyCheck((Body)item.native,false);
            }
            Fields(a,"work ref u v");string match;var gen=Generation();var e=Resolve(Text(a,"ref",140),gen,out match);
            if(e.kind!="face") throw Invalid("face");var face=(Face)e.native;
            var range=new double[4];U.Modl.AskFaceUvMinmax(face.Tag,range);
            double[] uv={range[0]+(range[1]-range[0])*Number(a["u"],"u",0,1),range[2]+(range[3]-range[2])*Number(a["v"],"v",0,1)};
            var pt=new double[3];var normal=new double[3];var radii=new double[2];
            U.Modl.AskFaceProps(face.Tag,uv,pt,new double[3],new double[3],new double[3],new double[3],normal,radii);
            int inside;U.Modl.AskPointContainment(pt,face.Tag,out inside);if(inside==2) throw Invalid("sample outside trimmed face");
            var body=BodyEntity(face.GetBody(),gen);
            return new {entity=e,measurement=Measure(e),point=pt,normal,uv,principal_radii_mm=radii,
                boundary=face.GetEdges().Select(edge=>EdgeEntity(edge,body,gen,"edge").@ref).ToArray()};
        }
    }
}

