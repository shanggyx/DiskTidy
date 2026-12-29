using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace DiskTidy {
public partial class View {
    readonly Dictionary<string,Tuple<int,string,string>> reviews=new Dictionary<string,Tuple<int,string,string>>(StringComparer.OrdinalIgnoreCase);
    AiPreferences preference;
    int editing=-1;
    readonly string[] draftModels=new string[6],draftPrograms=new string[6];
    readonly List<string>[] catalog=new List<string>[6];
    CancellationTokenSource listing;
    bool writingEditor;
#if QA
    internal Func<int,AiProfile,CancellationToken,List<string>> FetchModels=Ai.ListModels;
#endif
    void WireReview(){
        try{preference=AiPreferences.Read();}
        catch{preference=new AiPreferences();Txt("ProviderState").Text="AI 设置损坏，请检查 ai.json。";}
        Combo("Provider").ItemsSource=Ai.Names;
        Combo("ReviewProvider").ItemsSource=Ai.Names;
        Combo("Provider").SelectionChanged+=(s,e)=>SelectService(Combo("Provider").SelectedIndex);
        Combo("ReviewProvider").SelectionChanged+=(s,e)=>ReviewInfo();
        Btn("DefaultModel").Click+=(s,e)=>{Box("ModelId").Text=Ai.Defaults[editing];Show("ModelChoices",false);};
        Btn("RefreshModels").Click+=(s,e)=>RefreshModels();
        Btn("OpenModels").Click+=(s,e)=>ToggleModels();
        Box("ModelSearch").TextChanged+=(s,e)=>FilterModels();
        Box("ModelId").TextChanged+=(s,e)=>{if(!writingEditor&&editing>=0&&listing==null&&catalog[editing]!=null)ModelCount();};
        Box("ModelId").PreviewKeyDown+=(s,e)=>{
            if(e.Key==System.Windows.Input.Key.Down){e.Handled=true;ToggleModels();}
        };
        Find<ListBox>("ModelList").SelectionChanged+=(s,e)=>{
            string choice=Find<ListBox>("ModelList").SelectedItem as string;
            if(choice==null||writingEditor)return;
            Box("ModelId").Text=choice;Box("ModelId").CaretIndex=choice.Length;
            Show("ModelChoices",false);Box("ModelId").Focus();
        };
        Find<StackPanel>("AIPanel").PreviewKeyDown+=(s,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape&&Find<Border>("ModelChoices").Visibility==Visibility.Visible){
                e.Handled=true;Show("ModelChoices",false);Box("ModelId").Focus();
            }
        };
        Check("ClearSecret").Checked+=(s,e)=>{Find<PasswordBox>("ApiKey").Clear();Find<PasswordBox>("ApiKey").IsEnabled=false;ResetCatalog();};
        Check("ClearSecret").Unchecked+=(s,e)=>{Find<PasswordBox>("ApiKey").IsEnabled=true;ResetCatalog();};
        Find<PasswordBox>("ApiKey").PasswordChanged+=(s,e)=>ResetCatalog();
        Box("CliPath").TextChanged+=(s,e)=>ResetCatalog();
        Combo("Provider").SelectedIndex=preference.Current;
        Btn("AIReview").Click+=(s,e)=>BeginReview();
    }
    void ResetCatalog(){
        if(writingEditor||editing<0)return;
        if(listing!=null)listing.Cancel();
        catalog[editing]=null;
        Show("ModelChoices",false);ModelCount();
    }
    void ModelCount(string message=null,bool warning=false){
        var list=catalog[editing];
        string hint=list==null?"可手填 ID，或刷新后从列表选择。":
            (editing>=3?"客户端返回 ":"账号返回 ")+list.Count+" 个模型，选择后再保存。";
        string entered=Box("ModelId").Text.Trim();
        if(list!=null&&entered!=""&&!list.Contains(entered))hint="共 "+list.Count+" 项。手填 ID 不在列表中，已保留当前输入。";
        Txt("CatalogState").Text=message??hint;
        Txt("CatalogState").Foreground=Color(warning?"#A34229":"#627687");
        Btn("OpenModels").ToolTip=list==null?"获取模型列表":"搜索并选择模型";
    }
    bool SecretEdited(){
        if(editing<0||editing>=3)return false;
        using(var password=Find<PasswordBox>("ApiKey").SecurePassword)
            return password.Length>0 || Check("ClearSecret").IsChecked==true;
    }
    IEnumerable<int> ChangedProfiles(){
        for(int i=0;i<preference.Profiles.Length;i++){
            var p=preference.Profiles[i];
            var model=i==editing?Box("ModelId").Text:draftModels[i];
            var path=i==editing?Box("CliPath").Text:draftPrograms[i];
            if((model!=null && model!=(String.IsNullOrEmpty(p.Model)?Ai.Defaults[i]:p.Model)) ||
                (i>=3 && path!=null && path!=(p.ProgramPath??"")) || (i==editing && SecretEdited()))yield return i;
        }
    }
    void SelectService(int id){
        if(writingEditor||id<0||id==editing)return;
        if(!SecretEdited()){EditService(id);return;}
        // A password is never kept in a cross-service draft.
        writingEditor=true;
        try{Combo("Provider").SelectedIndex=editing;}finally{writingEditor=false;}
        AskToSave("切换服务前保存更改？",Ai.Names[editing]+" 的密钥设置已更改，放弃后将清除这次输入。","保存并切换",
            ()=>{if(TrySave())Combo("Provider").SelectedIndex=id;},
            ()=>{ReloadService(editing);Combo("Provider").SelectedIndex=id;});
    }
    void ReloadService(int id){
        draftModels[id]=draftPrograms[id]=null;
        EditService(id,false);
    }
    void ResetAIEditor(){
        Array.Clear(draftModels,0,draftModels.Length);
        Array.Clear(draftPrograms,0,draftPrograms.Length);
        EditService(preference.Current,false);
    }
    void EditService(int id,bool remember=true){
        if(listing!=null)listing.Cancel();
        if(SecretEdited())catalog[editing]=null;
        if(remember&&editing>=0){
            draftModels[editing]=Box("ModelId").Text;
            draftPrograms[editing]=Box("CliPath").Text;
        }
        editing=id;writingEditor=true;
        try{
            Combo("Provider").SelectedIndex=id;
            var p=preference.Profiles[id];
            bool api=id<3;
            Show("KeyPanel",api);Show("ProgramPanel",!api);Show("ModelChoices",false);
            Find<PasswordBox>("ApiKey").Clear();Check("ClearSecret").IsChecked=false;
            Show("ClearSecret",api&&!String.IsNullOrEmpty(p.Secret));
            Box("ModelId").Text=draftModels[id]??(String.IsNullOrEmpty(p.Model)?Ai.Defaults[id]:p.Model);
            Box("CliPath").Text=draftPrograms[id]??p.ProgramPath??"";
            Txt("ServiceInfo").Text=api?new[]{"https://api.openai.com/v1/responses",
                "https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent",
                "https://api.deepseek.com/chat/completions"}[id]:"留空模型 ID 时使用命令行客户端的默认模型。";
            Find<Expander>("Credential").Header=api?"配置 API 密钥":"指定命令行程序";
            Find<Expander>("Credential").IsExpanded=false;
            if(api)Txt("KeyTip").Text="留空保持原配置。本机加密密钥优先于 "+Ai.Env[id]+"。";
            else Txt("ProgramTip").Text="自动查找，或输入 "+new[]{"codex.exe","cursor-agent.exe、agent.exe 或带 node.exe 的 index.js","agy.exe"}[id-3]+" 的完整路径。";
            Txt("ProviderState").Text=Ai.State(id,p);
            ModelCount();
        }finally{writingEditor=false;}
        RefreshUnsaved();
    }
    AiProfile DraftService(int id){
        var p=new AiProfile{Secret=preference.Profiles[id].Secret,ProgramPath=Box("CliPath").Text.Trim().Trim('"')};
        if(id<3){
            var box=Find<PasswordBox>("ApiKey");
            if(Check("ClearSecret").IsChecked==true)p.Secret="";
            else if(box.SecurePassword.Length>0)p.Secret=Ai.Protect(id,box.Password);
            p.ProgramPath="";
        }
        return p;
    }
    void ToggleModels(){
        if(Find<Border>("ModelChoices").Visibility==Visibility.Visible){Show("ModelChoices",false);return;}
        if(catalog[editing]==null){RefreshModels();return;}
        OpenModels();
    }
    void OpenModels(){
        Box("ModelSearch").Text="";FilterModels();Show("ModelChoices",true);
    }
    void FilterModels(){
        if(editing<0||catalog[editing]==null)return;
        string term=Box("ModelSearch").Text.Trim();
        var choices=catalog[editing].Where(m=>m.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0).ToList();
        var list=Find<ListBox>("ModelList");
        list.SelectedIndex=-1;list.ItemsSource=choices;
        Show("NoModels",choices.Count==0);Show("ModelList",choices.Count!=0);
    }
    async void RefreshModels(){
        if(listing!=null&&!listing.IsCancellationRequested)return;
        int id=editing;
        var cts=listing=new CancellationTokenSource();
        Btn("RefreshModels").Content="查询中…";Btn("RefreshModels").IsEnabled=false;
        ModelCount("正在读取 "+Ai.Names[id]+" 的模型列表…");
        try{
            var request=DraftService(id);
            var token=cts.Token;
#if QA
            var models=await System.Threading.Tasks.Task.Run(()=>FetchModels(id,request,token));
#else
            var models=await System.Threading.Tasks.Task.Run(()=>Ai.ListModels(id,request,token));
#endif
            if(id!=editing||listing!=cts||token.IsCancellationRequested)return;
            catalog[id]=models;ModelCount();
            if(page==4&&tab==3&&approved==null)OpenModels();
        }catch(OperationCanceledException){}
        catch(Exception ex){
            if(editing==id&&listing==cts&&!cts.IsCancellationRequested)ModelCount(
                (ex is IOException?ex.Message:"列表读取失败。")+" 已保留输入，可手填 ID。",true);
        }finally{
            if(listing==cts){
                listing=null;Btn("RefreshModels").Content="刷新列表";Btn("RefreshModels").IsEnabled=true;
            }
            cts.Dispose();
        }
    }
    void SaveAI(bool leaving){
        var next=AiPreferences.Read();
        // Explicit Save applies the current service. The leave prompt names each edited service.
        var ids=leaving?ChangedProfiles().Concat(new[]{editing}).Distinct().ToArray():new[]{editing};
        foreach(int id in ids){
            var p=id==editing?DraftService(id):next.Profiles[id];
            string model=(id==editing?Box("ModelId").Text:draftModels[id]).Trim();
            p.Model=model==Ai.Defaults[id]?"":model;
            if(id!=editing && id>=3)p.ProgramPath=(draftPrograms[id]??"").Trim().Trim('"');
            try{
                Ai.Model(id,p);
                if(id>=3&&p.ProgramPath!=""&&Agents.Find(id,p)==null)throw new IOException("找不到对应的命令行程序，请检查路径和文件名。");
            }catch(IOException ex){throw new IOException(Ai.Names[id]+"  "+ex.Message);}
            next.Profiles[id]=p;
        }
        next.Current=editing;next.Save();preference=next;
        if(leaving)ResetAIEditor();else ReloadService(editing);
        Tell("已保存 "+Ai.Names[editing]+" 设置。");
    }
    void RestoreReviews(IEnumerable<Entry> entries){
        if(reviews.Count==0)return;
        foreach(var e in entries){
            Tuple<int,string,string> item;
            if(reviews.TryGetValue(Advice.Key(e),out item))Advice.Apply(e,item.Item1,item.Item2,item.Item3);
        }
    }
    void ReviewInfo(){
        int id=Combo("ReviewProvider").SelectedIndex;
        if(id<0)return;
        var p=preference.Profiles[id];
        string model=Ai.Model(id,p);
        Txt("ReviewModel").Text=model.Length==0?"命令行默认模型":model;
        Txt("ReviewState").Text=Ai.State(id,p);
        Check("Acknowledge").Content=id==4?"同意发送摘要，并仅信任本次新建的 Cursor 空目录":"同意将以上匿名摘要发送给 "+Ai.Names[id]+" 进行复核";
        Check("Acknowledge").IsChecked=false;
        Btn("OK").IsEnabled=CanApprove();
    }
    void BeginReview(){
        if(page>1 || displayed==null || Blocked("复核文件"))return;
        var chosen=visible.Where(e=>e.Pick).ToList();
        bool automatic=chosen.Count==0;
        if(automatic)chosen=table.Items.OfType<Entry>().Where(e=>String.IsNullOrEmpty(e.ReviewedBy)).Take(Ai.Limit).ToList();
        if(chosen.Count==0){Tell("当前结果都已复核。勾选文件可以再次复核。");return;}
        if(chosen.Count>Ai.Limit){
            Ask("请缩小复核范围","已勾选 "+chosen.Count+" 项。每次最多复核 "+Ai.Limit+" 项，请减少勾选数量。","知道了",()=>{});
            SheetStyle("AI 复核","\uE946");return;
        }
        preference=AiPreferences.Read();
        string[] rows=Ai.Summary(chosen);
        string scope=automatic?"未勾选文件，预览当前列表前 "+rows.Length+" 个未复核项。":"本次复核已勾选的 "+rows.Length+" 项。";
        Ask("预览将发送的摘要",scope+"只发送下方信息，不含文件名、路径和内容。服务可能计费，AI 不能勾选或删除文件。","发送并复核",()=>{
            int id=Combo("ReviewProvider").SelectedIndex;
            var profile=preference.Profiles[id];
            string model=Ai.Model(id,profile),service=Ai.Names[id]+(model==""?"":" · "+model);
            List<Vote> votes=null;
            Work("AI 复核",(token,send)=>{
                send(service+"   ·   "+chosen.Count+" 项");
#if QA
                votes=Enumerable.Range(1,rows.Length).Select(i=>new Vote{id=i,decision="review",reason="请确认对应程序已退出，再检查是否需要保留"}).ToList();
#else
                votes=Ai.Review(id,profile,rows,token,true);
#endif
                token.ThrowIfCancellationRequested();
                Store.Note("AI 复核",Ai.Names[id]+"  ·  "+votes.Count+" 项");
                return Ai.Names[id]+" 已复核 "+votes.Count+" 项。悬停建议可对照本机规则和 AI 理由。";
            },true,()=>{
                foreach(var vote in votes){
                    var current=chosen[vote.id-1];
                    reviews[Advice.Key(current)]=Tuple.Create(vote.Rank,vote.reason,service);
                }
                foreach(var snapshot in memory)if(snapshot!=null)RestoreReviews(snapshot.Items);
                if(page<2&&displayed!=null)ApplyFilters(true);
            });
        },rows,null,false,"请确认发送");
        SheetStyle("AI 复核   /   "+rows.Length+" 项","\uE945");
        Show("ReviewOptions",true);
        Combo("ReviewProvider").SelectedIndex=preference.Current;ReviewInfo();
    }
}
}
