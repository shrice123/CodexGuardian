using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

// No shell, no registry changes, no PATH scripts, no user prompts. Validate signed native executables locally.
static class CliFinder {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct FileInfoTrust {public uint Size;public string Path;public IntPtr File,Subject;}
    [StructLayout(LayoutKind.Sequential)]
    struct TrustData {
        public uint Size;public IntPtr Policy,Sip;public uint UI,Revocation,Kind;
        public IntPtr File;public uint Action;public IntPtr State,Url;
        public uint Flags,Context;public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    static extern int WinVerifyTrust(IntPtr window,ref Guid action,ref TrustData data);
    public static bool Signed(string path){
        try{
            var fi=new FileInfoTrust {Size=(uint)Marshal.SizeOf(typeof(FileInfoTrust)),Path=path};
            var guid=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            var td=new TrustData {Size=(uint)Marshal.SizeOf(typeof(TrustData)),UI=2,Kind=1,Flags=0x1010};
            td.File=Marshal.AllocHGlobal((int)fi.Size);
            try{
                Marshal.StructureToPtr(fi,td.File,false);
                if(WinVerifyTrust(new IntPtr(-1),ref guid,ref td)!=0)return false;
                using(var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path))){
                    string name=cert.GetNameInfo(X509NameType.SimpleName,false);
                    return name=="OpenAI OpCo, LLC"||name=="OpenAI, L.L.C."||name=="OpenAI, Inc.";
                }
            }finally{
                Marshal.DestroyStructure(td.File,typeof(FileInfoTrust));Marshal.FreeHGlobal(td.File);
            }
        }catch{return false;}
    }
    static bool LocalPath(string p){
        if(String.IsNullOrEmpty(p)||!Regex.IsMatch(p,@"^[a-zA-Z]:\\")||p.Length>900)return false;
        try{return new DriveInfo(p.Substring(0,3)).DriveType==DriveType.Fixed;}catch{return false;}
    }
    static void Add(List<string> paths,string path){
        try{
            if(!LocalPath(path))return;
            path=Path.GetFullPath(path);
            if(Path.GetFileName(path).Equals("codex.exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path)
               &&!paths.Contains(path,StringComparer.OrdinalIgnoreCase))paths.Add(path);
        }catch{}
    }
    static void Npm(List<string> paths,string root){
        if(!LocalPath(root))return;
        string org=Path.Combine(root,@"node_modules\@openai");
        if(!Directory.Exists(org))return;
        foreach(string suffix in new[]{@"codex\node_modules\@openai\codex-win32-x64","codex","codex-win32-x64"})
            foreach(string leaf in new[]{@"bin\codex.exe",@"codex\codex.exe"})
                Add(paths,Path.Combine(org,suffix,@"vendor\x86_64-pc-windows-msvc",leaf));
    }
    static void Bins(List<string> paths,string root){
        if(!LocalPath(root)||!Directory.Exists(root))return;
        Add(paths,Path.Combine(root,"codex.exe"));
        try{
            foreach(var d in new DirectoryInfo(root).EnumerateDirectories().Take(64).OrderByDescending(x=>x.LastWriteTimeUtc))
                Add(paths,Path.Combine(d.FullName,"codex.exe"));
        }catch{}
    }
    public static List<string> Candidates(){
        var paths=new List<string>();
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try{
            var cfg=new FileInfo(Path.Combine(App.Local,"cli-path.txt"));
            if(cfg.Exists&&cfg.Length<4096)Add(paths,Environment.ExpandEnvironmentVariables(File.ReadAllText(cfg.FullName).Trim().Trim('"')));
        }catch{}
        // A separately installed npm CLI can expose a different model catalog.
        // Prefer the desktop runtime when present, after an explicit user selection.
        Bins(paths,Path.Combine(local,@"OpenAI\Codex\bin"));
        Add(paths,Path.Combine(local,@"Programs\Codex\resources\codex.exe"));
        Add(paths,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Codex\resources\codex.exe"));
        try{
            using(var repo=Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")){
                if(repo!=null)foreach(string key in repo.GetSubKeyNames().Where(x=>x.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)))
                    using(var k=repo.OpenSubKey(key)){
                        var root=k==null?null:k.GetValue("PackageRootFolder") as string;
                        if(LocalPath(root))Add(paths,Path.Combine(root,@"app\resources\codex.exe"));
                    }
            }
        }catch{}
        Npm(paths,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"npm"));
        Npm(paths,Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX"));
        Add(paths,Path.Combine(Evidence.Home,@"bin\codex.exe"));
        Add(paths,Path.Combine(profile,@".local\bin\codex.exe"));
        Add(paths,Path.Combine(profile,@"scoop\apps\codex\current\codex.exe"));
        foreach(string s in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
            try{
                string root=Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
                if(!LocalPath(root))continue;
                Add(paths,Path.Combine(root,"codex.exe"));Npm(paths,root);
            }catch{}
        }
        return paths;
    }
    // Never save auth output. The status command's exit code is the only login signal.
    static bool Probe(string path,string args,out string version){
        version="";
        try{
            var psi=new ProcessStartInfo(path,args){UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=Environment.SystemDirectory,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true};
            psi.EnvironmentVariables["CODEX_HOME"]=Evidence.Home;
            string result="";
            using(var p=new Process{StartInfo=psi}){
                DataReceivedEventHandler drain=delegate(object sender,DataReceivedEventArgs e){
                    if(args!="--version"||String.IsNullOrEmpty(e.Data))return;
                    var m=Regex.Match(e.Data,@"^codex(?:-cli)? ([0-9][0-9A-Za-z.+-]{1,60})\s*$");
                    if(m.Success)result=m.Groups[1].Value;
                };
                p.OutputDataReceived+=drain;p.ErrorDataReceived+=drain;
                if(!p.Start())return false;
                p.StandardInput.Close();p.BeginOutputReadLine();p.BeginErrorReadLine();
                if(!p.WaitForExit(5500)){try{p.Kill();}catch{}return false;}
                p.WaitForExit();version=result;return p.ExitCode==0;
            }
        }catch{return false;}
    }
    public static bool Login(string path){
        string ignore;
        return !String.IsNullOrEmpty(path)&&Signed(path)&&Probe(path,"login status",out ignore);
    }
    public static string Select(IEnumerable<string> paths,Func<string,bool> trust,Func<string,string> version,Func<string,bool> login,out string detail){
        bool seen=false,signed=false,works=false;
        string tested="";
        foreach(string path in paths){
            seen=true;if(!trust(path))continue;signed=true;
            string v=version(path);if(v=="")continue;
            works=true;if(tested=="")tested=path;
            if(!login(path))continue;
            detail="通过    Codex CLI "+v+"，OpenAI 签名有效\r\n通过    本地登录状态有效\r\n位置    "+path;
            return path;
        }
        detail=!seen?"未通过    未找到 codex.exe。请安装官方 Codex CLI 或指定路径。":
            !signed?"未通过    找到了候选文件，但无法核实 OpenAI 签名。":
            !works?"未通过    已找到签名有效的程序，但版本检查失败。":
            "未通过    未确认登录。请在终端执行 codex login 后重新自检。\r\n位置    "+tested;
        return null;
    }
    public static string Find(out string detail){
        return Find(Candidates(),out detail);
    }
    public static string Find(IEnumerable<string> candidates,out string detail){
        return Select(candidates.Take(16),Signed,delegate(string p){
            string v;return Probe(p,"--version",out v)?v:"";
        },delegate(string p){string ignored;return Probe(p,"login status",out ignored);},out detail);
    }
}

