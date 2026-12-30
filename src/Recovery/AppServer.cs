using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// The desktop may still use a local project UUID even when the app-server
// has already imported the project under a different UUID. Never guess by cwd.
static class DesktopProject {
    public const string Prefix="Guardian 接续 · ";
    public static string Notice(string title,bool confirmed){
        return title+"\n"+(confirmed?"":"可能不在原项目中。")+"点击查看会话。";
    }
    public static string Title(string name,string fallback,int sequence){
        string s=(String.IsNullOrWhiteSpace(name)?fallback:name)??"";
        s=s.Replace("\r"," ").Replace("\n"," ").Trim();
        bool generated=s.StartsWith(Prefix,StringComparison.Ordinal)&&sequence>1;
        while(s.StartsWith(Prefix,StringComparison.Ordinal))s=s.Substring(Prefix.Length).Trim();
        if(generated&&s.EndsWith(" ("+(sequence-1)+")",StringComparison.Ordinal))s=s.Substring(0,s.LastIndexOf(" (",StringComparison.Ordinal));
        if(s==""||s.StartsWith("接续因")||s.StartsWith("# Files mentioned")||s.StartsWith("<image")||Evidence.Uid(s)||System.Text.RegularExpressions.Regex.IsMatch(s,@"\A[a-f0-9]{8}\z"))
            s="未命名任务";
        if(s.Length>52)s=s.Substring(0,Char.IsHighSurrogate(s[51])?51:52);
        return Prefix+s+" ("+sequence+")";
    }
    public static string Resolve(string thread,string direct,Func<string,Obj> read){
        if(!String.IsNullOrEmpty(direct))return Evidence.Uid(direct)?direct:null;
        var assignment=Evidence.Child(read("thread-project-assignments"),thread);
        if(assignment==null)return "";
        string legacy=Evidence.Val(assignment,"projectId");
        if(Evidence.Val(assignment,"projectKind")!="local"||!Evidence.Uid(legacy))return null;
        string host=Evidence.Val(read("thread-project-membership-host-ids"),thread);
        if(host!=""&&host!="local")return null;
        var map=read("app-server-project-id-by-legacy-project-id-by-host");
        string key="local:"+Evidence.Clean(Path.GetFullPath(Evidence.Home)).TrimEnd('\\');
        if(map!=null)foreach(var pair in map){
            if(!String.Equals(pair.Key,key,StringComparison.OrdinalIgnoreCase))continue;
            string project=Evidence.Val(pair.Value as Obj,legacy);
            if(Evidence.Uid(project))return project;
        }
        return null;
    }
    public static string Find(string thread,string direct){
        try{
            string file=Path.Combine(Evidence.Home,".codex-global-state.sqlite");
            if(!String.IsNullOrEmpty(direct)||!File.Exists(file))return Resolve(thread,direct,k=>null);
            using(var db=new Db(file)){
                return Resolve(thread,direct,k=>{
                    var rows=db.Query("select case when length(value)<=2097152 then value else '' end from settings where scope='global' and key='"+k+"'");
                    return rows.Count==0?null:Evidence.Json(rows[0][0]);
                });
            }
        }catch{return null;}
    }
    public static bool Listed(Obj result,string id,string project){
        object rows;
        if(result==null||project==null||!result.TryGetValue("data",out rows)||!(rows is System.Collections.IEnumerable))return false;
        foreach(object row in (System.Collections.IEnumerable)rows){
            var t=row as Obj;
            if(Evidence.Val(t,"id")==id&&Evidence.Val(t,"projectId")==project)return true;
        }
        return false;
    }
}

