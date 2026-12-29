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
    [STAThread] static int Main(string[] args) {
        string qa=Path.Combine(Store.Home,"QA");
        output=Path.Combine(qa,"checks.txt");File.WriteAllText(output,"",Encoding.UTF8);
        try{
            var work=Path.Combine(@"F:\Software\UserData\DiskTidy\QA",Guid.NewGuid().ToString("N"));
            Scanner.LocalDir=Path.Combine(work,"input");Store.Data=Path.Combine(work,"state");Store.Init();
            var old=Path.Combine(Scanner.LocalDir,@"Temp\old,文件.tmp");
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
            Block(()=>Quarantine.Move(changed,opt),"reject changed");
            using(var f=File.Open(old,FileMode.Open,FileAccess.Read,FileShare.None))
                Block(()=>Quarantine.Move(item,opt),"reject locked");
            var savedContent=File.ReadAllText(old);
            Quarantine.Move(item,opt);
            int damaged;
            var history=Quarantine.List(out damaged);
            Assert(!File.Exists(old)&&damaged==0&&history.Count==1,"quarantine");
            Fixture(old,0);
            Block(()=>Quarantine.Finish(history[0],true),"no overwrite");
            // Only test-created fixtures in a unique QA directory.
            File.Move(old,old+".conflict");
            Quarantine.Finish(history[0],true);
            Assert(File.ReadAllText(old)==savedContent && Quarantine.List(out damaged).Count==0,"restore content");
            Assert(File.GetCreationTimeUtc(old).Ticks==item.Created && File.GetLastWriteTimeUtc(old).Ticks==item.Ticks,"restore timestamps");
            item=Scanner.Scan(opt,token,s=>{}).Items.Single(e=>e.Full==old);
            Quarantine.Move(item,opt);
            Quarantine.Finish(Quarantine.List(out damaged).Single(),false);
            Assert(!File.Exists(old)&&Quarantine.List(out damaged).Count==0,"purge isolated file");
            Block(()=>Scanner.LinkedRule(work),"protect app data");
            var linkedPath=Path.Combine(@"F:\Software\UserData\Builds\DiskTidy-Fixtures",Path.GetFileName(work));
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
            Block(()=>Quarantine.Move(check,opt),"disabled link rule");
            Quarantine.Move(check,extra);
            Quarantine.Finish(Quarantine.List(out damaged).Single(),true);
            Assert(File.Exists(oldTemp),"restore linked .tmp after rule change");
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
            Log("DONE");
            return 0;
        }catch(Exception ex){Log(ex.ToString());return 1;}
    }
}
