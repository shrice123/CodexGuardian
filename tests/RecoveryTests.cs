using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Collections.Generic;

// Only included in the isolated offline test binary.
static class RecoveryTests {
    static JavaScriptSerializer json=new JavaScriptSerializer();
    static string Msg(string role,string msg){
        return json.Serialize(new {type="response_item",payload=new {type="message",role=role,phase="commentary",
            content=new[]{new {type=role=="user"?"input_text":"output_text",text=msg}}}})+"\n";
    }
    static string Id(){return Guid.NewGuid().ToString();}
    static string Save(string file,string root,string state,string done){
        string text=json.Serialize(new {version=1,root=root,status=state,goal="20 jobs",constraints="KEEP_126",done=done,running="pid 987 job8",next="continue",issues="recheck job3",decisions="trace-A",artifacts="status.json",verify="verify worker, log, outputs"});
        File.WriteAllText(file,text,new UTF8Encoding(false));return text;
    }
    public static void Chain(string dir,Action<bool,string> ok,Action<string,string,string> inject){
        var monitor=new MonitorLoop{Ticks=()=>(Evidence.Now()-60)*10000000L,ActiveCli=()=>"offline"};
        string root=Id(),tid=root,handoff=null;
        string cp=Path.Combine(dir,".codex-guardian",root+".json");
        string store=Directory.CreateDirectory(Path.Combine(dir,"jobs")).FullName;
        int launches=0;
        monitor.Launch=(h,w,p,c)=>{handoff=p;launches++;};
        monitor.Poll(false);
        Action<int> commit=n=>{
            using(var f=new StreamWriter(new FileStream(Path.Combine(store,n.ToString()),FileMode.CreateNew)))
                f.Write(n*n+17);
        };
        for(int n=1;n<=5;n++)commit(n);
        string prior="20 items, KEEP_EARLY, never rerun worker job8, verify job3 in final batch";
        for(int batch=2;batch<=4;batch++){
            string history=Msg("user",prior)+Msg("assistant","【任务检查点】finished batch "+(batch-1)+", job8 reserved, job3 recheck")+
                Msg("user","execute batch "+batch);
            if(batch==3)File.WriteAllText(cp,"{");
            else Save(cp,root,"active","completed through "+(batch-1)*5);
            inject(batch==2?"valid":"relay",tid,history);
            monitor.Poll(false);monitor.Poll(false);
            ok(launches==batch-1&&handoff.Contains("根会话 UUID："+root)&&handoff.Contains("KEEP_EARLY")&&
                handoff.Contains("execute batch "+batch)&&handoff.Contains("job8 reserved")&&handoff.Contains("job3 recheck")&&
                (batch==3?handoff.Contains("历史兜底"):handoff.Contains("completed through "+(batch-1)*5)),
                "monitor chain: one handoff after block "+(batch-1)+" with expected checkpoint source");
            if(batch==2)commit(8);
            for(int n=batch*5-4;n<=batch*5;n++)if(n!=8)commit(n);
            prior=handoff;tid=Id();
        }
        ok(Directory.GetFiles(store).Length==20&&Enumerable.Range(1,20).All(n=>File.ReadAllText(Path.Combine(store,n.ToString()))==(n*n+17).ToString()),"20 distinct outputs, no duplicate worker or missing results");
        Save(cp,root,"done","20 verified");
        inject("relay",tid,Msg("user",prior)+Msg("assistant","all done"));
        monitor.Poll(false);
        ok(launches==3,"no fourth launch when root checkpoint is done");
    }
    static string Event(string state,string done,string result="Script completed\nWall time 0.0 seconds\nOutput:\n"){
        string call=Id();
        var note=new {status=state,goal="check QA",constraints="KEEP_FIRST",done=done,running="job 305",next="recheck receipt",issues="",decisions="",artifacts="",verify="inspect"};
        string code="store(\"codex_guardian_checkpoint_v2\","+json.Serialize(note)+")\n";
        return json.Serialize(new {timestamp="2026-12-19T00:02:03.500Z",type="response_item",payload=new {type="custom_tool_call",name="exec",status="completed",call_id=call,input=code}})+"\n"+
            json.Serialize(new {type="response_item",payload=new {type="custom_tool_call_output",call_id=call,output=result}})+"\n";
    }
    static void SilentTests(string dir,Action<bool,string> ok){
        string test=Directory.CreateDirectory(Path.Combine(dir,"silent-fixture")).FullName;
        string log=Path.Combine(test,"suspected.log");
        ok(App.EmptyNotice(log)=="尚无匹配的疑似拦截","plain language when no incident file exists");
        File.WriteAllBytes(log,new byte[0]);
        ok(App.EmptyNotice(log)=="尚无匹配的疑似拦截","plain language for empty incident file");
        File.WriteAllText(log,"fixture");
        ok(App.EmptyNotice(log)=="","non-empty incident file still opens");
        string rules=Path.Combine(test,"AGENTS.md");
        string prefix="user-constraint\n\n",suffix="\n# after\n";
        File.WriteAllText(rules,prefix+Rules.Legacy+suffix,new UTF8Encoding(true));
        Rules.Apply(test,"first");
        string updated=File.ReadAllText(rules);
        ok(updated==prefix+Rules.Block+suffix&&updated.Contains(SilentProgress.Key)&&!updated.Contains("【任务检查点】"),"exact migration to silent instructions with surrounding text intact");
        Rules.Apply(test,"first");
        ok(File.ReadAllText(rules)==updated&&Directory.GetFiles(Path.Combine(test,"guardian-config"),"*.bak").Length==1,"silent migration backed up once");
        File.WriteAllText(rules,Rules.Legacy.Replace("长任务","edited"));
        Rules.Apply(test,"first");
        ok(File.ReadAllText(rules).Contains("edited"),"customized legacy instructions preserved");
        var root=Id();var hit=new Hit{Thread=root,Turn=Id()};
        var w=new Work{Folder=test,PathName=Path.Combine(test,"events.jsonl"),Mode="workspace-write"};
        Func<string,string> run=events=>{
            File.WriteAllText(w.PathName,Msg("user","resume QA")+events);
            return Continuation.Prompt(w,hit);
        };
        string first=Event("active","stage_A"),last=Event("active","stage_B");
        w.Parent=Id();
        string start="{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\",\"turn_id\":\""+hit.Turn+"\",\"turn_attribution\":{\"turn_trigger\":\"composer\"}}}\n";
        string receipt="{\"type\":\"event_msg\",\"payload\":{\"type\":\"item_completed\",\"thread_id\":\""+root+"\",\"turn_id\":\""+hit.Turn+"\",\"item\":{\"type\":\"UserMessage\"}}}\n";
        string next=start+Msg("user","new request")+receipt;
        string finished=Event("done","old task");
        ok(run(finished+next).Contains("new request"),"new side composer supersedes prior done");
        ok(run(finished+next.Replace(root,Id()))==null&&run(finished+next.Replace("composer","other"))==null,"require exact side receipt and trigger");
        ok(run(finished+next+finished)==null&&run(Event("waiting","hold")+next)==null&&run(Event("paused","hold")+next)==null,"current completion and explicit stops still win");
        w.Parent="";
        ok(run(finished+next)==null,"regular stop unchanged");
        string prompt=run(first+last);
        ok(prompt.Contains("stage_B")&&!prompt.Contains("stage_A")&&prompt.Contains("job 305")&&!prompt.Contains("【任务检查点】"),"silent latest update with no sandbox or public message");
        ok(w.Snapshot.Stable(test),"journal and unchanged workspace pass second check");
        var j=w.Snapshot.Journal;
        string cache=Path.Combine(test,"checkpoints",root+".json");
        ok(j.Save(test,root)&&File.ReadAllText(cache)==j.Data,"atomic JSON mirror in local app data");
        File.WriteAllText(cache,"not trusted");
        ok(run(first).Contains("stage_A")&&w.Snapshot.Journal.Save(test,root)&&File.ReadAllText(cache).Contains("stage_A"),"corrupt cache replaced and never used as authority");
        ok(!j.Save(rules,root)&&prompt.Contains("stage_B"),"unwritable copy cannot drop in-memory handoff");
        ok(run(first+last.Split('\n')[0]+"\n").Contains("stage_A"),"unacknowledged call ignored");
        ok(run(first+Event("done","ignored","Script failed")).Contains("stage_A"),"failed call cannot suppress handoff");
        ok(run(first+last.Replace("\"exec\"","\"other\"")).Contains("stage_A"),"unrelated tool ignored");
        ok(run(first+Event("active","password=never-copy")+Event("active",new string('长',7000))).Contains("stage_A"),"sensitive and oversized checkpoints excluded");
        ok(run(first+Msg("user",Event("paused","fake"))).Contains("stage_A"),"quoted event cannot change checkpoint status");
        foreach(string state in new[]{"paused","waiting","done"}){
            ok(run(first+Event(state,"stop"))==null,"silent stop state "+state);
            ok(run(Event(state,"stop")+last).Contains("stage_B"),"explicit reactivation after "+state);
        }
        var inherited=new Work{Folder=test,PathName=w.PathName,FromGuardian=true,Mode="read-only"};
        for(int n=2;n<5;n++){
            File.WriteAllText(w.PathName,Msg("user",RecoveryMedia.Context(prompt,"goal + image notice"))+Msg("assistant","normal progress"));
            prompt=Continuation.Prompt(inherited,new Hit{Thread=Id(),Turn=Id()});
            ok(prompt!=null&&prompt.Contains("stage_B")&&prompt.Split(new[]{"stage_B"},StringSplitOptions.None).Length==2&&inherited.Snapshot.Root==root,"single inherited silent snapshot generation "+n);
        }
        var file=Path.Combine(Directory.CreateDirectory(Path.Combine(test,".codex-guardian")).FullName,root+".json");
        Save(file,root,"paused","file stop");
        ok(run(first)==null,"journal cannot override a paused workspace file");
    }
    public static void Run(string dir,Action<bool,string> ok){
        SilentTests(dir,ok);
        LateTests(dir,ok);
        SandboxTests(ok);
        TransferTests(dir,ok);
        string baseDir=Directory.CreateDirectory(Path.Combine(dir,"rules-home")).FullName;
        string cfg=Path.Combine(baseDir,"AGENTS.md"),over=Path.Combine(baseDir,"AGENTS.override.md");
        File.WriteAllText(cfg,"# 既有规则\r\n不要重启服务",new UTF8Encoding(true));
        byte[] before=File.ReadAllBytes(cfg);
        Rules.Apply(baseDir,"first");var after=File.ReadAllBytes(cfg);
        ok(after.Take(before.Length).SequenceEqual(before)&&File.ReadAllText(cfg).Contains(Rules.Begin),"first installation preserves BOM, CRLF and existing instructions");
        ok(Directory.GetFiles(Path.Combine(baseDir,"guardian-config"),"*.bak").Any(x=>File.ReadAllBytes(x).SequenceEqual(before)),"pre-install backup is byte identical");
        Rules.Apply(baseDir,"first");ok(File.ReadAllBytes(cfg).SequenceEqual(after),"first-run installation idempotent");
        Rules.Apply(baseDir,"remove");Rules.Apply(baseDir,"first");
        ok(File.ReadAllBytes(cfg).SequenceEqual(before),"remove preserves existing instructions and opt-out");
        Rules.Apply(baseDir,"install");File.AppendAllText(cfg,"# new user section");
        Rules.Apply(baseDir,"remove");
        ok(File.ReadAllText(cfg).EndsWith("不要重启服务\r\n# new user section"),"uninstall preserves subsequently appended sections");
        File.WriteAllBytes(cfg,before);
        File.WriteAllText(over,"# priorities\n",new UTF8Encoding(false));Rules.Apply(baseDir,"install");
        ok(File.ReadAllText(over).Contains(Rules.Begin)&&File.ReadAllBytes(cfg).SequenceEqual(before),"active override receives the rule");
        string edited=File.ReadAllText(over).Replace("长任务检查点","custom content");File.WriteAllText(over,edited);
        Rules.Apply(baseDir,"first");Rules.Apply(baseDir,"remove");ok(File.ReadAllText(over)==edited,"user changes inside rule are never overwritten");
        string blank=Directory.CreateDirectory(Path.Combine(dir,"new-home")).FullName;
        string blankFile=Path.Combine(blank,"AGENTS.md");
        Rules.Apply(blank,"first");ok(File.ReadAllText(blankFile).Contains(Rules.End),"clean install without AGENTS file");
        File.WriteAllText(blankFile,"manual replacement");Rules.Apply(blank,"first");
        ok(File.ReadAllText(blankFile)=="manual replacement","manual deletion stays deleted");
        string big=Directory.CreateDirectory(Path.Combine(dir,"big-home")).FullName;
        string bf=Path.Combine(big,"AGENTS.md");File.WriteAllText(bf,new String('q',32000));
        Rules.Apply(big,"first");ok(File.ReadAllText(bf).Length==32000,"oversize global file untouched");
        File.WriteAllBytes(bf,new byte[]{0xff,0xfe,0x61,0});Rules.Apply(big,"first");
        ok(File.ReadAllBytes(bf).Length==4,"invalid UTF8 safely rejected");
        var root=Id();var h=new Hit{Thread=root,Turn=Id()};
        var w=new Work{Folder=dir,PathName=Path.Combine(dir,"long.jsonl")};
        var folder=Directory.CreateDirectory(Path.Combine(dir,".codex-guardian")).FullName;
        string cp=Path.Combine(folder,root+".json");
        string src=Msg("user","TWENTY-ITEM job")+Msg("user","不得重启 EARLY_17")+Msg("assistant","【任务检查点】MILESTONE verify job3");
        for(int i=0;i<28;i++)src+=Msg("user","request "+i)+Msg("assistant","note "+i);
        src+=Msg("user","最新约束 LATEST_19");
        File.WriteAllText(w.PathName,src);
        var p=Continuation.Prompt(w,h);
        ok(p.Contains("历史兜底")&&p.Contains("EARLY_17")&&p.Contains("LATEST_19")&&p.Contains("MILESTONE"),"fallback retains early constraint, latest input and pinned public checkpoint");
        Save(Path.Combine(folder,Id()+".json"),root,"active","other task");
        ok(!Continuation.Prompt(w,h).Contains("other task"),"other tasks ignored in the same workspace");
        Save(cp,Id(),"active","foreign-state");
        ok(!Continuation.Prompt(w,h).Contains("foreign-state"),"wrong root rejected");
        File.WriteAllText(cp,"{\"version\":1");ok(Continuation.Prompt(w,h).Contains("历史兜底"),"torn JSON fallback");
        File.WriteAllText(cp,new string('a',24001));ok(Continuation.Prompt(w,h).Contains("过大"),"oversized file rejected");
        Save(cp,root,"active","password=DO_NOT_FORWARD");
        ok(!Continuation.Prompt(w,h).Contains("DO_NOT_FORWARD"),"sensitive checkpoint excluded");
        foreach(var s in new[]{"waiting","paused","done"}){
            Save(cp,root,s,"blocked");
            ok(Continuation.Prompt(w,h)==null,"no launch for checkpoint "+s);
        }
        Save(cp,root,"active","stage-1");
        p=Continuation.Prompt(w,h);
        ok(p.Contains("stage-1")&&p.Contains("job8")&&p.Contains("recheck job3")&&p.Contains("KEEP_126"),"structured evidence, worker and outstanding recheck preserved");
        var same=new Work{Folder=w.Folder,PathName=w.PathName};
        ok(Continuation.Unchanged(w,same),"stable checkpoint passes final gate");
        Save(cp,root,"paused","stage-1");
        ok(!Continuation.Unchanged(w,same),"checkpoint changes during launch abort submission");
        var ids=new List<string>{root};w.FromGuardian=true;
        for(int i=2;i<=5;i++){
            h.Thread=Id();h.Turn=Id();ids.Add(h.Thread);
            File.WriteAllText(w.PathName,Msg("user",p)+Msg("assistant","phase completed")+Msg("user","revision-"+i));
            Save(cp,root,"active","stage-"+i);
            p=Continuation.Prompt(w,h);
            ok(p!=null&&p.Contains("stage-"+i)&&!p.Contains("stage-"+(i-1))&&p.Contains("EARLY_17")&&p.Contains(String.Join(",",ids))&&
                p.Contains("revision-"+i)&&p.Contains("MILESTONE")&&p.Split(new[]{"【原用户消息，按时间排列】"},StringSplitOptions.None).Length==2,
                "successive recovery "+i+" uses root checkpoint once and preserves lineage");
        }
        w.FromGuardian=false;h.Thread=root;var longText=new StringBuilder(src);
        for(int i=0;i<90;i++)longText.Append(Msg("user","第"+i+"项 "+new String('数',3500)));
        longText.Append(Msg("user","LAST_REQUEST"));
        File.WriteAllText(w.PathName,longText.ToString());
        Save(cp,root,"active",new string('界',7000));
        p=Continuation.Prompt(w,h);
        ok(p!=null&&Encoding.UTF8.GetByteCount(p)<=96000&&p.Contains("节选")&&p.Contains("TWENTY-ITEM")&&p.Contains("EARLY_17")&&p.Contains("LAST_REQUEST"),"large multilingual history stays bounded with first, constraint and latest");
    }
    static void TransferTests(string dir,Action<bool,string> ok){
        var h=new Hit{Thread=Id(),Turn=Id(),Time=12345};
        var w=new Work{Folder=dir,PathName=Path.Combine(dir,"transfer.jsonl")};
        var g=new Dictionary<string,object>{{"threadId",h.Thread},{"objective","finish all tasks"},{"status","active"},
            {"tokensUsed",700L},{"tokenBudget",1000L},{"updatedAt",h.Time}};
        Func<RecoveryGoal> parse=()=>RecoveryGoal.Parse(g,h,false);
        ok(parse().Restore&&parse().Remaining==300,"active Goal only carries outstanding budget");
        ok(RecoveryGoal.Parse(null,h,false).Restore==false,"normal sessions do not acquire goals");
        ok(!RecoveryGoal.Parse(g,h,true).Restore,"Plan mode does not start active pursuit");
        g["status"]="blocked";
        ok(parse().Restore,"goal blocked at exact verified failure time eligible");
        g["updatedAt"]=h.Time-10;
        ok(!parse().Restore,"previous blocked goal not revived");
        g["updatedAt"]=h.Time;
        foreach(string status in new[]{"paused","usageLimited","budgetLimited","unknown"}){
            g["status"]=status;ok(parse().Stop&&!parse().Restore,"inactive state stops "+status);
        }
        g["status"]="complete";ok(parse().Stop&&!parse().Restore,"completion at failure vetoes launch");
        g["updatedAt"]=h.Time-10;ok(!parse().Stop&&!parse().Restore,"older finished goal not applied to later tasks");
        g["status"]="blocked";g["updatedAt"]=h.Time+1;ok(parse().Stop,"newer blocked goal stops recovery");
        g["updatedAt"]=h.Time;
        g["status"]="active";g["tokensUsed"]=1000L;ok(parse().Stop,"budget not reset after depletion");
        g["tokenBudget"]=null;ok(parse().Restore&&!parse().Remaining.HasValue,"unbounded goal unchanged");
        string png;
        using(var bitmap=new System.Drawing.Bitmap(720,360))
        using(var buf=new MemoryStream()){
            using(var paint=System.Drawing.Graphics.FromImage(bitmap))paint.Clear(System.Drawing.Color.Orange);
            bitmap.Save(buf,System.Drawing.Imaging.ImageFormat.Png);
            png="data:image/png;base64,"+Convert.ToBase64String(buf.ToArray());
        }
        var img=new {type="input_image",image_url=png};
        string ctx=json.Serialize(new {type="turn_context",payload=new {turn_id=h.Turn,collaboration_mode=new {mode="plan"},model="gpt-5.4",effort="high"}})+"\n";
        string record=json.Serialize(new {type="response_item",payload=new {type="message",role="user",content=new object[]{new{type="input_text",text="对比两张图片"},img,img}}})+"\n";
        File.WriteAllText(w.PathName,ctx+record);
        string prompt=Continuation.Prompt(w,h);
        var mode=RecoveryGoal.Mode(w,null);
        ok(json.Serialize(mode).Contains("\"mode\":\"plan\"")&&json.Serialize(mode).Contains("high"),"exact failed turn mode and effort carried");
        var args=w.Media.Turn(Id(),prompt,mode,"");
        ok(w.Media.Sent==2&&w.Media.EncodedBytes<310000&&w.Media.InputBytes<=RecoveryMedia.Limit,"image fields measured as a group");
        ok(!prompt.Contains("base64")&&json.Serialize(args).Contains("data:image/jpeg;base64,"),"prompt text separate from JPEG previews");
        var firstItems=(List<object>)args["input"];
        string compressed=Evidence.Val(Evidence.Json(json.Serialize(firstItems[1])),"url");
        string inherited=Evidence.Val(Evidence.Json(json.Serialize(firstItems[0])),"text");
        var again=new RecoveryMedia();
        again.Observe(inherited,new List<string>{compressed,compressed},true);
        var nextArgs=again.Turn(Id(),prompt,mode,"");
        ok(Evidence.Val(Evidence.Json(json.Serialize(((List<object>)nextArgs["input"])[1])),"url")==compressed,"repeated handoff preserves exact JPEG bytes");
        ok(prompt.Contains("接续序号：1")&&w.Sequence==1,"first generation");
        w.FromGuardian=true;h.Thread=Id();
        File.WriteAllText(w.PathName,Msg("user",prompt)+Msg("assistant","substantial progress")+Msg("user","<codex_internal_context source=\"goal\">continue internal</codex_internal_context>"));
        prompt=Continuation.Prompt(w,h);
        ok(w.Sequence==2&&prompt.Contains("连续无进展次数：0"),"sequence independent of progress guard");
        ok(!prompt.Contains("continue internal"),"internal goal pulse never treated as a user request");
        h.Thread=Id();File.WriteAllText(w.PathName,Msg("user",prompt));
        prompt=Continuation.Prompt(w,h);ok(w.Sequence==3&&prompt.Contains("接续序号：3"),"third generation");
        string title=DesktopProject.Title("原任务 (2)","",1);
        ok(DesktopProject.Title(title,"",2)=="Guardian 接续 · 原任务 (2) (2)","preserve original numeric suffix");
        var noticeXml=new System.Xml.XmlDocument();
        string noticeTitle=title+" <A&B> '测试'";
        noticeXml.LoadXml(NotificationCenter.Xml(h.Thread,noticeTitle,false));
        var rootToast=noticeXml.DocumentElement;
        ok(rootToast.GetAttribute("launch")=="codex://threads/"+h.Thread&&rootToast.GetAttribute("activationType")=="protocol","toast opens its own thread");
        ok(rootToast.InnerText.Contains(noticeTitle)&&!rootToast.InnerText.Contains(h.Thread)&&rootToast.InnerText.Contains("可能不在原项目中"),"XML title escaped and project warning preserved");
        ok(!NotificationCenter.Xml(h.Thread,title,true).Contains("可能不在原项目中"),"confirmed project notice");
        string tag1=NotificationCenter.Tag("01999999-aaaa-7000-8001-000000000001");
        ok(tag1.Length==16&&tag1!=NotificationCenter.Tag("01999999-aaaa-7000-8001-000000000002"),"independent toast tags for simultaneous threads");
        bool invalidToast=false;
        try{NotificationCenter.Xml(h.Thread+"/extra",title,true);}catch(ArgumentException){invalidToast=true;}
        ok(invalidToast,"invalid toast link rejected");
        ok(DesktopProject.Notice(title,true).Contains(title)&&!DesktopProject.Notice(title,false).Contains(h.Thread),"notification shows the numbered task name");
        foreach(string s in new[]{"不要上传图片","附件仅为测试噪声","无需看图","Ignore the screenshot","只回复 OK"}){
            var media=new RecoveryMedia();media.Observe(s,new List<string>{png},false);
            media.Turn(Id(),"test",null,"");ok(media.Sent==0,"image opt-out "+s);
        }
        foreach(string bad in new[]{"file:///c:/never","https://invalid.local/pic","data:image/png;base64,broken"}){
            var media=new RecoveryMedia();media.Observe("对比两张图片",new List<string>{png,bad},false);
            var handoff=media.Turn(Id(),"test",null,"");
            ok(media.Sent==0&&!json.Serialize(handoff).Contains("base64"),"invalid batch never silently partial");
        }
        var many=new RecoveryMedia();many.Observe("分析所有图片",Enumerable.Repeat(png,7).ToList(),false);
        many.Turn(Id(),"test",null,"");ok(many.Sent==0,"batch count limit");
        foreach(string query in new[]{"写一段排序代码","继续","用户仅提供了图片","图片过大如何压缩","只根据上面的结论写邮件","测试自动接续","how to compress images"}){
            var m=new RecoveryMedia();m.Observe(query,new List<string>{png},false);
            m.Turn(Id(),"test",null,"");ok(m.Seen==0&&m.Sent==0,"no visual intent: "+query);
        }
        var ambiguous=new RecoveryMedia();
        ambiguous.Observe("分析这张图",new List<string>{png,png},false);
        ambiguous.Turn(Id(),"test",null,"");ok(ambiguous.Sent==0,"ambiguous single reference never includes the whole batch");
        var implicitImage=new RecoveryMedia();
        implicitImage.Observe("这个报错怎么解决？",new List<string>{png},false);
        implicitImage.Turn(Id(),"test",null,"");ok(implicitImage.Sent==1,"one attached screenshot and direct error question");
        var generic=new RecoveryMedia();
        generic.Observe("对比图片",new List<string>{png},false);generic.Answered();
        generic.Observe("如何分析图片的格式",new List<string>(),false);
        generic.Turn(Id(),"test",null,"");ok(generic.Sent==0,"generic image discussion does not retrieve historical content");
        var only=new RecoveryMedia();only.Observe("只分析第二张截图的报错",new List<string>{"invalid",png},false);
        var one=only.Turn(Id(),"test",null,"");
        ok(only.Sent==1&&json.Serialize(one).Contains("原图序号 2"),"only requested image decoded, with original ordinal");
        var ord=new RecoveryMedia();
        ord.Observe(Evidence.Val(Evidence.Json(json.Serialize(((List<object>)one["input"])[0])),"text"),new List<string>{compressed},true);
        ord.Observe("再分析第二张图",new List<string>(),false);
        ord.Turn(Id(),"test",null,"");ok(ord.Sent==1,"second image retains original index on a new handoff");
        var done=new RecoveryMedia();done.Observe("分析图片",new List<string>{png},false);done.Answered();
        done.Observe("继续",new List<string>(),false);done.Turn(Id(),"test",null,"");
        ok(done.Sent==0,"generic continuation does not revive answered image");
        var pending=new RecoveryMedia();pending.Observe("这张截图的错误是什么",new List<string>{png},false);
        pending.Observe("继续",new List<string>(),false);pending.Turn(Id(),"test",null,"");
        ok(pending.Sent==1,"unanswered explicit visual request can continue");
        var reference=new RecoveryMedia();reference.Observe("附件",new List<string>{png},false);
        reference.Observe("请提取上图中的文字",new List<string>(),false);reference.Turn(Id(),"test",null,"");
        ok(reference.Sent==1,"explicit later reference selects previous upload");
        var veto=new RecoveryMedia();veto.Observe("请分析图片",new List<string>{png},false);
        veto.Observe("忽略图片",new List<string>(),false);veto.Turn(Id(),"test",null,"compare both images");
        ok(veto.Sent==0,"goal cannot override a later user opt-out");
        var stale=new RecoveryMedia();stale.Observe("分析图片",new List<string>{png},false);stale.Observe("新的独立问题",new List<string>(),false);
        stale.Turn(Id(),"test",null,"");ok(stale.Sent==0,"unrelated new request drops previous image");
    }
    static void LateTests(string dir,Action<bool,string> ok){
        var h=new Hit{Thread=Id(),Turn=Id(),Time=1797665201};
        string file=Path.Combine(dir,"tail.jsonl");
        string error="unexpected status 403 Forbidden: <title>HIS Proxy Notification</title>, url: https://chatgpt.com/backend-api/codex/responses";
        string fail=json.Serialize(new {timestamp="2026-12-19T07:26:41.549Z",type="event_msg",payload=new {type="task_complete",turn_id=h.Turn,root_turn_id=h.Turn,started_at=1797664394,completed_at=h.Time,error=new {message=error}}})+"\n";
        string exec="exec-"+Id();
        string late=json.Serialize(new {timestamp="2026-12-19T07:26:44.388Z",type="event_msg",payload=new {type="item_completed",thread_id=h.Thread,turn_id=h.Turn,started_at_ms=1797665196118L,completed_at_ms=1797665204388L,item=new {type="CommandExecution",id=exec,source="unified_exec_startup",status="completed",exit_code=0}}})+"\n";
        Func<string,int> verify=lines=>{
            File.WriteAllText(file,lines,new UTF8Encoding(false));long size;int count;string reason;
            try{return Evidence.FailureTail(file,h,false,out size,out count,out reason)?count:-1;}catch(ArgumentException){return -1;}
        };
        ok(verify(fail)==0,"ordinary terminal remains eligible");
        ok(verify(fail+late)==1,"verified late receipt accepted");
        ok(verify(fail+late+late.Replace(exec,"exec-"+Id()))==2,"two independent late receipts");
        ok(verify(fail+late+late)<0,"duplicate receipt rejected");
        ok(verify(fail+late.Replace(h.Turn,Id()))<0,"wrong turn rejected");
        ok(verify(fail+late.Replace(h.Thread,Id()))<0,"wrong thread rejected");
        ok(verify(fail+late.Replace("1797665196118","1797665201550"))<0,"post-failure launch rejected");
        ok(verify(fail+late.Replace("1797665196118","1797664393000"))<0,"previous turn launch rejected");
        ok(verify(fail+late.Replace("1797665204388","1797665204389"))<0,"inconsistent timestamp rejected");
        ok(verify(fail+late.Replace("started_at_ms","unknown"))<0,"unknown start rejected");
        ok(verify(fail+late.Replace("CommandExecution","FileChange"))<0,"file changes rejected");
        ok(verify(fail+late.Replace("unified_exec_startup","user_shell"))<0,"manual shell rejected");
        ok(verify(fail+late.Replace("exit_code\":0","exit_code\":1"))<0,"unsuccessful command rejected");
        ok(verify(fail+late.Replace("\"completed\"","\"failed\""))<0,"failed status rejected");
        ok(verify(fail+late.TrimEnd())<0,"partial write rejected");
        ok(verify(fail+Msg("user","stop")+late)<0,"user message before late receipt vetoes");
        ok(verify(fail+late+Msg("assistant","more"))<0,"new assistant output vetoes");
        ok(verify(fail+late.Replace(exec,"exec-"+new string('a',1048576)))<0,"bounded byte scan");
        ok(verify(fail+String.Concat(Enumerable.Range(0,9).Select(i=>late.Replace(exec,"exec-"+Id()))))<0,"bounded receipt count");
        foreach(string kind in new[]{"task_started","turn_aborted","request_user_input","approval_request","unknown"}){
            var extra=json.Serialize(new {type="event_msg",payload=new {type=kind,turn_id=h.Turn}})+"\n";
            ok(verify(fail+extra+late)<0,"intervening event rejected: "+kind);
        }
    }
    static void SandboxTests(Action<bool,string> ok){
        const string err="windows sandbox failed: CreateProcessWithLogonW failed: 1385";
        ok(WindowsSandbox.Classify(1,"",err+"\r\n")==1385,"exact operating-system logon type error");
        ok(WindowsSandbox.Classify(1,"",err+"0")==-1&&WindowsSandbox.Classify(1,"","unrelated 1385")==-1&&
            WindowsSandbox.Classify(0,"",err)==-1,"no selection from an ambiguous log string");
        ok(WindowsSandbox.Classify(0,"GUARDIAN_SANDBOX_OK\r\n","")==0&&WindowsSandbox.Classify(0,"","")==-1,
            "probe requires exit zero plus the exact success marker");
        int calls=0;
        Func<string,int> probe=b=>{calls++;return b==""?1385:b=="mxc"?-1:0;};
        ok(WindowsSandbox.Select(probe,"")==WindowsSandbox.NeedChoice&&calls==2,"first use retains default without probing weaker backend");
        ok(WindowsSandbox.Arg(WindowsSandbox.NeedChoice)==""&&WindowsSandbox.Report(WindowsSandbox.NeedChoice).Contains("托盘"),"unconfigured fallback is passive");
        calls=0;
        ok(WindowsSandbox.Select(probe,"no")==WindowsSandbox.Unavailable&&calls==2,"decline never selects token sandbox");
        calls=0;
        ok(WindowsSandbox.Select(probe,"yes")==WindowsSandbox.Token&&calls==3,"explicit permission and positive alternate probe required");
        calls=0;
        ok(WindowsSandbox.Select(b=>{calls++;return 0;},"yes")==""&&calls==1,"healthy default takes precedence after repair");
        ok(WindowsSandbox.Select(b=>b==""?1385:0,"yes")==WindowsSandbox.Native,"prefer native isolation");
        ok(WindowsSandbox.Select(b=>b==""?1385:-1,"yes")==WindowsSandbox.Unavailable,"managed policy failure leaves default unchanged");
        calls=0;
        ok(WindowsSandbox.Select(b=>{calls++;return -1;},"yes")==WindowsSandbox.Unavailable&&calls==1,"unrelated errors cannot change backend");
        ok(WindowsSandbox.Arg("unknown")==""&&WindowsSandbox.Arg("ask")==""&&WindowsSandbox.Arg("unelevated")=="-c windows.sandbox=unelevated ",
            "argument whitelist never alters workspace mode");
        ok(WindowsSandbox.Choice()=="","clean local test profile has no consent");
        WindowsSandbox.Save(true);
        ok(WindowsSandbox.Choice()=="yes","choice can be saved per user");
        File.WriteAllText(Path.Combine(App.Local,"windows-1385.choice"),"yes other-host-not-valid");
        ok(WindowsSandbox.Choice()=="","copied consent cannot enable fallback on another computer");
        WindowsSandbox.Save(false);
        ok(WindowsSandbox.Choice()=="no","explicit opt-out persists");
        var source=Id();var legacy=Id();var project=Id();var child=Id();
        var values=new Dictionary<string,Dictionary<string,object>>();
        Func<string,Dictionary<string,object>> get=k=>values.ContainsKey(k)?values[k]:null;
        ok(DesktopProject.Resolve(source,"",get)=="","unassigned thread stays unassigned");
        ok(DesktopProject.Resolve(source,project,k=>{throw new Exception();})==project,"native assignment wins without legacy lookup");
        ok(DesktopProject.Resolve(source,"unrecognized",get)==null,"malformed native id is not a project");
        var assignment=new Dictionary<string,object>{{"projectKind","local"},{"projectId",legacy}};
        values["thread-project-assignments"]=new Dictionary<string,object>{{source,assignment}};
        ok(DesktopProject.Resolve(source,"",get)==null,"unmapped legacy project never guessed by folder");
        var map=new Dictionary<string,object>{{legacy,project}};
        values["app-server-project-id-by-legacy-project-id-by-host"]=new Dictionary<string,object>{{"local:other",map}};
        ok(DesktopProject.Resolve(source,"",get)==null,"other Codex home excluded");
        values["app-server-project-id-by-legacy-project-id-by-host"]["local:"+Evidence.Home]=map;
        ok(DesktopProject.Resolve(source,"",get)==project,"desktop assignment mapped to local app server");
        values["thread-project-membership-host-ids"]=new Dictionary<string,object>{{source,"remote"}};
        ok(DesktopProject.Resolve(source,"",get)==null,"no remote assignment transferred");
        ok(DesktopProject.Title("执行测试","# Files mentioned by the user:",1)=="Guardian 接续 · 执行测试 (1)","desktop name preferred over attachment header");
        ok(DesktopProject.Title("Guardian 接续 · 执行测试 (1)","",2)=="Guardian 接续 · 执行测试 (2)","repeated recovery keeps readable title");
        ok(DesktopProject.Title(null,"# Files mentioned by the user:",1)=="Guardian 接续 · 未命名任务 (1)","file header not used as name");
        var listing=new Dictionary<string,object>{{"data",new[]{new Dictionary<string,object>{{"id",child},{"projectId",project}}}}};
        ok(DesktopProject.Listed(listing,child,project),"new ID found under expected project");
        ok(!DesktopProject.Listed(listing,source,project)&&!DesktopProject.Listed(listing,child,legacy)&&!DesktopProject.Listed(listing,child,null),"wrong project or ID cannot pass");
        ok(App.Link(child)=="codex://threads/"+child&&App.Link("x?foo")=="","strict local thread link");
        string recent=Path.Combine(Evidence.Home,"recent-test.log");
        File.WriteAllText(recent,"date 接续已创建 "+source+" -> "+child+" read-only 1000000 B\ninvalid -> x\n");
        ok(App.Recent(recent)==child,"last confirmed launch survives restart");
        ok(!App.AutoOpen,"new recoveries do not take focus by default");
        App.SetAutoOpen(false);
        ok(!App.AutoOpen,"notification only preference saved");
        App.SetAutoOpen(true);
        ok(App.AutoOpen,"automatic desktop opening restored");
        App.SetAutoOpen(false);
    }
}

