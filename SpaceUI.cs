using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskTidy {
public sealed class RankingRow {
    public string Number {get;set;}
    public string Full {get;set;}
    public string Name {get;set;}
    public string Parent {get;set;}
    public string Size {get;set;}
    public string Share {get;set;}
    public string Detail {get;set;}
    public Brush Accent {get;set;}
    public GridLength Fill {get;set;}
    public GridLength Rest {get;set;}
    public string Accessible {get{return Number+"  "+Name+"  "+Size+"  "+Share;}}
}
public partial class View {
    static readonly int[] limits={5,10,20,50,SpaceIndex.Limit};
    bool folders,logicalSize,settingUsage;
    Snapshot ranked;
    void WireUsage(){
        var list=Find<ListBox>("Ranking");
        Combo("UsageLimit").ItemsSource=limits.Select(n=>"Top "+n).ToList();
        Combo("UsageLimit").SelectedIndex=1;
        Combo("UsageMode").ItemsSource=new[]{"磁盘占用","逻辑大小"};
        Combo("UsageMode").SelectedIndex=0;
        Combo("UsageLimit").SelectionChanged+=(s,e)=>DrawUsage();
        Combo("UsageMode").SelectionChanged+=(s,e)=>{
            if(settingUsage)return;
            logicalSize=Combo("UsageMode").SelectedIndex==1;
            DrawUsage();
        };
        Btn("RankFiles").Click+=(s,e)=>{folders=false;DrawUsage();};
        Btn("RankFolders").Click+=(s,e)=>{folders=true;DrawUsage();};
        Check("TopLevelOnly").Checked+=(s,e)=>DrawUsage();
        Check("TopLevelOnly").Unchecked+=(s,e)=>DrawUsage();
        Btn("SwapReport").Click+=(s,e)=>Navigate(page==1?2:1);
        Btn("UsageRefresh").Click+=(s,e)=>{
            if(ranked!=null&&ranked.Imported)Import();else Go();
        };
        WireRankActions(list);
    }
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
#if !QA
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
#endif
    readonly DispatcherTimer rankCopyDelay=new DispatcherTimer();
    readonly DispatcherTimer rankNoticeDelay=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2.5)};
    RankingRow pressedRank,pendingRank;
    Point rankStart;
    bool openRank;
    uint clipboardAtClick;
    static RankingRow RankAt(ListBox list,DependencyObject source){
        var row=source==null?null:ItemsControl.ContainerFromElement(list,source) as ListBoxItem;
        return row==null?null:row.Content as RankingRow;
    }
    void CancelRankClick(){
        rankCopyDelay.Stop();
        pressedRank=pendingRank=null;
        openRank=false;
    }
    void WireRankActions(ListBox list){
        rankNoticeDelay.Tick+=(s,e)=>RankNotice();
        rankCopyDelay.Tick+=(s,e)=>{
            var row=pendingRank;
            CancelRankClick();
            if(page!=2 || approved!=null || row==null || row!=list.SelectedItem)return;
            if(clipboardAtClick!=GetClipboardSequenceNumber())RankNotice("剪贴板已更新，未覆盖");
            else CopyRank(row);
        };
        // Let WPF select the item normally. Selection changes alone (keyboard, refresh) are not clicks.
        list.SelectionChanged+=(s,e)=>{
            if(pendingRank!=null && pendingRank!=list.SelectedItem)CancelRankClick();
            Btn("CopyRanked").IsEnabled=list.SelectedItem is RankingRow;
            RankNotice();
        };
        list.IsVisibleChanged+=(s,e)=>{if(!list.IsVisible){CancelRankClick();RankNotice();}};
        list.PreviewMouseDown+=(s,e)=>{
            var row=RankAt(list,e.OriginalSource as DependencyObject);
            bool twice=e.ClickCount==2 && row!=null && row==pendingRank;
            CancelRankClick();
            if(row==null || e.ChangedButton!=MouseButton.Left || e.ClickCount>2 || approved!=null)return;
            RankNotice();
            pressedRank=row;openRank=twice;rankStart=e.GetPosition(list);
        };
        list.PreviewMouseMove+=(s,e)=>{
            if(pressedRank==null)return;
            Vector distance=e.GetPosition(list)-rankStart;
            if(Math.Abs(distance.X)>SystemParameters.MinimumHorizontalDragDistance ||
               Math.Abs(distance.Y)>SystemParameters.MinimumVerticalDragDistance)CancelRankClick();
        };
        list.PreviewMouseUp+=(s,e)=>{
            if(e.ChangedButton!=MouseButton.Left || pressedRank==null)return;
            var row=pressedRank;
            bool open=openRank;
            CancelRankClick();
            if(page!=2 || approved!=null || row!=list.SelectedItem ||
               row!=RankAt(list,e.OriginalSource as DependencyObject))return;
            if(open){OpenRank(row);return;}
            // Wait for the user's Windows double-click interval. Never undo a newer clipboard change.
            pendingRank=row;clipboardAtClick=GetClipboardSequenceNumber();
            rankCopyDelay.Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime());
            rankCopyDelay.Start();
        };
        Btn("CopyRanked").Click+=(s,e)=>{
            CancelRankClick();
            var row=list.SelectedItem as RankingRow;
            if(row!=null)CopyRank(row);
        };
    }
    void RankNotice(string text=null,bool warning=false){
        rankNoticeDelay.Stop();
        var message=Txt("RankGesture");
        message.Text=text??"单击复制路径  ·  双击打开";
        message.Foreground=Color(text==null?"#536C7F":warning?"#A13F23":"#007565");
        if(text!=null)rankNoticeDelay.Start();
    }
    void CopyRank(RankingRow row){
        try{
#if QA
            CaptureRankCopy(row.Full);
#else
            Clipboard.SetText(row.Full);
#endif
            RankNotice("已复制完整路径");
        }catch{RankNotice("剪贴板正忙，请重试",true);}
    }
    void OpenRank(RankingRow row){
        try{
            string path=Store.Local(row.Full);
            if(!String.Equals(path,row.Full,StringComparison.OrdinalIgnoreCase)){
                RankNotice("路径无效，请重新扫描",true);return;
            }
            if(folders ? !Directory.Exists(path) : !File.Exists(path)){
                RankNotice(folders?"找不到文件夹或无法访问":"找不到文件或无法访问",true);return;
            }
            // The shell chooses the registered default verb. Pass only the exact local path.
            var info=new ProcessStartInfo(path){UseShellExecute=true,ErrorDialog=false};
#if QA
            CaptureRankOpen(info);
#else
            using(var process=Process.Start(info)){}
#endif
        }catch(System.ComponentModel.Win32Exception ex){
            RankNotice(ex.NativeErrorCode==1155?"未设置默认应用":ex.NativeErrorCode==1223?"已取消打开":"无法打开，请检查关联或权限",true);
        }catch(Exception){RankNotice("无法打开，请检查路径或权限",true);}
    }
    void BindUsage(Snapshot data,bool reading=false,string error=null){
        ranked=data;
        string scope=data==null||String.IsNullOrWhiteSpace(data.Origin)?"扫描目录或导入 WinDirStat 报告":data.Origin+"    ·    "+data.Time;
        Txt("Subtitle").Text=scope;Txt("Subtitle").ToolTip=scope;
        var mode=Combo("UsageMode");
        foreach(var name in new[]{"RankFiles","RankFolders","UsageLimit"})
            Find<FrameworkElement>(name).IsEnabled=!reading&&error==null;
        settingUsage=true;
        try{
            bool onlyLength=data!=null&&!String.IsNullOrEmpty(data.Time)&&(data.Usage==null||data.Usage.Physical==null);
            mode.SelectedIndex=onlyLength||logicalSize?1:0;
            mode.IsEnabled=!onlyLength&&!reading&&error==null;
        }finally{settingUsage=false;}
        DrawUsage();
        if(reading||error!=null){
            Txt("UsageEmptyTitle").Text=reading?"正在读取上次的排行":"无法读取上次的报告";
            Txt("UsageEmptyTip").Text=reading?"仍可浏览其他页面。":"请重新扫描目录或导入 CSV。";
            Show("UsageRefresh",!reading);if(error!=null)Tell(error,true);
        }
    }
    void DrawUsage(){
        if(page!=2 || settingUsage)return;
        CancelRankClick();RankNotice();
        var list=Find<ListBox>("Ranking");
        var index=ranked==null?null:ranked.Usage;
        bool hasData=ranked!=null&&!String.IsNullOrEmpty(ranked.Time);
        bool old=hasData&&index==null;
        bool direct=folders&&Check("TopLevelOnly").IsChecked==true;
        bool nested=folders&&!direct;
        bool physical=index!=null&&index.Physical!=null&&!logicalSize;
        int k=limits[Math.Max(0,Combo("UsageLimit").SelectedIndex)];
        var series=index==null?null:physical?index.Physical:index.Logical;
        long total=series!=null?series.Total:old?ranked.Total:0;
        string metric=physical?"磁盘占用":"逻辑大小";
        string note=old?"已记录 "+ranked.Items.Count.ToString("N0")+" 个大文件":
            index==null?"":index.FileCount.ToString("N0")+" 个文件    ·    "+index.FolderCount.ToString("N0")+" 个非空文件夹";
        Txt("UsageLabel").Text=old?"大文件合计":hasData?metric:"磁盘占用";
        Txt("UsageTotal").Text=hasData?Store.Size(total):"—";
        Txt("UsageTotal").ToolTip=hasData?total.ToString("N0")+" 字节":null;
        Txt("UsageCounts").Text=note;Txt("UsageCounts").ToolTip=note;
        foreach(string name in new[]{"RankFiles","RankFolders"}){
            bool selected=folders==(name=="RankFolders");
            Btn(name).Background=Color(selected?"#DCF3ED":"Transparent");
            Btn(name).Foreground=Color(selected?"#006958":"#556E7D");
            Btn(name).FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
        }
        Show("TopLevelOnly",folders&&series!=null);
        IEnumerable<SpacePart> source=Enumerable.Empty<SpacePart>();
        if(series!=null)source=!folders?series.Files:direct?series.Children:series.Folders;
        else if(old&&!folders)source=ranked.Items.Select(entry=>new SpacePart{Full=entry.Full,Bytes=entry.Bytes,Files=1});
        var top=source.Take(k).ToList();
        double largest=top.Count==0?0:top[0].Bytes;
        var rows=new List<RankingRow>();
        Brush bar=Color(folders?"#5187BD":"#149684");
        foreach(var item in top){
            double relative=largest==0?0:Math.Min(1,item.Bytes/largest);
            double fraction=total==0?0:(double)item.Bytes/total;
            string share=fraction>0&&fraction<0.001?"< 0.1%":(fraction*100).ToString("0.#")+"%";
            string parent=SpaceBuilder.Parent(item.Full);
            var size=Store.Size(item.Bytes);
            string count=item.Files.ToString("N0")+" 个文件";
            rows.Add(new RankingRow{
                Full=item.Full,Number=(rows.Count+1).ToString("00"),Size=size,Accent=bar,
                Name=parent==null?item.Full:Path.GetFileName(item.Full),Parent=parent??"磁盘根目录",
                Fill=new GridLength(relative,GridUnitType.Star),Rest=new GridLength(1-relative,GridUnitType.Star),
                Share=nested?count:share,
                Detail=item.Full+"\n"+metric+"  "+item.Bytes.ToString("N0")+" 字节"+(folders?"    ·    "+count:"")
            });
        }
        list.ItemsSource=rows;
        if(rows.Count>0)list.ScrollIntoView(rows[0]);
        Btn("CopyRanked").IsEnabled=false;
        Show("RankGesture",rows.Count!=0);
        Txt("UsageOrder").Text=rows.Count==0?"":metric+"降序    ·    "+(nested?"文件数":old?"占大文件合计":"占比");
        string hint=nested?"文件夹大小包含子目录，父子目录的数值不能相加。":
            direct?"占比按扫描范围内的全部文件计算，包含根目录下的文件。":"横条以最大文件为基准，占比按全部文件计算。";
        if(!hasData)hint="大文件和大文件夹排行共用同一份 WinDirStat 报告。";
        else if(old)hint=(ranked.UsageOutdated?"文件已清理。":"旧版报告只保存了大文件。")+
            (ranked.Imported?"重新导入 CSV":"重新扫描目录")+"可查看完整排行。";
        else if(physical&&index.Shared>0)hint+=" 硬链接按文件编号去重。";
        else if(index.Physical==null)hint+=" 报告缺少磁盘占用，已按逻辑大小统计。";
        if(hasData && ranked.Skipped>0)hint+=" 跳过 "+ranked.Skipped.ToString("N0")+" 行。";
        Txt("UsageHint").Text=hint;Txt("UsageHint").ToolTip=hint;
        Show("UsageEmpty",rows.Count==0);
        Txt("UsageEmptyTitle").Text=!hasData?"还没有空间排行":old?"需要更新分析报告":
            folders?"没有可排行的子文件夹":"没有可排行的文件";
        Txt("UsageEmptyTip").Text=!hasData?"选择一个目录，查看哪些文件和文件夹占用的空间最多。":
            old?"完整排行会计入小于 1 MB 的文件，文件夹大小包含各级子目录。":
            folders?"不列出扫描根目录本身。可以切换到「大文件」查看。":"可以选择其他扫描目录。";
        Btn("UsageRefresh").Content=hasData&&ranked.Imported?"重新导入 CSV":hasData?"重新扫描目录":"选择扫描目录";
        Show("UsageRefresh",!hasData||old);
    }
}
}
