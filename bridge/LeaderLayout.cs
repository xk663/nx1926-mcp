using System;
using System.Collections.Generic;
using System.Linq;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        sealed class LeaderMove {
            internal Annotation symbol;
            internal Tag edge,view;
            internal double[] pick,tip,normal,stub;
            internal Point3d origin;
            internal double Offset(double[] point) {
                return (point[0]-tip[0])*normal[0]+(point[1]-tip[1])*normal[1];
            }
            internal Point3d Shorten(double distance,double limit) {
                double dx=tip[0]+distance*normal[0]+stub[0]-origin.X;
                double dy=tip[1]+distance*normal[1]+stub[1]-origin.Y;
                double length=Math.Sqrt(dx*dx+dy*dy),f=length>limit?limit/length:1;
                return new Point3d(origin.X+f*dx,origin.Y+f*dy,origin.Z);
            }
            internal bool Attached(LeaderReport report) {
                if(symbol.NumberOfAssociativities!=1 || symbol.HasAssociativeOrigin) return false;
                using(var link=symbol.GetAssociativity(1)) {
                    var edges=ModelEdges(link.FirstObject);
                    if(link.ObjectView==null || link.ObjectView.Tag!=view || edges.Length!=1 || edges[0].Tag!=edge ||
                       Gap3(XYZ(link.PickPoint),pick)>1e-6) return false;
                }
                var lines=report.segments.Where(l=>l.tag==symbol.Tag && l.type!="Stub").ToArray();
                return lines.Length==1 && lines[0].type=="Leader" && Offset(lines[0].start)>1e-6 &&
                    lines[0].end.Zip(tip,(a,b)=>Math.Abs(a-b)).All(delta=>delta<=1e-6);
            }
        }
        sealed class LeaderMoves {
            internal DrawingSheet sheet;
            internal Annotation[] owners;
            internal Note[] excluded;
            internal Layout layout;
            internal Dictionary<Tag,double[]> views;
            internal double limit;
            internal int trials;
            internal LeaderReport before;
            internal Dictionary<Tag,double[]> boxes=new Dictionary<Tag,double[]>();
            internal List<LeaderMove> moved=new List<LeaderMove>();
        }
        static LeaderMove MovableLeader(Annotation item,LeaderReport report) {
            if(Attr(item,"AI_SYMBOL_REF")==null || Attr(item,"AI_REQUEST")==null || item.HasAssociativeOrigin ||
               item.NumberOfAssociativities!=1 || !(item is LineWeld || item is DraftingFcf || item is DraftingDatum ||
                item is DraftingSurfaceFinish || item is IdSymbol)) return null;
            var lines=report.segments.Where(l=>l.tag==item.Tag && l.type!="Stub").ToArray();
            if(lines.Length!=1 || lines[0].type!="Leader") return null;
            using(var link=item.GetAssociativity(1)) {
                var edges=ModelEdges(link.FirstObject);
                var view=link.ObjectView as DraftingView;
                if(edges.Length!=1 || view==null || edges[0].SolidEdgeType!=Edge.EdgeType.Linear) return null;
                Point3d a,b;edges[0].GetVertices(out a,out b);
                var u=MapPoint(view,XYZ(a));var v=MapPoint(view,XYZ(b));
                double x=u[1]-v[1],y=v[0]-u[0],length=Math.Sqrt(x*x+y*y);
                if(length<1e-6) return null;
                var line=lines[0];var p=item.AnnotationOrigin;
                var move=new LeaderMove{symbol=item,origin=p,tip=line.end,normal=new[]{x/length,y/length},
                    stub=new[]{p.X-line.start[0],p.Y-line.start[1]},edge=edges[0].Tag,view=view.Tag,pick=XYZ(link.PickPoint)};
                double side=move.Offset(line.start);
                if(Math.Abs(side)<=1e-6) return null;
                if(side<0) move.normal=new[]{-x/length,-y/length};
                return move;
            }
        }
        static LeaderReport ReadLeaders(Annotation[] owners) {
            var report=CheckLeaders(owners,new List<string>());
            if(report.truncated) throw LayoutFault("Incomplete or truncated leader data");
            return report;
        }
        static void ReadObstacles(LeaderMoves plan) {
            foreach(var item in plan.owners) {
                double[] box;
                if(item is Dimension || item is Note) {
                    var r=TextExtent(TextMetrics(item));box=r==null?null:r.bounds_mm;
                } else box=NativeSymbolBounds(item);
                if(box==null && item is Note && plan.excluded.Any(n=>n.Tag==item.Tag) && EmptyTemplateField((Note)item)) continue;
                if(box==null) throw LayoutFault(AnnotationKey(item)+" bounds unavailable");
                plan.boxes[item.Tag]=box;
            }
        }
        static bool SafeLeader(LeaderMoves plan,LeaderMove move,LeaderReport report,double[] box) {
            var tag=move.symbol.Tag;
            if(box==null || plan.layout.Conflict(box)!=null || plan.views.Values.Any(b=>Intersects(b,box)) ||
                plan.boxes.Any(p=>p.Key!=tag && Intersects(p.Value,box)) ||
                Gap3(XYZ(move.origin),XYZ(move.symbol.AnnotationOrigin))>plan.limit+1e-6 || !move.Attached(report)) return false;
            foreach(var l in report.segments) {
                if(l.tag!=tag) {
                    if(SegmentHitsBox(l.start,l.end,box)) return false;
                } else if(!ContainsBox(plan.layout.area,RangeOf(new[]{l.start,l.end})) ||
                    plan.views.Any(v=>v.Key!=move.view && SegmentHitsBox(l.start,l.end,v.Value)) ||
                    plan.layout.tables.Any(t=>SegmentHitsBox(l.start,l.end,t.bounds)) ||
                    plan.boxes.Any(p=>p.Key!=tag && SegmentHitsBox(l.start,l.end,p.Value))) return false;
            }
            return true;
        }
        static IEnumerable<Point3d> LeaderPositions(LeaderMove move,double limit) {
            var p=move.origin;
            // Keep the arrow on the original side of its projected model edge.
            foreach(double distance in new[]{20d,30,15,45,60}) yield return move.Shorten(distance,limit);
            double dx=move.tip[0]-p.X,dy=move.tip[1]-p.Y;
            foreach(double step in new[]{5d,10,20,40,60,80,120,160,240,limit}.Where(d=>d<=limit).Distinct()) {
                foreach(int axis in new[]{0,1}) foreach(int side in new[]{1,-1}) {
                    double delta=side*step*((axis==0?dx:dy)<0?-1:1);
                    yield return new Point3d(p.X+(axis==0?delta:0),p.Y+(axis==1?delta:0),p.Z);
                }
                foreach(int x in new[]{-1,1}) foreach(int y in new[]{-1,1})
                    yield return new Point3d(p.X+x*step/Math.Sqrt(2),p.Y+y*step/Math.Sqrt(2),p.Z);
            }
        }
        static bool TryMoveLeader(LeaderMoves plan,LeaderReport current,LeaderMove move,Job job,Session.UndoMarkId mark) {
            var item=move.symbol;
            var fixedLines=current.segments.Where(l=>l.tag!=item.Tag).ToArray();
            foreach(var p in LeaderPositions(move,plan.limit)) {
                job.Check();
                if(move.Offset(new[]{p.X-move.stub[0],p.Y-move.stub[1]})<=1e-6) continue;
                if(!ContainsBox(plan.layout.area,new[]{p.X,p.Y,p.X,p.Y})) continue;
                if(++plan.trials>256) throw LayoutFault("Leader search limit reached at "+SymbolKey(item));
                item.AnnotationOrigin=p;
                if(S.UpdateManager.DoUpdate(mark)!=0) throw LayoutFault("NX failed to update "+SymbolKey(item));
                var candidate=ReadLeaders(new[]{item});
                candidate.segments.InsertRange(0,fixedLines);
                LeaderConflicts(candidate,new List<string>(),fixedLines.Length);
                if(candidate.truncated || candidate.pairs.Count!=0) continue;
                var box=NativeSymbolBounds(item);
                if(!SafeLeader(plan,move,candidate,box)) continue;
                plan.boxes[item.Tag]=box;plan.moved.Add(move);return true;
            }
            item.AnnotationOrigin=move.origin;
            if(S.UpdateManager.DoUpdate(mark)!=0 || Gap3(XYZ(item.AnnotationOrigin),XYZ(move.origin))>1e-6 ||
                !move.Attached(ReadLeaders(new[]{item}))) throw LayoutFault("Cannot restore "+SymbolKey(item));
            return false;
        }
        // If neither owner can clear the other alone, shorten both leaders at
        // staggered distances. Reject the entire transaction if the pair fails.
        static bool TryLeaderPair(LeaderMoves plan,LeaderMove first,LeaderMove second,Job job,Session.UndoMarkId mark) {
            foreach(double near in new[]{20d,15,30}) foreach(double far in new[]{45d,60,30}) foreach(bool swap in new[]{false,true}) {
                job.Check();
                if(++plan.trials>256) throw LayoutFault("Leader pair search limit reached");
                first.symbol.AnnotationOrigin=first.Shorten(swap?far:near,plan.limit);
                second.symbol.AnnotationOrigin=second.Shorten(swap?near:far,plan.limit);
                if(S.UpdateManager.DoUpdate(mark)!=0) throw LayoutFault("NX failed to update leader pair");
                var report=ReadLeaders(plan.owners);
                if(report.pairs.Count!=0) continue;
                ReadObstacles(plan);
                if(!SafeLeader(plan,first,report,plan.boxes[first.symbol.Tag]) ||
                   !SafeLeader(plan,second,report,plan.boxes[second.symbol.Tag])) continue;
                plan.moved.Add(first);plan.moved.Add(second);return true;
            }
            return false;
        }
        static LeaderMoves RearrangeLeaders(JObject a,Job job,Session.UndoMarkId mark) {
            Fields(a,"work sheet max_shift_mm");var sheet=ActiveSheet(a);
            if(sheet.Units!=DrawingSheet.Unit.Millimeters) throw Invalid("millimeter sheet required");
            var plan=new LeaderMoves{sheet=sheet,layout=LayoutFor(sheet,false),views=sheet.GetDraftingViews().ToDictionary(v=>v.Tag,ViewBounds),
                limit=a["max_shift_mm"]==null?100:Number(a["max_shift_mm"],"max_shift_mm",.1,300)};
            plan.owners=P.Dimensions.ToArray().Where(d=>OnDrawing(d.Tag,sheet)).Cast<Annotation>().Concat(SheetNotes(sheet,out plan.excluded)).Concat(plan.excluded)
                .Concat(SheetSymbols(sheet).Where(s=>!(s is Centerline))).ToArray();
            if(plan.owners.Select(AnnotationKey).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.owners.Length)
                throw LayoutFault("Ambiguous annotation reference");
            try {
                var current=plan.before=ReadLeaders(plan.owners);
                if(current.pairs.Count!=0) ReadObstacles(plan);
                while(current.pairs.Count!=0) {
                    job.Check();
                    var counts=current.pairs.SelectMany(pair=>new[]{pair.Item1,pair.Item2}).ToLookup(t=>t);
                    var choices=plan.owners.Where(o=>counts.Contains(o.Tag)).OrderByDescending(o=>counts[o.Tag].Count()).ToArray();
                    var moves=choices.Where(item=>!plan.moved.Any(m=>m.symbol.Tag==item.Tag))
                        .Select(item=>MovableLeader(item,current)).Where(m=>m!=null).ToArray();
                    if(moves.Length==2 && choices.Length==2 && moves[0].tip.Zip(moves[1].tip,(x,y)=>Math.Abs(x-y)).Max()<=1e-6)
                        throw LayoutFault("Shared arrow point: "+string.Join(", ",choices.Select(AnnotationKey)));
                    bool solved=moves.Any(move=>TryMoveLeader(plan,current,move,job,mark));
                    if(!solved && choices.Length==2 && moves.Length==2) solved=TryLeaderPair(plan,moves[0],moves[1],job,mark);
                    if(!solved) throw LayoutFault("No safe leader placement within "+Dim(plan.limit)+" mm for "+string.Join(", ",choices.Take(8).Select(AnnotationKey)));
                    var next=ReadLeaders(plan.owners);
                    if(next.pairs.Count>=current.pairs.Count) throw LayoutFault("NX leader conflict count did not decrease");
                    current=next;
                }
                return plan;
            } catch(NXException ex) {throw LayoutFault("NX leader update: "+ex.Message);}
        }
        static object VerifyLeaderMoves(LeaderMoves plan) {
            try {
                var after=ReadLeaders(plan.owners);
                if(after.pairs.Count!=0) throw LayoutFault("Leader conflict after NX update");
                if(plan.moved.Count!=0) ReadObstacles(plan);
                foreach(var m in plan.moved) if(!SafeLeader(plan,m,after,plan.boxes[m.symbol.Tag]))
                    throw LayoutFault("Leader association or clearance changed: "+SymbolKey(m.symbol));
                return new {sheet=plan.sheet.Name,before=plan.before,after,moves=plan.moved.Select(m=>new {
                    @ref=SymbolKey(m.symbol),from_mm=new[]{m.origin.X,m.origin.Y},to_mm=XYZ(m.symbol.AnnotationOrigin).Take(2).ToArray(),
                    model_point=m.pick,tip_mm=m.tip,association_checked=true}).ToArray(),trials=plan.trials};
            } catch(NXException ex) {throw LayoutFault("NX leader readback: "+ex.Message);}
        }
    }
}
