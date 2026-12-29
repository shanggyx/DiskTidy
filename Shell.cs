using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Interop;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace DiskTidy {
public static class DesktopShell {
    [StructLayout(LayoutKind.Sequential)]
    struct PointI {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds {public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorData {public int Size; public Bounds Screen,Work;public int Flags;}
    [StructLayout(LayoutKind.Sequential)]
    struct Limits {public PointI Reserved,MaxSize,MaxPosition,MinTrack,MaxTrack;}
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorData data);
    // Respect the work area on the actual monitor, including side-mounted taskbars.
    static IntPtr BoundsHook(IntPtr handle,int msg,IntPtr wp,IntPtr lp,ref bool handled){
        if(msg==0x24 && lp!=IntPtr.Zero){
            var data=new MonitorData{Size=Marshal.SizeOf(typeof(MonitorData))};
            if(GetMonitorInfo(MonitorFromWindow(handle,2),ref data)){
                var limits=(Limits)Marshal.PtrToStructure(lp,typeof(Limits));
                limits.MaxPosition.X=data.Work.Left-data.Screen.Left;
                limits.MaxPosition.Y=data.Work.Top-data.Screen.Top;
                limits.MaxSize.X=data.Work.Right-data.Work.Left;
                limits.MaxSize.Y=data.Work.Bottom-data.Work.Top;
                Marshal.StructureToPtr(limits,lp,false);handled=true;
            }
        }
        return IntPtr.Zero;
    }
    public static Window Create(View view){
        var area=SystemParameters.WorkArea;
        var w=new Window{Title="拾空 · DiskTidy",Content=view.Root,Width=Math.Min(1180,area.Width),Height=Math.Min(794,area.Height),
            MinHeight=Math.Min(635,area.Height),MinWidth=Math.Min(960,area.Width),WindowStartupLocation=WindowStartupLocation.CenterScreen,
            WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.CanResize,ShowActivated=false,Background=Brushes.White};
        var chrome=new WindowChrome{CaptionHeight=58,ResizeBorderThickness=new Thickness(6),
            GlassFrameThickness=new Thickness(0),CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false};
        WindowChrome.SetWindowChrome(w,chrome);
        w.SourceInitialized+=(s,e)=>HwndSource.FromHwnd(new WindowInteropHelper(w).Handle).AddHook(BoundsHook);
        var max=view.Find<Button>("Maximize");
        Action state=()=>{
            bool expanded=w.WindowState==WindowState.Maximized;
            max.Content=expanded?"\uE923":"\uE922";max.ToolTip=expanded?"还原窗口":"最大化";
            chrome.ResizeBorderThickness=new Thickness(expanded?0:6);
            chrome.CaptionHeight=expanded?64:58;
        };
        w.StateChanged+=(s,e)=>state();
        view.Find<Button>("Minimize").Click+=(s,e)=>w.WindowState=WindowState.Minimized;
        max.Click+=(s,e)=>w.WindowState=w.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        view.Find<Button>("CloseApp").Click+=(s,e)=>w.Close();
        w.Closing+=(s,e)=>{if(view.Busy){view.Stop();e.Cancel=true;}};
        return w;
    }
}
public class UpdateRecord {
    public string At="",Result="",Source="";
}
public partial class View {
    int tab;
    readonly string[] sections={"General","Rules","Engine","Storage","About"};
    readonly Stack<int> undo=new Stack<int>(),redo=new Stack<int>();
    bool traveling;
    void WireShell(){
        foreach(string key in new[]{"Minimize","Maximize","CloseApp","Import","Go","Back","Forward"})
            WindowChrome.SetIsHitTestVisibleInChrome(Btn(key),true);
        Btn("Back").Click+=(s,e)=>Travel(undo,redo);
        Btn("Forward").Click+=(s,e)=>Travel(redo,undo);
        Root.PreviewKeyDown+=(s,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.Alt || e.Key!=Key.System || approved!=null)return;
            if(e.SystemKey==Key.Left){Travel(undo,redo);e.Handled=true;}
            else if(e.SystemKey==Key.Right){Travel(redo,undo);e.Handled=true;}
        };
        for(int n=0;n<sections.Length;n++){
            int i=n;Btn(sections[i]+"Tab").Click+=(s,e)=>SetTab(i);
        }
        Combo("Landing").ItemsSource=names.Take(4).ToList();
        Combo("Density").ItemsSource=new[]{"标准","紧凑"};
        Combo("SearchDefault").ItemsSource=new[]{"模糊搜索","精确匹配"};
        Btn("Plan").Click+=(s,e)=>OpenSettings(1);
        Btn("EditRules").Click+=(s,e)=>SetTab(1);
        Btn("ReviewBin").Click+=(s,e)=>SetTab(3);
        Btn("BinDetails").Click+=(s,e)=>OpenSettings(3);
        Btn("ShowBin").Click+=(s,e)=>Navigate(2);
        Btn("UpdateSettings").Click+=(s,e)=>OpenSettings(4);
        Btn("ShowReleases").Click+=(s,e)=>Navigate(5);
        string sourceUrl=Remote.Repo+"/tree/v"+Program.Version;
        Btn("ShowSource").ToolTip=sourceUrl;
        Btn("ShowSource").Click+=(s,e)=>{
            try{
                using(var browser=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sourceUrl){UseShellExecute=true,ErrorDialog=false})){}
            }catch(Exception){Tell("无法打开默认浏览器。源码地址为 "+sourceUrl,true);}
        };
        Txt("DataFolder").Text="配置与报告    "+Store.Data;
        Txt("BinFolder").Text="拾空回收站    "+Store.Vault;
        Txt("InstallFolder").Text="程序目录    "+AppDomain.CurrentDomain.BaseDirectory;
        Txt("ReleaseVersion").Text="当前版本   v"+Program.Version;
        AddRelease("0.3.4","查看本版源码",
            "点击「查看本版源码」可直接打开当前版本对应的 GitHub 代码。",
            "修正发布附件的上传地址，并把源代码提交号和源码包校验值加入签名更新清单。");
        AddRelease("0.3.3","选择扫描目录",
            "「扫描目录」可以打开系统文件夹选择器，也可以直接粘贴路径。点「开始分析」后才扫描。",
            "「设置 → WinDirStat」也支持选择联动目录。按版本在 GitHub 同步发布源码和增量包。");
        AddRelease("0.3.2","修复首次连接 GitHub 失败",
            "在发出请求前初始化 TLS 连接，修复部分 Windows 电脑首次检查更新时的握手失败。");
        AddRelease("0.3.1","GitHub 远端更新",
            "点击「检查更新」获取 GitHub 最新正式版，确认后下载签名增量包。检查失败时保留当前版本。",
            "下载后核对大小、SHA-256 和签名。安装失败时自动恢复旧版。");
        AddRelease("0.3.0","顶栏、设置与拾空回收站",
            "合并窗口标题与导航，支持前进、后退、拖动和双击最大化。",
            "设置中可选择启动页、列表密度与默认搜索方式，规则与计划也移到这里。",
            "原隔离区改名为拾空回收站。文件位置不变，已有文件可继续还原。");
        AddRelease("0.2.1","Windows 安装与增量更新",
            "程序和当前更新包安装在 C 盘，配置、报告和备份保留在 F 盘。新增开始菜单和卸载入口。");
        AddRelease("0.2.0","时间筛选与二次确认",
            "默认显示全部日期，支持自定义时段、大小、类型和关键词组合筛选。",
            "每次移入回收站或永久删除都需重新核对清单并确认。");
        AddRelease("0.1.1","首次发布",
            "支持磁盘检查、WinDirStat 报告、定期检查、文件还原和操作记录。");
        RefreshCheck();
    }
    void AddRelease(string version,string title,params string[] changes){
        var panel=new StackPanel();
        var line=new StackPanel{Orientation=Orientation.Horizontal};
        var badge=new TextBlock{Text="v"+version,FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Color("#006B5B")};
        line.Children.Add(new Border{CornerRadius=new CornerRadius(6),Background=Color("#E1F5EE"),Padding=new Thickness(10,5,10,5),Child=badge});
        line.Children.Add(new TextBlock{Text=title,FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(13,0,0,0)});
        panel.Children.Add(line);
        foreach(string change in changes)panel.Children.Add(new TextBlock{Text="•   "+change,Style=(Style)Root.Resources["detail"],Margin=new Thickness(2,9,0,0)});
        Find<StackPanel>("ReleaseCards").Children.Add(new Border{Style=(Style)Root.Resources["card"],Margin=new Thickness(0,13,0,0),Child=panel});
    }
    void RefreshCheck(){
        string hint="尚未检查 GitHub 上的最新版本。";
        try{
            var last=Store.Read<UpdateRecord>(Store.FileOf("update-check.json"));
            if(last.Source=="GitHub" && !String.IsNullOrEmpty(last.At))hint="GitHub  ·  上次检查  "+last.At+"    ·    "+last.Result;
        }catch{hint="无法读取上次检查记录，可以重新检查。";}
        Txt("ReleaseCheck").Text=Txt("AboutCheck").Text=hint;
    }
    void Travel(Stack<int> from,Stack<int> to){
        if(Busy || approved!=null || from.Count==0)return;
        traveling=true;
        try{to.Push(page);Navigate(from.Pop());}finally{traveling=false;}
    }
    void NavState(){
        Btn("Back").IsEnabled=!Busy&&undo.Count>0;
        Btn("Forward").IsEnabled=!Busy&&redo.Count>0;
        Btn("Plan").IsEnabled=Find<StackPanel>("FooterNav").IsEnabled=!Busy;
    }
    void OpenSettings(int n){
        if(Busy || approved!=null)return;
        Navigate(4); SetTab(n);
    }
    void SetTab(int n){
        tab=n;
        for(int i=0;i<sections.Length;i++){
            var key=sections[i];Show(key+"Panel",n==i);
            Btn(key+"Tab").Background=Color(n==i?"#007968":"#E1E9EF");
            Btn(key+"Tab").Foreground=Color(n==i?"White":"#284352");
        }
        Find<ScrollViewer>("PrefsScroll").ScrollToTop();
        Txt("Subtitle").Text="常规偏好、检查计划与本机存储";
        Tell(n<3?"点击右上角「保存设置」应用更改。":n==3?"拾空回收站与 Windows 回收站分开管理。":"从 GitHub 检查正式版，安装前会请求确认。");
        Show("Go",n<3);
        if(n==4)RefreshCheck();
    }
}
}
