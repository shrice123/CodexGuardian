using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Collections;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// A loaded thread consumes its queue in the process that owns it. Persist the
// new thread, release that owner and enqueue once from an unloaded client.
// The desktop's wake route only resumes a nonempty queue; it does not navigate.
sealed partial class DesktopSession {
    Obj initialSandbox;
    internal static string WakeLink(string thread){
        return Evidence.Uid(thread)?"codex://threads/wake/"+thread:"";
    }
    internal static bool DesktopRunning(){
#if TEST
        return false; // Integration uses a synthetic CLI and must never invoke Windows protocols.
#else
        try{
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps",@"OpenAI.Codex_");
            int sid;using(var current=Process.GetCurrentProcess())sid=current.SessionId;
            foreach(var p in Process.GetProcessesByName("ChatGPT")){
                using(p)try{
                    if(p.SessionId!=sid)continue;
                    string exe=p.MainModule.FileName;
                    if(exe.StartsWith(root,StringComparison.OrdinalIgnoreCase)&&
                        exe.EndsWith(@"__2p2nqsd0c76g0\app\ChatGPT.exe",StringComparison.OrdinalIgnoreCase)&&
                        p.MainWindowHandle!=IntPtr.Zero)return true;
                }catch{}
            }
        }catch{}
        return false;
#endif
    }
    static void Wake(string thread){
        string link=WakeLink(thread);
        if(link=="")throw new InvalidDataException("wake id");
#if TEST
        throw new InvalidOperationException("no live desktop in fixture");
#else
        using(Process.Start(new ProcessStartInfo(link){UseShellExecute=true,WindowStyle=ProcessWindowStyle.Hidden})){}
#endif
    }
    void Connect(){
        if(!process.Start())throw new IOException();
        process.BeginErrorReadLine();
        input=new StreamWriter(process.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
        Call("initialize",new {clientInfo=new {name="codex_guardian",title="Codex Guardian",version="0.5.3"},capabilities=new {experimentalApi=true}});
        input.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
    }
    void ReleaseOwner(){
        var info=process.StartInfo;
        // A plan-mode settings notification can exceed the Windows pipe buffer.
        // Drain trailing events while the owner shuts down so it can flush.
        var stdout=process.StandardOutput;
        ThreadPool.QueueUserWorkItem(delegate{
            try{var buffer=new char[4096];while(stdout.Read(buffer,0,buffer.Length)>0){}}
            catch(IOException){}catch(ObjectDisposedException){}
        });
        input.Close();input=null;
        if(!process.WaitForExit(12000))throw new IOException("thread owner");
        process.Dispose();
        process=new Process{StartInfo=info};
        process.ErrorDataReceived+=delegate{};
        Connect();
    }
    static IList Items(Obj result){
        object values;
        if(result==null||!result.TryGetValue("data",out values)||!(values is IList))throw new InvalidDataException("page");
        return (IList)values;
    }
    IList Queue(){return Items(Call("thread/queue/list",new {threadId=id,limit=2}));}
    Obj LatestTurn(){
        var rows=Items(Call("thread/turns/list",new {threadId=id,limit=1,itemsView="notLoaded"}));
        return rows.Count==0?null:rows[0] as Obj;
    }
    internal static bool WakeDue(int index){return index==0||index==12;}
    internal static bool OwnQueue(IList page,string submission,string client){
        if(page==null||page.Count!=1||String.IsNullOrEmpty(submission)||!Evidence.Uid(client))return false;
        var row=page[0] as Obj;
        return Evidence.Val(row,"id")==submission&&Evidence.Val(row,"clientUserMessageId")==client;
    }
    // Never call turn/start as a retry, even when the enqueue response or the
    // desktop acknowledgement is lost. A second wake contains no user input.
    bool WaitForDesktop(string submission,string client,Action<string> wake){
        for(int i=0;i<34&&!App.Stopping;i++){
            var page=Queue();
            if(page.Count==0){
                var t=LatestTurn();
                turn=Evidence.Val(t,"id");
                if(Evidence.Uid(turn))return true;
            }else{
                if(!OwnQueue(page,submission,client))return false;
                if(WakeDue(i)){
                    wake(id);
                    App.Record((i==0?"已请求桌面后台接续 ":"已再次唤醒同一队列 ")+id);
                }
            }
            Thread.Sleep(i<8?250:600);
        }
        return false;
    }
    // Legacy sandboxPolicy alone is not durable across clients. A missing
    // profile can cause resume to fall back to the desktop's own defaults.
    static string Profile(string mode){
        if(mode=="workspace-write")return ":workspace";
        if(mode=="read-only")return ":read-only";
        throw new InvalidDataException("unsupported permissions");
    }
    internal static bool ValidPolicy(Obj settings,string mode,string cwd){
        Obj policy=Evidence.Child(settings,"permission_profile"),fs=Evidence.Child(policy,"file_system");
        object raw;
        if(Evidence.Val(settings,"approval_policy")!="never"||
           Evidence.Val(Evidence.Child(settings,"active_permission_profile"),"id")!=Profile(mode)||
           Evidence.Val(policy,"type")!="managed"||Evidence.Val(policy,"network")!="restricted"||
           Evidence.Val(fs,"type")!="restricted"||!fs.TryGetValue("entries",out raw)||!(raw is IList))return false;
        bool workspace=false,root=false;
        foreach(var entry in (IList)raw){
            var rule=entry as Obj;var p=Evidence.Child(rule,"path");
            string kind=Evidence.Val(p,"type")=="special"?Evidence.Val(Evidence.Child(p,"value"),"kind"):"";
            string access=Evidence.Val(rule,"access");
            if(access=="read"){if(kind=="root")root=true;continue;}
            if(access=="none")continue;
            if(access!="write"||mode!="workspace-write")return false;
            if(kind=="tmpdir"||kind=="slash_tmp")continue;
            string path=Evidence.Clean(Evidence.Val(p,"path"));
            if(Evidence.Val(p,"type")!="path"||!Path.IsPathRooted(path)||
               !String.Equals(Path.GetFullPath(path).TrimEnd('\\'),Path.GetFullPath(Evidence.Clean(cwd)).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase))return false;
            workspace=true;
        }
        return root&&workspace==(mode=="workspace-write");
    }
    bool DurablePolicy(Obj thread,Work w){
        string path=Path.GetFullPath(Evidence.Clean(Evidence.Val(thread,"path")));
        if(!path.StartsWith(Path.GetFullPath(Evidence.Sessions)+@"\",StringComparison.OrdinalIgnoreCase)||
           !path.EndsWith("-"+id+".jsonl",StringComparison.OrdinalIgnoreCase)||!Checkpoint.SafeDir(path))return false;
        using(var f=Evidence.Open(path)){
            if(f.Length>524288)return false;
            Obj settings=null;
            using(var rd=new StreamReader(f,Encoding.UTF8)){
                string line;
                while((line=rd.ReadLine())!=null){
                    if(!line.Contains("thread_settings_applied"))continue;
                    var row=Evidence.Json(line);var e=Evidence.Child(row,"payload");
                    if(Evidence.Val(row,"type")=="event_msg"&&Evidence.Val(e,"type")=="thread_settings_applied")
                        settings=Evidence.Child(e,"thread_settings");
                }
            }
            return ValidPolicy(settings,w.Mode,w.Folder);
        }
    }
    bool QueueDesktop(Work w,string prompt,object mode,RecoveryGoal goal,string title,string project,
                      Func<bool> stillValid,Action<string> wake){
        string sandbox=Evidence.Val(initialSandbox,"type");
        if(sandbox!=(w.Mode=="workspace-write"?"workspaceWrite":"readOnly"))
            throw new InvalidDataException("unexpected sandbox");
        Call("thread/name/set",new {threadId=id,name=title});
        // Setting the name first materializes the durable rollout. Settings
        // written before that point can be lost on the first resume.
        var settings=new Obj{{"threadId",id},{"approvalPolicy","never"},{"permissions",Profile(w.Mode)}};
        if(mode!=null)settings.Add("collaborationMode",mode);
        Call("thread/settings/update",settings);
        var args=Prepare(w,prompt,mode,goal);
        ReleaseOwner();
        var durable=Source(id);
        if(Evidence.Val(durable,"id")!=id||Evidence.Val(durable,"name")!=title||
           (project!=null&&Evidence.Val(durable,"projectId")!=project)||
           Queue().Count!=0||LatestTurn()!=null)
            throw new InvalidDataException("unexpected thread state");
        if(!DurablePolicy(durable,w))throw new InvalidDataException("persisted permissions");
        if(goal.Restore&&!goal.Matches(GoalOf(id),id,"paused"))throw new InvalidDataException("staged goal");
        if(App.Stopping||!stillValid()){
            // No input has been queued. Clean up only our own unchanged, empty draft.
            if(Evidence.Val(Source(id),"name")==title&&Queue().Count==0&&LatestTurn()==null)
                Call("thread/archive",new {threadId=id});
            App.Record("原任务已变化，取消接续 "+id);return false;
        }
        string client=Guid.NewGuid().ToString("D");
        var reply=Call("thread/queue/add",new {threadId=id,clientUserMessageId=client,input=args["input"]});
        var saved=Evidence.Child(reply,"queuedSubmission");
        string key=Evidence.Val(saved,"id");
        if(String.IsNullOrEmpty(key)||Evidence.Val(saved,"clientUserMessageId")!=client)
            throw new InvalidDataException("queue receipt");
        if(goal.Restore){
            if(!OwnQueue(Queue(),key,client)||!goal.Matches(GoalOf(id),id,"paused"))
                throw new InvalidDataException("queue changed");
            Call("thread/goal/set",new {threadId=id,status="active",origin="automatic"});
            if(!goal.Matches(GoalOf(id),id,"active"))throw new InvalidDataException("goal readback");
            App.Record("Goal 已激活并回读 "+id);
        }
        if(!WaitForDesktop(key,client,wake))throw new IOException("desktop pickup");
        App.Record("桌面已接收首轮 "+id+" "+turn);return true;
    }
}


// Only the desktop receives live notifications for queued threads. Observe their
// bounded local tails for tray history. This never submits or approves work.
static class DesktopTracking {
    sealed class Entry { public string Id,Turn; public bool Goal; public long Ended; }
    static readonly System.Collections.Generic.List<Entry> entries=new System.Collections.Generic.List<Entry>();
    public static void Add(string id,string turn,bool goal){
        if(!Evidence.Uid(id)||!Evidence.Uid(turn))return;
        lock(entries)entries.Add(new Entry{Id=id,Turn=turn,Goal=goal});
    }
    public static void Poll(){
        Entry[] copy;lock(entries)copy=entries.ToArray();
        foreach(var x in copy)try{
            if(Finished(x))lock(entries)entries.Remove(x);
        }catch{ /* transient database or rollout lock */ }
    }
    static bool Finished(Entry x){
        string path;
        using(var d=new Db(Evidence.State)){
            var rows=d.Query("select rollout_path from threads where archived=0 and originator='codex_guardian' and id='"+x.Id+"'");
            if(rows.Count!=1)return true;
            path=Path.GetFullPath(Evidence.Clean(rows[0][0]));
        }
        if(!path.StartsWith(Path.GetFullPath(Evidence.Sessions)+@"\",StringComparison.OrdinalIgnoreCase)||
           !path.EndsWith("-"+x.Id+".jsonl",StringComparison.OrdinalIgnoreCase)||!Checkpoint.SafeDir(path))return true;
        string[] lines;
        using(var f=Evidence.Open(path)){
            f.Position=Math.Max(0,f.Length-65536);
            using(var rd=new StreamReader(f,Encoding.UTF8))lines=rd.ReadToEnd().TrimEnd().Split('\n');
        }
        for(int i=lines.Length-1;i>=0;i--){
            if(!lines[i].Contains("event_msg"))continue;
            var row=Evidence.Json(lines[i]);
            if(Evidence.Val(row,"type")!="event_msg")continue;
            var e=Evidence.Child(row,"payload");string kind=Evidence.Val(e,"type");
            if(kind!="task_complete"&&kind!="turn_aborted"&&kind!="task_started")continue;
            string t=Evidence.Val(e,"turn_id");if(!Evidence.Uid(t))continue;
            if(t!=x.Turn){
                if(!x.Goal)return true;
                App.Record("Goal 自动进入下一轮 "+x.Id+" "+t);
                x.Turn=t;x.Ended=0;
            }
            if(kind=="task_started")return false;
            bool error=Evidence.Child(e,"error")!=null;
            if(x.Ended==0){
                App.Record("接续轮次结束 "+x.Id+" "+(kind=="turn_aborted"?"interrupted":error?"failed":"completed"));
                if(error)App.DelayFailure(x.Id,t);
                x.Ended=Evidence.Now();
            }
            return !x.Goal||error||kind=="turn_aborted"||Evidence.Now()-x.Ended>=60;
        }
        return false;
    }
}
