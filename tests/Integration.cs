using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Reflection;

// Test entrypoint only. Never linked into the distributed executable.
static class Integration {
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open(byte[] name, out IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db,byte[] sql,IntPtr cb,IntPtr arg,IntPtr err);
    static void Insert(string file,string sql){
        IntPtr h;
        if(sqlite3_open(Encoding.UTF8.GetBytes(file+"\0"),out h)!=0)throw new Exception("open");
        try{if(sqlite3_exec(h,Encoding.UTF8.GetBytes(sql+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)throw new Exception("fixture");}
        finally{sqlite3_close(h);}
    }
    static string Q(string s){return "'"+s.Replace("'","''")+"'";}
    static string id(){return Guid.NewGuid().ToString();}
    static string Add(string mode,string reuse=null,string history=null){
        long ts=Evidence.Now()-(mode=="late"?90:30);
        string a=reuse??id(),b=id(),pre="run_turn{conversation.id="+a+" turn.id="+b+"}:";
        string url="https://chatgpt.com/backend-api/codex/responses";
        string req=pre+"run_sampling_request{turn_id="+b+" model=test}:endpoint{http.method=POST api.path=\"/responses\"}: ";
        string err="unexpected status 403 Forbidden: <title>HIS Proxy Notification</title>, url: "+url;
        string begin="insert into logs (ts,ts_nanos,thread_id,process_uuid,target,feedback_log_body) values ("+ts+",123456700"+","+Q(a)+",'proc',";
        string file=Path.Combine(Evidence.Home,"sessions","test-"+a+".jsonl");
        string msg="{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"fixture\"}]}}\n";
        string end="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_complete\",\"turn_id\":\""+b+"\",\"root_turn_id\":\""+b+"\",\"completed_at\":"+ts+",\"error\":{\"message\":\""+err+"\"}}}\n";
        if(mode=="waiting")end="{\"type\":\"event_msg\",\"payload\":{\"type\":\"request_user_input\"}}\n";
        if(mode=="resumed")end+=msg;
        if(mode=="aborted")end+="{\"type\":\"event_msg\",\"payload\":{\"type\":\"turn_aborted\"}}\n";
        bool delegated=mode.StartsWith("delegated");
        if(delegated){
            string root=id(),ns=mode=="delegated-wrong-tool"?"unknown":"codex_app";
            msg="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\""+b+"\",\"root_turn_id\":\""+root+"\"}}\n"+
                "{\"type\":\"response_item\",\"payload\":{\"type\":\"function_call_output\",\"namespace\":\""+ns+"\",\"name\":\"create_thread\",\"output\":\"<codex_delegation>\\n  <source_thread_id>"+id()+"</source_thread_id>\\n  <input>fixture assignment</input>\\n</codex_delegation>\"}}\n";
            end=end.Replace("\"root_turn_id\":\""+b+"\"","\"root_turn_id\":\""+(mode=="delegated-bad-root"?id():root)+"\"");
        }
        File.WriteAllText(file,(history??msg)+end,new UTF8Encoding(false));
        Insert(Evidence.State,"insert into threads values ("+Q(a)+","+Q(file)+","+Q(Evidence.Home)+",'{}','fixture',0,"+Q(delegated?"agent_created_thread":"user")+","+Q(mode=="child"?"exec":"vscode")+","+(mode=="delegated-agent"?"'helper'":"null")+",null,null,'openai',0,'desktop')");
        string sql=begin+"'codex_http_client::request',"+Q(req+"Compressed request body with zstd pre_compression_bytes=1500000 post_compression_bytes=1000000 duration=7")+");"+
        begin+"'codex_http_client::client',"+Q(req+"Request completed method=POST url="+url+" status=403 Forbidden headers={\"server\":\"netentsec_page_push\"} version=HTTP/1.1")+");"+
        begin+"'codex_core::session::turn',"+Q(pre+" Turn error: "+err)+");";
        if(mode=="missing-size")sql=sql.Replace("post_compression_bytes","not_available");
        if(mode=="missing-title")sql=sql.Replace("HIS Proxy Notification","SECRET_TEST_PAGE");
        if(mode=="missing-server")sql=sql.Replace("netentsec_page_push","SECRET_TEST_HEADER");
        if(mode=="missing-403")sql=sql.Replace("403 Forbidden","413 Too Large");
        if(mode=="relay")Insert(Evidence.State,"update threads set originator='codex_guardian' where id="+Q(a));
        Insert(Evidence.Logs,sql);
        return sql;
    }
    static void Verify(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
    [STAThread]
    public static int Main(string[] args){
        if(args.SequenceEqual(new[]{"--desktop-check"})){
            var installed=CliFinder.Candidates().Where(x=>x.IndexOf(@"\OpenAI\Codex\bin\",StringComparison.OrdinalIgnoreCase)>=0||
                x.IndexOf(@"\WindowsApps\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            string detail;var path=CliFinder.Find(installed,out detail);
            Console.WriteLine("Desktop candidates="+installed.Length+" verified login="+(path!=null));
            Console.WriteLine(detail.Split('\r')[0]);
            return path==null?1:0;
        }
        if(args.Length>0){
            if(!args.SequenceEqual(new[]{"app-server","--stdio"}))return 3;
            Console.InputEncoding=Encoding.UTF8;
            Console.OutputEncoding=new UTF8Encoding(false);
            string line,tid=id(),turn=id(),project=id();bool ok=false;
            while((line=Console.ReadLine())!=null){
                var req=Evidence.Json(line);string method=Evidence.Val(req,"method");
                var x=Evidence.Child(req,"params");
                if(method=="initialized")continue;
                string result="{}";
                if(method=="thread/goal/get")result="{\"goal\":null}";
                if(method=="thread/read"){
                    if(Evidence.Val(x,"includeTurns")!="False")return 3;
                    result="{\"thread\":{\"id\":\""+Evidence.Val(x,"threadId")+"\",\"name\":\"执行测试\",\"projectId\":\""+project+"\"}}";
                }
                if(method=="thread/start"){
                    ok=Evidence.Val(x,"projectId")==project&&Evidence.Val(x,"sandbox")=="read-only"&&Evidence.Val(x,"approvalPolicy")=="never"&&Evidence.Val(x,"threadSource")=="user"&&Evidence.Val(x,"ephemeral")=="False";
                    result="{\"thread\":{\"id\":\""+tid+"\"},\"approvalPolicy\":\"never\",\"approvalsReviewer\":\"user\",\"sandbox\":{\"type\":\"readOnly\"}}";
                }
                if(method=="turn/start"){
                    if(!ok||Evidence.Val(x,"threadId")!=tid||!line.Contains("fixture")||!line.Contains("原会话"))return 3;
                    result="{\"turn\":{\"id\":\""+turn+"\"}}";
                }
                if(method=="thread/list"){
                    if(Evidence.Val(x,"projectId")!=project||Evidence.Val(x,"archived")!="False"||x.ContainsKey("includedThreadIds")||Evidence.Val(x,"limit")!="30")return 3;
                    result="{\"data\":[{\"id\":\""+tid+"\",\"projectId\":\""+project+"\"}]}";
                }
                Console.WriteLine("{\"id\":"+Evidence.Val(req,"id")+",\"result\":"+result+"}");
                if(method=="thread/name/set"){
                    if(Evidence.Val(x,"name")!="Guardian 接续 · 执行测试 (1)")return 3;
                    Console.WriteLine("{\"method\":\"turn/completed\",\"params\":{\"threadId\":\""+tid+"\",\"turn\":{\"id\":\""+turn+"\",\"status\":\"completed\"}}}");
                }
                if(method=="thread/list"){
                    File.WriteAllText("received.txt","OK");return 0;
                }
            }
            return 4;
        }
        string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"test-"+id());
        Directory.CreateDirectory(Path.Combine(dir,"sessions"));
        Environment.SetEnvironmentVariable("CODEX_HOME",dir);
        try{return Test(dir);}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    static int Test(string dir){
        Verify(Evidence.Home==dir,"isolated home");
        Insert(Evidence.Logs,"create table logs(id integer primary key,ts,ts_nanos,thread_id,process_uuid,target,feedback_log_body)");
        Insert(Evidence.State,"create table threads(id,rollout_path,cwd,sandbox_policy,title,archived,thread_source,source,agent_role,agent_path,attached_thread_parent_id,model_provider,created_at_ms,originator)");
        Add("old");
        int launches=0;
        var loop=new MonitorLoop();loop.Ticks=()=>(Evidence.Now()-60)*10000000L;
        loop.ActiveCli=()=>Assembly.GetExecutingAssembly().Location;
        loop.Launch=(h,w,p,c)=>{
            launches++;
            if(launches==1)Continuation.Start(h,w,p,Assembly.GetExecutingAssembly().Location);
        };
        loop.Poll(false);Verify(launches==0,"startup ignores old rows");
        Add("late");loop.Poll(false);Verify(launches==0&&loop.Pending==0,"pre-start failure written after startup ignored");
        string partial=Add("missing-size");
        Add("missing-server");Add("missing-title");Add("missing-403");
        loop.Poll(false);Insert(Evidence.Logs,partial);loop.Poll(false);
        var notices=File.ReadAllLines(Path.Combine(App.Local,"suspected.log"));
        Verify(launches==0&&notices.Length==4&&notices.All(x=>!x.Contains("SECRET")&&!x.Contains("https:")),"all partial types log only, no sensitive values or duplicates");
        loop.ActiveCli=()=>null;
        Add("valid");loop.Poll(false);Verify(launches==0,"failed self-check blocks launches");
        loop.ActiveCli=()=>Assembly.GetExecutingAssembly().Location;
        Add("waiting");Add("aborted");Add("resumed");
        loop.Poll(false);Verify(launches==0,"approval, user stop and resumed threads suppressed");
        string manual=id();
        Insert(Evidence.State,"insert into threads (id,cwd,created_at_ms,thread_source,originator,archived) values ("+Q(manual)+","+Q(Evidence.Home)+","+Evidence.Now()*1000L+",'user','desktop',0)");
        Add("valid");loop.Poll(false);Verify(launches==0,"same workspace manual takeover suppresses recovery");
        Insert(Evidence.State,"update threads set archived=1 where id="+Q(manual));
        string sql=Add("valid");loop.Poll(false);
        Verify(launches==1,"one new eligible thread");
        for(int i=0;i<60&&!File.Exists(Path.Combine(dir,"received.txt"));i++)Thread.Sleep(50);
        Verify(File.Exists(Path.Combine(dir,"received.txt")),"persistent app-server protocol, sandbox and UTF-8 input");
        Insert(Evidence.Logs,sql);loop.Poll(false);loop.Poll(false);
        Verify(launches==1,"repeated terminal event deduplicated");
        Add("child");loop.Poll(false);Verify(launches==2,"exec child also monitored");
        Add("delegated-bad-root");loop.Poll(false);Verify(launches==2,"mismatching inherited root suppressed");
        Add("delegated-wrong-tool");loop.Poll(false);Verify(launches==2,"ordinary tool output not handed off");
        Add("delegated-agent");loop.Poll(false);Verify(launches==2,"subagent excluded");
        string assignment="";
        loop.Launch=(h,w,p,c)=>{launches++;assignment=p;};
        Add("delegated");loop.Poll(false);
        Verify(launches==3&&assignment.Contains("fixture assignment")&&!assignment.Contains("<codex_delegation>"),"desktop assignment restored without wrapper");
        var w2=new Work{FromGuardian=true,PathName=Path.Combine(dir,"next.jsonl")};
        var h2=new Hit{Thread=id(),Turn=id()};
        var json=new System.Web.Script.Serialization.JavaScriptSerializer();
        Func<string,string> message=t=>json.Serialize(new {type="response_item",payload=new {type="message",role="user",content=new[]{new {type="input_text",text=t}}}})+"\n";
        string handoff=assignment;
        for(int n=1;n<=2;n++){
            h2.Thread=id();File.WriteAllText(w2.PathName,message(handoff));
            handoff=Continuation.Prompt(w2,h2);
            Verify(handoff!=null&&handoff.Contains("fixture assignment")&&handoff.Contains("连续无进展次数："+n)&&handoff.Length<assignment.Length+300,"bounded flat recovery "+n);
        }
        h2.Thread=id();File.WriteAllText(w2.PathName,message(handoff));
        Verify(Continuation.Prompt(w2,h2)==null,"repeated no-progress cycle stopped");
        File.AppendAllText(w2.PathName,message("next user step"));
        string fresh=Continuation.Prompt(w2,h2);
        Verify(fresh.Contains("next user step")&&fresh.Contains("连续无进展次数：0"),"later user turn re-arms recovery");
        string img=message("fixture").Replace("}]","},{\"type\":\"input_image\",\"image_url\":\"data:image/png;base64,"+new string('A',1200000)+"\"}]");
        File.WriteAllText(w2.PathName,img);fresh=Continuation.Prompt(w2,h2);
        Verify(fresh!=null&&fresh.Contains("fixture")&&!fresh.Contains("base64"),"large attachment removed, user text retained");
        var restart=new MonitorLoop();restart.Launch=(h,w,p,c)=>{launches++;};restart.ActiveCli=()=>"unused";
        restart.Poll(false);Insert(Evidence.Logs,sql);restart.Poll(false);
        Verify(launches==3&&restart.Pending==0,"restart skips both old and replayed failures");
        RecoveryTests.Run(dir,Verify);
        UiTests.Run(Verify);
        string sched=Path.Combine(dir,"sqlite","codex.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sched));
        string owner=id(),other=id(),dest=id();
        Insert(sched,"create table automations(id,target_thread_id,status,name,prompt,rrule,notification_policy,updated_at,next_run_nominal_at,next_run_at,last_run_at,created_at,kind,remote_host)");
        Action<string,string,string,string> addTimer=(thread,status,kind,host)=>Insert(sched,
            "insert into automations values('"+id()+"','"+thread+"','"+status+"','daily','test','FREQ=DAILY;BYHOUR=3',null,123,456,489,null,100,'"+kind+"','"+host+"')");
        addTimer(owner,"PAUSED","heartbeat","");addTimer(owner,"ACTIVE","cron","");
        addTimer(other,"ACTIVE","heartbeat","");addTimer(owner,"ACTIVE","heartbeat","remote");
        Verify(!ScheduleMove.Pending(owner)&&ScheduleMove.Pending(other),"ignore unrelated timers, manual pause, remote hosts and global cron");
        addTimer(owner,"ACTIVE","heartbeat","");
        var moving=ScheduleMove.Start(owner,dest);
        Verify(moving!=null&&moving.Count==1&&moving.Unchanged(),"read active native heartbeat only");
        ScheduleMove.SetEnabled(false);
        Verify(!moving.Unchanged()&&!ScheduleMove.Pending(owner)&&ScheduleMove.Start(owner,dest)==null,"disable cancels pending move");
        ScheduleMove.SetEnabled(true);
        Insert(sched,"update automations set status='PAUSED', updated_at=130 where target_thread_id='"+owner+"' and kind='heartbeat' and remote_host=''");
        Verify(!moving.Unchanged()&&moving.ConfirmPause()&&!ScheduleMove.Pending(owner),"source paused readback");
        Insert(sched,"update automations set updated_at=131 where target_thread_id='"+owner+"'");
        Verify(!moving.Unchanged(),"scheduler edit after pause blocks activation");
        RecoveryTests.Chain(dir,Verify,(mode,tid,history)=>Add(mode,tid,history));
        // Manual activity in this workspace must not cancel independent side chats.
        string root=id(),side=id(),sibling=id();
        Insert(Evidence.State,"insert into threads values("+Q(root)+",null,"+Q(dir)+",null,'root',0,'user','vscode',null,null,null,'openai',"+Evidence.Now()*1000L+",'Codex Desktop')");
        Action<string,string> attach=(child,parent)=>{
            Add("valid",child);
            Insert(Evidence.State,"update threads set attached_thread_parent_id="+Q(parent)+",originator='Codex Desktop' where id="+Q(child));
        };
        var sent=new List<string>();
        loop.Launch=(hit,work,prompt,cli)=>{
            Verify(work.Parent==root&&prompt.Contains("fixture"),"side root and isolated prompt");
            sent.Add(hit.Thread);
        };
        attach(side,root);attach(sibling,root);
        string internalId=id(),nested=id(),unknown=id();
        attach(internalId,root);attach(nested,side);attach(unknown,root);
        Insert(Evidence.State,"update threads set thread_source='agent_created_thread' where id="+Q(internalId));
        Insert(Evidence.State,"update threads set originator='unknown' where id="+Q(unknown));
        loop.Poll(false);loop.Poll(false);
        Verify(sent.Count==2&&sent.Contains(side)&&sent.Contains(sibling),"two siblings exactly once, exclude nested and internal chats");
        Insert(Evidence.State,"update threads set archived=1 where id="+Q(root));
        attach(id(),root);loop.Poll(false);
        Verify(sent.Count==2,"archived parent blocks side recovery");
        Verify(!Continuation.Unchanged(new Work{Parent=root},new Work{Parent=side}),"parent change cancels recovery");
        Add("valid");App.Stopping=true;loop.Poll(false);Verify(launches==3,"manual shutdown suppresses launch");
        Thread.Sleep(200);
        return 0;
    }
}
