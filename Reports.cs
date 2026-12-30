using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiskTidy {
public static class Reports {
    public static readonly string Exe=FindTool();
    static string FindTool(){
        try{
            var saved=UserPaths.Read(UserPaths.Local,"WinDirStat");
            if(saved!=null)return saved;
            foreach(var parent in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Path.Combine(UserPaths.Local,"Programs")})
                foreach(var name in new[]{"WinDirStat-portable.exe","windirstat.exe"}){
                    var tool=Path.Combine(parent,"WinDirStat",name);
                    if(Path.IsPathRooted(tool)&&File.Exists(tool))return tool;
                }
        }catch(IOException){}catch(UnauthorizedAccessException){}
        return "";
    }
    const string Known="C6925752FE688AA72115723F23DBB95A7E1C55F094A7D7F30ACB5F509A38045B";
    public static string Existing=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    // WinDirStat 2.9 exports fixed columns, optionally followed by Owner.
    static string[] Split(string line){
        var fields=new string[10];
        int pos=0,start=0;bool quoted=false;
        for(int i=0;i<=line.Length;i++){
            if(i<line.Length && line[i]=='"')quoted=!quoted;
            if(i==line.Length || (!quoted && line[i]==',')){
                if(pos==10 || quoted)return null;
                var value=line.Substring(start,i-start);
                if(value.Length>=2 && value[0]=='"' && value[value.Length-1]=='"')
                    value=value.Substring(1,value.Length-2).Replace("\"\"","\"");
                fields[pos++]=value;start=i+1;
            }
        }
        return pos<9?null:fields;
    }
    static readonly char[] InvalidPath=Path.GetInvalidPathChars();
    static bool LocalName(string path){
        return path.Length>=3 && path.Length<=32767 && Char.IsLetter(path[0]) && path[1]==':' && path[2]=='\\' &&
            path.IndexOfAny(InvalidPath)<0 && path.IndexOf(':',2)<0 && path.IndexOf('/')<0 &&
            !path.Contains("\\..\\") && !path.Contains("\\.\\") && !path.Contains("\\\\");
    }
    public static Snapshot ReadCsv(string path,CancellationToken token,Action<string> status,Action<string,long,long> onTemp=null,string scope=null){
        var report=new Snapshot{Imported=true,Origin=Path.GetFileName(path),Time=File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm:ss")};
        var usage=new SpaceBuilder(scope);
        string prefix=scope==null?null:scope.TrimEnd('\\')+"\\";
        int rows=0,typed=0;
        using(var reader=new StreamReader(path,new UTF8Encoding(false,true),true,131072)){
            var header=Split(reader.ReadLine()??"");
            if(header==null || header[7].IndexOf("WinDirStat",StringComparison.OrdinalIgnoreCase)<0)
                throw new InvalidDataException("请选择 WinDirStat 导出的扫描树 CSV（9 或 10 列）。");
            string line;
            while((line=reader.ReadLine())!=null){
                if((rows++&8191)==0){token.ThrowIfCancellationRequested(); status("正在读取报告  ·  "+rows.ToString("N0")+" 行");}
                var c=Split(line); uint flags;long size;
                if(c==null || !c[7].StartsWith("0x") || !UInt32.TryParse(c[7].Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out flags) ||
                   !long.TryParse(c[3],NumberStyles.None,CultureInfo.InvariantCulture,out size) || size<0){report.Skipped++;continue;}
                typed++;
                uint type=flags&0xFF;
                if(type!=8){
                    if(scope==null && (type==4||type==2) && LocalName(c[0]))
                        usage.IncludeScope(c[0].Length>3?c[0].TrimEnd('\\'):c[0]);
                    continue;
                }
                if(!LocalName(c[0]) || c[0].EndsWith("\\",StringComparison.Ordinal) ||
                    (prefix!=null && !c[0].StartsWith(prefix,StringComparison.OrdinalIgnoreCase))){report.Skipped++;continue;}
                // Include every file before applying the list's 1 MiB review threshold.
                usage.Add(c[0],size,c[4],c[8]);
                report.Seen++;
                bool temp=onTemp!=null && (c[0].EndsWith(".tmp",StringComparison.OrdinalIgnoreCase)||c[0].EndsWith(".temp",StringComparison.OrdinalIgnoreCase));
                if(!temp && size<1024*1024)continue;
                DateTime time;
                if(!DateTime.TryParseExact(c[6],"yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out time)){
                    report.Skipped++;continue;
                }
                if(temp)onTemp(c[0],size,time.Ticks);
                if(size<1024*1024)continue;
                string ext=Path.GetExtension(c[0]);
                report.Add(new Entry{Full=c[0],Bytes=size,Ticks=time.Ticks,Kind=String.IsNullOrEmpty(ext)?"无扩展名":ext.ToLowerInvariant()});
            }
        }
        if(typed==0)throw new InvalidDataException("没有可识别的 WinDirStat 数据行。");
        report.Usage=usage.Finish(token);
        report.Sort();report.AllDates=true;return report;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup {
        public int cb; public string reserved,desktop,title;
        public int x,y,w,h,xc,yc,attrs,flags;
        public short show,cb2;public IntPtr reserved2,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {public IntPtr process,thread;public uint pid,tid;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,int flags,uint access,IntPtr security);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string exe,StringBuilder args,IntPtr a,IntPtr b,bool inherit,uint flags,IntPtr env,string cwd,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr p,out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr p,uint code);
#if QA
    public static void CheckChrome(){
        string name="DiskTidyWindowQA_"+Guid.NewGuid().ToString("N");
        IntPtr desk=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x000F01FF,IntPtr.Zero);
        if(desk==IntPtr.Zero)throw new IOException("No private desktop. Window test stopped.");
        try{
            var si=new Startup{cb=Marshal.SizeOf(typeof(Startup)),desktop=name,flags=1,show=0};
            var pi=new ProcessInfo();
            var exe=Schedule.Exe;
            var args=new StringBuilder("\""+exe+"\" --qa-window "+name);
            if(!CreateProcess(exe,args,IntPtr.Zero,IntPtr.Zero,false,0x04004000,IntPtr.Zero,Store.Data,ref si,out pi))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try{
                if(WaitForSingleObject(pi.process,65000)==258){
                    TerminateProcess(pi.process,3);WaitForSingleObject(pi.process,3000);throw new Exception("private window timeout");
                }
                uint code;
                if(!GetExitCodeProcess(pi.process,out code)||code!=0)throw new Exception("private window test failed; see QA window.txt");
            }finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
        }finally{CloseDesktop(desk);}
    }
#endif
    static void Export(string path,string root,CancellationToken token) {
        string name="DiskTidy_"+Guid.NewGuid().ToString("N");
        IntPtr desk=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x000F01FF,IntPtr.Zero);
        if(desk==IntPtr.Zero)throw new IOException("无法创建隔离桌面，已跳过 WinDirStat。请导入 CSV。");
        try{
            var si=new Startup{cb=Marshal.SizeOf(typeof(Startup)),desktop=name,flags=1,show=0};
            var pi=new ProcessInfo();
            string target=root.EndsWith("\\")?root+"\\":root;
            var args=new StringBuilder("\""+Exe+"\" /SaveTo \""+path+"\" \""+target+"\"");
            using(var bin=new FileStream(Exe,FileMode.Open,FileAccess.Read,FileShare.Read)){
                if(Store.Hash(bin)!=Known)throw new IOException("WinDirStat 版本已变化，已停止调用。可手动导入 CSV。");
                if(!CreateProcess(Exe,args,IntPtr.Zero,IntPtr.Zero,false,0x04004000,IntPtr.Zero,Store.Data,ref si,out pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            try{
                var sw=System.Diagnostics.Stopwatch.StartNew();
                try{
                    while(WaitForSingleObject(pi.process,300)==258){
                        token.ThrowIfCancellationRequested();
                        if(sw.Elapsed.TotalMinutes>30)throw new TimeoutException("WinDirStat 已超时。");
                        if(sw.ElapsedMilliseconds%3000<350)Store.Space(0);
                    }
                }catch{TerminateProcess(pi.process,2);WaitForSingleObject(pi.process,3000);throw;}
                uint code;
                if(!GetExitCodeProcess(pi.process,out code) || code!=0 || !File.Exists(path))
                    throw new IOException("WinDirStat 导出失败。可导入已有 CSV。");
            }finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
        }finally{CloseDesktop(desk);}
    }
    public static Snapshot Live(string root,CancellationToken token,Action<string> status,Action<string,long,long> onTemp=null){
        root=Store.Local(root);
        if(!Directory.Exists(root))throw new IOException("WinDirStat 扫描目录不可用。");
        Store.Space(512L*1024*1024);
        var p=Store.FileOf("scan-"+Guid.NewGuid().ToString("N")+".csv");
        try{
            status("WinDirStat  ·  正在后台分析 "+root);
            Export(p,root,token);
            var r=ReadCsv(p,token,status,onTemp,root);
            r.Origin=root;r.Imported=false;
            return r;
        }finally{if(File.Exists(p))File.Delete(p);}
    }
}
}
