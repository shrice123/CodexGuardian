using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using Microsoft.Win32;

static partial class App {
#if TEST
    public static readonly string RunKey=@"Software\CodexGuardian\Test-"+Guid.NewGuid().ToString("N");
#else
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
#endif
    static string RunCommand {get{return "\""+Application.ExecutablePath+"\"";}}
    public static bool StartOnLogin{
        get{
            using(var k=Registry.CurrentUser.OpenSubKey(RunKey))
                return k!=null&&String.Equals(k.GetValue("CodexGuardian") as string,RunCommand,StringComparison.OrdinalIgnoreCase);
        }
    }
    public static void SetLogin(bool enabled){
        using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(enabled)k.SetValue("CodexGuardian",RunCommand,RegistryValueKind.String);
            else if(StartOnLogin)k.DeleteValue("CodexGuardian",false);
        }
        if(StartOnLogin!=enabled)throw new IOException();
    }
    public static bool CaptureOn{get{return Rules.Status.StartsWith("已安装到 ");}}
    public static string CaptureInfo{get{
        if(CaptureOn)return "已开启";
        if(Rules.Status.StartsWith("已关闭")||Rules.Status.StartsWith("已移除")||Rules.Status.StartsWith("规范已手动删除"))return "已关闭";
        return "请检查设置";
    }}
    static readonly FailureQueue failed=new FailureQueue();
    static void Post(TrayNotice n){
        var handler=announce;
        if(!Stopping&&handler!=null&&Evidence.Uid(n.Thread))try{handler(n);}catch{}
    }
    public static void Superseded(string source){failed.Remove(source);}
    public static void DelayFailure(string id,string turn){
        if(announce!=null&&!Stopping)failed.Add(id,turn,Evidence.Now());
    }
    public static void ScheduleWarning(string id,string reason){
        Record("定时任务待核实 "+id+" "+reason);
        Post(new TrayNotice{Thread=id,Warning=true,Heading="请检查定时任务",Label=reason,Hint="点击查看会话"});
    }
    public static void Unverified(string id){
        Post(TrayNotice.Problem(id,"unverified"));
    }
    public static void Blocked(string id,string reason){
        if(!Evidence.Uid(id))return;
        Superseded(id);
        Record("接续受阻 "+id+" "+reason);
        Post(TrayNotice.Problem(id,"blocked"));
    }
    public static void Paused(string source){
        Superseded(source);
        Record("本次接续暂停 "+source);
        Post(TrayNotice.Problem(source,"paused"));
    }
    public static void Unconfirmed(string source,string child){
        bool uncertain=Evidence.Uid(child);
        Post(TrayNotice.Problem(uncertain?child:source,uncertain?"unknown":"failed"));
    }
    static bool FirstVisit(){
        return !File.Exists(log)&&!File.Exists(log+".1")&&!File.Exists(Path.Combine(Evidence.Home,"guardian-config","checkpoint-v1.state"));
    }
    public static void OpenFile(string file){
        try{
            if(!File.Exists(file)&&!Directory.Exists(file))throw new FileNotFoundException();
            Process.Start(new ProcessStartInfo(file){UseShellExecute=true});
        }catch{MessageBox.Show("请检查文件是否存在，或重新解压完整安装包。","无法打开文件");}
    }
    public static void HelpFile(){OpenFile(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"高级设置与故障排查.txt"));}
    static string balloonTarget="";
    static void Deliver(NotifyIcon icon,TrayNotice n){
        if(Stopping)return;
        try{
            string result=NotificationCenter.Send(n,false);
            Record((result=="sent"?"已提交通知中心":"系统通知不可用 "+result)+" "+n.Thread);
            return;
        }catch(Exception ex){Record("通知中心提交异常 "+ex.GetBaseException().GetType().Name+" "+n.Thread);}
        try{
            balloonTarget=n.Thread;
            icon.ShowBalloonTip(7000,n.Heading,n.Label+"\n"+n.Hint,n.Warning?ToolTipIcon.Warning:ToolTipIcon.Info);
        }catch{}
    }
    static System.Threading.Timer timer;
    static volatile int checkNumber;
    static void Recheck(){
        Interlocked.Exchange(ref nextCheck,0);
        if(timer!=null)timer.Change(0,10000);
    }
    static void Poll(MonitorLoop loop){
        if(Stopping||Interlocked.Exchange(ref polling,1)!=0)return;
        string previous=state;
        try{
            if(check==null||Evidence.Now()>=Interlocked.Read(ref nextCheck)){
                state="正在检查";
                if(check==null)try{loop.Poll(true);}catch{}
                var s=Startup.Check();
                check=s;checkNumber++;
                Interlocked.Exchange(ref nextCheck,s.Ready?long.MaxValue:Evidence.Now()+300);
                if(!s.Ready||s.Backend==WindowsSandbox.NeedChoice)
                    Record(s.Ready?WindowsSandbox.Report(s.Backend):"自检未通过，请右键托盘查看运行检查");
            }
            loop.Poll(!check.Ready);
            state=!check.Ready?"守护已暂停":loop.Pending==0?"守护中":"正在确认";
            try{DesktopTracking.Poll();}catch{}
            try{failed.Drain(Evidence.Now(),FailureQueue.StillFailed,id=>Post(TrayNotice.Problem(id,"failed")));}catch{}
        }catch(Exception ex){
            state="读取记录失败";
            if(previous!=state)Record("未能核验日志 "+ex.GetType().Name);
        }finally{
            if(state!=previous)Record(state);
            Interlocked.Exchange(ref polling,0);
        }
    }
    static void ExitTray(){
        if(!Dialogs.ConfirmExit())return;
        Stopping=true;Application.Exit();
    }
    static void ShowRecords(bool suspect){
        try{
            var rows=TrayRow.Load(suspect?suspects:log,suspect);
            if(rows.Count==0){MessageBox.Show(suspect?"尚无匹配的疑似拦截":"暂无接续记录",suspect?"疑似拦截记录":"接续记录");return;}
            Dialogs.Records(rows,suspect);
        }catch{MessageBox.Show("请稍后重试，或在“运行检查 → 诊断详情”中打开日志文件夹。","读取记录失败");}
    }
    public static ContextMenuStrip Menu(){
        var menu=new ContextMenuStrip();
        menu.Font=SystemFonts.MessageBoxFont;
        var status=menu.Items.Add(state);status.Enabled=false;
        menu.Items.Add(new ToolStripSeparator());
        var open=menu.Items.Add("打开最近接续",null,delegate{OpenThread(latest);});
        menu.Items.Add("接续记录",null,delegate{ShowRecords(false);});
        menu.Items.Add("疑似拦截记录",null,delegate{ShowRecords(true);});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置",null,delegate{Dialogs.Settings(Recheck);});
        menu.Items.Add("运行检查",null,delegate{Dialogs.Health(()=>check,()=>checkNumber,()=>state,Recheck);});
        menu.Items.Add("使用帮助",null,delegate{Dialogs.Guide(false);});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出守护",null,delegate{ExitTray();});
        open.Enabled=latest!="";
        menu.Opening+=delegate{status.Text=state;open.Enabled=latest!="";};
        return menu;
    }
    static void RunTray(bool guide){
        latest=Recent(log);if(latest=="")latest=Recent(log+".1");
        using(var menu=Menu())
        using(var icon=new NotifyIcon{Icon=SystemIcons.Shield,Text="Codex Guardian",ContextMenuStrip=menu,Visible=true}){
            var handle=menu.Handle;
            announce=n=>menu.BeginInvoke((Action)delegate{Deliver(icon,n);});
            icon.BalloonTipClicked+=delegate{OpenThread(balloonTarget);};
            icon.DoubleClick+=delegate{menu.Show(Cursor.Position);};
            var loop=new MonitorLoop();
            timer=new System.Threading.Timer(delegate{Poll(loop);},null,0,10000);
            if(guide)menu.BeginInvoke((Action)delegate{Dialogs.Guide(true);});
            try{Application.Run();}finally{Stopping=true;announce=null;timer.Dispose();icon.Visible=false;Record("守护已退出");}
        }
    }
}

