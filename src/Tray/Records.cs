using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

sealed class TrayNotice {
    public string Thread,Heading,Label,Hint;
    public bool Warning;
    public string Tag {get{
        var tag=NotificationCenter.Tag(Thread);
        return Warning?"w"+tag.Substring(1):tag;
    }}
    public static TrayNotice Created(string id,string name,bool confirmed){
        var m=Regex.Match(name,@"\AGuardian 接续 · (.+) \(([1-9]\d{0,8})\)\z");
        return new TrayNotice{Thread=id,Heading="已新建接续会话",
            Label=m.Success?"第 "+m.Groups[2].Value+" 次接续 · "+m.Groups[1].Value:name,
            Hint=confirmed?"点击查看会话":"可能不在原项目中，点击查看会话"};
    }
    public static TrayNotice Problem(string id,string kind){
        if(kind=="unverified")return new TrayNotice{Thread=id,Warning=true,Heading="执行待核实",
            Label="没有看到命令成功执行的记录。",Hint="点击查看会话"};
        if(kind=="blocked")return new TrayNotice{Thread=id,Warning=true,Heading="任务接续受阻",
            Label="无法确认任务执行，请检查会话。",Hint="点击查看会话"};
        bool paused=kind=="paused", unknown=kind=="unknown";
        return new TrayNotice{Thread=id,Warning=true,Heading=paused?"本次接续已暂停":unknown?"接续状态待确认":"自动接续失败",
            Label=paused?"多次接续仍无进展":unknown?"请先检查会话，避免重复提交。":"任务未能继续，请检查会话。",
            Hint="点击查看会话"};
    }
}

// All records come from bounded local logs. Resolve only the associated titles on demand.
sealed class TrayRow {
    public string Time,Id,Title,Result;
    public bool Archived;
    static readonly Regex Line=new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) (.+)$");
    const string U=@"([a-f0-9-]{36})";
    public static List<TrayRow> Parse(IEnumerable<string> lines,bool suspect){
        var rows=new List<TrayRow>();
        var byId=new Dictionary<string,TrayRow>();
        foreach(var raw in lines){
            var line=Line.Match(raw);if(!line.Success)continue;
            string msg=line.Groups[2].Value,time=line.Groups[1].Value;
            if(suspect){
                var e=Regex.Match(msg,@"^疑似拦截 仅记录 3/4 未满足=(403|HIS|Server|Size) .* 会话=([a-f0-9]{8}) 轮次=[a-f0-9]{8}$");
                if(e.Success)rows.Add(new TrayRow{Time=time,Id="",Title="疑似拦截",Result=e.Groups[1].Value=="Size"?"无法确认请求超限":"无法确认拦截原因"});
                continue;
            }
            var m=Regex.Match(msg,"^接续已创建 "+U+" -> "+U+" ");
            TrayRow row;
            if(m.Success&&Evidence.Uid(m.Groups[1].Value)&&Evidence.Uid(m.Groups[2].Value)){
                string id=m.Groups[2].Value;
                if(byId.ContainsKey(id))continue;
                if(byId.TryGetValue(m.Groups[1].Value,out row))row.Result="已再次接续";
                row=new TrayRow{Id=id,Time=time,Title="接续会话",Result="会话已创建"};
                rows.Add(row);byId[id]=row;continue;
            }
            m=Regex.Match(msg,@"^(定时任务待核实|接续命令已执行|接续受阻|接续轮次结束|本次接续暂停|接续未确认|Goal 自动进入下一轮) "+U+@"(?: (.*))?$");
            if(!m.Success||!Evidence.Uid(m.Groups[2].Value))continue;
            string key=m.Groups[2].Value,action=m.Groups[1].Value;
            if(action=="接续未确认"){
                var child=Regex.Match(m.Groups[3].Value,"^-> "+U+" ");
                if(child.Success&&Evidence.Uid(child.Groups[1].Value))key=child.Groups[1].Value;
            }
            if(!byId.TryGetValue(key,out row)){
                if(action!="定时任务待核实"&&action!="接续受阻"&&action!="接续未确认"&&action!="本次接续暂停")continue;
                row=new TrayRow{Id=key,Time=time,Title="相关会话"};rows.Add(row);byId[key]=row;
            }
            if(action=="定时任务待核实")row.Result="定时任务待核实";
            else if(action=="接续命令已执行")row.Result="命令已执行";
            else if(action=="接续受阻")row.Result="接续受阻";
            else if(action=="本次接续暂停")row.Result="接续已暂停";
            else if(action=="接续未确认")row.Result="状态待确认";
            else if(action=="Goal 自动进入下一轮")row.Result="已进入下一轮";
            else switch(m.Groups[3].Value){
                case "executed":row.Result="命令已执行";break;
                case "blocked":row.Result="接续受阻";break;
                case "unverified":row.Result="执行待核实";break;
                case "failed":row.Result="本轮失败";break;
                case "completed":row.Result="本轮已结束";break;
                case "interrupted":row.Result="本轮已中止";break;
            }
        }
        rows.Reverse();return rows;
    }
    public static List<TrayRow> Load(string path,bool suspect){
        var lines=new List<string>();
        foreach(var file in new[]{path+".1",path}){
            if(!File.Exists(file))continue;
            if(!Checkpoint.SafeDir(file)||new FileInfo(file).Length>262144)throw new IOException();
            using(var f=Evidence.Open(file))
            using(var r=new StreamReader(f,Encoding.UTF8)){
                string s;while((s=r.ReadLine())!=null)lines.Add(s);
            }
        }
        var rows=Parse(lines,suspect);
        if(suspect||rows.Count==0)return rows;
        try{
            using(var d=new Db(Evidence.State)){
                for(int offset=0;offset<rows.Count;offset+=100){
                    var map=rows.Skip(offset).Take(100).ToDictionary(x=>x.Id);
                    string ids=String.Join(",",map.Keys.Select(x=>"'"+Checkpoint.Canonical(x)+"'"));
                    foreach(var values in d.Query("select id,coalesce(nullif(name,''),title,''),archived from threads where id in ("+ids+")")){
                        TrayRow row;
                        if(!map.TryGetValue(values[0],out row))continue;
                        string title=values[1].Split('\n','\r')[0].Trim();
                        if(title.Length!=0&&!title.StartsWith("接续因公司代理")&&!title.StartsWith("# AGENTS"))
                            row.Title=History.Shorten(title,100);
                        row.Archived=values[2]=="1";
                    }
                }
            }
        }catch{ /* keep the time, result and verified link when the title is unavailable */ }
        return rows;
    }
}

