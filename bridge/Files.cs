using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NXOpen;

namespace NxCad {
    internal static partial class Cad {
        static string FilePath(JObject args,string key,string extension,bool input=false) {
            return Paths.Check(Entry.Output,Text(args,key,100),extension,input);
        }
        static bool Same(string a,string b) {return string.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        static object Load(string op,JObject a) {
            bool open=op=="open_part";
            string path=FilePath(a,"filename",".prt",open);
            if(S.Parts.ToArray().Any(p=>Same(p.FullPath,path))) throw new Fault("ALREADY_OPEN",path,"Use set_work");
            Changed();
            if(open) Open(path); else S.Parts.NewDisplay(path,Part.Units.Millimeters);
            return Status();
        }
        static void Open(string path) {
            PartLoadStatus status;
            var part=S.Parts.OpenDisplay(path,out status);
            using(status) {
                if(part==null || status.NumberUnloadedParts>0) throw new Fault("LOAD_FAILED","Failed to load all parts","Inspect list_parts");
            }
        }
        static string Settings(string dir,string file) {
            return Path.Combine(Environment.GetEnvironmentVariable("UGII_BASE_DIR"),dir,file);
        }
        // Several NX translators use the output stem for their own .log file.
        static string TranslatorTarget(string path) {
            string log=Path.ChangeExtension(path,".log");
            if(File.Exists(log)) {
                var ext=Path.GetExtension(path);
                path=Paths.Check(Entry.Output,"nx_"+Guid.NewGuid().ToString("N")+ext,ext);
            }
            Paths.Check(Entry.Output,Path.ChangeExtension(Path.GetFileName(path),".log"),".log");
            return path;
        }
        static void RequireSaved() {
            if(P.IsModified || !File.Exists(P.FullPath)) throw new Fault("SAVE_FIRST","Translator requires a saved, unchanged work part","Call save_as with a new filename");
            var path=FilePath(new JObject{{"file",Path.GetFileName(P.FullPath)}},"file",".prt",true);
            if(!Same(path,P.FullPath)) throw Paths.UnsafePath();
        }
        static object FileOp(string op,JObject a) {
            string path,translated=null;
            switch(op) {
                case "save_as":
                    path=FilePath(a,"filename",".prt");
                    Changed();
                    using(var st=P.SaveAs(path)) {
                        if(st.NumberUnsavedParts>0 || st.NumberUnsavedObjects>0) throw new Fault("SAVE_FAILED","Part save incomplete","Inspect disk and NX messages");
                    }
                    break;
                case "reopen_part":
                    RequireSaved();
                    path=FilePath(a,"filename",".prt",true);
                    if(!Same(path,P.FullPath)) throw new Fault("WORK_CHANGED","Only current saved part can be reopened");
                    Changed();
                    P.Close(BasePart.CloseWholeTree.False,BasePart.CloseModified.DontCloseModified,null);
                    Open(path);
                    return Status();
                case "screenshot":
                    path=FilePath(a,"filename",".png");
                    if(S.IsBatch) throw new Fault("CAPABILITY_UNAVAILABLE","Batch NX has no graphics surface","Use a graphical NX 1926 session for screenshots");
                    string view=Text(a,"view");
                    if(view=="iso") P.ModelingViews.WorkView.Orient(View.Canned.Isometric,View.ScaleAdjustment.Fit);
                    else if(view=="top") P.ModelingViews.WorkView.Orient(View.Canned.Top,View.ScaleAdjustment.Fit);
                    else if(view!="current") throw Invalid("view");
                    var image=UI.GetUI().CreateImageExportBuilder();
                    try {
                        image.RegionMode=false;image.FileFormat=NXOpen.Gateway.ImageExportBuilder.FileFormats.Png;
                        image.BackgroundOption=NXOpen.Gateway.ImageExportBuilder.BackgroundOptions.CustomColor;
                        image.SetCustomBackgroundColor(new[]{1d,1d,1d}); image.FileName=path;
                        image.Commit();
                    } finally {image.Destroy();}
                    break;
                case "export_pdf":
                    path=FilePath(a,"filename",".pdf");
                    Pdf(a,path);
                    break;
                case "export_multi_sheet_pdf":
                    Fields(a,"work filename sheets");
                    path=FilePath(a,"filename",".pdf");
                    var names=a["sheets"] as JArray;
                    if(names==null || names.Count<2 || names.Count>32 || names.Any(n=>n.Type!=JTokenType.String) || names.Values<string>().Distinct().Count()!=names.Count) throw Invalid("sheets");
                    var pages=names.Select(n=>ExistingSheet(new JObject{{"sheet",n}})).ToArray();
                    foreach(var page in pages) CheckLayout(page);
                    PrintSheets(pages,path);
                    break;
                case "export_step":
                    RequireSaved();
                    path=FilePath(a,"filename",".stp");
                    var step=S.DexManager.CreateStepCreator();
                    try {
                        step.SettingsFile=Settings("STEP214UG","ugstep214.def");
                        step.ExportAs=StepCreator.ExportAsOption.Ap214;
                        step.ExportFrom=StepCreator.ExportFromOption.ExistingPart;
                        if(Features().Any(f=>Attr(f,"AI_SPLINE")!=null)) step.BsplineTol=0.0001;
                        step.InputFile=P.FullPath;step.OutputFile=translated=TranslatorTarget(path);
                        step.ObjectTypes.Solids=true;step.ProcessHoldFlag=true;
                        step.Commit();
                    } finally {step.Destroy();}
                    break;
                case "import_step":
                    var source=FilePath(a,"source",".stp",true);
                    path=FilePath(a,"filename",".prt");
                    var reader=S.DexManager.CreateStep214Importer();
                    try {
                        reader.SettingsFile=Settings("STEP214UG","step214ug.def");
                        reader.ImportTo=Step214Importer.ImportToOption.NewPart;
                        reader.InputFile=source;reader.OutputFile=path;
                        reader.ObjectTypes.Solids=true;reader.ProcessHoldFlag=true;
                        reader.FileOpenFlag=false;
                        reader.Commit();
                    } finally {reader.Destroy();}
                    break;
                case "export_stl":
                    path=FilePath(a,"filename",".stl");
                    var stl=S.DexManager.CreateStlCreator();
                    try {
                        stl.OutputType=STLCreator.OutputTypeEnum.Binary;
                        stl.AutoNormalGen=true; stl.ChordalTol=0.05;stl.AdjacencyTol=0.01;
                        stl.ErrorMessageDisplay=false;
                        stl.OutputFile=path;
                        stl.ExportSelectionBlock.Add(Solids(new JObject()));
                        stl.Commit();
                    } finally {stl.Destroy();}
                    break;
                case "export_iges":
                    RequireSaved();
                    path=FilePath(a,"filename",".igs");
                    var iges=S.DexManager.CreateIgesCreator();
                    try {
                        iges.SettingsFile=Settings("IGES","igesexport.def");
                        iges.ExportFrom=IgesCreator.ExportFromOption.ExistingPart;
                        iges.InputFile=P.FullPath;iges.OutputFile=translated=TranslatorTarget(path);
                        iges.ObjectTypes.Solids=true;iges.ProcessHoldFlag=true;
                        iges.Commit();
                    } finally {iges.Destroy();}
                    break;
                case "export_drawing_dxf":case "export_dxf":
                    RequireSaved();
                    bool drawing=op=="export_drawing_dxf";
                    if(drawing) {Fields(a,"work filename sheet");ExistingSheet(a);}
                    path=FilePath(a,"filename",".dxf");
                    var dxf=S.DexManager.CreateDxfdwgCreator();
                    try {
                        dxf.SettingsFile=Settings("DXFDWG","dxfdwg.def");
                        dxf.ExportFrom=DxfdwgCreator.ExportFromOption.ExistingPart;
                        dxf.ExportData=drawing?DxfdwgCreator.ExportDataOption.Drawing:DxfdwgCreator.ExportDataOption.Modeling;
                        dxf.ExportAs=drawing?DxfdwgCreator.ExportAsOption.TwoD:DxfdwgCreator.ExportAsOption.ThreeD;
                        if(drawing) dxf.DrawingList=SheetName(a);
                        dxf.OutputFileType=DxfdwgCreator.OutputFileTypeOption.Dxf;
                        dxf.InputFile=P.FullPath;dxf.OutputFile=translated=TranslatorTarget(path);dxf.ProcessHoldFlag=true;
                        dxf.Commit();
                    } finally {dxf.Destroy();}
                    break;
                default: throw Invalid("file operation");
            }
            if(translated!=null && !Same(translated,path)) {
                var ext=Path.GetExtension(path);
                Paths.Check(Entry.Output,Path.GetFileName(translated),ext,true);
                if(new FileInfo(translated).Length==0) throw new Fault("OUTPUT_MISSING",translated,"Inspect translator logs");
                File.Move(translated,Paths.Check(Entry.Output,Path.GetFileName(path),ext));
            }
            var file=new FileInfo(path);
            if(!file.Exists || file.Length==0) throw new Fault("OUTPUT_MISSING",path,"Check NX translator logs and license. Inspect partial files");
            return new {path=path,bytes=file.Length,work=Work()};
        }
    }
}

