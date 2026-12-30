using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace DiskTidy {
public partial class Entry {
    // Advice belongs to this view only. Never trust a serialized recommendation as authorization.
    [IgnoreDataMember] public int LocalRank;
    [IgnoreDataMember] public int Rank {get;set;}
    [IgnoreDataMember] public string Category, LocalWhy, ReviewedBy, AIWhy;
    [IgnoreDataMember] public bool Protected;
    [IgnoreDataMember] public string FileKey;
    public string TypeMark {
        get{
            string ext=Path.GetExtension(Full).TrimStart('.');
            return ext.Length>0&&ext.Length<=4&&ext.All(c=>c<128&&Char.IsLetterOrDigit(c))?ext.ToUpperInvariant():"••";
        }
    }
    public string Verdict {get{return Rank==1?"建议清理":Rank==2?"需确认":"建议保留";}}
    public string Explain {get{return String.IsNullOrEmpty(ReviewedBy)?LocalWhy:AIWhy;}}
    public string AdviceSource {get{return String.IsNullOrEmpty(ReviewedBy)?"本机规则":ReviewedBy;}}
    public string VerdictTip {get{return "本机规则  ·  "+LocalWhy+(String.IsNullOrEmpty(ReviewedBy)?"":"\n"+ReviewedBy+"  ·  "+AIWhy);}}
    public string Flag {get{return String.IsNullOrEmpty(ReviewedBy)?"":"AI · "+ReviewedBy.Split(' ')[0];}}
}
public static class Advice {
    static readonly string[] Vital=new[]{
        Store.Home,UserPaths.Actual(Store.Home),AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages")
    }.Where(x=>!String.IsNullOrEmpty(x)).ToArray();
    static readonly HashSet<string> Sensitive=Set(".env .pfx .pem .key .kdbx .cer .p12 .ovpn .asc .gpg .ppk .keystore .jks .dpapi .sys .efi .drv .dll .ocx .reg .lnk .dtu .ini");
    static readonly HashSet<string> Documents=Set(".doc .docx .ppt .pptx .xls .xlsx .rtf .wps .pdf .txt .md .csv .png .psd .jpg .jpeg .heic .mp3 .mp4 .mkv .mov .wav .webp .svg .ai .flac .raw .ps1 .py .c .cs .cpp .js .ts .rs .java .json .yaml .yml .toml .xml .ipynb .safetensors .gguf .onnx .pth .pt");
    static readonly HashSet<string> Databases=Set(".db .db3 .sqlite .sqlite3 .bak .dump .sql .mdf .ldf .vhd .vhdx .vmdk .pst .ost .backup .dat .wal");
    static readonly HashSet<string> Archives=Set(".rar .zip .7z .tar .gz .xz .bz2 .iso .cab");
    static readonly HashSet<string> Installers=Set(".msi .msix .exe .appx .appxbundle .deb .apk .dmg");
    static readonly HashSet<string> SafeExtensions=Set(".tmp .temp .dmp .hdmp .mdmp .log .etl .cache .toc .bin .old .bak .part .download .crdownload .pyc .tmpfile .db .sqlite .safetensors .zip .docx .mp4 .pdf .exe .msi .dll .sys .pdb .obj .nupkg .whl .iso .gz .rar .7z .png .jpg .mp3 .json .xlsx .pptx .gguf .txt .csv .psd .mkv .onnx .vhdx .tar .xml .js .py .md .ts .css .wav");
    static HashSet<string> Set(string values){return new HashSet<string>(values.Split(' '),StringComparer.OrdinalIgnoreCase);}
    static bool Has(string path,params string[] parts){return parts.Any(x=>path.IndexOf("\\"+x+"\\",StringComparison.OrdinalIgnoreCase)>=0);}
    public static string SafeExtension(Entry e){
        string ext=Path.GetExtension(e.Full);
        return SafeExtensions.Contains(ext)?ext.ToLowerInvariant():"其他";
    }
    public static string Canonical(string full){
        string parent=Path.GetDirectoryName(Store.Home);
        if(Store.Under(full,parent))return UserPaths.Actual(parent)+full.Substring(parent.Length);
        return full;
    }
    public static bool Guarded(string path){
        if(String.IsNullOrWhiteSpace(path) || path.Length<4 || path[1]!=':' || path[2]!='\\' ||
           path.IndexOfAny(Path.GetInvalidPathChars())>=0||path.IndexOf(':',2)>=0)return true;
        if(Vital.Any(x=>Store.Under(path,x)) || Store.Under(Canonical(path),Canonical(Store.Data)))return true;
        string name=Path.GetFileName(path);
        if(name.StartsWith(".",StringComparison.Ordinal)||name.StartsWith("$",StringComparison.Ordinal)||
           Sensitive.Contains(Path.GetExtension(name)) || path.Split('\\').Any(p=>p.StartsWith("$",StringComparison.Ordinal)))return true;
        if(Has(path,"System Volume Information","Windows","WindowsApps","Program Files","Program Files (x86)","ProgramData","Recovery","Boot","EFI","WinSxS",
            ".git",".svn",".hg",".ssh",".gnupg",".aws",".azure",".kube",".codex","credentials","keyrings","Local State","wpSystem"))return true;
        return name.Equals("pagefile.sys",StringComparison.OrdinalIgnoreCase)||name.Equals("hiberfil.sys",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("NTUSER.DAT",StringComparison.OrdinalIgnoreCase)||name.Equals("Login Data",StringComparison.OrdinalIgnoreCase)
            ||name.Equals("Cookies",StringComparison.OrdinalIgnoreCase)||name.Equals("authorized_keys",StringComparison.OrdinalIgnoreCase);
    }
    static void Set(Entry e,int rank,string context,string reason){
        e.Category=context;e.LocalRank=e.Rank=rank;e.LocalWhy=reason;e.ReviewedBy=null;e.AIWhy=null;
    }
    public static void Classify(Entry e,string[] ignore){
        string p=e.Full??"";
        e.Protected=Guarded(p);
        if(e.Protected){Set(e,3,"受保护","系统、应用或敏感位置，禁止在拾空删除");return;}
        if(ignore.Any(x=>Store.Under(p,x)||Store.Under(Canonical(p),Canonical(x)))){
            e.Protected=true;Set(e,3,"已忽略","命中忽略规则，不参与删除");return;
        }
        string ext=Path.GetExtension(p).ToLowerInvariant();
        bool fresh=e.Ticks<=0 || e.Ticks>DateTime.UtcNow.AddDays(-1).Ticks;
        if(Databases.Contains(ext)){Set(e,3,"数据与备份","可能是数据库、备份或磁盘映像");return;}
        if(Documents.Contains(ext)){Set(e,3,"个人文件","可能是文档、媒体、代码或模型原件");return;}
        if(ext==".part"||ext==".crdownload"||ext==".download"){Set(e,3,"未完成下载","下载可能仍在进行，请先检查下载任务");return;}
        if(ext==".tmp"||ext==".temp"||ext==".tmpfile"){
            if(e.Name.IndexOf("backup",StringComparison.OrdinalIgnoreCase)>=0||e.Name.Contains("备份")){Set(e,2,"临时文件","文件名提示可能是备份，先检查原件");return;}
            if(fresh){Set(e,2,"临时文件","刚写入或时间未知，先确认程序已退出");return;}
            bool known=e.Kind=="临时文件" || e.Kind=="联动临时文件" || Has(p,"Temp","tmp","Caches","cache");
            Set(e,known?1:2,"临时文件",known?"临时目录中的残留，先确认任务已结束":"临时扩展名，先核对生成程序");return;
        }
        if(Has(p,"D3DSCache","GPUCache","ShaderCache","Code Cache","GrShaderCache","__pycache__") ||
           (Has(p,"Cache","Caches","Cache_Data") && (ext==""||ext==".cache"||ext==".bin"||ext==".toc"))){
            Set(e,fresh?2:1,"可重建缓存",fresh?"缓存近期仍在写入，先退出相关应用":"通常可重建，清理后首次加载可能变慢");return;
        }
        if(ext==".dmp"||ext==".hdmp"||ext==".mdmp"){
            Set(e,2,"崩溃转储","排查崩溃时有用，确认不再调试后再清理");return;
        }
        if(ext==".log"||ext==".etl"||ext==".old"){
            Set(e,2,"诊断记录","核对日志留存要求，确认不再排错");return;
        }
        if(Archives.Contains(ext)){Set(e,2,"压缩与镜像","可能是唯一副本，检查解压结果或备份");return;}
        if(Installers.Contains(ext)){
            bool download=Has(p,"Downloads","下载");
            Set(e,download?2:3,download?"下载的安装包":"程序文件",download?"核对是否已安装以及能否重新下载":"可能是正在使用的程序，优先通过卸载处理");return;
        }
        if(Has(p,"node_modules",".venv","build","dist","target","packages")){
            Set(e,2,"开发依赖","确认项目能够重新构建，避免单独删除依赖");return;
        }
        Set(e,3,"用途未知","无法仅凭大小和时间判断用途");
    }
    public static void Apply(Entry e,int vote,string reason,string provider){
        // An external answer can make a local recommendation more conservative, never turn a protected file into a candidate.
        e.Rank=e.Protected||e.LocalRank==3?3:(vote==1 && e.LocalRank!=1?2:vote);
        e.ReviewedBy=provider;
        e.AIWhy=e.Rank!=vote?"沿用本机建议。AI 理由为“"+reason+"”":reason;
    }
    public static bool Live(Snapshot snapshot){
        if(snapshot==null||snapshot.Imported||!snapshot.AllDates||String.IsNullOrWhiteSpace(snapshot.Origin))return false;
        try{return Store.Local(snapshot.Origin).Equals(snapshot.Origin,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    public static string Key(Entry e){
        return e.Full+"\n"+e.Bytes+"\n"+e.Ticks;
    }
}
}
