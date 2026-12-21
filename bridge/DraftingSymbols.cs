using System;
using System.Linq;
using System.Collections.Generic;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.Utilities;
using Newtonsoft.Json.Linq;
using Characteristic=NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic;
using Finish=NXOpen.Annotations.DraftingSurfaceFinishBuilder.FinishType;

namespace NxCad {
    internal static partial class Cad {
        static IEnumerable<Annotation> SheetSymbols(DrawingSheet sheet) {
            return P.Gdts.ToArray().Where(o=>o is DraftingDatum || o is DraftingFcf).Cast<Annotation>()
                .Concat(P.Annotations.IdSymbols.ToArray().Where(b=>Attr(b,"AI_PARTS_LIST")!=null))
                .Concat(P.Annotations.Welds.ToArray().OfType<LineWeld>())
                .Concat(P.Annotations.DraftingSurfaceFinishSymbols.ToArray()).Concat(P.Annotations.Centerlines.ToArray().Where(c=>c is CenterMark || c is Centerline2d || c is SymmetricalCenterline)).Where(o=>OnDrawing(o.Tag,sheet));
        }
        static string DatumLetter(DraftingDatum datum) {
            var b=P.Annotations.Datums.CreateDraftingDatumFeatureSymbolBuilder(datum);
            try {return b.Letter;} finally {b.Destroy();}
        }

