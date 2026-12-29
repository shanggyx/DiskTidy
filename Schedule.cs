using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
namespace DiskTidy {
public static class Schedule {
    static string Name {get{return "DiskTidy-Check-"+WindowsIdentity.GetCurrent().User.Value;}}
    static dynamic Service(){
        dynamic s=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
        s.Connect();return s;
    }
    public static string Exe {get{return Process.GetCurrentProcess().MainModule.FileName;}}
    public static string Description(Options o){
        return o.Period==0?"未开启":(o.Period==1?"每天":"每周"+"日一二三四五六"[o.Day])+" "+o.Hour.ToString("00")+":00";
    }
    public static string State(){
        try{
            dynamic folder=Service().GetFolder("\\");
            dynamic task=folder.GetTask(Name);
            if(!task.Enabled)return "已停用";
            if(!String.Equals((string)task.Definition.Actions[1].Path,Exe,StringComparison.OrdinalIgnoreCase))return "运行路径已更改，请重新保存";
            return "下次 "+((DateTime)task.NextRunTime).ToString("MM-dd HH:mm");
        }catch(FileNotFoundException){return "未注册";}
        catch(System.Runtime.InteropServices.COMException ex){return ex.ErrorCode==unchecked((int)0x80070002)?"未注册":"无法查询";}
        catch{return "无法查询";}
    }
    public static dynamic Build(dynamic s,Options o){
        dynamic task=s.NewTask(0);
        string user=WindowsIdentity.GetCurrent().User.Value;
        task.RegistrationInfo.Description="拾空 · 只读检查磁盘，不移动或删除文件。";
        task.Principal.UserId=user;task.Principal.LogonType=3;task.Principal.RunLevel=0;
        task.Settings.StartWhenAvailable=true;
        task.Settings.AllowDemandStart=true;
        task.Settings.MultipleInstances=2;
        task.Settings.ExecutionTimeLimit="PT1H";
        task.Settings.DisallowStartIfOnBatteries=false;
        task.Settings.StopIfGoingOnBatteries=false;
        dynamic trigger=task.Triggers.Create(o.Period==1?2:3);
        var time=DateTime.Today.AddHours(o.Hour);
        if(time<=DateTime.Now)time=time.AddDays(1);
        if(o.Period==1)trigger.DaysInterval=(short)1;
        else {
            trigger.WeeksInterval=(short)1;
            trigger.DaysOfWeek=(short)(1<<o.Day);
            while((int)time.DayOfWeek!=o.Day)time=time.AddDays(1);
        }
        trigger.StartBoundary=time.ToString("yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture);
        dynamic run=task.Actions.Create(0);
        run.Path=Exe; run.Arguments="--scan";run.WorkingDirectory=Path.GetDirectoryName(Exe);
        return task;
    }
    public static string Preview(Options o){
        dynamic service=Service(), task=Build(service,o);
        // TASK_VALIDATE_ONLY (1) checks the definition and never registers a task.
        service.GetFolder("\\").RegisterTaskDefinition(Name,task,1,WindowsIdentity.GetCurrent().User.Value,null,3,null);
        return (string)task.XmlText;
    }
    public static void Set(Options o){
        dynamic service=Service(), folder=service.GetFolder("\\");
        if(o.Period==0){
            try{folder.DeleteTask(Name,0);}catch(FileNotFoundException){}catch(System.Runtime.InteropServices.COMException ex){if(ex.ErrorCode!=unchecked((int)0x80070002))throw;}
        }else{
            dynamic task=Build(service,o);
            folder.RegisterTaskDefinition(Name,task,6,WindowsIdentity.GetCurrent().User.Value,null,3,null);
        }
    }
}
public static class Jobs {
    public static FileStream Lock(){
        Storage.Ensure();
        FileStream stream;
        try{stream=new FileStream(Store.FileOf("active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new IOException("已有任务在运行，请稍后再试。");}
        try{Storage.Ensure();return stream;}catch{stream.Dispose();throw;}
    }
    public static Options Settings { get{return Store.Read<Options>(Store.FileOf("options.json"));}}
    public static Snapshot Last { get{return Store.Read<Snapshot>(Store.FileOf("last.json"));}}
    public static Snapshot Report { get{return Store.Read<Snapshot>(Store.FileOf("report.json"));}}
    public static Options SaveDisplay(int landing,int density,int match){
        Store.Space(0);
        var next=Settings;next.Landing=landing;next.Density=density;next.SearchDefault=match;
        Store.Write(Store.FileOf("options.json"),next);
        Store.Note("保存设置","已更新界面偏好");return next;
    }
    public static void Save(Options old,Options next){
        next.Validate();Store.Space(0);
        using(Lock()){
            bool set=old.Period!=0 || next.Period!=0;
            if(set)Schedule.Set(next);
            try{Store.Write(Store.FileOf("options.json"),next);}
            catch{if(set)Schedule.Set(old);throw;}
            Store.Note("保存设置", "全部时间  ·  "+Schedule.Description(next));
        }
    }
    static void PersistReport(Snapshot r){
        Store.Write(Store.FileOf("report.json"),r);
        Store.Note("WinDirStat",r.Origin+"  ·  "+r.Seen.ToString("N0")+" 个文件");
    }
    public static void Analyze(string path,bool import,CancellationToken token,Action<string> status){
        using(Lock()){
            var data=import?Reports.ReadCsv(path,token,status):Reports.Live(path,token,status);
            token.ThrowIfCancellationRequested();PersistReport(data);
        }
    }
    public static Snapshot Run(bool scheduled,CancellationToken token,Action<string> status){
        using(Lock()){
            var options=Settings;
            var data=Scanner.Scan(options,token,status);
            if(!String.IsNullOrWhiteSpace(options.ReportRoot)){
                try {
                    var linked=new Snapshot();
                    var report=Reports.Live(options.ReportRoot,token,status,Scanner.Link(options,linked));
                    token.ThrowIfCancellationRequested();
                    PersistReport(report);
                    if(options.LinkedTemps){
                        data.Seen+=linked.Seen;data.Skipped+=linked.Skipped;
                        data.Total+=linked.Total;data.Matched+=linked.Matched;data.Items.AddRange(linked.Items);
                        data.Sort();
                    }
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){data.Warning="WinDirStat 未更新，"+ex.Message;}
            }
            token.ThrowIfCancellationRequested();
            Store.Write(Store.FileOf("last.json"),data);
            Store.Note(scheduled?"定期检查":"手动检查",data.Seen.ToString("N0")+" 个文件  ·  "+data.Matched.ToString("N0")+" 个候选  ·  "+Store.Size(data.Total)+"  "+data.Warning);
            return data;
        }
    }
}
}
