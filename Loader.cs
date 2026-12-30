using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Threading;

public static class Loader {
    static readonly string Home=UserPaths.Resolve(UserPaths.Local,"DiskTidy");
    const string Module="DiskTidy.dtu";
    static readonly string App=AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Updates=Path.Combine(App,"Updates");
    static readonly string PathNow=Path.Combine(Updates,Module);
    static readonly string Installed=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","DiskTidy");
    const string RegPath=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DiskTidy";
    static bool IsInstalled {get{return App.TrimEnd('\\').Equals(Installed,StringComparison.OrdinalIgnoreCase);}}
    static string[] Candidates(){
        if(!Directory.Exists(Updates))return new string[0];
        return Directory.GetFiles(Updates,"*.dtu").Where(p=>!p.Equals(PathNow,StringComparison.OrdinalIgnoreCase)
            && (File.GetAttributes(p)&FileAttributes.ReparsePoint)==0).ToArray();
    }
    static Version current;
    static string message="";
    static string PublicKey(){
        using(var r=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("public.xml")))return r.ReadToEnd();
    }
    static Assembly Verify(string file) {
        if(!File.Exists(file) || new FileInfo(file).Length>16*1024*1024)throw new InvalidDataException("组件缺失或大小异常。");
        using(var stream=File.OpenRead(file))
        using(var r=new BinaryReader(stream)){
            byte[] sig=r.ReadBytes(256), data=r.ReadBytes((int)stream.Length-256);
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
                rsa.PersistKeyInCsp=false;rsa.FromXmlString(PublicKey());
                if(sig.Length!=256 || !rsa.VerifyData(data,"SHA256",sig))throw new InvalidDataException("组件签名无效。");
            }
            using(var ms=new MemoryStream(data))
            using(var zip=new DeflateStream(ms,CompressionMode.Decompress))
            using(var raw=new MemoryStream()){
                zip.CopyTo(raw);
                var a=Assembly.Load(raw.ToArray());
                if(a.GetName().Name!="DiskTidy.Core" || a.GetType("DiskTidy.Program").GetMethod("Run")==null ||
                   a.GetName().Version.Major!=0) throw new InvalidDataException("组件与当前启动器不兼容，请使用完整包。");
                return a;
            }
        }
    }
    static string Check(){
        Version latest=current;
        message="";
        if(Directory.Exists(Updates))foreach(string f in Candidates()){
            try{var v=Verify(f).GetName().Version;if(v>latest)latest=v;}
            catch{message="已跳过未通过签名或兼容性检查的包。";}
        }
        return latest>current?latest.ToString(3):"";
    }
    static bool Boot(Version version){
        var si=new ProcessStartInfo(Path.Combine(App,"DiskTidy.exe"),"--health "+version.ToString()){
            UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=App};
        using(var p=Process.Start(si))return p.WaitForExit(20000) && p.ExitCode==0;
    }
    public static string Update(string want){
        if(want=="?")return Check();
        if(want=="!")return message;
        using(var single=new Mutex(false,@"Local\DiskTidyUpdate")){
            try{if(!single.WaitOne(0))throw new IOException("另一个更新正在进行。");}catch(AbandonedMutexException){}
            try{
                if(Verify(PathNow).GetName().Version!=current)throw new IOException("组件已变化，请重新打开拾空。");
                if(!Directory.Exists(Home)|| !new DriveInfo(Path.GetPathRoot(Home)).IsReady || new DriveInfo(Path.GetPathRoot(Home)).AvailableFreeSpace<268435456)throw new IOException("数据盘空间不足，已暂停更新。");
                foreach(string f in Candidates()){
                    Version v;
                    try{v=Verify(f).GetName().Version;}catch{continue;}
                    if(v<=current||v.ToString(3)!=want)continue;
                    string backups=Path.Combine(Home,"Backups","Updates");
                    Directory.CreateDirectory(backups);
                    string backup=Path.Combine(backups,"DiskTidy-"+current.ToString(3)+"-"+Guid.NewGuid().ToString("N")+".dtu");
                    // ReplaceFile requires the source and destination on one volume.
                    // Keep the rollback package on F and validate it before the atomic swap.
                    File.Copy(PathNow,backup,false);
                    if(Verify(backup).GetName().Version!=current)throw new IOException("备份校验失败。");
                    File.Replace(f,PathNow,null);
                    try{
                        #if QA
                        if(File.Exists(Path.Combine(App,"fail-boot.test")))throw new IOException("QA rollback");
#endif
                        if(Verify(PathNow).GetName().Version!=v || !Boot(v))throw new IOException("新版启动自检未通过。");
                        if(IsInstalled)using(var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegPath,true)){
                            if(key!=null)key.SetValue("DisplayVersion",v.ToString(3));
                        }
                    }catch{
                        string recovery=Path.Combine(Updates,"restore-"+Guid.NewGuid().ToString("N")+".partial");
                        try{
                            File.Copy(backup,recovery,false);
                            if(Verify(recovery).GetName().Version!=current)throw new IOException("无法核实回滚包。");
                            File.Replace(recovery,PathNow,null);
                            if(!Boot(current))throw new IOException("原版本启动检查失败，备份保存在 数据盘。");
                        }finally{if(File.Exists(recovery))File.Delete(recovery);}
                        throw;
                    }
                    return "已安装 "+want+"，新版已在后台启动自检。请关闭并重新打开拾空。";
                }
                throw new IOException("未找到可用的签名更新包。");
            }finally{single.ReleaseMutex();}
        }
    }
    [STAThread] public static int Main(string[] args) {
        try{
            if(args.Length==1 && args[0]=="--uninstall")return SystemEntry.StartUninstall();
            if(args.Length==1 && args[0]=="--confirm-uninstall")return SystemEntry.ConfirmUninstall();
            if((File.GetAttributes(Updates)&FileAttributes.ReparsePoint)!=0 || (File.GetAttributes(PathNow)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("更新目录和当前组件必须是本地文件。");
            var a=Verify(PathNow);current=a.GetName().Version;
            if(args.Length==2 && args[0]=="--apply-update"){
                Version target;
                if(!Version.TryParse(args[1],out target)||target<=current||target.ToString(3)!=Check())return 9;
                if(!Directory.Exists(Home))return 10;
                string data=Path.Combine(Home,"Data");
                Directory.CreateDirectory(data);
                using(var gate=new FileStream(Path.Combine(data,"active.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
                    Update(args[1]);return 0;
                }
            }
            if(args.Length==2 && args[0]=="--health" && current.ToString()!=args[1])return 3;
#if QA
            if(args.Length==1 && args[0]=="--test-update"){
                string v=Check(); if(v=="")return 9;
                string result=Update(v);
                File.WriteAllText(Path.Combine(App,"verified.txt"),current+" -> "+v+" / "+result);
                return 0;
            }
#endif
            return (int)a.GetType("DiskTidy.Program").GetMethod("Run").Invoke(null,new object[]{args,new Func<string,string>(Update)});
        }catch(Exception e){
            try{if(Directory.Exists(Home))File.AppendAllText(Path.Combine(Home,"startup.log"),DateTime.Now+" "+e.GetBaseException()+"\r\n");}catch{}
            if(args.Length==0 || args[0]=="--uninstall"){
                var error=new System.Windows.Controls.TextBlock{Text="拾空无法启动\n\n"+e.GetBaseException().Message+"\n\n请保留原数据目录，检查 数据盘或使用完整包修复。",Margin=new System.Windows.Thickness(24),TextWrapping=System.Windows.TextWrapping.Wrap,FontSize=15};
                new System.Windows.Application().Run(new System.Windows.Window{Title="拾空",Content=error,Width=500,Height=230,ShowActivated=false});
            }
            return 1;
        }
    }
}