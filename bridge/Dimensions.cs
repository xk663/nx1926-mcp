using System;
using System.Linq;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.UF;
using NXOpen.Utilities;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static double[] MapPoint(DraftingView view,double[] pt) {
            var xy=new double[2];U.View.MapModelToDrawing(view.Tag,pt,xy);return xy;
        }
        static Candidate SelectPoint(Candidate[] points,JObject a,string field) {
            string key=Text(a,field);
            var matches=points.Where(p=>p.key==key).ToArray();
            if(matches.Length!=1) throw new Fault("CANDIDATE_CHANGED",key,"Refresh get_dimension_candidates");
            return matches[0];
        }
        static bool ProjectedLine(Candidate c) {
            return c.edge_type=="Linear" && c.other_xy!=null &&
                c.xy.Zip(c.other_xy,(x,y)=>Math.Abs(x-y)).Max()>0.001;
        }
        static string DimensionRef(Dimension d) {
            var p=d.AnnotationOrigin;
            return Attr(d,"AI_DIM_REF")??"D"+GeometryKey(d.GetType().Name+"|"+Dim(p.X)+"|"+Dim(p.Y)+"|"+Dim(d.ComputedSize));
        }
        static object DimensionInfo(Dimension d) {
            var p=d.AnnotationOrigin;
            bool angle=d is BaseAngularDimension;
            var tol=d.ToleranceType;
            double? upper=null,lower=null;
            if(tol!=ToleranceType.None) {
                if(angle) {
                    using(var t=((BaseAngularDimension)d).GetTolerance()) {
                        upper=t.GetUpperToleranceDegrees().ItemValue;
                        lower=t.GetLowerToleranceDegrees().ItemValue;
                    }
                } else {upper=d.UpperMetricToleranceValue;lower=d.LowerMetricToleranceValue;}
                // NX deliberately returns a default lower deviation for equal bilateral dimensions.
                if(tol==ToleranceType.BilateralOneLine) lower=-upper;
                if(tol==ToleranceType.UnilateralAbove) lower=0;
                if(tol==ToleranceType.UnilateralBelow) upper=0;
            }
            return new {@ref=DimensionRef(d),value=d.ComputedSize,unit=angle?"deg":"mm",
                position=new[]{p.X,p.Y},type=d.GetType().Name,associations=d.NumberOfAssociativities,
                tolerance=new {type=tol.ToString(),upper=upper,lower=lower,
                    decimals=angle || tol==ToleranceType.None?null:(int?)d.MetricToleranceDecimalPlaces}};
        }
        static void CheckNominal(Dimension d,JObject a) {
            bool angular=d is BaseAngularDimension;
            double expected=Number(a["expected"],"expected",0.001,angular?360:100000);
            if(Math.Abs(d.ComputedSize-expected)>0.02)
                throw new Fault("DIMENSION_MISMATCH","NX measured "+Dim(d.ComputedSize)+(angular?" deg":" mm"),
                    "Check the view and selected edge endpoints. Angular endpoint choices select different rays");
            if(d.NumberOfAssociativities<1) throw Invalid("non-associative dimension");
        }
        static object ChamferDimensionEdit(JObject a) {
            Fields(a,"work sheet view ref first second position expected expected_checkpoint");
            var sheet=ActiveSheet(a);var view=ViewByRef(sheet,Name(a,"view"));var id=Name(a,"ref");
            if(P.Dimensions.ToArray().Any(d=>OnDrawing(d.Tag,sheet) && Same(DimensionRef(d),id))) throw new Fault("REF_EXISTS",id);
            var points=DimensionPoints(view).ToArray();var p=SelectPoint(points,a,"first");var q=SelectPoint(points,a,"second");
            if(!ProjectedLine(p) || !ProjectedLine(q) || p.association.object_tag==q.association.object_tag || Gap3(p.point,q.point)>.0001)
                throw Invalid("chamfer and adjacent straight edge at their shared endpoint");
            double[] u=p.other_xy.Zip(p.xy,(x,y)=>x-y).ToArray(),v=q.other_xy.Zip(q.xy,(x,y)=>x-y).ToArray();
            double dot=u[0]*v[0]+u[1]*v[1],cross=u[0]*v[1]-u[1]*v[0];
            if(Math.Abs(Math.Abs(dot)-Math.Abs(cross))>1e-6*Math.Abs(cross) || dot>=0) throw Invalid("45 degree chamfer");
            var pos=OnSheet(a,"position",sheet);var b=P.Dimensions.CreateChamferDimensionBuilder(null);
            try {
                b.FirstAssociativity.SetValue((Edge)NXObjectManager.Get(p.association.object_tag),view,new Point3d(p.point[0],p.point[1],p.point[2]));
                b.SecondAssociativity.SetValue((Edge)NXObjectManager.Get(q.association.object_tag),view,new Point3d(q.point[0],q.point[1],q.point[2]));
                b.Origin.SetInferRelativeToGeometry(false);b.Origin.Origin.SetValue(null,null,new Point3d(pos[0],pos[1],0));
                var result=b.Commit() as ChamferDimension;
                if(result==null || !OnDrawing(result.Tag,sheet)) throw Invalid("native chamfer dimension");
                CheckNominal(result,a);result.SetUserAttribute("AI_DIM_REF",-1,id,Update.Option.Now);Stamp(result);CheckLayout(sheet);
                return DimensionInfo(result);
            } finally {b.Destroy();}
        }
        static object AddDimension(JObject a) {
            var sheet=Sheet(a);
            var view=ViewByRef(sheet,Name(a,"view"));
            string id=a["ref"]==null?"D"+Guid.NewGuid().ToString("N"):Name(a,"ref");
            if(P.Dimensions.ToArray().Any(d=>OnDrawing(d.Tag,sheet) && Same(DimensionRef(d),id))) throw new Fault("REF_EXISTS",id);
            var points=DimensionPoints(view).ToArray();
            string mode=Text(a,"direction");
            var p=SelectPoint(points,a,"first");
            bool radial=mode=="diameter" || mode=="radius";
            var q=radial?p:SelectPoint(points,a,"second");
            var first=p.association;var second=q.association;
            var pos=OnSheet(a,"position",sheet).Concat(new[]{0d}).ToArray();
            var text=new UFDrf.Text();
            Tag dim;
            if(radial && !p.circleInView) throw Invalid("select an arc normal to the view");
            switch(mode) {
                case "diameter":U.Drf.CreateDiameterDim(ref first,ref text,pos,out dim);break;
                case "radius":U.Drf.CreateRadiusDim(ref first,ref text,pos,out dim);break;
                case "angular":
                    if(!ProjectedLine(p) || !ProjectedLine(q) || first.object_tag==second.object_tag)
                        throw Invalid("two distinct projected straight edges");
                    var u=p.xy.Zip(p.other_xy,(x,y)=>x-y).ToArray();
                    var v=q.xy.Zip(q.other_xy,(x,y)=>x-y).ToArray();
                    if(Math.Abs(u[0]*v[1]-u[1]*v[0])<1e-8) throw Invalid("parallel lines");
                    // UF_DRF uses the endpoint modifiers to choose the two rays.
                    U.Drf.CreateAngularDim(Number(a["expected"],"expected",0.001,359.999)>180?2:1,
                        ref first,ref second,ref text,pos,out dim);
                    break;
                case "horizontal":U.Drf.CreateHorizontalDim(ref first,ref second,ref text,pos,out dim);break;
                case "vertical":U.Drf.CreateVerticalDim(ref first,ref second,ref text,pos,out dim);break;
                default:throw Invalid("direction");
            }
            var result=(Dimension)NXObjectManager.Get(dim);
            CheckNominal(result,a);
            result.SetUserAttribute("AI_DIM_REF",-1,id,Update.Option.Now);
            Stamp(result);
            CheckLayout(sheet);
            return DimensionInfo(result);
        }

        // Direct property edits can leave cached tolerance graphics in 1926.
        // Commit the native style, also updating nominal precision for limit dimensions.
        static void CommitToleranceStyle(Dimension d,ToleranceType type) {
            Builder builder;
            DimensionStyleBuilder style;
            if(d is BaseAngularDimension) {
                var b=P.Dimensions.CreateAngularDimensionBuilder((BaseAngularDimension)d);
                builder=b;style=b.Style.DimensionStyle;
            } else if(d is RadiusDimension || d is DiameterDimension) {
                var b=P.Dimensions.CreateRadialDimensionBuilder(d);
                builder=b;style=b.Style.DimensionStyle;
            } else {
                var b=P.Dimensions.CreateLinearDimensionBuilder(d);
                builder=b;style=b.Style.DimensionStyle;
            }
            try {
                style.ToleranceType=type;
                if(type==ToleranceType.LimitTwoLines)
                    style.DimensionValuePrecision=Math.Max(style.DimensionValuePrecision,d.MetricToleranceDecimalPlaces);
                if(!builder.Validate()) throw Invalid("NX dimension style");
                builder.Commit();
            } finally {builder.Destroy();}
        }
        static object SetDimensionTolerance(JObject a) {
            var sheet=Sheet(a);
            string id=Name(a,"dimension");
            var dims=P.Dimensions.ToArray().Where(x=>OnDrawing(x.Tag,sheet) && Same(DimensionRef(x),id)).ToArray();
            if(dims.Length!=1) throw new Fault("DIMENSION_NOT_UNIQUE",id,"Refresh list_dimensions for the intended sheet");
            var d=dims[0];
            CheckNominal(d,a);
            bool angle=d is BaseAngularDimension;
            if(!angle && !(d is HorizontalDimension || d is VerticalDimension || d is RadiusDimension || d is DiameterDimension))
                throw Invalid("unsupported dimension type");
            ToleranceType type;
            switch(Text(a,"style")) {
                case "none":type=ToleranceType.None;break;
                case "symmetric":type=ToleranceType.BilateralOneLine;break;
                case "deviation":type=ToleranceType.BilateralTwoLines;break;
                case "limits":type=ToleranceType.LimitTwoLines;break;
                default:throw Invalid("tolerance style");
            }
            if(type==ToleranceType.None) {
                if(a["upper"]!=null || a["lower"]!=null || a["decimals"]!=null) throw Invalid("remove tolerance without deviations");
                d.ToleranceType=type;
                CommitToleranceStyle(d,type);
            } else {
                bool symmetric=type==ToleranceType.BilateralOneLine;
                double upper=Number(a["upper"],"upper",-1000,1000);
                double lower=symmetric && a["lower"]==null?-upper:Number(a["lower"],"lower",-1000,1000);
                if(lower>=upper || (symmetric && Math.Abs(lower+upper)>1e-9) || d.ComputedSize+lower<=0) throw Invalid("signed deviations");
                if(angle) {
                    if(a["decimals"]!=null || type==ToleranceType.LimitTwoLines ||
                       Math.Abs(upper*60-Math.Round(upper*60))>1e-7 || Math.Abs(lower*60-Math.Round(lower*60))>1e-7)
                        throw Invalid("angle tolerances require whole arc minutes in degrees, symmetric or deviation");
                    var angular=(BaseAngularDimension)d;
                    using(var t=angular.GetTolerance()) {
                        t.ToleranceType=type;
                        t.SetUpperToleranceDegrees(new NXOpen.Annotations.Value(upper,null,2));
                        if(!symmetric) t.SetLowerToleranceDegrees(new NXOpen.Annotations.Value(lower,null,2));
                        angular.SetTolerance(t);
                    }
                } else {
                    if(a["decimals"]!=null && a["decimals"].Type!=JTokenType.Integer) throw Invalid("decimals");
                    int decimals=a["decimals"]==null?3:(int)Number(a["decimals"],"decimals",0,4);
                    if(new[]{upper,lower}.Any(x=>Math.Abs(Math.Round(x,decimals)-x)>1e-9))
                        throw Invalid("precision would round tolerance");
                    d.ToleranceType=type;
                    // In 1926 the PDF also uses the primary tolerance precision.
                    d.ToleranceDecimalPlaces=decimals;
                    d.MetricToleranceDecimalPlaces=decimals;
                    d.UpperMetricToleranceValue=upper;
                    if(!symmetric) d.LowerMetricToleranceValue=lower;
                    if(d.MetricToleranceDecimalPlaces!=decimals || d.ToleranceDecimalPlaces!=decimals)
                        throw Invalid("NX tolerance precision");
                }
                CommitToleranceStyle(d,type);
                if(Math.Abs(d.UpperMetricToleranceValue-upper)>1e-8 ||
                   (!symmetric && Math.Abs(d.LowerMetricToleranceValue-lower)>1e-8)) throw Invalid("NX tolerance readback");
            }
            if(d.ToleranceType!=type) throw Invalid("NX tolerance type");
            CheckNominal(d,a);
            CheckLayout(sheet);
            return DimensionInfo(d);
        }
    }
}
