using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.UF;
using NXOpen.Utilities;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        static DrawingSheet Sheet(JObject a) {
            var name=SheetName(a);
            var sheet=P.DrawingSheets.ToArray().SingleOrDefault(s=>s.Name==name);
            if(sheet==null) throw new Fault("SHEET_NOT_FOUND",name,"Read list_sheets");
            if(P.DrawingSheets.CurrentDrawingSheet!=sheet) sheet.Open();
            return sheet;
        }
        static object SheetInfo(DrawingSheet sheet) {
            return new {name=sheet.Name,width=sheet.Length,height=sheet.Height,
                views=sheet.GetDraftingViews().Select(v=>new {name=v.Name,@ref=Attr(v,"AI_REF")}).ToArray()};
        }
        static HashSet<Tag> Tables() {
            var tables=new HashSet<Tag>();
            Tag tag=Tag.Null;
            while(true) {
                U.Obj.CycleObjsInPart(P.Tag,UFConstants.UF_tabular_note_type,ref tag);
                if(tag==Tag.Null) return tables;
                int type,sub;U.Obj.AskTypeAndSubtype(tag,out type,out sub);
                if(sub==UFConstants.UF_tabular_note_subtype) tables.Add(tag);
            }
        }
        // The PRC template embeds the source part's font index in its text markup.
        static void BindChineseFonts(HashSet<Tag> existing,bool builtin) {
            int font=P.Fonts.AddFont("chinesef_fs",FontCollection.Type.Nx);
            var tab=U.Tabnot;
            foreach(var table in Tables().Except(existing)) {
                int rows,cols;
                tab.AskNmRows(table,out rows);tab.AskNmColumns(table,out cols);
                if(rows*cols>2000) throw Invalid("template table size");
                for(int r=0;r<rows;r++) for(int c=0;c<cols;c++) {
                    Tag row,col,cell;
                    tab.AskNthRow(table,r,out row);tab.AskNthColumn(table,c,out col);
                    tab.AskCellAtRowCol(row,col,out cell);
                    string text;tab.AskCellText(cell,out text);
                    if(!string.IsNullOrEmpty(text) && text.Contains("<F2>")) {
                        text=text.Replace("<F2>","<F"+font+">");
                        if(builtin) text=text.Replace("西门子产品管理软件(上海)有限公司","<W@MCP_COMPANY>");
                        tab.SetCellText(cell,text);
                    }
                }
                tab.Update(table);
            }
        }
        static string TemplateFile(JObject a) {
            string path=FilePath(a,"template_file",".prt",true);
            if(S.Parts.ToArray().Any(p=>Same(p.FullPath,path)))
                throw new Fault("TEMPLATE_IN_USE","Template already loaded","Use a separate unloaded template copy");
            return path;
        }
        static object CreateSheet(JObject a) {
            string name=SheetName(a),kind=Text(a,"template");
            var existing=Tables();
            if(kind!="company" && (a["template_file"]!=null || (bool?)a["prc_font"]==true)) throw Invalid("company template options");
            var hidden=kind=="blank_a3"?null:HiddenLayers();
            if(P.DrawingSheets.ToArray().Any(s=>Same(s.Name,name))) throw new Fault("REF_EXISTS",name);
            DrawingSheet sheet;
            if(kind=="blank_a3") {
                sheet=P.DraftingDrawingSheets.InsertSheet(name,DrawingSheet.StandardSheetSize.A3,1,1,DrawingSheet.ProjectionAngleType.FirstAngle);
            } else {
                string path;
                switch(kind) {
                    case "gb_a3": case "gb_assembly_a3":
                        path=Settings(@"LOCALIZATION\prc\simpl_chinese\startup",kind=="gb_a3"?"A3-noviews-template.prt":"A3-noviews-asm-template.prt");
                        break;
                    case "company":
                        path=TemplateFile(a["template_file"]==null?new JObject{{"template_file","company.prt"}}:a);
                        break;
                    default: throw Invalid("template");
                }
                if(!File.Exists(path)) throw new Fault("TEMPLATE_MISSING",kind,"Check NX PRC localization");
                var b=P.DraftingDrawingSheets.CreateDraftingDrawingSheetBuilder(null);
                try {
                    b.Option=DrawingSheetBuilder.SheetOption.UseTemplate;
                    b.Units=DrawingSheetBuilder.SheetUnits.Metric;
                    b.MetricSheetTemplateLocation=path;b.Name=name;
                    sheet=(DrawingSheet)b.Commit();
                } finally {b.Destroy();}
            }
            sheet.Open();
            if(sheet.Name!=name) U.Draw.RenameDrawing(sheet.Tag,name);
            if(kind=="company" && sheet.GetDraftingViews().Length>0)
                throw new Fault("TEMPLATE_HAS_VIEWS","Template contains existing views","Supply a sheet template without model views");
            if(hidden!=null) ShowTemplateLayers(sheet,hidden);
            bool builtin=kind.StartsWith("gb_");
            if(builtin && Attr(P,"MCP_COMPANY")==null) P.SetUserAttribute("MCP_COMPANY",-1,"",Update.Option.Now);
            if(builtin || (bool?)a["prc_font"]==true) BindChineseFonts(existing,builtin);
            ConfigureLayout(sheet,a);
            Stamp(sheet);
            return SheetInfo(sheet);
        }
        static DraftingView ViewByRef(DrawingSheet sheet,string id) {
            var views=sheet.GetDraftingViews().Where(v=>Same(Attr(v,"AI_REF"),id)).ToArray();
            if(views.Length!=1) throw new Fault("VIEW_NOT_UNIQUE",id,"Check list_sheets for one matching view on the sheet");
            return views[0];
        }
        static double[] OnSheet(JObject a,string field,DrawingSheet sheet) {
            double[] xy=Vector(a[field],field,2);
            if(xy[0]<0 || xy[1]<0 || xy[0]>sheet.Length || xy[1]>sheet.Height) throw Invalid("position outside sheet");
            return xy;
        }
        static object MakeView(string op,JObject a) {
            var sheet=Sheet(a);
            string id=Name(a,"ref");
            if(sheet.GetDraftingViews().Any(v=>Same(Attr(v,"AI_REF"),id))) throw new Fault("REF_EXISTS",id);
            var zone=op=="fit_base_view"?FitZone(sheet,a):null;
            var pos=zone==null?OnSheet(a,"position",sheet):new[]{(zone[0]+zone[2])/2,(zone[1]+zone[3])/2};
            Tag tag;
            if(op=="add_base_view" || op=="fit_base_view") {
                string direction=Text(a,"direction");
                if(!new[]{"Front","Top","Right","Isometric"}.Contains(direction)) throw Invalid("direction");
                var model=P.ModelingViews.FindObject(direction);
                UFDraw.ViewInfo info;U.Draw.InitializeViewInfo(out info);
                info.view_scale=Number(a["scale"],"scale",0.01,20);
                info.model_name=P.FullPath;
                U.Draw.ImportView(sheet.Tag,model.Tag,pos,ref info,out tag);
            } else {
                var parent=ViewByRef(sheet,Name(a,"parent"));
                if(op=="add_projection_view") {
                    UFDraw.ProjDir dir;
                    switch(Text(a,"side")) {
                        case "above":dir=UFDraw.ProjDir.ProjectAbove;break;
                        case "below":dir=UFDraw.ProjDir.ProjectBelow;break;
                        case "left":dir=UFDraw.ProjDir.ProjectLeft;break;
                        case "right":dir=UFDraw.ProjDir.ProjectRight;break;
                        default:throw Invalid("side");
                    }
                    U.Draw.AddOrthographicView(sheet.Tag,parent.Tag,dir,pos,out tag);
                } else if(op=="add_detail_view") {
                    var lo=OnSheet(a,"lower",sheet);var hi=OnSheet(a,"upper",sheet);
                    if(lo[0]>=hi[0] || lo[1]>=hi[1]) throw Invalid("detail bounds");
                    U.Draw.AddDetailView(sheet.Tag,parent.Tag,lo,hi,Number(a["scale"],"scale",0.01,20),pos,out tag);
                } else {
                    var cut=new UFDrf.Object{object_view_tag=parent.Tag,object_assoc_type=UFDrf.AssocType.DwgPos,assoc_dwg_pos=OnSheet(a,"cut",sheet)};
                    string axis=Text(a,"axis");
                    if(axis!="vertical" && axis!="horizontal") throw Invalid("axis");
                    var step=axis=="vertical"?new[]{0d,1d,0d}:new[]{1d,0d,0d};
                    var arrow=axis=="vertical"?new[]{1d,0d,0d}:new[]{0d,-1d,0d};
                    U.Draw.CreateSimpleSxview(sheet.Tag,Number(a["scale"],"scale",0.01,20),step,arrow,parent.Tag,ref cut,pos,out tag);
                }
            }
            var view=(DraftingView)NXObjectManager.Get(tag);
            view.SetUserAttribute("AI_REF",-1,id,Update.Option.Now);
            Stamp(view);
            if(a["hidden_lines"]!=null) {
                if(a["hidden_lines"].Type!=JTokenType.Boolean) throw Invalid("hidden_lines");
                UFDraw.ViewPrfs prefs;U.Draw.AskViewDisplay(tag,out prefs);
                prefs.hidden_line=UFDraw.HiddenLine.HiddenLineRemovalOn;
                prefs.hidden_line_font=(bool)a["hidden_lines"]?UFConstants.UF_OBJ_FONT_DASHED:UFConstants.UF_OBJ_FONT_INVISIBLE;
                U.Draw.SetViewDisplay(tag,ref prefs);
            }
            if(zone!=null || a["hidden_lines"]!=null || Attr(sheet,"AI_TEMPLATE")=="company" || Attr(sheet,"AI_TITLE_TABLE")!=null)
                U.Draw.UpdateOneView(sheet.Tag,tag);
            if(zone!=null) CenterView(sheet,view,zone);
            CheckLayout(sheet);
            return new {@ref=id,name=view.Name,bounds=ViewBounds(view)};
        }
        class Candidate {
            public string key,entity_ref;
            public double[] point,xy;
            public string kind,edge_type;
            public double[] other,other_xy;
            public double? radius;
            public bool circleInView,fullCircle;
            internal UFDrf.Object association;
        }
        static string GeometryKey(string input) {
            using(var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(input)),0,10).Replace("-","");
        }
        static IEnumerable<Candidate> DimensionPoints(DraftingView view) {
            var gen=Generation();
            var scope=Work()+"|"+modelRevision+"|"+view.Tag+"|"+view.Name+"|";
            foreach(var body in DesignBodies(P).Where(b=>b.IsSolidBody)) {
                var parent=BodyEntity(body,gen);
                foreach(var edge in body.GetEdges()) {
                    var entity=EdgeEntity(edge,parent,gen,"edge");
                    double[][] ends={new double[3],new double[3]};
                    int count;
                    U.Modl.AskEdgeVerts(edge.Tag,ends[0],ends[1],out count);
                    bool arc=edge.SolidEdgeType==Edge.EdgeType.Circular;
                    UFEval.Arc data=new UFEval.Arc();
                    bool inView=false;
                    if(arc) {
                        IntPtr ev; U.Eval.Initialize2(edge.Tag,out ev);
                        try {
                            U.Eval.AskArc(ev,out data);
                            ends[0]=data.center;count=1;
                            var center=MapPoint(view,data.center);
                            Func<double[],double[]> map=axis=>MapPoint(view,axis.Zip(data.center,(a,b)=>a+b).ToArray())
                                .Zip(center,(a,b)=>a-b).ToArray();
                            var x=map(data.x_axis);var y=map(data.y_axis);
                            double xx=x[0]*x[0]+x[1]*x[1],yy=y[0]*y[0]+y[1]*y[1];
                            inView=xx>0 && Math.Abs(xx-yy)<1e-6*xx && Math.Abs(x[0]*y[0]+x[1]*y[1])<1e-6*xx;
                        }
                        finally {U.Eval.Free(ev);}
                    }
                    for(int i=0;i<count;i++) {
                        var xy=MapPoint(view,ends[i]);
                        var opposite=!arc && count==2?ends[1-i]:null;
                        var shape=arc?Dim(data.radius)+"|"+string.Join(",",data.limits.Concat(data.x_axis).Concat(data.y_axis).Select(Dim)):"";
                        var key=GeometryKey(scope+entity.topology_signature+"|"+shape+"|"+string.Join(",",xy.Concat(opposite==null?new double[0]:MapPoint(view,opposite)).Select(Dim))+"|"+i);
                        yield return new Candidate {key=key,entity_ref=entity.@ref,point=ends[i],xy=xy,kind=arc?"center":"end",
                            edge_type=edge.SolidEdgeType.ToString(),other=opposite,other_xy=opposite==null?null:MapPoint(view,opposite),
                            radius=arc?(double?)data.radius:null,circleInView=inView,
                            fullCircle=arc && Math.Abs(Math.Abs(data.limits[1]-data.limits[0])-2*Math.PI)<1e-6,
                            association=new UFDrf.Object {object_tag=edge.Tag,object_view_tag=view.Tag,
                            object_assoc_type=arc?UFDrf.AssocType.ArcCenter:UFDrf.AssocType.EndPoint,
                            object_assoc_modifier=arc?0:i+1,assoc_dwg_pos=new double[2]}};
                    }
                }
            }
        }
        static object DrawingEdit(string op,JObject a,Job job,Session.UndoMarkId mark) {
            switch(op) {
                case "rearrange_drawing_leaders":return RearrangeLeaders(a,job,mark);
                case "preview_drawing_plan":case "apply_drawing_plan":return PlanDrawing(a,true);
                case "add_balloon":return AddBalloons(a);
                case "create_parts_list":return MakePartsList(a);
                case "create_hole_table":return MakeHoleTable(a);
                case "add_symmetry_centerline":case "add_thread_callout":case "add_center_mark":case "add_centerline":case "add_hole_callout":return DrawingAssociation(op,a);
                case "add_chamfer_dimension":return ChamferDimensionEdit(a);
                case "add_note":
                    Fields(a,"work expected_checkpoint sheet position text angle_deg");
                    var page=Sheet(a);
                    var xy=OnSheet(a,"position",page);
                    double angle=a["angle_deg"]==null?0:Number(a["angle_deg"],"angle_deg",-360,360);
                    var content=Text(a,"text",80);
                    if(content.Contains("<") || content.Contains(">")) throw Invalid("plain text");
                    Tag note; U.Drf.CreateNote(1,new[]{content},new[]{xy[0],xy[1],0d},0,out note);
                    var label=(Note)NXObjectManager.Get(note);
                    string id="N"+Guid.NewGuid().ToString("N");
                    label.SetUserAttribute("AI_NOTE_REF",-1,id,Update.Option.Now);
                    if(angle!=0) using(var prefs=label.GetLetteringPreferences()) {
                        prefs.Angle=(angle+360)%360;label.SetLetteringPreferences(prefs);
                    }
                    var metrics=TextMetrics(label);var region=TextExtent(metrics);
                    if(region==null || metrics.Any(m=>Math.Cos(m.region.angle_rad-angle*Math.PI/180)<1-1e-10))
                        throw LayoutFault("NX note angle or font metrics unavailable");
                    if(GuardLayout(page)) {
                        var reason=LayoutFor(page).Conflict(region.bounds_mm);
                        if(reason!=null) throw LayoutFault(reason);
                    }
                    return new {@ref=id,text=content,position=xy,angle_deg=angle,text_region=region};
                case "create_sheet":return CreateSheet(a);
                case "insert_title_table":return InsertTitleTable(a);
                case "set_title_block":return FillTitle(a,true);
                case "fill_title_block":return FillTitle(a,false);
                case "add_dimension":return AddDimension(a);
                case "set_dimension_tolerance":return SetDimensionTolerance(a);
                case "add_weld_symbol":case "add_surface_finish":case "add_geometric_tolerance":case "add_datum_symbol":
                case "add_composite_geometric_tolerance":return AddSymbol(op,a);
                case "update_drawing":
                    var sheet=Sheet(a);
                    foreach(var v in sheet.GetDraftingViews()) U.Draw.UpdateOneView(sheet.Tag,v.Tag);
                    CheckLayout(sheet);
                    return SheetInfo(sheet);
                case "add_base_view":case "fit_base_view":case "add_projection_view":case "add_detail_view":
                case "add_section_view":return MakeView(op,a);
                default:throw Invalid("drawing operation");
            }
        }
        static void Pdf(JObject a,string path) {
            var sheet=Sheet(a);
            CheckLayout(sheet);
            PrintSheets(new NXObject[]{sheet},path);
        }
        static void PrintSheets(NXObject[] sheets,string path) {
            var b=P.PlotManager.CreatePrintPdfbuilder();
            try {
                b.SourceBuilder.SetSheets(sheets);b.Filename=path;
                b.Colors=PrintPDFBuilder.Color.BlackOnWhite;b.Commit();
            } finally {b.Destroy();}
        }
    }
}

