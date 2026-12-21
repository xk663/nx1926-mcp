using System;
using System.IO;
using System.Linq;
using System.Globalization;

namespace NxCad {
    // Compile production rules without NXOpen. Only the exception adapters are test doubles.
    internal static partial class Cad {
        static int count;
        static Exception Invalid(string field) {return new ArgumentException(field);}
        static Exception SimError(string field) {return new FormatException(field);}
        static void Check(bool value,string name) {
            if(!value) throw new Exception(name);
            count++;
        }
        static void Reject<T>(Action action,string name) where T:Exception {
            try {action();} catch(T) {count++;return;}
            throw new Exception("Expected rejection: "+name);
        }
        static TextRegion Label(double dy) {
            return new TextRegion {source="unit",angle_rad=Math.PI/4,
                corners_mm=new[]{new[]{0d,dy},new[]{4d,4+dy},new[]{3d,5+dy},new[]{-1d,1+dy}},
                bounds_mm=new[]{-1d,dy,4d,5+dy}};
        }
        static void CheckDesignLevels() {
            var review=new DesignReview();
            review.ActiveFeature("active",new string[0],new string[0]);
            Check(review.levels.Count==3 && review.levels.Values.All(v=>v.Count==0),"empty review");
            review.ActiveFeature("failed",new[]{"NX update error"},new string[0]);
            Check(review.levels["风险"].Count==1 && review.findings.Count==1,"active feature update error");
            review.ActiveFeature("child",new string[0],new[]{"parent"});
            Check(review.levels["需人工确认"].Count==1 && review.findings.Count==2,"active child of suppressed parent");
            review.Suppressed("parent");
            Check(review.levels["建议"].Count==1 && review.findings.Count==2,"suppressed feature is advisory");
            foreach(BoreRule rule in Enum.GetValues(typeof(BoreRule))) {
                var r=new DesignReview();double step=rule==BoreRule.max_depth_diameter ? -1e-9 : 1e-9;
                string other=rule==BoreRule.min_web_mm ? "b" : null;
                r.BoreLimit(rule,"a",2+2*step,2,null,other);
                Check(r.levels.Values.All(v=>v.Count==0),"within limit "+rule);
                foreach(double value in new[]{2-step,2,2+step}) r.BoreLimit(rule,"a",value,2,null,other);
                Check(r.levels["建议"].Count==3 && r.findings.Count==0,"epsilon band "+rule);
                r.BoreLimit(rule,"a",2-2*step,2,null,other);
                Check(r.levels["风险"].Count==1 && r.findings.Count==1,"outside limit "+rule);
            }
            var blind=new DesignReview();
            blind.BoreLimit(BoreRule.min_bottom_mm,"blind",3,null,null);
            Check(blind.levels["需人工确认"].Count==1 && blind.findings.Count==0,"no inferred bottom threshold");
            Reject<ArgumentException>(()=>blind.BoreLimit(BoreRule.min_web_mm,"a",3,null,null),"required threshold");
            Reject<ArgumentException>(()=>blind.BoreLimit(BoreRule.min_bottom_mm,"a",double.NaN,3,null),"invalid reading");
        }
        static void Main(string[] args) {
            CheckDesignLevels();
            var a=new[]{0d,0d};var b=new[]{4d,0d};var c=new[]{4d,4d};var d=new[]{0d,4d};
            Check(Intersects(a,c,b,d),"crossing");
            Check(Intersects(a,b,b,c),"endpoint");
            Check(Intersects(a,b,new[]{2d,0d},new[]{7d,0d}),"collinear overlap");
            Check(!Intersects(a,b,c,d),"parallel");
            Check(!Intersects(a,b,new[]{5d,0d},new[]{7d,0d}),"separated collinear");
            ValidateProfile(new[]{a,b,c,new[]{2d,2d},d,a});count++;
            Reject<ArgumentException>(()=>ValidateProfile(new[]{a,b,c,d}),"open");
            Reject<ArgumentException>(()=>ValidateProfile(new[]{a,c,b,d,a}),"bow tie");
            Reject<ArgumentException>(()=>ValidateProfile(new[]{a,b,b,c,d,a}),"duplicate");
            Reject<ArgumentException>(()=>ValidateProfile(new[]{a,new[]{1d,0d},b,c,d,a}),"collinear");
            var x=new[]{1d,0d,0d};var y=new[]{0d,1d,0d};var z=new[]{0d,0d,1d};
            ValidateFrame(y,z);count++;
            Reject<ArgumentException>(()=>ValidateFrame(x,x),"non orthogonal");
            Reject<ArgumentException>(()=>ValidateFrame(x,new[]{0d,2d,0d}),"non unit");
            Check(Cross3(x,y).SequenceEqual(z),"right handed frame");
            Check(Dot3(x,y)==0,"orthogonal");
            Check(Gap3(Normalize3(new[]{3d,4d,0d}),new[]{.6,.8,0d})<1e-12,"unit normal");
            Reject<ArgumentException>(()=>Normalize3(new double[3]),"singular normal");
            Check(PositionedVector(x,new[]{0d,1d,0d,-1d,0d,0d,0d,0d,1d}).SequenceEqual(y),"assembly rotation");
            var box=new[]{0d,0d,10d,10d};
            Check(ContainsBox(box,new[]{-.009,0d,8d,9d}),"paper tolerance");
            Check(!ContainsBox(box,new[]{-.011,0d,8d,9d}),"outside sheet");
            Check(!Intersects(box,new[]{9.995,0d,11d,11d}),"box contact");
            Check(Intersects(box,new[]{9.98,0d,11d,11d}),"box overlap");
            Check(Label(0).Overlaps(Label(1)),"rotated text collision");
            Check(!Label(0).Overlaps(Label(3)),"rotated disjoint labels with overlapping bounding boxes");
            var vertical=FontBox(5,3,Math.PI/2,8,6,4,"tolerance");
            Check(vertical.bounds_mm.Zip(new[]{1d,3d,7d,11d},(u,v)=>Math.Abs(u-v)).Max()<1e-9,"rotated baseline and descent");
            var horizontal=FontBox(15,8,0,5,3,2,"text");
            var envelope=TextEnvelope(new[]{vertical,horizontal});
            Check(envelope.angle_rad==0 && !vertical.Overlaps(horizontal) && envelope.bounds_mm[2]==20,"mixed text angles");
            Check(FontBox(0,0,double.NaN,1,1,1,"unknown")==null && FontBox(0,0,0,0,1,1,"empty")==null,"no fabricated text box");
            Check(SegmentHitsBox(a,c,new[]{1d,2d,3d,5d}),"leader crosses box");
            Check(SegmentHitsBox(a,d,new[]{0d,4d,2d,5d}),"leader endpoint on box");
            Check(!SegmentHitsBox(a,c,new[]{0d,3d,2d,5d}),"leader clears box within its AABB");
            Check(!SegmentHitsBox(a,d,new[]{1d,2d,3d,5d}),"parallel leader outside box");
            Check(DrawingOps.Contains("rearrange_drawing_leaders") && !EditOps.Contains("rearrange_drawing_leaders"),"standalone drawing transaction");
            Check(OccurrenceSegments("/COMPONENT%20base%201/box%2F1").SequenceEqual(new[]{"COMPONENT%20base%201","box%2F1"}),"escaped path boundary");
            Check(UnderPath("/base/box/leaf","/base/box") && !UnderPath("/base/box2","/base/box"),"unambiguous branch prefix");
            Check(OccurrenceSegments(string.Concat(Enumerable.Repeat("/A",64))).Length==64,"maximum path depth");
            foreach(var bad in new[]{"/","/A//B","/A/..","/A%20%","A/B",string.Concat(Enumerable.Repeat("/A",65))})
                Reject<ArgumentException>(()=>OccurrenceSegments(bad),"invalid occurrence path");
            Check(Gap3(RotateAssemblyPoint(x,z,Math.PI/2),y)<1e-10,"positive assembly rotation");
            Check(Gap3(RotateAssemblyPoint(z,x,-Math.PI/2),y)<1e-10,"negative assembly rotation");
            var domain=new[]{-.015,.017};
            Check(ParameterAt(domain,0,129)==domain[0] && ParameterAt(domain,128,129)==domain[1],"both native edge limits");
            Check(Math.Abs(ParameterAt(domain,512,1025)-.001)<1e-12,"dense mid parameter");
            var square=new[]{new double[3],x,new[]{1d,1d,0d},y};
            var cap=square.Select(pt=>new[]{3+2*pt[0],5+2*pt[1],6d}).ToArray();
            Check(Math.Abs(PeriodicArea(square,SectionNormal(square))-61d/90)<1e-10,"uniform cubic rounded square");
            Check(Math.Abs(SectionVolume(square,cap)-14*61d/90)<1e-10,"translated periodic taper");
            Check(Math.Abs(SectionVolume(cap,square)-SectionVolume(square,cap))<1e-10,"reverse plane order");
            Reject<ArgumentException>(()=>SectionNormal(new[]{new double[3],x,y,z}),"nonplanar poles");
            Reject<ArgumentException>(()=>SectionNormal(new[]{square[0],square[2],x,y}),"crossing poles");
            Reject<ArgumentException>(()=>SectionVolume(square,square),"coplanar loft");
            Reject<ArgumentException>(()=>SectionVolume(square,cap.Reverse().ToArray()),"opposite section winding");
            Reject<ArgumentException>(()=>SectionVolume(square,cap.Take(3).ToArray()),"incompatible periodic pole counts");
            Check(Tools.Contains("analyze_face_intersections") && !SurfaceOps.Contains("analyze_face_intersections"),"read-only face traversal");
            Check(Math.Abs(ConeDepth(8,118)-2.403442476)<1e-7,"drill point");
            Check(Math.Abs(ConeDepth(12-6,90)-3)<1e-9,"countersink depth");
            Check(InRange(.1,"d",.1,10)==.1 && InRange(10,"d",.1,10)==10,"inclusive limits");
            foreach(double v in new[]{double.NaN,double.NegativeInfinity,double.PositiveInfinity,.099,10.001})
                Reject<ArgumentException>(()=>InRange(v,"d",.1,10),"nonfinite or outside range");
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("de-DE");
            Check(BrepOrder(new[]{-0d,1d})==BrepOrder(new[]{0d,1d+1e-10}),"B-Rep endpoint noise");
            Check(string.CompareOrdinal(BrepOrder(new[]{-10d}),BrepOrder(new[]{-2d}))<0 &&
                string.CompareOrdinal(BrepOrder(new[]{2d}),BrepOrder(new[]{10d}))<0,"B-Rep numeric ordering");
            Check(Math.Abs(SolverValue(Real(-.003125))+.003125)<1e-12,"invariant F06 exponent");
            const string mat="MAT1           12.0700+8        0.2500007.8720-6";
            Check(CardNumber(mat,2)==207000000 && Math.Abs(CardNumber(mat,5)-7.872e-6)<1e-14,"NX compact MAT1 exponents");
            Check(CardNumber("PLOAD4         2       4-5.00000",3)==-5,"signed pressure");
            Reject<FormatException>(()=>CardNumber(mat,3),"missing material field");
            Reject<FormatException>(()=>CardNumber(mat,8),"truncated card");
            Check(Math.Abs(RefinementChange(-9,-10)-.1)<1e-10,"relative change uses finer solution");
            Reject<FormatException>(()=>RefinementChange(1,0),"zero reference");
            Reject<FormatException>(()=>RefinementChange(double.NaN,1),"invalid sample");
            var tip=new[]{0d,0d,20d};var end=new[]{100d,0d,20d};var clamp=new[]{45d,8d,110d,65d,20d,130d};
            Check(SweptBoxHit(tip,end,clamp,8,83,93),"holder tangent midway");
            Check(!SweptBoxHit(end,tip,clamp,7.9,83,93),"holder clears in Y");
            Check(!SweptBoxHit(tip,end,clamp,12,0,83),"cutter clears in Z");
            foreach(string bad in new[]{"NaN","Infinity","1,0","FATAL","1E999"})
                Reject<FormatException>(()=>SolverValue(bad),"F06 invalid number");
            Check(Tools.Distinct().Count()==Tools.Length && EditOps.All(PreviewFields.ContainsKey),"generated whitelist");
            Console.WriteLine("PASS {0} C# geometry, numeric and contract checks",count);
            string folder=Path.Combine(args[0],Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            using(var ids=new SessionIds(folder)) {
                Check(ids.Add("A") && ids.Add("a") && !ids.Add("A"),"case-sensitive ID");
                for(int i=0;i<100005;i++) if(!ids.Add("id_"+i)) throw new Exception("Dropped ID "+i);
                Check(!ids.Add("A") && !ids.Add("id_0") && !ids.Add("id_4096") && !ids.Add("id_100004"),"session dedupe");
                Check(ids.Add("after_limit"),"no lifetime stop");
            }
            Check(!Directory.EnumerateFileSystemEntries(folder).Any(),"cleanup");Directory.Delete(folder);
            Console.WriteLine("PASS session ID spill, 100005 unique requests, old duplicates, automatic cleanup");
        }
    }
}
