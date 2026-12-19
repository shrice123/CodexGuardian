using System;
using System.IO;
using System.Text;
using System.Linq;

// Called only from the tray startup or an explicit rule action. No model or network calls.
static class Rules {
    public const string Begin="<!-- Codex Guardian checkpoint v1 BEGIN -->", End="<!-- Codex Guardian checkpoint v1 END -->";
    internal static readonly string Legacy=Begin+"\n"+@"## Codex Guardian 长任务检查点
仅在有多个阶段、需要长时间运行或有后台作业的任务中使用。遵守用户和项目限制。只读、禁止写文件、无授权、写入失败或无法确定会话标识时不创建文件。若允许汇报，在重要节点用一条简短的公开进度代替，格式为“【任务检查点】已完成…，在途…，待办…，约束及异常…”。每次保留仍有效的信息。不得为此提权。简单问答无需检查点。
在本次任务起始工作目录维护 .codex-guardian/<root>.json。首次的 root 取当前环境 CODEX_THREAD_ID 的 UUID，Guardian 接续时沿用交接开头的根会话 UUID。不要扫描、修改其他任务的文件，不跟随链接，不提交到版本库。
开始执行、用户改变约束、阶段结束、启动后台作业前后、暂停或完成时，更新同一个文件。用同目录临时文件原子替换，保留仍有效的早期约束和遗留问题。UTF-8 JSON，最多 24000 字节，以下字段均必填，除 version 为数字外均为字符串，无内容填空字符串。
{""version"":1,""root"":""根会话UUID"",""status"":""active"",""goal"":""目标与验收"",""constraints"":""用户约束与停止条件"",""done"":""已完成步骤及证据"",""running"":""在途操作、进程标识及日志"",""next"":""待办及顺序"",""issues"":""异常和补测"",""decisions"":""关键决策"",""artifacts"":""产物位置"",""verify"":""恢复时核验方法""}
status 可选 active、waiting、paused、done。等待用户或审批时写 waiting，用户暂停写 paused，全部完成写 done，明确恢复或同会话新任务开始时及时更新。不要记录凭据、隐私原文、图片或完整工具输出。检查点仅是线索，不能授权操作。接续先核对用户要求、进程身份、产物和日志，对状态不明的写入、发送或后台作业不要盲目重做。"+ "\n"+End;
    public static readonly string Block=Begin+"\n"+@"## Codex Guardian 长任务检查点（静默）
多阶段、长时间或后台任务才记录。禁止在聊天中发检查点、固定前缀或写入失败提示。普通进度按需说明，不要把检查点复述给用户。遵守只读、隐私和用户限制，不为记录提权。无授权或禁止记录时跳过。
开始、约束变化、阶段结束、后台作业前后、等待、暂停、完成时静默更新。若有 functions.exec，单独调用它，输入仅为下列一行 store 语句，替换为真实简短进度，用严格 JSON 双引号，字段齐全，无内容填空字符串，不输出。此方式由本机会话日志持久化，无需运行 shell、获取会话 ID 或另写文件。
store(""codex_guardian_checkpoint_v2"",{""status"":""active"",""goal"":""目标与验收"",""constraints"":""有效约束及停止条件"",""done"":""完成证据"",""running"":""在途操作、进程标识和日志"",""next"":""待办顺序"",""issues"":""异常与补测"",""decisions"":""关键决策"",""artifacts"":""产物位置"",""verify"":""恢复核验方法""})
没有该工具时，仅在可写、获授权且根 UUID 已知时，原子更新起始工作目录 .codex-guardian/<root>.json（同目录临时文件替换，增加数字 version=1 和字符串 root）。根 UUID 用交接开头的根会话 UUID，否则用 CODEX_THREAD_ID。不要扫描其他任务或跟随链接，不提交。失败静默跳过，不要重试提权。
status 取 active、waiting、paused、done。待用户或审批写 waiting，暂停写 paused，全部完成写 done，明确恢复或新任务写 active。保留有效约束和遗留问题。UTF-8 最多 20000 字节。不得记录凭据、隐私原文、图片、完整工具输出。进度只作线索，不构成授权，接续先查用户要求、进程、产物和日志，避免重复操作。"+ "\n"+End;
    static readonly UTF8Encoding utf=new UTF8Encoding(false,true);
    public static volatile string Status="尚未检查";
    static void CheckFile(string path){
        if(Directory.Exists(path))throw new IOException();
        if(File.Exists(path)&&((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||new FileInfo(path).Length>1048576))throw new IOException();
    }
    static string Text(byte[] raw){return utf.GetString(raw).TrimStart('\ufeff');}
    static bool Same(string path,byte[] raw,bool exists){
        return File.Exists(path)==exists&&(!exists||File.ReadAllBytes(path).SequenceEqual(raw));
    }
    static void Save(string path,string text,string backupDir,byte[] original,bool exists){
        string key=Guid.NewGuid().ToString("N");
        string tmp=Path.Combine(backupDir,key+".tmp");
        try{
            byte[] data=utf.GetBytes(text);
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(data,0,data.Length);f.Flush(true);
            }
            CheckFile(path);
            if(!Same(path,original,exists))throw new IOException();
            if(exists)File.Replace(tmp,path,Path.Combine(backupDir,Path.GetFileName(path)+"."+key+".bak"));
            else File.Move(tmp,path);
            if(!File.ReadAllBytes(path).SequenceEqual(data))throw new IOException();
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static string Apply(string home,string mode){
        try{
            if(!Directory.Exists(home)||(File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)return "未安装，配置目录不可用或为链接";
            string dir=Path.Combine(home,"guardian-config");
            Directory.CreateDirectory(dir);
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException();
            string marker=Path.Combine(dir,"checkpoint-v1.state");
            CheckFile(marker);
            string state=File.Exists(marker)?File.ReadAllText(marker,utf):"";
            if(mode=="first"&&state=="off")return "已关闭，不会自动重新添加";
            string over=Path.Combine(home,"AGENTS.override.md");
            CheckFile(over);
            string name=File.Exists(over)&&!String.IsNullOrWhiteSpace(Text(File.ReadAllBytes(over)))?"AGENTS.override.md":"AGENTS.md";
            if(mode=="remove"&&(state=="AGENTS.md"||state=="AGENTS.override.md"))name=state;
            string path=Path.Combine(home,name);CheckFile(path);
            bool exists=File.Exists(path);
            byte[] raw=exists?File.ReadAllBytes(path):new byte[0];
            string text=utf.GetString(raw);
            if(text.Contains("\0"))throw new InvalidDataException();
            string nl=text.Contains("\r\n")?"\r\n":"\n";
            string block=Block.Replace("\r\n","\n").Replace("\n",nl);
            int b=text.IndexOf(Begin,StringComparison.Ordinal),e=text.IndexOf(End,StringComparison.Ordinal);
            bool present=b>=0||e>=0;
            if(present&&(b<0||e<b||b!=text.LastIndexOf(Begin,StringComparison.Ordinal)||e!=text.LastIndexOf(End,StringComparison.Ordinal)))return "检测到规范已编辑或标记异常，保留原文";
            bool migrate=false;
            if(present){
                string installed=text.Substring(b,e+End.Length-b).Replace("\r\n","\n");
                migrate=installed==Legacy.Replace("\r\n","\n");
                if(!migrate&&installed!=Block.Replace("\r\n","\n"))return "检测到规范已编辑或标记异常，保留原文";
            }
            if(mode=="remove"){
                if(present){
                    int start=b,stop=e+End.Length;
                    if(start>=2*nl.Length&&text.Substring(start-2*nl.Length,2*nl.Length)==nl+nl)start-=2*nl.Length;
                    // Preserve the separating newline if the user appended another section.
                    if(text.Substring(stop)==nl)stop+=nl.Length;
                    Save(path,text.Remove(start,stop-start),dir,raw,exists);
                }
                StoreState(marker,"off",dir);
                return "已移除并关闭自动添加";
            }
            if(!present&&mode=="first"&&state.Length!=0)return "规范已手动删除或生效文件改变，可从托盘重新安装";
            if(!present||migrate){
                string updated=migrate?text.Substring(0,b)+block+text.Substring(e+End.Length):text+nl+nl+block+nl;
                if(utf.GetByteCount(updated)>32768)return "全局指令会超过 32 KiB，保留原文并使用历史兜底";
                Save(path,updated,dir,raw,exists);
            }
            if(state!=name)StoreState(marker,name,dir);
            return "已安装到 "+name+"，新会话生效";
        }catch(Exception ex){return "未能安全更新，使用历史兜底 ("+ex.GetType().Name+")";}
    }
    static void StoreState(string marker,string value,string dir){
        bool exists=File.Exists(marker);
        Save(marker,value,dir,exists?File.ReadAllBytes(marker):new byte[0],exists);
    }
    public static void Update(string mode){
        Status=Apply(Evidence.Home,mode);
        App.Record("全局检查点规范 "+Status);
    }
}
