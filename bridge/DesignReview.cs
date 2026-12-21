using System.Collections.Generic;

namespace NxCad {
    internal static partial class Cad {
        static object Finding(string id,object measured,object limit,string source,string reason,string fix,object evidence,double confidence=1) {
            return new {object_ref=id,measured,threshold=limit,threshold_source=source,severity="review",reason,suggestion=fix,evidence,confidence};
        }

        enum BoreRule { min_edge_mm, max_depth_diameter, min_web_mm, min_bottom_mm }

        // Only pre-existing alerts enter findings. A zero-based index links to the
        // original evidence without repeating NX samples and diagnostic messages.
        class DesignReview {
            internal const double Epsilon=1e-9;
            const string Advice="建议",Risk="风险",Manual="需人工确认";
            internal readonly List<object> findings=new List<object>();
            internal readonly Dictionary<string,List<object>> levels=new Dictionary<string,List<object>> {
                {Advice,new List<object>()},{Risk,new List<object>()},{Manual,new List<object>()}
            };
            void Add(string level,string rule,string id,object measured,object threshold,string suggestion,object finding=null,string other=null) {
                int? index=null;
                if(finding!=null) {index=findings.Count;findings.Add(finding);}
                levels[level].Add(new {rule,object_ref=id,other_ref=other,measured,threshold,suggestion,finding_index=index});
            }
            internal void NoBodies(string work) {
                Add(Manual,"no_bodies",work,0,null,"当前工作件没有可比较的体，请确认检查对象及装配层级。");
            }
            internal void Suppressed(string id) {
                Add(Advice,"suppressed_feature",id,true,null,"该特征已抑制，切换设计变型时建议复核其启用状态。");
            }
            internal void ActiveFeature(string id,string[] errors,IEnumerable<string> suppressedParents) {
                if(errors.Length>0) Add(Risk,"feature_update_errors",id,errors.Length,0,"NX 更新报错，请检查父特征和输入表达式。",
                    Finding(id,errors.Length,0,"NX","Feature update errors","Review parents and expression inputs",errors));
                foreach(var parent in suppressedParents) Add(Manual,"suppressed_parent",id,true,false,"父特征已抑制，请确认依赖关系及当前变型。",
                    Finding(id,true,false,"NX","Suppressed parent","Check dependency before unsuppressing",parent),parent);
            }
            internal void MatchingBodies(string[] refs) {
                Add(Manual,"matching_body_signatures",refs[0],refs.Length,1,"多个体签名相同，请核对边界和设计用途后再决定是否保留。",
                    Finding(refs[0],refs.Length,1,"body signature","Possible duplicate bodies","Compare boundaries and design intent",refs,.8));
            }
            internal void NoBores(string id) {
                Add(Manual,"no_bores",id,0,null,"毛坯无孔，孔加工规则不适用，请确认是否遗漏孔特征。");
            }
            internal void BoreLimit(BoreRule rule,string id,double value,double? threshold,object sample,string other=null) {
                if(double.IsNaN(value) || double.IsInfinity(value)) throw Invalid("bore measurement");
                if(!threshold.HasValue) {
                    if(rule!=BoreRule.min_bottom_mm) throw Invalid("missing bore threshold");
                    Add(Manual,rule.ToString(),id,value,null,"已测得盲孔钻尖到底面的距离，请确认最小底厚 min_bottom_mm 后复查。");
                    return;
                }
                bool maximum=rule==BoreRule.max_depth_diameter;
                double limit=threshold.Value;
                if(maximum ? value<limit-Epsilon : value>limit+Epsilon) return;
                if(value>=limit-Epsilon && value<=limit+Epsilon) {
                    Add(Advice,rule.ToString(),id,value,limit,"实测值处于阈值边界，建议结合尺寸公差复核加工余量。",null,other);
                    return;
                }
                string reason,fix,action;
                switch(rule) {
                    case BoreRule.min_edge_mm:
                        reason="Hole rim to outside edge";fix="Review location or diameter";action="孔口边距小于下限，请复核孔位或孔口直径。";break;
                    case BoreRule.max_depth_diameter:
                        reason="High drilling aspect ratio";fix="Check reach and chip removal";action="深径比超过上限，请复核刀具有效长度和排屑条件。";break;
                    case BoreRule.min_web_mm:
                        reason="Projected hole-to-hole web";fix="Check minimum wall in section";action="孔间投影净距小于下限，请在剖面中复核最小壁厚。";
                        sample=new {other,sample};break;
                    case BoreRule.min_bottom_mm:
                        reason="Blind hole tip to plate underside";fix="Review drilling depth and tip geometry";action="盲孔底厚小于下限，请复核钻深和钻尖几何。";break;
                    default:throw Invalid("bore rule");
                }
                Add(Risk,rule.ToString(),id,value,limit,action,Finding(id,value,limit,"user."+rule,reason,fix,sample,rule==BoreRule.min_web_mm ? .9 : 1),other);
            }
        }
    }
}
