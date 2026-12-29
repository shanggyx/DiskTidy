using System;
using System.IO;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace DiskTidy {
public static class Quarantine {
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
    static FileStream Exclusive(string p,Entry e,bool original) {
        var handle=CreateFile(p,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        try{
            if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
            Info i;
            if(!GetFileInformationByHandle(handle,out i))throw new Win32Exception(Marshal.GetLastWin32Error());
            if(i.Links!=1 || (i.Flags&Scanner.Bad)!=0)throw new IOException("文件受保护或存在链接。");
            if((((long)i.Hi<<32)|i.Lo)!=e.Bytes || (original && (Ticks(i.Write)!=e.Ticks || Ticks(i.Birth)!=e.Created)))
                throw new IOException("文件已变化，请重新检查。");
            var streams=new byte[4096];
            if(!GetFileInformationByHandleEx(handle,7,streams,(uint)streams.Length) || BitConverter.ToInt32(streams,0)!=0 ||
                BitConverter.ToInt32(streams,4)!=14 || Encoding.Unicode.GetString(streams,24,14)!="::$DATA")
                throw new IOException("文件含附加数据流或无法核实。");
            var sb=new StringBuilder(1024);
            uint len=GetFinalPathNameByHandle(handle,sb,1024,0);
            if(len<5 || len>=1024)throw new IOException("无法核实文件实际位置。");
            string expected=p;
            if(!original && Store.Under(p,Store.Home))
                expected=@"F:\Software\UserData\DiskTidy"+p.Substring(Store.Home.Length);
            if(!String.Equals(sb.ToString(),@"\\?\"+expected,StringComparison.OrdinalIgnoreCase) &&
               !String.Equals(sb.ToString(),@"\\?\"+p,StringComparison.OrdinalIgnoreCase))
                throw new IOException("实际位置与清单不一致。");
            return new FileStream(handle,FileAccess.Read,65536,false);
        }catch{handle.Dispose();throw;}
    }
    static void RemoveOpen(FileStream s){
        int yes=1;
        if(!SetFileInformationByHandle(s.SafeFileHandle,4,ref yes,4))throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    static string Meta(string id) {return Path.Combine(Store.Vault,Guid.ParseExact(id,"N").ToString("N")+".json");}
    static string Blob(string id) {return Path.ChangeExtension(Meta(id),".data");}
    static Rule VerifyPath(Entry e,Options o,bool restoring=false){
        string full=Store.Local(e.Full);
        if(full!=e.Full || full.Length>245)throw new IOException("路径无效或过长。");
        var allowed=Scanner.Rules(o);
        if(e.Kind=="联动临时文件" && (o.LinkedTemps||restoring))allowed.Add(Scanner.LinkedRule(restoring?e.Root:o.ReportRoot));
        var rule=allowed.FirstOrDefault(r=>r.Path==e.Root && r.Match(full) && r.Title==e.Kind);
        if(rule==null || o.Exclusions().Any(p=>Store.Under(full,p)))throw new IOException("文件不在当前规则范围内。");
        return rule;
    }
    public static void Move(Entry e,Options o){
        Store.Init(); Store.Space(e.Bytes);
        Rule rule=VerifyPath(e,o);
        Store.NoLink(e.Dir);
        if(!Scanner.Eligible(new FileInfo(e.Full),rule))throw new IOException("文件类型、位置或属性已变化。");
        string id=Guid.NewGuid().ToString("N"), copy=Blob(id);
        using(var source=Exclusive(e.Full,e,true)){
            e.Id=id; e.Stamp=Store.Now; e.Digest=Store.Hash(source);source.Position=0;
            Store.Write(Meta(id),e);
            using(var saved=new FileStream(copy,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                source.CopyTo(saved); saved.Flush(true);saved.Position=0;
                if(Store.Hash(saved)!=e.Digest)throw new IOException("回收站副本校验失败，原文件保留。");
                RemoveOpen(source);
            }
        }
    }
    public static List<Entry> List(out int damaged){
        var items=new List<Entry>(); damaged=0;
        foreach(string file in Directory.GetFiles(Store.Vault,"*.json")){
            try {
                Entry entry=Store.Read<Entry>(file);
                if(Meta(entry.Id)!=file || !File.Exists(Blob(entry.Id)) || new FileInfo(Blob(entry.Id)).Length!=entry.Bytes ||
                   entry.Digest==null || entry.Digest.Length!=64 || String.IsNullOrEmpty(entry.Full))throw new IOException();
                items.Add(entry);
            }catch{damaged++;}
        }
        return items.OrderByDescending(e=>e.Stamp).ToList();
    }
    public static void Finish(Entry selected,bool restore){
        Store.Init();
        string meta=Meta(selected.Id),copy=Blob(selected.Id);
        Entry e=Store.Read<Entry>(meta);
        if(e.Id!=selected.Id || e.Full!=selected.Full || e.Bytes!=selected.Bytes || e.Digest!=selected.Digest)
            throw new IOException("回收站记录已变化。");
        using(var saved=Exclusive(copy,e,false)){
            if(Store.Hash(saved)!=e.Digest) throw new IOException("回收站文件校验失败，已保留。");
            if(restore){
                VerifyPath(e,new Options{Shaders=true},true);
                Store.NoLink(e.Dir);
                if(File.Exists(e.Full) || Directory.Exists(e.Full))throw new IOException("原位置有同名文件，已保留回收站副本。");
                saved.Position=0;
                string staging=Path.Combine(e.Dir,".restore-"+e.Id);
                using(var dest=new FileStream(staging,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                    saved.CopyTo(dest);dest.Flush(true);dest.Position=0;
                    if(Store.Hash(dest)!=e.Digest)throw new IOException("还原校验失败，回收站副本已保留。");
                }
                File.SetCreationTimeUtc(staging,new DateTime(e.Created,DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(staging,new DateTime(e.Ticks,DateTimeKind.Utc));
                File.Move(staging,e.Full);
                // NTFS tunneling may reapply a previous file's creation time on rename.
                File.SetCreationTimeUtc(e.Full,new DateTime(e.Created,DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(e.Full,new DateTime(e.Ticks,DateTimeKind.Utc));
            }
            RemoveOpen(saved);
        }
        File.Delete(meta);
    }
}
}