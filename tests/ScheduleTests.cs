using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Item=ScheduleMove.Item;

static class ScheduleTests {
    static string Id(){return Guid.NewGuid().ToString();}
    static Item Copy(Item a){
        return new Item{Id=a.Id,Owner=a.Owner,Name=a.Name,Prompt=a.Prompt,Rule=a.Rule,
            Status=a.Status,Last=a.Last,Next=a.Next,Changed=a.Changed,Created=a.Created,Notification=a.Notification};
    }
    static void Reject(Action<bool,string> ok,string src,string dst,string label,params Item[] tasks){
        bool rejected=false;
        try{new ScheduleMove(src,dst,tasks.ToList());}catch(InvalidDataException){rejected=true;}
        ok(rejected,label);
    }
    public static void Run(Action<bool,string> ok){
        ok(App.Local.StartsWith(Evidence.Home)&&ScheduleMove.Enabled,"schedule isolated default on");
        ScheduleMove.SetEnabled(false);ok(!ScheduleMove.Enabled,"schedule switch off");
        ScheduleMove.SetEnabled(true);ok(ScheduleMove.Enabled,"schedule switch on");
        var now=new DateTimeOffset(2026,6,14,8,0,0,TimeSpan.FromHours(8));
        var ms=now.ToUnixTimeMilliseconds();
        string src=Id(),dst=Id();
        var a=new Item{Id=Id(),Owner=src,Name="daily",Prompt="daily reminder",Status="ACTIVE",Rule="FREQ=DAILY;BYHOUR=9",
                       Changed=ms-1000,Next=ms+3600000,Created=ms-2000,Notification=""};
        ok(a.Decision(now)=="candidate","daily future");
        Item b=Copy(a);b.Last=ms-10;b.Rule+=";COUNT=1";
        ok(b.Decision(now)=="spent","one shot consumed");
        b.Last=0;ok(b.Decision(now)=="candidate","one shot unused");
        b.Rule="FREQ=DAILY;COUNT=16";b.Last=ms-10;
        ok(b.Decision(now)=="review","finite count never reset");
        b.Prompt="只限北京时间 2026年6月13日";ok(b.Decision(now)=="expired","past date overrides stale next");
        b.Prompt="until 2026-06-14";b.Next+=86400000;ok(b.Decision(now)=="expired","next after window");
        b=Copy(a);b.Rule+=";INTERVAL=2";ok(b.Decision(now)=="review","avoid interval drift");
        b=Copy(a);b.Next=ms+120000;ok(b.Decision(now)=="review","imminent tick");
        b.Next=0;ok(b.Decision(now)=="review","missing time");
        b=Copy(a);b.Rule="FREQ=DAILY;UNTIL=20260614T000000Z";ok(b.Decision(now)=="review","end time ambiguous");
        b=Copy(a);b.Rule="bad";ok(b.Decision(now)=="review","unknown rule");
        b=Copy(a);b.Prompt="password=example";Reject(ok,src,dst,"avoid credential handoff",b);
        b=Copy(a);b.Notification="unknown";Reject(ok,src,dst,"unknown notification",b);
        Reject(ok,src,dst,"duplicate ID",a,a);Reject(ok,src,src,"same source and target",a);
        b=Copy(a);b.Owner=dst;b.Id=Id();Reject(ok,src,dst,"target conflict",a,b);
        var off=Copy(a);off.Id=Id();off.Status="PAUSED";off.Name="manual";
        var unrelated=Copy(a);unrelated.Id=Id();unrelated.Owner=Id();unrelated.Name="other";
        var expired=Copy(a);expired.Id=Id();expired.Prompt="2025-12-03";
        var m=new ScheduleMove(src,dst,new List<Item>{a,off,expired,unrelated});
        var first=m.Message(true,new Work(),now);
        ok(m.Count==2&&ScheduleMove.IsControl(first)&&first.Contains(expired.Id)&&!first.Contains(off.Id)&&!first.Contains(unrelated.Id),"pause exact active owner only");
        ok(!m.ConfirmPause(new List<Item>{a,expired}),"refuse active source");
        var x=Copy(a);x.Status="PAUSED";x.Changed++;x.Next=0;
        var y=Copy(expired);y.Status="PAUSED";y.Changed++;y.Next=0;
        var paused=new List<Item>{x,y};
        ok(!m.ConfirmPause(new List<Item>{x}),"missing task");
        b=Copy(x);b.Last++;ok(!m.ConfirmPause(new List<Item>{b,y}),"trigger while pausing");
        ok(m.ConfirmPause(paused)&&m.Unchanged(paused),"pause verified");
        b=Copy(x);b.Changed++;ok(!m.Unchanged(new List<Item>{b,y}),"concurrent edit");
        var second=m.Message(false,new Work(),now);
        ok(second.Contains(a.Id)&&!second.Contains(expired.Id)&&!second.Contains(off.Id),"resume filters");
        int count;
        ok(m.Verify(paused,out count)&&count==0,"model declined completed task");
        var z=Copy(a);z.Owner=dst;z.Changed+=2;
        b=Copy(z);b.Next++;ok(!m.Verify(new List<Item>{b,y},out count),"time drift");
        b=Copy(z);b.Prompt+=" changed";ok(!m.Verify(new List<Item>{b,y},out count),"prompt drift");
        b=Copy(z);b.Id=Id();ok(!m.Verify(new List<Item>{z,y,b},out count),"unexpected active copy");
        b=Copy(y);b.Owner=dst;b.Status="ACTIVE";ok(!m.Verify(new List<Item>{z,b},out count),"expired never active");
        ok(m.Verify(new List<Item>{z,y},out count)&&count==1,"only live task moved");
        for(int i=0;i<3;i++){
            var t=Id();var next=new ScheduleMove(z.Owner,t,new List<Item>{z});
            next.Message(true,new Work(),now);
            x=Copy(z);x.Changed++;x.Next=0;x.Status="PAUSED";
            ok(next.ConfirmPause(new List<Item>{x}),"chain source inactive "+i);
            next.Message(false,new Work(),now);
            b=Copy(z);b.Changed+=2;b.Owner=t;
            ok(next.Verify(new List<Item>{b},out count)&&count==1&&b.Id==a.Id&&b.Next==a.Next,"chain same ID and time "+i);
            z=b;
        }
        var receipt=new DesktopSession.PauseReceipt("right");
        string call="{\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call\",\"name\":\"exec\",\"input\":\"tools.mcp__codex_app__automation_update({status:'PAUSED'})\"}}";
        string start="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\"right\"}}";
        receipt.Read(start.Replace("right","wrong"));receipt.Read(call);
        ok(!receipt.Seen,"no cross-turn pause receipt");
        receipt.Read(start);receipt.Read(call.Replace("PAUSED","ACTIVE"));
        ok(!receipt.Seen,"activation is not a pause");
        receipt.Read(call);ok(receipt.Seen,"same turn native pause");
        string msg="windows sandbox failed: CreateProcessWithLogonW failed: 1385. Windows security policy blocked the sandbox account from signing in. Check the permissions.";
        ok(WindowsSandbox.Classify(1,"",msg)==1385&&WindowsSandbox.Classify(1,"",msg.Replace("1385.","13850."))!=1385,"extended Windows sandbox diagnostic");
    }
}
