using System;
using System.Linq;
using NXOpen;
using NXOpen.Features;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static double[][] PeriodicPoles(Feature feature) {
            if(Attr(feature,"AI_SPLINE")!="periodic") throw Invalid("two closed spline sections");
            var s=FeatureSpline(feature);var knots=s.GetKnots();
            if(!s.Periodic || s.Order!=4 || s.Rational || knots.Length<2 || knots[1]<=knots[0] ||
                knots.Skip(1).Where((t,i)=>Math.Abs(t-knots[i]-(knots[1]-knots[0]))>1e-9).Any())
                throw Invalid("uniform periodic cubic spline");
            return s.Get3DPoles().Select(XYZ).ToArray();
        }
        static Feature PeriodicLoft(Feature[] profiles) {
            if(profiles.Length!=2) throw Invalid("two closed spline sections");
            SectionVolume(PeriodicPoles(profiles[0]),PeriodicPoles(profiles[1]));
            var b=P.Features.CreateThroughCurvesBuilder(null);
            try {
                b.BodyPreference=ThroughCurvesBuilder.BodyPreferenceTypes.Solid;
                b.Alignment.AlignType=NXOpen.GeometricUtilities.AlignmentMethodBuilder.Type.Parameter;
                AddProfiles(b.SectionsList,profiles);
                var f=b.CommitFeature();f.SetUserAttribute("AI_LOFT",-1,"periodic",Update.Option.Now);
                return f;
            } finally {b.Destroy();}
        }
        static void CheckGuides(Feature profile,Feature[] rails) {
            var inputs=new[]{profile}.Concat(rails).ToArray();
            if(inputs.Select(f=>f.Tag).Distinct().Count()!=inputs.Length || inputs.Any(f=>FeatureSpline(f).Periodic))
                throw Invalid("distinct open guides and profile");
            var spline=FeatureSpline(profile);var ends=spline.Get3DPoles();
            var start=rails.Select(f=>XYZ(FeatureSpline(f).Get3DPoles()[0])).ToArray();
            if(Gap3(XYZ(ends.First()),start[0])>1e-6 || Gap3(XYZ(ends.Last()),start[1])>1e-6)
                throw Invalid("guide starts must coincide with profile start and end in order");
            if(rails.Length!=3) return;
            if(inputs.Any(f=>string.IsNullOrEmpty(Ref(f)))) throw Invalid("named spline features for three guides");
            var chord=Normalize3(Difference3(start[1],start[0]));
            var height=Cross3(chord,Difference3(start[2],start[0]));
            double dist;U.Modl.AskMinimumDist(Tag.Null,spline.Tag,1,start[2],0,new double[3],out dist,new double[3],new double[3]);
            if(!(Dot3(height,height)>1e-6 && dist<=1e-6)) throw Invalid("third guide starts inside the profile, off its chord");
        }
        static object GuideReadback(Feature feature,string names) {
            var parents=feature.GetParents();var inputs=names.Split(',').Select(name=>Find(name)).ToArray();
            if(inputs.Length!=4 || inputs.Any(f=>!parents.Any(x=>x.Tag==f.Tag))) throw Stale();
            CheckGuides(inputs[0],inputs.Skip(1).ToArray());
            var sheet=feature.GetBodies().Single();if(sheet.IsSolidBody) throw Invalid("sweep sheet");
            const int count=33;
            var curves=inputs.Select(f=>{
                IntPtr ev;U.Eval.Initialize2(FeatureSpline(f).Tag,out ev);
                try {
                    var limits=new double[2];U.Eval.AskLimits(ev,limits);double maximum=0;
                    for(int i=0;i<count;i++) {
                        var point=new double[3];double distance;
                        U.Eval.Evaluate(ev,0,ParameterAt(limits,i,count),point,new double[3]);
                        U.Modl.AskMinimumDist(Tag.Null,sheet.Tag,1,point,0,new double[3],out distance,new double[3],new double[3]);
                        if(!(distance>=0 && distance<=.001)) throw new Fault("SURFACE_INVALID","Sweep missed "+Ref(f),"Check guide starts and section shape");
                        maximum=Math.Max(maximum,distance);
                    }
                    return new {@ref=Ref(f),max_sampled_gap_mm=maximum};
                } finally {U.Eval.Free(ev);}
            }).ToArray();
            return new {@ref=Ref(feature),samples_per_curve=count,tolerance_mm=.001,curves,area_mm2=SheetArea(sheet)};
        }
        static object ProfileReadback(Feature feature) {
            var names=Attr(feature,"AI_RAILS");
            if(names!=null) return GuideReadback(feature,names);
            var parents=feature.GetParents();if(parents.Length!=2) throw Stale();
            var expected=SectionVolume(PeriodicPoles(parents[0]),PeriodicPoles(parents[1]));
            var body=feature.GetBodies().Single();
            if(!body.IsSolidBody || body.GetEdges().Any(e=>e.GetFaces().Length!=2)) throw Invalid("closed loft solid");
            double actual=(double)JObject.FromObject(Mass(new[]{body}))["volume_mm3"];
            if(!(expected>0 && actual>0 && Math.Abs(actual-expected)<=Math.Max(.001,expected*1e-6)))
                throw new Fault("SURFACE_INVALID","Periodic loft volume differs from the section integral","Check section order and alignment");
            return new {@ref=Ref(feature),closed=true,expected_volume_mm3=expected,volume_mm3=actual};
        }
        static bool CheckedProfile(Feature f) {return Attr(f,"AI_RAILS")!=null || Attr(f,"AI_LOFT")=="periodic";}
        static void VerifyProfileEdit(string op,JObject input,Feature f,JObject result) {
            if(CheckedProfile(f)) result["profile_check"]=JToken.FromObject(ProfileReadback(f));
            if(op!="create_spline_curve" && op!="edit_spline_curve") return;
            var spline=FeatureSpline(f);var poles=spline.Get3DPoles();var expected=(JArray)input["poles"];
            if(spline.Periodic!=(Attr(f,"AI_SPLINE")=="periodic") || poles.Length!=expected.Count ||
                poles.Where((point,i)=>Gap3(XYZ(point),XYZ(PointAt(expected[i])))>1e-6).Any()) throw Invalid("spline pole readback");
            if(op!="edit_spline_curve") return;
            var verified=new JArray();
            foreach(var child in f.GetChildren().Where(c=>!c.Suppressed && CheckedProfile(c))) {
                if(child.GetFeatureErrorMessages().Length>0) throw new Fault("FEATURE_UPDATE_FAILED",FeatureName(child));
                var detail=JObject.FromObject(ProfileReadback(child));
                detail["health"]=JObject.FromObject(BodyCheck(child.GetBodies().Single(),true));verified.Add(detail);
            }
            if(verified.Count>0) result["profile_checks"]=verified;
        }
    }
}
