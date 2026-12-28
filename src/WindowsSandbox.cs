using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// Per-user, local-machine choice. Does not edit Codex config or alter Windows logon rights.
static class WindowsSandbox {
    public const string Default="",Token="unelevated",Native="mxc",NeedChoice="ask",Unavailable="unavailable";
    const string Success="GUARDIAN_SANDBOX_OK";
    const string Prefix="windows sandbox failed: CreateProcessWithLogonW failed: ";
    static string FileName {get{return Path.Combine(App.Local,"windows-1385.choice");}}
    public static string Choice(){
        try{
            if(!File.Exists(FileName))return "";
            if(new FileInfo(FileName).Length>512||(File.GetAttributes(FileName)&FileAttributes.ReparsePoint)!=0)return "no";
            string s=File.ReadAllText(FileName,Encoding.UTF8).Trim();
            foreach(string mode in new[]{"yes","no"})if(s==mode+" "+Environment.MachineName)return mode;
        }catch{return "no";}
        return "";
    }
    public static void Save(bool enabled){
        Directory.CreateDirectory(App.Local);
        string path=FileName;
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,(enabled?"yes":"no")+" "+Environment.MachineName,new UTF8Encoding(false));
            if(File.Exists(path)){
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException();
                File.Replace(temp,path,null);
            }else File.Move(temp,path);
            if(Choice()!=(enabled?"yes":"no"))throw new IOException();
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static string Arg(string backend){
        return backend==Token||backend==Native?"-c windows.sandbox="+backend+" ":"";
    }
    public static int Classify(int code,string stdout,string stderr){
        if(code==0&&stdout.Trim()==Success)return 0;
        if(code!=0&&Regex.IsMatch(stderr,@"(?m)^"+Regex.Escape(Prefix)+@"1385(?:\. Windows security policy blocked the sandbox account from signing in\.(?: Check the [^\r\n]{1,240})?)?\s*$"))return 1385;
        return -1;
    }
    static int Probe(string cli,string folder,string mode,string backend){
        try{
            string command=Arg(backend)+"sandbox --include-managed-config --permission-profile "+
                (mode=="workspace-write"?":workspace":":read-only")+" -- \""+Path.Combine(Environment.SystemDirectory,"cmd.exe")+"\" /d /c echo "+Success;
            var psi=new ProcessStartInfo(cli,command){
                UseShellExecute=false,WorkingDirectory=folder,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
            };
            psi.EnvironmentVariables["CODEX_HOME"]=Evidence.Home;
            using(var p=new Process{StartInfo=psi}){
                string stdout="",stderr="";
                p.OutputDataReceived+=(o,e)=>{if(e.Data!=null&&stdout.Length<1024)stdout+=e.Data+"\n";};
                p.ErrorDataReceived+=(o,e)=>{if(e.Data!=null&&stderr.Length<8192)stderr+=e.Data+"\n";};
                if(!p.Start())return -1;
                p.StandardInput.Close();p.BeginOutputReadLine();p.BeginErrorReadLine();
                if(!p.WaitForExit(9500)){try{p.Kill();}catch{}return -1;}
                p.WaitForExit();return Classify(p.ExitCode,stdout,stderr);
            }
        }catch{return -1;}
    }
    public static string Select(Func<string,int> probe,string choice){
        int first=probe(Default);
        if(first==0)return Default;
        if(first!=1385)return Unavailable;
        if(probe(Native)==0)return Native;
        if(choice=="")return NeedChoice;
        if(choice!="yes"||probe(Token)!=0)return Unavailable;
        return Token;
    }
    public static string Detect(string cli,string folder,string mode){
        return Select(b=>Probe(cli,folder,mode,b),Choice());
    }
    public static string Report(string backend){
        if(backend==Default)return "默认沙箱启动正常";
        if(backend==Native)return "默认沙箱 1385，MXC 测试通过";
        if(backend==Token)return "默认沙箱 1385，已授权的 unelevated 受限沙箱测试通过（网络隔离较弱）";
        if(backend==NeedChoice)return "默认沙箱 1385，保留原保护。若接续任务无法操作文件，可从托盘选择“文件兼容模式”";
        return "未验证沙箱可用，保留原配置，工具或检查点写入可能失败";
    }
}
