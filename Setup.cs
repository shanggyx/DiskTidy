using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
class Setup {
    static string Root {get{return SystemEntry.Home;}}
    static string Version {get{return Assembly.GetExecutingAssembly().GetName().Version.ToString(3);}}
    static void Put(string resource,string path){
        using(var data=Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            data.CopyTo(f);f.Flush(true);
        }
    }
    static void Run(string exe,string arguments){
        using(var p=Process.Start(new ProcessStartInfo(exe,arguments){WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden})){
            if(!p.WaitForExit(60000)||p.ExitCode!=0)throw new IOException("自检或更新未完成。"+arguments);
        }
    }
    static void Install(bool test){
        if(!new DriveInfo(Path.GetPathRoot(Root)).IsReady || new DriveInfo(Path.GetPathRoot(Root)).AvailableFreeSpace<1073741824L)
            throw new IOException("请检查 数据盘是否可用且至少有 1 GB 剩余空间。");
        if(!test && new DriveInfo(SystemEntry.Folder.Substring(0,3)).AvailableFreeSpace<67108864)
            throw new IOException("安装盘空间不足。");
        if(!Directory.Exists(Root)){
            if(!Directory.Exists(Path.GetPathRoot(Root)))throw new IOException("找不到原数据位置。请检查 数据盘上的 DiskTidy 工作区。");
            Directory.CreateDirectory(Root);
        }
        string folder=test?Path.Combine(Root,"QA","setup-"+Guid.NewGuid().ToString("N")):SystemEntry.Folder;
        if(Directory.Exists(folder))throw new IOException("已有安装目录。请在拾空内使用增量更新。");
        var updates=Path.Combine(folder,"Updates");
        var exe=Path.Combine(folder,"DiskTidy.exe");
        var current=Path.Combine(updates,"DiskTidy.dtu");
        var staged=Path.Combine(updates,"DiskTidy-"+Version+".dtu");
        Directory.CreateDirectory(updates);
        try{
            Put("launcher",exe);
            Put("app",current);
            Run(exe,"--health "+Version+".0");
        }catch{
            foreach(string path in new[]{exe,current,staged})if(File.Exists(path))File.Delete(path);
            if(Directory.GetFileSystemEntries(updates).Length==0)Directory.Delete(updates,false);
            if(Directory.GetFileSystemEntries(folder).Length==0)Directory.Delete(folder,false);
            throw;
        }
        if(!test)SystemEntry.Register(Version);
    }
    [STAThread] static int Main(string[] args) {
        int result=0;
        string message;
        string option=args.Length==0?"":args[0];
        if(args.Length>1 || !(option==""||option=="--silent"||option=="--qa"))return 2;
        try{
            Install(option=="--qa");
            message="已安装拾空 "+Version+"。可在开始菜单中搜索「拾空」。\n\n"+SystemEntry.Exe;
        }catch(Exception ex){
            result=1;message=ex.Message;
            try{if(Directory.Exists(Root))File.AppendAllText(Path.Combine(Root,"setup.log"),DateTime.Now+" "+ex+"\r\n");}catch{}
        }
        if(args.Length==0)new Application().Run(new Window{Title="拾空 · 安装",ShowActivated=false,Width=500,Height=190,Content=new TextBlock{Text=message,FontSize=15,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(22)}});
        return result;
    }
}