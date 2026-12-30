using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Linq;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// Windows 10/11 built-in SQLite. Read-only, short connections, no transaction held between polls.
sealed class Db : IDisposable {
    const string lib="winsqlite3.dll";
    [DllImport(lib)] static extern int sqlite3_open_v2(byte[] name, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(lib)] static extern int sqlite3_close(IntPtr db);
    [DllImport(lib)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
    [DllImport(lib)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int size,out IntPtr st,IntPtr tail);
    [DllImport(lib)] static extern int sqlite3_step(IntPtr st);
    [DllImport(lib)] static extern int sqlite3_column_count(IntPtr st);
    [DllImport(lib)] static extern IntPtr sqlite3_column_text16(IntPtr st,int n);
    [DllImport(lib)] static extern int sqlite3_finalize(IntPtr st);
    IntPtr handle;
    public Db(string file) {
        if(!File.Exists(file)) throw new FileNotFoundException();
        int rc=sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out handle,1,IntPtr.Zero);
        if(rc!=0){ Dispose(); throw new IOException("DB open "+rc); }
        sqlite3_busy_timeout(handle,150);
    }
    public void Dispose(){ if(handle!=IntPtr.Zero){sqlite3_close(handle);handle=IntPtr.Zero;} }
    public List<string[]> Query(string query) {
        IntPtr stmt;
        int rc=sqlite3_prepare_v2(handle,Encoding.UTF8.GetBytes(query+"\0"),-1,out stmt,IntPtr.Zero);
        if(rc!=0) throw new IOException("DB prepare "+rc);
        var list=new List<string[]>();
        try{
            while((rc=sqlite3_step(stmt))==100){
                string[] row=new string[sqlite3_column_count(stmt)];
                for(int i=0;i<row.Length;i++)row[i]=Marshal.PtrToStringUni(sqlite3_column_text16(stmt,i))??"";
                list.Add(row);
            }
            if(rc!=101)throw new IOException("DB read "+rc);
            return list;
        }finally{sqlite3_finalize(stmt);}
    }
}
sealed class Hit {
    public bool Compact; public string Thread,Turn,Process; public long Id,Time,Bytes;
    public string Key {get{return Thread+"-"+Turn;}}
}
sealed class Work {
    public RecoveryMedia Media=new RecoveryMedia();
    public string Approval="never",Reviewer="user";
    public bool Scheduled,PauseOnly,NeedsShell,UnsupportedApproval; public string SourceId="",Parent="";
    public bool Side {get{return Parent!="";}}
    public int Sequence=1, LateCommands;
    public bool AtLoopLimit;
    public string Collaboration="",Model="",Effort="";
    public string PathName,Folder,Mode,Title; public long Size; public bool Delegated,FromGuardian;public Checkpoint Snapshot;
}
static class Evidence {
    static Evidence(){}
    public static readonly string Home=Environment.GetEnvironmentVariable("CODEX_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
    public static string Logs=Path.Combine(Home,"logs_2.sqlite"),State=Path.Combine(Home,"state_5.sqlite");
    public static string Sessions=Path.Combine(Home,"sessions");
    const string endpoint="https://chatgpt.com/backend-api/codex/responses";
    public const string err="unexpected status 403 Forbidden: ";
    const string marker="<title>HIS Proxy Notification</title>";
    public static string Val(Obj o,string k){
        object x;return o!=null&&o.TryGetValue(k,out x)&&x!=null?x.ToString():"";
    }
    public static Obj Child(Obj o,string k){object v;return o!=null&&o.TryGetValue(k,out v)?v as Obj:null;}
    public static Obj Json(string s){return new JavaScriptSerializer().Deserialize<Obj>(s);}
    public static string Clean(string path){return path.StartsWith(@"\\?\",StringComparison.Ordinal)?path.Substring(4):path;}
#if TEST
    public static long ReplayTime=0;
#endif
    public static long Now(){
#if TEST
        if(ReplayTime!=0)return ReplayTime;
#endif
        return (DateTime.UtcNow.Ticks-621355968000000000L)/10000000L;
    }
    public static long Max(Db d){return long.Parse(d.Query("select coalesce(max(id),0) from logs")[0][0]);}
    public static bool Uid(string s){Guid g;return Guid.TryParseExact(s,"D",out g)&&g!=Guid.Empty;}
    static bool Proxy(string e){return e.StartsWith(err,StringComparison.Ordinal)&&e.Contains(marker)&&e.EndsWith(", url: "+endpoint,StringComparison.Ordinal);}
    public static List<string[]> Candidates(Db db,long from,long to){
        return db.Query("select id,ts,thread_id,process_uuid,feedback_log_body from logs where id>"+from+" and id<="+to+
            " and target='codex_core::session::turn' and (feedback_log_body like '%}: Turn error: unexpected status 403 Forbidden:%' or feedback_log_body like '%}: Turn error: unexpected status %HIS Proxy Notification%' or feedback_log_body like '%}: Failed to run pre-sampling compact') order by id");
    }
    // Never correlate across turns, origins or transport attempts. Retain the nearest pair only.
    public static List<string[]> Pair(Db db,string[] row){
        if(!Uid(row[2]))return new List<string[]>();
        long n=long.Parse(row[0]),t=long.Parse(row[1]);
        return db.Query("select id,ts,thread_id,process_uuid,feedback_log_body,target,ts_nanos from logs where thread_id='"+row[2]+"' and id<"+n+
          " and ts between "+(t-60)+" and "+t+" and target in ('codex_http_client::request','codex_http_client::client') order by id desc limit 2");
    }
    // Diagnostic-only. Never constructs a Hit or supplies an action to the launch queue.
    public static string Suspect(string[] e,List<string[]> pair){
        if(!Uid(e[2])||e[3]==""||pair.Count==0)return null;
        Match m=Regex.Match(e[4],@"run_turn\{conversation\.id=([a-f0-9-]{36}) turn\.id=([a-f0-9-]{36})\}: Turn error: unexpected status ([45]\d\d) ");
        if(!m.Success||m.Groups[1].Value!=e[2]||!Uid(m.Groups[2].Value)||!e[4].EndsWith(", url: "+endpoint,StringComparison.Ordinal))return null;
        string turn=m.Groups[2].Value,code=m.Groups[3].Value;
        string key="run_turn{conversation.id="+e[2]+" turn.id="+turn+"}:run_sampling_request{turn_id="+turn+" ";
        long et=long.Parse(e[1]);
        Func<string[],bool> same=x=>x[2]==e[2]&&x[3]==e[3]&&x[4].Contains(key)&&x[4].Contains("http.method=POST api.path=\"/responses\"")&&long.Parse(x[0])<long.Parse(e[0])&&long.Parse(x[1])<=et&&long.Parse(x[1])>=et-60;
        var r=pair[0];
        if(!same(r))return null;
        bool server=false,sizeKnown=false;
        long bytes=0;
        int rr=r[4].LastIndexOf("}: ",StringComparison.Ordinal);
        if(rr<0)return null;
        if(r[5]=="codex_http_client::client"){
            if(et-long.Parse(r[1])>10)return null;
            string response=r[4].Substring(rr+3);
            if(!response.StartsWith("Request completed method=POST url="+endpoint+" status="+code+" ",StringComparison.Ordinal))return null;
            int a=response.IndexOf(" headers=",StringComparison.Ordinal),b=response.LastIndexOf(" version=",StringComparison.Ordinal);
            if(a>=0&&b>a+9)try{server=Val(Json(response.Substring(a+9,b-a-9)),"server")=="netentsec_page_push";}catch{}
        }else if(r[5]!="codex_http_client::request")return null;
        var q=r[5]=="codex_http_client::request"?r:pair.Count==2?pair[1]:null;
        if(q!=null&&q[5]=="codex_http_client::request"&&same(q)&&long.Parse(q[1])<=long.Parse(r[1])&&
           (q==r||long.Parse(q[0])<long.Parse(r[0]))&&q[4].StartsWith(r[4].Substring(0,rr)+"}: ",StringComparison.Ordinal)){
            Match size=Regex.Match(q[4].Substring(rr+3),@"^Compressed request body with zstd pre_compression_bytes=\d+ post_compression_bytes=(\d+)(?: |$)");
            sizeKnown=size.Success&&long.TryParse(size.Groups[1].Value,out bytes);
        }
        bool his=e[4].Contains(marker);
        var missing=new List<string>();
        if(code!="403")missing.Add("403");
        if(!his)missing.Add("HIS");
        if(!server)missing.Add("Server");
        if(!sizeKnown||bytes<1000000)missing.Add("Size");
        if(missing.Count!=1)return null;
        return "疑似拦截 仅记录 3/4 未满足="+missing[0]+" HTTP="+code+" HIS="+his+" Server="+server+
            " Bytes="+(sizeKnown?bytes.ToString():"未知")+" 会话="+e[2].Substring(0,8)+" 轮次="+turn.Substring(0,8);
    }
    public static Hit Check(string[] e,List<string[]> pair){
        if(!Uid(e[2])||e[3]==""||pair.Count!=2)return null;
        string[] r=pair[0],q=pair[1];
        if(r[5]!="codex_http_client::client"||q[5]!="codex_http_client::request")return null;
        if(!(long.Parse(q[0])<long.Parse(r[0])&&long.Parse(r[0])<long.Parse(e[0])))return null;
        long rt=long.Parse(r[1]),qt=long.Parse(q[1]),et=long.Parse(e[1]);
        if(rt<qt||et<rt||et-rt>10||et-qt>60)return null;
        Match m=Regex.Match(e[4],@"run_turn\{conversation\.id=([a-f0-9-]{36}) turn\.id=([a-f0-9-]{36})\}: Turn error: ");
        bool compact=!m.Success;
        if(compact)m=Regex.Match(e[4],@"run_turn\{conversation\.id=([a-f0-9-]{36}) turn\.id=([a-f0-9-]{36})\}: Failed to run pre-sampling compact\z");
        if(!m.Success||m.Groups[1].Value!=e[2]||!Uid(m.Groups[2].Value)||(!compact&&!Proxy(e[4].Substring(m.Index+m.Length))))return null;
        string turn=m.Groups[2].Value;
        string key="run_turn{conversation.id="+e[2]+" turn.id="+turn+"}:run_sampling_request{turn_id="+turn+" ";
        if(compact)key="run_turn{conversation.id="+e[2]+" turn.id="+turn+"}:run_pre_sampling_compact:run_auto_compact{reason=ContextLimit phase=PreTurn}:";
        int qr=q[4].LastIndexOf("}: ",StringComparison.Ordinal), rr=r[4].LastIndexOf("}: ",StringComparison.Ordinal);
        if(qr<0||rr<0||q[4].Substring(0,qr)!=r[4].Substring(0,rr))return null;
        foreach(string[] row in pair)
            if(row[2]!=e[2]||row[3]!=e[3]||!row[4].Contains(key)||!row[4].Contains("http.method=POST api.path=\"/responses\""))return null;
        Match size=Regex.Match(q[4].Substring(qr+3),@"^Compressed request body with zstd pre_compression_bytes=\d+ post_compression_bytes=(\d+)(?: |$)");
        long bytes;
        if(!size.Success||!long.TryParse(size.Groups[1].Value,out bytes)||bytes<1000000)return null;
        string response=r[4].Substring(rr+3);
        string head="Request completed method=POST url="+endpoint+" status=403 Forbidden headers=";
        if(!response.StartsWith(head,StringComparison.Ordinal))return null;
        int end=response.LastIndexOf(" version=",StringComparison.Ordinal);
        if(end<=head.Length||Val(Json(response.Substring(head.Length,end-head.Length)),"server")!="netentsec_page_push")return null;
        // A compact error log contains no gateway page. Require that page in
        // the terminal event for this exact turn before accepting the handoff.
        return new Hit {Compact=compact,Id=long.Parse(e[0]),Thread=e[2],Process=e[3],Turn=turn,Time=et,Bytes=bytes};
    }
    public static bool Terminal(string line,Hit h,string delegatedFile=null){
        var o=Json(line);var p=Child(o,"payload");
        if(Val(o,"type")!="event_msg"||Val(p,"type")!="task_complete"||Val(p,"turn_id")!=h.Turn||
            Val(p,"completed_at")!=h.Time.ToString())return false;
        string error=Val(Child(p,"error"),"message");
        const string prefix="Error running remote compact task: ";
        if(h.Compact){
            if(!error.StartsWith(prefix,StringComparison.Ordinal))return false;
            error=error.Substring(prefix.Length);
        }
        if(!Proxy(error))return false;
        string root=Val(p,"root_turn_id");
        if(root==h.Turn)return true;
        if(delegatedFile==null||!Uid(root))return false;
        // A desktop-created thread can inherit its initiating turn's root ID.
        // Require both IDs to match the start event for this exact completed turn.
        using(var fs=Open(delegatedFile))
        using(var reader=new StreamReader(fs,Encoding.UTF8)){
            string raw;bool synced=false;
            while((raw=reader.ReadLine())!=null){
                if(!raw.Contains("\"type\":\"task_started\"")||raw.Length>65536)continue;
                var item=Json(raw);var start=Child(item,"payload");
                if(Val(item,"type")=="event_msg"&&Val(start,"type")=="task_started")
                    synced=Val(start,"turn_id")==h.Turn&&Val(start,"root_turn_id")==root;
            }
            return synced;
        }
    }
    public static FileStream Open(string file){return new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
    // Only walk past successful, already running exec calls of this exact turn.
    // Any other event, missing timestamp, partial write or exhausted bound vetoes recovery.
    internal static bool Millis(Obj row,out long value){
        value=0;
        DateTimeOffset stamp;
        string raw=Val(row,"timestamp");
        if(!raw.EndsWith("Z",StringComparison.Ordinal)||!DateTimeOffset.TryParseExact(raw,
            new[]{"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'","yyyy-MM-dd'T'HH:mm:ss'Z'"},
            System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out stamp))return false;
        value=(stamp.UtcTicks-621355968000000000L)/10000L;
        return true;
    }
    public static bool FailureTail(string file,Hit h,bool delegated,out long size,out int count,out string reason){
        const int limit=1024*1024;
        count=0;reason="记录末尾不完整或超过回查上限";
        using(var fs=Open(file)){
            size=fs.Length;int n=(int)Math.Min(size,limit);
            fs.Position=size-n;byte[] buf=new byte[n];
            if(n<2||fs.Read(buf,0,n)!=n||buf[n-1]!=10)return false;
            int end=n-1;
            long newestStart=0,oldestStart=long.MaxValue,earliestEnd=long.MaxValue;
            var seen=new HashSet<string>();
            var utf8=new UTF8Encoding(false,true);
            while(end>0){
                int start=Array.LastIndexOf(buf,(byte)10,end-1)+1;
                if(start==0&&size>n)return false;
                string line=utf8.GetString(buf,start,end-start).TrimEnd('\r');
                if(start==0)line=line.TrimStart('\uFEFF');
                end=start-1;
                reason="末尾事件不是同轮失败或可信命令回执";
                var row=Json(line);var p=Child(row,"payload");
                if(Val(row,"type")!="event_msg"||Val(p,"turn_id")!=h.Turn)return false;
                if(Val(p,"type")=="task_complete"){
                    if(!Terminal(line,h,delegated?file:null))return false;
                    if(count>0){
                        long failure,begin;
                        reason="命令起止时间与失败轮次不符";
                        if(!Millis(row,out failure)||failure/1000!=h.Time||
                           !long.TryParse(Val(p,"started_at"),out begin)||begin<=0||begin>h.Time||
                           oldestStart/1000<begin||newestStart>=failure||earliestEnd<failure)return false;
                    }
                    reason="核验期间记录有变化";
                    return fs.Length==size;
                }
                if(Val(p,"type")!="item_completed"||Val(p,"thread_id")!=h.Thread||count>=8)return false;
                var item=Child(p,"item");string id=Val(item,"id");
                reason="后续事件不符合已完成命令条件";
                if(Val(item,"type")!="CommandExecution"||Val(item,"source")!="unified_exec_startup"||
                   Val(item,"status")!="completed"||Val(item,"exit_code")!="0"||
                   !id.StartsWith("exec-",StringComparison.Ordinal)||!Uid(id.Substring(5))||!seen.Add(id))return false;
                long from,to,recorded;
                reason="命令回执时间不可信";
                if(!long.TryParse(Val(p,"started_at_ms"),out from)||!long.TryParse(Val(p,"completed_at_ms"),out to)||
                   !Millis(row,out recorded)||recorded!=to||from<=0||from>=to||to>earliestEnd||to/1000>h.Time+120)return false;
                newestStart=Math.Max(newestStart,from);oldestStart=Math.Min(oldestStart,from);earliestEnd=to;
                count++;
            }
            return false;
        }
    }
    static string Mode(string policy,string cwd){
        var p=Json(policy);
        if(Val(p,"type")=="workspace-write")return "workspace-write";
        var fs=Child(p,"file_system");
        if(Val(p,"type")=="managed"&&Val(fs,"type")=="restricted"&&fs.ContainsKey("entries")){
            foreach(Obj item in (System.Collections.IEnumerable)fs["entries"]){
                var path=Child(item,"path");
                if(Val(item,"access")=="write"&&Val(path,"type")=="path"&&String.Equals(Clean(Val(path,"path")),cwd,StringComparison.OrdinalIgnoreCase))return "workspace-write";
            }
        }
        return "read-only";
    }
    public static bool TakenOver(Hit h,Work w){
        if(!Uid(h.Thread))return true;
        // A new sibling or ordinary chat is not evidence of takeover of this side chat.
        // The failed rollout itself is rechecked immediately before delivery.
        if(w.Side)return false;
        using(var d=new Db(State)){
            // A manual chat opened during the grace period may already be handling the same task.
            var rows=d.Query("select cwd from threads where created_at_ms>="+(h.Time*1000L)+
              " and id<>'"+h.Thread+"' and coalesce(originator,'')<>'codex_guardian' and archived=0"+
              " and thread_source in ('user','agent_created_thread') and agent_role is null and agent_path is null and attached_thread_parent_id is null");
            foreach(var row in rows)if(String.Equals(Clean(row[0]),w.Folder,StringComparison.OrdinalIgnoreCase))return true;
            return false;
        }
    }
    public static Work Inspect(Hit h){
        string reason;
        return InspectWithReason(h,out reason);
    }
    public static Work InspectWithReason(Hit h,out string reason){
        reason="会话不可用或来源不符";
        if(h==null||!Uid(h.Thread))return null;
        using(var db=new Db(State)){
            var rows=db.Query("select rollout_path,cwd,sandbox_policy,title,thread_source,originator,attached_thread_parent_id,source from threads where id='"+h.Thread+"' and archived=0 and (thread_source='user' or (thread_source='agent_created_thread' and source='vscode')) and source in ('vscode','exec','cli','appServer','app_server') and agent_role is null and agent_path is null and model_provider='openai'");
            if(rows.Count!=1)return null;
            var row=rows[0];string file=Path.GetFullPath(Clean(row[0])),cwd=Clean(row[1]);
            if(!file.StartsWith(Path.GetFullPath(Sessions)+@"\",StringComparison.OrdinalIgnoreCase)||
                !file.EndsWith("-"+h.Thread+".jsonl",StringComparison.OrdinalIgnoreCase)||
                !Regex.IsMatch(cwd,@"^[A-Za-z]:\\")||!Directory.Exists(cwd)||!File.Exists(file))return null;
            string parent=row[6];
            if(parent!=""){
                if(!Uid(parent)||parent==h.Thread||row[4]!="user"||row[7]!="vscode"||
                   (row[5]!="Codex Desktop"&&row[5]!="codex_guardian"))return null;
                var roots=db.Query("select cwd from threads where id='"+parent+"' and archived=0 and attached_thread_parent_id is null"+
                    " and thread_source='user' and source in ('vscode','exec','cli','appServer','app_server')"+
                    " and agent_role is null and agent_path is null and model_provider='openai'");
                if(roots.Count!=1||!String.Equals(Clean(roots[0][0]),cwd,StringComparison.OrdinalIgnoreCase)){
                    reason="侧聊的主会话不可用";return null;
                }
            }
            long size;int count;
            bool delegated=row[4]=="agent_created_thread";
            if(!FailureTail(file,h,delegated,out size,out count,out reason))return null;
            return new Work{Parent=parent,SourceId=h.Thread,PathName=file,Folder=cwd,Size=size,LateCommands=count,Mode=Mode(row[2],cwd),Title=row[3],Delegated=delegated,FromGuardian=row[5]=="codex_guardian"};
        }
    }
}
