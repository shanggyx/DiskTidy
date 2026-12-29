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
            if(args[0]=="--health"){new Application();DesktopShell.Create(new View());return 0;}
#if QA
            if(args[0]=="--render")return UiTests.Test();
            if(args[0]=="--qa-feed")return UiTests.Feed();
            if(args[0]=="--qa-apply")return UiTests.ApplyLive();
            if(args[0]=="--qa-window" && args.Length==2)return UiTests.Probe(args[1]);
#endif
            if(args[0]=="--check-updates"){
                Store.Init();
                try{var info=Remote.Check(CancellationToken.None);Remote.Record(Remote.Summary(info));return 0;}
                catch(Exception ex){Remote.Record("检查失败，"+ex.Message);return 5;}
            }
            if(args[0]!="--scan")return 2;
            try{
                Store.Init();
                Snapshot r=Jobs.Run(true,CancellationToken.None,s=>{});
                return String.IsNullOrEmpty(r.Warning)?0:4;
            }catch(Exception e){Store.Note("检查未完成",e.Message);throw;}
        }
        Store.Init();
        var app=new Application();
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
        Txt("Status").Text=message;Txt("Status").ToolTip=message;
        Txt("Status").Foreground=Color(warning?"#A13F23":"#536C7F");
    }
    int page=-1;
    bool loading;
    CancellationTokenSource cancel;
    public bool Busy {get;private set;}
    Snapshot displayed;
    public void Stop(){if(cancel!=null)cancel.Cancel(); Tell("正在安全结束当前操作，请稍候。");}
    DataGrid table;
    List<Entry> all=new List<Entry>(),visible=new List<Entry>();
    Options options;
    Action approved;
    bool requireDelete,requireCheck;
    readonly string[] names={"磁盘检查","WinDirStat","拾空回收站","操作记录","设置","更新日志"};
    readonly string[] icons={"\uE9D9","\uE9F9","\uE74D","\uE81C","\uE713","\uE8A5"};
    Button[] nav=new Button[6];
    public View(){
        Root=Layout();table=Find<DataGrid>("Table");
        options=Jobs.Settings;
        for(int i=0;i<names.Length;i++){
            int index=i;
            var panel=new StackPanel{Orientation=Orientation.Horizontal};
            panel.Children.Add(new TextBlock{Text=icons[i],FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=16,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center});
            panel.Children.Add(new TextBlock{Text=names[i],FontSize=14});
            if(i==5)panel.Children.Add(new TextBlock{Text="v"+Program.Version,FontSize=11,Margin=new Thickness(9,1,0,0),VerticalAlignment=VerticalAlignment.Center,Foreground=Color("#98C7CE")});
            var b=nav[i]=new Button{Content=panel,Style=(Style)Root.Resources["nav"]};b.Click+=(s,e)=>Navigate(index);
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
        FillSettings();
        Combo("Drive").ItemsSource=DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.Name.Substring(0,2)).ToList();
        Combo("Drive").SelectionChanged+=(s,e)=>Disk();
        Combo("Drive").SelectedIndex=0;
        Find<Grid>("Rail").SizeChanged+=(s,e)=>Disk();
        Txt("Space").TextTrimming=TextTrimming.CharacterEllipsis;
        Btn("Go").Click+=(s,e)=>Go();
        Btn("Import").Click+=(s,e)=>Import();
        Btn("Act").Click+=(s,e)=>Act(false);
        Btn("Second").Click+=(s,e)=>Act(true);
        Btn("SelectShown").Click+=(s,e)=>{
            bool set=!visible.All(x=>x.Pick);foreach(var row in visible)row.Pick=set;
            table.Items.Refresh();Counts();
        };
        Box("Search").TextChanged+=(s,e)=>Filter();
        Combo("Filter").SelectionChanged+=(s,e)=>Filter();
        RoutedEventHandler changed=(s,e)=>{if(!loading)Root.Dispatcher.BeginInvoke((Action)Counts,DispatcherPriority.DataBind);};
        table.AddHandler(ToggleButton.CheckedEvent,changed);
        table.AddHandler(ToggleButton.UncheckedEvent,changed);
        table.SelectionChanged+=(s,e)=>{if(page==1)Counts();};
        Btn("Update").Click+=(s,e)=>Updates();
        Btn("Cancel").Click+=(s,e)=>CloseSheet();
        Btn("OK").Click+=(s,e)=>{
            if(approved==null || !CanApprove() || Busy || pickingFolder)return;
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
        Navigate(options.Landing>=0 && options.Landing<4?options.Landing:0);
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
        Combo("Landing").SelectedIndex=options.Landing;Combo("Density").SelectedIndex=options.Density;Combo("SearchDefault").SelectedIndex=options.SearchDefault;
        table.RowHeight=options.Density==1?43:56;
        Txt("RuleSummary").Text=(Scanner.Rules(options).Count+(options.LinkedTemps?1:0))+" 条规则已开启    ·    定期检查"+(options.Period==0?"未开启":"  "+Schedule.Description(options));
        Check("Temp").IsChecked=options.Temp;Check("Dumps").IsChecked=options.Dumps;Check("Shaders").IsChecked=options.Shaders;
        Box("Ignore").Text=(options.Ignore??"").Replace("\n","\r\n");
        Box("ReportRoot").Text=options.ReportRoot;Check("LinkedTemps").IsChecked=options.LinkedTemps;
        Combo("Period").SelectedIndex=options.Period;Combo("Week").SelectedIndex=options.Day;Combo("Hour").SelectedIndex=options.Hour;
        Txt("PlanLabel").Text=Schedule.Description(options);
        Txt("Engine").Text=File.Exists(Reports.Exe)?"已找到  ·  "+Reports.Exe:"未检测到适配版本，仍可手动导入 CSV";
    }
    void Save(){
        var o=new Options{Landing=Combo("Landing").SelectedIndex,Density=Combo("Density").SelectedIndex,SearchDefault=Combo("SearchDefault").SelectedIndex,
            Ignore=Box("Ignore").Text,ReportRoot=Box("ReportRoot").Text.Trim().Trim('"'),
            LinkedTemps=Check("LinkedTemps").IsChecked==true,Temp=Check("Temp").IsChecked==true,Dumps=Check("Dumps").IsChecked==true,Shaders=Check("Shaders").IsChecked==true,
            Period=Combo("Period").SelectedIndex,Hour=Combo("Hour").SelectedIndex,Day=Combo("Week").SelectedIndex};
        Jobs.Save(options,o); options=o;FillSettings();
        Txt("NextTime").Text=Schedule.State();
        Tell("已保存设置。下次检查会使用新规则。");
    }
    DataGridTextColumn Column(string title,string field,int width,string sort=null){
        return new DataGridTextColumn{Header=title,Binding=new Binding(field),SortMemberPath=sort??field,
            Width=width<0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),
            ElementStyle=(Style)Root.Resources["cell"]};
    }
    void Columns(){
        table.Columns.Clear();
        if(page!=1)table.Columns.Add(new DataGridTemplateColumn{Width=42,CellTemplate=(DataTemplate)Root.Resources["pick"],CanUserSort=false});
        table.Columns.Add(new DataGridTemplateColumn{Header=page==2?"文件与原位置":"文件与位置",SortMemberPath="Full",CellTemplate=(DataTemplate)Root.Resources["file"],Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=180});
        table.Columns.Add(Column(page==1?"扩展名":"类别","Kind",111));
        table.Columns.Add(Column("大小","Size",104,"Bytes"));
        table.Columns.Add(page==2?Column("移入时间","Stamp",157):Column("修改时间","When",153,"Ticks"));
    }
    void Metric(int n,string label,string value,string note){
        Txt("Label"+n).Text=label;Txt("Value"+n).Text=value;
        Txt("Note"+n).Text=note;Txt("Note"+n).ToolTip=note;
    }
    public void Navigate(int which){
        if(Busy || approved!=null)return;
        loading=true;
        try{
            if(!traveling && page>=0 && page!=which){undo.Push(page);redo.Clear();}
            page=which;NavState();
            for(int i=0;i<nav.Length;i++){
                nav[i].Background=Color(i==which?"#245165":"Transparent");nav[i].Foreground=Color(i==which?"#A1F2DA":"#C5D3DF");
            }
            Txt("Heading").Text=names[page];
            Show("Files",page<3);Show("Activity",page==3);Show("Preferences",page==4);
            Show("Import",page==1);Show("Releases",page==5);Show("Go",true);Show("BinHelp",page==2);
            Btn("Go").Content=new[]{"立即检查","扫描目录","刷新","刷新记录","保存设置","检查更新"}[page];
            Tell("数据保存在本机 F 盘。");
            if(page==4){
                Txt("NextTime").Text=Schedule.State();SetTab(tab);return;
            }
            if(page==5){
                Txt("Subtitle").Text="查看版本变化与 GitHub 更新";
                RefreshCheck();Find<ScrollViewer>("Releases").ScrollToTop();
                Tell("点击「检查更新」查询 GitHub 正式版，安装前会再次向你确认。");return;
            }
            if(page==3){
                Txt("Subtitle").Text="最近 200 条磁盘检查与文件操作记录";
                var entries=Store.Read<List<Record>>(Store.FileOf("history.json"));
                Find<DataGrid>("History").ItemsSource=entries;
                Tell(entries.Count==0?"暂时没有操作记录。":"共 "+entries.Count+" 条记录，悬停可查看完整内容。");return;
            }
            var data=page==0?Jobs.Last:page==1?Jobs.Report:new Snapshot();
            displayed=data;
            int damaged=0;
            all=page==2?Quarantine.List(out damaged):data.Items;
            if(page==0 && Combo("Drive").Items.Contains("C:"))Combo("Drive").SelectedItem="C:";
            string stamp=String.IsNullOrEmpty(data.Time)?"尚未检查":"上次检查  "+data.Time;
            if(page==0){
                Txt("Subtitle").Text=stamp+"    ·    按规则检查全部日期";
                Metric(2,"已检查文件",data.Time==""?"—":data.Seen.ToString("N0"),"跳过 "+data.Skipped.ToString("N0")+" 项  ·  "+(Scanner.Rules(options).Count+(options.LinkedTemps?1:0))+" 条规则");
                Tell(data.Warning!=""?data.Warning:"移入拾空回收站后，文件会保存在 F 盘，可以还原。永久删除需再次确认。",data.Warning!="");
            }else if(page==1){
                Txt("Subtitle").Text=data.Time==""?"扫描本地目录，或导入 WinDirStat 扫描树 CSV":data.Origin+"   ·   "+data.Time;
                Metric(2,"报告文件数",data.Time==""?"—":data.Seen.ToString("N0"),"按逻辑大小统计  ·  跳过 "+data.Skipped+" 行");
                Tell("只读快照，按逻辑大小排序。可在「设置 → WinDirStat」中指定临时目录，联动复核。");
            }else{
                Txt("Subtitle").Text="独立于 Windows 回收站，不会自动清空";
                Metric(2,"存储位置","F 盘","不会自动过期或清空");
                if(Combo("Drive").Items.Contains("F:"))Combo("Drive").SelectedItem="F:";
                Tell(damaged>0?damaged+" 条异常记录已跳过，请检查 Vault 目录。":"从 F 盘移入的文件仍占用 F 盘空间。永久删除后才会释放这部分空间。",damaged>0);
            }
            Txt("Subtitle").ToolTip=Txt("Subtitle").Text;
            Show("SelectShown",page!=1);Show("Second",page!=1);
            Btn("Act").Content=new[]{"移入拾空回收站","复制完整路径","还原文件"}[page];
            Btn("Second").Content=page==0?"加入忽略":"永久删除";
            Btn("Second").Foreground=Color(page==2?"#AA3F35":"#244056");
            Combo("Filter").ItemsSource=new[]{page==1?"所有扩展名":"全部类别"}.Concat(all.Select(x=>x.Kind).Distinct().OrderBy(x=>x)).ToList();
            ResetFilters();
            table.ItemsSource=null;Columns();Disk();
            if(page!=2 && !String.IsNullOrEmpty(data.Time) && !data.AllDates){Txt("Subtitle").Text="旧版快照  ·  "+data.Time;Tell(page==0?"旧报告有时间限制。请点击「立即检查」刷新全部时间的文件。":"旧报告只含部分大文件。请重新扫描目录或导入报告。",true);}
        }finally{loading=false;}
        Filter();
    }
    void Counts(){
        if(page>2||loading)return;
        var selected=visible.Where(e=>e.Pick).ToList();
        bool can=page==1?table.SelectedItem!=null:selected.Count>0;
        Btn("Act").IsEnabled=Btn("Second").IsEnabled=can;
        Btn("SelectShown").IsEnabled=visible.Count>0;
        Btn("SelectShown").Content=selected.Count>0&&selected.Count==visible.Count?"取消全选":"全选当前结果";
        Txt("Count").Text=page==1?"当前 "+visible.Count.ToString("N0")+" 个文件  ·  只读":"已选 "+selected.Count.ToString("N0")+" / "+visible.Count.ToString("N0")+" 个    ·    "+Store.Size(selected.Sum(x=>x.Bytes));
    }
    bool CanApprove(){
        if(scanPrompt)return !String.IsNullOrWhiteSpace(Box("Input").Text);
        return (!requireCheck || Check("Acknowledge").IsChecked==true) && (!requireDelete || Box("Input").Text=="删除");
    }
    void CloseSheet(){
        Show("Shade",false);Show("InputRow",false);Show("BrowseScan",false);FolderError("");
        approved=null;scanPrompt=false;
        Check("Acknowledge").IsChecked=false;requireDelete=false;requireCheck=false;
        Root.Children[0].IsEnabled=true;Root.Children[1].IsEnabled=true;
    }
    void Ask(string title,string text,string action,Action yes,IEnumerable<string> items=null,string field=null,bool danger=false,string checkLabel=null){
        if(approved!=null || Busy)return;
        approved=yes;requireDelete=danger;requireCheck=checkLabel!=null;scanPrompt=field!=null && !danger;
        Show("Acknowledge",requireCheck);Check("Acknowledge").Content=checkLabel;Check("Acknowledge").IsChecked=false;
        Txt("ConfirmTitle").Text=title;Txt("ConfirmText").Text=text;
        Btn("OK").Content=action;Btn("OK").Background=Color(danger?"#AD3930":requireCheck?"#A04B18":"#007968");
        Show("Review",items!=null);Find<ListBox>("Review").ItemsSource=items;
        Show("InputRow",scanPrompt||danger);Show("BrowseScan",scanPrompt);FolderError("");
        Box("Input").Text=field??"";
        System.Windows.Automation.AutomationProperties.SetName(Box("Input"),scanPrompt?"扫描路径":"输入删除以确认");
        Btn("OK").IsEnabled=CanApprove();
        Root.Children[0].IsEnabled=false;Root.Children[1].IsEnabled=false;Show("Shade",true);
        if(field!=null)Box("Input").Focus();else Btn("Cancel").Focus();
    }
    async void Work(Func<CancellationToken,Action<string>,string> job,bool cancellable=true,Action completed=null){
        if(Busy)return;
        Show("Go",true);Busy=true;NavState();cancel=cancellable?new CancellationTokenSource():null;
        var token=cancel==null?CancellationToken.None:cancel.Token;
        Show("Progress",true);Btn("Go").Content=cancellable?"停止检查":"处理中";Btn("Go").IsEnabled=cancellable;
        Find<Grid>("Body").IsEnabled=false;Find<StackPanel>("Nav").IsEnabled=false;Btn("Import").IsEnabled=false;
        string msg="";bool failed=false;
        Tell("正在处理…");
        try{
            msg=await Task.Run(()=>job(token,s=>Root.Dispatcher.BeginInvoke((Action)(()=>{if(Busy)Tell(s);}))));
        }catch(OperationCanceledException){msg="检查已停止。";}
        catch(Exception e){msg=e.GetBaseException().Message;failed=true;Store.Note("操作未完成",msg);}
        finally{
            if(cancel!=null)cancel.Dispose();cancel=null;Busy=false;Show("Progress",false);
            Btn("Go").IsEnabled=Btn("Import").IsEnabled=Find<Grid>("Body").IsEnabled=Find<StackPanel>("Nav").IsEnabled=true;
            Navigate(page);if(!String.IsNullOrEmpty(msg))Tell(msg,failed);
        }
        if(!failed && !token.IsCancellationRequested && completed!=null)completed();
    }
    void Go(){
        if(Busy){Stop();return;}
        if(page==0){
            Work((token,send)=>{
                var data=Jobs.Run(false,token,send);
                return data.Warning!=""?"":"已检查 "+data.Seen.ToString("N0")+" 个文件，找到 "+data.Matched.ToString("N0")+" 个候选。未移动任何文件。";
            });
        }else if(page==1){
            Ask("扫描目录","选择文件夹或直接输入本机路径。仅用于本次分析，不会更改定期检查设置。","开始分析",()=>{
                string path=Box("Input").Text.Trim().Trim('"');
                Work((token,send)=>{Jobs.Analyze(path,false,token,send);return "";});
            },null,options.ReportRoot??"");
        }else if(page==5){Updates();}else if(page==4){try{Save();}catch(Exception ex){Tell("未保存。"+ex.GetBaseException().Message,true);}}else Navigate(page);
    }
    void Import(){
        var dialog=new OpenFileDialog{Title="导入 WinDirStat 扫描树",Filter="WinDirStat CSV|*.csv",CheckFileExists=true,Multiselect=false};
        if(Directory.Exists(Reports.Existing))dialog.InitialDirectory=Reports.Existing;
        if(dialog.ShowDialog(Window.GetWindow(Root))!=true)return;
        string path=dialog.FileName;
        Work((token,send)=>{Jobs.Analyze(path,true,token,send);return "";});
    }
    void Updates(){
        if(Busy||approved!=null)return;
        ReleaseInfo found=null;
        Work((token,send)=>{
            send("正在查询 GitHub 最新正式版…");
            try{
                found=Remote.Check(token);
                token.ThrowIfCancellationRequested();
                string summary=Remote.Summary(found);Remote.Record(summary);
                return "GitHub  ·  "+summary;
            }catch(OperationCanceledException){throw;}
            catch(Exception error){
                Remote.Record("检查失败，"+error.Message);throw;
            }
        },true,()=>{
            if(found==null || !found.Newer)return;
            Ask("安装 v"+found.version,"从 GitHub 下载 "+Store.Size(found.bytes)+" 增量包。安装前核对签名和完整性，保留配置、记录和回收站文件。","下载并安装",()=>{
                Work((token,send)=>Remote.Install(found,send),false);
            });
        });
    }
    void Act(bool second){
        if(approved!=null || Busy)return;
        if(page==1){
            var entry=table.SelectedItem as Entry;
            if(entry!=null){Clipboard.SetText(entry.Full);Tell("已复制所选文件的完整路径。");}
            return;
        }
        var chosen=visible.Where(x=>x.Pick).ToList();
        if(chosen.Count==0)return;
        bool ignore=page==0&&second, move=page==0&&!second, purge=page==2&&second;
        string action=ignore?"加入忽略":move?"移入拾空回收站":purge?"永久删除":"还原文件";
        string summary="共 "+chosen.Count+" 个文件，"+Store.Size(chosen.Sum(x=>x.Bytes))+"。\n";
        var lines=chosen.Select(x=>x.Full+"   ·   "+x.Size+"   ·   "+(purge?"移入于 "+x.Stamp:"修改于 "+x.When)).ToArray();
        Action execute=()=>{
            Work((token,send)=>{
                using(Jobs.Lock()){
                    var done=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var errors=new List<string>();
                    var current=Jobs.Settings;
                    var last=Jobs.Last;
                    if(ignore){
                        current.Ignore=String.Join("\n",current.Exclusions().Concat(chosen.Select(e=>e.Full)).Distinct(StringComparer.OrdinalIgnoreCase));
                        Store.Write(Store.FileOf("options.json"),current);
                        foreach(var e in chosen)done.Add(e.Full);
                    }else{
                        if(move)Store.Space(chosen.Sum(e=>e.Bytes));
                        int n=0;
                        foreach(var e in chosen){
                            if((n++%20)==0)send(action+"  ·  "+n+" / "+chosen.Count);
                            try{
                                if(move)Quarantine.Move(e,current);else Quarantine.Finish(e,!purge);
                                done.Add(move?e.Full:e.Id);
                            }catch(Exception ex){
                                errors.Add(e.Name+"  "+ex.GetBaseException().Message);
                            }
                        }
                    }
                    if(move||ignore){
                        var removed=last.Items.Where(e=>done.Contains(e.Full)).ToList();
                        last.Matched-=removed.Count;last.Total-=removed.Sum(e=>e.Bytes);
                        last.Items.RemoveAll(e=>done.Contains(e.Full));
                        Store.Write(Store.FileOf("last.json"),last);
                    }
                    if(ignore)Root.Dispatcher.Invoke((Action)(()=>{options=current;Box("Ignore").Text=current.Ignore.Replace("\n","\r\n");}));
                    string msg=action+"完成  ·  成功 "+done.Count+" 个，跳过 "+errors.Count+" 个。";
                    if(errors.Count>0)msg+=" "+errors[0];
                    Store.Note(action,msg);
                    return msg;
                }
            },false);
        };
        if(!move && !purge){
            Ask(action,summary+(ignore?"将忽略以下路径，不改动磁盘文件。":"还原到以下原位置，跳过同名冲突和缺失目录。"),action,execute,lines);
            return;
        }
        string risk=purge?"这些文件将从拾空回收站永久删除，不会进入 Windows 回收站。":"以下文件会从原位置移走，依赖它们的程序可能受影响。";
        Ask("1 / 2    核对"+(purge?"删除":"移入")+"清单",summary+risk,"已核对，下一步",()=>{
            string message=purge?"此操作无法撤销。请勾选确认并输入「删除」。":"文件将保存在 F 盘的拾空回收站，可以还原到原位置。原文件就在 F 盘时，移入后暂不释放空间。";
            Ask("2 / 2    "+(purge?"确认永久删除":"确认移入拾空回收站"),summary+message,
                purge?"永久删除 "+chosen.Count+" 个文件":"确认移入 "+chosen.Count+" 个文件",execute,lines,null,purge,
                purge?"我已核对清单，了解永久删除后无法还原":"我已核对清单，允许从原位置移走这些文件");
        },lines);
    }
}
}
