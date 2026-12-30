using System;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

// Per-user Windows integration. No machine-wide keys or automatic startup.
static class SystemEntry {
    internal static readonly string Home=UserPaths.Resolve(UserPaths.Local,"DiskTidy");
    internal const string Title="拾空 DiskTidy";
    internal const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DiskTidy";
    internal static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","DiskTidy");
    internal static readonly string Exe=Path.Combine(Folder,"DiskTidy.exe");
    internal static readonly string Pack=Path.Combine(Folder,"Updates","DiskTidy.dtu");
    static readonly string[] Links={
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),Title+".lnk")
    };
    static bool OwnLink(dynamic shell,string path){
        if(!File.Exists(path))return false;
        var link=shell.CreateShortcut(path);
        return string.Equals((string)link.TargetPath,Exe,StringComparison.OrdinalIgnoreCase);
    }
    public static void Register(string version){
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        foreach(string path in Links){
            if(!Directory.Exists(Path.GetDirectoryName(path)))continue;
            if(File.Exists(path) && !OwnLink(shell,path))throw new IOException("同名快捷方式属于其他程序，已保留。");
            dynamic link=shell.CreateShortcut(path);
            link.TargetPath=Exe;link.WorkingDirectory=Folder;link.Arguments="";
            link.IconLocation=Exe+",0";link.Description="拾空 · 磁盘检查与文件还原";
            link.Save();
        }
        using(var key=Registry.CurrentUser.CreateSubKey(Key)){
            key.SetValue("DisplayName",Title);
            key.SetValue("DisplayVersion",version);
            key.SetValue("DisplayIcon",Exe+",0");
            key.SetValue("Publisher","DiskTidy");
            key.SetValue("InstallLocation",Folder);
            key.SetValue("InstallDate",DateTime.Today.ToString("yyyyMMdd"));
            key.SetValue("UninstallString","\""+Exe+"\" --uninstall");
            key.SetValue("NoModify",1);key.SetValue("NoRepair",1);
        }
    }
    public static int StartUninstall(){
        if(!String.Equals(Assembly.GetExecutingAssembly().Location,Exe,StringComparison.OrdinalIgnoreCase))return 2;
        if(!Directory.Exists(Home)||new DriveInfo(Path.GetPathRoot(Home)).AvailableFreeSpace<268435456)
            throw new IOException("请先恢复 数据盘及可用空间，原数据不会迁移。");
        string work=Path.Combine(Home,"Build","Maintenance");
        Directory.CreateDirectory(work);
        string tool=Path.Combine(work,"DiskTidy-"+Guid.NewGuid().ToString("N")+".exe");
        File.Copy(Exe,tool,false);
        Process.Start(new ProcessStartInfo(tool,"--confirm-uninstall"){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=work});
        return 0;
    }
    static void Unregister(){
        if((File.GetAttributes(Folder)&FileAttributes.ReparsePoint)!=0 ||
           (File.GetAttributes(Path.GetDirectoryName(Pack))&FileAttributes.ReparsePoint)!=0)
            throw new IOException("安装路径异常，已停止卸载。");
        if(Process.GetProcessesByName("DiskTidy").Any())throw new IOException("请先正常退出拾空。");
        string taskName="DiskTidy-Check-"+WindowsIdentity.GetCurrent().User.Value;
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));service.Connect();
        dynamic root=service.GetFolder("\\");
        try{
            dynamic task=root.GetTask(taskName);
            if(String.Equals((string)task.Definition.Actions[1].Path,Exe,StringComparison.OrdinalIgnoreCase)
                && (string)task.Definition.Actions[1].Arguments=="--scan")root.DeleteTask(taskName,0);
        }catch(Exception e){if(e.HResult!=unchecked((int)0x80070002))throw;}
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
        foreach(string path in Links)if(OwnLink(shell,path))File.Delete(path);
        File.Delete(Pack);File.Delete(Exe);
        foreach(string dir in new[]{Path.GetDirectoryName(Pack),Folder})
            if(!Directory.EnumerateFileSystemEntries(dir).Any())Directory.Delete(dir,false);
        Registry.CurrentUser.DeleteSubKey(Key,false);
    }
    public static int ConfirmUninstall(){
        // Only reached by an explicit interactive uninstall. There is no silent removal option.
        if(!Directory.Exists(Folder))return 2;
        var box=new StackPanel{Margin=new Thickness(24)};
        var w=new Window{Title=Title+" · 卸载",Content=box,Width=530,SizeToContent=SizeToContent.Height,ShowActivated=false};
        var text=new TextBlock{Text="卸载拾空将移除安装文件、快捷方式及本程序的检查计划。\n\n配置、报告、操作记录和备份将全部保留。",FontSize=15,TextWrapping=TextWrapping.Wrap};
        var check=new CheckBox{Content="我确认卸载拾空并保留 数据盘数据",Visibility=Visibility.Collapsed,Margin=new Thickness(0,16,0,0)};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,18,0,0)};
        var cancel=new Button{Content="取消",Padding=new Thickness(16,6,16,6)};
        var next=new Button{Content="下一步",Padding=cancel.Padding,Margin=new Thickness(10,0,0,0)};
        cancel.Click+=(s,e)=>w.Close();
        check.Checked+=(s,e)=>next.IsEnabled=true;
        check.Unchecked+=(s,e)=>next.IsEnabled=false;
        next.Click+=(s,e)=>{
            if(check.Visibility!=Visibility.Visible){check.Visibility=Visibility.Visible;next.Content="确认卸载";next.IsEnabled=false;return;}
            if(check.IsChecked!=true)return;
            try{Unregister();text.Text="已卸载拾空，保留了 数据盘数据。";}
            catch(Exception error){text.Text="卸载未完成。"+error.Message;}
            next.Visibility=check.Visibility=Visibility.Collapsed;cancel.Content="关闭";
        };
        buttons.Children.Add(cancel);buttons.Children.Add(next);box.Children.Add(text);box.Children.Add(check);box.Children.Add(buttons);
        return new Application().Run(w);
    }
}
