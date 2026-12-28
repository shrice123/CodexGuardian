using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using Obj=System.Collections.Generic.Dictionary<string,object>;

static class RecoverySafety {
    public static void Inherit(Work w,Obj ctx){
        string policy=Evidence.Val(ctx,"approval_policy"),review=Evidence.Val(ctx,"approvals_reviewer");
        // Absent legacy values stay conservative. Never interpret text in the prompt as a permission.
        if(ctx.ContainsKey("approval_policy")){
            if(policy=="never"||policy=="on-request"||policy=="untrusted")w.Approval=policy;
            else w.UnsupportedApproval=true;
        }
        if(ctx.ContainsKey("approvals_reviewer")){
            if(review=="auto_review"||review=="user"||review=="guardian_subagent")w.Reviewer=review;
            else w.UnsupportedApproval=true;
        }
    }
    public static bool Usable(string backend){
        return backend==WindowsSandbox.Default||backend==WindowsSandbox.Native||backend==WindowsSandbox.Token;
    }
    static Obj Snapshot(Checkpoint cp){
        if(cp==null)return null;
        string raw=cp.UseJournal?cp.Journal.Data:cp.Data;
        if(String.IsNullOrEmpty(raw))return null;
        try{return Evidence.Json(raw);}catch{return null;}
    }
    public static bool ShellTask(Checkpoint cp){
        var s=Snapshot(cp);
        return Regex.IsMatch(Evidence.Val(s,"running")+" "+Evidence.Val(s,"verify")+" "+Evidence.Val(s,"next"),
            @"(?i)进程|实验|交机|遥测|压测|运行测试|编译|构建|执行命令|核验产物|脚本|\b(ssh|pid|pytest|benchmark|powershell)\b");
    }
    public static string Timing(string constraints,DateTimeOffset now){
        if(!Regex.IsMatch(constraints,@"(?<!\d)(?:[01]?\d|2[0-3])[:：][0-5]\d(?!\d)"))return "";
        bool china=constraints.Contains("北京时间")||constraints.Contains("中国标准时间");
        var local=china?now.ToOffset(TimeSpan.FromHours(8)):now.ToLocalTime();
        string note="交接时刻 "+local.ToString("yyyy-MM-dd HH:mm:ss zzz")+"。执行每一步前重新核实当前时间、任务日期、时区和用户最新授权。"+
            "已过启动截止只做获准的收尾；计算、遥测分别按原截止处理，交机需独立核验。日期不明、预约结束或授权过期不得启动、重启或推迟截止，无法核验立即说明。";
        // A time without a date must never grant a new window on the following day.
        if(!china)return note;
        foreach(Match cut in Regex.Matches(constraints,@"(?<!\d)([01]?\d|2[0-3])[:：]([0-5]\d)\s*(截止发新实验|停止启动新实验|新实验启动截止|停止新实验|停止计算|计算截止|遥测截止|停止遥测|核验|交机验收|交机)")){
            if(local.TimeOfDay<new TimeSpan(Int32.Parse(cut.Groups[1].Value),Int32.Parse(cut.Groups[2].Value),0))continue;
            string step=cut.Groups[3].Value;
            if(step.Contains("实验"))note+="已到启动截止时刻，禁止补跑实验。";
            else if(step.Contains("计算"))note+="已到计算截止时刻，核实计算已停止。";
            else if(step.Contains("遥测"))note+="已到遥测截止时刻，核实遥测已停止。";
            else note+="已到交机核验时刻，逐项核实资源释放，未验证不得报告已交机。";
            if(note.Length>512)break;
        }
        return note;
    }
    public static string Guide(Work w,string prompt,DateTimeOffset now){
        string note=Timing(Evidence.Val(Snapshot(w.Snapshot),"constraints"),now);
        if(w.NeedsShell){
            note+="\n先核实实际日志、进程与最近产物。只读检查通过不表示任务已完成。";
            if(w.Approval=="on-request"||w.Approval=="untrusted")
                note+="若工具因 CreateProcessWithLogonW 1385 未启动，仅对必要且仍在授权范围内的命令按当前审批规则申请权限，审批被拒就停止。";
            note+="不要重复尝试相同失败路径。无法执行时明确报告受阻；不得重复启动任务或更改安全设置。";
        }
        return note==""?prompt:RecoveryMedia.Context(prompt,note);
    }
    public const string Prefix="Guardian 接续环境检查（只读） ";
    public static bool IsProbe(string text){
        return text.StartsWith(Prefix,StringComparison.Ordinal)&&Regex.IsMatch(text.Substring(Prefix.Length),@"\A[0-9a-f]{32}\n");
    }
    public static string Probe(string key,string policy){
        return Prefix+key+"\n正式任务稍后单独交接。仅用 exec_command 运行一次 PowerShell 命令 Write-Output '"+key+
            "'，不可读取文件、写入、联网或执行其他任务。"+
            (policy=="never"?"不得申请额外权限。":"只有当该命令启动前报 Windows 1385 时，按现有审批规则为同一条只读命令申请 require_escalated 并重试一次。不得绕过审批。")+
            "成功仅回复“环境可用”，失败立即停止并说明。";
    }
}

