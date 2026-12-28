using System;
using System.Linq;
using System.Drawing;
using System.Windows.Forms;
using System.Collections.Generic;
using System.IO;

static class Dialogs {
#if TEST
    public static Action<Form> Inspect;
#endif
    // Standard controls keep keyboard shortcuts, display scaling and high-contrast colours.
    sealed class Window : Form {
        public TableLayoutPanel Body;
        public Window(string title,int width=472){
            Text=title+" · Codex Guardian";Icon=SystemIcons.Shield;
            StartPosition=FormStartPosition.CenterScreen;
            Font=SystemFonts.MessageBoxFont;AutoScaleMode=AutoScaleMode.Font;
            MinimizeBox=false;MaximizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
            AutoSize=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;
            Body=new TableLayoutPanel{ColumnCount=1,AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,Padding=new Padding(18,14,18,14)};
            Body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,width));
            Controls.Add(Body);Body.SuspendLayout();
        }
        public T Row<T>(T c) where T:Control{
            c.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            Body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Body.Controls.Add(c,0,Body.RowCount++);return c;
        }
        public Label TextRow(string text,bool heading=false){
            var l=new Label{Text=text,UseMnemonic=false,AutoSize=true,
                Margin=new Padding(4,heading?9:2,4,7),MaximumSize=new Size((int)Body.ColumnStyles[0].Width-8,0)};
            if(heading)l.Font=new Font(Font.FontFamily,Font.Size+2,FontStyle.Bold);
            return Row(l);
        }
        public CheckBox Choice(string title,bool value,Action<bool> set){
            var c=Row(new CheckBox{Text=title,Checked=value,AutoCheck=false,AutoSize=true,Margin=new Padding(4,10,4,2)});
            c.Click+=delegate{
                try{set(!c.Checked);c.Checked=!c.Checked;}
                catch{MessageBox.Show(this,"设置未更改。请检查当前用户的写入权限。","无法保存设置");}
            };return c;
        }
        public FlowLayoutPanel Actions(params Button[] buttons){
            var p=Row(new FlowLayoutPanel{FlowDirection=FlowDirection.RightToLeft,AutoSize=true,WrapContents=true,Margin=new Padding(0,9,0,0)});
            foreach(var b in buttons)p.Controls.Add(b);
            return p;
        }
        public Button CloseButton(string title="关闭"){
            var close=Btn(title,()=>Close());CancelButton=close;return close;
        }
        public void Ready(){
            Body.ResumeLayout(true);
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            var want=Body.GetPreferredSize(Size.Empty);
            if(want.Height>area.Height-85||want.Width>area.Width-42){
                AutoSize=false;AutoScroll=true;
                ClientSize=new Size(Math.Min(want.Width+24,area.Width-42),Math.Min(want.Height+4,area.Height-85));
            }
        }
        public void Run(){
            Ready();
#if TEST
            if(Inspect!=null){CreateControl();PerformLayout();Inspect(this);return;}
#endif
            ShowDialog();
        }
    }
    static Button Btn(string text,Action click){
        var b=new Button{Text=text,AutoSize=true,Padding=new Padding(7,3,7,3),UseVisualStyleBackColor=true,MinimumSize=new Size(78,30)};
        b.Click+=delegate{click();};return b;
    }
    static void Info(string title,string value){
        using(var w=new Window(title,540)){
            w.Row(new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Text=value,Height=300,WordWrap=true,BackColor=SystemColors.Window});
            w.Actions(w.CloseButton(),Btn("打开日志文件夹",()=>App.OpenFile(App.Local)));w.Run();
        }
    }
    public static void Guide(bool first){
        using(var w=new Window(first?"首次使用":"使用帮助")){
            w.TextRow(first?"欢迎使用 Guardian":"如何自动接续",true);
            w.TextRow("右键任务栏的盾牌图标，看到“守护中”即可正常使用 Codex。");
            w.TextRow("公司网关因请求过大拦截任务时，Guardian 会尝试在新会话中继续。适用于本机当前账号的会话，可能消耗模型额度。");
            w.TextRow("在哪里继续？",true);
            w.TextRow("点击通知或打开“接续记录”。默认不切换窗口。新会话保留任务名称和接续序号。");
            w.TextRow("任务没有接续？",true);
            w.TextRow("请先等至少 20 秒，再查看“运行检查”。一般断网、手动停止、等待确认都不会自动接续。");
            w.TextRow("长任务默认静默记录进度。可在“设置”中关闭，也可选择开机自启。");
            w.Actions(w.CloseButton(first?"知道了":"关闭"),Btn("高级说明",App.HelpFile));w.Run();
        }
    }
    static void Compatibility(Action check){
        using(var w=new Window("文件兼容模式")){
            string current=WindowsSandbox.Choice();
            w.TextRow(current=="yes"?"已允许尝试备用模式":"当前保留默认保护",true);
            w.TextRow("只有接续后无法读写文件时才需要考虑。仅影响本机后续接续的任务，默认方式可用时仍优先使用。");
            w.TextRow("备用模式的网络隔离较弱，无法禁止读取指定路径。请先确认符合公司规定。");
            Action<bool> choose=allow=>{
                try{WindowsSandbox.Save(allow);check();w.Close();}
                catch{MessageBox.Show(w,"请检查本地数据文件夹的写入权限。","无法保存设置");}
            };
            var keep=Btn("保留默认保护",()=>choose(false));
            w.Actions(w.CloseButton("取消"),Btn("允许尝试",()=>choose(true)),keep);
            w.AcceptButton=keep;w.Run();
        }
    }
    static void Advanced(Action check,Action refresh){
        using(var w=new Window("高级设置")){
            w.TextRow("进度记录",true);
            w.TextRow("进度记录异常时可重新安装记录规则。手动修改过的内容会保留。");
            w.Actions(Btn("修复进度记录",()=>{
                Rules.Update("install");refresh();
                MessageBox.Show(w,App.CaptureOn?"进度记录已开启，新会话生效。":"未能开启。请查看运行检查中的诊断详情。","进度记录");
            }));
            w.TextRow("文件操作",true);
            w.TextRow("接续任务无法读写文件时，可检查兼容设置。");
            w.Actions(Btn("文件兼容模式",()=>Compatibility(check)),Btn("打开日志文件夹",()=>App.OpenFile(App.Local)));
            w.Actions(w.CloseButton(),Btn("高级说明",App.HelpFile));w.Run();
        }
    }
    public static void Settings(Action check){
        using(var w=new Window("设置")){
            var capture=w.Choice("记录任务进度",App.CaptureOn,on=>{
                Rules.Update(on?"install":"remove");
                if(App.CaptureOn!=on||App.CaptureInfo=="请检查设置")throw new IOException();
            });
            var note=w.TextRow("");
            Action refresh=()=>{
                capture.Checked=App.CaptureOn;
                note.Text=App.CaptureInfo=="请检查设置"?"进度设置需要检查。请在高级设置中查看。":
                    App.CaptureOn?"在本机静默记录长任务进度，减少重复工作。新会话生效。":"新会话不再单独记录进度。仍会尝试根据聊天历史接续。";
            };
            capture.Click+=delegate{refresh();};refresh();
            w.Choice("定时任务接续",ScheduleMove.Enabled,ScheduleMove.SetEnabled);
            w.TextRow("先暂停原会话的定时任务，只在新会话恢复仍需要的任务。需桌面端支持。");
            w.Choice("接续后自动打开",App.AutoOpen,App.SetAutoOpen);
            w.TextRow("开启后会请求 Codex 切换到新会话。关闭后在后台继续，可点通知或“接续记录”查看。");
            bool login=false,available=true;
            try{login=App.StartOnLogin;}catch{available=false;}
            w.Choice("开机自启",login,App.SetLogin).Enabled=available;
            w.TextRow(available?"开机或重启进入桌面后，自动启动 Guardian。":"暂时无法读取开机自启设置。");
            w.Actions(w.CloseButton(),Btn("高级设置",()=>Advanced(check,refresh)));w.Run();
        }
    }
    public static string Summary(Startup s,string state){
        if(state=="读取记录失败")return "暂时无法读取任务记录。请确认 Codex 正在运行，稍后重新检查。";
        if(s==null||state=="正在检查")return "正在检查，请稍候。";
        if(!s.Ready){
            if(s.Details.Contains("未确认登录"))return "请登录 Codex，再重新检查。";
            if(s.Details.Contains("未找到 codex.exe"))return "请安装或更新 Codex，再重新检查。";
            if(s.Details.Contains("签名")){if(s.Details.Contains("无法核实 OpenAI 签名"))return "请重新安装官方 Codex，再重新检查。";}
            return "请先打开 Codex 并完成一次对话，再重新检查。";
        }
        if(s.Backend==WindowsSandbox.Token)return "允许尝试文件兼容模式，备用模式的网络隔离较弱。";
        if(s.Backend==WindowsSandbox.Unavailable||s.Backend==WindowsSandbox.NeedChoice)return "接续后文件操作可能受限。需要时请查看文件兼容模式。";
        return "可以自动接续。";
    }
    public static void Health(Func<Startup> get,Func<int> version,Func<string> state,Action recheck){
        using(var w=new Window("运行检查"))
        using(var timer=new System.Windows.Forms.Timer{Interval=400}){
            int requested=-1;
            var head=w.TextRow("",true);var body=w.TextRow("");var progress=w.TextRow("");
            var again=Btn("重新检查",()=>{requested=version();recheck();});
            Action refresh=()=>{
                var s=get();var value=state();bool busy=s==null||version()==requested||value=="正在检查";
                head.Text=busy?"正在检查":value;
                body.Text=busy?"请稍候。":Summary(s,value)+(!s.Ready?" 5 分钟后自动复查。":"");
                progress.Text="记录任务进度　"+App.CaptureInfo;
                again.Enabled=!busy;
            };
            w.Actions(again,Btn("诊断详情",()=>Info("诊断详情",(get()==null?"检查中":get().Details)+"\r\n进度记录    "+Rules.Status)),
                Btn("文件兼容模式",()=>Compatibility(recheck)));
            w.Actions(w.CloseButton());refresh();timer.Tick+=delegate{refresh();};timer.Start();w.Run();
        }
    }
    public static bool ConfirmExit(){
        using(var w=new Window("退出守护")){
            bool yes=false;w.TextRow("退出守护？",true);
            w.TextRow("退出后不再自动接续。已提交的任务仍可能继续运行，不会关闭 Codex。");
            try{if(App.StartOnLogin)w.TextRow("已开启开机自启，下次进入桌面会再次启动。");}catch{}
            w.Actions(w.CloseButton("取消"),Btn("确认退出",()=>{yes=true;w.Close();}));w.Run();return yes;
        }
    }
    public static void Records(List<TrayRow> rows,bool suspect){
        using(var w=new Window(suspect?"疑似拦截记录":"接续记录",646)){
            w.TextRow(suspect?"这些请求可能被拦截，原因尚未确认，未据此自动接续。":"选择记录可打开对应的会话。本轮结束不代表整个任务已完成。");
            var list=w.Row(new ListView{View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
                Height=285,ShowItemToolTips=true,UseCompatibleStateImageBehavior=false});
            list.Columns.Add("时间",158);list.Columns.Add(suspect?"类型":"会话名称",295);list.Columns.Add("结果",151);
            var open=Btn("打开会话",()=>{if(list.SelectedItems.Count>0)App.OpenThread((string)list.SelectedItems[0].Tag);});
            foreach(var row in rows){
                var item=new ListViewItem(new[]{row.Time,row.Title,row.Archived?"已归档":row.Result}){Tag=row.Archived?"":row.Id,ToolTipText=row.Title};
                list.Items.Add(item);
            }
            open.Enabled=false;
            list.SelectedIndexChanged+=delegate{open.Enabled=!suspect&&list.SelectedItems.Count==1&&Evidence.Uid((string)list.SelectedItems[0].Tag);};
            list.ItemActivate+=delegate{if(open.Enabled)open.PerformClick();};
            if(suspect)w.Actions(w.CloseButton());else w.Actions(w.CloseButton(),open);
            w.Run();
        }
    }
}

