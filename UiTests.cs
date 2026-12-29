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
public partial class View {
    internal void HoldJob(){
        Work("分析目录",(token,send)=>{
            send(@"WinDirStat   ·   F:\Demo\项目归档");
            if(!token.WaitHandle.WaitOne(30000))throw new Exception("held job did not cancel");
            token.ThrowIfCancellationRequested();return "";
        });
    }
    internal void Direct(){RemoveSelected(true);}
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
                CheckFolders(w,view,log);LiveFileTest(view,log);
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
        click("Cancel");v.Navigate(3);v.Navigate(5);click("Back");click("Back");click("Forward");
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
        Click(v,"MoveData");Click(v,"OK");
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
        WhileBusy(view,log);TestModels(view,log);ReviewTest(view,log);TestLocation(view,log);
        Click(view,"GeneralTab");
        view.Find<ComboBox>("Landing").SelectedIndex=2;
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
        File.AppendAllText(log,"PASS 5 pages, select, confirmation, cancel and filter\n");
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
