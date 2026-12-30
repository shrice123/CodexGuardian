using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Obj=System.Collections.Generic.Dictionary<string,object>;

// Native Codex JSONL is the journal. Read only the rollout already selected by Evidence.
// Never evaluate JS. A user message, a tool's output alone, or a partial call cannot commit.
sealed class SilentProgress {
    public const string Key="codex_guardian_checkpoint_v2";
    const string Marker="静默进度快照 UTC ";
    const string Start="store(\""+Key+"\",";
    static readonly string[] Fields="status goal constraints done running next issues decisions artifacts verify".Split(' ');
    static readonly UTF8Encoding Utf=new UTF8Encoding(false,true);
    static readonly Regex Secret=new Regex(@"(?i)(?:data:image/|-----BEGIN [A-Z ]*PRIVATE KEY|bearer\s+[a-z0-9._-]{8,}|sk-[a-z0-9_-]{16,}|(?:password|api[_-]?key|access_token)\s*[:=]|[a-z0-9+/]{512,})");
    string pending,body,when;
    public string Data="",Stamp="",Status="";
    public bool Stop {get{return Status!=""&&Status!="active";}}
    public string Text {get{return Marker+Stamp+"\n"+Data+"\n";}}
    public void ClearCompleted(){
        if(Status=="done")Data=Stamp=Status="";
    }
    public void Observe(string line,string root){
        if(line.Length>65536||(!line.Contains(Key)&&pending==null))return;
        try{
            var row=Evidence.Json(line);
            if(Evidence.Val(row,"type")!="response_item")return;
            var p=Evidence.Child(row,"payload");
            string kind=Evidence.Val(p,"type"),id=Evidence.Val(p,"call_id");
            if(kind=="custom_tool_call_output"&&pending!=null&&id==pending){
                pending=null;
                if(Regex.IsMatch(Evidence.Val(p,"output"),@"\AScript completed\r?\nWall time:? [0-9.]+ seconds\r?\nOutput:\s*\z"))
                    Load(body,root,when,false);
                return;
            }
            if(kind!="custom_tool_call"||Evidence.Val(p,"name")!="exec"||Evidence.Val(p,"status")!="completed"||
               id.Length==0||id.Length>160)return;
            string code=Evidence.Val(p,"input").Trim().TrimEnd(';').TrimEnd();
            if(!code.StartsWith(Start,StringComparison.Ordinal)||!code.EndsWith(")",StringComparison.Ordinal))return;
            pending=id;body=code.Substring(Start.Length,code.Length-Start.Length-1).Trim();
            when=Evidence.Val(row,"timestamp");
        }catch{pending=null;}
    }
    // Only called for the first handoff message of a verified Guardian-created thread.
    public void Inherit(string intro,string root){
        // Goal and media notices can follow the JSON before the user-history heading.
        string prefix=Checkpoint.SilentRule+"\n"+Marker;
        int n=intro.IndexOf(prefix,StringComparison.Ordinal);
        if(n<0)return;
        string[] pair=intro.Substring(n+prefix.Length).Split(new[]{'\n'},3);
        if(pair.Length>=2)Load(pair[1],root,pair[0],true);
    }
    void Load(string raw,string root,string stamp,bool inherited){
        try{
            DateTimeOffset t;
            if(!Regex.IsMatch(stamp,@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?Z\z")||
               !DateTimeOffset.TryParse(stamp,out t)||Utf.GetByteCount(raw)>(inherited?24000:20000))return;
            var j=new JavaScriptSerializer{RecursionLimit=3,MaxJsonLength=24000};
            var o=j.Deserialize<Obj>(raw);
            if(o==null)return;
            if(inherited){
                if(Evidence.Val(o,"root")!=root||!o.ContainsKey("version")||!Object.Equals(o["version"],2))return;
                o.Remove("version");o.Remove("root");
            }
            if(o.Count!=Fields.Length)return;
            var safe=new Obj{{"version",2},{"root",Checkpoint.Canonical(root)}};
            foreach(string k in Fields){
                if(!o.ContainsKey(k)||!(o[k] is string))return;
                string s=(string)o[k];
                if(Secret.IsMatch(s))return;
                safe.Add(k,s);
            }
            string status=(string)o["status"];
            if(status!="active"&&status!="waiting"&&status!="paused"&&status!="done")return;
            if(String.IsNullOrWhiteSpace((string)o["goal"]))return;
            string data=j.Serialize(safe);
            if(Utf.GetByteCount(data)>24000)return;
            Stamp=t.UtcDateTime.ToString("o");Data=data;Status=status;
        }catch{ /* keep the last complete, valid record */ }
    }
    // Diagnostic copy only. Handoffs use validated bytes in memory, never trust the cache.
    public bool Save(string local,string root){
        if(Data=="")return false;
        string tmp=null;
        try{
            if(!Checkpoint.SafeDir(local))return false;
            string dir=Path.Combine(local,"checkpoints");
            Directory.CreateDirectory(dir);
            if(!Checkpoint.SafeDir(dir))return false;
            string path=Path.Combine(dir,Checkpoint.Canonical(root)+".json");
            tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
            byte[] bytes=Utf.GetBytes(Data);
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(bytes,0,bytes.Length);f.Flush(true);
            }
            if(File.Exists(path)){
                if(!Checkpoint.SafeDir(path))return false;
                File.Replace(tmp,path,null);
            }else File.Move(tmp,path);
            return true;
        }catch{return false;}
        finally{try{if(tmp!=null&&File.Exists(tmp))File.Delete(tmp);}catch{}}
    }
}
