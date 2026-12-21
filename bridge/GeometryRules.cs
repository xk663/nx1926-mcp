using System;
using System.Linq;
using System.Globalization;

namespace NxCad {
    internal static partial class Cad {
        static double Cross(double[] a,double[] b,double[] c) {
            return (b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0]);
        }
        static bool Intersects(double[] a,double[] b,double[] c,double[] d) {
            for(int i=0;i<2;i++)
                if(Math.Max(a[i],b[i])<Math.Min(c[i],d[i]) || Math.Max(c[i],d[i])<Math.Min(a[i],b[i])) return false;
            return Cross(a,b,c)*Cross(a,b,d)<=0 && Cross(c,d,a)*Cross(c,d,b)<=0;
        }

        static bool ContainsBox(double[] outer,double[] inner) {
            return outer[0]<=inner[0]+0.01 && outer[1]<=inner[1]+0.01 &&
                outer[2]>=inner[2]-0.01 && outer[3]>=inner[3]-0.01;
        }
        static bool Intersects(double[] a,double[] b) {
            return a[0]<b[2]-0.01 && a[2]>b[0]+0.01 && a[1]<b[3]-0.01 && a[3]>b[1]+0.01;
        }

        static double Dot3(double[] a,double[] b) {return a[0]*b[0]+a[1]*b[1]+a[2]*b[2];}
        static double[] Cross3(double[] a,double[] b) {
            return new[]{a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]};
        }
        static double[] Normalize3(double[] v) {
            double n=Math.Sqrt(Dot3(v,v));if(!(n>1e-12)) throw Invalid("singular face or edge");
            return v.Select(x=>x/n).ToArray();
        }
        static double Gap3(double[] a,double[] b) {return Math.Sqrt(a.Zip(b,(x,y)=>(x-y)*(x-y)).Sum());}
        static double RefinementChange(double coarse,double fine) {
            if(fine==0 || double.IsNaN(fine) || double.IsInfinity(fine)) throw SimError("Undefined refinement reference");
            double delta=Math.Abs((fine-coarse)/fine);
            if(double.IsInfinity(delta) || double.IsNaN(delta)) throw SimError("Invalid refinement change");
            return delta;
        }
        // Union of axis-aligned bounds over a segment, including end contact and any full XY arc.
        static bool SweptBoxHit(double[] a,double[] b,double[] box,double radius,double low,double high) {
            for(int i=0;i<3;i++) {
                if(Math.Min(a[i],b[i])+(i==2?low:-radius)>box[i+3]+1e-6 ||
                   Math.Max(a[i],b[i])+(i==2?high:radius)<box[i]-1e-6) return false;
            }
            return true;
        }

        static double[] PositionedVector(double[] v,double[] axes) {
            return Enumerable.Range(0,3).Select(i=>v[0]*axes[i]+v[1]*axes[i+3]+v[2]*axes[i+6]).ToArray();
        }

        static string Real(double x) {return x.ToString("0.0########E+00",CultureInfo.InvariantCulture);}
        static double SolverValue(string s) {
            double value;if(!double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out value) || double.IsNaN(value) || double.IsInfinity(value)) throw SimError("Non-numeric F06 result");
            return value;
        }
        // Simcenter's fixed-width MAT1 and FORCE cards omit the E in compact exponents.
        static double CardNumber(string row,int field) {
            if(row.Length<field*8+1) throw SimError("Truncated solver input card");
            var value=row.Substring(field*8,Math.Min(8,row.Length-field*8)).Trim();
            int sign=Math.Max(value.LastIndexOf('+'),value.LastIndexOf('-'));
            if(sign>0 && char.IsDigit(value[sign-1])) value=value.Insert(sign,"E");
            return SolverValue(value);
        }

        // UF supplies the top left corner in sheet coordinates, but width and
        // height are measured along the *rotated* text axes, including tolerances.
        sealed class TextRegion {
            public double angle_rad;
            public double[][] corners_mm;
            public double[] bounds_mm;
            public string source;
            internal bool Overlaps(TextRegion other) {
                if(!Intersects(bounds_mm,other.bounds_mm)) return false;
                foreach(var angle in new[]{angle_rad,other.angle_rad}) {
                    double x=Math.Cos(angle),y=Math.Sin(angle);
                    for(int i=0;i<2;i++) {
                        Func<double[],double> project=p=>x*p[0]+y*p[1];
                        if(corners_mm.Max(project)<=other.corners_mm.Min(project)+.01 ||
                           other.corners_mm.Max(project)<=corners_mm.Min(project)+.01) return false;
                        double next=-y;y=x;x=next;
                    }
                }
                return true;
            }
        }

        static void ValidateProfile(double[][] pts) {
            int n=pts.Length-1;
            if(!pts[0].SequenceEqual(pts[n])) throw Invalid("open profile");
            for(int i=0;i<n;i++) {
                var start=pts[i];var end=pts[i+1];
                if(Math.Abs(Cross(start,end,pts[(i+2)%n]))<1e-8) throw Invalid("zero length or collinear segments");
                for(int k=i+2;k<n;k++) {
                    if(i==0 && k==n-1) continue;
                    if(Intersects(start,end,pts[k],pts[k+1])) throw Invalid("self-intersection");
                }
            }
        }

        static void ValidateFrame(double[] x,double[] y) {
            if(Math.Abs(x.Sum(v=>v*v)-1)>1e-8 || Math.Abs(y.Sum(v=>v*v)-1)>1e-8 || Math.Abs(x.Zip(y,(u,v)=>u*v).Sum())>1e-8)
                throw Invalid("orthonormal x_axis and y_axis");
        }

        static double InRange(double n,string field,double min,double max) {
            if(double.IsNaN(n) || double.IsInfinity(n) || n<min || n>max) throw Invalid(field);
            return n;
        }
        static double ConeDepth(double diameter,double includedAngle) {
            return diameter/2/Math.Tan(includedAngle*Math.PI/360);
        }
        // Fixed-width keys are only for ordering and grouping. Compare unrounded dimensions separately.
        static string BrepOrder(double[] values) {
            return string.Join(",",values.Select(x=>((long)Math.Round(x*1e7)+10000000000000000L).ToString("D17",CultureInfo.InvariantCulture)));
        }

        // NX gives the adjusted baseline in sheet coordinates, and the distance
        // to the top along the local Y axis (not necessarily the font height).
        static TextRegion FontBox(double x,double y,double angle,double width,double height,double top,string source) {
            if(!(width>0 && height>0) || new[]{x,y,angle,width,height,top}.Any(n=>double.IsNaN(n)||double.IsInfinity(n))) return null;
            double c=Math.Cos(angle),s=Math.Sin(angle);
            x-=s*top;y+=c*top;
            var pts=new[]{new[]{x,y},new[]{x+width*c,y+width*s},new[]{x+width*c+height*s,y+width*s-height*c},new[]{x+height*s,y-height*c}};
            return new TextRegion{source=source,angle_rad=angle,corners_mm=pts,bounds_mm=RangeOf(pts)};
        }
        static double[] RangeOf(double[][] pts) {
            return new[]{pts.Min(p=>p[0]),pts.Min(p=>p[1]),pts.Max(p=>p[0]),pts.Max(p=>p[1])};
        }
        static TextRegion TextEnvelope(TextRegion[] parts) {
            if(parts.Length==0 || parts.Any(r=>r==null)) return null;
            if(parts.Length==1) return parts[0];
            double a=parts[0].angle_rad;
            bool mixed=parts.Any(r=>Math.Cos(r.angle_rad-a)<1-1e-12);
            if(mixed) a=0;
            double c=Math.Cos(a),s=Math.Sin(a);
            var pts=parts.SelectMany(r=>r.corners_mm).ToArray();
            var b=RangeOf(pts.Select(p=>new[]{p[0]*c+p[1]*s,p[1]*c-p[0]*s}).ToArray());
            var box=FontBox(b[0]*c-b[3]*s,b[0]*s+b[3]*c,a,b[2]-b[0],b[3]-b[1],0,
                mixed?"NX mixed angles, sheet axes":"NX text components");
            box.bounds_mm=RangeOf(pts);
            return box;
        }
        static bool SegmentHitsBox(double[] start,double[] end,double[] box) {
            double lo=0,hi=1;
            for(int i=0;i<2;i++) {
                double d=end[i]-start[i];
                if(Math.Abs(d)<1e-10) {
                    if(start[i]<box[i] || start[i]>box[i+2]) return false;
                } else {
                    double a=(box[i]-start[i])/d,b=(box[i+2]-start[i])/d;
                    lo=Math.Max(lo,Math.Min(a,b));hi=Math.Min(hi,Math.Max(a,b));
                    if(hi<lo) return false;
                }
            }
            return true;
        }
        // Compare escaped NX journal identifiers verbatim. A slash inside an
        // identifier is %2F and never creates a second path segment.
        static string[] OccurrenceSegments(string path) {
            if(path.Length>65536 || !path.StartsWith("/",StringComparison.Ordinal)) throw Invalid("occurrence_path");
            var segments=path.Substring(1).Split('/');
            if(segments.Length>64 || segments.Any(x=>x.Length==0 || x=="." || x==".." ||
                !System.Text.RegularExpressions.Regex.IsMatch(x,@"\A(?:[a-zA-Z0-9_.~-]|%[0-9A-F]{2})+\z"))) throw Invalid("occurrence_path");
            return segments;
        }
        static bool UnderPath(string path,string parent) {
            return path==parent || path.StartsWith(parent+"/",StringComparison.Ordinal);
        }
        static double[] RotateAssemblyPoint(double[] point,double[] axis,double radians) {
            var cross=Cross3(axis,point);double dot=Dot3(axis,point),c=Math.Cos(radians),s=Math.Sin(radians);
            return Enumerable.Range(0,3).Select(i=>point[i]*c+cross[i]*s+axis[i]*dot*(1-c)).ToArray();
        }
        static double ParameterAt(double[] range,int index,int count) {
            return index==0?range[0]:index==count-1?range[1]:range[0]+(range[1]-range[0])*index/(count-1);
        }
        static double[] Difference3(double[] a,double[] b) {return new[]{a[0]-b[0],a[1]-b[1],a[2]-b[2]};}
        // A strictly convex control polygon keeps a periodic planar section simple.
        static double[] SectionNormal(double[][] pts) {
            var normal=Normalize3(Cross3(Difference3(pts[1],pts[0]),Difference3(pts[2],pts[0])));
            for(int i=0;i<pts.Length;i++) {
                int next=(i+1)%pts.Length;
                var side=Normalize3(Difference3(pts[next],pts[i]));
                if(Math.Abs(Dot3(normal,Difference3(pts[i],pts[0])))>1e-6) throw Invalid("planar closed section");
                for(int k=0;k<pts.Length;k++) if(k!=i && k!=next &&
                    Dot3(normal,Cross3(side,Difference3(pts[k],pts[i])))<=1e-6) throw Invalid("strictly convex ordered poles");
            }
            return normal;
        }
        // Green's theorem on each polynomial span of a uniform periodic cubic B-spline.
        static double PeriodicArea(double[][] points,double[] normal) {
            var p=points.Select(v=>Difference3(v,points[0])).ToArray();double sum=0;
            for(int i=0;i<p.Length;i++) {
                var a=p[i];var b=p[(i+1)%p.Length];var c=p[(i+2)%p.Length];var d=p[(i+3)%p.Length];
                var coeff=new[]{new double[3],new double[3],new double[3],new double[3]};
                for(int k=0;k<3;k++) {
                    coeff[0][k]=(a[k]+4*b[k]+c[k])/6;coeff[1][k]=(c[k]-a[k])/2;
                    coeff[2][k]=(a[k]-2*b[k]+c[k])/2;coeff[3][k]=(-a[k]+3*b[k]-3*c[k]+d[k])/6;
                }
                for(int j=1;j<4;j++) for(int k=0;k<j;k++)
                    sum+=Dot3(normal,Cross3(coeff[k],coeff[j]))*(j-k)/(j+k);
            }
            return sum/2;
        }
        static double SectionVolume(double[][] first,double[][] second) {
            var normal=SectionNormal(first);SectionNormal(second);
            double height=Math.Abs(Dot3(normal,Difference3(second[0],first[0])));
            double scale=Gap3(second[0],second[1])/Gap3(first[0],first[1]);
            if(first.Length!=second.Length || height<.001 || first.Where((v,i)=>
                Gap3(Difference3(second[i],second[0]),Difference3(v,first[0]).Select(x=>x*scale).ToArray())>1e-6).Any())
                throw Invalid("separated closed profiles with corresponding poles, translation and positive uniform scale");
            return PeriodicArea(first,normal)*height*(1+scale+scale*scale)/3;
        }
    }
}
