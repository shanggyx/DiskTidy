using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DiskTidy {
public static class Program {
    public static string Version {get{return Assembly.GetExecutingAssembly().GetName().Version.ToString(3);}}
    public static Func<string,string> Update;
    public static int Run(string[] args,Func<string,string> update){
        Update=update;
        if(args.Length!=0){
            if(args[0]=="--health"){new Application();DesktopShell.Create(new View(true));return 0;}
#if QA
            if(args[0]=="--render")return UiTests.Test();
            if(args[0]=="--qa-feed")return UiTests.Feed();
            if(args[0]=="--qa-apply")return UiTests.ApplyLive();
            if(args[0]=="--qa-window" && args.Length==2)return UiTests.Probe(args[1]);
#endif
            if(args[0]=="--check-updates"){
                Storage.Select();Store.Init();
                try{var info=Remote.Check(CancellationToken.None);Remote.Record(Remote.Summary(info));return 0;}
                catch(Exception ex){Remote.Record("检查失败，"+ex.Message);return 5;}
            }
            if(args[0]!="--scan")return 2;
            try{
                Storage.Select();Store.Init();
                Snapshot r=Jobs.Run(true,CancellationToken.None,s=>{});
                return String.IsNullOrEmpty(r.Warning)?0:4;
            }catch(Exception e){Store.Note("检查未完成",e.Message);throw;}
        }
        Storage.Select();Store.Init();
        var app=new Application();
        // Loading the last report may start in the constructor, before Application.Run.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var view=new View();
        var w=DesktopShell.Create(view);
        app.DispatcherUnhandledException+=(s,e)=>{view.Tell(e.Exception.GetBaseException().Message,true);e.Handled=true;};
        return app.Run(w);
    }
}
public partial class View {
    public Grid Root;
    public static Grid Layout(){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            return (Grid)XamlReader.Load(stream);
    }
    public T Find<T>(string name) where T:FrameworkElement {return (T)Root.FindName(name);}
    Button Btn(string id){return Find<Button>(id);}
    TextBlock Txt(string id){return Find<TextBlock>(id);}
    TextBox Box(string id){return Find<TextBox>(id);}
    ComboBox Combo(string id){return Find<ComboBox>(id);}
    CheckBox Check(string id){return Find<CheckBox>(id);}
    void Show(string id,bool show){Find<FrameworkElement>(id).Visibility=show?Visibility.Visible:Visibility.Collapsed;}
    static Brush Color(string code){return (Brush)new BrushConverter().ConvertFromString(code);}
    public void Tell(string message,bool warning=false){
        savedNotice=false;
        Show("Status",!String.IsNullOrWhiteSpace(message));Txt("Status").Text=message;Txt("Status").ToolTip=message;
        Txt("Status").Foreground=Color(warning?"#A13F23":"#536C7F");
    }
    int page=-1,loadGeneration;
    bool conflictShown;
    bool loading,checking,filterPending;
    DispatcherTimer searchDelay;
    string taskName;
    CancellationTokenSource cancel,checkToken;
    bool Working {get{return taskName!=null;}}
    public bool Busy {get{return Working||checking||listing!=null;}}
    Snapshot displayed;
    readonly Snapshot[] memory=new Snapshot[2];
    readonly long[] savedTime={-1,-1};
    public void Stop(){
        if(listing!=null)listing.Cancel();
        if(checkToken!=null)checkToken.Cancel();
        if(Working && cancel==null){Tell("正在完成写入，请稍后再关闭窗口。");return;}
        if(cancel!=null)cancel.Cancel();Tell("正在安全结束当前操作，请稍候。");
    }
    DataGrid table;
    List<Entry> all=new List<Entry>(),visible=new List<Entry>();
    Options options;
    Action approved;
    bool requireDelete,requireCheck;
    readonly string[] names={"磁盘检查","WinDirStat","空间排行","操作记录","设置","更新日志"};
    readonly string[] icons={"\uE9D9","\uE9F9","\uE9D2","\uE81C","\uE713","\uE8A5"};
    Button[] nav=new Button[6];
    public View(bool checkLayout=false){
        Root=Layout();table=Find<DataGrid>("Table");
        options=checkLayout?new Options():Jobs.Settings;
        for(int i=0;i<names.Length;i++){
            int index=i;
            var panel=new StackPanel{Orientation=Orientation.Horizontal};
            panel.Children.Add(new TextBlock{Text=icons[i],FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=16,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center});
            panel.Children.Add(new TextBlock{Text=names[i],FontSize=13});
            if(i==5)panel.Children.Add(new TextBlock{Text="v"+Program.Version,FontSize=10,Margin=new Thickness(7,1,0,0),VerticalAlignment=VerticalAlignment.Center,Foreground=Color("#6A8391")});
            var b=nav[i]=new Button{Content=panel,ToolTip=names[i],Style=(Style)Root.Resources["nav"]};
            System.Windows.Automation.AutomationProperties.SetName(b,names[i]);b.Click+=(s,e)=>Navigate(index);
            Find<StackPanel>(i<4?"Nav":"FooterNav").Children.Add(b);
        }
        Txt("UpdateFolder").Text=Remote.Repo+"/releases";
        Txt("UpdateFolder").ToolTip="只从官方 GitHub Release 获取更新。";
        Txt("VersionLabel").Text="拾空  DiskTidy    v"+Program.Version;
        Combo("Hour").ItemsSource=Enumerable.Range(0,24).Select(i=>i.ToString("00")+":00").ToList();
        Combo("Period").ItemsSource=new[]{"关闭","每天","每周"};
        Combo("Week").ItemsSource="日一二三四五六".Select(c=>"周"+c).ToList();
        Combo("Period").SelectionChanged+=(s,e)=>{
            Combo("Week").IsEnabled=Combo("Period").SelectedIndex==2;
            Combo("Hour").IsEnabled=Combo("Period").SelectedIndex>0;
        };
        WireFolders();
        WireShell();
        WireFilters();
        WireReview();WireStorage();WireUsage();
        FillSettings();WireSettingsGuard();
        Combo("Drive").ItemsSource=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.Name.Substring(0,2)).ToList();
        Combo("Drive").SelectionChanged+=(s,e)=>Disk();
        Combo("Drive").SelectedIndex=0;
        Find<Grid>("Rail").SizeChanged+=(s,e)=>Disk();
        Txt("Space").TextTrimming=TextTrimming.CharacterEllipsis;
        Btn("Go").Click+=(s,e)=>Go();
        Btn("Import").Click+=(s,e)=>Import();
        Btn("Act").Click+=(s,e)=>RemoveSelected(false);
        Btn("Second").Click+=(s,e)=>Secondary();
        Btn("StopTask").Click+=(s,e)=>{if(cancel!=null)cancel.Cancel();};
        table.PreviewKeyDown+=(s,e)=>{
            if(e.Key!=System.Windows.Input.Key.Delete||approved!=null)return;
            e.Handled=true;RemoveSelected((System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Shift)!=0);
        };
        Btn("SelectShown").Click+=(s,e)=>{
            bool set=!visible.All(x=>x.Pick);foreach(var row in visible)row.Pick=set;
            table.Items.Refresh();Counts();
        };
        searchDelay=new DispatcherTimer(DispatcherPriority.Background,Root.Dispatcher){Interval=TimeSpan.FromMilliseconds(115)};
        searchDelay.Tick+=(s,e)=>{searchDelay.Stop();if(page<2)Filter();};
        Box("Search").TextChanged+=(s,e)=>{
            searchDelay.Stop();if(loading||page>1)return;
            if(all.Count<2000){Filter();return;}
            // A typed query invalidates prior consent immediately, before the debounced search.
            if(!filterPending){
                filterPending=true;
                foreach(var row in visible)row.Pick=false;
                table.Items.Refresh();Counts();
            }
            Show("Hint",Box("Search").Text.Length==0);
            searchDelay.Start();
        };
        Combo("Filter").SelectionChanged+=(s,e)=>Filter();
        RoutedEventHandler changed=(s,e)=>{if(!loading)Root.Dispatcher.BeginInvoke((Action)Counts,DispatcherPriority.DataBind);};
        table.AddHandler(ToggleButton.CheckedEvent,changed);
        table.AddHandler(ToggleButton.UncheckedEvent,changed);
        table.SelectionChanged+=(s,e)=>{if(page==1)Counts();};
        Btn("Update").Click+=(s,e)=>Updates();
        Btn("Cancel").Click+=(s,e)=>CloseSheet();
        Btn("Discard").Click+=(s,e)=>{
            if(discardChanges==null)return;
            var discard=discardChanges;CloseSheet();discard();
        };
        Btn("OK").Click+=(s,e)=>{
            if(approved==null || !CanApprove() || pickingFolder)return;
            if(scanPrompt){
                try{Box("Input").Text=DirectoryPath(Box("Input").Text);}
                catch(Exception ex){
                    FolderError(ex is IOException?ex.Message:"目录路径无效，请选择本机文件夹。");
                    Box("Input").Focus();return;
                }
            }
            var a=approved;CloseSheet();a();
        };
        Check("Acknowledge").Checked+=(s,e)=>Btn("OK").IsEnabled=CanApprove();
        Check("Acknowledge").Unchecked+=(s,e)=>Btn("OK").IsEnabled=CanApprove();
        Root.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape && approved!=null){CloseSheet();e.Handled=true;}};
        var h=Find<DataGrid>("History");
        h.Columns.Add(Column("时间","Time",174));
        h.Columns.Add(Column("操作","Action",125));
        h.Columns.Add(Column("详情","Detail",-1));
        if(!checkLayout)Navigate(InitialPage());
    }
    void Disk(){
        try{
            string drive=Combo("Drive").SelectedItem as string;if(drive==null)return;
            var d=new DriveInfo(drive+"\\");
            double fraction=1.0-d.AvailableFreeSpace/(double)d.TotalSize;
            Txt("Space").Text=Store.Size(d.AvailableFreeSpace);
            var rail=Find<Grid>("Rail");
            Find<Border>("Used").Width=Math.Max(0,rail.ActualWidth*fraction);
            Find<Border>("Used").Background=Color(fraction>=.9?"#CE7D38":"#5086B8");
            rail.ToolTip="已用 "+fraction.ToString("P0")+"  ·  总计 "+Store.Size(d.TotalSize);
        }catch{Txt("Space").Text="暂不可用";}
    }
    void FillSettings(){
        Combo("Landing").SelectedIndex=InitialPage();Combo("Density").SelectedIndex=options.Density;Combo("SearchDefault").SelectedIndex=options.SearchDefault;
        table.RowHeight=options.Density==1?49:64;
        Txt("RuleSummary").Text=(Scanner.Rules(options).Count+(options.LinkedTemps?1:0))+" 条规则已开启    ·    定期检查"+(options.Period==0?"未开启":"  "+Schedule.Description(options));
        Check("Temp").IsChecked=options.Temp;Check("Dumps").IsChecked=options.Dumps;Check("Shaders").IsChecked=options.Shaders;
        Box("Ignore").Text=IgnoreLines(options.Ignore).Replace("\n","\r\n");
        Box("ReportRoot").Text=options.ReportRoot;Check("LinkedTemps").IsChecked=options.LinkedTemps;
        Combo("Period").SelectedIndex=options.Period;Combo("Week").SelectedIndex=options.Day;Combo("Hour").SelectedIndex=options.Hour;
        Txt("PlanLabel").Text=Schedule.Description(options);Btn("Plan").ToolTip="定期检查  ·  "+Txt("PlanLabel").Text;
        Txt("Engine").Text=File.Exists(Reports.Exe)?"已找到  ·  "+Reports.Exe:"未检测到适配版本，仍可手动导入 CSV";
    }
    DataGridTextColumn Column(string title,string field,int width,string sort=null){
        return new DataGridTextColumn{Header=title,Binding=new Binding(field),SortMemberPath=sort??field,
            Width=width<0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),
            ElementStyle=(Style)Root.Resources["cell"]};
    }
    void Columns(){
        table.Columns.Clear();
        table.Columns.Add(new DataGridTemplateColumn{Width=38,CellTemplate=(DataTemplate)Root.Resources["pick"],CanUserSort=false});
        table.Columns.Add(new DataGridTemplateColumn{Header="文件与位置",SortMemberPath="Full",CellTemplate=(DataTemplate)Root.Resources["file"],Width=new DataGridLength(1.3,DataGridLengthUnitType.Star),MinWidth=150});
        table.Columns.Add(new DataGridTemplateColumn{Header="清理建议",SortMemberPath="Rank",CellTemplate=(DataTemplate)Root.Resources["advice"],Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=154});
        table.Columns.Add(Column("大小","Size",99,"Bytes"));
        table.Columns.Add(Column("修改时间","When",151,"Ticks"));
    }
    void Metric(int n,string label,string value,string note){
        Txt("Label"+n).Text=label;Txt("Value"+n).Text=value;
        Txt("Note"+n).Text=note;Txt("Note"+n).ToolTip=note;
    }
    public void Navigate(int which){Navigate(which,null,null);}
    void Navigate(int which,Stack<int> from,Stack<int> to){
        if(approved!=null || which<0 || which>=nav.Length || nav[which]==null)return;
        if(page!=which && PromptUnsaved(()=>Navigate(which,from,to)))return;
        // Commit history only after the user has chosen to leave.
        if(from!=null){from.Pop();to.Push(page);}
        else if(page>=0 && page!=which){undo.Push(page);redo.Clear();}
        if(page!=which)navigationRevision++;
        if(page>=0 && page<2 && (displayed!=null||filterPending))RememberFilters();
        ++loadGeneration;
        page=which;NavState();RefreshUnsaved();
        for(int i=0;i<nav.Length;i++)if(nav[i]!=null){
            nav[i].Background=Color(i==which?"#D7ECE6":"Transparent");nav[i].Foreground=Color(i==which?"#006B58":"#4E6371");
        }
        Tell("");Txt("Heading").Text=names[page];Txt("Subtitle").ToolTip=null;Show("Subtitle",page<=3);
        Show("Files",page<2);Show("Activity",page==3);Show("Preferences",page==4);
        Show("Import",page==1||page==2);Show("Releases",page==5);Show("Go",true);
        Show("UsagePage",page==2);Show("SwapReport",page==1||page==2);
        Btn("SwapReport").Content=page==1?"空间排行":"文件清单";
        Btn("Go").Content=new[]{"立即检查","扫描目录","扫描目录","刷新记录","保存设置","检查更新"}[page];
        if(page==2){LoadFiles(1);return;}
        if(page==4){
            SetTab(tab);return;
        }
        if(page==5){
            Txt("Subtitle").Text="GitHub 正式版与版本记录";
            RefreshCheck();return;
        }
        if(page==3){
            Txt("Subtitle").Text="最近 200 条检查与文件操作";
            var entries=Store.Read<List<Record>>(Store.FileOf("history.json"));
            Find<DataGrid>("History").ItemsSource=entries;
            if(entries.Count==0)Tell("还没有操作记录。");return;
        }
        LoadFiles(which);
    }
    long SnapshotTime(int id){
        string file=Store.FileOf(id==0?"last.json":"report.json");
        return File.Exists(file)?File.GetLastWriteTimeUtc(file).Ticks:0;
    }
    void Invalidate(){
        ++loadGeneration;savedTime[0]=savedTime[1]=-1;
        memory[0]=memory[1]=null;
    }
    async void LoadFiles(int id){
        int generation=++loadGeneration,originPage=page;
        bool chart=originPage==2;
        try{
            long stamp=SnapshotTime(id);
            Snapshot data=memory[id];
            if(data==null||savedTime[id]!=stamp){
                string path=Store.FileOf(id==0?"last.json":"report.json");
                string[] ignore=options.Exclusions().ToArray();
                Func<Snapshot> read=()=>{
                    var value=Store.Read<Snapshot>(path);
                    if(value.Items==null)throw new IOException("无法读取清单，请重新检查。");
                    foreach(var entry in value.Items)Advice.Classify(entry,ignore);
                    return value;
                };
                if(stamp!=0 && new FileInfo(path).Length>65536){
                    if(chart)BindUsage(null,true);else BindFiles(id,new Snapshot(),true);
                    data=await Task.Run(read);
                    if(generation!=loadGeneration||originPage!=page)return;
                    if(stamp!=SnapshotTime(id)){LoadFiles(id);return;}
                    if(!chart)RememberFilters();
                }else data=read();
                memory[id]=data;savedTime[id]=stamp;
                RestoreReviews(data.Items);
            }
            if(chart)BindUsage(data);else BindFiles(id,data,false);
        }catch(Exception ex){
            if(generation!=loadGeneration)return;
            if(chart){BindUsage(null,false,ex.GetBaseException().Message);return;}
            BindFiles(id,new Snapshot(),true);Txt("EmptyTitle").Text="清单读取失败";Txt("EmptyTip").Text="请重新检查或扫描目录。";
            Tell(ex.GetBaseException().Message,true);
        }
    }
    void BindFiles(int id,Snapshot data,bool placeholder){
        loading=true;
        try{
            displayed=placeholder?null:data;all=data.Items;
            bool empty=String.IsNullOrEmpty(data.Time);
            string origin=id==0?"检查全部日期":empty?"选择本机目录，或导入 WinDirStat 扫描树 CSV":data.Origin;
            Txt("Subtitle").Text=origin+(empty?"":"    ·    "+data.Time);
            Txt("Subtitle").ToolTip=Txt("Subtitle").Text;
            Metric(2,id==0?"已检查":"报告文件数",empty?"—":data.Seen.ToString("N0"),
                data.Skipped>0?"跳过 "+data.Skipped.ToString("N0")+" 项":id==1?"按逻辑大小统计":(Scanner.Rules(options).Count+(options.LinkedTemps?1:0))+" 条规则");
            string drive=id==0?Path.GetPathRoot(Environment.SystemDirectory).Substring(0,2):Advice.Live(data)?data.Origin.Substring(0,2).ToUpperInvariant():"";
            if(Combo("Drive").Items.Contains(drive))Combo("Drive").SelectedItem=drive;
            Btn("Second").Content=id==0?"加入忽略":"复制路径";
            Show("Act",id==0||empty||Advice.Live(data));
            if(!empty && !data.AllDates)Tell("旧版报告的时间或文件范围有限。请重新检查或扫描。",true);
            else if(!String.IsNullOrEmpty(data.Warning))Tell(data.Warning,true);
            else if(id==1&&!empty&&!Advice.Live(data))Tell("导入的报告只供查看和复核。需要清理时，请先扫描本机目录。");
            Combo("Filter").ItemsSource=new[]{id==1?"所有扩展名":"全部类别"}.Concat(all.Select(x=>x.Kind).Distinct().OrderBy(x=>x)).ToList();
            RestoreFilters();table.ItemsSource=null;Columns();Disk();
        }finally{loading=false;}
        Filter();
        if(placeholder){Txt("EmptyTitle").Text="正在读取上次的清单";Txt("EmptyTip").Text="可以继续浏览其他页面";}
    }
    void Counts(){
        if(page>1||loading)return;
        if(filterPending){
            foreach(string button in new[]{"Act","Second","SelectShown","AIReview"})Btn(button).IsEnabled=false;
            Txt("Count").Text="正在筛选…";return;
        }
        var selected=visible.Where(e=>e.Pick).ToList();
        Btn("Act").IsEnabled=selected.Count>0 && (page==0||Advice.Live(displayed));
        Btn("Second").IsEnabled=selected.Count>0 || (page==1&&table.SelectedItem!=null);
        Btn("AIReview").IsEnabled=visible.Count>0;
        Btn("SelectShown").IsEnabled=visible.Count>0;
        Btn("SelectShown").Content=selected.Count>0&&selected.Count==visible.Count?"取消全选":"全选结果";
        string desc=selected.Count==0?"共 "+visible.Count.ToString("N0")+" 项":"已选 "+selected.Count.ToString("N0")+" 项   ·   "+Store.Size(selected.Sum(x=>x.Bytes));
        Txt("Count").Text=desc;Txt("Count").ToolTip=desc;
    }
    bool CanApprove(){
        if(scanPrompt)return !String.IsNullOrWhiteSpace(Box("Input").Text);
        return (!requireCheck || Check("Acknowledge").IsChecked==true) && (!requireDelete || Box("Input").Text=="删除");
    }
    void CloseSheet(){
        Show("Shade",false);Show("InputRow",false);Show("BrowseScan",false);FolderError("");
        Show("Disposition",false);Show("ReviewOptions",false);
        approved=null;scanPrompt=false;conflictShown=false;
        discardChanges=null;Show("Discard",false);
        Check("Acknowledge").IsChecked=false;requireDelete=false;requireCheck=false;
        Root.Children[0].IsEnabled=true;Root.Children[1].IsEnabled=true;
    }
    void Ask(string title,string text,string action,Action yes,IEnumerable<string> items=null,string field=null,bool danger=false,string checkLabel=null){
        if(approved!=null)return;
        SheetStyle("拾空   /   确认","\uE946",danger);
        Show("OK",true);Btn("Cancel").Content="取消";
        approved=yes;requireDelete=danger;requireCheck=checkLabel!=null;scanPrompt=field!=null && !danger;
        Show("Acknowledge",requireCheck);Check("Acknowledge").Content=checkLabel;Check("Acknowledge").IsChecked=false;
        Txt("ConfirmTitle").Text=title;Txt("ConfirmText").Text=text;
        Btn("OK").Content=action;Btn("OK").Background=Color(danger?"#AD3930":"#007968");
        Show("Review",items!=null);Find<ListBox>("Review").ItemsSource=items;
        Show("InputRow",scanPrompt||danger);Show("BrowseScan",scanPrompt);FolderError("");
        Box("Input").Text=field??"";
        System.Windows.Automation.AutomationProperties.SetName(Box("Input"),scanPrompt?"扫描路径":"输入删除以确认");
        Btn("OK").IsEnabled=CanApprove();
        Root.Children[0].IsEnabled=false;Root.Children[1].IsEnabled=false;Show("Shade",true);
        if(field!=null)Box("Input").Focus();else Btn("Cancel").Focus();
    }
    void SheetStyle(string label,string icon,bool danger=false){
        Txt("SheetLabel").Text=label;Txt("SheetIcon").Text=icon;
        bool notice=label=="后台任务";
        Show("SheetLabel",!notice&&label!="拾空   /   确认"&&label!="检查规则");
        Find<Border>("Sheet").Width=notice?425:label=="WinDirStat"?515:label.StartsWith("AI ")?550:526;
        Txt("SheetIcon").Foreground=Color(danger?"#AA3C2E":"#007968");
        Find<Border>("Badge").Background=Color(danger?"#FCEBE7":"#E0F4EF");
        if(danger)Btn("OK").Background=Color("#B23F33");
    }
    bool Blocked(string action,bool waitForUpdate=false){
        if(approved!=null)return true;
        if(!Working && !(waitForUpdate&&checking))return false;
        string name=taskName??"检查更新";
        string title=name=="分析目录"?"目前正在分析目录":"正在"+name;
        bool canStop=cancel!=null;
        Ask(title,"请稍后再"+action+"。你仍可以浏览文件和设置。",
            "继续浏览",()=>{},null);
        SheetStyle("后台任务","\uE9D9");
        conflictShown=true;Btn("Cancel").Content="继续浏览";Show("OK",canStop);
        if(canStop){
            var request=cancel;
            Btn("OK").Content=name=="分析目录"?"停止分析":"停止当前任务";Btn("OK").Background=Color("#315964");
            approved=()=>{if(request==cancel)request.Cancel();};
        }
        return true;
    }
    async void Work(string name,Func<CancellationToken,Action<string>,string> job,bool cancellable=true,Action completed=null){
        if(Blocked(name))return;
        taskName=name;cancel=cancellable?new CancellationTokenSource():null;
        if(name=="迁移数据"){Find<Border>("StorageEditor").IsEnabled=false;RefreshUnsaved();}
        var token=cancel==null?CancellationToken.None:cancel.Token;
        Tell("");Show("TaskBar",true);Show("StopTask",cancellable);
        Txt("TaskTitle").Text="正在"+name;Txt("TaskText").Text="可继续浏览其他页面";
        string msg="",progress=null;bool failed=false,stopped=false;
        var ticker=new DispatcherTimer(DispatcherPriority.Background,Root.Dispatcher){Interval=TimeSpan.FromMilliseconds(140)};
        ticker.Tick+=(s,e)=>{
            var value=Interlocked.Exchange(ref progress,null);
            if(token.IsCancellationRequested)value="正在安全停止…";
            if(value!=null){Txt("TaskText").Text=value;Txt("TaskText").ToolTip=value;}
        };ticker.Start();
        try{msg=await Task.Run(()=>job(token,value=>Interlocked.Exchange(ref progress,value)));}
        catch(OperationCanceledException){msg=name+"已停止。";stopped=true;}
        catch(Exception e){msg=e.GetBaseException().Message;failed=true;Store.Note("操作未完成",msg);}
        finally{
            if(conflictShown)CloseSheet();
            ticker.Stop();if(cancel!=null)cancel.Dispose();cancel=null;taskName=null;Show("TaskBar",false);
            if(name=="迁移数据"){Find<Border>("StorageEditor").IsEnabled=true;RefreshUnsaved();}
        }
        if(!String.IsNullOrEmpty(msg))Tell(msg,failed);
        if(!failed && !stopped && completed!=null)completed();
    }
    void RefreshReport(){
        memory[1]=null;savedTime[1]=-1;
        if(page==1||page==2){if(page==1&&displayed!=null)RememberFilters();LoadFiles(1);}
        else if(page==3)Find<DataGrid>("History").ItemsSource=Store.Read<List<Record>>(Store.FileOf("history.json"));
    }
    void ReloadResults(){
        if(page<2&&displayed!=null)RememberFilters();
        Invalidate();
        if(page<=2)LoadFiles(page==2?1:page);
        else if(page==3)Find<DataGrid>("History").ItemsSource=Store.Read<List<Record>>(Store.FileOf("history.json"));
    }
    void Go(){
        if(page==0){
            Work("检查磁盘",(token,send)=>{
                var data=Jobs.Run(false,token,send);
                return data.Warning!=""?data.Warning:"检查完成，共 "+data.Seen.ToString("N0")+" 个文件，找到 "+data.Matched.ToString("N0")+" 项候选。";
            },true,ReloadResults);
        }else if(page==1||page==2){
            if(Blocked("扫描新目录"))return;
            Ask("扫描目录","选择文件夹或输入本机路径。只用于本次分析，不会更改定期检查设置。","开始分析",()=>{
                string path=Box("Input").Text.Trim().Trim('"');
                Work("分析目录",(token,send)=>{Jobs.Analyze(path,false,token,send);return "目录分析完成，已生成本机清理建议。";},true,RefreshReport);
            },null,page==2&&Advice.Live(ranked)?ranked.Origin:options.ReportRoot??"");
            SheetStyle("WinDirStat","\uE8B7");
        }else if(page==5)Updates();
        else if(page==4)TrySave();
        else Navigate(page);
    }
    void Import(){
        if(Blocked("导入报告"))return;
        var dialog=new OpenFileDialog{Title="导入 WinDirStat 扫描树",Filter="WinDirStat CSV|*.csv",CheckFileExists=true,Multiselect=false};
        if(Directory.Exists(Reports.Existing))dialog.InitialDirectory=Reports.Existing;
        if(dialog.ShowDialog(Window.GetWindow(Root))!=true)return;
        string path=dialog.FileName;
        Work("导入报告",(token,send)=>{Jobs.Analyze(path,true,token,send);return "导入完成，报告仅供查看和复核。";},true,RefreshReport);
    }
    async void Updates(){
        if(approved!=null||checking)return;
        if(taskName=="迁移数据"||taskName=="安装更新"){Blocked("检查更新");return;}
        checking=true;checkToken=new CancellationTokenSource();
        var token=checkToken.Token;ReleaseInfo found=null;
        Tell("正在查询 GitHub 最新正式版…");
        try{
            found=await Task.Run(()=>Remote.Check(token));
            token.ThrowIfCancellationRequested();
            string summary=Remote.Summary(found);Remote.Record(summary);
            Tell(page==5?"":"GitHub  ·  "+summary);
        }catch(OperationCanceledException){Tell("已停止检查更新。");return;}
        catch(Exception error){
            Remote.Record("检查失败，"+error.Message);Tell("检查失败，"+error.Message,true);return;
        }finally{checking=false;checkToken.Dispose();checkToken=null;if(!Working&&conflictShown)CloseSheet();RefreshCheck();}
        if(found==null||!found.Newer||approved!=null||!(page==5||page==4&&tab==5))return;
        if(Working){Tell("发现新版 v"+found.version+"。请在当前任务结束后再检查并安装。");return;}
        Ask("安装 v"+found.version,"从 GitHub 下载 "+Store.Size(found.bytes)+" 增量包。安装前核对签名和完整性，保留配置和报告。","下载并安装",()=>{
            Work("安装更新",(token2,send)=>Remote.Install(found,send),false);
        });
        SheetStyle("GitHub   /   增量更新","\uE896");
    }
}
}