        static Edge[] ModelEdges(NXObject target) {
            if(target is Edge) return new[]{(Edge)target};
            if(target is DraftingCurve) {
                using(var info=((DraftingCurve)target).GetDraftingCurveInfo())
                    return info.GetParents().OfType<Edge>().ToArray();
            }
            return new Edge[0];
        }
        static object SymbolInfo(Annotation symbol) {
            var ann=P.Annotations;
            object detail;
            if(symbol is IdSymbol) detail=new {parts_list=Attr(symbol,"AI_PARTS_LIST")};
            else if(symbol is Centerline) detail=new {centerline=symbol.GetType().Name};
            else if(symbol is LineWeld) {
                using(var data=((LineWeld)symbol).GetWeldData()) using(var side=data.GetArrowSideData())
                    detail=new {arrow_side=side.Symbol.ToString(),size_code=side.SizeLetterCode.ToString(),size_mm=side.Size};
            }
            else if(symbol is DraftingDatum) detail=new {letter=DatumLetter((DraftingDatum)symbol)};
            else if(symbol is DraftingFcf) {
                var b=ann.CreateDraftingFeatureControlFrameBuilder((DraftingFcf)symbol);
                try {
                    // NX 1926 keeps a spare row even on single frames. Only report visible segments.
                    var rows=ActiveSegments(b).Select(r=>{
                        var ds=UsedDatums(r);
                        return new {tolerance_mm=r.ToleranceValue,zone=r.ZoneShape.ToString(),
                            material_modifier=ModifierName(r.MaterialModifier),datums=ds.Select(d=>d.Letter).ToArray(),
                            datum_modifiers=ds.Select(DatumCode).ToArray()};
                    }).ToArray();
                    // Retain the original first-row fields for existing clients.
                    detail=new {characteristic=b.Characteristic.ToString(),tolerance_mm=rows[0].tolerance_mm,
                        zone=rows[0].zone,datums=rows[0].datums,material_modifier=rows[0].material_modifier,
                        datum_modifiers=rows[0].datum_modifiers,bounds=FrameBounds((DraftingFcf)symbol),style=b.FrameStyle.ToString(),segments=rows};
                } finally {b.Destroy();}
            } else {
                var b=ann.DraftingSurfaceFinishSymbols.CreateDraftingSurfaceFinishBuilder((DraftingSurfaceFinish)symbol);
                try {detail=new {standard=b.Style.SymbolStyle.DraftingSurfaceFinishStandard.ToString(),
                    finish=b.Finish.ToString(),a1=b.A1,a2=b.A2};} finally {b.Destroy();}
            }
            var pos=symbol.AnnotationOrigin;
            string view=null,target=null;double[] point=null;
            int modelEdges=0;
            if(symbol.NumberOfAssociativities>0) {
                using(var link=symbol.GetAssociativity(1)) {
                    if(link.ObjectView!=null) view=Attr(link.ObjectView,"AI_REF")??link.ObjectView.Name;
                    if(link.FirstObject!=null) target=link.FirstObject.GetType().Name;
                    modelEdges=ModelEdges(link.FirstObject).Length;
                    point=new[]{link.PickPoint.X,link.PickPoint.Y,link.PickPoint.Z};
                }
            }
            return new {@ref=Attr(symbol,"AI_SYMBOL_REF"),type=symbol.GetType().Name,
                associations=symbol.NumberOfAssociativities,view=view,target=target,model_point=point,model_edges=modelEdges,
                position=new[]{pos.X,pos.Y},detail=detail};
        }
        static object ListSymbols(DrawingSheet sheet) {
            return new {sheet=sheet.Name,symbols=SheetSymbols(sheet).Select(SymbolInfo).ToArray()};
        }
        static void AttachSymbol(OriginBuilder origin,LeaderBuilder leader,DraftingView view,
                                 Candidate candidate,double fraction,double[] pos,bool datum=false) {
            origin.Plane.PlaneMethod=PlaneBuilder.PlaneMethodType.XyPlane;
            origin.SetInferRelativeToGeometry(false);
            origin.Anchor=OriginBuilder.AlignmentPosition.MidCenter;
            origin.Origin.SetValue(null,null,new Point3d(pos[0],pos[1],0));
            var edge=(Edge)NXObjectManager.Get(candidate.association.object_tag);
            double[] hit;
            if(ProjectedLine(candidate)) hit=candidate.point.Zip(candidate.other,(p,q)=>p+(q-p)*fraction).ToArray();
            else if(candidate.circleInView) {
                hit=new double[3];
                IntPtr ev;U.Eval.Initialize2(edge.Tag,out ev);
                try {
                    var limits=new double[2];U.Eval.AskLimits(ev,limits);
                    U.Eval.Evaluate(ev,0,limits[0]+fraction*(limits[1]-limits[0]),hit,new double[3]);
                } finally {U.Eval.Free(ev);}
            } else throw Invalid("select a projected straight edge or a face-on arc");
            var l=P.Annotations.CreateLeaderData();
            l.Arrowhead=datum?LeaderData.ArrowheadType.FilledDatum:LeaderData.ArrowheadType.FilledArrow;
            l.TerminatorType=datum?LeaderData.LeaderType.Datum:LeaderData.LeaderType.Plain;
            l.StubSide=datum?LeaderSide.Inferred:(MapPoint(view,hit)[0]>pos[0]?LeaderSide.Right:LeaderSide.Left);
            l.StubSize=datum?0:5;
            leader.Leaders.Append(l);
            l.Leader.SetValue(edge,view,new Point3d(hit[0],hit[1],hit[2]));
        }
        static Characteristic CharacteristicFor(string name) {
            switch(name) {
                case "flatness":return Characteristic.Flatness;
                case "straightness":return Characteristic.Straightness;
                case "circularity":return Characteristic.Circularity;
                case "cylindricity":return Characteristic.Cylindricity;
                case "parallelism":return Characteristic.Parallelism;
                case "perpendicularity":return Characteristic.Perpendicularity;
                case "angularity":return Characteristic.Angularity;
                case "position":return Characteristic.Position;
                default:throw Invalid("geometric characteristic");
            }
        }
        static string Letter(string value) {
            if(value==null || value.Length!=1 || value[0]<'A' || value[0]>'Z') throw Invalid("datum letter A-Z");
            return value;
        }
        static string[] FrameDatums(JObject a) {
            var refs=a["datums"]==null?new JArray():a["datums"] as JArray;
            if(refs==null || refs.Count>3 || refs.Any(x=>x.Type!=JTokenType.String)) throw Invalid("datums");
            string[] letters=refs.Select(x=>Letter((string)x)).ToArray();
            if(letters.Distinct().Count()!=letters.Length) throw Invalid("duplicate datums");
            return letters;
        }
        static void CheckDatums(DrawingSheet sheet,FrameSegment segment) {
            if(segment.datums.Length==0) return;
            var available=SheetSymbols(sheet).OfType<DraftingDatum>().ToLookup(DatumLetter);
            for(int i=0;i<segment.datums.Length;i++) {
                string letter=segment.datums[i];
                var found=available[letter].ToArray();
                if(found.Length!=1) throw new Fault("DATUM_NOT_UNIQUE",letter,
                    "Use list_drafting_symbols or add_datum_symbol on this sheet");
                if(segment.datumModifiers[i]!=DatumReferenceBuilder.DatumReferenceMaterialCondition.None &&
                   !IsSizeDatum(found[0])) throw Invalid("datum "+letter+" requires a circular size feature for a material modifier");
            }
        }
        static Annotation CreateFrame(JObject a,DrawingSheet sheet,DraftingView view,Candidate candidate,double fraction,double[] pos) {
            var kind=CharacteristicFor(Text(a,"characteristic"));
            var row=ParseSegment(a,kind,candidate);
            bool form=kind==Characteristic.Flatness || kind==Characteristic.Straightness ||
                      kind==Characteristic.Circularity || kind==Characteristic.Cylindricity;
            if(form!=(row.datums.Length==0))
                throw Invalid("use no datum for form or 1-3 distinct datums for orientation and position");
            if(kind==Characteristic.Position && !candidate.circleInView) throw Invalid("position requires a projected circular feature");
            CheckDatums(sheet,row);
            return CommitFrame(sheet,view,candidate,fraction,pos,kind,new[]{row});
        }
        static Annotation CreateFinish(JObject a,DraftingView view,Candidate candidate,double fraction,double[] pos) {
            var parameter=Text(a,"parameter");
            if(parameter!="Ra" && parameter!="Rz") throw Invalid("roughness parameter");
            var value=Dim(Number(a["value_um"],"value_um",0.001,1000));
            var b=P.Annotations.DraftingSurfaceFinishSymbols.CreateDraftingSurfaceFinishBuilder(null);
            try {
                b.Style.SymbolStyle.DraftingSurfaceFinishStandard=SurfaceFinishStandard.Gb;
                switch(Text(a,"removal")) {
                    case "required":b.Finish=Finish.MaterialRemovalRequired;break;
                    case "prohibited":b.Finish=Finish.MaterialRemovalProhibited;break;
                    case "unspecified":b.Finish=Finish.Basic;break;
                    default:throw Invalid("material removal");
                }
                b.A1=parameter+" "+value;
                AttachSymbol(b.Origin,b.Leader,view,candidate,fraction,pos);
                if(!b.Validate()) throw Invalid("surface finish");
                return (DraftingSurfaceFinish)b.Commit();
            } finally {b.Destroy();}
        }
        static object AddSymbol(string op,JObject a) {
            var sheet=Sheet(a);var view=ViewByRef(sheet,Name(a,"view"));
            var id=Name(a,"ref");
            if(SheetSymbols(sheet).Any(s=>Same(Attr(s,"AI_SYMBOL_REF"),id))) throw new Fault("REF_EXISTS",id);
            var candidate=SelectPoint(DimensionPoints(view).ToArray(),a,"edge");
            double fraction=Number(a["fraction"],"fraction",0.001,0.999);
            var pos=OnSheet(a,"position",sheet);
            if(GuardLayout(sheet)) {
                var reason=LayoutFor(sheet).Conflict(new[]{pos[0],pos[1],pos[0],pos[1]});
                if(reason!=null) throw LayoutFault(reason);
            }
            Annotation symbol;
            if(op=="add_weld_symbol") {
                Fields(a,"work expected_checkpoint sheet view ref edge fraction position weld size_mm size_code");
                var code=Text(a,"size_code");var size=Dim(Number(a["size_mm"],"size_mm",.1,100));
                if(!ProjectedLine(candidate) || Text(a,"weld")!="fillet" || (code!="A" && code!="Z")) throw Invalid("fillet on projected line");
                var b=P.Annotations.Welds.CreateLineWeldBuilder(null);
                try {
                    b.ArrowSideWeldData.WeldSymbol=LineWeldDataBuilder.WeldSymbolType.Fillet;
                    b.ArrowSideWeldData.WeldSizeCode=code=="A"?LineWeldDataBuilder.WeldSizeCodeType.A:LineWeldDataBuilder.WeldSizeCodeType.Z;
                    b.ArrowSideWeldData.WeldSize=size;
                    AttachSymbol(b.Origin,b.Leader,view,candidate,fraction,pos);
                    if(!b.Validate()) throw Invalid("weld symbol");
                    symbol=(LineWeld)b.Commit();
                } finally {b.Destroy();}
                using(var data=((LineWeld)symbol).GetWeldData()) using(var side=data.GetArrowSideData())
                    if(side.Symbol!=NXOpen.Annotations.Symbol.Fillet || side.Size!=size || side.SizeLetterCode.ToString()!=code) throw Invalid("weld symbol readback");
            } else if(op=="add_datum_symbol") {
                var letter=Letter(Text(a,"letter"));
                if(!ProjectedLine(candidate) && !(candidate.circleInView && candidate.fullCircle))
                    throw Invalid("select a linear edge or face-on full circle for the datum");
                if(SheetSymbols(sheet).OfType<DraftingDatum>().Any(d=>DatumLetter(d)==letter))
                    throw new Fault("REF_EXISTS","Datum "+letter);
                var b=P.Annotations.Datums.CreateDraftingDatumFeatureSymbolBuilder(null);
                try {
                    b.Letter=letter;
                    AttachSymbol(b.Origin,b.Leader,view,candidate,fraction,pos,true);
                    if(!b.Validate()) throw Invalid("datum");
                    symbol=(DraftingDatum)b.Commit();
                } finally {b.Destroy();}
            } else if(op=="add_geometric_tolerance") symbol=CreateFrame(a,sheet,view,candidate,fraction,pos);
            else if(op=="add_composite_geometric_tolerance") symbol=CreateComposite(a,sheet,view,candidate,fraction,pos);
            else symbol=CreateFinish(a,view,candidate,fraction,pos);
            if(symbol.NumberOfAssociativities<1 || !OnDrawing(symbol.Tag,sheet)) throw Invalid("detached symbol");
            // NX 1926 indexes annotation associations from 1.
            using(var link=symbol.GetAssociativity(1)) {
                if(!ModelEdges(link.FirstObject).Any(e=>e.Tag==candidate.association.object_tag) ||
                   link.ObjectView==null || link.ObjectView.Tag!=view.Tag) throw Invalid("leader target changed");
            }
            symbol.SetUserAttribute("AI_SYMBOL_REF",-1,id,Update.Option.Now);
            Stamp(symbol);
            return SymbolInfo(symbol);
        }
    }
}
