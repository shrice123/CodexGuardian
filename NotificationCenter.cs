using System;
using System.Reflection;
using System.Security;
using System.Xml;
using Microsoft.Win32;

// Native Windows notifications via the .NET Framework WinRT projection.
// Keep the portable build independent of a particular Windows SDK installation.
static class NotificationCenter {
    public const string Id="CodexGuardian.Desktop", Group="Recovery";
    const string Key=@"Software\Classes\AppUserModelId\"+Id;
    public static string Tag(string id){
        Guid g;
        if(!Guid.TryParseExact(id,"D",out g)||g==Guid.Empty)throw new ArgumentException("id");
        return g.ToString("N").Substring(16);
    }
    public static string Xml(string id,string title,bool confirmed){
        return Compose(TrayNotice.Created(id,title,confirmed));
    }
    static string Escape(string s){return SecurityElement.Escape(XmlConvert.VerifyXmlChars(s));}
    public static string Compose(TrayNotice n){
        Tag(n.Thread);
        return "<toast activationType=\"protocol\" launch=\"codex://threads/"+n.Thread+"\"><visual><binding template=\"ToastGeneric\">"+
            "<text>"+Escape(n.Heading)+"</text><text>"+Escape(n.Label)+"</text><text>"+Escape(n.Hint)+"</text></binding></visual></toast>";
    }
    static Type Win(string type){
        return Type.GetType(type+", "+type.Substring(0,type.LastIndexOf('.'))+", ContentType=WindowsRuntime",true);
    }
    public static void Register(){
        using(var k=Registry.CurrentUser.CreateSubKey(Key)){
            if(k.GetValue("CustomActivator")==null)k.SetValue("CustomActivator","{D443DD14-15F3-4B0B-94A8-3C29E27E2AD7}",RegistryValueKind.String);
            if(k.GetValue("DisplayName")==null)k.SetValue("DisplayName","Codex Guardian",RegistryValueKind.String);
        }
    }
    public static string Show(string id,string title,bool confirmed,bool quiet){
        return Send(TrayNotice.Created(id,title,confirmed),quiet);
    }
    public static string Send(TrayNotice n,bool quiet){
        string xml=Compose(n);
        Register();
        var doc=Win("Windows.Data.Xml.Dom.XmlDocument");
        var toast=Win("Windows.UI.Notifications.ToastNotification");
        var mgr=Win("Windows.UI.Notifications.ToastNotificationManager");
        var notifier=Win("Windows.UI.Notifications.ToastNotifier");
        object d=Activator.CreateInstance(doc);
        doc.GetMethod("LoadXml",new Type[]{typeof(string)}).Invoke(d,new object[]{xml});
        object note=Activator.CreateInstance(toast,new object[]{d});
        toast.GetProperty("Group").SetValue(note,Group,null);
        toast.GetProperty("Tag").SetValue(note,n.Tag,null);
        if(quiet)toast.GetProperty("SuppressPopup").SetValue(note,true,null);
        var sender=mgr.GetMethod("CreateToastNotifier",new Type[]{typeof(string)}).Invoke(null,new object[]{Id});
        string state="Enabled";
        try{state=notifier.GetProperty("Setting").GetValue(sender,null).ToString();}
        catch(TargetInvocationException ex){
            // Windows may not have a settings record until this app sends its first toast.
            if(ex.GetBaseException().HResult!=unchecked((int)0x80070490))throw;
        }
        if(state!="Enabled")return state;
        notifier.GetMethod("Show").Invoke(sender,new object[]{note});
        return "sent";
    }
    public static object History(){
        return Win("Windows.UI.Notifications.ToastNotificationManager").GetProperty("History").GetValue(null,null);
    }
    public static void Remove(string id){
        Win("Windows.UI.Notifications.ToastNotificationHistory").GetMethod("Remove",new Type[]{typeof(string),typeof(string),typeof(string)})
            .Invoke(History(),new object[]{Tag(id),Group,Id});
    }
}