sealed class Startup {
    public string Cli,Details,Backend;
    public bool Ready;
    public static Startup Check(){
        var result=new Startup();
        var info=new List<string>();
        bool ok=true;
        try{
            string msg;result.Cli=CliFinder.Find(out msg);
            info.Add(msg);if(result.Cli==null)ok=false;
        }catch{ok=false;info.Add("未通过    CLI 搜索异常");}
        try{
            using(var db=new Db(Evidence.Logs)){
                Evidence.Candidates(db,0,0);
                db.Query("select ts,ts_nanos,target,feedback_log_body,thread_id,process_uuid,id from logs limit 0");
                Evidence.Max(db);
            }
            info.Add("通过    日志库可读，必需字段齐全");
        }catch{ok=false;info.Add("未通过    无法读取 logs_2.sqlite 或字段不兼容");}
        try{
            using(var db=new Db(Evidence.State))
                db.Query("select id,rollout_path,cwd,sandbox_policy,title,archived,thread_source,source,agent_role,agent_path,attached_thread_parent_id,model_provider,created_at_ms,originator from threads limit 0");
            info.Add("通过    会话库可读，必需字段齐全");
        }catch{ok=false;info.Add("未通过    无法读取 state_5.sqlite 或字段不兼容");}
        try{
            Directory.EnumerateFileSystemEntries(Evidence.Sessions).Take(1).ToArray();
            info.Add("通过    会话目录可访问");
        }catch{ok=false;info.Add("未通过    会话目录不可访问，请先运行一次 Codex");}
        if(result.Cli!=null){
            result.Backend=WindowsSandbox.Detect(result.Cli,AppDomain.CurrentDomain.BaseDirectory,"read-only");
            info.Add("沙箱    "+WindowsSandbox.Report(result.Backend));
        }
        result.Ready=ok;
        result.Details=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"\r\n"+String.Join("\r\n",info)+
           "\r\n\r\n"+(ok?"自检通过。确认任务因请求过大被公司网关拦截后，才会自动接续。":"自检未通过。暂停接续，5 分钟后自动复查。")+
           "\r\n本地检查不发送模型请求，也不验证网络或真实接续。";
        return result;
    }
}