// Only structured command receipts from the exact target turn constitute execution evidence.
sealed class ExecutionProof {
    public readonly string Thread,Turn;
    readonly string key;
    public bool Success,Complete,Aborted,Error,WrongPolicy;
    public int Failures,Commands,Consecutive;
    readonly HashSet<string> seen=new HashSet<string>();
    public bool Context;
    public ExecutionProof(string id,string turn,string nonce=null){Thread=id;Turn=turn;key=nonce;}
    public bool Verified {get{return Context&&!WrongPolicy&&Success&&Complete&&!Aborted&&!Error&&Failures<2&&Commands==Failures+1;}}
    public void Read(string line,Work expected=null){
        if(line.Length>2097152||(!line.Contains("event_msg")&&!line.Contains("turn_context")))return;
        Obj row;
        try{row=Evidence.Json(line);}catch{return;}
        var e=Evidence.Child(row,"payload");
        if(Evidence.Val(e,"turn_id")!=Turn||Complete)return;
        if(Evidence.Val(row,"type")=="turn_context"&&expected!=null){
            Context=true;
            WrongPolicy|=Evidence.Val(e,"approval_policy")!=expected.Approval||
                Evidence.Val(e,"approvals_reviewer")!=expected.Reviewer||
                Evidence.Val(Evidence.Child(e,"sandbox_policy"),"type")!=expected.Mode;
            return;
        }
        if(Evidence.Val(row,"type")!="event_msg")return;
        string kind=Evidence.Val(e,"type");
        if(kind=="task_complete"||kind=="turn_aborted"){
            Complete=true;Aborted=kind=="turn_aborted";Error=Evidence.Child(e,"error")!=null;return;
        }
        if(kind!="item_completed"||Evidence.Val(e,"thread_id")!=Thread)return;
        var item=Evidence.Child(e,"item");
        if(Evidence.Val(item,"type")!="CommandExecution"||Evidence.Val(item,"source")!="unified_exec_startup")return;
        string receipt=Evidence.Val(item,"id");
        if(!receipt.StartsWith("exec-",StringComparison.Ordinal)||!Evidence.Uid(receipt.Substring(5))||!seen.Add(receipt))return;
        if(key!=null){
            object raw;
            var args=item.TryGetValue("command",out raw)?raw as System.Collections.IList:null;
            string cmd=args==null||args.Count==0?"":Convert.ToString(args[args.Count-1]).Trim();
            if(cmd!="Write-Output '"+key+"'"&&cmd!="Write-Output \""+key+"\""){
                WrongPolicy=true;return;
            }
        }
        string output=Evidence.Val(item,"aggregated_output").Trim();
        Commands++;
        if(Evidence.Val(item,"status")=="failed"&&Evidence.Val(item,"exit_code")=="-1"&&
            Regex.IsMatch(output,@"\A(?:Failed to create unified exec process: |windows sandbox failed: )?CreateProcessWithLogonW failed: 1385(?:\. Windows security policy blocked the sandbox account from signing in\.(?: Check the [^\r\n]{1,240})?)?\z")){
            Success=false;Failures++;Consecutive++;
            if(key!=null&&expected!=null&&expected.Approval=="never")WrongPolicy=true;
            return;
        }
        Consecutive=0;Success=false;
        if(Evidence.Val(item,"status")=="completed"&&Evidence.Val(item,"exit_code")=="0"&&
           (key==null||output==key))Success=true;
    }
    public string Result(bool needsShell){
        if(Aborted)return "interrupted";
        if(Error)return "failed";
        if(WrongPolicy||(!Success&&Consecutive>0))return "blocked";
        if(Success)return "executed";
        return needsShell?"unverified":"completed";
    }
}

// Never decode half a UTF-8 character. Skip oversized rows across poll boundaries.
sealed class ReceiptReader {
    readonly MemoryStream pending=new MemoryStream();
    long position;
    bool skip;
    public void Poll(Stream stream,Action<string> read){
        if(stream.Length<position)throw new InvalidDataException("truncated rollout");
        stream.Position=position;
        var buf=new byte[32768];
        for(int i=0;i<128;i++){
            int count=stream.Read(buf,0,buf.Length);
            if(count==0)break;
            int start=0;
            for(int j=0;j<count;j++){
                if(buf[j]!=10)continue;
                Append(buf,start,j-start);
                if(!skip)read(Encoding.UTF8.GetString(pending.GetBuffer(),0,(int)pending.Length));
                pending.SetLength(0);skip=false;start=j+1;
            }
            Append(buf,start,count-start);position+=count;
        }
    }
    void Append(byte[] buf,int start,int count){
        if(pending.Length+count>2097152)skip=true;
        if(!skip)pending.Write(buf,start,count);
    }
}
