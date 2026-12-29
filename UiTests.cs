using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Text;
namespace DiskTidy {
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
                foreach(string name in new[]{"Back","Forward","Go","Minimize","Maximize","CloseApp"}){
                    var b=view.Find<Button>(name);
                    if(b.IsEnabled)VerifyHit(w,b,b.ActualWidth/2,b.ActualHeight/2,1);
                }
                VerifyHit(w,top,290,1,12);
                File.AppendAllText(log,"PASS 64 DIP, draggable caption, buttons, resize area\n");
                CheckFolders(w,view,log);
                Click(view,"Maximize");
                if(w.WindowState!=WindowState.Maximized)throw new Exception("maximize");
                w.UpdateLayout();
                File.AppendAllText(log,"Maximized "+w.ActualWidth+" x "+w.ActualHeight+" work "+SystemParameters.WorkArea+"\n");
                Click(view,"Maximize");if(w.WindowState!=WindowState.Normal)throw new Exception("restore");
                Click(view,"Minimize");if(w.WindowState!=WindowState.Minimized)throw new Exception("minimize");
                w.WindowState=WindowState.Normal;
                Click(view,"CloseApp");if(w.IsVisible)throw new Exception("close");
                File.AppendAllText(log,"PASS maximize, restore, minimize, close\n");
                code=0;
            }catch(Exception err){File.AppendAllText(log,err.ToString());w.Close();}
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
    static void Roundtrip(View v){
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(v.Root.Dispatcher));
        Scanner.LocalDir=Path.Combine(@"F:\Software\UserData\DiskTidy\QA",Path.GetFileName(Store.Data),"MockProfile");
        string tmp=Path.Combine(Scanner.LocalDir,@"Temp\mock.tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp));
        File.WriteAllText(tmp,"qa only");
        File.SetCreationTimeUtc(tmp,DateTime.UtcNow);
        File.SetLastWriteTimeUtc(tmp,DateTime.UtcNow);
        v.Navigate(4);Click(v,"RulesTab");v.Find<CheckBox>("Shaders").IsChecked=true;Click(v,"Go");
        if(!Jobs.Settings.Shaders)throw new Exception("save settings");
        for(int n=0;n<2;n++){
            v.Navigate(0);Click(v,"Go");
            if(Jobs.Last.Items.Count!=1 || Jobs.Last.Items[0].Full!=tmp)throw new Exception("scan mock profile");
            Click(v,"SelectShown");Click(v,"Act");
            if(!File.Exists(tmp))throw new Exception("action ran before review");
            Click(v,"OK");
            if(v.Find<Button>("OK").IsEnabled || !File.Exists(tmp))throw new Exception("unexpected approval");
            v.Find<Button>("OK").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(!File.Exists(tmp))throw new Exception("repeat click bypass");
            v.Find<CheckBox>("Acknowledge").IsChecked=true;
            Click(v,"Cancel");
            if(!File.Exists(tmp))throw new Exception("cancel changed file");
            Click(v,"Act");Click(v,"OK");
            if(v.Find<Button>("OK").IsEnabled || v.Find<CheckBox>("Acknowledge").IsChecked==true)throw new Exception("remembered quarantine approval");
            v.Find<CheckBox>("Acknowledge").IsChecked=true;
            Click(v,"OK");
            if(File.Exists(tmp))throw new Exception("isolation "+v.Find<TextBlock>("Status").Text);
            v=new View();v.Navigate(2);
            if(v.Find<DataGrid>("Table").Items.Count!=1)throw new Exception("reopen bin");
            Click(v,"SelectShown");Click(v,n==0?"Act":"Second");
            if(n==1){
                Click(v,"OK");
                if(v.Find<Button>("OK").IsEnabled || v.Find<Button>("BrowseScan").Visibility==Visibility.Visible)throw new Exception("unguarded purge");
                v.Find<TextBox>("Input").Text="删除";
                if(v.Find<Button>("OK").IsEnabled)throw new Exception("missing check");
                v.Find<CheckBox>("Acknowledge").IsChecked=true;
                Click(v,"Cancel");
                int damaged;
                if(Quarantine.List(out damaged).Count!=1)throw new Exception("cancelled purge");
                Click(v,"Second");Click(v,"OK");
                if(v.Find<Button>("OK").IsEnabled || v.Find<TextBox>("Input").Text!="" || v.Find<CheckBox>("Acknowledge").IsChecked==true)
                    throw new Exception("remembered purge");
                v.Find<CheckBox>("Acknowledge").IsChecked=true;
                v.Find<TextBox>("Input").Text="移除";
                if(v.Find<Button>("OK").IsEnabled)throw new Exception("wrong confirmation accepted");
                v.Find<TextBox>("Input").Text="";
                Render(v.Root,"delete",1024,700);
                v.Find<TextBox>("Input").Text="删除";
            }
            Click(v,"OK");
            if(File.Exists(tmp)!=(n==0)||v.Find<DataGrid>("Table").Items.Count!=0)throw new Exception("restore or purge "+v.Find<TextBlock>("Status").Text);
        }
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
    public static int Test(){
        var app=new Application();
        string qa=Path.Combine(Store.Home,"QA");
        var log=Path.Combine(qa,"ui-check.txt");
        File.WriteAllText(log,"UI tests\n");
        Store.Data=Path.Combine(qa,"ui-"+Guid.NewGuid().ToString("N"));Store.Init();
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
        Store.Write(Store.FileOf("report.json"),s);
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
        if(view.Find<Button>("OK").IsEnabled || view.Find<ListBox>("Review").Items.Count!=8)throw new Exception("batch scope");
        Render(view.Root,"batch",1040,720);
        Click(view,"Cancel");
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
        for(int i=1;i<=5;i++){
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
        Click(view,"Back");
        if(view.Find<TextBlock>("Heading").Text!="设置")throw new Exception("back");
        Click(view,"Forward");
        if(view.Find<TextBlock>("Heading").Text!="更新日志")throw new Exception("forward");
        Click(view,"UpdateSettings");
        if(!view.Find<StackPanel>("AboutPanel").IsVisible && view.Find<StackPanel>("AboutPanel").Visibility!=Visibility.Visible)throw new Exception("about");
        foreach(var key in new[]{"General","Rules","Engine","Storage","About"}){
            Click(view,key+"Tab");
            Render(view.Root,"settings-"+key,1120,760);
        }
        Click(view,"StorageTab");Click(view,"ShowBin");
        if(view.Find<TextBlock>("Heading").Text!="拾空回收站")throw new Exception("bin page");
        Click(view,"BinDetails");Click(view,"GeneralTab");
        view.Find<ComboBox>("Landing").SelectedIndex=3;
        view.Find<ComboBox>("Density").SelectedIndex=1;
        view.Find<ComboBox>("SearchDefault").SelectedIndex=1;
        Click(view,"Go");
        var again=new View();
        if(again.Find<TextBlock>("Heading").Text!="操作记录")throw new Exception("startup");
        again.Navigate(0);
        if(again.Find<DataGrid>("Table").RowHeight!=43 || again.Find<ComboBox>("MatchMode").SelectedIndex!=1)throw new Exception("preferences");
        Click(view,"Plan");
        if(view.Find<StackPanel>("RulesPanel").Visibility!=Visibility.Visible)throw new Exception("rule shortcut");
        File.AppendAllText(log,"PASS shell navigation, 5 settings sections, restart preferences, release history, update check, bin explanation\n");
        File.AppendAllText(log,"task state "+Schedule.State()+"\n");
        File.AppendAllText(log,"PASS 6 pages, select, confirmation, cancel and filter\n");
        foreach(int period in new[]{1,2}){
            var o=new Options{Period=period,Day=5,Hour=20};
            string xml=Schedule.Preview(o);
            if(!xml.Contains("--scan") || !xml.Contains(period==1?"ScheduleByDay":"ScheduleByWeek"))throw new Exception("task xml");
            File.WriteAllText(Path.Combine(qa,"schedule"+period+".xml"),xml);
            File.AppendAllText(log,"PASS scheduler definition "+period+" (not registered)\n");
        }
        Reports.CheckChrome();
        Roundtrip(view);
        File.AppendAllText(log,"PASS settings, new file, two-stage quarantine and purge, cancel, repeated clicks, no stale consent, wrong input, restore (QA only)\n");
        return 0;
    }
}
}
