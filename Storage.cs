using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace DiskTidy {
public sealed class DataLocation { public string Path,Stamp; }
public sealed class MovePlan {
    public string From,To;
    public string[] Names;
    public long Bytes;
    public Dictionary<string,string> Versions;
}
public static class Storage {
    public static string Base=Store.Home;
    public static string Default {get{return Path.Combine(Base,"Data");}}
    public static string Location {get{return Path.Combine(Base,"location.json");}}
    static readonly string[] Known={"options.json","report.json","last.json","history.json","ai.json","update-check.json","reviews.json"};
    public static bool Managed;
    public static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    static string Physical(string path){
        if(Store.Under(path,@"F:\UserData") && Directory.Exists(@"F:\UserData") &&
            (File.GetAttributes(@"F:\UserData")&FileAttributes.ReparsePoint)!=0)return Advice.Canonical(path);
        return path;
    }
    public static string ReadLocation(){
        if(!Directory.Exists(Base))throw new IOException("原工作区不可用，请先接回 F 盘。");
        if(!File.Exists(Location))return Default;
        var saved=Store.Read<DataLocation>(Location);
        string path=Store.Local(saved.Path);
        if(!Directory.Exists(path))throw new IOException("找不到原配置目录 "+path+"。请接回原磁盘或恢复目录，不会另建空工作区。");
        ValidateLocation(path);
        return path;
    }
    public static void Select(){
        Store.Data=ReadLocation();Managed=true;
        Store.CheckLocation=bytes=>{Ensure();CheckSpace(Store.Data,bytes);};
    }
    public static void Ensure(){
        if(Managed && !Same(ReadLocation(),Store.Data))throw new IOException("配置目录已由另一窗口切换，请重新打开拾空。");
    }
    static void ValidateLocation(string path){
        if(path.Length<4 || path.Length>205 || path.StartsWith("C:",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择 C 盘以外的本机专用子目录，路径长度不超过 205 个字符。");
        string target=Physical(path);
        foreach(string dir in new[]{"Build","Backups","Releases","Tools","QA","AI"})
            if(Store.Under(target,Physical(Path.Combine(Base,dir))))throw new IOException("不能选取应用的构建、备份或临时目录。");
        if(Store.Under(Physical(Base),target) || target.Split('\\').Any(s=>s.StartsWith("$") ||
            s.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase) || s.Equals("Windows",StringComparison.OrdinalIgnoreCase) ||
            s.Equals("WindowsApps",StringComparison.OrdinalIgnoreCase) ||s.Equals(".git",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("请选择独立的普通数据目录。");
        var d=new DirectoryInfo(target);
        for(;d!=null;d=d.Parent){
            if(File.Exists(d.FullName))throw new IOException("目录位置已被文件占用。");
            if(d.Exists && (d.Attributes & FileAttributes.ReparsePoint)!=0)throw new IOException("数据目录不能包含符号链接或目录联接。");
        }
    }
    static void CheckSpace(string path,long bytes){
        var drive=new DriveInfo(Path.GetPathRoot(path));
        if(!drive.IsReady||drive.AvailableFreeSpace < bytes+268435456L)
            throw new IOException("目标磁盘不可用或空间不足，保留原数据位置。");
    }
    static void CheckTarget(string target){
        if(!Directory.Exists(target))return;
        foreach(string f in Directory.GetFileSystemEntries(target)){
            if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new IOException("目标目录包含链接。");
            string name=Path.GetFileName(f);
            if(name=="active.lock" && File.Exists(f) && new FileInfo(f).Length==0)continue;
            if(Same(Physical(target),Physical(Default)) && name=="Vault" && Directory.Exists(f))continue;
            throw new IOException("目标文件夹已有内容。请选择空文件夹，拾空不会覆盖原文件。");
        }
    }
    static string Hash(string path){using(var input=File.OpenRead(path))return Store.Hash(input);}
    static string Identity(string file){
        var info=new FileInfo(file);
        if((info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)throw new IOException("配置与报告中含有链接。");
        return info.Length+"/"+info.LastWriteTimeUtc.Ticks+"/"+Hash(file);
    }
    public static MovePlan Plan(string target){
        Ensure();Store.Space(0);
        string path=Store.Local((target??"").Trim().Trim('"'));
        ValidateLocation(path);
        string a=Physical(Store.Data),b=Physical(path);
        if(Same(a,b))throw new IOException("已在使用这个目录。");
        if(Store.Under(a,b)||Store.Under(b,a))throw new IOException("新旧数据目录不能互相包含。");
        CheckTarget(path);
        var names=Known.Where(name=>File.Exists(Store.FileOf(name))).ToArray();
        var plan=new MovePlan{From=Store.Data,To=path,Names=names,Versions=new Dictionary<string,string>()};
        foreach(string name in names){
            string file=Store.FileOf(name);
            plan.Versions[name]=Identity(file);
            plan.Bytes+=new FileInfo(file).Length;
        }
        CheckSpace(path,plan.Bytes);CheckSpace(Base,plan.Bytes);
        return plan;
    }
    public static string Transfer(MovePlan plan,Action<string> status){
        using(Jobs.Lock())
        using(var commit=new Store.WriteLease()){
            MovePlan now=Plan(plan.To);
            if(!Same(plan.From,now.From)||!plan.Names.SequenceEqual(now.Names)||plan.Names.Any(n=>plan.Versions[n]!=now.Versions[n]))
                throw new IOException("数据在确认后有更新，请重新核对。");
            var id=Guid.NewGuid().ToString("N");
            string archive=Path.Combine(Base,"Backups","Locations",DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id);
            string stage=Path.Combine(plan.To,".incoming-"+id);
            Directory.CreateDirectory(plan.To);
            ValidateLocation(plan.To);CheckTarget(plan.To);
            var owned=new List<string>();var digests=new Dictionary<string,string>();
            bool switched=false;int retained=0;
            using(var targetLock=new FileStream(Path.Combine(plan.To,"active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                try{
                    Directory.CreateDirectory(stage);
                    foreach(string name in plan.Names){
                        status("复制并校验  ·  "+name);
                        string f=Path.Combine(plan.From,name),tmp=Path.Combine(stage,name);
                        File.Copy(f,tmp,false);owned.Add(tmp);
                        string hash=Hash(f);
                        if(!plan.Versions[name].EndsWith("/"+hash,StringComparison.Ordinal) || hash!=Hash(tmp))throw new IOException("副本校验失败，未切换目录。");
                        digests.Add(name,hash);
                    }
                    foreach(string name in plan.Names){
                        string f=Path.Combine(plan.To,name);
                        File.Move(Path.Combine(stage,name),f);owned.Add(f);
                    }
                    foreach(string name in plan.Names)if(Hash(Path.Combine(plan.From,name))!=digests[name] || Hash(Path.Combine(plan.To,name))!=digests[name])
                        throw new IOException("数据已变化，迁移已取消。");
                    if(!Known.Where(name=>File.Exists(Store.FileOf(name))).SequenceEqual(plan.Names))throw new IOException("出现新报告，请重新核对迁移。");
                    Directory.CreateDirectory(archive);
#if QA
                    if(SimulateFailure)throw new IOException("QA rollback");
#endif
                    Store.Write(Location,new DataLocation{Path=plan.To,Stamp=Store.Now});
                    Store.Data=plan.To;switched=true;
                    foreach(string name in plan.Names){
                        try{
                            string old=Path.Combine(plan.From,name);
                            if(Hash(old)!=digests[name]){retained++;continue;}
                            File.Move(old,Path.Combine(archive,name));
                        }catch{retained++;}
                    }
                }finally{
                    if(!switched){
                        foreach(string file in owned){
                            try{
                                string key=Path.GetFileName(file);
                                if(File.Exists(file) && (Store.Under(file,stage)||(digests.ContainsKey(key)&&Hash(file)==digests[key])))File.Delete(file);
                            }catch{}
                        }
                    }
                    try{Directory.Delete(stage,false);}catch{}
                }
            }
            string msg="配置与报告已迁移到 "+plan.To+(retained==0?"。原文件备份在 F 盘。":"。有 "+retained+" 个原文件保留在旧位置。");
            Store.Note("切换数据目录",msg);
            return msg;
        }
    }
#if QA
    public static bool SimulateFailure;
#endif
}
}
