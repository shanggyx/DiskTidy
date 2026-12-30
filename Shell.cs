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
        w.Closing+=(s,e)=>{if(!view.CanClose(w.Close))e.Cancel=true;};
        return w;
    }
}
public class UpdateRecord {
    public string At="",Result="",Source="";
}
public partial class View {
    int tab;
    readonly string[] sections={"General","Rules","Engine","AI","Storage","About"};
    readonly Stack<int> undo=new Stack<int>(),redo=new Stack<int>();
    int navigationRevision;
    bool? compactChoice;
    bool collapsed;
    void AdjustSidebar(){
        bool narrow=compactChoice??(Root.ActualWidth>0&&Root.ActualWidth<1050);
        collapsed=narrow;
        Root.ColumnDefinitions[0].Width=new GridLength(narrow?62:172);
        var width=Math.Max(1140,Math.Min(1280,Root.ActualWidth*0.665));
        Find<Grid>("Body").MaxWidth=width;Find<StackPanel>("Messages").MaxWidth=width;
        Show("BrandName",!narrow);Show("PlanText",!narrow);
        var brand=Find<StackPanel>("Brand");
        brand.Margin=new Thickness(narrow?5:11,0,0,14);
        Btn("Sidebar").ToolTip=narrow?"展开侧栏":"收起侧栏";
        foreach(var button in nav.Where(b=>b!=null)){
            var panel=(StackPanel)button.Content;
            ((TextBlock)panel.Children[0]).Margin=new Thickness(0,0,narrow?0:11,0);
            for(int i=1;i<panel.Children.Count;i++)panel.Children[i].Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
        }
    }
    internal bool HistoryKey(ModifierKeys modifiers,Key key){
        if(modifiers!=ModifierKeys.Alt||approved!=null)return false;
        if(key==Key.Left)Travel(undo,redo);
        else if(key==Key.Right)Travel(redo,undo);
        else return false;
        return true;
    }
    void WireShell(){
        Btn("Sidebar").Click+=(s,e)=>{compactChoice=!collapsed;AdjustSidebar();};
        Root.SizeChanged+=(s,e)=>{if(e.WidthChanged)AdjustSidebar();};AdjustSidebar();
        foreach(string key in new[]{"Minimize","Maximize","CloseApp","Import","SwapReport","Go","Back","Forward","Sidebar"})
            WindowChrome.SetIsHitTestVisibleInChrome(Btn(key),true);
        Btn("Back").Click+=(s,e)=>Travel(undo,redo);
        Btn("Forward").Click+=(s,e)=>Travel(redo,undo);
        Root.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.System && HistoryKey(Keyboard.Modifiers,e.SystemKey))e.Handled=true;
        };
        for(int n=0;n<sections.Length;n++){
            int i=n;Btn(sections[i]+"Tab").Click+=(s,e)=>SetTab(i);
        }
        Combo("Landing").ItemsSource=names.Take(4).ToList();
        Combo("Density").ItemsSource=new[]{"标准","紧凑"};
        Combo("SearchDefault").ItemsSource=new[]{"模糊搜索","精确匹配"};
        Btn("Plan").Click+=(s,e)=>OpenSettings(1);
        Btn("UpdateSettings").Click+=(s,e)=>OpenSettings(5);
        Btn("ShowReleases").Click+=(s,e)=>Navigate(5);
        string sourceUrl=Remote.Repo+"/tree/v"+Program.Version;
        Btn("ShowSource").ToolTip=sourceUrl;
        Btn("ShowSource").Click+=(s,e)=>{
            try{
                using(var browser=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sourceUrl){UseShellExecute=true,ErrorDialog=false})){}
            }catch(Exception){Tell("无法打开默认浏览器。源码地址为 "+sourceUrl,true);}
        };
        Txt("InstallFolder").Text="程序目录    "+AppDomain.CurrentDomain.BaseDirectory;
        Txt("ReleaseVersion").Text="当前版本   v"+Program.Version;
        AddRelease("0.4.4","按用户选择数据目录","保留已配置的工作区，新安装按 Windows 账户隔离。扫描工具可从本机配置或程序目录发现。");
        AddRelease("0.4.3","单击复制路径，双击打开",
            "在「空间排行」单击一行即可复制完整路径。右下角的「复制路径」按钮仍可使用。",
            "双击文件用 Windows 默认应用打开，双击文件夹直接进入目录。双击不会改动剪贴板。");
        AddRelease("0.4.2","按版本查看更新日志",
            "点击左侧版本即可查看详情。首次打开时显示当前版本。",
            "用上下键切换，Home 跳到最新版本，End 跳到最早版本。",
            "窗口较小时可翻页。顶部保留当前版本和检查结果。");
        AddRelease("0.4.1","空间排行与设置保存提醒",
            "新增「空间排行」，可按磁盘占用或逻辑大小查看大文件和大文件夹，支持 Top 5 至 Top 100。",
            "文件夹包含下级目录和小文件。勾选「仅第一层」可比较同级占比。旧版报告需重新扫描或导入才能补全统计。",
            "侧栏的键盘焦点改用圆角实线，保留 Tab 导航与 Alt 前进、后退。",
            "修复未保存列表密度时，返回设置显示「紧凑」但文件列表仍为「标准」的问题。",
            "切换页面、切换设置页签或关闭窗口时，可以保存更改、放弃更改或继续编辑。改回原值时不再提醒。");
        AddRelease("0.4.0","清理建议与后台分析",
            "分析时可以浏览设置和报告。文件按本机建议分类，展开筛选可进一步缩小范围。",
            "GPT、Gemini、DeepSeek、Codex、Cursor 和 Antigravity 支持获取模型列表和手填 ID。发送前可检查匿名摘要。",
            "精简主列表、设置和确认弹窗。小窗口自动折叠侧栏，也可手动切换。",
            "默认移到 Windows 回收站，也可以直接永久删除。每次都需两步确认。",
            "在「设置 → 存储与安全」中更换配置与报告目录，复制校验通过后再切换。");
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
        AddRelease("0.3.0","顶栏与设置",
            "合并窗口标题与导航，支持前进、后退、拖动和双击最大化。",
            "设置中可选择启动页、列表密度和默认搜索方式，规则与计划也移到这里。");
        AddRelease("0.2.1","Windows 安装与增量更新",
            "程序和当前更新包保存在安装目录，配置、报告和备份保留在 数据盘。新增开始菜单和卸载入口。");
        AddRelease("0.2.0","时间筛选与二次确认",
            "默认显示全部日期，支持自定义时段、大小、类型和关键词组合筛选。",
            "每次移入回收站或永久删除都需重新核对清单并确认。");
        AddRelease("0.1.1","首次发布",
            "支持磁盘检查、WinDirStat 报告、定期检查、文件还原和操作记录。");
        WireReleaseReader();
        RefreshCheck();
    }
    sealed class VersionNote {
        public string Badge {get;set;}
        public string Title {get;set;}
        public string[] Changes;
        public Button Link;
    }
    readonly List<VersionNote> versions=new List<VersionNote>();
    int selectedVersion,versionsPerPage=1,notePage;
    readonly List<List<UIElement>> notePages=new List<List<UIElement>>();
    void AddRelease(string version,string title,params string[] changes){
        int index=versions.Count;
        var entry=new VersionNote{Badge="v"+version,Title=title,Changes=changes};
        var button=entry.Link=new Button{
            Content=entry,ToolTip=entry.Badge+"  ·  "+title,Style=(Style)Root.Resources["versionButton"],IsTabStop=false};
        System.Windows.Automation.AutomationProperties.SetName(button,entry.Badge+"  "+title);
        button.Click+=(s,e)=>SelectRelease(index);
        versions.Add(entry);Find<StackPanel>("ReleaseIndex").Children.Add(button);
    }
    void WireReleaseReader(){
        Find<Grid>("ReleaseIndexSpace").SizeChanged+=(s,e)=>LayoutVersions();
        Find<Grid>("NoteSpace").SizeChanged+=(s,e)=>LayoutNotes();
        Btn("NewerVersions").Click+=(s,e)=>SelectRelease((selectedVersion/versionsPerPage-1)*versionsPerPage,true);
        Btn("OlderVersions").Click+=(s,e)=>SelectRelease((selectedVersion/versionsPerPage+1)*versionsPerPage,true);
        Btn("EarlierNotes").Click+=(s,e)=>ShowNotes(notePage-1);
        Btn("LaterNotes").Click+=(s,e)=>ShowNotes(notePage+1);
        Find<StackPanel>("ReleaseIndex").PreviewKeyDown+=(s,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.None)return;
            if(e.Key==Key.Up)SelectRelease(selectedVersion-1,true);
            else if(e.Key==Key.Down)SelectRelease(selectedVersion+1,true);
            else if(e.Key==Key.Home)SelectRelease(0,true);
            else if(e.Key==Key.End)SelectRelease(versions.Count-1,true);
            else return;
            e.Handled=true;
        };
        SelectRelease(Math.Max(0,versions.FindIndex(v=>v.Badge=="v"+Program.Version)));
    }
    void SelectRelease(int index,bool focus=false){
        if(index<0||index>=versions.Count)return;
        selectedVersion=index;notePage=0;
        var v=versions[index];
        Txt("NoteVersion").Text=v.Badge;Txt("NoteHeading").Text=v.Title;
        LayoutVersions();LayoutNotes();
        if(focus)v.Link.Focus();
    }
    void LayoutVersions(){
        double height=Find<Grid>("ReleaseIndexSpace").ActualHeight;
        if(height<=0)return;
        // Balance the last page instead of leaving a single version on its own.
        double step=versions.Max(v=>v.Link.DesiredSize.Height);
        if(step<=0)return;
        int capacity=Math.Max(1,(int)((height-1)/step));
        if(versions.Count>capacity)capacity=Math.Max(1,(int)((height-1-Find<DockPanel>("IndexPager").Height-6)/step));
        int pages=(versions.Count+capacity-1)/capacity;
        versionsPerPage=(versions.Count+pages-1)/pages;
        int current=selectedVersion/versionsPerPage;
        for(int i=0;i<versions.Count;i++){
            var link=versions[i].Link;
            link.IsTabStop=i==selectedVersion;
            link.Visibility=i/versionsPerPage==current?Visibility.Visible:Visibility.Collapsed;
        }
        Show("IndexPager",pages>1);
        Txt("IndexPosition").Text=(current+1)+" / "+pages;
        Btn("NewerVersions").IsEnabled=current>0;
        Btn("OlderVersions").IsEnabled=current+1<pages;
    }
    void LayoutNotes(){
        var space=Find<Grid>("NoteSpace");
        if(space.ActualWidth<=0 || space.ActualHeight<=0)return;
        var rows=new List<DockPanel>();
        foreach(var change in versions[selectedVersion].Changes){
            var row=new DockPanel{Margin=new Thickness(0,0,0,12),UseLayoutRounding=true};
            row.Children.Add(new Border{Background=Color("#269E89"),CornerRadius=new CornerRadius(3),
                Width=6,Height=6,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(2,9,13,0)});
            row.Children.Add(new TextBlock{Text=change,TextWrapping=TextWrapping.Wrap,FontSize=14,
                FontFamily=System.Windows.Documents.TextElement.GetFontFamily(space),
                LineHeight=23,Foreground=Color("#395366")});
            row.Measure(new Size(space.ActualWidth,Double.PositiveInfinity));
            rows.Add(row);
        }
        double limit=space.ActualHeight-2;
        if(rows.Sum(r=>r.DesiredSize.Height)>limit)limit-=Find<StackPanel>("NotePager").Height+8;
        notePages.Clear();
        var group=new List<UIElement>();notePages.Add(group);
        double used=0;
        foreach(var row in rows){
            if(group.Count>0 && used+row.DesiredSize.Height>limit){
                group=new List<UIElement>();notePages.Add(group);used=0;
            }
            group.Add(row);used+=row.DesiredSize.Height;
        }
        ShowNotes(Math.Min(notePage,notePages.Count-1));
    }
    void ShowNotes(int index){
        if(index<0||index>=notePages.Count)return;
        notePage=index;
        var items=Find<StackPanel>("NoteItems");items.Children.Clear();
        foreach(var row in notePages[index])items.Children.Add(row);
        Show("NotePager",notePages.Count>1);
        Txt("NotePosition").Text=(index+1)+" / "+notePages.Count;
        Btn("EarlierNotes").IsEnabled=index>0;
        Btn("LaterNotes").IsEnabled=index+1<notePages.Count;
    }
    void RefreshCheck(){
        string hint="尚未检查 GitHub 上的最新版本。";
        try{
            var last=Store.Read<UpdateRecord>(Store.FileOf("update-check.json"));
            if(last.Source=="GitHub" && !String.IsNullOrEmpty(last.At))hint="GitHub  ·  上次检查  "+last.At+"    ·    "+last.Result;
        }catch{hint="无法读取上次检查记录，可以重新检查。";}
        Txt("ReleaseCheck").Text=Txt("AboutCheck").Text=hint;
        Txt("ReleaseCheck").ToolTip=hint;
    }
    void Travel(Stack<int> from,Stack<int> to){
        if(approved!=null || from.Count==0)return;
        Navigate(from.Peek(),from,to);
    }
    void NavState(){
        Btn("Back").IsEnabled=undo.Count>0;
        Btn("Forward").IsEnabled=redo.Count>0;
        Btn("Plan").IsEnabled=Find<StackPanel>("FooterNav").IsEnabled=true;
    }
    void OpenSettings(int n){
        if(approved!=null)return;
        if(page!=4)Navigate(4);
        SetTab(n);
    }
    void SetTab(int n){
        if(approved!=null || (n!=tab && PromptUnsaved(()=>SetTab(n))))return;
        if(n!=tab)navigationRevision++;
        tab=n;RefreshUnsaved();
        for(int i=0;i<sections.Length;i++){
            var key=sections[i];Show(key+"Panel",n==i);
            Btn(key+"Tab").Background=Color(n==i?"#007462":"Transparent");
            Btn(key+"Tab").FontWeight=n==i?FontWeights.SemiBold:FontWeights.Normal;
            Btn(key+"Tab").Foreground=Color(n==i?"#006D5C":"#526A7C");
        }
        Find<ScrollViewer>("PrefsScroll").ScrollToTop();
        Txt("Subtitle").Text=new[]{"启动页与文件列表","候选类型、忽略路径与定期检查","联动扫描与报告","模型与本机凭据","配置与报告目录、删除确认","版本与 GitHub 更新"}[n];
        Tell("");Show("Go",n<4);Btn("Go").Content=n==3?"保存 AI 设置":"保存设置";
        if(n==1)Txt("NextTime").Text=Schedule.State();
        if(n==5)RefreshCheck();
    }
}
}