// Isolated stdio transport. Neither prompts nor credentials appear in argv.
sealed partial class DesktopSession {
    readonly JavaScriptSerializer json=new JavaScriptSerializer {MaxJsonLength=16777216};
    Process process;
    StreamWriter input;
    int serial;
    string id="",turn="",finished="";
    bool followingGoal;
    readonly string backend;
    public DesktopSession(string cli,string cwd,string mode){
        backend="";
#if !TEST
        backend=WindowsSandbox.Detect(cli,cwd,mode);
        App.Record("本机 CLI 探测 "+WindowsSandbox.Report(backend));
#endif
        var psi=new ProcessStartInfo(cli,WindowsSandbox.Arg(backend)+"app-server --stdio"){
            WorkingDirectory=cwd,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        psi.EnvironmentVariables["CODEX_HOME"]=Evidence.Home;
        psi.EnvironmentVariables["RUST_LOG"]="warn,codex_http_client::client=debug,codex_http_client::request=debug,codex_core::session::turn=info";
        foreach(string key in new[]{"CODEX_INTERNAL_ORIGINATOR_OVERRIDE","CODEX_THREAD_ID","CODEX_SESSION_ID","CODEX_TOOL_CALL_ID","CODEX_APP_TOOLS_PIPE_PATH"})
            psi.EnvironmentVariables.Remove(key);
        process=new Process{StartInfo=psi};
        process.ErrorDataReceived+=delegate{};
    }
    Obj Call(string method,object args){
        input.WriteLine(json.Serialize(new {id=++serial,method=method,@params=args}));
        return Read(serial);
    }
    Obj Read(int expected){
        while(true){
            string line=process.StandardOutput.ReadLine();
            if(line==null)throw new EndOfStreamException();
            if(line.Length>16777216)throw new InvalidDataException();
            var o=json.Deserialize<Obj>(line);
            string name=Evidence.Val(o,"method");
            if(followingGoal&&name=="turn/started"){
                var data=Evidence.Child(o,"params");
                string next=Evidence.Val(Evidence.Child(data,"turn"),"id");
                if(Evidence.Val(data,"threadId")==id&&Evidence.Uid(next)&&next!=turn){
                    turn=next;finished="";
                    App.Record("Goal 自动进入下一轮 "+id);
                }
            }
            if(followingGoal&&expected==0&&finished=="completed"&&(name=="thread/goal/updated"||name=="thread/goal/cleared")){
                var data=Evidence.Child(o,"params");
                if(Evidence.Val(data,"threadId")==id&&Evidence.Val(Evidence.Child(data,"goal"),"status")!="active")return data;
            }
            if(name=="turn/completed"){
                var data=Evidence.Child(o,"params");var t=Evidence.Child(data,"turn");
                if(Evidence.Val(data,"threadId")==id&&Evidence.Val(t,"id")==turn){
                    finished=Evidence.Val(t,"status");
                    if(expected==0)return t;
                }
            }
            if(!o.ContainsKey("id"))continue;
            if(name!=""){
                // Do not answer confirmation requests on the user's behalf.
                input.WriteLine(json.Serialize(new {id=o["id"],error=new {code=-32601,message="Interactive response unavailable"}}));
                App.Blocked(id,"本机接续不能代替用户审批");continue;
            }
            if(Evidence.Val(o,"id")!=expected.ToString())continue;
            if(o.ContainsKey("error"))throw new InvalidOperationException("RPC "+expected);
            return Evidence.Child(o,"result");
        }
    }
    Obj Source(string source){
        return Evidence.Child(Call("thread/read",new {threadId=source,includeTurns=false}),"thread");
    }
    static bool Attached(Obj thread,string parent){
        return Evidence.Val(thread,"attachedToThreadId")==parent&&(parent==""||
            (Evidence.Val(thread,"forkedFromId")==parent&&Evidence.Val(thread,"threadSource")=="user"&&
             Evidence.Val(thread,"parentThreadId")==""));
    }
    string sideParent="";
    Obj Create(Work w,string project){
        var args=new Obj{{"cwd",w.Folder},{"approvalPolicy",w.Approval},{"approvalsReviewer",w.Reviewer},{"sandbox",w.Mode},{"ephemeral",false},{"threadSource","user"}};
        if(!String.IsNullOrEmpty(project))args.Add("projectId",project);
        sideParent=w.Parent;
        if(w.Side){
            var root=Source(w.Parent);
            if(!Evidence.Uid(w.Parent)||Evidence.Val(root,"id")!=w.Parent||!Attached(root,"")||
               Evidence.Val(root,"historyMode")!="paginated")throw new InvalidDataException("side parent");
            // Fork an empty view. Never fall back to copying the main conversation.
            var first=Items(Call("thread/turns/list",new {threadId=w.Parent,sortDirection="asc",limit=1,itemsView="notLoaded"}));
            string cut=first.Count==1?Evidence.Val(first[0] as Obj,"id"):"";
            if(!Evidence.Uid(cut))throw new InvalidDataException("side boundary");
            args.Add("threadId",w.Parent);args.Add("attachToSource",true);
            args.Add("excludeTurns",true);args.Add("beforeTurnId",cut);
        }
        var response=Call(w.Side?"thread/fork":"thread/start",args);
        var child=Evidence.Child(response,"thread");
        if(w.Side){
            string target=Evidence.Val(child,"id");
            if(!Attached(child,w.Parent)||!Evidence.Uid(target)||target==w.Parent||target==w.SourceId||
               Evidence.Val(child,"originator")!="codex_guardian"||
               Items(Call("thread/turns/list",new {threadId=target,limit=1,itemsView="notLoaded"})).Count!=0||
               GoalOf(target)!=null)throw new InvalidDataException("unexpected side history");
        }
        initialSandbox=Evidence.Child(response,"sandbox");
        if(Evidence.Val(response,"approvalPolicy")!=w.Approval||
           Evidence.Val(response,"approvalsReviewer")!=w.Reviewer||
           Evidence.Val(initialSandbox,"type")!=(w.Mode=="workspace-write"?"workspaceWrite":"readOnly"))
            throw new InvalidDataException("start permissions");
        return Evidence.Child(response,"thread");
    }
    bool Confirm(string project){
        if(sideParent!=""){
            if(!Attached(Source(id),sideParent))return false;
            var page=Call("thread/list",new {archived=false,attachedToThreadId=sideParent,limit=100,useStateDbOnly=true});
            foreach(Obj item in Items(page))if(Evidence.Val(item,"id")==id&&Evidence.Val(item,"attachedToThreadId")==sideParent)return true;
            return false;
        }
        if(project==null)return false;
        for(int i=0;i<4;i++){
            if(i>0)Thread.Sleep(350*i);
            var current=Source(id);
            string actual=Evidence.Val(current,"projectId");
            if(actual!=project){
                // Do not overwrite a different project selected by a user.
                if(actual!="")return false;
                if(i==0)Call("thread/metadata/update",new {threadId=id,projectId=project});
            }
            // Check a regular recent page. A targeted lookup alone can find a hidden row.
            var result=Call("thread/list",new {archived=false,limit=30,projectId=project==""?null:project,useStateDbOnly=true});
            if(DesktopProject.Listed(result,id,project))return true;
        }
        return false;
    }
    Obj GoalOf(string thread){
        var response=Call("thread/goal/get",new {threadId=thread});
        if(response==null||!response.ContainsKey("goal"))throw new InvalidDataException("missing goal state");
        return Evidence.Child(response,"goal");
    }
    Obj Prepare(Work w,string prompt,object mode,RecoveryGoal goal){
        if(goal.Stop)throw new InvalidOperationException("goal stopped");
        string text=RecoverySafety.Guide(w,prompt,DateTimeOffset.UtcNow);
        if(goal.Restore)text=RecoveryMedia.Context(text,"【原会话持续目标】\n"+goal.Objective+"\n按交接记录核实进度。保留用户限制及剩余预算，不重复已完成工作。");
        var args=w.Media.Turn(id,text,mode,goal.Objective);
        App.Record("交接输入="+w.Media.InputBytes+" B 图片="+w.Media.Sent+"/"+w.Media.Seen+
            " "+w.Media.Decision+" 编码="+w.Media.EncodedBytes+" B "+(w.Collaboration=="plan"?"计划模式":"普通模式")+" "+goal.Reason);
        return args;
    }
    void Stage(RecoveryGoal goal){
        if(goal.Restore){
            // Active goals can start a turn immediately. Stage paused, submit exactly one
            // handoff, then activate while it is running so images and context come first.
            var staged=Call("thread/goal/set",new {threadId=id,objective=goal.Objective,status="paused",tokenBudget=goal.Remaining,origin="automatic"});
            if(!goal.Matches(Evidence.Child(staged,"goal"),id,"paused"))throw new InvalidDataException("goal staging");
        }
    }
    bool CheckCli(Work w){
        string nonce=Guid.NewGuid().ToString("N");
        try{
            var reply=Call("command/exec",new {
                command=new[]{Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d","/c","echo",nonce},
                cwd=w.Folder,permissionProfile=Profile(w.Mode),timeoutMs=9000
            });
            return Evidence.Val(reply,"exitCode")=="0"&&Evidence.Val(reply,"stdout").Trim()==nonce;
        }catch(InvalidOperationException){return false;}
    }
    void Submit(Work w,string prompt,object mode,RecoveryGoal goal){
        var args=Prepare(w,prompt,mode,goal);
        Stage(goal);
        var result=Call("turn/start",args);
        turn=Evidence.Val(Evidence.Child(result,"turn"),"id");
        if(!Evidence.Uid(turn))throw new InvalidDataException();
        if(goal.Restore){
            followingGoal=true;
            var state=GoalOf(id);
            if(goal.Matches(state,id,"paused")&&finished==""&&!App.Stopping)
                Call("thread/goal/set",new {threadId=id,status="active",origin="automatic"});
            if(!goal.Matches(GoalOf(id),id,"active")){
                followingGoal=false;App.Record("Goal 未确认激活，不重复提交 "+id);
            }else App.Record("Goal 已激活并回读 "+id);
        }
    }
    void AwaitTurns(){
        while(true){
            if(finished=="")Read(0);
            App.Record("本机响应结束 "+id+" "+finished);
            if(finished=="failed")WaitForLog();
            if(!followingGoal||finished!="completed")return;
            var state=GoalOf(id);
            if(finished=="")continue;
            if(Evidence.Val(state,"status")!="active")return;
            Read(0);
        }
    }
    public void Run(Hit h,Work w,string prompt){
        try{
            string project=null;
            bool confirmed=false;
            bool desktop=DesktopRunning();
            if(w.UnsupportedApproval||(!desktop&&w.NeedsShell&&!RecoverySafety.Usable(backend))){
                App.Blocked(h.Thread,w.UnsupportedApproval?"审批设置不支持":"命令环境不可用");return;
            }
            RecoveryGoal goal;
            using(var deadline=new Timer(delegate{try{process.Kill();}catch{}},null,desktop&&ScheduleMove.Enabled?420000:110000,Timeout.Infinite)){
                Connect();
                var source=Source(h.Thread);
                if(!Attached(source,w.Parent)||Evidence.Val(source,"id")!=h.Thread)throw new InvalidDataException();
                object mode=RecoveryGoal.Mode(w,source);
                var original=GoalOf(h.Thread);
                goal=RecoveryGoal.Parse(original,h,w.Collaboration=="plan");
                if(w.Scheduled){w.PauseOnly|=goal.Stop||goal.Status=="complete";goal=new RecoveryGoal();}
                if(goal.Stop){App.Record(goal.Reason+"，不创建接续 "+h.Thread);return;}
                project=w.Side?null:DesktopProject.Find(h.Thread,Evidence.Val(source,"projectId"));
                string title=DesktopProject.Title(Evidence.Val(source,"name"),w.Title,w.Sequence);
                if(!w.Side&&project==null)App.Record("无法核实原项目，接续后请从托盘打开 "+h.Thread);
                if(App.Stopping||!MonitorLoop.Fresh(h,Evidence.Now())||!Continuation.Unchanged(w,Evidence.Inspect(h))||Evidence.TakenOver(h,w))return;
                if(!desktop&&w.NeedsShell&&!CheckCli(w)){
                    App.Blocked(h.Thread,"本机命令检查未通过，未提交任务");return;
                }
                bool pending=false;
                if(w.Scheduled||!desktop){
                    try{pending=ScheduleMove.Pending(h.Thread);}
                    catch{App.ScheduleWarning(h.Thread,"无法读取定时任务，未自动接续");return;}
                }
                if(w.Scheduled&&!pending){App.Record("定时触发已停止，跳过 "+h.Thread);return;}
                if(!desktop&&pending){
                    App.ScheduleWarning(h.Thread,"桌面端不可用，原定时任务未迁移");
                    return;
                }
                var created=Create(w,project);
                id=Evidence.Val(created,"id");
                if(!Evidence.Uid(id)||id==h.Thread)throw new InvalidDataException();
                if(w.Side&&!Confirm(project))throw new InvalidDataException("side list");
                if(App.Stopping||!MonitorLoop.Fresh(h,Evidence.Now())||!Continuation.Unchanged(w,Evidence.Inspect(h))||Evidence.TakenOver(h,w))return;
                if(json.Serialize(original)!=json.Serialize(GoalOf(h.Thread))){App.Record("目标状态已变化，停止交接 "+h.Thread);return;}
                if(desktop){
                    if(!QueueDesktop(w,prompt,mode,goal,title,project,()=>(scheduleStarted||MonitorLoop.Fresh(h,Evidence.Now()))&&
                        Continuation.Unchanged(w,Evidence.Inspect(h))&&!Evidence.TakenOver(h,w)&&
                        json.Serialize(original)==json.Serialize(GoalOf(h.Thread)),Wake))return;
                }else Submit(w,prompt,mode,goal);
                App.Record("接续已创建 "+h.Thread+" -> "+id+" "+w.Mode+" "+h.Bytes+" B");
                if(!desktop)try{
                    Call("thread/name/set",new {threadId=id,name=title});
                }catch(InvalidOperationException){App.Record("未能设置接续标题 "+id);}
                try{confirmed=Confirm(project);}catch(InvalidOperationException){}
                finally{
                    string status=w.Side?(confirmed?"原主会话侧聊已核实":"侧聊列表待核实"):!confirmed?"后台项目列表待核实":project==""?"后台未分组列表已核实":"后台原项目列表已核实";
                    App.Record(status+" "+App.Link(id));
                    App.Notify(id,title,confirmed);
                    if(confirmed&&!w.Side)App.ShowRecovered(id);
                }
            }
            if(w.Scheduled)return;
            DesktopTracking.Add(id,turn,goal.Restore,w.NeedsShell);
            if(desktop)return;
            AwaitTurns();
            if(finished=="failed")App.DelayFailure(id,turn);
            if(!confirmed&&project!=null){
                using(var timeout=new Timer(delegate{try{process.Kill();}catch{}},null,12000,Timeout.Infinite)){
                    try{
                        if(Confirm(project)){
                            App.Record((project==""?"后台未分组列表已核实 ":"后台原项目列表已核实 ")+App.Link(id));
                            App.ShowRecovered(id);
                        }else App.Record("后台项目列表仍未核实，请通过托盘打开 "+id);
                    }catch(InvalidOperationException){App.Record("无法核实后台项目列表 "+id);}
                }
            }
        }catch(Exception ex){App.Unconfirmed(h.Thread,id);App.Record("接续未确认 "+h.Thread+" -> "+id+" RPC="+serial+" "+ex.GetType().Name);}
        finally{
            try{if(input!=null)input.Close();}catch{}
            try{if(!process.WaitForExit(10000))process.Kill();}catch{}
            process.Dispose();
        }
    }
    void WaitForLog(){
        for(int i=0;i<30;i++){
            try{using(var d=new Db(Evidence.Logs)){
                if(d.Query("select id from logs where thread_id='"+id+"' and target='codex_core::session::turn' and feedback_log_body like '%turn.id="+turn+"}: Turn error:%' limit 1").Count>0)return;
            }}catch{}
            Thread.Sleep(1000);
        }
        App.Record("未确认最终错误落盘 "+id);
    }
}
