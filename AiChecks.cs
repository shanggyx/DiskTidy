using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using DiskTidy;

internal static class AiChecks {
    static void Require(bool ok,string why){if(!ok)throw new Exception(why);}
    static Entry Sample(string name,long mb,int age){
        return new Entry{Full=name,Bytes=1048576*mb,Ticks=DateTime.UtcNow.AddDays(-age).Ticks,Kind=Path.GetExtension(name)};
    }
    static List<Entry> Fiction(){
        var items=new List<Entry>{
            Sample(@"D:\Demo\Temp\test-alpha.tmp",80,43),
            Sample(@"D:\Demo\Downloads\test-beta.zip",175,3),
            Sample(@"D:\Demo\Documents\test-gamma.docx",6,2)};
        foreach(var e in items)Advice.Classify(e,new string[0]);
        return items;
    }
    const string Demo="{\"items\":[{\"id\":3,\"decision\":\"keep\",\"reason\":\"文档可能是原件\"},{\"id\":1,\"decision\":\"clean\",\"reason\":\"可重建的临时项目\"},{\"id\":2,\"decision\":\"review\",\"reason\":\"检查压缩包是否另有副本\"}]}";
    static void Offline(){
        Require(Ai.Defaults.Take(3).SequenceEqual(new[]{"gpt-6.2-sol","gemini-4-neon","deepseek-flash"}),"verified model IDs");
        var items=Fiction();
        string next;
        var listing=Ai.ReadModels(0,@"{""data"":[{""id"":""gpt-6.2-sol""},{""id"":""gpt-6.2-sol""},{""id"":""-bad""}]}",out next);
        Require(listing.SequenceEqual(new[]{"gpt-6.2-sol"})&&next==null,"GPT model ids");
        listing=Ai.ReadModels(1,@"{""models"":[{""name"":""models/gemini-4-neon"",""supportedGenerationMethods"":[""generateContent""]},{""name"":""models/embed"",""supportedGenerationMethods"":[""embedContent""]}],""nextPageToken"":""a+b&c""}",out next);
        Require(listing.SequenceEqual(new[]{"gemini-4-neon"}) && Ai.CatalogEndpoint(1,next).EndsWith("a%2Bb%26c"),"Gemini text models and safe paging");
        Require(Ai.ReadModels(2,@"{""data"":[{""id"":""deepseek-flash""}]}",out next).Count==1,"DeepSeek models");
        Require(Ai.ReadModels(3,@"{""models"":[{""slug"":""x"",""visibility"":""list""},{""slug"":""hide"",""visibility"":""hide""}]}",out next).SequenceEqual(new[]{"x"}),"Codex visible entries");
        Require(Ai.ReadModels(4,"Available models\nAuto - Auto\n -one - Unsafe\n",out next).SequenceEqual(new[]{"Auto"}),"Cursor entries");
        Require(Ai.ReadModels(5,"id\tName\ngemini-4-neon-high\tGemini Neon\n",out next).SequenceEqual(new[]{"gemini-4-neon-high"}),"Antigravity entries");
        string[] lines=Ai.Summary(items);
        string prompt=Ai.Prompt(lines);
        Require(!prompt.Contains("Demo")&&!prompt.Contains("D:\\")&&!prompt.Contains("test-"),"path and basename redaction");
        Require(items[0].Rank==1 && items[1].Rank==2 && items[2].Rank==3,"three risk levels");
        Require(Ai.Parse(Demo,3).First().id==1,"map unordered response by number");
        foreach(string error in new[]{Demo.Replace("\"id\":2","\"id\":1"),"{}",Demo.Replace("\"id\":2","\"id\":4"),Demo.Replace("review","purge"),"not json"}){
            bool rejected=false;try{Ai.Parse(error,3);}catch(IOException){rejected=true;}
            Require(rejected,"fail closed malformed response");
        }
        var frames=new object[]{
            new {output=new[]{new {type="message",content=new[]{new {type="output_text",text=Demo}}}}},
            new {candidates=new[]{new {content=new {parts=new[]{new {text=Demo}}}}}},
            new {choices=new[]{new {message=new {content=Demo}}}}};
        for(int i=0;i<3;i++){
            var body=Ai.Json().Serialize(Ai.RequestData(i,Ai.Defaults[i],prompt));
            Require(body.Contains("items")&&!body.Contains("test-alpha"),"only coarse metadata");
            Require(Ai.Parse(Ai.Decode(i,Ai.Json().Serialize(frames[i])),3).Count==3,"decode provider");
            var encrypted=Ai.Protect(i,"FAKE-QA-SAMPLE-ONLY");
            Require(encrypted!=""&&!encrypted.Contains("FAKE"),"DPAPI");
        }
        Advice.Apply(items[2],1,"QA","test");
        Require(items[2].Rank==3 && !items[2].Pick,"AI cannot mark originals safe or select files");
        var sensitive=Sample(@"D:\Demo\.ssh\config",4,180);
        Advice.Classify(sensitive,new string[0]);
        Require(sensitive.Protected && sensitive.Rank==3,"sensitive paths protected");
        var fresh=Sample(@"D:\Demo\Temp\new.tmp",2,0);
        Advice.Classify(fresh,new string[0]);
        Require(fresh.Rank==2,"recent temp caution");
        var other=Sample(@"D:\Demo\Temp\ignored.tmp",2,500);
        Advice.Classify(other,new[]{@"D:\Demo\Temp"});
        Require(other.Protected,"ignore protected");
        var bad=new AiProfile{Model="-force"};
        bool invalid=false;try{Ai.Model(4,bad);}catch(IOException){invalid=true;}
        Require(invalid,"reject CLI switches in model IDs");
        foreach(int i in Enumerable.Range(0,6)){
            bool cancelled=false;
            try{Ai.Review(i,new AiProfile(),lines,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
            Require(cancelled,"cancel before dispatch");
        }
    }
    [STAThread] static int Main(string[] args){
        var qa=Path.Combine(Store.Home,"QA");
        Directory.CreateDirectory(qa);
        var log=Path.Combine(qa,"ai-offline.txt");
        try{
            Offline();
            if(args.Length==0){
                File.WriteAllText(log,"PASS deterministic ranks, protected paths, redaction, 3 API request/response types, 6 cancellations, malformed replies, DPAPI, no implicit selection.\n");
                return 0;
            }
            if(args.Length==1&&args[0]=="--catalog-only"){
                log=Path.Combine(qa,"model-list-check.txt");
                File.WriteAllText(log,"Read-only catalogs\n");int failed=0;
                for(int i=0;i<6;i++){
                    try{
                        var list=Ai.ListModels(i,new AiProfile(),CancellationToken.None);
                        Require(i>=3||list.Contains(Ai.Defaults[i]),"default absent");
                        File.AppendAllText(log,"PASS "+Ai.Names[i]+"  "+list.Count+" entries"+(i<3?"  "+Ai.Defaults[i]:"")+"\n");
                    }catch(Exception e){
                        File.AppendAllText(log,"FAIL "+Ai.Names[i]+"  "+e.GetType().Name+" "+(e is IOException?e.Message:"unavailable")+"\n");failed++;
                    }
                }
                return failed;
            }
            if(args.Length!=3 || args[0]!="--live-synthetic" || !System.Text.RegularExpressions.Regex.IsMatch(args[2],@"^[a-zA-Z0-9-]{4,24}$"))return 2;
            int id=Int32.Parse(args[1]);if(id<0||id>5)return 2;
            log=Path.Combine(qa,"ai-once-"+args[2]+"-"+id+".txt");
            if(File.Exists(log))return 7;
            using(var guard=new FileStream(log,FileMode.CreateNew,FileAccess.Write,FileShare.Read)){}
            var profile=new AiProfile();
            string[] preview=Ai.Summary(Fiction());
            File.AppendAllText(log,Ai.Names[id]+"  "+Ai.Model(id,profile)+"\n"+String.Join("\n",preview)+"\n");
            var result=Ai.Review(id,profile,preview,CancellationToken.None,id==4);
            foreach(var r in result)File.AppendAllText(log,r.id+"  "+r.decision+"  "+r.reason+"\n");
            File.AppendAllText(log,"PASS 3 responses from "+Ai.Names[id]+"\n");
            return 0;
        }catch(Exception ex){
            File.AppendAllText(log,"FAIL "+ex.GetType().Name+" "+(ex is IOException || args.Length==0 ? ex.Message:"unavailable")+"\n");
            return 1;
        }
    }
}
