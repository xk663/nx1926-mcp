using System;
using System.Linq;
using System.Collections.Generic;
using NXOpen;
using NXOpen.Drawings;
using NXOpen.Annotations;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static string SheetName(JObject a) {
            var name=Text(a,"sheet",40);
            if(name!=name.Trim() || name.Any(c=>!char.IsLetterOrDigit(c) && " _-".IndexOf(c)<0))
                throw Invalid("sheet name");
            return name;
        }
        static Dictionary<int,int> HiddenLayers() {
            return Enumerable.Range(1,256).Where(i=>P.Layers.GetState(i)==NXOpen.Layer.State.Hidden)
                .ToDictionary(i=>i,i=>P.Layers.GetAllObjectsOnLayer(i).Length);
        }
        static void ShowTemplateLayers(DrawingSheet sheet,Dictionary<int,int> hidden) {
            foreach(var pair in hidden) {
                var objects=P.Layers.GetAllObjectsOnLayer(pair.Key);
                if(objects.Length<=pair.Value || !objects.Any(o=>(o is Curve || o is Annotation)
                        && OnDrawing(o.Tag,sheet))) continue;
                if(pair.Value>0) throw new Fault("LAYER_CONFLICT","Hidden template layer "+pair.Key+" is already occupied",
                    "Inspect the hidden layer before using this template");
                P.Layers.SetState(pair.Key,NXOpen.Layer.State.Selectable);
            }
        }
        static double[] ViewBounds(DraftingView view) {
            var bounds=new double[4];U.Draw.AskViewBorders(view.Tag,bounds);
            return bounds;
        }
        static double[] Rectangle(JToken token,string name) {
            var r=Vector(token,name,4);
            if(r[2]-r[0]<5 || r[3]-r[1]<5) throw Invalid(name+" [xmin,ymin,xmax,ymax]");
            return r;
        }
        // Only long, sheet-dependent lines near paper edges are candidates.
        // A caller can narrow the usable rectangle for an irregular border.
        static double[] InnerFrame(DrawingSheet sheet,out int edges) {
            double w=sheet.Length,h=sheet.Height;
            var box=new[]{0d,0d,w,h};
            foreach(var line in P.Curves.ToArray().OfType<Line>()) {
                var a=line.StartPoint;var b=line.EndPoint;
                double dx=Math.Abs(a.X-b.X),dy=Math.Abs(a.Y-b.Y);
                if(!((dx<0.01 && dy>0.6*h) || (dy<0.01 && dx>0.6*w)) || !OnDrawing(line.Tag,sheet)) continue;
                if(dx<0.01) {
                    if(a.X<0.2*w) box[0]=Math.Max(box[0],a.X);
                    if(a.X>0.8*w) box[2]=Math.Min(box[2],a.X);
                } else {
                    if(a.Y<0.2*h) box[1]=Math.Max(box[1],a.Y);
                    if(a.Y>0.8*h) box[3]=Math.Min(box[3],a.Y);
                }
            }
            edges=0;
            double[] paper={0,0,w,h};
            for(int i=0;i<4;i++) {
                if(Math.Abs(box[i]-paper[i])>0.01) edges++;
                else box[i]=paper[i]+(i<2?10:-10);
            }
            return box;
        }
        class Layout {
            public double[] frame,area;
            public int detected_edges;
            public TitleTable[] tables;
            public string source;
            public List<string> issues=new List<string>();
            internal string Conflict(double[] box) {
                if(!ContainsBox(area,box)) return "outside drawing area";
                var hit=tables.FirstOrDefault(t=>Intersects(t.bounds,box));
                return hit==null?null:"overlaps table "+hit.id;
            }
        }
        static Layout LayoutFor(DrawingSheet sheet,bool includeDimensions=true) {
            var layout=new Layout();
            layout.frame=InnerFrame(sheet,out layout.detected_edges);
            layout.tables=SheetTables(sheet,SheetBlocks(sheet));
            string saved=Attr(sheet,"AI_DRAW_AREA");
            layout.area=saved==null?(double[])layout.frame.Clone():
                Rectangle(JArray.Parse(saved),"AI_DRAW_AREA");
            layout.source=saved==null?"inferred":"specified";
            if(!ContainsBox(layout.frame,layout.area)) layout.issues.Add("drawing area exceeds frame");
            var views=sheet.GetDraftingViews();
            var boxes=views.Select(ViewBounds).ToArray();
            for(int i=0;i<views.Length;i++) {
                var message=layout.Conflict(boxes[i]);
                if(message!=null) layout.issues.Add(views[i].Name+" "+message);
                for(int k=0;k<i;k++) if(Intersects(boxes[i],boxes[k]))
                    layout.issues.Add(views[i].Name+" overlaps "+views[k].Name);
            }
            if(includeDimensions) foreach(var dim in P.Dimensions.ToArray().Where(d=>OnDrawing(d.Tag,sheet))) {
                var region=TextExtent(TextMetrics(dim));
                var message=region==null?"NX text metrics unavailable":layout.Conflict(region.bounds_mm);
                if(message!=null) layout.issues.Add(dim.GetType().Name+" "+message);
            }
            return layout;
        }
        static Fault LayoutFault(string message) {
            return new Fault("LAYOUT_CONFLICT",message,"Inspect get_sheet_layout, reduce scale or choose a clear region in area");
        }
        static bool GuardLayout(DrawingSheet sheet) {
            return Attr(sheet,"AI_TEMPLATE")=="company" || Attr(sheet,"AI_DRAW_AREA")!=null || Attr(sheet,"AI_TITLE_TABLE")!=null;
        }
        static void CheckLayout(DrawingSheet sheet) {
            if(!GuardLayout(sheet)) return;
            var layout=LayoutFor(sheet);
            if(layout.issues.Count!=0) throw LayoutFault(string.Join(", ",layout.issues.Take(5)));
        }
        static object InspectLayout(DrawingSheet sheet) {
            var layout=LayoutFor(sheet);
            return new {sheet=sheet.Name,width=sheet.Length,height=sheet.Height,projection=sheet.ProjectionAngle.ToString(),
                template=Attr(sheet,"AI_TEMPLATE"),file=Attr(sheet,"AI_TEMPLATE_FILE"),title_file=Attr(sheet,"AI_TITLE_TABLE"),layout=layout,
                views=sheet.GetDraftingViews().Select(v=>new {name=v.Name,@ref=Attr(v,"AI_REF"),bounds=ViewBounds(v)}).ToArray()};
        }
        static void ConfigureLayout(DrawingSheet sheet,JObject a) {
            if(sheet.Units!=DrawingSheet.Unit.Millimeters) throw Invalid("template units: require mm");
            sheet.SetUserAttribute("AI_TEMPLATE",-1,Text(a,"template"),Update.Option.Now);
            if(a["template_file"]!=null || (string)a["template"]=="company")
                sheet.SetUserAttribute("AI_TEMPLATE_FILE",-1,(string)a["template_file"]??"company.prt",Update.Option.Now);
            if(a["drawing_area"]!=null) {
                var area=Rectangle(a["drawing_area"],"drawing_area");
                var layout=LayoutFor(sheet);
                var reason=layout.Conflict(area);
                if(reason!=null) throw LayoutFault(reason);
                sheet.SetUserAttribute("AI_DRAW_AREA",-1,JArray.FromObject(area).ToString(Newtonsoft.Json.Formatting.None),Update.Option.Now);
            }
            CheckLayout(sheet);
        }
        static double[] FitZone(DrawingSheet sheet,JObject a) {
            var area=Rectangle(a["zone"],"zone");
            var reason=LayoutFor(sheet).Conflict(area);
            if(reason!=null) throw LayoutFault(reason);
            return area;
        }
        static void CenterView(DrawingSheet sheet,DraftingView view,double[] zone) {
            var bounds=ViewBounds(view);
            var point=new double[2];U.Draw.AskDrawingRefPt(view.Tag,point);
            for(int i=0;i<2;i++) point[i]+=(zone[i]+zone[i+2]-bounds[i]-bounds[i+2])/2;
            U.Draw.MoveView(view.Tag,point);
            U.Draw.UpdateOneView(sheet.Tag,view.Tag);
            bounds=ViewBounds(view);
            if(!ContainsBox(zone,bounds))
                throw LayoutFault("Measured view "+Dim(bounds[2]-bounds[0])+" x "+Dim(bounds[3]-bounds[1])+" mm does not fit zone");
        }
    }
}
