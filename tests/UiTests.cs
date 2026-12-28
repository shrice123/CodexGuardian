using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Collections.Generic;
using Microsoft.Win32;

static class UiTests {
    static IEnumerable<Control> All(Control p){
        foreach(Control c in p.Controls){yield return c;foreach(var child in All(c))yield return child;}
    }
    public static void Run(Action<bool,string> ok){
        SafetyTests.Run(ok);
        ScheduleTests.Run(ok);
        string a=Guid.NewGuid().ToString(),b=Guid.NewGuid().ToString(),c=Guid.NewGuid().ToString();
        string policyJson=@"{'approval_policy':'never','active_permission_profile':{'id':':workspace'},'permission_profile':{'type':'managed','network':'restricted','file_system':{'type':'restricted','entries':[{'access':'read','path':{'type':'special','value':{'kind':'root'}}},{'access':'write','path':{'type':'path','path':'C:/fixture'}}]}}}";
        Func<string,string,bool> valid=(s,m)=>DesktopSession.ValidPolicy(Evidence.Json(s),m,@"C:\fixture");
        ok(valid(policyJson,"workspace-write"),"durable workspace permission");
        ok(!valid(policyJson.Replace(":workspace",""),"workspace-write"),"reject fallback to desktop defaults");
        ok(!valid(policyJson.Replace("managed","disabled"),"workspace-write"),"reject disabled sandbox");
        ok(!valid(policyJson.Replace("C:/fixture","C:/other"),"workspace-write"),"reject extra writable root");
        ok(!valid(policyJson.Replace("restricted","enabled"),"workspace-write"),"reject unrestricted network");
        ok(!valid(policyJson.Replace(":workspace",":read-only"),"read-only"),"reject write in read-only profile");
        ok(valid(policyJson.Replace(":workspace",":read-only").Replace("'write'","'read'"),"read-only"),"durable read-only permission");
        var receipt=new Dictionary<string,object>{{"id","qa-1"},{"clientUserMessageId",a}};
        ok(DesktopSession.OwnQueue(new[]{receipt},"qa-1",a),"wake exact queued input");
        ok(!DesktopSession.OwnQueue(new[]{receipt},"qa-2",a),"ignore different queue item");
        ok(!DesktopSession.OwnQueue(new[]{receipt},"qa-1",b),"ignore input from other client");
        ok(!DesktopSession.OwnQueue(new[]{receipt,receipt},"qa-1",a),"avoid waking a modified queue");
        ok(!DesktopSession.OwnQueue(new object[0],"qa-1",a),"no wake for consumed input");
        ok(DesktopSession.WakeLink(a)=="codex://threads/wake/"+a,"wake URI never selects a conversation");
        ok(DesktopSession.WakeLink(a+"?q=prompt")==""&&DesktopSession.WakeLink("")=="","reject malformed wake links");
        ok(Enumerable.Range(0,34).Where(DesktopSession.WakeDue).SequenceEqual(new[]{0,12}),"one bounded wake retry without replaying input");
        var made=TrayNotice.Created(b,"Guardian 接续 · 示例 (12)",true);
        ok(made.Heading=="已新建接续会话"&&made.Label=="第 12 次接续 · 示例"&&made.Hint=="点击查看会话","toast title and sequence");
        ok(TrayNotice.Created(c,"示例",false).Hint.Contains("可能不在原项目"),"unconfirmed location");
        var alert=TrayNotice.Problem(b,"paused");
        ok(alert.Warning&&alert.Tag!=made.Tag&&alert.Tag.Length==16&&alert.Heading.Contains("暂停"),"warnings keep success toast intact");
        ok(TrayNotice.Problem(c,"unknown").Heading.Contains("待确认")&&TrayNotice.Problem(c,"failed").Heading.Contains("失败"),"distinguish uncertain status and failure");
        string d="2026-12-19 16:00:00 ";
        var lines=new[]{d+"接续已创建 "+a+" -> "+b+" read-only 1050000 B",d+"接续轮次结束 "+b+" failed",d+"接续已创建 "+b+" -> "+c+" read-only 1250000 B",d+"接续轮次结束 "+c+" completed","noise"};
        var rows=TrayRow.Parse(lines,false);
        ok(rows.Count==2&&rows[0].Id==c&&rows[0].Result=="本轮已结束"&&rows[1].Result.Contains("接续"),"ordered recovery chain");
        ok(TrayRow.Parse(lines.Concat(new[]{d+"本次接续暂停 "+c}),false)[0].Result=="接续已暂停","pause result");
        ok(TrayRow.Parse(new[]{d+"接续未确认 "+a+" -> "+b+" RPC=3 Error"},false).Single().Id==b,"uncertain target");
        var suspect=TrayRow.Parse(new[]{d+"疑似拦截 仅记录 3/4 未满足=Size 0 B 会话=12345678 轮次=01234567","invalid"},true);
        ok(suspect.Count==1&&suspect[0].Id==""&&!suspect[0].Result.Contains("3/4"),"private suspected entries");
        var q=new FailureQueue();int sent=0;
        q.Add(a,b,0);q.Drain(134,(x,y)=>true,x=>sent++);ok(sent==0,"wait through retry interval");
        q.Remove(a);q.Drain(135,(x,y)=>true,x=>sent++);ok(sent==0,"no alert after recovery");
        q.Add(a,b,0);q.Drain(136,(x,y)=>false,x=>sent++);ok(sent==0,"no stale alert");
        q.Add(a,b,0);q.Drain(136,(x,y)=>x==a&&y==b,x=>sent++);q.Drain(137,(x,y)=>true,x=>sent++);ok(sent==1,"one verified failure alert");
        q.Add(a,b,0);q.Drain(500,(x,y)=>true,x=>sent++);ok(sent==1,"no wakeup flood");
        ok(!App.AutoOpen,"default no navigation");
        File.WriteAllText(Path.Combine(App.Local,"manual-open.flag"),"");
        ok(!App.AutoOpen,"legacy opt out stays off");
        App.SetAutoOpen(true);ok(App.AutoOpen,"navigation opt in");
        App.SetAutoOpen(false);ok(!App.AutoOpen,"disable navigation");
        try{
            App.SetLogin(true);ok(App.StartOnLogin,"startup on isolated key");
            App.SetLogin(false);ok(!App.StartOnLogin,"startup off isolated key");
        }finally{Registry.CurrentUser.DeleteSubKey(App.RunKey,false);}
        using(var menu=App.Menu()){
            var captions=menu.Items.OfType<ToolStripMenuItem>().Skip(1).Select(x=>x.Text).ToArray();
            ok(String.Join(",",captions)=="打开最近接续,接续记录,疑似拦截记录,设置,运行检查,使用帮助,退出守护","seven tray actions");
            ok(captions.All(t=>t.Length<=10),"short tray captions");
        }
        string prior=Rules.Status;
        try{
            Rules.Status="已安装到 AGENTS.md，新会话生效";
            int inspected=0;
            Dialogs.Inspect=f=>{
                inspected++;
                var all=All(f).ToList();
                ok(all.OfType<Button>().All(v=>v.Text.Length<=10)&&!all.Any(v=>v.Text.Contains("全局检查点")||v.Text.Contains("三项匹配")),"dialog captions "+inspected);
                if(f.Text.StartsWith("设置")){
                    var boxes=all.OfType<CheckBox>().ToArray();
                    ok(boxes.Length==4&&boxes[0].Checked&&boxes[1].Checked&&!boxes[2].Checked&&!boxes[3].Checked,"settings defaults");
                }
                if(f.Text.StartsWith("疑似"))ok(!all.Any(v=>v.Text=="打开会话"),"no link for unverified record");
                if(f.Text.StartsWith("接续记录"))ok(all.OfType<ListView>().Single().Items.Count==2,"history rows rendered");
            };
            Dialogs.Guide(true);Dialogs.Guide(false);Dialogs.Settings(()=>{});Dialogs.Health(()=>null,()=>0,()=>"正在检查",()=>{});
            Dialogs.Records(rows,false);Dialogs.Records(suspect,true);ok(!Dialogs.ConfirmExit(),"cancel exit by default");
            ok(inspected==7,"all main forms constructed");
        }finally{Dialogs.Inspect=null;Rules.Status=prior;}
    }
}
