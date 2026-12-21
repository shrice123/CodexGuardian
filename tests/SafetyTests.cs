using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;

static class SafetyTests {
    static readonly JavaScriptSerializer json=new JavaScriptSerializer();
    static string Id(){return Guid.NewGuid().ToString();}
    const string Failed="Failed to create unified exec process: CreateProcessWithLogonW failed: 1385";
    static string Command(string id,string turn,string output,int code){
        return json.Serialize(new {type="event_msg",payload=new {thread_id=id,turn_id=turn,type="item_completed",
            item=new {type="CommandExecution",id="exec-"+Id(),source="unified_exec_startup",command=new[]{"pwsh","-Command","Write-Output '"+(code==-1?"KEY":output.Trim())+"'"},aggregated_output=output,exit_code=code,status=code==0?"completed":"failed"}}});
    }
    public static void Run(Action<bool,string> ok){
        var w=new Work{Mode="workspace-write"};
        RecoverySafety.Inherit(w,Evidence.Json("{}"));
        ok(w.Approval=="never"&&w.Reviewer=="user","legacy approval stays restrictive");
        RecoverySafety.Inherit(w,Evidence.Json("{'approval_policy':'on-request','approvals_reviewer':'auto_review'}"));
        ok(w.Approval=="on-request"&&w.Reviewer=="auto_review"&&!w.UnsupportedApproval,"inherit source review policy");
        var other=new Work();
        RecoverySafety.Inherit(other,Evidence.Json("{'approval_policy':'unknown','approvals_reviewer':'other'}"));
        ok(other.UnsupportedApproval,"reject unsupported review policy");
        string id=Id(),turn=Id(),key=Guid.NewGuid().ToString("N");
        string probe=RecoverySafety.Probe(key,"never");
        ok(RecoverySafety.IsProbe(probe)&&!probe.Contains("require_escalated")&&!RecoverySafety.IsProbe("user"+probe),"no escalation instruction when forbidden");
        ok(RecoverySafety.Probe(key,w.Approval).Contains("require_escalated"),"request existing review on 1385");
        string ctx=json.Serialize(new {type="turn_context",payload=new {turn_id=turn,approval_policy=w.Approval,approvals_reviewer=w.Reviewer,sandbox_policy=new {type=w.Mode}}});
        string end=json.Serialize(new {type="event_msg",payload=new {type="task_complete",turn_id=turn}});
        string fail=Command(id,turn,Failed,-1).Replace("KEY",key),pass=Command(id,turn,key+"\r\n",0);
        var p=new ExecutionProof(id,turn,key);
        p.Read(ctx,w);p.Read(Command(Id(),turn,key,0));p.Read(Command(id,Id(),key,0));
        p.Read(pass.Replace("CommandExecution","AgentMessage"));p.Read(pass.Replace("exec-","fake-"));
        ok(p.Commands==0&&!p.Success,"ignore wrong thread, turn, text and fake execution id");
        p.Read(fail);p.Read(fail);
        ok(p.Failures==1&&!p.Verified&&p.Consecutive==1,"deduplicate 1385 receipt");
        p.Read(pass);
        ok(!p.Verified&&p.Success&&p.Consecutive==0,"probe waits for completion");
        p.Read(end);
        ok(p.Verified,"verified 1385 retry with nonce");
        foreach(string wrong in new[]{ctx.Replace("auto_review","user"),ctx.Replace("on-request","never"),ctx.Replace("workspace-write","read-only"),""}){
            var x=new ExecutionProof(id,turn,key);
            x.Read(wrong,w);x.Read(pass);x.Read(end);
            ok(!x.Verified,"missing or changed preflight policy");
        }
        foreach(string bad in new[]{Command(id,turn,key,1),Command(id,turn,key+"x",0),pass.Replace("unified_exec_startup","other")}){
            var x=new ExecutionProof(id,turn,key);
            x.Read(ctx,w);x.Read(bad);x.Read(end);
            ok(!x.Verified,"require exact stdout, successful exit and trusted source");
        }
        var denied=new ExecutionProof(id,turn,key);
        denied.Read(ctx,w);denied.Read(fail,new Work());denied.Read(pass);denied.Read(end);
        ok(!denied.Verified,"never permits no retry after startup refusal");
        var injected=new ExecutionProof(id,turn,key);
        injected.Read(ctx,w);injected.Read(pass.Replace("Write-Output","Other"));injected.Read(end);
        ok(!injected.Verified,"nonce alone is insufficient for a different command");
        var formal=new ExecutionProof(id,turn);
        formal.Read(Command(id,Id(),key,0));formal.Read(Command(id,turn,"file mentions 1385",-1));
        ok(formal.Result(true)=="unverified"&&formal.Result(false)=="completed","probe and unrelated errors do not prove execution");
        formal.Read(fail);formal.Read(Command(id,turn,Failed,-1));formal.Read(end);formal.Read(pass);
        ok(formal.Consecutive==2&&formal.Result(true)=="blocked","finished turn with repeated 1385 remains blocked");
        var actual=new ExecutionProof(id,turn);
        actual.Read(fail);actual.Read(Command(id,turn,"42",0));actual.Read(end);
        ok(actual.Result(true)=="executed","formal command recovered");
        foreach(var s in new[]{"interrupted","failed"}){
            var x=new ExecutionProof(id,turn,key);x.Read(ctx,w);x.Read(pass);
            x.Read(s=="interrupted"?end.Replace("task_complete","turn_aborted"):end.Replace("\"task_complete\"","\"task_complete\",\"error\":{}"));
            ok(!x.Verified&&x.Result(true)==s,"probe terminal "+s);
        }
        var reader=new ReceiptReader();var lines=new List<string>();
        using(var ms=new MemoryStream()){
            byte[] bytes=Encoding.UTF8.GetBytes(new string('x',4200000)+"\n一条记录\n");
            ms.Write(bytes,0,bytes.Length-2);
            reader.Poll(ms,lines.Add);reader.Poll(ms,lines.Add);
            ok(lines.Count==0,"skip oversized and defer partial UTF8 rows");
            ms.Position=ms.Length;ms.Write(bytes,bytes.Length-2,2);
            reader.Poll(ms,lines.Add);reader.Poll(ms,lines.Add);
            ok(lines.SequenceEqual(new[]{"一条记录"}),"complete each receipt once");
        }
        string limit="北京时间07:45截止发新实验，08:30停止计算，08:40遥测截止，08:50核验";
        var now=new DateTimeOffset(2026,1,2,7,45,0,TimeSpan.FromHours(8));
        ok(!RecoverySafety.Timing(limit,now.AddSeconds(-1)).Contains("禁止补跑")&&RecoverySafety.Timing(limit,now.ToUniversalTime()).Contains("禁止补跑"),"launch cutoff inclusive in task timezone");
        ok(RecoverySafety.Timing(limit,now.AddMinutes(45)).Contains("核实计算")&&!RecoverySafety.Timing(limit,now.AddMinutes(54)).Contains("核实遥测"),"independent compute and telemetry deadlines");
        ok(RecoverySafety.Timing(limit,now.AddMinutes(55)).Contains("核实遥测")&&RecoverySafety.Timing(limit,now.AddMinutes(65)).Contains("资源释放"),"handover requires evidence");
        ok(!RecoverySafety.Timing("07:45停止新实验",now).Contains("禁止补跑")&&RecoverySafety.Timing("",now)=="","no inferred clock or invented deadline");
        string t="2026-01-02 03:04:05 ";
        foreach(var r in new[]{"executed","unverified","blocked"}){
            var rows=TrayRow.Parse(new[]{t+"接续已创建 "+Id()+" -> "+id+" read-only 1000100 B",t+"接续轮次结束 "+id+" "+r},false);
            ok(rows.Single().Result==(r=="executed"?"命令已执行":r=="blocked"?"接续受阻":"执行待核实"),"tray result "+r);
        }
        ok(TrayNotice.Problem(id,"blocked").Warning&&TrayNotice.Problem(id,"unverified").Heading=="执行待核实","separate failure and missing evidence");
    }
}