// A failed turn may be the start of the next recovery. Give it the full existing
// observation window. No alert is allowed to start, cancel or otherwise change work.
sealed class FailureQueue {
    sealed class Pending {public string Turn;public long Due;}
    readonly Dictionary<string,Pending> pending=new Dictionary<string,Pending>();
    public void Add(string id,string turn,long now){
        if(Evidence.Uid(id)&&Evidence.Uid(turn))lock(pending)pending[id]=new Pending{Turn=turn,Due=now+135};
    }
    public void Remove(string id){lock(pending)pending.Remove(id);}
    public void Drain(long now,Func<string,string,bool> current,Action<string> warn){
        KeyValuePair<string,Pending>[] due;
        lock(pending)due=pending.Where(p=>p.Value.Due<=now).ToArray();
        foreach(var e in due){
            bool actual=false;
            try{actual=now-e.Value.Due<120&&current(e.Key,e.Value.Turn);}catch{}
            lock(pending){
                Pending p;if(!pending.TryGetValue(e.Key,out p)||p!=e.Value)continue;
                pending.Remove(e.Key);
                if(actual)warn(e.Key);
            }
        }
    }
    public static bool StillFailed(string id,string turn){
        if(!Evidence.Uid(id)||!Evidence.Uid(turn))return false;
        using(var d=new Db(Evidence.State)){
            var r=d.Query("select rollout_path from threads where id='"+id+"' and archived=0 and originator='codex_guardian'");
            if(r.Count!=1)return false;
            string p=Path.GetFullPath(Evidence.Clean(r[0][0]));
            if(!p.StartsWith(Path.GetFullPath(Evidence.Sessions)+@"\",StringComparison.OrdinalIgnoreCase)||
               !p.EndsWith("-"+id+".jsonl",StringComparison.OrdinalIgnoreCase)||!Checkpoint.SafeDir(p))return false;
            using(var f=Evidence.Open(p)){
                f.Position=Math.Max(0,f.Length-65536);
                using(var reader=new StreamReader(f,Encoding.UTF8)){
                    string[] lines=reader.ReadToEnd().TrimEnd().Split('\n');
                    var last=Evidence.Json(lines.Last());var e=Evidence.Child(last,"payload");
                    return Evidence.Val(last,"type")=="event_msg"&&Evidence.Val(e,"type")=="task_complete"&&
                        Evidence.Val(e,"turn_id")==turn&&Evidence.Child(e,"error")!=null;
                }
            }
        }
    }
}

