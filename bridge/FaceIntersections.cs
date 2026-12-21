using System;
using System.Collections.Generic;
using System.Linq;
using NXOpen;
using Newtonsoft.Json.Linq;

namespace NxCad {
    internal static partial class Cad {
        const double ContactDistance=1e-7;

        static double SurfaceDistance(Tag first,Tag second,out double[] x,out double[] y) {
            x=new double[3];y=new double[3];double distance,accuracy;
            U.Modl.AskMinimumDist3(2,first,second,0,new double[3],0,new double[3],out distance,x,y,out accuracy);
            if(!(accuracy==0 && distance>=0 && Math.Abs(Gap3(x,y)-distance)<=1e-6)) throw Invalid("precise trimmed face distance");
            return distance;
        }
        // IntersectCurveToFace leaves curves in the part for coincident edges on 1926.
        // Keep one closest contact per edge without creating any NX objects.
        static void BoundaryHits(Job job,Face source,Face target,List<double[]> points) {
            foreach(var edge in source.GetEdges()) {
                job.Check();double[] point,other;
                if(SurfaceDistance(edge.Tag,target.Tag,out point,out other)>ContactDistance) continue;
                if(points.Any(p=>Gap3(p,point)<=ContactDistance)) continue;
                if(points.Count==64) throw Invalid("at most 64 distinct boundary hits per pair");
                points.Add(point);
            }
        }
        static bool InteriorCrossing(Face a,Face b,double[] point) {
            var normals=new List<double[]>();
            foreach(var face in new[]{a,b}) {
                int state;U.Modl.AskPointContainment(point,face.Tag,out state);
                if(state!=1) return false;
                var uv=new double[2];var closest=new double[3];var normal=new double[3];
                U.Modl.AskFaceParm(face.Tag,point,uv,closest);
                if(!(Gap3(closest,point)<=ContactDistance)) return false;
                U.Modl.AskFaceProps(face.Tag,uv,closest,new double[3],new double[3],new double[3],new double[3],normal,new double[2]);
                normals.Add(Normalize3(normal));
            }
            var cross=Cross3(normals[0],normals[1]);return Dot3(cross,cross)>1e-12;
        }
        static object FaceIntersections(Job job) {
            var args=job.Args;Fields(args,"work first second tolerance_mm");string match;var gen=Generation();
            var items=new[]{"first","second"}.Select(k=>Resolve(Text(args,k,140),gen,out match)).ToArray();
            if(items.Any(e=>e.kind!="body") || items[0].native.Tag==items[1].native.Tag) throw Invalid("two different body references");
            double tol=args["tolerance_mm"]==null?.001:Number(args["tolerance_mm"],"tolerance_mm",.000001,.1);
            var sides=items.Select(e=>((Body)e.native).GetFaces()).ToArray();
            if(sides.Any(f=>f.Length==0) || (long)sides[0].Length*sides[1].Length>4096) throw Invalid("1 to 4096 face pairs");
            var found=new JArray();int tested=0,crossings=0,contacts=0;double min=double.PositiveInfinity;
            foreach(var a in sides[0]) foreach(var b in sides[1]) {
                job.Check();double[] x,y;double dist=SurfaceDistance(a.Tag,b.Tag,out x,out y);
                tested++;min=Math.Min(min,dist);
                if(dist>tol) continue;
                if(found.Count==256) throw Invalid("at most 256 face pairs within tolerance");
                var hits=new List<double[]>();string kind="near";double[] witness=null;
                if(dist<=ContactDistance) {
                    BoundaryHits(job,a,b,hits);BoundaryHits(job,b,a,hits);
                    var middle=x.Zip(y,(v,w)=>(v+w)/2).ToArray();
                    if(InteriorCrossing(a,b,middle)) witness=middle;
                    else if(hits.Count==2) {
                        var midpoint=hits[0].Zip(hits[1],(v,w)=>(v+w)/2).ToArray();
                        if(InteriorCrossing(a,b,midpoint)) witness=midpoint;
                    }
                    if(witness!=null) {kind="crossing";crossings++;}
                    else {kind="contact_or_overlap";contacts++;}
                }
                found.Add(JObject.FromObject(new {first=FaceEntity(a,items[0],gen).@ref,second=FaceEntity(b,items[1],gen).@ref,
                    kind,distance_mm=dist,first_point=x,second_point=y,boundary_points=hits,crossing_point=witness}));
            }
            return new {first=items[0].@ref,second=items[1].@ref,face_counts=sides.Select(f=>f.Length).ToArray(),
                tested_pairs=tested,minimum_distance_mm=min,tolerance_mm=tol,contact_mm=ContactDistance,
                crossing_pairs=crossings,contact_or_overlap_pairs=contacts,near_pairs=found.Count-crossings-contacts,
                pairs=found,scope="At most one boundary witness per edge. Crossings require a transverse interior witness. Review other contacts for tangency, overlap or further crossings. Surface pairs only, no containment test."};
        }
    }
}
