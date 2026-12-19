using System;
using System.IO;
using System.Text.RegularExpressions;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// Read only the source goal returned by Codex, never instructions embedded in a handoff.
sealed class RecoveryGoal {
    public string Objective="",Status="",Reason="无目标";
    public long? Remaining;
    public bool Stop,Restore;
    public static RecoveryGoal Parse(Obj g,Hit h,bool plan){
        var x=new RecoveryGoal();
        if(g==null)return x;
        x.Status=Evidence.Val(g,"status");
        string objective=Evidence.Val(g,"objective");
        long updated,used;
        if(Evidence.Val(g,"threadId")!=h.Thread||String.IsNullOrWhiteSpace(objective)||
           !Int64.TryParse(Evidence.Val(g,"updatedAt"),out updated)||updated<1||
           !Int64.TryParse(Evidence.Val(g,"tokensUsed"),out used)||used<0||!g.ContainsKey("tokenBudget"))
            throw new InvalidDataException("goal");
        if(x.Status=="complete"){x.Stop=updated>=h.Time;x.Reason="已完成，不恢复目标";return x;}
        if(x.Status=="blocked"&&updated!=h.Time){
            x.Stop=updated>h.Time;x.Reason="阻塞时间不符，不激活";return x;
        }
        if(x.Status!="active"&&x.Status!="blocked"){x.Stop=true;x.Reason="目标暂停或受限";return x;}
        if(plan){x.Reason="保留计划模式，不自动追求目标";return x;}
        if(g["tokenBudget"]!=null){
            long budget;
            if(!Int64.TryParse(Evidence.Val(g,"tokenBudget"),out budget)||budget<=used){
                x.Stop=true;x.Reason="目标预算已耗尽";return x;
            }
            x.Remaining=budget-used;
        }
        x.Objective=objective;x.Restore=true;x.Reason="接续目标";return x;
    }
    public bool Matches(Obj g,string id,string state){
        return g!=null&&Evidence.Val(g,"threadId")==id&&Evidence.Val(g,"objective")==Objective&&
            Evidence.Val(g,"status")==state&&g.ContainsKey("tokenBudget")&&
            (Remaining.HasValue?Evidence.Val(g,"tokenBudget")==Remaining.Value.ToString():g["tokenBudget"]==null);
    }
    public static object Mode(Work work,Obj source){
        if(work.Collaboration!="plan"&&work.Collaboration!="default")return null;
        string model=work.Model;
        if(String.IsNullOrEmpty(model))model=Evidence.Val(source,"model");
        if(!Regex.IsMatch(model,@"\A[a-zA-Z0-9._-]{1,128}\z")){
            if(work.Collaboration=="plan")throw new InvalidDataException("plan model");
            return null;
        }
        string effort=Regex.IsMatch(work.Effort??"",@"\A(none|minimal|low|medium|high|xhigh|max|ultra)\z")?work.Effort:null;
        return new {mode=work.Collaboration,settings=new {model=model,reasoning_effort=effort}};
    }
}
