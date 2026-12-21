using System;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NXOpen;

namespace NxCad {
    internal static partial class Cad {
        // NX tags only join the current read. No tag or enumeration index survives in the result.
        static JObject BrepFingerprint(Job job,JObject args) {
            var bodies=Solids(args);
            if(bodies.Length!=1) throw new Fault("BODY_AMBIGUOUS","Multiple solid bodies","Supply the AI_REF of a single-solid feature");
            var body=bodies[0];
            if(body.IsConvergentBody) throw new Fault("API_UNVERIFIED","Expected a B-Rep solid");
            var faces=body.GetFaces();var edges=body.GetEdges();
            if(faces.Length>512 || edges.Length>1024) throw new Fault("RESULT_TOO_LARGE","B-Rep exceeds 512 faces or 1024 edges");
            var diameters=new List<double>();
            var ordered=faces.Select(face=>{
                job.Check();
                if(face.SolidFaceType==Face.FaceType.Cylindrical) {
                    int type,sense;double r,minor;
                    U.Modl.AskFaceData(face.Tag,out type,new double[3],new double[3],new double[6],out r,out minor,out sense);
                    if(type!=16 || !(r>0)) throw Invalid("cylindrical face");
                    diameters.Add(2*r);
                }
                var box=ExactBounds(face.Tag);
                return new {face.Tag,kind=face.SolidFaceType.ToString(),box,key=BrepOrder(box)};
            }).OrderBy(f=>f.kind,StringComparer.Ordinal).ThenBy(f=>f.key,StringComparer.Ordinal).ToArray();
            if(ordered.GroupBy(f=>new {f.kind,f.key}).Any(g=>g.Count()>1))
                throw new Fault("API_UNVERIFIED","Indistinguishable face bounds","Inspect the coincident face bounds with query_geometry");
            var ids=ordered.Select((f,i)=>new {f.Tag,i}).ToDictionary(f=>f.Tag,f=>f.i);
            var vertices=new HashSet<string>();
            var adjacency=edges.Select(edge=>{
                job.Check();
                // AskEdgeVerts reports zero endpoints for an unbroken circular edge.
                foreach(var point in EndPoints(edge)) vertices.Add(BrepOrder(point));
                var pair=edge.GetFaces().Select(f=>ids[f.Tag]).OrderBy(i=>i).ToArray();
                if(pair.Length!=2) throw new Fault("API_UNVERIFIED","Expected two faces per solid edge");
                return pair;
            }).OrderBy(pair=>pair[0]).ThenBy(pair=>pair[1]).ToArray();
            return JObject.FromObject(new {
                face_count=faces.Length,edge_count=edges.Length,vertex_count=vertices.Count,
                surface_types=ordered.GroupBy(f=>f.kind).ToDictionary(g=>g.Key,g=>g.Count()),
                adjacency_types=adjacency.GroupBy(p=>ordered[p[0]].kind+"/"+ordered[p[1]].kind).ToDictionary(g=>g.Key,g=>g.Count()),
                face_types=ordered.Select(f=>f.kind),adjacency=adjacency,
                face_bounds_mm=ordered.Select(f=>f.box),cylinder_diameters_mm=diameters.OrderBy(v=>v)
            });
        }

        static void VerifyBrep(JObject expected,JObject actual,Fault mismatch) {
            if(expected==null) throw Invalid("brep");
            Fields(expected,"face_count edge_count vertex_count surface_types adjacency_types face_types adjacency face_bounds_mm cylinder_diameters_mm");
            foreach(var field in expected.Properties()) {
                var value=actual[field.Name];
                bool match=JToken.DeepEquals(field.Value,value);
                if(field.Name=="face_bounds_mm" || field.Name=="cylinder_diameters_mm") {
                    var a=field.Value as JArray;var b=(JArray)value;
                    if(a==null) throw Invalid(field.Name);
                    match=a.Count==b.Count;
                    for(int i=0;match && i<a.Count;i++) {
                        if(field.Name=="face_bounds_mm") {
                            var box=a[i] as JArray;
                            match=box!=null && box.Count==6 && box.Zip(b[i],BrepClose).All(ok=>ok);
                        } else match=BrepClose(a[i],b[i]);
                    }
                }
                if(!match) {mismatch.Error["field"]="brep."+field.Name;throw mismatch;}
            }
        }
        static bool BrepClose(JToken expected,JToken actual) {
            return Math.Abs(Number(expected,"brep",-1e9,1e9)-(double)actual)<=.001;
        }
    }
}
