using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Obj=System.Collections.Generic.Dictionary<string,object>;
class Live{
 static Assembly a=Assembly.LoadFile(Path.GetFullPath(@"..\OfflineTests.exe"));
 static BindingFlags all=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
 static object session;
 static object New(string n){return Activator.CreateInstance(a.GetType(n));}
 static void Set(object target,string key,object value){target.GetType().GetField(key,all).SetValue(target,value);}
 static object Get(object target,string key){return target.GetType().GetField(key,all).GetValue(target);}
 static object Call(string key,params object[] args){return session.GetType().GetMethod(key,all).Invoke(session,args);}
 static object Static(string cls,string key,params object[] args){return a.GetType(cls).GetMethod(key).Invoke(null,args);}
 static Obj Rpc(string key,object args){return (Obj)Call("Call",key,args);}
 public static void Main(string[] args){
  string path=Environment.GetEnvironmentVariable("CODEX_HOME");
  if(!path.StartsWith(Environment.CurrentDirectory+@"\",StringComparison.OrdinalIgnoreCase)||!File.Exists(Path.Combine(path,"fixture.jsonl")))throw new Exception();
  string prior=args[1];
  bool queued=Environment.GetEnvironmentVariable("GUARDIAN_FIXTURE_QUEUE")=="1";
  bool writable=queued&&args.Length==4;
  string permission=writable?"workspace-write":"read-only";
  object h=New("Hit"),w=New("Work");
  Set(h,"Thread",prior);Set(h,"Turn",args[2]);Set(w,"Folder",path);Set(w,"PathName",Path.Combine(path,"fixture.jsonl"));Set(w,"Mode",permission);
  if(args.Length>3){
   string[] files=Directory.GetFiles(Path.Combine(path,"sessions"),"*-"+prior+".jsonl",SearchOption.AllDirectories);
   if(files.Length!=1)throw new Exception("source file");
   Set(w,"FromGuardian",true);Set(w,"PathName",files[0]);
  }
  string text=(string)Static("Continuation","Prompt",w,h);
  if((int)Get(w,"Sequence")!=args.Length-2||text.Contains("<codex_internal_context"))throw new Exception("generation");
  Console.WriteLine("sequence "+Get(w,"Sequence"));
  if(text==null||text.Contains("base64")||Get(w,"Collaboration").ToString()!="default"){Console.Error.WriteLine("parse failed: null="+(text==null)+" mode="+Get(w,"Collaboration")+" scheduled="+Get(w,"Scheduled"));Environment.ExitCode=1;return;}
  session=Activator.CreateInstance(a.GetType("DesktopSession"),new object[]{args[0],path,permission});
  var proc=(Process)Get(session,"process");
  proc.Start();proc.BeginErrorReadLine();
  var input=new StreamWriter(proc.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};Set(session,"input",input);
  object desktop=null;

  try{
   Rpc("initialize",new {clientInfo=new {name="codex_guardian",title="Codex Guardian",version="0.5.6"},capabilities=new {experimentalApi=true}});
   input.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
   var source=(Obj)Call("Source",prior);
   string parent=Environment.GetEnvironmentVariable("GUARDIAN_PARENT");
   if(!String.IsNullOrEmpty(parent)){
    if((string)source["attachedToThreadId"]!=parent)throw new Exception("wrong source");
    Set(w,"Parent",parent);Set(w,"SourceId",prior);
   }
   var state=(Obj)Call("GoalOf",prior);
   Console.WriteLine("previous "+state["status"]+" used "+state["tokensUsed"]);
   Set(h,"Time",Convert.ToInt64(state["updatedAt"]));
   var goal=Static("RecoveryGoal","Parse",state,h,false);
   var mode=Static("RecoveryGoal","Mode",w,source);
   var thread=(Obj)Call("Create",w,"");
   string id=(string)thread["id"];Set(session,"id",id);
   if(!String.IsNullOrEmpty(parent)&&!(bool)Call("Confirm",""))throw new Exception("not listed under parent");
   if(!queued)Call("Submit",w,text,mode,goal);
   else{
    var owner=session;
    int wakes=0;
    Action<string> wake=tid=>{
     if(++wakes!=1||tid!=id)throw new Exception("duplicate wake");
     desktop=Activator.CreateInstance(a.GetType("DesktopSession"),new object[]{args[0],path,permission});
     try{
      session=desktop;
      Call("Connect");Set(session,"id",tid);
      var r=Rpc("thread/resume",new {threadId=tid,excludeTurns=true});
      if((string)r["approvalPolicy"]!="never"||(string)((Obj)r["sandbox"])["type"]!=(writable?"workspaceWrite":"readOnly")||
         (string)((Obj)r["activePermissionProfile"])["id"]!=(writable?":workspace":":read-only")||
         (string)((Obj)r["collaborationMode"])["mode"]!="default")throw new Exception("resume policy/mode");
     }finally{session=owner;}
    };
    Call("QueueDesktop",w,text,mode,goal,"Guardian fixture "+(args.Length-2),"",new Func<bool>(()=>true),wake);
    if(wakes!=1)throw new Exception("desktop not called");
    Console.WriteLine("queued once, consumed by separate desktop, settings retained");
   }
   var m=Get(w,"Media");
   Console.WriteLine("sent "+Get(m,"Sent")+" encoded "+Get(m,"EncodedBytes")+" inputs "+Get(m,"InputBytes"));
   var active=(Obj)Call("GoalOf",id);
   Console.WriteLine("child "+active["status"]+" budget "+active["tokenBudget"]);
   if((string)active["status"]!="active"||(string)active["objective"]!=(string)state["objective"]||Convert.ToInt64(active["tokenBudget"])!=Convert.ToInt64(state["tokenBudget"])-Convert.ToInt64(state["tokensUsed"]))throw new Exception("objective");
   string first=(string)Get(session,"turn");
   if(queued){
    Set(desktop,"turn",first);Set(desktop,"followingGoal",true);
    var owner=session;
    session=desktop;
    try{Call("AwaitTurns");Set(owner,"turn",Get(session,"turn"));}finally{session=owner;}
   }else Call("AwaitTurns");
   var end=(Obj)Call("GoalOf",id);
   Console.WriteLine("automatic next "+(first!=(string)Get(session,"turn"))+" stop "+end["status"]+" used "+end["tokensUsed"]);
   if(first==(string)Get(session,"turn")||(string)end["status"]!="blocked")throw new Exception("continuation");
   File.WriteAllLines(Path.Combine(path,"next.txt"),new string[]{id,(string)Get(session,"turn")});
  }catch(Exception ex){
   Console.Error.WriteLine("Fixture failure: "+ex.GetBaseException().Message);
   Environment.ExitCode=1;
  }finally{
   foreach(var x in new[]{session,desktop})if(x!=null){
    var current=(Process)Get(x,"process");
    var writer=(StreamWriter)Get(x,"input");if(writer!=null)writer.Close();if(!current.WaitForExit(6000))current.Kill();current.Dispose();
   }
  }
 }
}
