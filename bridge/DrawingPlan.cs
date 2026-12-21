using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NXOpen;
using NXOpen.Drawings;
using NXOpen.Annotations;
using NXOpen.Utilities;
using NXOpen.UF;

namespace NxCad {
    internal static partial class Cad {
        static DrawingSheet ExistingSheet(JObject a) {
            var name=SheetName(a);
            var sheet=P.DrawingSheets.ToArray().SingleOrDefault(s=>s.Name==name);
            if(sheet==null) throw new Fault("SHEET_NOT_FOUND",name,"Read list_sheets");
            return sheet;
        }
        static DrawingSheet ActiveSheet(JObject a) {
            var sheet=ExistingSheet(a);
            if(P.DrawingSheets.CurrentDrawingSheet!=sheet) throw new Fault("SHEET_NOT_ACTIVE",sheet.Name,"Open the target sheet before planning");
            return sheet;
        }
        static object PlanDrawing(JObject a,bool execute) {
            Fields(a,execute?"work sheet plan_id reserve_bottom include_isometric":"work sheet reserve_bottom include_isometric");
            if(a["include_isometric"]!=null && a["include_isometric"].Type!=JTokenType.Boolean) throw Invalid("include_isometric");
            bool includeIso=(bool?)a["include_isometric"]??false;
            var sheet=ActiveSheet(a);
            if(sheet.GetDraftingViews().Length>0) throw LayoutFault("Start on a sheet without views");
            var layout=LayoutFor(sheet);var area=(double[])layout.area.Clone();
            var box=JObject.FromObject(Box(Solids(new JObject())));
            double[] size=box["size"].Values<double>().ToArray();
            double bottom=Number(a["reserve_bottom"],"reserve_bottom",0,1000);
            area[1]+=bottom;
            foreach(var t in layout.tables.Where(t=>Intersects(area,t.bounds)).OrderBy(t=>t.bounds[1])) {
                if(t.bounds[1]<(area[3]+area[1])/2) area[1]=Math.Max(area[1],t.bounds[3]+4);
                else area[3]=Math.Min(area[3],t.bounds[1]-4);
            }
            double gap=26,w=area[2]-area[0],h=area[3]-area[1];
            double margin=includeIso?14:gap;
            double col=size[1],row=size[1];double[] span=null;
            if(includeIso) {
                // Reserve space for the projected model box in the unused quadrant.
                // Imported view borders are checked again after actual NX placement.
                var axes=Axes(P.ModelingViews.FindObject("Isometric").Matrix);
                span=new[]{0,3}.Select(start=>Enumerable.Range(0,3).Sum(i=>Math.Abs(axes[start+i])*size[i])).ToArray();
                col=Math.Max(col,span[0]);row=Math.Max(row,span[1]);
            }
            double scale=new[]{10d,5,2,1,.5,.25,.2,.1,.05,.02,.01}.FirstOrDefault(s=>
                s*(size[0]+col)+gap+2*margin<w && s*(row+size[2])+gap+2*margin<h);
            if(scale==0) throw LayoutFault("Insufficient space after template and reserved area");
            var gen=Generation();var holes=Entities("hole",gen).ToArray();
            var planar=Entities("face",gen).Where(f=>f.normal!=null).ToArray();
            var score=new[]{size[1]*size[2],size[0]*size[2],size[0]*size[1]};
            for(int i=0;i<3;i++) score[i]*=1+.1*planar.Count(f=>Math.Abs(f.normal[i])>.999)+holes.Count(e=>Math.Abs(e.direction[i])>.999);
            var primary=new[]{"Right","Front","Top"}[Array.IndexOf(score,score.Max())];
            bool first=sheet.ProjectionAngle==DrawingSheet.ProjectionAngleType.FirstAngle;
            double x=(area[0]+area[2])/2+(first?1:-1)*(col*scale+gap)/2;
            double y=(area[1]+area[3])/2+(first?1:-1)*(row*scale+gap)/2;
            double dx=(size[0]+col)*scale/2+gap,dy=(size[2]+row)*scale/2+gap;
            var front=new {sheet=sheet.Name,@ref="front",direction="Front",scale=scale,hidden_lines=true,
                zone=new[]{x-size[0]*scale/2-12,y-size[2]*scale/2-12,x+size[0]*scale/2+12,y+size[2]*scale/2+12}};
            var top=new {sheet=sheet.Name,@ref="top",parent="front",side=first?"below":"above",position=new[]{x,y+(first?-dy:dy)},hidden_lines=true};
            var right=new {sheet=sheet.Name,@ref="right",parent="front",side=first?"left":"right",position=new[]{x+(first?-dx:dx),y},hidden_lines=true};
            var iso=includeIso?new {sheet=sheet.Name,@ref="iso",direction="Isometric",scale,hidden_lines=false,
                zone=new[]{right.position[0]-col*scale/2-12,top.position[1]-row*scale/2-12,
                           right.position[0]+col*scale/2+12,top.position[1]+row*scale/2+12}}:null;
            var key=Digest(new {checkpoint=ContextKey(),area,front,top,right});
            if(includeIso) key=Digest(new {key,iso,span});
            object titleScale=null;
            if(execute) {
                if(Text(a,"plan_id")!=key) throw ContextChanged();
                MakeView("fit_base_view",JObject.FromObject(front));
                MakeView("add_projection_view",JObject.FromObject(top));
                MakeView("add_projection_view",JObject.FromObject(right));
                if(includeIso) MakeView("fit_base_view",JObject.FromObject(iso));
                foreach(var view in sheet.GetDraftingViews()) U.Draw.UpdateOneView(sheet.Tag,view.Tag);
                var final=LayoutFor(sheet);
                if(final.issues.Count!=0 || sheet.GetDraftingViews().Length!=(includeIso?4:3) || sheet.GetDraftingViews().Any(v=>!ContainsBox(area,ViewBounds(v))) ||
                    (includeIso && sheet.GetDraftingViews().Any(v=>Math.Abs(DraftScale(v)-scale)>1e-6)))
                    throw LayoutFault("Projected views conflict with frame, reserved area, tables or one another");
                titleScale=CheckTitleScale(DiscoverFields(SheetBlocks(sheet),final.tables,true).ToArray(),sheet.GetDraftingViews(),new List<string>());
            }
            return new {plan_id=key,sheet=sheet.Name,projection=sheet.ProjectionAngle.ToString(),area=area,scale=scale,
                recommended_primary=primary,reason="Projected box areas weighted by parallel plane normals and hole axes. Front anchors the orthographic projections.",
                evidence=new {box,planar_faces=planar.Length,holes=holes.Select(e=>e.@ref).ToArray(),scores_xyz=score,isometric_box_mm=span},
                recommend_isometric=planar.Any(f=>f.normal.All(v=>Math.Abs(v)<.999)) || holes.Any(e=>e.direction.All(v=>Math.Abs(v)<.999)),
                isometric_reason="Oblique planes or bore axes may be foreshortened in all three orthographic views",
                recommend_section=holes.Length>0,recommend_detail=holes.Any(e=>(double)JObject.FromObject(e.geometric_size)["diameter_mm"]*scale<6),
                confidence=layout.detected_edges==4?.85:.65,manual_review=new[]{"technical notes","title scale","section and detail positions"},
                front,top,right,iso,title_scale=titleScale,readback=execute?InspectLayout(sheet):null};
        }
        static object DrawingAssociation(string op,JObject a) {
            Fields(a,"work expected_checkpoint sheet view ref first"+(op=="add_centerline" || op=="add_symmetry_centerline"?" second":op=="add_thread_callout"?" position thread":op=="add_hole_callout"?" position expected":""));
            var sheet=ActiveSheet(a);var view=ViewByRef(sheet,Name(a,"view"));var id=Name(a,"ref");
            var pts=DimensionPoints(view).ToArray();var p=SelectPoint(pts,a,"first");
            var edge=(Edge)NXObjectManager.Get(p.association.object_tag);
            if(op!="add_centerline" && (!p.circleInView || !p.fullCircle)) throw Invalid("face-on full circle");
            if(op=="add_thread_callout") {
                if(P.Dimensions.ToArray().Any(d=>OnDrawing(d.Tag,sheet) && Same(DimensionRef(d),id))) throw new Fault("REF_EXISTS",id);
                var thread=Find(Name(a,"thread"));var info=ThreadInfo(thread);
                if(info==null || !(bool)JObject.FromObject(info)["attached"]) throw Stale();
                var bore=Find(Attr(thread,"AI_THREAD"));var hole=HoleEntity(bore,Generation());
                if(Gap3(hole.world_point,p.point)>.001 || Math.Abs(p.radius.Value-2.5)>.001 || !bore.GetFaces().SelectMany(f=>f.GetEdges()).Any(e=>e.Tag==edge.Tag)) throw Stale();
                var pos=OnSheet(a,"position",sheet);var b=P.Dimensions.CreateRadialDimensionBuilder(null);
                try {
                    var pick=new Point3d(p.point[0]+3,p.point[1],p.point[2]);
                    b.IsHoleStyle=true;b.Measurement.Method=DimensionMeasurementBuilder.MeasurementMethod.HoleCallout;
                    b.FirstAssociativity.SetValue(thread,view,pick);
                    var settings=b.Style.HoleCalloutSettings;settings.ResetFromFeature(thread,null,view,pick);
                    var key=HoleCalloutSettingsBuilder.Featuretype.SymbolicThread;
                    var items=settings.GetListOfParameters(key);
                    for(int i=0;i<items.Length;i++) settings.SetNthParameterDisplay(key,i,
                        items[i]==HoleCalloutSettingsBuilder.Parametertype.Callout || items[i]==HoleCalloutSettingsBuilder.Parametertype.SymbolicThreadPitch ||
                        items[i]==HoleCalloutSettingsBuilder.Parametertype.Length);
                    b.Origin.SetInferRelativeToGeometry(false);b.Origin.Origin.SetValue(null,null,new Point3d(pos[0],pos[1],0));
                    var d=b.Commit() as Dimension;
                    if(d==null || d.NumberOfAssociativities<1 || !OnDrawing(d.Tag,sheet)) throw Invalid("associative thread dimension");
                    d.SetUserAttribute("AI_DIM_REF",-1,id,Update.Option.Now);Stamp(d);CheckLayout(sheet);
                    if(Math.Abs(d.ComputedSize-6)>.001) throw Invalid("thread nominal diameter");
                    var text=new List<string>();
                    using(var components=P.Annotations.CreateComponentData(d)) {
                        var list=components.GetTextComponents();
                        try {foreach(var row in list) text.AddRange(row.GetText());} finally {foreach(var row in list) row.Dispose();}
                    }
                    if(!text.Contains("M6")) throw new Fault("DIMENSION_MISMATCH","Missing M6 callout","Check thread feature and sheet standard");
                    return new {dimension=DimensionInfo(d),text,thread=info};
                } finally {b.Destroy();}
            }
            if(op=="add_hole_callout") {
                if(P.Dimensions.ToArray().Any(d=>OnDrawing(d.Tag,sheet) && Same(DimensionRef(d),id))) throw new Fault("REF_EXISTS",id);
                var pos=OnSheet(a,"position",sheet).Concat(new[]{0d}).ToArray();
                var obj=p.association;var text=new UFDrf.Text();Tag tag;
                U.Drf.CreateHoleDim(ref obj,ref text,pos,out tag);
                var dim=(Dimension)NXObjectManager.Get(tag);CheckNominal(dim,a);
                dim.SetUserAttribute("AI_DIM_REF",-1,id,Update.Option.Now);Stamp(dim);CheckLayout(sheet);
                return DimensionInfo(dim);
            }
            if(SheetSymbols(sheet).Any(s=>Same(Attr(s,"AI_SYMBOL_REF"),id))) throw new Fault("REF_EXISTS",id);
            Annotation symbol;
            if(op=="add_symmetry_centerline") {
                var q=SelectPoint(pts,a,"second");
                if(!q.circleInView || !q.fullCircle || p.xy.Zip(q.xy,(x,y)=>Math.Abs(x-y)).Max()<.001) throw Invalid("distinct circle centers");
                var b=P.Annotations.Centerlines.CreateSymmetricalCenterlineBuilder(null);
                try {
                    b.Type=SymmetricalCenterlineBuilder.Types.StartAndEnd;
                    b.Start.SetValue(edge,view,new Point3d(p.point[0],p.point[1],p.point[2]));
                    b.End.SetValue((Edge)NXObjectManager.Get(q.association.object_tag),view,new Point3d(q.point[0],q.point[1],q.point[2]));
                    symbol=(SymmetricalCenterline)b.Commit();
                    if(symbol.NumberOfAssociativities<2) throw Invalid("two centerline links");
                } finally {b.Destroy();}
            } else if(op=="add_center_mark") {
                var b=P.Annotations.Centerlines.CreateCenterMarkBuilder(null);
                try {
                    b.Locations.Add(edge,view,new Point3d(p.point[0],p.point[1],p.point[2]));
                    if(!b.Validate()) throw Invalid("center mark selection");
                    symbol=(Annotation)b.Commit();
                } finally {b.Destroy();}
            } else {
                var q=SelectPoint(pts,a,"second");
                if(!ProjectedLine(p) || !ProjectedLine(q) || p.association.object_tag==q.association.object_tag) throw Invalid("two projected lines");
                if(Math.Abs(Cross(p.xy,p.other_xy,q.other_xy)-Cross(p.xy,p.other_xy,q.xy))>1e-5 || Math.Abs(Cross(p.xy,p.other_xy,q.xy))<1e-5)
                    throw Invalid("two distinct parallel projected lines");
                var b=P.Annotations.Centerlines.CreateCenterline2dBuilder(null);
                try {
                    b.Type=Centerline2dBuilder.Types.FromCurves;
                    b.Side1.SetValue(edge,view,new Point3d(p.point[0],p.point[1],p.point[2]));
                    b.Side2.SetValue((Edge)NXObjectManager.Get(q.association.object_tag),view,new Point3d(q.point[0],q.point[1],q.point[2]));
                    if(!b.Validate()) throw Invalid("centerline selection");
                    symbol=(Annotation)b.Commit();
                } finally {b.Destroy();}
            }
            if(symbol==null || symbol.NumberOfAssociativities<1 || !OnDrawing(symbol.Tag,sheet)) throw Invalid("associative center annotation");
            symbol.SetUserAttribute("AI_SYMBOL_REF",-1,id,Update.Option.Now);Stamp(symbol);
            return SymbolInfo(symbol);
        }
        static object AddBalloons(JObject a) {
            Fields(a,"work sheet view table ref edge position expected_checkpoint");var sheet=ActiveSheet(a);var view=ViewByRef(sheet,Name(a,"view"));
            var id=Name(a,"table");var table=P.Annotations.PartsLists.ToArray().SingleOrDefault(t=>Same(Attr(t,"AI_TABLE_REF"),id));
            if(table==null) throw Stale();Tag section;U.Tabnot.AskNthSection(table.Tag,0,out section);
            if(!OnDrawing(section,sheet)) throw Stale();
            var pos=OnSheet(a,"position",sheet);var name=Name(a,"ref");string method;
            var entity=Resolve(Text(a,"edge",140),Generation(),out method);var edge=entity.native as Edge;
            if(entity.kind!="occurrence_edge" || edge==null || edge.OwningComponent==null) throw Invalid("component edge");
            if(SheetSymbols(sheet).Any(s=>Same(Attr(s,"AI_SYMBOL_REF"),name))) throw new Fault("REF_EXISTS",name);
            int count;Tag[] members;U.Plist.AskObjects(table.Tag,out count,out members);
            if(!members.Contains(edge.OwningComponent.Tag)) throw Stale();
            var ends=EndPoints(edge);var pt=entity.world_point;
            if(ends.Length!=2 || Gap3(MapPoint(view,ends[0]),MapPoint(view,ends[1]))<.01) throw Invalid("projected instance edge");
            var bounds=new[]{pos[0]-5,pos[1]-5,pos[0]+5,pos[1]+5};
            if(LayoutFor(sheet).Conflict(bounds)!=null || sheet.GetDraftingViews().Any(v=>Intersects(bounds,ViewBounds(v)))) throw LayoutFault("Balloon overlaps frame, table or view");
            var b=P.Annotations.IdSymbols.CreateIdSymbolBuilder(null);IdSymbol symbol;
            try {
                b.BalloonType=BalloonTypes.Circle;b.UpperText="$~C";b.Size=10;
                b.Origin.Plane.PlaneMethod=PlaneBuilder.PlaneMethodType.XyPlane;
                b.Origin.SetInferRelativeToGeometry(false);b.Origin.Anchor=OriginBuilder.AlignmentPosition.MidCenter;
                b.Origin.Origin.SetValue(null,null,new Point3d(pos[0],pos[1],0));
                var l=P.Annotations.CreateLeaderData();l.Arrowhead=LeaderData.ArrowheadType.FilledArrow;
                l.TerminatorType=LeaderData.LeaderType.Plain;l.StubSize=0;
                l.StubSide=MapPoint(view,pt)[0]>pos[0]?LeaderSide.Right:LeaderSide.Left;
                b.Leader.Leaders.Append(l);l.Leader.SetValue(edge,view,new Point3d(pt[0],pt[1],pt[2]));
                symbol=(IdSymbol)b.Commit();
            } finally {b.Destroy();}
            symbol.SetUserAttribute("AI_PARTS_LIST",-1,id,Update.Option.Now);Stamp(symbol);
            symbol.SetUserAttribute("AI_SYMBOL_REF",-1,name,Update.Option.Now);
            table.Update();
            if(symbol.NumberOfAssociativities!=1 || !OnDrawing(symbol.Tag,sheet)) throw Invalid("associated balloon");
            using(var assoc=symbol.GetAssociativity(1)) {
                if(assoc.ObjectView==null || assoc.ObjectView.Tag!=view.Tag || !ModelEdges(assoc.FirstObject).Any(e=>e.Tag==edge.Tag)) throw Invalid("balloon instance link");
            }
            return SymbolInfo(symbol);
        }
        static object PartsListInfo(PartsList table) {
            Tag section;U.Tabnot.AskNthSection(table.Tag,0,out section);
            var layout=TableGeometry(table.Tag,section,false);var cells=new List<string[]>();
            for(int i=0;i<layout.rows;i++) {
                Tag row;U.Tabnot.AskNthRow(table.Tag,i,out row);var values=new string[layout.columns];
                for(int j=0;j<layout.columns;j++) {
                    Tag col,cell;U.Tabnot.AskNthColumn(table.Tag,j,out col);U.Tabnot.AskCellAtRowCol(row,col,out cell);
                    values[j]=Evaluated(cell);
                }
                cells.Add(values);
            }
            int count;Tag[] members;U.Plist.AskObjects(table.Tag,out count,out members);
            return new {@ref=Attr(table,"AI_TABLE_REF"),type=table.GetType().Name,layout.rows,layout.columns,layout.bounds,cells,count,
                created_by_request=Attr(table,"AI_REQUEST")};
        }
        static object MakePartsList(JObject a) {
            Fields(a,"work sheet ref position expected_checkpoint");var sheet=ActiveSheet(a);var id=Name(a,"ref");var xy=OnSheet(a,"position",sheet);
            if(Children().Length==0 || Children().Any(c=>c.GetChildren().Length!=0 || c.IsSuppressed)) throw Invalid("active first-level components");
            if(P.Annotations.PartsLists.ToArray().Length!=0) throw new Fault("REF_EXISTS",id);
            var before=LayoutFor(sheet);var b=P.Annotations.PartsLists.CreatePartsListBuilder(null);
            try {
                b.Origin.Plane.PlaneMethod=PlaneBuilder.PlaneMethodType.XyPlane;
                b.Origin.SetInferRelativeToGeometry(false);
                b.Origin.Origin.SetValue(null,null,new Point3d(xy[0],xy[1],0));
                b.Settings.PartsListBuilder.Symbol=PartsListBuilder.PartsListSymbolType.Circle;
                b.Settings.PartsListBuilder.MainSymbolText=PartsListBuilder.PartsListMainSymbolText.Callout;
                b.Balloons.ShowBalloons=false;b.Commit();
            } finally {b.Destroy();}
            var table=P.Annotations.PartsLists.ToArray().Single();table.SetUserAttribute("AI_TABLE_REF",-1,id,Update.Option.Now);Stamp(table);table.Update();
            var info=JObject.FromObject(PartsListInfo(table));var bounds=info["bounds"].Values<double>().ToArray();
            if((int)info["rows"]<1 || (int)info["count"]!=Children().Length) throw Invalid("parts list member count");
            if(before.Conflict(bounds)!=null || sheet.GetDraftingViews().Any(v=>Intersects(bounds,ViewBounds(v)))) throw LayoutFault("Parts list overlaps a view, frame or table");
            return info;
        }
        static object HoleTableInfo(HoleTable table) {
            Tag section;U.Tabnot.AskNthSection(table.Tag,0,out section);
            var layout=TableGeometry(table.Tag,section,false);
            var reader=P.Annotations.HoleTables.CreateHoleTableBuilder(table);
            try {
                var zero=reader.OrdinateOrigin.Value as Dimension;
                var selected=reader.SelectedObjects.GetArray();
                return new {@ref=Attr(table,"AI_TABLE_REF"),type=table.GetType().Name,origin=zero==null?null:DimensionRef(zero),
                    associated=zero!=null && zero.NumberOfAssociativities>0 && selected.Length>0,selected=selected.Length,
                    layout.rows,layout.columns,layout.bounds,created_by_request=Attr(table,"AI_REQUEST")};
            } finally {reader.Destroy();}
        }
        static object MakeHoleTable(JObject a) {
            Fields(a,"work sheet view ref origin circles position expected_checkpoint");
            var sheet=ActiveSheet(a);var view=ViewByRef(sheet,Name(a,"view"));var id=Name(a,"ref");
            var points=DimensionPoints(view).ToArray();var zero=SelectPoint(points,a,"origin");
            var keys=a["circles"] as JArray;var xy=OnSheet(a,"position",sheet);
            if(!ProjectedLine(zero) || keys==null || keys.Count<1 || keys.Count>64 || keys.Any(k=>k.Type!=JTokenType.String)) throw Invalid("origin or circles");
            var circles=keys.Select(k=>SelectPoint(points,new JObject{{"key",k}},"key")).ToArray();
            if(circles.Any(c=>!c.fullCircle || !c.circleInView) || circles.Select(c=>Digest(c.xy)).Distinct().Count()!=keys.Count) throw Invalid("distinct projected circles");
            if(P.Annotations.HoleTables.ToArray().Any(t=>Same(Attr(t,"AI_TABLE_REF"),id)) || P.Dimensions.ToArray().Any(d=>Same(DimensionRef(d),id))) throw new Fault("REF_EXISTS",id);
            var before=LayoutFor(sheet);var assoc=zero.association;Tag tag;
            U.Drf.CreateOrdorigin(ref assoc,1,1,1,"O",out tag);
            var origin=(OrdinateOriginDimension)NXObjectManager.Get(tag);
            origin.SetUserAttribute("AI_DIM_REF",-1,id,Update.Option.Now);Stamp(origin);
            var b=P.Annotations.HoleTables.CreateHoleTableBuilder(null);HoleTable table;
            try {
                b.Origin.Plane.PlaneMethod=PlaneBuilder.PlaneMethodType.XyPlane;
                b.Origin.SetInferRelativeToGeometry(false);
                b.Origin.Origin.SetValue(null,null,new Point3d(xy[0],xy[1],0));
                b.Style.LetteringStyle.GeneralTextFont=P.Fonts.AddFont("chinesef_fs",FontCollection.Type.Nx);
                b.OrdinateOrigin.Value=origin;
                foreach(var c in circles) b.SelectedObjects.Add((Edge)NXObjectManager.Get(c.association.object_tag),view,new Point3d(c.point[0],c.point[1],c.point[2]));
                if(!b.Validate()) throw Invalid("hole table association");
                table=(HoleTable)b.Commit();
            } finally {b.Destroy();}
            table.SetUserAttribute("AI_TABLE_REF",-1,id,Update.Option.Now);Stamp(table);table.Update();
            var info=JObject.FromObject(HoleTableInfo(table));var bounds=info["bounds"].Values<double>().ToArray();
            if(!(bool)info["associated"] || (int)info["selected"]!=keys.Count) throw Invalid("missing hole table links");
            if(before.Conflict(bounds)!=null || sheet.GetDraftingViews().Any(v=>Intersects(bounds,ViewBounds(v)))) throw LayoutFault("Hole table overlaps a view, frame or table");
            return info;
        }
        sealed class LeaderSegment {
            public string owner,type;
            public double[] start,end;
            internal Tag tag;
            internal double length;
            internal double[] At(double f) {
                return new[]{start[0]+f*(end[0]-start[0]),start[1]+f*(end[1]-start[1])};
            }
            internal double Project(double[] p) {
                return ((p[0]-start[0])*(end[0]-start[0])+(p[1]-start[1])*(end[1]-start[1]))/(length*length);
            }
        }
        sealed class LeaderReport {
            public readonly List<LeaderSegment> segments=new List<LeaderSegment>();
            public readonly List<object> crossings=new List<object>(),contacts=new List<object>(),overlaps=new List<object>();
            public readonly List<string> omitted=new List<string>();
            public readonly double tolerance_mm=1e-6;
            public bool truncated;
            internal readonly List<Tuple<Tag,Tag>> pairs=new List<Tuple<Tag,Tag>>();
        }
        static LeaderReport CheckLeaders(Annotation[] annotations,List<string> issues) {
            var report=new LeaderReport();var segments=report.segments;var omitted=report.omitted;
            double eps=report.tolerance_mm;
            foreach(var ann in annotations) {
                var key=AnnotationKey(ann);
                try {
                    using(var data=P.Annotations.CreateComponentData(ann)) {
                        var lines=data.GetLineComponents();
                        try {
                            foreach(var line in lines) {
                                var type=line.Type;
                                if(type!=LineComponent.LineType.Leader && type!=LineComponent.LineType.NarrowLeader &&
                                   type!=LineComponent.LineType.Stub && type!=LineComponent.LineType.Jog) continue;
                                if(segments.Count>=1024) {omitted.Add(key);break;}
                                var a=line.StartPoint;var b=line.EndPoint;
                                double length=Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
                                if(double.IsNaN(length) || double.IsInfinity(length)) {omitted.Add(key);break;}
                                if(length<=eps) continue;
                                segments.Add(new LeaderSegment{tag=ann.Tag,owner=key,type=type.ToString(),length=length,start=new[]{a.X,a.Y},end=new[]{b.X,b.Y}});
                            }
                        } finally {foreach(var line in lines) line.Dispose();}
                    }
                } catch(NXException) {omitted.Add(key);}
            }
            report.truncated=omitted.Count!=0;
            LeaderConflicts(report,issues);
            if(report.truncated) issues.Add("leader review incomplete");
            return report;
        }
        static void LeaderConflicts(LeaderReport report,List<string> issues,int first=0) {
            var segments=report.segments;double eps=report.tolerance_mm;
            var crossings=report.crossings;var contacts=report.contacts;var overlaps=report.overlaps;
            for(int i=first;i<segments.Count;i++) for(int j=0;j<i;j++) {
                var s=segments[i];var t=segments[j];if(s.tag==t.tag) continue;
                var a=Cross(s.start,s.end,t.start);var b=Cross(s.start,s.end,t.end);
                var c=Cross(t.start,t.end,s.start);var d=Cross(t.start,t.end,s.end);
                if(report.pairs.Count>=256) {report.truncated=true;return;}
                double u=eps/s.length,v=eps/t.length;
                if(Math.Max(Math.Abs(a),Math.Abs(b))<=s.length*eps && Math.Max(Math.Abs(c),Math.Abs(d))<=t.length*eps) {
                    double p=s.Project(t.start),q=s.Project(t.end);
                    double lo=Math.Max(0,Math.Min(p,q)),hi=Math.Min(1,Math.Max(p,q));
                    if(hi<lo-u) continue;
                    report.pairs.Add(Tuple.Create(s.tag,t.tag));
                    if(hi-lo>u) {
                        overlaps.Add(new {first=s.owner,second=t.owner,start_mm=s.At(lo),end_mm=s.At(hi),length_mm=(hi-lo)*s.length});
                        issues.Add(s.owner+" leader overlaps "+t.owner);
                        continue;
                    }
                    contacts.Add(new {first=s.owner,second=t.owner,xy_mm=s.At((lo+hi)/2),kind="endpoint"});
                } else {
                    if(a==b || c==d) continue;
                    double p=c/(c-d),q=a/(a-b);
                    if(p< -u || p>1+u || q< -v || q>1+v) continue;
                    report.pairs.Add(Tuple.Create(s.tag,t.tag));
                    bool firstEnd=p<=u || p>=1-u,secondEnd=q<=v || q>=1-v;
                    if(!firstEnd && !secondEnd) {
                        crossings.Add(new {first=s.owner,second=t.owner,xy_mm=s.At(p)});
                        issues.Add(s.owner+" leader crosses "+t.owner);
                        continue;
                    }
                    contacts.Add(new {first=s.owner,second=t.owner,xy_mm=s.At(p),kind=firstEnd && secondEnd?"endpoint":"tee"});
                }
                issues.Add(s.owner+" leader touches "+t.owner);
            }
        }
        static double DraftScale(DraftingView view) {
            Tag parent;double scale;U.Draw.AskViewScale(view.Tag,out parent,out scale);return scale;
        }
        static object CheckTitleScale(TitleField[] fields,DraftingView[] views,List<string> issues) {
            var bases=views.OfType<BaseView>().Select(v=>new {@ref=Attr(v,"AI_REF")??v.Name,scale=DraftScale(v)}).ToArray();
            var texts=fields.Where(f=>Same(f.label,"SCALE") || f.label=="比例").Select(f=>f.text).ToArray();
            // The metric A3 template uses a locked native Label19 containing the
            // caption and scale together. Never edit locked cells or infer from notes.
            var caption=new Regex(@"^\s*(?:SCALE|比例)\s*[:：]?\s*([0-9]+(?:\.[0-9]+)?\s*[:：]\s*[0-9]+(?:\.[0-9]+)?)\s*$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            var embedded=fields.Where(f=>f.kind=="native" && f.locked && !Same(f.label,"SCALE") && f.label!="比例")
                .Select(f=>caption.Match(f.text??"")).Where(m=>m.Success).Select(m=>m.Groups[1].Value);
            texts=texts.Concat(embedded).ToArray();
            string state="missing";double? ratio=null;
            if(texts.Length>0) {
                var parts=(texts[0]??"").Replace('：',':').Split(':');double left,right;
                if(texts.Length!=1 || parts.Length!=2 ||
                    !double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out left) ||
                    !double.TryParse(parts[1],NumberStyles.Float,CultureInfo.InvariantCulture,out right) ||
                    !(left>0 && right>0 && left/right>0) || double.IsInfinity(left) || double.IsInfinity(left/right)) {
                    state="unverified";issues.Add("unverified title scale");
                } else {
                    ratio=left/right;
                    if(bases.Length==0 || bases.Any(b=>Math.Abs(b.scale-bases[0].scale)>1e-6)) {
                        state="unverified";issues.Add("no unique base view scale");
                    } else if(Math.Abs(bases[0].scale-ratio.Value)>1e-6) {
                        state="mismatch";issues.Add(Same(bases[0].@ref,"front")?"title scale differs from front view":"title scale differs from base view");
                    } else state="matched";
                }
            }
            return new {state,texts,ratio,base_views=bases};
        }
        static List<object> CheckCriticalDimensions(JObject a,Dimension[] dims,List<string> issues) {
            var checks=new List<object>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if(a["required_dimensions"]==null) return checks;
            var items=a["required_dimensions"] as JArray;
            if(items==null || items.Count>64) throw Invalid("required_dimensions");
            foreach(var item in items) {
                var req=item as JObject;if(req==null) throw Invalid("dimension requirement");
                Fields(req,"ref unit expected max_error");var id=Name(req,"ref");var unit=Text(req,"unit");
                if(!seen.Add(id) || (unit!="mm" && unit!="deg")) throw Invalid("unique required dimension refs and units");
                double expected=Number(req["expected"],"expected",.001,unit=="mm"?100000:360);
                double tolerance=Number(req["max_error"],"max_error",0,100000);
                var matches=dims.Where(d=>Same(DimensionRef(d),id)).ToArray();
                var dim=matches.Length==1?matches[0]:null;
                string actualUnit=dim==null?null:dim is BaseAngularDimension?"deg":"mm";
                string status=matches.Length==0?"missing":dim==null?"ambiguous":dim.NumberOfAssociativities<1?"unassociated":
                    actualUnit!=unit?"unit_mismatch":Math.Abs(dim.ComputedSize-expected)<=tolerance?"matched":"value_mismatch";
                if(status!="matched") issues.Add("required dimension "+id+" "+status);
                checks.Add(new {object_ref=id,status,measured=dim==null?null:DimensionInfo(dim),threshold=new {expected,unit,max_error=tolerance},
                    threshold_source="required_dimensions",severity=status=="matched"?"info":"review",reason=status,
                    suggestion=status=="matched"?null:"Check the sheet, dimension reference, nominal value and model association",
                    evidence=new {matches=matches.Length,source="NX Dimension.ComputedSize"},confidence=1.0});
            }
            return checks;
        }
        static object CheckDrawing(JObject a) {
            Fields(a,"work sheet required_fields required_dimensions");var sheet=ActiveSheet(a);var layout=LayoutFor(sheet,false);
            var required=a["required_fields"] as JArray;
            if(required==null || required.Count>32 || required.Any(r=>r.Type!=JTokenType.String || string.IsNullOrWhiteSpace((string)r) || ((string)r).Length>64)) throw Invalid("required_fields");
            var fields=DiscoverFields(SheetBlocks(sheet),layout.tables,true);var issues=layout.issues;
            foreach(string label in required.Values<string>()) if(!fields.Any(f=>f.label==label && !string.IsNullOrWhiteSpace(f.text))) issues.Add("missing title field "+label);
            var views=sheet.GetDraftingViews();
            if(views.Length==0) issues.Add("no views");
            var scaleCheck=CheckTitleScale(fields.ToArray(),views,issues);
            var dims=P.Dimensions.ToArray().Where(d=>OnDrawing(d.Tag,sheet)).ToArray();
            var dimensionChecks=CheckCriticalDimensions(a,dims,issues);
            if(dims.Length==0) issues.Add("no dimensions");
            var boxes=new Dictionary<string,double[]>();
            var regions=new Dictionary<string,TextRegion>();
            var components=new Dictionary<string,TextMetric[]>();
            var symbolBoxes=new Dictionary<string,double[]>();
            var overlaps=new List<object>();
            Note[] excluded;
            var labels=dims.Cast<Annotation>().Concat(SheetNotes(sheet,out excluded)).ToArray();
            foreach(var label in labels) {
                var key=AnnotationKey(label);
                if(label is Dimension && label.NumberOfAssociativities<1) issues.Add(key+" missing association");
                var metrics=TextMetrics(label);var region=TextExtent(metrics);
                if(region==null) {issues.Add(key+" NX text metrics unavailable");continue;}
                var bounds=region.bounds_mm;
                var conflict=layout.Conflict(bounds);if(conflict!=null) issues.Add(key+" "+conflict);
                if(regions.ContainsKey(key)) {issues.Add(key+" ambiguous text reference");continue;}
                foreach(var pair in regions) {
                    if(overlaps.Count>=256) break;
                    if(!Intersects(bounds,pair.Value.bounds_mm) ||
                        !metrics.Any(m=>components[pair.Key].Any(n=>m.region.Overlaps(n.region)))) continue;
                    issues.Add(key+" text overlap "+pair.Key);
                    overlaps.Add(new {first=key,second=pair.Key,method="oriented_rectangles",tolerance_mm=.01});
                }
                boxes[key]=bounds;regions[key]=region;components[key]=metrics;
            }
            if(overlaps.Count==256) issues.Add("text overlap review incomplete");
            var symbols=SheetSymbols(sheet).ToArray();
            foreach(var symbol in symbols) {
                var id=SymbolKey(symbol);
                if(symbol.NumberOfAssociativities<1) issues.Add(id+" missing association");
                double[] bounds;
                try {bounds=NativeSymbolBounds(symbol);} catch(NXException) {bounds=null;}
                if(bounds==null) {issues.Add(id+" symbol bounds unverified");continue;}
                if(symbolBoxes.ContainsKey(id)) issues.Add(id+" ambiguous symbol");
                else symbolBoxes.Add(id,bounds);
                var clash=layout.Conflict(bounds);if(clash!=null) issues.Add(id+" "+clash);
            }
            var datumChecks=CheckFrameLinks(symbols,issues);
            var leaders=CheckLeaders(labels.Concat(excluded).Concat(symbols.Where(s=>!(s is Centerline))).ToArray(),issues);
            var findings=issues.Select(reason=>new {object_ref=sheet.Name,reason,measured=new {views=views.Length,dimensions=dims.Length},
                threshold="no reported violations",threshold_source="sheet layout, NX associativity and requested title fields",
                severity="review",suggestion="Inspect affected sheet objects before exporting",evidence=reason,
                confidence=reason.Contains("possible")?0.5:0.9}).ToArray();
            return new {sheet=sheet.Name,issues=issues,findings= findings,view_count=views.Length,dimension_count=dims.Length,text_bounds=boxes,
                text_regions=regions,text_components=components,text_overlaps=overlaps,excluded_template_notes=excluded.Length,symbol_bounds=symbolBoxes,datum_checks=datumChecks,
                title_scale=scaleCheck,dimension_checks=dimensionChecks,leaders,manual_review=new[]{"curved leaders, intended shared endpoints and unsupported annotations","missing design requirements","datum semantics beyond same-sheet links"}};
        }
    }
}
