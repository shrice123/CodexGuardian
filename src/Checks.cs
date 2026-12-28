using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Text;
using System.Runtime.InteropServices;

static class Checks {
    static StringBuilder report=new StringBuilder();
    static int cases;
    static void Assert(bool pass,string name){
        if(!pass)throw new Exception("FAIL "+name);
        report.AppendLine("PASS "+name);cases++;
    }
    static void Tests(){
        string thread=Guid.NewGuid().ToString(),turn=Guid.NewGuid().ToString();
        string prefix="run_turn{conversation.id="+thread+" turn.id="+turn+"}:";
        string request=prefix+"run_sampling_request{turn_id="+turn+" model=m}:endpoint{http.method=POST api.path=\"/responses\"}: ";
        string url="https://chatgpt.com/backend-api/codex/responses";
        string failure="unexpected status 403 Forbidden: <title>HIS Proxy Notification</title>, url: "+url;
        string[] e={"33","100",thread,"proc",prefix+" Turn error: "+failure};
        string[] r={"32","100",thread,"proc",request+"Request completed method=POST url="+url+" status=403 Forbidden headers={\"server\": \"netentsec_page_push\"} version=HTTP/1.1","codex_http_client::client"};
        string[] q={"31","99",thread,"proc",request+"Compressed request body with zstd pre_compression_bytes=1400000 post_compression_bytes=1000000 compression_duration_ms=3","codex_http_client::request"};
        var pair=new List<string[]>{r,q};
        var h=Evidence.Check(e,pair);
        Assert(h!=null&&h.Bytes==1000000,"exact threshold");
        string compact=prefix+"run_pre_sampling_compact:run_auto_compact{reason=ContextLimit phase=PreTurn}:endpoint{http.method=POST api.path=\"/responses\"}: ";
        string[] ec=(string[])e.Clone(),rc=(string[])r.Clone(),qc=(string[])q.Clone();
        ec[4]=prefix+" Failed to run pre-sampling compact";rc[4]=r[4].Replace(request,compact);qc[4]=q[4].Replace(request,compact);
        var compactPair=new List<string[]>{rc,qc};
        var ch=Evidence.Check(ec,compactPair);
        string end="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\""+turn+"\",\"root_turn_id\":\""+turn+
            "\",\"completed_at\":100,\"error\":{\"message\":\"Error running remote compact task: "+failure+"\"}}}";
        Assert(ch!=null&&ch.Compact&&Evidence.Terminal(end,ch),"verified pre-turn compact");
        Assert(!Evidence.Terminal(end.Replace("HIS Proxy Notification","Forbidden"),ch)&&
            !Evidence.Terminal(end.Replace(turn,thread),ch)&&!Evidence.Terminal(end.Replace("Error running remote compact task: ",""),ch),
            "compact needs same terminal gateway failure");
        Assert(Evidence.Check(ec,pair)==null&&Evidence.Check(e,compactPair)==null,"compact path cannot cross match");
        qc[4]=qc[4].Replace("1000000","999999");
        Assert(Evidence.Check(ec,compactPair)==null,"compact below threshold");
        Assert(Evidence.Suspect(e,pair)==null,"strict hit is not a partial match");
        Action<string[],string,string> partial=(row,value,expected)=>{
            string old=row[4];row[4]=value;
            try{
                string note=Evidence.Suspect(e,pair);
                Assert(Evidence.Check(e,pair)==null&&note!=null&&note.Contains("未满足="+expected)&&
                    !note.Contains(thread)&&!note.Contains(turn)&&!note.Contains(url)&&!note.Contains("SECRET"),"log only "+expected);
            }finally{row[4]=old;}
        };
        partial(q,q[4].Replace("1000000","999999"),"Size");
        partial(q,q[4].Replace("post_compression_bytes","hidden"),"Size");
        partial(e,e[4].Replace("HIS Proxy Notification","SECRET"),"HIS");
        partial(r,r[4].Replace("netentsec_page_push","SECRET"),"Server");
        Assert(Evidence.Suspect(e,new List<string[]>{r}).Contains("Bytes=未知"),"absent size row");
        Assert(Evidence.Suspect(e,new List<string[]>{q}).Contains("未满足=Server"),"absent header row");
        string es=e[4],rs=r[4];
        e[4]=es.Replace("403 Forbidden","413 Too Large");r[4]=rs.Replace("403 Forbidden","413 Too Large");
        Assert(Evidence.Check(e,pair)==null&&Evidence.Suspect(e,pair).Contains("未满足=403"),"non-403 never launches");
        e[4]=es.Replace("HIS Proxy Notification","other");r[4]=rs.Replace("netentsec_page_push","other");
        Assert(Evidence.Suspect(e,pair)==null,"two signals ignored");
        e[4]=es;r[4]=rs.Replace("403 Forbidden","200 OK");
        Assert(Evidence.Suspect(e,pair)==null,"no suspect after success");
        r[4]=rs;
        string info;
        var attempted=new List<string>();
        string best=CliFinder.Select(new[]{"untrusted","bad-version","logged-out","ok"},p=>p!="untrusted",
            p=>{attempted.Add(p);return p=="bad-version"?"":"1.0";},p=>p=="ok",out info);
        Assert(best=="ok"&&attempted.SequenceEqual(new[]{"bad-version","logged-out","ok"}),"CLI fallback skips unknown publisher, broken and logged-out candidates");
        Assert(CliFinder.Select(new string[0],p=>true,p=>"1.0",p=>true,out info)==null,"no CLI");
        Assert(CliFinder.Select(new[]{"a"},p=>true,p=>"1.0",p=>false,out info)==null,"login absent");
        Assert(!CliFinder.Signed(System.Reflection.Assembly.GetExecutingAssembly().Location),"untrusted executable not accepted as CLI");
        Action<string[],int,string,string> negative=(row,i,value,label)=>{
            string old=row[i];row[i]=value;
            try{Assert(Evidence.Check(e,pair)==null,label);}finally{row[i]=old;}
        };
        negative(q,4,q[4].Replace("1000000","999999"),"compressed size below threshold");
        negative(q,4,q[4].Replace("post_compression_bytes","other"),"only raw size");
        negative(r,4,r[4].Replace("netentsec_page_push","other"),"wrong proxy");
        negative(e,4,e[4].Replace("HIS Proxy Notification","other"),"wrong error title");
        negative(r,4,r[4].Replace("403 Forbidden","200 OK"),"succeeded after retry");
        negative(r,4,r[4].Replace(url,"https://localhost/"),"unrelated endpoint");
        negative(q,4,q[4].Replace(turn,Guid.NewGuid().ToString()),"different turn");
        negative(q,2,Guid.NewGuid().ToString(),"different chat");
        negative(r,3,"another","different process");
        negative(q,1,"10","stale HTTP event");
        negative(q,0,"34","out of order");
        negative(e,4,prefix+" waiting for approval","approval pending");
        negative(e,4,prefix+" connection timeout","network timeout");
        negative(e,4,prefix+" interrupted","manual interrupt");
        Assert(Evidence.Check(e,new List<string[]>())==null,"missing HTTP pair");
        string line="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\""+turn+"\",\"root_turn_id\":\""+turn+"\",\"completed_at\":100,\"error\":{\"message\":\""+failure+"\"}}}";
        Assert(Evidence.Terminal(line,h),"terminal failure confirmed");
        foreach(var type in new[]{"turn_aborted","user_message","task_started","request_user_input","exec_approval_request","agent_message"})
            Assert(!Evidence.Terminal(line.Replace("task_complete",type),h),"last event "+type);
        Assert(!Evidence.Terminal(line.Replace(turn,Guid.NewGuid().ToString()),h),"another terminal turn");
        Assert(!Evidence.Terminal(line.Replace("HIS Proxy Notification","other"),h),"no final HIS error");
        Assert(!MonitorLoop.Fresh(h,221),"no old backlog");
        Assert(!Continuation.Unchanged(new Work{Size=1},new Work{Size=2}),"rollout appended");
        Assert(!Continuation.Unchanged(new Work(),null),"archived or no longer eligible");
        report.AppendLine("Tests="+cases);
    }
    static void Audit(){
        using(var db=new Db(Evidence.Logs)){
            var all=Evidence.Candidates(db,0,Evidence.Max(db));
            int found=0,partial=0;
            foreach(var e in all){
                var pair=Evidence.Pair(db,e);var hit=Evidence.Check(e,pair);
                if(hit==null){if(Evidence.Suspect(e,pair)!=null)partial++;continue;}
                Work w=Evidence.Inspect(hit);
                if(hit.Compact&&w==null)continue;
                found++;
                report.AppendLine("Recorded match "+hit.Thread.Substring(0,8)+" size="+hit.Bytes+" latest-failure="+(w!=null)+" eligible-handoff="+(w!=null&&MonitorLoop.Fresh(hit,Evidence.Now())&&Continuation.Prompt(w,hit)!=null&&(!w.Scheduled||ScheduleMove.Pending(hit.Thread))));
            }
            report.AppendLine("Recorded candidates="+all.Count+" matches="+found+" suspects="+partial+" launched=0");
        }
    }
    public static int Run(string[] args){
        if(args.Length!=1||!(new[]{"--test","--audit","--measure","--check"}).Contains(args[0]))return 2;
        int result=0;
        try{
            if(args[0]=="--check"){
                var s=Startup.Check();report.AppendLine(s.Details);
                if(!s.Ready)result=1;
            }
            if(args[0]=="--test")Tests();
            if(args[0]=="--audit")Audit();
            if(args[0]=="--measure"){
                using(var icon=new System.Windows.Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Shield})
                using(var menu=new System.Windows.Forms.ContextMenuStrip()){
                    menu.Items.Add("Monitor");menu.Items.Add("Actions");menu.Items.Add("Exit");
                    var loop=new MonitorLoop();loop.Poll(true);
                    var p=Process.GetCurrentProcess();TimeSpan cpu=p.TotalProcessorTime;
                    var clock=Stopwatch.StartNew();
                    for(int i=0;i<6;i++){Thread.Sleep(10000);loop.Poll(true);}
                    p.Refresh();
                    report.AppendLine("polls=6 wall_ms="+clock.ElapsedMilliseconds+" cpu_ms="+(p.TotalProcessorTime-cpu).TotalMilliseconds+" working_KiB="+(p.WorkingSet64/1024)+" private_KiB="+(p.PrivateMemorySize64/1024)+" launched=0");
                }
            }
        }catch(Exception ex){result=1;report.AppendLine(ex.ToString());}
        try{File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,args[0].Substring(2)+".txt"),report.ToString(),Encoding.UTF8);}
        catch{return 3;}
        return result;
    }
}
