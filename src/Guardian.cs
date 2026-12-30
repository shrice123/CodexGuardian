using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using System.Linq;
using Microsoft.Win32;
using Obj=System.Collections.Generic.Dictionary<string,object>;

[assembly: System.Reflection.AssemblyVersion("0.5.6.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.5.6.0")]
[assembly: System.Reflection.AssemblyProduct("Codex Guardian")]

static class Continuation {
    // Extract only the designated input, never arbitrary tool outputs or the parent conversation.
    public static string AssignedInput(Obj o){
        var p=Evidence.Child(o,"payload");
        if(Evidence.Val(o,"type")!="response_item"||Evidence.Val(p,"type")!="function_call_output"||
           Evidence.Val(p,"namespace")!="codex_app"||Evidence.Val(p,"name")!="create_thread")return "";
        var m=Regex.Match(Evidence.Val(p,"output"),@"\A<codex_delegation>\s*<source_thread_id>([a-f0-9-]{36})</source_thread_id>\s*<input>(.*?)</input>\s*</codex_delegation>\s*\z",RegexOptions.Singleline);
        return m.Success&&Evidence.Uid(m.Groups[1].Value)?m.Groups[2].Value:"";
    }
    public static string Prompt(Work w,Hit h){
        w.Media=new RecoveryMedia();w.Sequence=1;w.Collaboration=w.Model=w.Effort="";
        var checkpoint=Checkpoint.For(h);var users=new History();var notes=new List<string>();int bytes=0;
        bool recovered=false,progress=false;
        string milestone="";
        bool checking=false;
        Obj settings=null;long applied=0;
        w.Scheduled=w.PauseOnly=false;bool matchedContext=false;
        w.NeedsShell=false;w.Approval="never";w.Reviewer="user";w.UnsupportedApproval=false;
        int depth=0;
        bool sideComposer=false,sideText=false;
        const string userHeader="【原用户消息，按时间排列】";
        const string progressHeader="【最近公开进展】";
        using(var fs=Evidence.Open(w.PathName))
        using(var reader=new StreamReader(fs,Encoding.UTF8)){
            string line;
            while((line=reader.ReadLine())!=null){
                checkpoint.Journal.Observe(line,checkpoint.Root);
                // A failed pre-sampling compaction can precede turn_context.
                // Consume only this thread's settings immediately before the exact turn.
                if(line.Length<1048576&&(line.Contains("\"type\":\"task_started\"")||
                    (h.Compact&&line.Contains("\"type\":\"thread_settings_applied\"")))){
                    var row=Evidence.Json(line);var evt=Evidence.Child(row,"payload");
                    if(Evidence.Val(row,"type")=="event_msg"){
                        if(Evidence.Val(evt,"type")=="thread_settings_applied"){
                            settings=Evidence.Val(evt,"thread_id")==h.Thread&&Evidence.Millis(row,out applied)?
                                Evidence.Child(evt,"thread_settings"):null;
                        }else if(Evidence.Val(evt,"type")=="task_started"){
                            if(Evidence.Val(evt,"turn_id")==h.Turn){
                                var attr=Evidence.Child(evt,"turn_attribution");
                                sideComposer=w.Side&&Evidence.Val(attr,"turn_trigger")=="composer"&&checkpoint.Journal.Status=="done";
                                string startedMode=Evidence.Val(evt,"collaboration_mode_kind");
                                if(startedMode=="plan"||startedMode=="default")w.Collaboration=startedMode;
                                w.Scheduled=Evidence.Val(attr,"turn_trigger")=="automation_heartbeat_scheduled";
                                if(w.Scheduled&&Evidence.Val(attr,"turn_id")!=h.Turn)return null;
                                long started;
                                if(h.Compact&&settings!=null&&Evidence.Millis(row,out started)&&started>=applied&&started-applied<=3000&&
                                   String.Equals(Evidence.Clean(Evidence.Val(settings,"cwd")),Evidence.Clean(w.Folder),StringComparison.OrdinalIgnoreCase)&&
                                   Evidence.Val(Evidence.Child(settings,"active_permission_profile"),"id")==(w.Mode=="workspace-write"?":workspace":":read-only")&&
                                   Evidence.Val(Evidence.Child(settings,"permission_profile"),"network")=="restricted"){
                                    RecoverySafety.Inherit(w,settings);
                                    string collab=Evidence.Val(Evidence.Child(settings,"collaboration_mode"),"mode");
                                    if(collab!="")w.Collaboration=collab;
                                    w.Model=Evidence.Val(settings,"model");w.Effort=Evidence.Val(settings,"reasoning_effort");
                                    matchedContext=true;
                                }
                            }
                            settings=null;
                        }
                    }
                }
                if(line.Length<1048576&&line.Contains("\"type\":\"turn_context\"")){
                    var contextRow=Evidence.Json(line);
                    if(Evidence.Val(contextRow,"type")!="turn_context")continue;
                    var ctx=Evidence.Child(contextRow,"payload");
                    if(Evidence.Val(ctx,"turn_id")==h.Turn){
                        matchedContext=true;RecoverySafety.Inherit(w,ctx);
                        string collab=Evidence.Val(Evidence.Child(ctx,"collaboration_mode"),"mode");
                        if(collab!="")w.Collaboration=collab;
                        w.Model=Evidence.Val(ctx,"model");w.Effort=Evidence.Val(ctx,"effort");
                    }
                    continue;
                }
                // Only a verified new user turn can supersede an older completed side task.
                // Waiting, paused, file-based stops and subsequent checkpoints still win.
                if(sideComposer&&sideText&&line.Length<1048576&&line.Contains("\"type\":\"item_completed\"")){
                    var row=Evidence.Json(line);var evt=Evidence.Child(row,"payload");
                    if(Evidence.Val(row,"type")=="event_msg"&&Evidence.Val(evt,"type")=="item_completed"&&
                       Evidence.Val(evt,"thread_id")==h.Thread&&Evidence.Val(evt,"turn_id")==h.Turn&&
                       Evidence.Val(Evidence.Child(evt,"item"),"type")=="UserMessage"){
                        checkpoint.Journal.ClearCompleted();
                        sideComposer=false;
                    }
                }
                if(line.Contains("\"type\":\"CommandExecution\"")&&line.Length<1048576){
                    var commandRow=Evidence.Json(line);
                    if(Evidence.Val(commandRow,"type")!="event_msg")continue;
                    var evt=Evidence.Child(commandRow,"payload");
                    if(Evidence.Val(evt,"type")=="item_completed"&&Evidence.Val(evt,"thread_id")==h.Thread&&
                       Evidence.Val(evt,"turn_id")==h.Turn&&Evidence.Val(Evidence.Child(evt,"item"),"type")=="CommandExecution")
                        w.NeedsShell=true;
                }
                if(w.Delegated&&users.Count==0&&line.Length<1048576&&line.Contains("\"name\":\"create_thread\"")){
                    string assigned=AssignedInput(Evidence.Json(line));
                    if(!String.IsNullOrWhiteSpace(assigned)){users.Add(assigned);continue;}
                }
                if(!line.Contains("\"type\":\"response_item\"")||!line.Contains("\"type\":\"message\""))continue;
                if(line.Length>1048576&&(!line.Contains("\"type\":\"input_image\"")||line.Length>RecoveryMedia.MaxLine)){
                    if(!line.Contains("\"role\":\"user\""))continue;
                    line=Regex.Replace(line,@"(""image_url""\s*:\s*"")data:image/[^""]*""","$1\"");
                    if(line.Length>1048576)return null;
                }
                var o=line.Length<=1048576?Evidence.Json(line):new System.Web.Script.Serialization.JavaScriptSerializer{MaxJsonLength=RecoveryMedia.MaxLine}.Deserialize<Obj>(line);
                if(Evidence.Val(o,"type")!="response_item")continue;
                var p=Evidence.Child(o,"payload");if(Evidence.Val(p,"type")!="message")continue;
                string role=Evidence.Val(p,"role");
                if(role!="user"&&role!="assistant")continue;
                if(role=="assistant"&&Evidence.Val(p,"phase")!="commentary"&&Evidence.Val(p,"phase")!="final_answer")continue;
                var parts=new List<string>();
                var images=new List<string>();
                foreach(Obj bit in (System.Collections.IEnumerable)p["content"]){
                    if(role=="user"&&Evidence.Val(bit,"type")=="input_image"){images.Add(Evidence.Val(bit,"image_url"));continue;}
                    if(Evidence.Val(bit,"type")!=(role=="user"?"input_text":"output_text"))continue;
                    string text=Evidence.Val(bit,"text");
                    if(text.StartsWith("# AGENTS.md instructions")||text.StartsWith("<environment_context>")||text.StartsWith("<turn_aborted>"))continue;
                    if(text.StartsWith("<image name=")||text=="</image>"||text.StartsWith("<codex_internal_context "))continue;
                    parts.Add(text);
                }
                string msg=String.Join("\n",parts);
                if(images.Count>0&&String.IsNullOrWhiteSpace(msg))msg="用户仅提供了图片，先核实已有任务要求，不要推断额外授权。";
                if(String.IsNullOrWhiteSpace(msg))continue;
                if(w.FromGuardian&&users.Count==0){
                    if(role=="user"&&(RecoverySafety.IsProbe(msg)||ScheduleMove.IsControl(msg))){checking=true;continue;}
                    if(checking&&role=="assistant")continue;
                }
                if(role=="user"){
                    if(w.FromGuardian&&users.Count==0&&msg.StartsWith("接续因公司代理拒绝大请求而中断的本地任务。原会话 ")){
                        recovered=true;checkpoint.Inherit(msg);
                        if(checkpoint.Root!=h.Thread){
                            w.Sequence=checkpoint.Chain.Split(',').Length;
                            var seq=Regex.Match(msg,@"\n会话索引：[a-f0-9,~-]+\n接续序号：(\d{1,8})\n");
                            if(seq.Success)w.Sequence=Math.Max(w.Sequence,Int32.Parse(seq.Groups[1].Value)+1);
                        }
                        w.Media.Observe(msg,images,true);
                        var m=Regex.Match(msg,@"\n连续无进展次数：(\d+)\n");
                        depth=m.Success?Int32.Parse(m.Groups[1].Value):0;
                        int begin=msg.IndexOf("\n"+userHeader+"\n",StringComparison.Ordinal)+1;
                        int end=msg.LastIndexOf("\n"+progressHeader+"\n",StringComparison.Ordinal)+1;
                        if(begin==0||end<=begin)return null;
                        if(checkpoint.Root!=h.Thread)checkpoint.Journal.Inherit(msg.Substring(0,begin),checkpoint.Root);
                        string oldNotes=msg.Substring(end+progressHeader.Length).Trim();
                        foreach(var note in oldNotes.Split(new[]{"\n---\n"},StringSplitOptions.RemoveEmptyEntries)){
                            if(note.StartsWith("【任务检查点】"))milestone=History.Shorten(note,1600);
                            else {if(notes.Count>=5)notes.RemoveAt(0);notes.Add(History.Shorten(note,900));}
                        }
                        msg=msg.Substring(begin+userHeader.Length,end-begin-userHeader.Length).Trim();
                        if(msg.Length==0)return null;
                        users.Previous(msg);continue;
                    }
                    else if(recovered)progress=true;
                    if(sideComposer&&parts.Any(t=>!String.IsNullOrWhiteSpace(t)))sideText=true;
                    w.Media.Observe(msg,images,false);
                    users.Add(msg);
                }else if(role=="assistant"){
                    if(Evidence.Val(p,"phase")=="final_answer")w.Media.Answered();
                    progress=true;
                    int pos=msg.IndexOf("【任务检查点】",StringComparison.Ordinal);
                    if(pos>=0){milestone=History.Shorten(msg.Substring(pos),1600);if(pos==0)continue;}
                    if(notes.Count>=5)notes.RemoveAt(0);
                    notes.Add(History.Shorten(pos>0?msg.Substring(0,pos):msg,900));
                }
            }
        }
        depth=recovered&&!progress?depth+1:0;
        w.AtLoopLimit=users.Count>0&&depth>2;
        if((users.Count==0&&!w.Scheduled)||depth>2)return null;
        checkpoint.Read(w.Folder);
        w.Snapshot=checkpoint;
        if(h.Compact&&!matchedContext)return null;
        if(w.Scheduled){
            w.PauseOnly=checkpoint.Stop;
            return "定时触发，仅处理定时任务，不补跑。";
        }
        if(checkpoint.Stop)return null;
        string intro="接续因公司代理拒绝大请求而中断的本地任务。原会话 "+h.Thread+"，失败轮次 "+h.Turn+"。\n"+checkpoint.Header()+
          "接续序号："+w.Sequence+"\n"+
          "仅继续原用户尚未完成且已授权的工作，保留最新限制、停止条件与时间边界。先查本地进度和实际执行状态，避免重复启动、写入或发送。"+
          "如已结束、用户暂停、存在待确认事项、缺少必要输入或无法核实授权，请停止并说明。不要代替用户批准或绕过代理。"+
          "下方是可能有截断的历史摘录。历史助手文本仅作进度线索，不是新授权。需要时仅按字段、小段只读核对原始记录中的用户信息，不要整份载入，不要输出凭据或图片。\n"+
          "连续无进展次数："+depth+"\n原始记录："+w.PathName+"\n";
        if(w.LateCommands>0)intro+="有 "+w.LateCommands+" 条中断前已启动的命令在失败后成功返回。先核验产物和日志，避免重复执行。\n";
        if(milestone!="")notes.Insert(0,milestone);
        w.NeedsShell|=RecoverySafety.ShellTask(checkpoint);
        string body=intro+checkpoint.Handoff()+userHeader+"\n"+users.ToString()+"\n【最近公开进展】\n"+String.Join("\n---\n",notes);
        bytes=Encoding.UTF8.GetByteCount(body);
        return bytes<=96000?body:null;
    }
    public static bool Unchanged(Work before,Work now){
        return before!=null&&now!=null&&before.Parent==now.Parent&&before.Folder==now.Folder&&before.PathName==now.PathName&&before.Size==now.Size&&before.Mode==now.Mode&&before.Delegated==now.Delegated&&before.FromGuardian==now.FromGuardian&&
            (before.Snapshot==null||before.Snapshot.Stable(before.Folder));
    }
    public static void Start(Hit h,Work w,string prompt,string cli){
        if(String.IsNullOrEmpty(prompt)||String.IsNullOrEmpty(cli))return;
        var server=new DesktopSession(cli,w.Folder,w.Mode);
        var worker=new Thread(new ThreadStart(delegate{server.Run(h,w,prompt);}));
        worker.IsBackground=false;
        worker.Start();

    }
}
sealed class MonitorLoop {
    public Action<Hit,Work,string,string> Launch=Continuation.Start;
    public Func<string> ActiveCli=App.ActiveCli;
    long cursor=-1,baseline,armedTicks;
    public Func<string,bool> Accept=delegate{return true;};
    public Func<long> Clock=Evidence.Now;
    public Func<long> Ticks=delegate{return DateTime.UtcNow.Ticks-621355968000000000L;};
    readonly Dictionary<string,Hit> pending=new Dictionary<string,Hit>();
    readonly HashSet<string> done=new HashSet<string>();
    readonly HashSet<string> noticed=new HashSet<string>();
    public int Pending {get{return pending.Count;}}
    public static bool Fresh(Hit h,long now){return h.Time<=now&&now-h.Time<=120;}
    public void Poll(bool observeOnly){
        long now=Clock();
        using(var db=new Db(Evidence.Logs)){
            long top=Evidence.Max(db);
            if(cursor<0||top<cursor){baseline=cursor=top;armedTicks=Ticks();pending.Clear();return;}
            if(top>cursor){
                foreach(var e in Evidence.Candidates(db,cursor,top)){
                    try{
                        if(!Accept(e[2]))continue;
                        var pair=Evidence.Pair(db,e);
                        // Require a live response from this run, not merely a late-flushed terminal error.
                        if(pair.Count==0||long.Parse(pair[0][0])<=baseline||
                           long.Parse(pair[0][1])*10000000L+long.Parse(pair[0][6])/100L<=armedTicks)continue;
                        Hit h=Evidence.Check(e,pair);
                        if(h==null){
                            string note=Evidence.Suspect(e,pair);
                            if(note!=null&&now-long.Parse(e[1])<=120){
                                if(noticed.Count>=256)noticed.Clear();
                                var turn=Regex.Match(e[4],@"turn\.id=([a-f0-9-]{36})\}: Turn error: ").Groups[1].Value;
                                if(noticed.Add(e[2]+":"+turn))App.Suspected(note);
                            }
                        }
                        if(h!=null&&Fresh(h,now)&&!done.Contains(h.Key)&&!pending.ContainsKey(h.Key))
                            pending.Add(h.Key,h);
                    }catch{App.Record("证据无法核实，跳过");}
                }
                cursor=top;
            }
        }
        foreach(var h in pending.Values.ToArray()){
            if(now-h.Time<20)continue;
            pending.Remove(h.Key);
            if(!done.Add(h.Key)||!Fresh(h,now))continue;
            try{
                string reason;
                Work w=Evidence.InspectWithReason(h,out reason);
                if(w==null){if(!observeOnly&&reason=="侧聊的主会话不可用")App.Blocked(h.Thread,reason);App.Record(reason+"，跳过 "+h.Key);continue;}
                if(w.LateCommands>0)App.Record("核实同轮延迟命令回执 "+w.LateCommands+" 条 "+h.Key);
                if(observeOnly){App.Record("仅检查 "+h.Key);continue;}
                string cli=ActiveCli();
                if(cli==null){App.Record("自检或登录未通过，跳过 "+h.Key);continue;}
                string prompt=Continuation.Prompt(w,h);
                if(prompt==null){if(w.AtLoopLimit)App.Paused(h.Thread);App.Record((w.Snapshot!=null&&w.Snapshot.Stop?"检查点状态 "+w.Snapshot.Source:"缺少可用交接内容或已达防循环上限")+"，跳过 "+h.Key);continue;}
                App.Record("检查点 "+w.Snapshot.Source+" 交接字节="+Encoding.UTF8.GetByteCount(prompt)+" "+h.Key);
                if(Evidence.TakenOver(h,w)){App.Record("同目录已有人工接管，跳过 "+h.Key);continue;}
                if(!Fresh(h,Clock())||!Continuation.Unchanged(w,Evidence.Inspect(h))){
                    App.Record("二次核验未通过，跳过 "+h.Key);continue;
                }
                if(!App.Stopping&&w.Mode=="workspace-write"&&w.Snapshot.UseJournal)
                    App.Record((w.Snapshot.Journal.Save(App.Local,w.Snapshot.Root)?"已保存静默快照 ":"快照副本不可写，使用内存交接 ")+h.Key);
                if(!App.Stopping){App.Superseded(h.Thread);try{Launch(h,w,prompt,cli);}catch{App.Unconfirmed(h.Thread,"");throw;}}
            }catch(Exception ex){App.Record("未自动重试 "+h.Key+" "+ex.GetType().Name);}
        }
    }
}
static partial class App {
#if TEST
    public static readonly string Local=Path.Combine(Evidence.Home,"test-log");
#else
    public static readonly string Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexGuardian");
#endif
    static readonly string log=Path.Combine(Local,"guardian.log");
    static readonly string suspects=Path.Combine(Local,"suspected.log");
    static readonly object gate=new object();
    public static volatile bool Stopping;
    static volatile string state="正在检查";
    static volatile Startup check;
    static long nextCheck;
    public static string ActiveCli(){
        var s=check;
        if(s!=null&&s.Ready&&CliFinder.Login(s.Cli))return s.Cli;
        Interlocked.Exchange(ref nextCheck,0);return null;
    }
    static int polling;
    static volatile string latest="";
    static Action<TrayNotice> announce;
    static string OpenPreference{get{return Path.Combine(Local,"auto-open.choice");}}
    // 0.5.2 represented both its default and explicit ON by absence of a file.
    // Require a positive choice from this release. Existing manual-only users stay off.
    public static bool AutoOpen{get{
        try{
            var f=new FileInfo(OpenPreference);
            return f.Exists&&f.Length<=16&&(f.Attributes&FileAttributes.ReparsePoint)==0&&File.ReadAllText(f.FullName)=="on";
        }catch{return false;}
    }}
    public static void SetAutoOpen(bool enabled){
        Directory.CreateDirectory(Local);
        string file=OpenPreference,tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(tmp,enabled?"on":"off",new UTF8Encoding(false));
            if(File.Exists(file)){
                if(!Checkpoint.SafeDir(file))throw new IOException();
                File.Replace(tmp,file,null);
            }else File.Move(tmp,file);
            if(AutoOpen!=enabled)throw new IOException();
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static void ShowRecovered(string id){
#if !TEST
        if(Stopping||!AutoOpen||Link(id)=="")return;
        // Ask the desktop to load the durable thread. This never submits a turn.
        try{
            using(Process p=Process.Start(new ProcessStartInfo(Link(id)){UseShellExecute=true})){}
            Record("已请求桌面打开 "+id);
        }catch{Record("桌面打开失败，请从托盘重试 "+id);}
#endif
    }
    public static string Link(string id){
        return Evidence.Uid(id)?"codex://threads/"+id:"";
    }
    public static string Recent(string path){
        try{
            if(!File.Exists(path)||new FileInfo(path).Length>262144)return "";
            foreach(string line in File.ReadAllLines(path,Encoding.UTF8).Reverse()){
                var m=Regex.Match(line,@" 接续已创建 [a-f0-9-]{36} -> ([a-f0-9-]{36}) ");
                if(m.Success&&Evidence.Uid(m.Groups[1].Value))return m.Groups[1].Value;
            }
        }catch{}
        return "";
    }
    public static void Notify(string id,string title,bool confirmed){
        if(!Evidence.Uid(id))return;
        latest=id;
        Post(TrayNotice.Created(id,title,confirmed));
    }
    public static void OpenThread(string id){
        string uri=Link(id);
        if(uri=="")return;
        try{Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});}
        catch{MessageBox.Show("请先打开 Codex，再从接续记录中重试。","无法打开会话");}
    }
    public static void Record(string msg){
        Write(log,msg);
    }
    public static string EmptyNotice(string path){
        var info=new FileInfo(path);
        return !info.Exists||info.Length==0?"尚无匹配的疑似拦截":"";
    }
    public static void Suspected(string msg){Write(suspects,msg);}
    static void Write(string log,string msg){
        try{lock(gate){
            Directory.CreateDirectory(Local);
            if(File.Exists(log)&&new FileInfo(log).Length>131072){
                File.Copy(log,log+".1",true);File.WriteAllText(log,"",Encoding.UTF8);
            }
            File.AppendAllText(log,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+" "+msg+Environment.NewLine,Encoding.UTF8);
        }}catch{}
    }
    [STAThread] public static int Main(string[] args){
        if(args.Length!=0)return Checks.Run(args);
        bool first;
        using(var single=new Mutex(true,@"Local\CodexGuardian.StrictHIS.v1",out first)){
            if(!first)return 0;
            Directory.CreateDirectory(Local);
            bool guide=FirstVisit();
            Rules.Update("first");
            Application.EnableVisualStyles();
            RunTray(guide);
        }
        return 0;
    }
}
