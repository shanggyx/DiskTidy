using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace DiskTidy {
public class Options {
    public int Landing, Density, SearchDefault;
    public int Hour = 19, Day = 0, Period = 0;
    public bool Temp = true, Dumps = true, Shaders = false, LinkedTemps = false;
    public string ReportRoot = "", Ignore = "";
    public void Validate() {
        if(Landing<0 || Landing>3 || Density<0 || Density>1 || SearchDefault<0 || SearchDefault>1)throw new IOException("请检查常规设置。");
        if (Hour<0 || Hour>23 || Day<0 || Day>6 || Period<0 || Period>2)
            throw new Exception("请检查计划时间。");
        if (!string.IsNullOrEmpty(ReportRoot)) {
            ReportRoot=Store.Local(ReportRoot);
            if (!Directory.Exists(ReportRoot)) throw new Exception("WinDirStat 扫描目录不存在。");
        }
        if(LinkedTemps) Scanner.LinkedRule(ReportRoot);
        Ignore=String.Join("\n",Exclusions());
    }
    public IEnumerable<string> Exclusions() {
        return (Ignore??"").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
            .Where(s=>!String.IsNullOrWhiteSpace(s)).Select(s=>Store.Local(s.Trim())).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}
public partial class Entry {
    public string Full {get;set;}
    public string Kind {get;set;}
    public long Bytes {get;set;}
    public long Ticks {get;set;}
    public long Created {get;set;}
    public string CreatedWhen {get{return Created==0?"—":new DateTime(Created,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd  HH:mm");}}
    public string Root;
    [System.Runtime.Serialization.IgnoreDataMember]
    public bool Pick {get;set;}
    public string Name {get{return Path.GetFileName(Full);}}
    public string Dir {get{return Path.GetDirectoryName(Full);}}
    public string Size {get{return Store.Size(Bytes);}}
    public string When {get{return Ticks==0?"—":new DateTime(Ticks,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd  HH:mm");}}
}
public class Snapshot {
    public bool Imported,UsageOutdated;
    public SpaceIndex Usage;
    public string Time="", Origin="", Warning="";
    public long Seen, Skipped, Total, Matched;
    public List<Entry> Items=new List<Entry>();
    public bool AllDates;
    public void Add(Entry e) {
        Matched++; Total+=e.Bytes; Items.Add(e);
    }
    public void Sort() {
        Items=Items.OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Full).ToList();
    }
}
public class Record {
    public string Time {get;set;}
    public string Action {get;set;}
    public string Detail {get;set;}
}
public static class Store {
    public static readonly string Home=UserPaths.Resolve(UserPaths.Local,"DiskTidy");
    public static string Data=Path.Combine(Home,"Data");
    public static Action<long> CheckLocation;
    public static string FileOf(string name){return Path.Combine(Data,name);}
    public static string Now {get{return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");}}
    public static string Size(long n) {
        double v=n; int i=0;
        while(v>=1024 && i<4){i++;v/=1024;}
        return v.ToString(i==0?"0":v>=100?"0.#":"0.##")+" "+new[]{"B","KB","MB","GB","TB"}[i];
    }
    public static void Space(long bytes) {
        if(CheckLocation!=null)CheckLocation(bytes);
        DriveInfo f=new DriveInfo(Path.GetPathRoot(Home));
        if(!f.IsReady || !Directory.Exists(Home)) throw new IOException("数据盘或原数据目录不可用，已暂停。请接回原磁盘。");
        if(f.AvailableFreeSpace<bytes+256L*1024*1024) throw new IOException("数据盘剩余空间不足，已暂停。请先腾出空间，数据位置保持不变。");
    }
    public static void Init() {
        Space(0);
        foreach(string p in new[]{Home,Data}){
            Directory.CreateDirectory(p);
            if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0) throw new IOException("数据目录不能是链接。");
        }
    }
    public static string Local(string s) {
        if(String.IsNullOrWhiteSpace(s) || s.Length<3 || !Char.IsLetter(s[0]) || s[1]!=':' || s[2]!='\\' ||
           s.IndexOf(':',2)>=0 || s.IndexOfAny(new[]{'"','*','?','<','>','|','/'})>=0 || s.Any(char.IsControl))
            throw new IOException("请使用本机完整路径，例如 E:\\Projects。");
        string p=Path.GetFullPath(s);
        if(p.Length>3)p=p.TrimEnd('\\');
        if(new DriveInfo(p.Substring(0,3)).DriveType!=DriveType.Fixed)throw new IOException("只支持本地固定磁盘。");
        return p;
    }
    public static bool Under(string path,string dir) {
        return path.Equals(dir,StringComparison.OrdinalIgnoreCase) || path.StartsWith(dir.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    }
    public static void NoLink(string dir) {
        for(DirectoryInfo d=new DirectoryInfo(dir);d!=null;d=d.Parent)
            if(!d.Exists || (d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("上级目录不存在或包含链接。");
    }
    public static T Read<T>(string p) where T:new() {
        if(!File.Exists(p)) return new T();
        using(var s=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
    }
    // Serialize short commits with the directory switch, including independent preference saves.
    public sealed class WriteLease:IDisposable {
        readonly Mutex gate=new Mutex(false,@"Local\DiskTidyDataCommit");
        public WriteLease(){
            bool owns=false;
            try{owns=gate.WaitOne(250);}catch(AbandonedMutexException){owns=true;}
            if(!owns){gate.Dispose();throw new IOException("正在保存其他更改，请稍后再试。");}
        }
        public void Dispose(){gate.ReleaseMutex();gate.Dispose();}
    }
    public static void Write<T>(string p,T value) {
        using(var guard=new WriteLease()){
            if(CheckLocation!=null && String.Equals(Path.GetDirectoryName(p),Data,StringComparison.OrdinalIgnoreCase))CheckLocation(0);
            WriteAtomic(p,value);
        }
    }
    static void WriteAtomic<T>(string p,T value) {
        string tmp=p+"."+Guid.NewGuid().ToString("N")+".new";
        try {
            using(var s=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                new DataContractJsonSerializer(typeof(T)).WriteObject(s,value); s.Flush(true);
            }
            if(File.Exists(p)) File.Replace(tmp,p,null); else File.Move(tmp,p);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    public static string Hash(Stream s) {
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-","");
    }
    public static void Note(string action,string detail){
        try {
            using(var m=new Mutex(false,@"Local\DiskTidyHistory1")){
                try{if(!m.WaitOne(3000)) return;}catch(AbandonedMutexException){}
                try{
                    var p=FileOf("history.json");
                    var items=Read<List<Record>>(p);
                    items.Insert(0,new Record{Time=Now,Action=action,Detail=detail});
                    Write(p,items.Take(200).ToList());
                }finally{m.ReleaseMutex();}
            }
        } catch {}
    }
}
public class Rule {
    public string Path, Title, Extensions;
    public bool Match(string p) {
        return Store.Under(p,Path) && Extensions.Split('|').Contains(System.IO.Path.GetExtension(p),StringComparer.OrdinalIgnoreCase);
    }
}
public class Scanner {
    public static string LocalDir=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static List<Rule> Rules(Options o) {
        var r=new List<Rule>();
        if(o.Temp)r.Add(new Rule{Path=Path.Combine(LocalDir,"Temp"),Title="临时文件",Extensions=".tmp|.temp"});
        if(o.Dumps)r.Add(new Rule{Path=Path.Combine(LocalDir,"CrashDumps"),Title="崩溃转储",Extensions=".dmp|.mdmp|.hdmp"});
        if(o.Shaders)r.Add(new Rule{Path=Path.Combine(LocalDir,"D3DSCache"),Title="着色器缓存",Extensions=".bin|.toc"});
        return r;
    }
    public static Rule LinkedRule(string root){
        root=Store.Local(root);
        if(root.Length<=3 || root.Split('\\').Length<3)throw new IOException("联动清理需指定单独的子目录，例如 E:\\Tools\\Temp。");
        var blocked=new[]{Store.Home,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","DiskTidy"),UserPaths.Actual(Store.Home),Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)};
        if(blocked.Concat(Rules(new Options{Shaders=true}).Select(x=>x.Path))
            .Any(p=>p.Length>0 && (Store.Under(root,p)||Store.Under(p,root))) ||
            root.Split('\\').Any(p=>p.StartsWith("$") || p.Equals("System Volume Information",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("联动目录与内置目录或受保护的目录重叠。请改选单独的临时子目录。");
        Store.NoLink(root);
        return new Rule{Title="联动临时文件",Path=root,Extensions=".tmp|.temp"};
    }
    public static Action<string,long,long> Link(Options o,Snapshot snap){
        if(!o.LinkedTemps)return null;
        var r=LinkedRule(o.ReportRoot);
        string[] ignore=o.Exclusions().ToArray();
        var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return (p,bytes,ticks)=>{
            if(!r.Match(p) || !unique.Add(p) || ignore.Any(x=>Store.Under(p,x)))return;
            try{
                if(p.Length>245 || Store.Local(p)!=p)return;
                var fi=new FileInfo(p);Store.NoLink(fi.DirectoryName);
                snap.Seen++;
                if(Eligible(fi,r) && fi.Length==bytes && Math.Abs(fi.LastWriteTimeUtc.Ticks-ticks)<TimeSpan.TicksPerSecond)
                    snap.Add(new Entry{Full=p,Kind=r.Title,Bytes=bytes,Root=r.Path,Ticks=fi.LastWriteTimeUtc.Ticks,Created=fi.CreationTimeUtc.Ticks});
                else snap.Skipped++;
            }catch(IOException){snap.Skipped++;}catch(UnauthorizedAccessException){snap.Skipped++;}
        };
    }
    public const FileAttributes Bad=FileAttributes.Directory|FileAttributes.ReadOnly|FileAttributes.System|FileAttributes.Hidden|
        FileAttributes.Encrypted|FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.SparseFile;
    public static bool Eligible(FileInfo fi,Rule r) {
        return r.Match(fi.FullName) && fi.Exists && (fi.Attributes&Bad)==0 && fi.Length>0;
    }
    public static Snapshot Scan(Options o,CancellationToken token,Action<string> status) {
        var snap=new Snapshot{Origin="本机检查"};
        var ignore=o.Exclusions().ToArray();
        foreach(var r in Rules(o)) {
            token.ThrowIfCancellationRequested();
            status("正在检查  ·  "+r.Title);
            if(!Directory.Exists(r.Path))continue;
            try{Store.NoLink(r.Path);}catch{snap.Skipped++; continue;}
            var dirs=new Stack<string>();dirs.Push(r.Path);
            while(dirs.Count>0) {
                token.ThrowIfCancellationRequested();
                string dir=dirs.Pop();
                if(ignore.Any(p=>Store.Under(dir,p)))continue;
                try {
                    if((File.GetAttributes(dir)&(FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden))!=0){snap.Skipped++;continue;}
                    foreach(var e in new DirectoryInfo(dir).EnumerateFileSystemInfos()){
                        token.ThrowIfCancellationRequested();
                        try{
                            if((e.Attributes&FileAttributes.ReparsePoint)!=0){snap.Skipped++;continue;}
                            if(e is DirectoryInfo){dirs.Push(e.FullName);continue;}
                            snap.Seen++;
                            var fi=(FileInfo)e;
                            if(!Eligible(fi,r)||ignore.Any(p=>Store.Under(fi.FullName,p)))continue;
                            snap.Add(new Entry{Full=fi.FullName,Root=r.Path,Kind=r.Title,Bytes=fi.Length,Ticks=fi.LastWriteTimeUtc.Ticks,Created=fi.CreationTimeUtc.Ticks});
                        } catch(IOException){snap.Skipped++;}catch(UnauthorizedAccessException){snap.Skipped++;}
                    }
                }catch(IOException){snap.Skipped++;}catch(UnauthorizedAccessException){snap.Skipped++;}
            }
        }
        snap.Sort();snap.AllDates=true;snap.Time=Store.Now;
        return snap;
    }
}
}
