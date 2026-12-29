using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DiskTidy {
public sealed class AgentCommand {
    public string Exe,Script;
}
public static class Agents {
    static readonly Encoding Utf8=new UTF8Encoding(false);
    static IEnumerable<string> Versions(string dir,string suffix){
        if(!Directory.Exists(dir))yield break;
        string[] children;
        try{children=Directory.GetDirectories(dir);}catch{yield break;}
        foreach(string path in children.OrderByDescending(p=>Directory.GetLastWriteTimeUtc(p)))yield return Path.Combine(path,suffix);
    }
    static IEnumerable<string> Candidates(int id){
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(id==3){
            foreach(var f in Versions(Path.Combine(local,@"OpenAI\Codex\bin"),"codex.exe"))yield return f;
            yield return Path.Combine(home,@".local\bin\codex.exe");
        }else if(id==4){
            foreach(var f in Versions(Path.Combine(Store.Home,@"Tools\CursorAgent"),@"dist-package\index.js"))yield return f;
            foreach(var f in Versions(Path.Combine(local,@"cursor-agent\versions"),"index.js"))yield return f;
            yield return Path.Combine(local,@"cursor-agent\cursor-agent.exe");
            yield return Path.Combine(home,@".local\bin\cursor-agent.exe");
        }else if(id==5){
            string packages=Path.Combine(local,@"Microsoft\WinGet\Packages");
            foreach(var path in Versions(packages,"agy.exe"))
                if(path.IndexOf("Google.AntigravityCLI_",StringComparison.OrdinalIgnoreCase)>=0)yield return path;
            yield return Path.Combine(home,@".local\bin\agy.exe");
        }
        string name=id==3?"codex.exe":id==4?"cursor-agent.exe":"agy.exe";
        foreach(string dir in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
            string root=dir.Trim().Trim('"');
            if(root.Length<3 || root[1]!=':' || root[2]!='\\')continue;
            yield return Path.Combine(root,name);
        }
    }
    public static AgentCommand Find(int id,AiProfile profile){
        if(id<3 || id>5)return null;
        var paths=String.IsNullOrWhiteSpace(profile.ProgramPath)?Candidates(id):new[]{profile.ProgramPath.Trim().Trim('"')};
        foreach(string path in paths){
            try{
                if(path.Length<4||path[1]!=':'||path[2]!='\\'||!File.Exists(path))continue;
                var leaf=Path.GetFileName(path).ToLowerInvariant();
                if(id==4 && leaf=="index.js"){
                    var node=Path.Combine(Path.GetDirectoryName(path),"node.exe");
                    if(File.Exists(node))return new AgentCommand{Exe=node,Script=path};
                }
                if((id==3&&leaf=="codex.exe") || (id==4&&(leaf=="agent.exe"||leaf=="cursor-agent.exe")) ||
                   (id==5&&leaf=="agy.exe"))return new AgentCommand{Exe=path};
            }catch(ArgumentException){}
        }
        return null;
    }
    static string Quote(string s){
        var q=new StringBuilder("\"");int slashes=0;
        foreach(char c in s){
            if(c=='\\'){slashes++;continue;}
            if(c=='"')q.Append('\\',2*slashes+1);else q.Append('\\',slashes);
            q.Append(c);slashes=0;
        }
        q.Append('\\',2*slashes);return q.Append('"').ToString();
    }
    static List<string> Args(int id,AgentCommand cmd,string model,string prompt){
        var args=new List<string>{cmd.Exe};
        if(cmd.Script!=null)args.Add(cmd.Script);
        if(id==3){
            args.AddRange(new[]{"-a","never","exec","--sandbox","read-only","--ephemeral","--skip-git-repo-check","--ignore-user-config",
                "--web-search","disabled","--no-subagents","--no-read-memories","--disable","shell_tool","--color","never"});
        }else if(id==4){
            args.AddRange(new[]{"--print","--mode","ask","--output-format","text","--trust"});
        }else{
            var settings=new {permissions=new {deny=new[]{"read_file(*)","write_file(*)","command(*)","mcp(*)","read_url(*)","execute_url(*)"}}};
            args.AddRange(new[]{"--no-server","--mode","plan","--disable-slash-commands","--print-timeout","110s",
                "--settings",Ai.Json().Serialize(settings),"--output-format","text"});
        }
        if(model.Length>0)args.AddRange(new[]{"--model",model});
        if(id==5)args.Add("--print");
        args.Add(id==3?"-":prompt);
        return args;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Startup {
        public int cb;public string reserved,desktop,title;
        public int x,y,w,h,xc,yc,attrs,flags;
        public short show,cb2;public IntPtr reserved2,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInfo {public IntPtr process,thread;public uint pid,tid;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,int flags,uint access,IntPtr security);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcess(string exe,StringBuilder args,IntPtr a,IntPtr b,bool inherit,uint flags,IntPtr env,string cwd,ref Startup si,out ProcessInfo pi);
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr security,string name);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job,IntPtr proc);
    [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job,uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr proc,uint code);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr p,out uint code);
    static IntPtr EnvironmentBlock(int id,string folder){
        var env=new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(DictionaryEntry kv in Environment.GetEnvironmentVariables()){
            string name=(string)kv.Key;
            if(name.StartsWith("=")||name.Length==0)continue;
            if((name.EndsWith("_KEY",StringComparison.OrdinalIgnoreCase)||name.IndexOf("TOKEN",StringComparison.OrdinalIgnoreCase)>=0 ||
               name.IndexOf("SECRET",StringComparison.OrdinalIgnoreCase)>=0||name.IndexOf("PASSWORD",StringComparison.OrdinalIgnoreCase)>=0)
               && !(id==4&&name.Equals("CURSOR_API_KEY",StringComparison.OrdinalIgnoreCase)))continue;
            if(name.Equals("NODE_OPTIONS",StringComparison.OrdinalIgnoreCase))continue;
            env[name]=(string)kv.Value;
        }
        env["TMP"]=env["TEMP"]=folder;
        env["NO_COLOR"]=env["CI"]=env["CURSOR_DISABLE_AUTO_UPDATE"]=env["NO_UPDATE_NOTIFIER"]="1";
        env["GIT_TERMINAL_PROMPT"]="0";env["GCM_INTERACTIVE"]="never";
        return Marshal.StringToHGlobalUni(String.Join("\0",env.Select(kv=>kv.Key+"="+kv.Value))+"\0\0");
    }
    static uint Run(int id,AgentCommand cmd,List<string> args,string directory,string input,string output,string error,CancellationToken token,bool catalog=false){
        string name="DiskTidyReview_"+Guid.NewGuid().ToString("N");
        IntPtr desktop=CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,0x000F01FF,IntPtr.Zero);
        if(desktop==IntPtr.Zero)throw new IOException("无法创建独立桌面，已停止调用。");
        IntPtr job=IntPtr.Zero,env=IntPtr.Zero;var pi=new ProcessInfo();
        try{
            job=CreateJobObject(IntPtr.Zero,null);
            if(job==IntPtr.Zero)throw new IOException("无法隔离复核进程。");
            env=EnvironmentBlock(id,directory);
            using(var stdin=new FileStream(input,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Inheritable))
            using(var stdout=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Inheritable))
            using(var stderr=new FileStream(error,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Inheritable)){
                var si=new Startup{cb=Marshal.SizeOf(typeof(Startup)),desktop=name,flags=0x101,show=0,
                    input=stdin.SafeFileHandle.DangerousGetHandle(),output=stdout.SafeFileHandle.DangerousGetHandle(),error=stderr.SafeFileHandle.DangerousGetHandle()};
                var line=new StringBuilder(String.Join(" ",args.Select(Quote)));
                token.ThrowIfCancellationRequested();
                // CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_DEFAULT_ERROR_MODE | CREATE_SUSPENDED.
                if(!CreateProcess(cmd.Exe,line,IntPtr.Zero,IntPtr.Zero,true,0x08000404|0x04000000,env,directory,ref si,out pi))
                    throw new IOException("命令行程序无法在后台启动。");
                if(!AssignProcessToJobObject(job,pi.process) || ResumeThread(pi.thread)==UInt32.MaxValue){
                    TerminateProcess(pi.process,1);throw new IOException("无法管理复核进程，已停止。");
                }
                var sw=Stopwatch.StartNew();uint result;
                while((result=WaitForSingleObject(pi.process,150))==258){
                    token.ThrowIfCancellationRequested();
                    if(sw.Elapsed.TotalSeconds>(catalog?32:125))throw new IOException("复核超时。请检查命令行登录状态。");
                    if(stdout.Length>(catalog?12582912:1048576)||stderr.Length>4194304)throw new IOException("命令行输出异常，已停止。");
                }
                uint code;
                if(result!=0||!GetExitCodeProcess(pi.process,out code))throw new IOException("命令行程序异常退出。");
                return code;
            }
        }finally{
            if(job!=IntPtr.Zero){TerminateJobObject(job,2);CloseHandle(job);}
            if(pi.process!=IntPtr.Zero){WaitForSingleObject(pi.process,2000);CloseHandle(pi.process);}
            if(pi.thread!=IntPtr.Zero)CloseHandle(pi.thread);
            if(env!=IntPtr.Zero)Marshal.FreeHGlobal(env);
            CloseDesktop(desktop);
        }
    }
    public static string Catalog(int id,AiProfile profile,CancellationToken token){
        if(id<3||id>5)throw new ArgumentOutOfRangeException("id");
        var cmd=Find(id,profile);
        if(cmd==null)throw new IOException("未找到 "+Ai.Names[id]+" 命令行程序，可指定路径或手动填写模型 ID。");
        Store.Space(0);
        string session=Path.Combine(Store.Home,"AI","Requests",Guid.NewGuid().ToString("N"));
        string work=Path.Combine(session,"work");
        Directory.CreateDirectory(work);
        string input=Path.Combine(session,"stdin"),output=Path.Combine(session,"stdout"),error=Path.Combine(session,"stderr");
        try{
            File.WriteAllText(input,"",Utf8);
            var args=new List<string>{cmd.Exe};
            if(cmd.Script!=null)args.Add(cmd.Script);
            if(id==3)args.Add("debug");
            args.Add("models");
            uint code=Run(id,cmd,args,work,input,output,error,token,true);
            token.ThrowIfCancellationRequested();
            if(code!=0){
                string err=new FileInfo(error).Length<1048576?File.ReadAllText(error,Utf8):"";
                throw new IOException("客户端未返回列表。"+Failure(err));
            }
            if(new FileInfo(output).Length>12582912)throw new IOException("模型列表过大，请手动输入。");
            return File.ReadAllText(output,Utf8);
        }finally{
            foreach(string path in new[]{input,output,error})try{if(File.Exists(path))File.Delete(path);}catch{}
            try{Directory.Delete(work,false);Directory.Delete(session,false);}catch{}
        }
    }
    public static string Invoke(int id,AiProfile profile,string model,string prompt,CancellationToken token){
        var cmd=Find(id,profile);
        if(cmd==null)throw new IOException("请在「设置 → AI 服务」中指定 "+Ai.Names[id]+" 命令行程序。");
        Store.Space(0);
        string root=Path.Combine(Store.Home,"AI","Requests");
        string session=Path.Combine(root,Guid.NewGuid().ToString("N"));
        string work=Path.Combine(session,"work");
        Directory.CreateDirectory(work);
        string input=Path.Combine(session,"input.txt"), output=Path.Combine(session,"output.txt"), error=Path.Combine(session,"log.txt");
        try{
            File.WriteAllText(input,id==3?prompt:"",Utf8);
            if(Directory.GetFileSystemEntries(work).Length!=0||(File.GetAttributes(work)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("复核工作目录不是独立空目录，已停止。");
            uint code=Run(id,cmd,Args(id,cmd,model,prompt),work,input,output,error,token);
            token.ThrowIfCancellationRequested();
            if(code!=0){
                string details=new FileInfo(error).Length<1048576?File.ReadAllText(error,Utf8):"";
                string why=Failure(details);
#if QA
                // Diagnostics never persist raw command output, login data or model input.
                File.AppendAllText(Path.Combine(Store.Home,"QA","cli-outcome.txt"),Ai.Names[id]+" "+code+" "+why+"\n");
#endif
                throw new IOException(Ai.Names[id]+" 返回 "+code+"。"+why);
            }
            if(new FileInfo(output).Length>1048576)throw new IOException("命令行回复过长，未采纳。");
            return File.ReadAllText(output,Utf8);
        }finally{
            foreach(string f in new[]{input,output,error})try{if(File.Exists(f))File.Delete(f);}catch{}
            try{Directory.Delete(work,false);Directory.Delete(session,false);}catch{}
        }
    }
    static string Failure(string err){
        var s=err.ToLowerInvariant();
        if(s.Contains("auth")||s.Contains("login")||s.Contains("log in")||s.Contains("sign in")||s.Contains("401"))return "请先登录对应的命令行客户端。";
        if(s.Contains("quota")||s.Contains("rate limit")||s.Contains("limit reached")||s.Contains("429"))return "额度不足或请求频繁。";
        if(s.Contains("trust"))return "客户端要求确认工作目录信任，已停止。";
        if(s.Contains("invalid")||s.Contains("unknown")||s.Contains("usage:"))return "请检查模型名称与客户端版本。";
        if(s.Contains("network")||s.Contains("connect")||s.Contains("timeout"))return "请检查网络连接。";
        return "请核对客户端登录状态、模型及额度。";
    }
}
}
