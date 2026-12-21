using System;
using System.Linq;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using Newtonsoft.Json.Linq;
using Characteristic=NXOpen.Annotations.FeatureControlFrameBuilder.FcfCharacteristic;
using FrameStyle=NXOpen.Annotations.FeatureControlFrameBuilder.FcfFrameStyle;
using Zone=NXOpen.Annotations.FeatureControlFrameDataBuilder.ToleranceZoneShape;
using Material=NXOpen.Annotations.FeatureControlFrameDataBuilder.ToleranceMaterialModifier;
using DatumMaterial=NXOpen.Annotations.DatumReferenceBuilder.DatumReferenceMaterialCondition;

namespace NxCad {
    internal static partial class Cad {
        static FeatureControlFrameDataBuilder[] ActiveSegments(FeatureControlFrameBuilder frame) {
            var list=frame.FeatureControlFrameDataList;
            return frame.FrameStyle==FrameStyle.SingleFrame
                ? new[]{list.FindItem(0)} : list.GetContents();
        }
        static Material MaterialCode(JToken code) {
            if(code==null) return Material.None;
            if(code.Type!=JTokenType.String) throw Invalid("material modifier");
            switch((string)code) {
                case "none":return Material.None;
                case "MMC":return Material.MaximumMaterialCondition;
                case "LMC":return Material.LeastMaterialCondition;
                case "RFS":return Material.RegardlessOfFeatureSize;
                default:throw Invalid("material modifier (none, MMC, LMC or RFS)");
            }
        }
        static string ModifierName(Material code) {
            switch(code) {
                case Material.None:return "none";
                case Material.MaximumMaterialCondition:return "MMC";
                case Material.LeastMaterialCondition:return "LMC";
                case Material.RegardlessOfFeatureSize:return "RFS";
                default:throw Invalid("unknown NX material modifier");
            }
        }
        // NX has distinct enums for tolerance and datum modifiers. Map by name, not ordinal.
        static DatumMaterial ToDatumMaterial(Material value) {
            return (DatumMaterial)Enum.Parse(typeof(DatumMaterial),value.ToString());
        }
        static string DatumCode(DatumReferenceBuilder datum) {
            return ModifierName((Material)Enum.Parse(typeof(Material),datum.MaterialCondition.ToString()));
        }
        static DatumReferenceBuilder[] DatumSlots(FeatureControlFrameDataBuilder row) {
            return new[]{row.PrimaryDatumReference,row.SecondaryDatumReference,row.TertiaryDatumReference};
        }
        static DatumReferenceBuilder[] UsedDatums(FeatureControlFrameDataBuilder row) {
            return DatumSlots(row).Where(d=>!string.IsNullOrWhiteSpace(d.Letter)).ToArray();
        }
        static bool IsSizeDatum(DraftingDatum datum) {
            if(datum.NumberOfAssociativities!=1) return false;
            using(var link=datum.GetAssociativity(1)) {
                if(link.FirstObject is DiameterDimension) return true;
                var edges=ModelEdges(link.FirstObject);
                if(edges.Length!=1 || edges[0].SolidEdgeType!=Edge.EdgeType.Circular) return false;
                IntPtr ev;U.Eval.Initialize2(edges[0].Tag,out ev);
                try {
                    NXOpen.UF.UFEval.Arc arc;U.Eval.AskArc(ev,out arc);
                    return Math.Abs(Math.Abs(arc.limits[1]-arc.limits[0])-2*Math.PI)<1e-6;
                } finally {U.Eval.Free(ev);}
            }
        }
        sealed class FrameSegment {
            internal string value;
            internal string[] datums;
            internal Material modifier;
            internal DatumMaterial[] datumModifiers;
            internal Zone zone;
        }
        static FrameSegment ParseSegment(JObject row,Characteristic kind,Candidate candidate) {
            var value=Number(row["tolerance_mm"],"tolerance_mm",0.0001,100);
            if(Math.Round(value,12)!=value) throw Invalid("tolerance precision (maximum 12 decimal places)");
            var letters=FrameDatums(row);
            var material=MaterialCode(row["material_modifier"]);
            if(material!=Material.None) {
                bool axis=kind==Characteristic.Position || kind==Characteristic.Straightness ||
                    kind==Characteristic.Perpendicularity || kind==Characteristic.Parallelism ||
                    kind==Characteristic.Angularity;
                if(!axis || !candidate.circleInView || !candidate.fullCircle)
                    throw Invalid("material modifier requires a supported axis tolerance on a face-on full circle");
            }
            var codes=row["datum_modifiers"] as JArray;
            if(row["datum_modifiers"]!=null && (codes==null || codes.Count!=letters.Length))
                throw Invalid("datum_modifiers must align one-to-one with datums");
            return new FrameSegment{value=Dim(value),datums=letters,modifier=material,
                zone=kind==Characteristic.Position || material!=Material.None?Zone.Diameter:Zone.None,
                datumModifiers=codes==null?Enumerable.Repeat(DatumMaterial.None,letters.Length).ToArray():
                    codes.Select(x=>ToDatumMaterial(MaterialCode(x))).ToArray()};
        }
        static void SetFrameRow(FeatureControlFrameDataBuilder row,FrameSegment source) {
            row.ToleranceValue=source.value;
            row.ZoneShape=source.zone;
            row.MaterialModifier=source.modifier;
            var slots=DatumSlots(row);
            for(int i=0;i<source.datums.Length;i++) {
                slots[i].Letter=source.datums[i];
                slots[i].MaterialCondition=source.datumModifiers[i];
            }
        }
        static Characteristic CompositeKind(string name) {
            switch(name) {
                case "position":return Characteristic.Position;
                case "line_profile":return Characteristic.ProfileOfALine;
                case "surface_profile":return Characteristic.ProfileOfASurface;
                default:throw Invalid("composite characteristic");
            }
        }
        static FrameSegment[] ParseSegments(JObject args,DrawingSheet sheet,Characteristic kind,Candidate candidate) {
            var items=args["segments"] as JArray;
            if(items==null || items.Count<2 || items.Count>128) throw Invalid("2 to 128 composite segments");
            if(args["material_modifier"]!=null || args["datum_modifiers"]!=null)
                throw Invalid("set composite modifiers per segment");
            var segments=new FrameSegment[items.Count];
            for(int i=0;i<items.Count;i++) {
                var row=items[i] as JObject;
                if(row==null || row.Properties().Any(p=>p.Name!="tolerance_mm" && p.Name!="datums" &&
                    p.Name!="material_modifier" && p.Name!="datum_modifiers")) throw Invalid("composite segment fields");
                var current=ParseSegment(row,kind,candidate);
                if(i==0) {
                    if(kind==Characteristic.Position && current.datums.Length==0) throw Invalid("upper position datums");
                    CheckDatums(sheet,current);
                } else {
                    var prior=segments[i-1];
                    int n=current.datums.Length;
                    if((double)row["tolerance_mm"]>=(double)items[i-1]["tolerance_mm"])
                        throw Invalid("strictly decreasing composite tolerances");
                    if(!current.datums.SequenceEqual(prior.datums.Take(n)) ||
                       !current.datumModifiers.SequenceEqual(prior.datumModifiers.Take(n)))
                        throw Invalid("repeat the preceding datum prefix with matching modifiers or omit datums");
                }
                segments[i]=current;
            }
            return segments;
        }
        static Annotation CreateComposite(JObject args,DrawingSheet sheet,DraftingView view,Candidate candidate,
                                          double fraction,double[] pos) {
            var kind=CompositeKind(Text(args,"characteristic"));
            if(kind==Characteristic.Position && !(candidate.circleInView && candidate.fullCircle))
                throw Invalid("composite position requires a face-on full circle");
            return CommitFrame(sheet,view,candidate,fraction,pos,kind,ParseSegments(args,sheet,kind,candidate));
        }
        static double[] FrameBounds(DraftingFcf fcf) {
            var box=NativeSymbolBox(fcf);
            if(box==null) throw Invalid("NX frame bounding box");
            return box.bounds_mm;
        }
        static Annotation CommitFrame(DrawingSheet sheet,DraftingView view,Candidate candidate,double fraction,
                                      double[] pos,Characteristic kind,FrameSegment[] segments) {
            var style=segments.Length==1?FrameStyle.SingleFrame:FrameStyle.CompositeFrame;
            var ann=P.Annotations;
            var b=ann.CreateDraftingFeatureControlFrameBuilder(null);
            DraftingFcf fcf;
            try {
                b.Characteristic=kind;
                b.FrameStyle=style;
                var list=b.FeatureControlFrameDataList;
                // NX 1926 initializes two rows even when only one will be visible.
                for(int i=0;i<segments.Length;i++) {
                    var row=i<list.Length?list.FindItem(i):ann.CreateFeatureControlFrameDataBuilder(null);
                    SetFrameRow(row,segments[i]);
                    if(i>=list.Length) list.Append(row);
                }
                AttachSymbol(b.Origin,b.Leader,view,candidate,fraction,pos);
                if(!b.Validate()) throw Invalid("NX feature control frame");
                fcf=(DraftingFcf)b.Commit();
            } finally {b.Destroy();}
            // Compare the committed object through a new NX builder before returning success.
            var verify=ann.CreateDraftingFeatureControlFrameBuilder(fcf);
            try {
                var rows=ActiveSegments(verify);
                if(verify.FrameStyle!=style || verify.Characteristic!=kind || rows.Length!=segments.Length)
                    throw Invalid("feature control frame readback");
                for(int i=0;i<rows.Length;i++) {
                    var r=rows[i];var s=segments[i];var ds=UsedDatums(r);
                    if(r.ToleranceValue!=s.value || r.ZoneShape!=s.zone || r.MaterialModifier!=s.modifier ||
                       !ds.Select(d=>d.Letter).SequenceEqual(s.datums) ||
                       !ds.Select(d=>d.MaterialCondition).SequenceEqual(s.datumModifiers))
                        throw Invalid("feature control frame segment "+(i+1)+" readback");
                }
            } finally {verify.Destroy();}
            var conflict=LayoutFor(sheet).Conflict(FrameBounds(fcf));
            if(conflict!=null) throw LayoutFault("feature control frame "+conflict);
            return fcf;
        }
    }
}
