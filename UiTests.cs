using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text;
namespace DiskTidy {
public partial class View {
    internal void HoldJob(){
        Work("分析目录",(token,send)=>{
            send(@"WinDirStat   ·   F:\Demo\项目归档");
            if(!token.WaitHandle.WaitOne(30000))throw new Exception("held job did not cancel");
            token.ThrowIfCancellationRequested();return "";
        });
    }
    internal uint RankClipboardVersion;
    uint GetClipboardSequenceNumber(){return RankClipboardVersion;}
    internal bool RankCopyPending {get{return rankCopyDelay.IsEnabled;}}
    internal Action<string> CaptureRankCopy;
    internal Action<System.Diagnostics.ProcessStartInfo> CaptureRankOpen;
    internal void Direct(){RemoveSelected(true);}
    internal string[] NotesAt(int index){return versions[index].Changes;}
    internal string BadgeAt(int index){return versions[index].Badge;}
}
public static class UiTests {
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr obj,int index,StringBuilder result,int len,out int needed);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr w,int msg,IntPtr a,IntPtr b);
    static void VerifyHit(Window w,FrameworkElement target,double dx,double dy,int expected){
        Point p=target.PointToScreen(new Point(dx,dy));
        int packed=(((int)p.Y&65535)<<16)|((int)p.X&65535);
        int result=SendMessage(new WindowInteropHelper(w).Handle,0x84,IntPtr.Zero,new IntPtr(packed)).ToInt32();
        if(result!=expected)throw new Exception(target.Name+" hit "+result+" expected "+expected);
    }
    delegate bool WindowVisitor(IntPtr handle,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id,WindowVisitor visit,IntPtr data);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr handle,uint relation);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr handle,StringBuilder name,int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr handle,int id);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr handle,uint message,IntPtr wp,IntPtr lp);

    // Called only by Probe after it verifies a unique, isolated desktop. Address
    // the owned dialog of this thread directly. No pointer, keyboard or foreground APIs.
    static void PickInPrivateWindow(Window w,View view,string button,bool cancel){
        IntPtr owner=new WindowInteropHelper(w).Handle;
        if(owner==IntPtr.Zero)throw new Exception("no picker owner");
        bool acted=false;
        int ticks=0;
        var timer=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(180)};
        timer.Tick+=(s,e)=>{
            if(++ticks<3)return;
            EnumThreadWindows(GetCurrentThreadId(),(handle,unused)=>{
                if(!IsWindowVisible(handle)||GetWindow(handle,4)!=owner)return true;
                var name=new StringBuilder(50);GetClassName(handle,name,50);
                if(name.ToString()!="#32770")return true;
                int id=cancel?2:1;
                IntPtr child=GetDlgItem(handle,id);
                if(child==IntPtr.Zero || !IsWindowVisible(child))return true;
                acted=PostMessage(handle,0x111,new IntPtr(id),child);
                if(acted)timer.Stop();
                return false;
            },IntPtr.Zero);
        };
        timer.Start();
        try{Click(view,button);}finally{timer.Stop();}
        if(!acted)throw new Exception("Owned directory picker did not open: "+view.Find<TextBlock>("FolderError").Text);
    }
    static void CheckFolders(Window w,View view,string log){
        string path=Path.Combine(Store.Data,"临时 空格,选择测试");
        Directory.CreateDirectory(path);
        File.WriteAllBytes(Path.Combine(path,"示例文件.bin"),new byte[1048579]);
        var input=view.Find<TextBox>("Input");
        view.Navigate(1);Click(view,"Go");w.UpdateLayout();
        if(view.Find<Button>("OK").IsEnabled || !view.Find<Button>("BrowseScan").IsVisible)
            throw new Exception("empty scan prompt");
        PickInPrivateWindow(w,view,"BrowseScan",true);
        if(input.Text!="" || view.Find<Button>("OK").IsEnabled)throw new Exception("empty picker cancel");
        input.Text="relative";Click(view,"OK");
        if(!view.Find<TextBlock>("FolderError").IsVisible || !view.Find<Border>("Shade").IsVisible)
            throw new Exception("invalid path dismissed");
        input.Text=Path.Combine(path,"不存在");
        string before=input.Text;
        PickInPrivateWindow(w,view,"BrowseScan",true);
        if(input.Text!=before || !view.Find<Border>("Shade").IsVisible)throw new Exception("cancel changed scan target");
        File.AppendAllText(log,"PASS native scan picker opens with owner, cancel preserves input.\n");
        PickInPrivateWindow(w,view,"BrowseScan",false);
        if(!String.Equals(input.Text,path,StringComparison.OrdinalIgnoreCase) ||
           !view.Find<Border>("Shade").IsVisible || File.Exists(Store.FileOf("report.json")))
            throw new Exception("unexpected selection "+input.Text+" / "+view.Find<TextBlock>("FolderError").Text);
        File.AppendAllText(log,"PASS selected an existing directory with spaces, Chinese and comma. No early scan.\n");
        Click(view,"OK");
        if(Jobs.Report.Seen!=1 || Jobs.Report.Items.Count!=1 || Jobs.Report.Items[0].Name!="示例文件.bin" ||
            !String.IsNullOrEmpty(Jobs.Settings.ReportRoot))
            throw new Exception("one-time analysis "+view.Find<TextBlock>("Status").Text);
        File.AppendAllText(log,"PASS real WinDirStat scan after confirmation. Settings unchanged.\n");
        view.Navigate(4);Click(view,"EngineTab");w.UpdateLayout();
        var rule=view.Find<TextBox>("ReportRoot");
        rule.Text=before;PickInPrivateWindow(w,view,"BrowseRule",false);
        if(!String.Equals(rule.Text,path,StringComparison.OrdinalIgnoreCase) || !String.IsNullOrEmpty(Jobs.Settings.ReportRoot))
            throw new Exception("settings selection changed persisted values");
        Click(view,"Go");
        if(!String.Equals(Jobs.Settings.ReportRoot,path,StringComparison.OrdinalIgnoreCase))throw new Exception("selection not saved");
        view.Navigate(1);Click(view,"Go");
        if(!String.Equals(input.Text,path,StringComparison.OrdinalIgnoreCase))throw new Exception("missed saved default");
        input.Text="  \""+path+"\" ";Click(view,"OK");
        if(view.Find<Border>("Shade").IsVisible || Jobs.Report.Seen!=1)throw new Exception("manual path");
        File.AppendAllText(log,"PASS settings selection waits for Save. Quoted manual input works.\n");
        view.Navigate(4);Click(view,"StorageTab");w.UpdateLayout();
        var target=view.Find<TextBox>("DataPath");target.Text=before;
        string original=Store.Data;
        PickInPrivateWindow(w,view,"BrowseData",true);
        if(target.Text!=before||original!=Store.Data)throw new Exception("storage picker cancel");
        PickInPrivateWindow(w,view,"BrowseData",false);
        if(!String.Equals(target.Text,path,StringComparison.OrdinalIgnoreCase)||original!=Store.Data)throw new Exception("storage picker");
        view.Navigate(1);
        if(!view.Find<Button>("Discard").IsVisible)throw new Exception("missing storage prompt");
        Click(view,"Discard");
        if(target.Text!=original||Store.Data!=original)throw new Exception("discard switched directories");
        File.AppendAllText(log,"PASS data directory picker opens, cancel keeps text, choice requires separate migration.\n");
    }
    static void LiveFileTest(View v,string log){
        string dir=Path.Combine(@"F:\Software\UserData\Builds\DiskTidy-Fixtures",Guid.NewGuid().ToString("N"),"Temp");
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"DiskTidy-QA-"+Guid.NewGuid().ToString("N")+".tmp");
        File.WriteAllBytes(file,new byte[1148564]);
        File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-60));
        v.Navigate(1);Click(v,"Go");v.Find<TextBox>("Input").Text=dir;Click(v,"OK");
        if(!Advice.Live(Jobs.Report)||Jobs.Report.Items.Count!=1||v.Find<Button>("Act").Visibility!=Visibility.Visible)throw new Exception("missing live controls");
        Click(v,"SelectShown");Click(v,"Act");Click(v,"OK");
        if(v.Find<Button>("OK").IsEnabled||!File.Exists(file))throw new Exception("live preflight "+v.Find<TextBlock>("ConfirmTitle").Text+" "+v.Find<ListBox>("Review").Items[0]);
        Click(v,"Cancel");
        Recycling.RestoreFixture=file;
        Click(v,"Act");Click(v,"OK");v.Find<CheckBox>("Acknowledge").IsChecked=true;
        Click(v,"OK");
        if(!Recycling.VerifiedReceipt||!File.Exists(file)||Jobs.Report.Items.Count!=0)throw new Exception("real shell feedback "+v.Find<TextBlock>("Status").Text);
        File.AppendAllText(log,"PASS real WinDirStat > list > preflight > cancel > confirm > recycle > exact QA item restored by shell and stale result pruned.\n");
        var frozen=new Snapshot{Origin="import.csv",Imported=true,AllDates=true,Time=Store.Now};
        frozen.Add(new Entry{Full=file,Bytes=new FileInfo(file).Length,Kind=".tmp",Ticks=File.GetLastWriteTimeUtc(file).Ticks});
        Store.Write(Store.FileOf("report.json"),frozen);v.Navigate(1);Click(v,"SelectShown");
        if(v.Find<Button>("Act").Visibility==Visibility.Visible||v.Find<Button>("Act").IsEnabled)throw new Exception("import delete exposed");
        v.Direct();
        if(v.Find<Border>("Shade").Visibility==Visibility.Visible||!File.Exists(file))throw new Exception("import shortcut exposed");
        File.AppendAllText(log,"PASS imported CSV read-only even through direct shortcut.\n");
    }
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    static void CheckRankActions(Window w,View v,string log){
        string folder=Path.Combine(Store.Data,"示例 项目, A & B");
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"报价 100% & 文档.txt");
        File.WriteAllText(file,"QA");
        var report=new Snapshot{Origin=Store.Data,Time=Store.Now,AllDates=true};
        var space=new SpaceBuilder(report.Origin);
        space.Add(file,2000000,"2000000","0");
        space.Add(Path.Combine(Store.Data,"已移动.bin"),1500000,"1500000","0");
        report.Usage=space.Finish(System.Threading.CancellationToken.None);
        Store.Write(Store.FileOf("report.json"),report);
        v.Navigate(2);w.UpdateLayout();
        var list=v.Find<ListBox>("Ranking");
        var notice=v.Find<TextBlock>("RankGesture");
        var button=v.Find<Button>("CopyRanked");
        int copies=0,opens=0;
        string path=null;
        System.Diagnostics.ProcessStartInfo request=null;
        v.CaptureRankCopy=full=>{copies++;path=full;};
        v.CaptureRankOpen=info=>{opens++;request=info;};
        Action wait=()=>{
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(GetDoubleClickTime()+50)};
            timer.Tick+=(s,e)=>{timer.Stop();frame.Continue=false;};
            timer.Start();Dispatcher.PushFrame(frame);
        };
        // Exercise the actual row visuals and WPF event routes without device input.
        Func<int,double,UIElement> target=(index,x)=>{
            w.UpdateLayout();
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
            Point pt=row.TranslatePoint(new Point(row.ActualWidth*x,row.ActualHeight/2),list);
            var hit=list.InputHitTest(pt) as UIElement;
            if(hit==null||ItemsControl.ContainerFromElement(list,hit)!=row)throw new Exception("missing row hit");
            return hit;
        };
        Action<UIElement,UIElement,int> tap=(a,b,count)=>{
            var down=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left);
            typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(down,count,null);
            down.RoutedEvent=Mouse.PreviewMouseDownEvent;a.RaiseEvent(down);
            down.RoutedEvent=Mouse.MouseDownEvent;a.RaiseEvent(down);
            var up=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left);
            up.RoutedEvent=Mouse.PreviewMouseUpEvent;b.RaiseEvent(up);
            up.RoutedEvent=Mouse.MouseUpEvent;b.RaiseEvent(up);
        };
        Action<int,double> single=(i,x)=>{var p=target(i,x);tap(p,p,1);};
        Action<int,double> twice=(i,x)=>{var p=target(i,x);tap(p,p,1);tap(p,p,2);};
        Action<string> checkLaunch=expected=>{
            if(request==null||!request.UseShellExecute||request.FileName!=expected||request.ErrorDialog||
               request.Arguments!=""||request.Verb!="")throw new Exception("default action did not receive exact path "+notice.Text);
            request=null;
        };
        if(list.Items.Count!=2||button.IsEnabled)throw new Exception("unexpected rank data");
        single(0,.15);
        if(list.SelectedIndex!=0||!button.IsEnabled||copies!=0)throw new Exception("single click didn't select or copied too early "+list.SelectedIndex);
        wait();
        if(copies!=1||opens!=0||path!=file||notice.Text!="已复制完整路径")throw new Exception("file copy "+notice.Text);
        single(0,.55);wait();
        if(copies!=2||opens!=0||path!=file)throw new Exception("repeat click on bar");
        twice(0,.88);
        checkLaunch(file);
        if(copies!=2||opens!=1||v.RankCopyPending)throw new Exception("file double click changed clipboard");
        var handler=v.CaptureRankOpen;
        v.CaptureRankOpen=info=>{throw new System.ComponentModel.Win32Exception(1155);};
        twice(0,.5);v.CaptureRankOpen=handler;
        if(notice.Text!="未设置默认应用"||v.RankCopyPending)throw new Exception("file association error");
        var writer=v.CaptureRankCopy;
        v.CaptureRankCopy=full=>{throw new System.Runtime.InteropServices.COMException();};
        Click(v,"CopyRanked");v.CaptureRankCopy=writer;
        if(!notice.Text.Contains("剪贴板正忙"))throw new Exception("clipboard error");
        single(0,.48);v.RankClipboardVersion++;wait();
        if(!notice.Text.Contains("未覆盖")||copies!=2)throw new Exception("new clipboard overwritten");
        tap(list,list,1);
        var right=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right);
        right.RoutedEvent=Mouse.PreviewMouseDownEvent;target(0,.25).RaiseEvent(right);
        right.RoutedEvent=Mouse.PreviewMouseUpEvent;target(0,.25).RaiseEvent(right);
        if(v.RankCopyPending||copies!=2||opens!=1)throw new Exception("empty space or right click");
        File.AppendAllText(log,"PASS clipboard contention, newer clipboard contents, missing default application, empty space and right click\n");
        twice(1,.4);
        if(!notice.Text.Contains("找不到文件")||opens!=1)throw new Exception("stale file "+notice.Text);
        single(0,.3);Click(v,"CopyRanked");
        if(copies!=3||path!=file||v.RankCopyPending)throw new Exception("explicit copy duplicated");
        tap(target(0,.57),target(1,.7),1);
        if(v.RankCopyPending)throw new Exception("drag between rows");
        list.SelectedIndex=1;
        if(copies!=3||opens!=1||v.RankCopyPending)throw new Exception("drag or keyboard selection performed an action");
        single(0,.6);Click(v,"RankFolders");
        if(copies!=3||list.Items.Count!=1||v.RankCopyPending)throw new Exception("stale copy across tabs");
        single(0,.2);wait();
        if(copies!=4||path!=folder||opens!=1)throw new Exception("folder single click");
        twice(0,.56);checkLaunch(folder);
        if(copies!=4||opens!=2||v.RankCopyPending)throw new Exception("folder double click changed clipboard");
        v.Find<CheckBox>("TopLevelOnly").IsChecked=true;
        twice(0,.83);checkLaunch(folder);
        if(copies!=4||opens!=3||v.RankCopyPending)throw new Exception("top level folder double click");
        single(0,.25);v.Navigate(3);
        if(copies!=4||opens!=3||v.RankCopyPending)throw new Exception("stale click on navigation");
        File.AppendAllText(log,"PASS private ranking file/folder clicks, exact default shell request, copy button, no duplicate copies, drag, stale path, view switches. No shell or clipboard write.\n");
    }
    public static int Probe(string desktop){
        var buf=new StringBuilder(512);int needed;
        string log=Path.Combine(Store.Home,"QA","window.txt");
        if(!desktop.StartsWith("DiskTidyWindowQA_") ||
            !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,buf,1024,out needed) || buf.ToString()!=desktop)return 12;
        File.WriteAllText(log,"Private desktop verified.\n");
        Store.Data=Path.Combine(Store.Home,"QA",desktop);Store.Init();
        var app=new Application();var view=new View();var w=DesktopShell.Create(view);
        w.ShowInTaskbar=false;
        int code=1;
        w.Loaded+=(s,e)=>w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            try{
                var top=view.Find<Border>("TopBar");
                if(top.ActualHeight!=64 || w.WindowStyle!=WindowStyle.None)throw new Exception("default title bar");
                VerifyHit(w,top,270,28,2);
                foreach(string name in new[]{"Back","Forward","Go","Minimize","Maximize","CloseApp","Sidebar"}){
                    var b=view.Find<Button>(name);
                    if(b.IsEnabled)VerifyHit(w,b,b.ActualWidth/2,b.ActualHeight/2,1);
                }
                VerifyHit(w,top,290,1,12);
                File.AppendAllText(log,"PASS 64 DIP, draggable caption, buttons, resize area\n");
                CheckNavigationFocus(view,log);
                CheckReleaseKeys(w,view,log);
                CheckFolders(w,view,log);LiveFileTest(view,log);CheckRankActions(w,view,log);
                Click(view,"Maximize");
                if(w.WindowState!=WindowState.Maximized)throw new Exception("maximize");
                w.UpdateLayout();
                File.AppendAllText(log,"Maximized "+w.ActualWidth+" x "+w.ActualHeight+" work "+SystemParameters.WorkArea+"\n");
                Click(view,"Maximize");if(w.WindowState!=WindowState.Normal)throw new Exception("restore");
                Click(view,"Minimize");if(w.WindowState!=WindowState.Minimized)throw new Exception("minimize");
                w.WindowState=WindowState.Normal;
                view.Navigate(4);Click(view,"GeneralTab");
                var density=view.Find<ComboBox>("Density");
                density.SelectedIndex=1;
                Click(view,"CloseApp");
                if(!w.IsVisible||!view.Find<Button>("Discard").IsVisible||Jobs.Settings.Density!=0)
                    throw new Exception("close without confirmation");
                var escape=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(w),0,System.Windows.Input.Key.Escape){RoutedEvent=UIElement.PreviewKeyDownEvent};
                view.Root.RaiseEvent(escape);
                if(!escape.Handled||!w.IsVisible||density.SelectedIndex!=1||view.Find<Border>("Shade").IsVisible)
                    throw new Exception("escape did not keep editing");
                w.Close();Click(view,"OK");
                if(w.IsVisible||Jobs.Settings.Density!=1)throw new Exception("save and close");
                File.AppendAllText(log,"PASS maximize, restore, minimize, close prompt, routed Escape, system close, save and close\n");
                code=0;
            }catch(Exception err){File.AppendAllText(log,err.ToString());app.Shutdown(1);}
        }));
        app.Run(w);return code;
    }
    static void Render(Grid root,string file,int w,int h){
        root.Measure(new Size(w,h));root.Arrange(new Rect(0,0,w,h));root.UpdateLayout();
        root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
        root.UpdateLayout();
        var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bmp.Render(root);var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var output=File.Create(Path.Combine(Store.Home,"QA",file+".png")))enc.Save(output);
    }
    static void Click(View view,string name){
        var btn=view.Find<Button>(name);
        if(!btn.IsEnabled)throw new Exception(name+" disabled: "+view.Find<TextBlock>("Status").Text);
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var until=DateTime.UtcNow.AddSeconds(90);
        while(view.Busy && DateTime.UtcNow<until){
            view.Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            System.Threading.Thread.Sleep(10);
        }
        if(view.Busy)throw new Exception(name+" timeout");
    }
    static void CheckNavigationFocus(View view,string log){
        var ring=(Style)view.Root.Resources["focusRing"];
        var buttons=view.Find<StackPanel>("Nav").Children.Cast<Button>().Concat(
            view.Find<StackPanel>("FooterNav").Children.Cast<Button>()).Concat(new[]{view.Find<Button>("Plan")}).ToArray();
        if(buttons.Length!=7 || buttons.Any(b=>!b.IsTabStop||!b.Focusable||b.FocusVisualStyle!=ring))
            throw new Exception("sidebar keyboard navigation or focus style");
        var chrome=new Control{Style=ring};chrome.ApplyTemplate();
        var border=VisualTreeHelper.GetChild(chrome,0) as Border;
        if(border==null||border.CornerRadius.TopLeft<5||border.BorderThickness.Left<1||border.BorderBrush.ToString()!="#FF098573")
            throw new Exception("dotted or missing keyboard focus");
        if(!buttons[0].Focus()||!buttons[0].MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next))||
            !buttons[1].IsKeyboardFocused)throw new Exception("tab order on isolated desktop");
        buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!view.HistoryKey(System.Windows.Input.ModifierKeys.Alt,System.Windows.Input.Key.Left)||
            view.Find<TextBlock>("Heading").Text!="磁盘检查"||
            !view.HistoryKey(System.Windows.Input.ModifierKeys.Alt,System.Windows.Input.Key.Right)||
            view.Find<TextBlock>("Heading").Text!="WinDirStat")throw new Exception("Alt history shortcut");
        File.AppendAllText(log,"PASS solid rounded focus on every side button, tab traversal and Alt history command on the private desktop\n");
    }
    static void CheckReleaseKeys(Window w,View view,string log){
        view.Navigate(5);w.UpdateLayout();
        var links=view.Find<StackPanel>("ReleaseIndex").Children.Cast<Button>().ToArray();
        Action<System.Windows.Input.Key,int> move=(key,index)=>{
            var selected=links.Single(b=>b.IsTabStop);
            var input=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(w),0,key){RoutedEvent=UIElement.PreviewKeyDownEvent};
            selected.RaiseEvent(input);w.UpdateLayout();
            if(!input.Handled||!links[index].IsTabStop||!links[index].IsVisible||
                view.Find<TextBlock>("NoteVersion").Text!=view.BadgeAt(index))
                throw new Exception("release keyboard "+key);
        };
        if(!links[0].IsTabStop||!links[0].Focus())throw new Exception("missing version focus");
        move(System.Windows.Input.Key.Down,1);move(System.Windows.Input.Key.Up,0);
        move(System.Windows.Input.Key.End,links.Length-1);move(System.Windows.Input.Key.Home,0);
        File.AppendAllText(log,"PASS changelog keyboard traversal, Home and End on private desktop\n");
    }
    static bool HasScroll(DependencyObject root){
        if(root is ScrollViewer||root is System.Windows.Controls.Primitives.ScrollBar)return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            if(HasScroll(VisualTreeHelper.GetChild(root,i)))return true;
        return false;
    }
    static void TestReleases(View view,string log){
        var index=view.Find<StackPanel>("ReleaseIndex");
        var links=index.Children.Cast<Button>().ToArray();
        var notes=view.Find<StackPanel>("NoteItems");
        var footer=view.Find<StackPanel>("NotePager");
        var pager=view.Find<DockPanel>("IndexPager");
        var task=view.Find<Border>("TaskBar");
        var title=view.Find<TextBlock>("NoteVersion");
        if(links.Length<11||title.Text!="v"+Program.Version||!links[0].IsTabStop)
            throw new Exception("changelog initial selection");
        Action layout=()=>{
            var size=view.Root.RenderSize;
            view.Root.Measure(size);view.Root.Arrange(new Rect(size));view.Root.UpdateLayout();
            view.Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));view.Root.UpdateLayout();
        };
        Action<int> choose=i=>{
            if(links[i].Visibility!=Visibility.Visible)throw new Exception("version unreachable "+i);
            links[i].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));layout();
            if(title.Text!=view.BadgeAt(i)||!links[i].IsTabStop||links.Count(b=>b.IsTabStop)!=1)
                throw new Exception("version selection "+i);
        };
        foreach(var size in new[]{new Size(1920,1030),new Size(1536,824),new Size(960,635),new Size(960,634)}){
            bool busy=size.Height==634;
            if(busy){
                task.Visibility=Visibility.Visible;view.Find<TextBlock>("TaskTitle").Text="正在分析目录";
                view.Find<TextBlock>("TaskText").Text="可继续浏览其他页面";view.Tell("正在读取报告。");
            }
            string name=busy?"releases-busy":size.Width==960?"releases-small":size.Width==1536?"releases":"releases-wide";
            Render(view.Root,name,(int)size.Width,(int)size.Height);
            if(HasScroll(view.Find<Grid>("Releases")))throw new Exception("release scrollbar");
            if(busy&&pager.Visibility!=Visibility.Visible)throw new Exception("short window should page");
            int turns=0,seen=0,detailPages=0;
            while(true){
                if(++turns>links.Length)throw new Exception("changelog pager loop");
                foreach(var link in links.Where(b=>b.Visibility==Visibility.Visible).ToList()){
                    if(link!=links[seen])throw new Exception("version order changed");
                    choose(seen);
                    if(index.DesiredSize.Height+(pager.Visibility==Visibility.Visible?pager.ActualHeight:0)>
                        view.Find<Grid>("ReleaseIndexSpace").ActualHeight+1)throw new Exception("index overflow "+size);
                    var shown=new System.Collections.Generic.List<string>();
                    while(true){
                        detailPages++;
                        if(notes.DesiredSize.Height+(footer.Visibility==Visibility.Visible?footer.ActualHeight:0)>
                            view.Find<Grid>("NoteSpace").ActualHeight+1)throw new Exception("notes clipped "+title.Text+" "+size);
                        shown.AddRange(notes.Children.Cast<DockPanel>().Select(r=>((TextBlock)r.Children[1]).Text));
                        if(footer.Visibility!=Visibility.Visible||!view.Find<Button>("LaterNotes").IsEnabled)break;
                        if(shown.Count>view.NotesAt(seen).Length)throw new Exception("notes page loop");
                        Click(view,"LaterNotes");layout();
                    }
                    if(!shown.SequenceEqual(view.NotesAt(seen)))throw new Exception("incomplete version "+title.Text);
                    if(footer.Visibility==Visibility.Visible){
                        Click(view,"EarlierNotes");layout();
                        if(!view.Find<Button>("LaterNotes").IsEnabled)throw new Exception("reverse note paging");
                    }
                    if(seen==1&&size.Width==960){
                        choose(seen);Render(view.Root,busy?"releases-short-previous":"releases-previous",960,(int)size.Height);
                    }
                    seen++;
                }
                if(!view.Find<Button>("OlderVersions").IsEnabled)break;
                Click(view,"OlderVersions");layout();
            }
            if(seen!=links.Length)throw new Exception("incomplete version history");
            int back=turns;
            while(view.Find<Button>("NewerVersions").IsEnabled){
                if(--back<1)throw new Exception("changelog reverse page loop");
                Click(view,"NewerVersions");layout();
            }
            choose(0);
            File.AppendAllText(log,"PASS scroll-free release history "+size+"  versions="+seen+" indexPages="+turns+" detailPages="+detailPages+"\n");
        }
        task.Visibility=Visibility.Collapsed;view.Tell("");layout();choose(1);
        Click(view,"UpdateSettings");Click(view,"ShowReleases");layout();
        if(title.Text!=view.BadgeAt(1)||!view.Find<TextBlock>("ReleaseVersion").Text.Contains(Program.Version)||
            (string)view.Find<Button>("ShowSource").ToolTip!=Remote.Repo+"/tree/v"+Program.Version)
            throw new Exception("viewing a previous release changed installed version");
        choose(0);
    }
    static void TestRankings(string log){
        var previous=Jobs.Report;
        var v=new View();
        v.Navigate(1);Click(v,"SwapReport");
        var list=v.Find<ListBox>("Ranking");
        if(list.Items.Count!=8||v.Find<ComboBox>("UsageMode").IsEnabled||
            !v.Find<TextBlock>("UsageHint").Text.Contains("旧版报告"))throw new Exception("legacy report mislabeled");
        Click(v,"RankFolders");
        if(list.Items.Count!=0||v.Find<StackPanel>("UsageEmpty").Visibility!=Visibility.Visible)throw new Exception("estimated old folders");
        Click(v,"UsageRefresh");
        if(v.Find<TextBox>("Input").Text!=previous.Origin)throw new Exception("missing scan root in legacy refresh");
        Click(v,"Cancel");
        var report=new Snapshot{Origin=@"F:\示例资料",Time="2026-12-29  09:00",AllDates=true};
        var build=new SpaceBuilder(report.Origin);
        string[] examples={@"影像\拍摄原片\展览记录 · 4K.mov",@"备份\工作区备份.7z",@"项目\工作目录\开发环境.vhdx",
            @"影像\导出\海岸线剪辑.mp4",@"模型\图像标注\weights.bin",@"下载\系统镜像.iso",@"素材\音效库.zip",@"影像\拍摄原片\航拍素材.mp4",
            @"备份\项目归档.tar",@"下载\驱动程序.exe",@"项目\参考文档\设计手册.pdf",@"相册\旅行\照片合集.zip",@"归档\封面.tiff"};
        long[] mb={14092,11368,8790,7500,6080,5120,4618,3100,2520,1280,771,624,203};
        for(int i=0;i<examples.Length;i++){
            string full=report.Origin+"\\"+examples[i];
            long size=mb[i]*1048576L;
            build.Add(full,i==2?57042534400L:size,size.ToString(),"0x0");
            report.Add(new Entry{Full=full,Bytes=i==2?57042534400L:size,Kind=Path.GetExtension(full),Ticks=DateTime.UtcNow.Ticks});
        }
        for(int i=0;i<2180;i++)
            build.Add(report.Origin+@"\项目\工作目录\缓存\片段"+i+".bin",740000,"741376","0x0");
        report.Usage=build.Finish(System.Threading.CancellationToken.None);
        report.Seen=report.Usage.FileCount;report.Sort();
        Store.Write(Store.FileOf("report.json"),report);
        try{
            var view=new View();
            view.Navigate(1);view.Find<TextBox>("Search").Text="封面";
            Click(view,"SwapReport");
            list=view.Find<ListBox>("Ranking");
            if(list.Items.Count!=10||((RankingRow)list.Items[0]).Name!="展览记录 · 4K.mov"||!((RankingRow)list.Items[0]).Share.EndsWith("%"))
                throw new Exception("physical ranking or inherited list filter");
            Render(view.Root,"rank-files",1536,824);Render(view.Root,"rank-files-small",960,635);
            if(view.Find<TextBlock>("RankGesture").ActualWidth<120)throw new Exception("interaction hint clipped");
            list.SelectedIndex=0;
            if(!view.Find<Button>("CopyRanked").IsEnabled||!((RankingRow)list.SelectedItem).Detail.Contains(report.Origin))
                throw new Exception("ranking path or copy");
            view.CaptureRankCopy=full=>{};
            Click(view,"CopyRanked");
            Render(view.Root,"rank-copied",1536,824);
            view.Find<ComboBox>("UsageLimit").SelectedIndex=0;
            if(list.Items.Count!=5||list.SelectedItem!=null)throw new Exception("Top 5");
            view.Find<ComboBox>("UsageMode").SelectedIndex=1;
            if(((RankingRow)list.Items[0]).Name!="开发环境.vhdx")throw new Exception("logical order");
            view.Find<ComboBox>("UsageMode").SelectedIndex=0;
            view.Find<ComboBox>("UsageLimit").SelectedIndex=1;
            Click(view,"RankFolders");
            if(list.Items.Count!=10 || ((RankingRow)list.Items[0]).Name!="影像" ||
                list.Items.Cast<RankingRow>().Any(r=>r.Share.Contains("%")||r.Full==report.Origin))throw new Exception("folder overlap");
            Render(view.Root,"rank-folders",1536,824);Render(view.Root,"rank-folders-wide",1920,1030);Render(view.Root,"rank-folders-small",960,635);
            view.Find<CheckBox>("TopLevelOnly").IsChecked=true;
            if(list.Items.Cast<RankingRow>().Any(r=>r.Parent!=report.Origin||!r.Share.EndsWith("%")))throw new Exception("disjoint folder scope");
            Render(view.Root,"rank-level",1152,735);
            Click(view,"SwapReport");
            if(view.Find<TextBox>("Search").Text!="封面"||view.Find<DataGrid>("Table").Items.Count!=1)throw new Exception("chart reset file filters");
            view.Navigate(4);view.Find<ComboBox>("Landing").SelectedIndex=2;view.Navigate(2);Click(view,"OK");
            var again=new View();
            if(again.Find<TextBlock>("Heading").Text!="空间排行"||again.Find<ListBox>("Ranking").Items.Count!=10)
                throw new Exception("ranking start page");
            again.Navigate(4);again.Find<ComboBox>("Landing").SelectedIndex=0;Click(again,"Go");
            File.AppendAllText(log,"PASS legacy scan refresh, all-files chart, physical vs logical order, K, folder overlap, top-level shares, preserved search, ranking startup\n");
        }finally{Store.Write(Store.FileOf("report.json"),previous);}
    }
    static void TestUnsaved(string log){
        var v=new View();
        var density=v.Find<ComboBox>("Density");
        var table=v.Find<DataGrid>("Table");
        Func<string> heading=()=>v.Find<TextBlock>("Heading").Text;
        Func<bool> pending=()=>v.Find<TextBlock>("Unsaved").Visibility==Visibility.Visible;
        Func<bool> prompt=()=>v.Find<Border>("Shade").Visibility==Visibility.Visible &&
            v.Find<Button>("Discard").Visibility==Visibility.Visible;
        Action<string> click=id=>Click(v,id);
        v.Navigate(4);
        if(pending()||density.SelectedIndex!=0||table.RowHeight!=64)throw new Exception("clean standard state");
        density.SelectedIndex=1;
        if(!pending())throw new Exception("missing dirty indicator");
        v.Navigate(0);
        if(!prompt()||heading()!="设置"||Jobs.Settings.Density!=0||table.RowHeight!=64||
           !v.Find<TextBlock>("ConfirmText").Text.Contains("从「标准」改为「紧凑」"))throw new Exception("unguarded density departure");
        Render(v.Root,"unsaved-desk",1920,1030);Render(v.Root,"unsaved",1536,824);Render(v.Root,"unsaved-small",960,635);
        click("Cancel");click("GeneralTab");v.Navigate(4);
        if(prompt()||density.SelectedIndex!=1||!pending()||heading()!="设置")throw new Exception("cancel lost draft");
        density.SelectedIndex=0;
        if(pending())throw new Exception("reverted value still dirty");
        v.Navigate(1);
        if(prompt()||heading()!="WinDirStat")throw new Exception("prompt after revert");
        v.Navigate(4);density.SelectedIndex=1;v.Navigate(0);click("Discard");v.Navigate(4);
        if(pending()||density.SelectedIndex!=0||table.RowHeight!=64||Jobs.Settings.Density!=0)
            throw new Exception("unsaved compact choice leaked");
        density.SelectedIndex=1;click("Back");click("Cancel");
        if(heading()!="设置"||v.Find<Button>("Forward").IsEnabled)throw new Exception("cancel consumed history");
        click("Back");click("OK");
        if(heading()!="磁盘检查"||table.RowHeight!=49||Jobs.Settings.Density!=1||pending())throw new Exception("back/save");
        Render(v.Root,"compact-saved",1152,735);
        var compact=(DataGridRow)table.ItemContainerGenerator.ContainerFromIndex(0);
        double measured=compact.ActualHeight;
        if(Math.Abs(measured-49)>1 || new View().Find<DataGrid>("Table").RowHeight!=49)
            throw new Exception("rendered compact height or restart "+measured);
        v.Navigate(1);if(table.RowHeight!=49)throw new Exception("compact report");
        v.Navigate(4);v.Navigate(5);click("Back");density.SelectedIndex=0;
        if(!v.HistoryKey(System.Windows.Input.ModifierKeys.Alt,System.Windows.Input.Key.Right)||!prompt())throw new Exception("Alt forward guard");
        click("Cancel");click("Forward");click("Discard");
        if(heading()!="更新日志"||density.SelectedIndex!=1||table.RowHeight!=49)throw new Exception("forward/discard");
        click("Back");density.SelectedIndex=0;click("Plan");
        if(!prompt())throw new Exception("plan shortcut skipped prompt");
        click("OK");
        if(v.Find<StackPanel>("RulesPanel").Visibility!=Visibility.Visible||pending()||Jobs.Settings.Density!=0)
            throw new Exception("plan shortcut/save");
        v.Find<CheckBox>("Shaders").IsChecked=true;
        v.Find<TextBox>("Ignore").Text="bad-relative-path";
        click("EngineTab");click("OK");
        if(prompt()||!pending()||v.Find<StackPanel>("RulesPanel").Visibility!=Visibility.Visible||
            v.Find<TextBox>("Ignore").Text!="bad-relative-path"||Jobs.Settings.Shaders||
            !v.Find<TextBlock>("Status").Text.Contains("未保存"))throw new Exception("failed save lost rules draft");
        click("EngineTab");click("Discard");
        if(pending()||v.Find<CheckBox>("Shaders").IsChecked==true||v.Find<TextBox>("Ignore").Text!="")
            throw new Exception("rules revert");
        v.Find<TextBox>("ReportRoot").Text="not-a-directory";
        click("Back");click("OK");
        if(!pending()||heading()!="设置"||v.Find<TextBox>("ReportRoot").Text!="not-a-directory")throw new Exception("path error navigated");
        click("Back");click("Discard");
        if(heading()!="WinDirStat"||v.Find<TextBox>("ReportRoot").Text!=""||table.RowHeight!=64)
            throw new Exception("history after failed save");
        Render(v.Root,"standard-saved",1152,735);
        var standard=(DataGridRow)table.ItemContainerGenerator.ContainerFromIndex(0);
        if(Math.Abs(standard.ActualHeight-64)>1)throw new Exception("standard row height");
        File.AppendAllText(log,"PASS unsaved density cancel, revert, discard, back/forward, save, restart, displayed row heights "+standard.ActualHeight+" / "+measured+", plan shortcut, invalid rules and path keep draft and history\n");
        v.Navigate(4);click("AITab");
        var model=v.Find<TextBox>("ModelId");var provider=v.Find<ComboBox>("Provider");
        var key=v.Find<PasswordBox>("ApiKey");
        key.Password="dummy-qa-value";provider.SelectedIndex=1;
        if(!prompt()||provider.SelectedIndex!=0||v.Find<TextBlock>("ConfirmText").Text.Contains("dummy-qa-value"))
            throw new Exception("secret prompt");
        click("Cancel");
        if(key.SecurePassword.Length==0||!pending())throw new Exception("secret lost after cancel");
        provider.SelectedIndex=1;click("Discard");
        if(provider.SelectedIndex!=1||key.SecurePassword.Length!=0)throw new Exception("secret discard");
        model.Text="demo-model";provider.SelectedIndex=0;
        click("AboutTab");click("Discard");click("AITab");provider.SelectedIndex=1;
        if(model.Text!=Ai.Defaults[1])throw new Exception("stale background profile");
        model.Text="demo-gemini";provider.SelectedIndex=0;model.Text="invalid id";
        click("AboutTab");click("OK");
        if(!pending()||AiPreferences.Read().Profiles[1].Model!=""||model.Text!="invalid id")
            throw new Exception("partial AI save");
        model.Text="demo-openai";click("AboutTab");
        if(!v.Find<TextBlock>("ConfirmText").Text.Contains("Gemini API"))throw new Exception("hidden draft not listed");
        click("OK");
        var saved=AiPreferences.Read();
        if(saved.Profiles[1].Model!="demo-gemini"||saved.Profiles[0].Model!="demo-openai"||pending())throw new Exception("combined AI save");
        click("AITab");click("DefaultModel");provider.SelectedIndex=1;click("DefaultModel");provider.SelectedIndex=0;
        click("GeneralTab");click("OK");v.Navigate(1);click("Go");
        if(v.Find<Button>("Discard").Visibility!=Visibility.Collapsed || (string)v.Find<Button>("Cancel").Content!="取消")
            throw new Exception("stale discard button");
        click("Cancel");
        File.AppendAllText(log,"PASS unsaved AI profile drafts, provider switch with credential, error keeps unsaved changes, explicit save, no stale dialog actions\n");
    }
    static void WhileBusy(View v,string log){
        v.Navigate(1);v.HoldJob();
        Action<string> click=id=>{
            var b=v.Find<Button>(id);
            if(!b.IsEnabled)throw new Exception("disabled during analysis "+id);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        if(!v.Busy||!v.Find<Grid>("Body").IsEnabled||!v.Find<StackPanel>("Nav").IsEnabled)throw new Exception("analysis disabled app");
        v.Navigate(4);click("GeneralTab");
        v.Find<ComboBox>("Density").SelectedIndex=1;click("Go");
        if(Jobs.Settings.Density!=1 || !v.Busy)throw new Exception("unrelated setting blocked");
        v.Find<ComboBox>("Density").SelectedIndex=0;click("Go");
        click("AITab");click("Go");click("StorageTab");
        if(v.Find<TextBlock>("Heading").Text!="设置"||v.Find<StackPanel>("StoragePanel").Visibility!=Visibility.Visible)throw new Exception("settings did not open");
        System.Threading.Thread.Sleep(165);
        Render(v.Root,"working-settings",1150,770);
        click("RulesTab");click("Go");
        if(v.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("conflicting rule write");
        click("Cancel");v.Find<CheckBox>("Shaders").IsChecked=true;
        v.Navigate(3);click("OK");
        if(!v.Find<TextBlock>("ConfirmTitle").Text.Contains("分析目录")||v.Find<Button>("Discard").Visibility==Visibility.Visible)
            throw new Exception("save conflict should block navigation");
        click("Cancel");
        if(v.Find<TextBlock>("Heading").Text!="设置"||v.Find<CheckBox>("Shaders").IsChecked!=true)throw new Exception("busy draft lost");
        v.Navigate(3);click("Discard");v.Navigate(5);click("Back");click("Back");click("Forward");
        if(v.Find<TextBlock>("Heading").Text!="操作记录")throw new Exception("busy travel");
        v.Navigate(1);click("Import");
        if(!v.Find<TextBlock>("ConfirmTitle").Text.Contains("分析目录"))throw new Exception("conflict dialog");
        Render(v.Root,"analysis-conflict",1160,746);
        Render(v.Root,"conflict-wide",1920,1030);Render(v.Root,"conflict-small",960,635);
        click("Cancel");click("Go");click("Cancel");
        if(!v.Busy || v.Find<Border>("Shade").Visibility==Visibility.Visible)throw new Exception("wrong stop");
        v.Navigate(4);click("EngineTab");v.Find<TextBox>("ReportRoot").Text="do not reset";
        Click(v,"StopTask");
        if(v.Find<TextBlock>("Heading").Text!="设置" || v.Find<TextBox>("ReportRoot").Text!="do not reset" || v.Find<StackPanel>("EnginePanel").Visibility!=Visibility.Visible)throw new Exception("background completion changed page or edits");
        v.Find<TextBox>("ReportRoot").Text="";
        File.AppendAllText(log,"PASS navigation, search and unrelated settings during analysis, conflicting action dialog, cancellation leaves current settings draft alone\n");
    }
    static void TestModels(View v,string log){
        v.Navigate(4);Click(v,"AITab");
        var model=v.Find<TextBox>("ModelId");var service=v.Find<ComboBox>("Provider");
        var choices=v.Find<ListBox>("ModelList");var search=v.Find<TextBox>("ModelSearch");
        var refresh=v.Find<Button>("RefreshModels");
        Action wait=()=>{
            var end=DateTime.UtcNow.AddSeconds(6);
            while(v.Busy&&DateTime.UtcNow<end){v.Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));System.Threading.Thread.Sleep(6);}
            if(v.Busy)throw new Exception("model picker stalled");
        };
        v.FetchModels=(id,p,t)=>{
            System.Threading.Thread.Sleep(75);
            return new System.Collections.Generic.List<string>{id==0?"gpt-6.2-sol":"gemini-4-neon","demo-beta","demo-production","demo-preview","text-fast","text-reasoning","default-sandbox"};
        };
        service.SelectedIndex=0;model.Text="manual-before-refresh";
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));model.Text="manual-during-refresh";wait();
        if(model.Text!="manual-during-refresh" || choices.Items.Count!=7||choices.SelectedItem!=null)throw new Exception("list overwrote manual selection");
        Render(v.Root,"models-wide",1920,1030);Render(v.Root,"models-small",960,635);
        if(v.Find<ScrollViewer>("PrefsScroll").ScrollableHeight>2)throw new Exception("unexpected outer model list scrolling");
        search.Text="production";
        if(choices.Items.Count!=1||model.Text!="manual-during-refresh")throw new Exception("search changes input");
        choices.SelectedIndex=0;
        if(model.Text!="demo-production")throw new Exception("model choice not used");
        Click(v,"RefreshModels");
        if(model.Text!="demo-production")throw new Exception("refresh overwrote selection");
        service.SelectedIndex=1;
        if(model.Text!="gemini-4-neon")throw new Exception("selection crossed profiles");
        service.SelectedIndex=0;
        if(model.Text!="demo-production")throw new Exception("manual model lost on switch");
        refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        service.SelectedIndex=2;wait();
        if(model.Text!="deepseek-flash"||v.Find<Border>("ModelChoices").Visibility==Visibility.Visible)throw new Exception("late provider list");
        model.Text="alternative-manual-id";
        v.FetchModels=(id,p,t)=>{throw new IOException("测试服务不可用。");};
        Click(v,"RefreshModels");
        if(model.Text!="alternative-manual-id"||!model.IsEnabled||!v.Find<TextBlock>("CatalogState").Text.Contains("手填"))throw new Exception("manual entry unavailable offline");
        Click(v,"Go");
        if(AiPreferences.Read().Profiles[2].Model!="alternative-manual-id")throw new Exception("offline manual save");
        Click(v,"DefaultModel");Click(v,"Go");
        service.SelectedIndex=0;Click(v,"DefaultModel");Click(v,"Go");
        if(AiPreferences.Read().Current!=0||AiPreferences.Read().Profiles[0].Model!="")throw new Exception("restore default");
        File.AppendAllText(log,"PASS account list UI simulated refresh, input while waiting, list search, selection, profile drafts, late reply, failure with manual save, restore defaults\n");
    }
    static void ReviewTest(View v,string log){
        v.Navigate(4);Click(v,"AITab");
        var model=v.Find<TextBox>("ModelId");
        var service=v.Find<ComboBox>("Provider");
        for(int i=0;i<6;i++){
            service.SelectedIndex=i;
            if(model.Text!=Ai.Defaults[i])throw new Exception("default model");
        }
        service.SelectedIndex=1;
        v.Find<PasswordBox>("ApiKey").Password="FAKE-QA-ONLY";Click(v,"Go");
        if(AiPreferences.Read().Current!=1||File.ReadAllText(Store.FileOf("ai.json")).Contains("FAKE-QA-ONLY"))throw new Exception("secret saved in plain text");
        v.Find<CheckBox>("ClearSecret").IsChecked=true;Click(v,"Go");
        if(!String.IsNullOrEmpty(AiPreferences.Read().Profiles[1].Secret))throw new Exception("clear key");
        service.SelectedIndex=0;Click(v,"Go");
        v.Navigate(1);Click(v,"AIReview");
        if(v.Find<Button>("OK").IsEnabled || v.Find<ListBox>("Review").Items.Cast<string>().Any(x=>x.Contains("\\")||x.Contains("Demo")))throw new Exception("leaky preview");
        v.Find<CheckBox>("Acknowledge").IsChecked=true;
        v.Find<ComboBox>("ReviewProvider").SelectedIndex=4;
        if(v.Find<Button>("OK").IsEnabled||!v.Find<CheckBox>("Acknowledge").Content.ToString().Contains("空目录"))throw new Exception("cursor consent");
        Click(v,"Cancel");Click(v,"AIReview");
        Render(v.Root,"ai-preview",1140,744);
        if(v.Find<Button>("OK").IsEnabled)throw new Exception("stale review approval");
        v.Find<CheckBox>("Acknowledge").IsChecked=true;Click(v,"OK");
        var list=v.Find<DataGrid>("Table").Items.Cast<Entry>().ToList();
        if(list.Any(e=>e.Pick||String.IsNullOrEmpty(e.ReviewedBy)) || list.All(e=>e.Rank!=3))throw new Exception("AI applied unsafe result");
        Render(v.Root,"ai-results",1220,784);
        v.Navigate(3);v.Navigate(1);
        if(((Entry)v.Find<DataGrid>("Table").Items[0]).ReviewedBy==null)throw new Exception("session verdict lost");
        File.AppendAllText(log,"PASS six profile defaults, protected credentials, clear, preview, Cursor opt-in, ID mapping, retain local safeguards and no AI selection (stub output only)\n");
    }
    static void TestLocation(View v,string log){
        v.Navigate(4);Click(v,"StorageTab");
        string start=Store.Data;
        if(!Storage.Same(start,Storage.Default))throw new Exception("wrong test directory");
        string target=Path.Combine(Storage.Base,"副本 (QA)");
        v.Find<TextBox>("DataPath").Text=target;
        Click(v,"MoveData");
        if(Store.Data!=start||Directory.Exists(target)||v.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("premature move "+v.Find<TextBlock>("Status").Text);
        Render(v.Root,"storage-confirm",1140,755);
        Click(v,"Cancel");if(Directory.Exists(target))throw new Exception("migration created dir on cancel");
        v.Navigate(3);Click(v,"OK");
        if(v.Find<Button>("Discard").Visibility!=Visibility.Collapsed||!v.Find<TextBlock>("ConfirmTitle").Text.Contains("确认迁移")||
            Store.Data!=start||Directory.Exists(target))throw new Exception("leave bypassed migration confirmation");
        Click(v,"Cancel");
        if(v.Find<TextBox>("DataPath").Text!=target||v.Find<TextBlock>("Heading").Text!="设置")throw new Exception("lost pending location");
        v.Navigate(3);Click(v,"OK");Click(v,"OK");
        if(v.Find<TextBlock>("Heading").Text!="操作记录")throw new Exception("did not leave after migration");
        v.Navigate(4);
        if(!Storage.Same(Store.Data,target)||!File.Exists(Store.FileOf("ai.json"))||Jobs.Report.Items.Count==0)throw new Exception("migration did not copy reports");
        Storage.Select();
        Click(v,"ResetData");
        if(Store.Data!=target || v.Find<TextBox>("DataPath").Text!=Storage.Default || v.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("restore without confirmation");
        Click(v,"OK");Storage.Select();
        if(Store.Data!=start||Jobs.Report.Items.Count==0)throw new Exception("restore failed "+v.Find<TextBlock>("Status").Text);
        File.AppendAllText(log,"PASS typed data directory, preview, cancel, verified switch, restart and confirmed default restore\n");
    }
    static void Roundtrip(View v){
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(v.Root.Dispatcher));
        Scanner.LocalDir=Path.Combine(@"F:\Software\UserData\Builds\DiskTidy-Fixtures",Guid.NewGuid().ToString("N"),"MockProfile");
        string tmp=Path.Combine(Scanner.LocalDir,@"Temp\mock.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp));File.WriteAllText(tmp,"qa only");
        File.SetLastWriteTimeUtc(tmp,DateTime.UtcNow.AddDays(-2));
        v.Navigate(4);Click(v,"RulesTab");v.Find<CheckBox>("Shaders").IsChecked=true;Click(v,"Go");
        if(!Jobs.Settings.Shaders)throw new Exception("save settings");
        v.Navigate(0);Click(v,"Go");
        if(Jobs.Last.Items.Count!=1 || Jobs.Last.Items[0].Full!=tmp)throw new Exception("scan mock profile");
        Click(v,"SelectShown");Click(v,"Act");
        if(!File.Exists(tmp) || v.Find<RadioButton>("ToRecycle").IsChecked!=true)throw new Exception("default disposition");
        Click(v,"OK");
        if(v.Find<Button>("OK").IsEnabled || !File.Exists(tmp)||v.Find<DockPanel>("InputRow").Visibility!=Visibility.Collapsed)throw new Exception("unexpected recycle approval");
        Render(v.Root,"recycle",1050,710);
        v.Find<CheckBox>("Acknowledge").IsChecked=true;Click(v,"Cancel");
        v.Direct();
        if(v.Find<RadioButton>("ToPermanent").IsChecked!=true)throw new Exception("direct delete mode");
        Click(v,"OK");Render(v.Root,"delete",1050,710);
        if(v.Find<Button>("OK").IsEnabled || v.Find<Button>("BrowseScan").Visibility==Visibility.Visible)throw new Exception("unguarded direct delete");
        v.Find<TextBox>("Input").Text="删除";
        if(v.Find<Button>("OK").IsEnabled)throw new Exception("missing check");
        Click(v,"Cancel");
        Click(v,"Act");
        if(v.Find<RadioButton>("ToRecycle").IsChecked!=true)throw new Exception("remembered permanent mode");
        v.Find<RadioButton>("ToPermanent").IsChecked=true;Click(v,"OK");
        if(v.Find<Button>("OK").IsEnabled || v.Find<TextBox>("Input").Text!="" || v.Find<CheckBox>("Acknowledge").IsChecked==true)throw new Exception("stale confirmation");
        v.Find<CheckBox>("Acknowledge").IsChecked=true;v.Find<TextBox>("Input").Text="确认";
        if(v.Find<Button>("OK").IsEnabled)throw new Exception("wrong confirmation accepted");
        v.Find<TextBox>("Input").Text="删除";Click(v,"OK");
        if(File.Exists(tmp)||v.Find<DataGrid>("Table").Items.Count!=0)throw new Exception("delete "+v.Find<TextBlock>("Status").Text);
    }
    // Deny only this test process's HTTP requests. Windows networking is left intact.
    sealed class OfflineProxy:System.Net.IWebProxy {
        public int Attempts;
        public System.Net.ICredentials Credentials {get;set;}
        public Uri GetProxy(Uri uri){
            System.Threading.Interlocked.Increment(ref Attempts);
            throw new System.Net.WebException("QA offline",System.Net.WebExceptionStatus.ConnectFailure);
        }
        public bool IsBypassed(Uri uri){return false;}
    }
    static void TestOffline(View view,string dir){
        string staged=Path.Combine(dir,"Updates","qa-local-newer.dtu");
        if(!File.Exists(staged))return;
        string local=Program.Update("?");
        if(String.IsNullOrEmpty(local))throw new Exception("Expected a valid, locally staged newer version");
        var previous=System.Net.WebRequest.DefaultWebProxy;
        var offline=new OfflineProxy();
        try{
            System.Net.WebRequest.DefaultWebProxy=offline;
            view.Navigate(5);Click(view,"Go");
        }finally{System.Net.WebRequest.DefaultWebProxy=previous;}
        var record=Store.Read<UpdateRecord>(Store.FileOf("update-check.json"));
        if(offline.Attempts<1 || record==null || record.Source!="GitHub" || !record.Result.StartsWith("检查失败") ||
            view.Find<Border>("Shade").Visibility==Visibility.Visible || !File.Exists(staged) || Program.Update("?")!=local)
            throw new Exception("Offline check fell back to local data or offered an install");
        File.Move(staged,Path.Combine(dir,"verified-local-package.bin"));
        File.WriteAllText(Path.Combine(dir,"offline-check.txt"),"PASS local v"+local+" ignored offline / "+record.Result);
    }
    public static int ApplyLive(){
        string qa=Path.Combine(Store.Home,"QA");
        if(!AppDomain.CurrentDomain.BaseDirectory.StartsWith(qa+"\\",StringComparison.OrdinalIgnoreCase))return 8;
        Store.Data=Path.Combine(qa,"online-"+Guid.NewGuid().ToString("N"));Store.Init();
        var app=new Application();
        var view=new View();
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(view.Root.Dispatcher));
        TestOffline(view,AppDomain.CurrentDomain.BaseDirectory);
        view.Navigate(5);Click(view,"Go");
        string first=view.Find<TextBlock>("ReleaseCheck").Text;
        if(view.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("No release prompt: "+first);
        Click(view,"Cancel");
        if(view.Find<Border>("Shade").Visibility!=Visibility.Collapsed)throw new Exception("Cancel");
        view.Navigate(4);Click(view,"AboutTab");Click(view,"Update");
        if(view.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("No second release prompt");
        Click(view,"OK");
        string status=view.Find<TextBlock>("Status").Text;
        File.WriteAllText(Path.Combine(qa,"live-upgrade.txt"),first+"\r\n"+status);
        return status.Contains("已安装")?0:1;
    }
    public static int Feed(){
        var item=Remote.Check(System.Threading.CancellationToken.None);
        var bytes=Remote.Download(item,System.Threading.CancellationToken.None);
        string dir=Path.Combine(Store.Home,"QA","GitHub-"+item.version);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir,item.asset),bytes);
        File.WriteAllText(Path.Combine(dir,"check.txt"),"GitHub "+item.version+" "+item.sha256+" bytes="+bytes.Length);
        return 0;
    }
    static void StartupWithLargeReport(string log){
        const int count=8200;
        var sample=new Snapshot{Origin=@"F:\Demo",Time=Store.Now,AllDates=true,Seen=410000};
        long ticks=DateTime.UtcNow.AddDays(-8).Ticks;
        for(int i=0;i<count;i++)sample.Add(new Entry{Full=@"F:\Demo\Temp\QA"+i+".tmp",Kind=".tmp",Bytes=(count+1L-i)*1048576,Ticks=ticks});
        string prev=Store.Data;
        string fixture=Path.Combine(Storage.Base,"large");
        bool oldManaged=Storage.Managed;
        var oldCheck=Store.CheckLocation;
        try{
            Storage.Managed=false;Store.CheckLocation=null;
            Directory.CreateDirectory(fixture);Store.Data=fixture;
            Store.Write(Store.FileOf("options.json"),new Options{Landing=1});
            Store.Write(Store.FileOf("report.json"),sample);
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Application.Current.Dispatcher));
            var sw=System.Diagnostics.Stopwatch.StartNew();
            var v=new View();
            if(v.Find<TextBlock>("Heading").Text!="WinDirStat")throw new Exception("large landing");
            v.Navigate(4);Click(v,"StorageTab");
            long switchTime=sw.ElapsedMilliseconds;
            if(v.Find<TextBlock>("Heading").Text!="设置")throw new Exception("settings blocked by read");
            v.Navigate(1);
            var table=v.Find<DataGrid>("Table");
            v.Find<TextBox>("Search").Text="QA8199.tmp";
            Action pump=()=>{v.Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));System.Threading.Thread.Sleep(8);};
            while(table.Items.Count!=1&&sw.ElapsedMilliseconds<20000)pump();
            if(table.Items.Count!=1||((Entry)table.Items[0]).Name!="QA8199.tmp")throw new Exception("background report lost typed filter");
            Click(v,"Reset");
            if(table.Items.Count!=count)throw new Exception("large report truncated");
            Click(v,"SelectShown");
            v.Find<TextBox>("Search").Text="QA1700";
            if(v.Find<Button>("Act").IsEnabled)throw new Exception("stale selection while filtering");
            while(table.Items.Count!=1&&sw.ElapsedMilliseconds<20000)pump();
            if(table.Items.Count!=1||((Entry)table.Items[0]).Name!="QA1700.tmp")throw new Exception("debounced search");
            v.Navigate(4);Click(v,"EngineTab");
            File.AppendAllText(log,"PASS "+count+" rows, settings opened during startup load in "+switchTime+" ms, pending filter retained, new search clears selection, total "+sw.ElapsedMilliseconds+" ms\n");
        }finally{Store.Data=prev;Storage.Managed=oldManaged;Store.CheckLocation=oldCheck;}
    }
    public static int Test(){
        var app=new Application();
        string qa=Path.Combine(Store.Home,"QA");
        var log=Path.Combine(qa,"ui-check.txt");
        File.WriteAllText(log,"UI tests\n");
        Storage.Base=Path.Combine(qa,"ui-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Storage.Base);Storage.Select();Store.Init();
        File.WriteAllText(Store.FileOf("options.json"),"{\"Day\":3,\"Dumps\":true,\"Hour\":17,\"Ignore\":\"\",\"LinkedTemps\":false,\"Period\":0,\"ReportRoot\":\"\",\"Shaders\":false,\"Temp\":true}",new UTF8Encoding(false));
        if(Jobs.Settings.Hour!=17 || Jobs.Settings.Day!=3 || Jobs.Settings.Density!=0 || Jobs.Settings.SearchDefault!=0 || Jobs.Settings.Landing!=0)throw new Exception("legacy settings");
        File.AppendAllText(log,"PASS 0.2.1 settings and new defaults\n");
        var s=new Snapshot{Origin="演示数据",Time="2026-12-29  09:00",Seen=3726,Skipped=4,AllDates=true};
        string[] names={"render-cache.tmp","example-app.dmp","setup_12486.tmp","session-backup.temp","preview_cache.tmp","cache_9273.tmp","task-27.tmp","tmp8f42.tmp"};
        for(int i=0;i<names.Length;i++){
            bool dump=i==1;
            s.Add(new Entry{Full=@"C:\Users\Demo\AppData\Local\"+(dump?@"CrashDumps\":@"Temp\")+names[i],Bytes=(long)(497*1048576.0/(1+i*1.25)),
                Ticks=DateTime.Today.AddDays(-i*5).AddHours(11).ToUniversalTime().Ticks,Created=DateTime.Today.AddDays(-i*5-20).ToUniversalTime().Ticks,Kind=dump?"崩溃转储":"临时文件"});
        }
        Store.Write(Store.FileOf("last.json"),s);
        var report=new Snapshot{Origin=@"F:\Demo",Time="2026-12-29  09:00",Seen=5218,Skipped=1,AllDates=true};
        string[] paths={@"Temp\export_86.tmp",@"Documents\年度项目记录.pdf",@"Downloads\illustration-pack.zip",@"App\GPUCache\cache.bin",@"CrashDumps\app.dmp",@"Downloads\app-setup.exe",@"Photos\西湖之行.mp4",@"Workspace\data.sqlite"};
        int n=0;
        foreach(string leaf in paths){
            report.Add(new Entry{Full=report.Origin+"\\"+leaf,Kind=Path.GetExtension(leaf),Bytes=(long)(675*1048576.0/(1+(n++)*0.65)),
                Ticks=DateTime.Today.AddDays(-n*6).AddHours(9).ToUniversalTime().Ticks});
        }
        Store.Write(Store.FileOf("report.json"),report);
        Store.Note("手动检查","3,726 个文件  ·  8 个候选");
        var view=new View();
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(view.Root.Dispatcher));
        Render(view.Root,"home",1120,730);
        var table=view.Find<DataGrid>("Table");
        if(table.Items.Count!=8)throw new Exception("UI rows");
        var first=(DataGridRow)table.ItemContainerGenerator.ContainerFromIndex(0);
        var presenter=table.Columns[0].GetCellContent(first);
        var toggle=(CheckBox)VisualTreeHelper.GetChild(presenter,0);
        toggle.IsChecked=true;
        view.Root.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
        if(!((Entry)table.Items[0]).Pick || !view.Find<Button>("Act").IsEnabled)throw new Exception("single selection");
        toggle.IsChecked=false;
        var select=view.Find<Button>("SelectShown");
        select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if(!view.Find<Button>("Act").IsEnabled)throw new Exception("selection");
        view.Find<Button>("Act").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Render(view.Root,"confirm",980,660);
        if(view.Find<Border>("Shade").Visibility!=Visibility.Visible)throw new Exception("confirmation");
        view.Find<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(view,"Act");Click(view,"OK");
        if(view.Find<ListBox>("Review").Items.Count!=8||!view.Find<TextBlock>("ConfirmTitle").Text.Contains("没有可处理"))throw new Exception("batch scope");
        Render(view.Root,"batch",1040,720);Click(view,"Cancel");
        Click(view,"ToggleFilters");
        view.Find<TextBox>("Search").Text=".dmp";
        if(table.Items.Count!=1 || view.Find<Button>("Act").IsEnabled)throw new Exception("filter");
        Click(view,"Reset");
        Click(view,"RangeTime");
        var range=view.Find<ComboBox>("Range");
        if(table.Items.Count!=1)throw new Exception("today");
        range.SelectedIndex=2;
        if(table.Items.Count!=2)throw new Exception("last week");
        Click(view,"SelectShown");
        view.Find<ComboBox>("DateField").SelectedIndex=1;
        if(table.Items.Count!=0 || view.Find<Button>("Act").IsEnabled)throw new Exception("created vs modified, reset selection");
        view.Find<ComboBox>("DateField").SelectedIndex=0;
        range.SelectedIndex=9;
        var a=view.Find<DatePicker>("StartDate");var b=view.Find<DatePicker>("EndDate");
        a.SelectedDate=DateTime.Today.AddDays(-25);b.SelectedDate=DateTime.Today.AddDays(-5);
        if(table.Items.Count!=5 || view.Find<TextBlock>("Value1").Text!=Store.Size(table.Items.Cast<Entry>().Sum(e=>e.Bytes)))throw new Exception("include both boundaries & recalculate size");
        Render(view.Root,"dates",1120,780);
        Render(view.Root,"minimum",945,610);
        a.SelectedDate=DateTime.Today;
        if(table.Items.Count!=0 || select.IsEnabled)throw new Exception("reversed dates");
        Click(view,"AnyTime");
        if(table.Items.Count!=8)throw new Exception("all dates");
        view.Find<TextBox>("Search").Text="rndcch";
        if(table.Items.Count!=1)throw new Exception("fuzzy");
        view.Find<ComboBox>("MatchMode").SelectedIndex=1;
        if(table.Items.Count!=0)throw new Exception("exact");
        view.Find<TextBox>("Search").Text="EXAMPLE-APP.dmp";
        if(table.Items.Count!=1)throw new Exception("exact case");
        Click(view,"Reset");
        view.Find<ComboBox>("SizeRange").SelectedIndex=4;
        if(table.Items.Count!=4)throw new Exception("size");
        view.Find<ComboBox>("Filter").SelectedItem="崩溃转储";
        if(table.Items.Count!=1)throw new Exception("combined category");
        Click(view,"Reset");
        if(table.Items.Count!=8 || view.Find<Button>("Act").IsEnabled)throw new Exception("reset");
        File.AppendAllText(log,"PASS all dates, presets, custom boundaries, invalid dates, creation/modification, fuzzy/exact, combined size/category, selection reset\n");
        view.Navigate(1);Click(view,"Go");
        Render(view.Root,"pick-folder",1152,735);
        view.Find<TextBox>("Input").Text=@"E:\Projects\设计稿与临时素材";
        Render(view.Root,"picked-folder",1152,735);
        Click(view,"Cancel");
        Click(view,"Clean");
        if(table.Items.Count!=2 || table.Items.Cast<Entry>().Any(e=>e.Rank!=1))throw new Exception("local recommendation filter");
        Click(view,"AllFiles");
        Render(view.Root,"desktop",1920,1030);Render(view.Root,"large",1536,824);
        if(view.Find<Grid>("Body").ActualWidth>1141)throw new Exception("content too wide");
        Render(view.Root,"small",960,635);
        if(view.Find<StackPanel>("BrandName").Visibility!=Visibility.Collapsed)throw new Exception("compact navigation");
        Click(view,"Sidebar");Render(view.Root,"sidebar-expanded",960,635);
        if(view.Find<StackPanel>("BrandName").Visibility!=Visibility.Visible)throw new Exception("sidebar toggle");
        foreach(int i in new[]{1,3,4,5}){
            view.Navigate(i);Render(view.Root,"page"+i,1000,705);
        }
        var sourceBtn=view.Find<Button>("ShowSource");
        if((string)sourceBtn.ToolTip!=Remote.Repo+"/tree/v"+Program.Version || sourceBtn.ActualWidth<90)
            throw new Exception("source link missing");
        File.AppendAllText(log,"PASS current version source URL and button layout. No browser launched.\n");
        string dist=Path.Combine(Store.Home,"Releases",Program.Version);
        Remote.TestManifest=File.ReadAllBytes(Path.Combine(dist,"latest.json"));
        var current=Remote.Verify(Remote.TestManifest);
        if(current.Newer || current.version!=Program.Version)throw new Exception("version compare");
        var wrong=Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Remote.TestManifest).Replace("DiskTidy.Windows","DiskFake.Windows"));
        bool fail=false;
        try{Remote.Verify(wrong);}catch(InvalidDataException){fail=true;}
        if(!fail)throw new Exception("unsigned manifest");
        var module=File.ReadAllBytes(Path.Combine(dist,current.asset));
        Remote.ValidateBytes(current,module);
        fail=false;module[101]^=1;
        try{Remote.ValidateBytes(current,module);}catch(InvalidDataException){fail=true;}
        if(!fail)throw new Exception("changed asset");
        Click(view,"Go");
        Remote.TestManifest=null;
        if(!File.Exists(Store.FileOf("update-check.json")) || view.Find<TextBlock>("ReleaseCheck").Text.IndexOf("已是最新版本")<0)throw new Exception("update check "+view.Find<TextBlock>("ReleaseCheck").Text+" / "+view.Find<TextBlock>("Status").Text);
        File.AppendAllText(log,"PASS manifest signature, version, byte count and SHA256; rejected changed manifest and asset\n");
        TestReleases(view,log);
        Click(view,"Back");
        if(view.Find<TextBlock>("Heading").Text!="设置")throw new Exception("back");
        Click(view,"Forward");
        if(view.Find<TextBlock>("Heading").Text!="更新日志")throw new Exception("forward");
        Click(view,"UpdateSettings");
        if(!view.Find<StackPanel>("AboutPanel").IsVisible && view.Find<StackPanel>("AboutPanel").Visibility!=Visibility.Visible)throw new Exception("about");
        foreach(var key in new[]{"General","Rules","Engine","AI","Storage","About"}){
            Click(view,key+"Tab");
            Render(view.Root,"settings-"+key,1120,760);
            if(key=="Storage"||key=="AI"){
                Render(view.Root,key+"-wide",1920,1030);Render(view.Root,key+"-small",960,635);
            }
        }
        TestUnsaved(log);TestRankings(log);
        WhileBusy(view,log);TestModels(view,log);ReviewTest(view,log);TestLocation(view,log);
        Click(view,"GeneralTab");
        view.Find<ComboBox>("Landing").SelectedIndex=3;
        view.Find<ComboBox>("Density").SelectedIndex=1;
        view.Find<ComboBox>("SearchDefault").SelectedIndex=1;
        Click(view,"Go");
        var again=new View();
        if(again.Find<TextBlock>("Heading").Text!="操作记录")throw new Exception("startup");
        again.Navigate(0);
        if(again.Find<DataGrid>("Table").RowHeight!=49 || again.Find<ComboBox>("MatchMode").SelectedIndex!=1)throw new Exception("preferences");
        Click(view,"Plan");
        if(view.Find<StackPanel>("RulesPanel").Visibility!=Visibility.Visible)throw new Exception("rule shortcut");
        File.AppendAllText(log,"PASS shell navigation, 6 settings sections, restart preferences, release history, update check\n");
        File.AppendAllText(log,"task state "+Schedule.State()+"\n");
        File.AppendAllText(log,"PASS 6 pages, select, confirmation, cancel and filter\n");
        foreach(int period in new[]{1,2}){
            var o=new Options{Period=period,Day=5,Hour=20};
            string xml=Schedule.Preview(o);
            if(!xml.Contains("--scan") || !xml.Contains(period==1?"ScheduleByDay":"ScheduleByWeek"))throw new Exception("task xml");
            File.WriteAllText(Path.Combine(qa,"schedule"+period+".xml"),xml);
            File.AppendAllText(log,"PASS scheduler definition "+period+" (not registered)\n");
        }
        StartupWithLargeReport(log);
        Reports.CheckChrome();
        Roundtrip(view);
        File.AppendAllText(log,"PASS settings, new file, recycle confirmation and Shift Delete, cancel, no carried-over consent, exact typed confirmation, permanent delete of QA-only file\n");
        return 0;
    }
}
}
