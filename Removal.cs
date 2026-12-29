using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace DiskTidy {
public static class FileActions {
    [StructLayout(LayoutKind.Sequential)]
    struct Info {
        public FileAttributes Flags;
        public System.Runtime.InteropServices.ComTypes.FILETIME Birth,Access,Write;
        public uint Volume,Hi,Lo,Links,IndexHi,IndexLo;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string p,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info i);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle h,int cls,byte[] result,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle h,StringBuilder b,uint size,uint flags);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h,int cls,ref int info,uint size);
    static long Ticks(System.Runtime.InteropServices.ComTypes.FILETIME t){
        return DateTime.FromFileTimeUtc(((long)t.dwHighDateTime<<32)|(uint)t.dwLowDateTime).Ticks;
    }
    static FileStream Exclusive(string p,Entry e,bool capture) {
        var handle=CreateFile(p,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        try{
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            Info i;
            if(!GetFileInformationByHandle(handle,out i))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(i.Links!=1 || (i.Flags&Scanner.Bad)!=0)throw new IOException("文件受保护或存在链接。");
            long last=Ticks(i.Write),birth=Ticks(i.Birth);
            string key=i.Volume+"-"+i.IndexHi+"-"+i.IndexLo;
            bool loose=capture && e.Created==0 && e.Ticks>0 && Math.Abs(last-e.Ticks)<TimeSpan.TicksPerSecond;
            if((((long)i.Hi<<32)|i.Lo)!=e.Bytes || (!loose && (last!=e.Ticks || birth!=e.Created)) ||
               (!capture && e.FileKey!=key))
                throw new IOException("文件已变化，请重新检查。");
            var streams=new byte[4096];
            if(!GetFileInformationByHandleEx(handle,7,streams,(uint)streams.Length) || BitConverter.ToInt32(streams,0)!=0 ||
                BitConverter.ToInt32(streams,4)!=14 || Encoding.Unicode.GetString(streams,24,14)!="::$DATA")
                throw new IOException("文件含附加数据流或无法核实。");
            var sb=new StringBuilder(1024);
            uint len=GetFinalPathNameByHandle(handle,sb,1024,0);
            if(len<5 || len>=1024)throw new IOException("无法核实文件实际位置。");
            string expected=p;
            expected=Advice.Canonical(p);
            if(!String.Equals(sb.ToString(),@"\\?\"+expected,StringComparison.OrdinalIgnoreCase) &&
               !String.Equals(sb.ToString(),@"\\?\"+p,StringComparison.OrdinalIgnoreCase))
                throw new IOException("实际位置与清单不一致。");
            if(capture){e.Created=birth;e.Ticks=last;e.FileKey=key;}
            return new FileStream(handle,FileAccess.Read,65536,false);
        }catch{handle.Dispose();throw;}
    }
    static void RemoveOpen(FileStream s){
        int yes=1;
        if(!SetFileInformationByHandle(s.SafeFileHandle,4,ref yes,4))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static void CheckPath(Entry e,Options options,string sourceRoot){
        string full=Store.Local(e.Full);
        if(full.Length>245 || !String.Equals(full,e.Full,StringComparison.Ordinal) || e.Bytes<=0 ||
            full.Substring(3).Contains(@"\\") || full.Split('\\').Any(x=>x.EndsWith(" ")||x.EndsWith(".")))
            throw new IOException("路径异常或过长。");
        if(Advice.Guarded(full) || Store.Under(Advice.Canonical(full),Advice.Canonical(Store.Data)) ||
            options.Exclusions().Any(p=>Store.Under(Advice.Canonical(full),Advice.Canonical(p))))throw new IOException("属于保护或忽略范围。");
        if(sourceRoot==null){
            var rules=Scanner.Rules(options);
            if(options.LinkedTemps && e.Kind=="联动临时文件")rules.Add(Scanner.LinkedRule(options.ReportRoot));
            if(!rules.Any(r=>r.Title==e.Kind && r.Path==e.Root && r.Match(e.Full)))throw new IOException("已不在启用的检查范围。");
        }else{
            if(String.IsNullOrWhiteSpace(sourceRoot) || !Store.Under(full,Store.Local(sourceRoot)) ||
              !Directory.Exists(sourceRoot) || !String.Equals(Path.GetExtension(full)==""?"无扩展名":Path.GetExtension(full),e.Kind,StringComparison.OrdinalIgnoreCase))
                throw new IOException("文件不属于本次扫描目录。");
        }
        var physical=Advice.Canonical(e.Dir);
        if(physical!=e.Dir && (File.GetAttributes(@"F:\UserData")&FileAttributes.ReparsePoint)==0)physical=e.Dir;
        Store.NoLink(physical);
        var fi=new FileInfo(full);
        if(!fi.Exists||(fi.Attributes&Scanner.Bad)!=0)throw new IOException("文件已移动或受保护。");
    }
    public static Entry Prepare(Entry item,Options options,string sourceRoot){
        var e=new Entry{Full=item.Full,Kind=item.Kind,Root=item.Root,Bytes=item.Bytes,Ticks=item.Ticks,Created=item.Created};
        CheckPath(e,options,sourceRoot);
        using(Exclusive(e.Full,e,true)){}
        return e;
    }
    public static void Execute(Entry e,Options options,string sourceRoot,bool permanent){
        if(String.IsNullOrEmpty(e.FileKey))throw new IOException("请先核对文件。");
        CheckPath(e,options,sourceRoot);
        using(var stream=Exclusive(e.Full,e,false)){
            if(permanent){RemoveOpen(stream);return;}
        }
        Recycling.Move(e,delegate{
            CheckPath(e,options,sourceRoot);
            using(Exclusive(e.Full,e,false)){}
        });
    }
    public static void Prune(string name,HashSet<string> done){
        if(done.Count==0)return;
        string p=Store.FileOf(name);if(!File.Exists(p))return;
        var snapshot=Store.Read<Snapshot>(p);
        var removed=snapshot.Items.Where(e=>done.Contains(e.Full)).ToList();
        bool changed=snapshot.Usage!=null && Advice.Live(snapshot) && done.Any(path=>Store.Under(path,snapshot.Origin));
        if(removed.Count==0&&!changed)return;
        if(changed){snapshot.Usage=null;snapshot.UsageOutdated=true;}
        snapshot.Items.RemoveAll(e=>done.Contains(e.Full));
        snapshot.Matched=snapshot.Items.Count;
        snapshot.Total=snapshot.Items.Sum(e=>e.Bytes);
        Store.Write(p,snapshot);
    }
}
}
