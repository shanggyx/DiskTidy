using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using DiskTidy;
class Checks {
    static string output;
    static void Log(string s){File.AppendAllText(output,s+"\r\n",Encoding.UTF8);}
    static void Assert(bool yes,string label){if(!yes)throw new Exception("FAIL "+label); Log("PASS "+label);}
    static void Block(Action act,string label){
        try{act();}catch(Exception ex){Log("PASS "+label+" / "+ex.Message);return;}
        throw new Exception("FAIL "+label);
    }
    static void Fixture(string p,int age){
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        File.WriteAllText(p,"test-only,拾空");
        File.SetCreationTimeUtc(p,DateTime.UtcNow.AddDays(-age));
        File.SetLastWriteTimeUtc(p,DateTime.UtcNow.AddDays(-age));
    }
    static void TestStorage(string root){
        Storage.Base=Path.Combine(root,"test-storage");
        Directory.CreateDirectory(Storage.Base);
        Storage.Select();Store.Init();
        Store.Write(Store.FileOf("options.json"),new Options{Density=1});
        Store.Write(Store.FileOf("last.json"),new Snapshot{Origin="test report",Seen=199});
        Store.Write(Store.FileOf("ai.json"),new Record{Detail="encrypted-fixture"});
        string source=Store.Data,target=Path.Combine(root,"自定义 路径"),other=Path.Combine(root,"occupied");
        Directory.CreateDirectory(other);File.WriteAllText(Path.Combine(other,"unrelated.txt"),"private");
        Block(()=>Storage.Plan(other),"reject non-empty destination");
        Block(()=>Storage.Plan(Path.Combine(source,"overlap")),"reject overlapping destination");
        var plan=Storage.Plan(target);
        Assert(!Directory.Exists(target) && Store.Data==source,"preview does not move anything");
        Storage.SimulateFailure=true;
        Block(()=>Storage.Transfer(plan,Log),"migration rollback");
        Assert(Store.Data==source && Jobs.Last.Seen==199 && Jobs.Settings.Density==1 && !File.Exists(Path.Combine(target,"options.json")),"failure preserves data and path");
        Storage.SimulateFailure=false;
        var earlier=Storage.Plan(target);
        Store.Write(Store.FileOf("last.json"),new Snapshot{Seen=22002});
        Block(()=>Storage.Transfer(earlier,Log),"stale migration plan");
        var guarded=Storage.Plan(target);
        string file=Store.FileOf("last.json");
        var stamp=File.GetLastWriteTimeUtc(file);
        var bytes=File.ReadAllBytes(file);
        File.WriteAllText(file,Encoding.UTF8.GetString(bytes).Replace("22002","33003"),new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(file,stamp);
        Block(()=>Storage.Transfer(guarded,Log),"reject changed report even if size and time match");
        File.WriteAllBytes(file,bytes);
        Storage.Transfer(Storage.Plan(target),Log);
        Storage.Select();
        Assert(Store.Data==target && Jobs.Last.Seen==22002 && Jobs.Settings.Density==1 && Store.Read<Record>(Store.FileOf("ai.json")).Detail=="encrypted-fixture","copy, verify, restart from custom directory");
        Store.Data=source;
        Block(()=>Store.Write(Store.FileOf("options.json"),new Options()),"stale window cannot recreate settings in old directory");
        Storage.Select();
        Directory.Move(target,target+".offline");
        Block(()=>Storage.Select(),"offline location has no empty fallback");
        Directory.Move(target+".offline",target);
        Storage.Transfer(Storage.Plan(Storage.Default),Log);Storage.Select();
        Assert(Store.Data==source && Jobs.Last.Seen==22002,"restore default location");
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint id);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr obj,int index,StringBuilder name,int len,out int needed);
    static int ShellTest(string desktop){
        var buf=new StringBuilder(512);int needed;
        if(!desktop.StartsWith("DiskTidyWindowQA_")||
           !GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,buf,1024,out needed)||buf.ToString()!=desktop)return 8;
        string dir=Path.Combine(@"F:\Software\UserData\Builds\DiskTidy-Fixtures",Guid.NewGuid().ToString("N"));
        var path=Path.Combine(dir,"DiskTidy-QA-"+Guid.NewGuid().ToString("N")+".tmp");
        string marker=Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(dir);File.WriteAllText(path,marker);
        var f=new FileInfo(path);
        var test=new Entry{Full=path,Kind=".tmp",Bytes=f.Length,Ticks=f.LastWriteTimeUtc.Ticks,Created=f.CreationTimeUtc.Ticks};
        Recycling.RestoreFixture=path;
        var e=FileActions.Prepare(test,new Options(),dir);
        FileActions.Execute(e,new Options(),dir,false);
        Assert(Recycling.VerifiedReceipt && File.Exists(path)&&File.ReadAllText(path)==marker,"Windows Recycle Bin receipt and exact fixture restore on private desktop");
        return 0;
    }
    [STAThread] static int Main(string[] args) {
        string qa=Path.Combine(Store.Home,"QA");
        output=Path.Combine(qa,"checks.txt");
        if(args.Length==2 && args[0]=="--qa-window"){
            try{return ShellTest(args[1]);}catch(Exception ex){Log("SHELL ERROR "+ex);return 10;}
        }
        File.WriteAllText(output,"",Encoding.UTF8);
        try{
            var work=Path.Combine(@"F:\Software\UserData\Builds\DiskTidy-Fixtures",Guid.NewGuid().ToString("N"));
            Scanner.LocalDir=Path.Combine(work,"input");Store.Data=Path.Combine(work,"state");Store.Init();
            var old=Path.Combine(Scanner.LocalDir,@"Temp\DiskTidy-QA-文件.tmp");
            var other=Path.Combine(Scanner.LocalDir,@"Temp\other.temp");
            Fixture(old,32);Fixture(other,24);
            Fixture(Path.Combine(Scanner.LocalDir,@"Temp\keep.tmp"),0);
            Fixture(Path.Combine(Scanner.LocalDir,@"Temp\keep.zip"),40);
            Fixture(Path.Combine(Scanner.LocalDir,@"Temp\ignore\keep.tmp"),40);
            Fixture(Path.Combine(Scanner.LocalDir,@"CrashDumps\one.dmp"),36);
            Fixture(Path.Combine(Scanner.LocalDir,@"D3DSCache\one.bin"),16);
            var opt=new Options{Ignore=Path.Combine(Scanner.LocalDir,@"Temp\ignore")};
            opt.Validate();
            Store.Write(Store.FileOf("options.json"),opt);
            opt=Store.Read<Options>(Store.FileOf("options.json"));
            var token=CancellationToken.None;
            var result=Scanner.Scan(opt,token,s=>{});
            var many=new Snapshot();
            for(int i=0;i<10005;i++)many.Add(new Entry{Bytes=i+1,Full=i.ToString()});
            many.Sort();
            Assert(many.Items.Count==10005 && many.Items.Last().Bytes==1,"no hidden cutoff on candidates");
            Assert(result.Matched==4 && result.Items.Any(x=>x.Name=="keep.tmp") && result.Seen==5,"all dates including today, extension, exclusion, opt-in cache");
            var item=result.Items.Single(e=>e.Full==old);
            item.Pick=true;
            Store.Write(Store.FileOf("last.json"),result);
            Assert(!Store.Read<Snapshot>(Store.FileOf("last.json")).Items.Single(e=>e.Full==old).Pick,"no persisted selection");
            item.Pick=false;
            var changed=result.Items.Single(e=>e.Full==other);
            File.AppendAllText(other,"changed");
            Block(()=>FileActions.Prepare(changed,opt,null),"reject changed");
            using(var f=File.Open(old,FileMode.Open,FileAccess.Read,FileShare.None))
                Block(()=>FileActions.Prepare(item,opt,null),"reject locked");
            var prepared=FileActions.Prepare(item,opt,null);
            Assert(!String.IsNullOrEmpty(prepared.FileKey),"capture stable file identity");
            var sink=new Recycling.Guard();
            Assert(sink.PreDeleteItem(0,IntPtr.Zero)<0 && !sink.Recycled,"shell cannot fall back to direct deletion");
            var original=File.ReadAllText(old);
            var birth=File.GetCreationTimeUtc(old);var written=File.GetLastWriteTimeUtc(old);
            File.Move(old,old+".qa-original");
            File.WriteAllText(old,original);File.SetCreationTimeUtc(old,birth);File.SetLastWriteTimeUtc(old,written);
            Block(()=>FileActions.Execute(prepared,opt,null,true),"replacement with same bytes/timestamp rejected");
            Assert(File.Exists(old),"unchanged on stale approval");
            var reportEntry=new Entry{Full=old,Kind=".tmp",Bytes=new FileInfo(old).Length,Ticks=written.Ticks-written.Ticks%TimeSpan.TicksPerSecond};
            Block(()=>FileActions.Prepare(reportEntry,opt,Store.Data),"outside live scan root");
            var fromReport=FileActions.Prepare(reportEntry,opt,Scanner.LocalDir);
            FileActions.Execute(fromReport,opt,Scanner.LocalDir,true);
            Assert(!File.Exists(old),"permanent delete applies only to actual QA file");
            Block(()=>Scanner.LinkedRule(Store.Home),"protect app data");
            var linkedPath=Path.Combine(work,"linkTemp");
            var oldTemp=Path.Combine(linkedPath,"old,临时.tmp");
            Fixture(oldTemp,28);Fixture(Path.Combine(linkedPath,"young.tmp"),1);
            Fixture(Path.Combine(linkedPath,"keep.docx"),25);
            var extra=new Options{ReportRoot=linkedPath,LinkedTemps=true};
            extra.Validate();
            Block(()=>Scanner.LinkedRule(@"F:\"),"reject whole disk");
            Store.Write(Store.FileOf("options.json"),extra);
            var combined=Jobs.Run(false,token,Log);
            if(combined.Warning!="")throw new Exception(combined.Warning);
            var check=combined.Items.Single(e=>e.Full==oldTemp);
            Assert(combined.Items.Count(e=>e.Kind=="联动临时文件")==2 && combined.Items.Any(e=>e.Name=="young.tmp"),"linked scan covers all dates");
            Block(()=>FileActions.Prepare(check,opt,null),"disabled link rule");
            var linkedCheck=FileActions.Prepare(check,extra,null);
            Block(()=>FileActions.Execute(linkedCheck,opt,null,true),"rule changed after approval");
            Assert(File.Exists(oldTemp),"kept after rule change");
            string large=Path.Combine(Scanner.LocalDir,"含,逗号.bin");File.WriteAllBytes(large,new byte[1048578]);
            try{
                var live=Reports.Live(Scanner.LocalDir,token,Log);
                Assert(live.Items.Any(e=>e.Full==large&&e.Bytes==1048578),"isolated WinDirStat export");
            }catch(Exception ex){Log("EXPORT ERROR "+ex);throw;}
            var samples=Environment.GetEnvironmentVariable("DISKTIDY_QA_CSV");
            foreach(string path in Directory.Exists(samples)?Directory.GetFiles(samples,"WinDirStat-*.csv"):new string[0]){
                var sw=Stopwatch.StartNew();
                var report=Reports.ReadCsv(path,token,s=>{});
                Log(report.Origin+" / files="+report.Seen+" / >=1MiB="+report.Matched+" / skipped="+report.Skipped+" / ms="+sw.ElapsedMilliseconds);
                Store.Write(Store.FileOf("sample-report.json"),report);
                var reopened=Store.Read<Snapshot>(Store.FileOf("sample-report.json"));
                Assert(reopened.Items.Count==report.Matched && reopened.AllDates,"persist full report");
                Assert(report.Seen>0&&report.Items.Count==report.Matched && report.Items.Count>300&&report.Items[0].Bytes>=report.Items.Last().Bytes,"real CSV no top-300 cut");
            }
            TestStorage(work);
            Reports.CheckChrome();
            Log("DONE");
            return 0;
        }catch(Exception ex){Log(ex.ToString());return 1;}
    }
}
