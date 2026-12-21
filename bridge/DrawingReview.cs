using System;
using System.Collections.Generic;
using System.Linq;
using NXOpen;
using NXOpen.Annotations;
using Characteristic=NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic;

namespace NxCad {
    internal static partial class Cad {
        sealed class TextMetric {
            public string type;
            public double[] baseline_mm;
            public double width_mm,height_mm,top_mm;
            public TextRegion region;
        }
        static TextMetric[] TextMetrics(Annotation ann) {
            try {
                using(var data=P.Annotations.CreateComponentData(ann)) {
                    var rows=data.GetTextComponents();
                    try {
                        var metrics=new List<TextMetric>();
                        foreach(var row in rows) {
                            var p=row.AdjustedOrigin;
                            double w=row.Length,h=row.Height,top=row.GetDistanceToTop();
                            var r=FontBox(p.X,p.Y,row.GetAngle(),w,h,top,"NX TextComponent");
                            if(r==null) return null;
                            metrics.Add(new TextMetric{type=row.Type.ToString(),baseline_mm=new[]{p.X,p.Y},
                                width_mm=w,height_mm=h,top_mm=top,region=r});
                        }
                        return metrics.ToArray();
                    } finally {foreach(var row in rows) row.Dispose();}
                }
            } catch(NXException) {return null;}
        }
        static TextRegion TextExtent(TextMetric[] metrics) {
            return metrics==null?null:TextEnvelope(metrics.Select(m=>m.region).ToArray());
        }
        static Note[] SheetNotes(NXOpen.Drawings.DrawingSheet sheet,out Note[] excluded) {
            // PRC templates contain native margin notes and empty attribute placeholders.
            // Keep linked notes and bridge notes, and all notes on blank sheets.
            string template=Attr(sheet,"AI_TEMPLATE");
            var notes=P.Notes.ToArray().OfType<Note>().Where(n=>OnDrawing(n.Tag,sheet)).ToArray();
            excluded=notes.Where(n=>template!=null && template!="blank_a3" &&
                Attr(n,"AI_NOTE_REF")==null && !n.HasAssociativeOrigin && n.NumberOfAssociativities==0).ToArray();
            return notes.Except(excluded).ToArray();
        }
        static bool EmptyTemplateField(Note note) {
            // A linked field can contain markup even though NX renders no text.
            double w,h;U.Drf.AskAnnotationTextBox(note.Tag,new double[3],out w,out h);
            if(w!=0 || h!=0) return false;
            using(var data=P.Annotations.CreateComponentData(note)) {
                var rows=data.GetTextComponents();
                try {return rows.All(row=>row.Length==0);}
                finally {foreach(var row in rows) row.Dispose();}
            }
        }
        static string AnnotationKey(Annotation item) {
            if(item is Dimension) return DimensionRef((Dimension)item);
            if(item is Note) return Attr(item,"AI_NOTE_REF")??item.JournalIdentifier;
            return SymbolKey(item);
        }
        static TextRegion NativeSymbolBox(Annotation symbol) {
            var corner=new double[3];double w,h;
            U.Drf.AskAnnotationTextBox(symbol.Tag,corner,out w,out h);
            using(var prefs=symbol.GetLetteringPreferences())
                return FontBox(corner[0],corner[1],prefs.Angle*Math.PI/180,w,h,0,"NX AskAnnotationTextBox");
        }
        static double[] NativeSymbolBounds(Annotation symbol) {
            if(symbol is Centerline || symbol is IdSymbol) {
                using(var data=P.Annotations.CreateComponentData(symbol)) {
                    if(symbol is IdSymbol) {
                        var arcs=data.GetArcComponents();
                        try {
                            if(arcs.Length!=1 || Math.Abs(arcs[0].EndAngle-arcs[0].StartAngle-2*Math.PI)>.00001) return null;
                            var p=arcs[0].CenterPoint;double r=arcs[0].Radius;
                            return new[]{p.X-r,p.Y-r,p.X+r,p.Y+r};
                        } finally {foreach(var arc in arcs) arc.Dispose();}
                    }
                    var lines=data.GetLineComponents();
                    try {
                        var ends=lines.SelectMany(l=>new[]{l.StartPoint,l.EndPoint}).ToArray();
                        if(ends.Length==0) return null;
                        return new[]{ends.Min(p=>p.X),ends.Min(p=>p.Y),ends.Max(p=>p.X),ends.Max(p=>p.Y)};
                    } finally {foreach(var line in lines) line.Dispose();}
                }
            }
            // The UF box also includes non-text strokes (weld triangle, finish sign and frame).
            var native=NativeSymbolBox(symbol);
            return native==null?null:native.bounds_mm;
        }
        static string SymbolKey(Annotation symbol) {
            return Attr(symbol,"AI_SYMBOL_REF")??symbol.JournalIdentifier;
        }
        static List<object> CheckFrameLinks(Annotation[] symbols,List<string> issues) {
            var checks=new List<object>();
            var datums=symbols.OfType<DraftingDatum>().ToLookup(DatumLetter,StringComparer.OrdinalIgnoreCase);
            foreach(var frame in symbols.OfType<DraftingFcf>()) {
                var reader=P.Annotations.CreateDraftingFeatureControlFrameBuilder(frame);
                try {
                    var kind=reader.Characteristic;var rows=ActiveSegments(reader);
                    bool needsDatum=kind==Characteristic.Perpendicularity || kind==Characteristic.Parallelism ||
                        kind==Characteristic.Angularity || kind==Characteristic.Position;
                    for(int i=0;i<rows.Length;i++) {
                        var letters=UsedDatums(rows[i]).Select(slot=>slot.Letter).ToArray();
                        var links=letters.Select(letter=>new {letter,refs=datums[letter].Select(SymbolKey).ToArray(),
                            associated=datums[letter].Count(d=>d.NumberOfAssociativities>0)}).ToArray();
                        var status=i==0 && needsDatum && letters.Length==0?"missing_datum":
                            letters.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=letters.Length?"duplicate_datum":
                            links.Any(l=>l.refs.Length==0)?"missing_symbol":links.Any(l=>l.refs.Length>1)?"ambiguous_symbol":
                            links.Any(l=>l.associated!=1)?"unassociated_symbol":letters.Length==0?"not_specified":"matched";
                        string id=SymbolKey(frame);bool review=status!="matched" && status!="not_specified";
                        if(review) issues.Add(id+" segment "+(i+1)+" "+status);
                        checks.Add(new {object_ref=id,segment=i+1,characteristic=kind.ToString(),status,measured=links,
                            threshold=new {required=i==0 && needsDatum,associated_symbols_per_letter=1},
                            threshold_source="bridge creation rules and active sheet",severity=review?"review":"info",reason=status,
                            suggestion=review?"Review the named datum, its model association and the frame row on this sheet":null,
                            evidence="NX active FCF segments and drafting datum letters",confidence=.95});
                    }
                } finally {reader.Destroy();}
            }
            return checks;
        }
    }
}
