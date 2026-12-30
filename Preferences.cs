using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DiskTidy {
public partial class View {
    int InitialPage(){return options.Landing>=0 && options.Landing<=3?options.Landing:0;}
    Action discardChanges;
    bool savedNotice;
    static string IgnoreLines(string value){
        return (value??"").Replace("\r\n","\n").Replace('\r','\n');
    }
    void WireSettingsGuard(){
        var prefs=Find<Grid>("Preferences");
        RoutedEventHandler refresh=(s,e)=>RefreshUnsaved();
        prefs.AddHandler(Selector.SelectionChangedEvent,new SelectionChangedEventHandler((s,e)=>RefreshUnsaved()));
        prefs.AddHandler(ToggleButton.CheckedEvent,refresh);
        prefs.AddHandler(ToggleButton.UncheckedEvent,refresh);
        foreach(string name in new[]{"ReportRoot","Ignore","DataPath","CliPath","ModelId"})
            Box(name).TextChanged+=(s,e)=>RefreshUnsaved();
        Find<PasswordBox>("ApiKey").PasswordChanged+=refresh;
    }
    // Compare actual values. Loading a form, refreshing model lists and reverting an edit are clean.
    bool HasUnsaved(){
        if(page!=4)return false;
        switch(tab){
            case 0:
                return Combo("Landing").SelectedIndex!=InitialPage()
                    || Combo("Density").SelectedIndex!=options.Density
                    || Combo("SearchDefault").SelectedIndex!=options.SearchDefault;
            case 1:
                return Check("Temp").IsChecked!=options.Temp || Check("Dumps").IsChecked!=options.Dumps
                    || Check("Shaders").IsChecked!=options.Shaders || Combo("Period").SelectedIndex!=options.Period
                    || Combo("Hour").SelectedIndex!=options.Hour || Combo("Week").SelectedIndex!=options.Day
                    || IgnoreLines(Box("Ignore").Text)!=IgnoreLines(options.Ignore);
            case 2:
                return Box("ReportRoot").Text!=(options.ReportRoot??"") || Check("LinkedTemps").IsChecked!=options.LinkedTemps;
            case 3:
                return editing!=preference.Current || ChangedProfiles().Any();
            case 4:
                return taskName!="迁移数据" && !Storage.Same(Box("DataPath").Text.Trim().Trim('"'),Store.Data);
            default:return false;
        }
    }
    void RefreshUnsaved(){
        if(writingEditor)return;
        bool changed=HasUnsaved();
        Show("Unsaved",changed);
        if(changed && savedNotice)Tell("");
    }
    string PendingDetails(){
        if(tab==0){
            var changes=new System.Collections.Generic.List<string>();
            Action<string,string,int> describe=(name,label,old)=>{
                var combo=Combo(name);
                if(combo.SelectedIndex==old)return;
                string before=old>=0 && old<combo.Items.Count?"从「"+combo.Items[old]+"」":"";
                changes.Add(label+"将"+before+"改为「"+combo.SelectedItem+"」。");
            };
            describe("Landing","启动页",InitialPage());
            describe("Density","文件列表密度",options.Density);
            describe("SearchDefault","默认搜索方式",options.SearchDefault);
            return String.Join("\n",changes);
        }
        if(tab==1)return "「规则与计划」有未保存的更改。保存后，下次检查将使用新设置。";
        if(tab==2)return "WinDirStat 联动设置有更改，保存后将在下次检查时生效。";
        if(tab==3){
            var services=ChangedProfiles().Select(i=>Ai.Names[i]).ToArray();
            string changes=services.Length==0?"":"将保存 "+String.Join("、",services)+" 的更改。";
            return changes+"默认复核服务为 "+Ai.Names[editing]+"。";
        }
        return "配置与报告仍在原目录。核对新目录并确认迁移后，拾空才会切换存储位置。";
    }
    void AskToSave(string title,string detail,string action,Action save,Action discard){
        Ask(title,detail,action,save);
        SheetStyle(Btn(sections[tab]+"Tab").Content.ToString(),"\uE74E");
        Find<Border>("Sheet").Width=438;
        Btn("Cancel").Content="继续编辑";
        discardChanges=discard;Show("Discard",true);
    }
    bool PromptUnsaved(Action proceed,bool closing=false){
        if(!HasUnsaved())return false;
        string title=tab==4?"要迁移到新目录吗？":closing?"关闭前保存更改？":"离开前保存更改？";
        string action=tab==4?"核对目录":closing?"保存并关闭":"保存并离开";
        AskToSave(title,PendingDetails(),action,()=>{
            if(tab==4){PreviewMove(proceed);return;}
            if(TrySave(true))proceed();
        },()=>{
            if(tab==4)ShowLocation();
            else if(tab==3)ResetAIEditor();
            else FillSettings();
            RefreshUnsaved();proceed();
        });
        return true;
    }
    internal bool CanClose(Action close){
        if(approved!=null || pickingFolder || PromptUnsaved(close,true))return false;
        if(!Busy)return true;
        Stop();return false;
    }
    bool TrySave(bool leaving=false){
        try{
            if((taskName=="迁移数据"||taskName=="安装更新"||taskName=="更新忽略规则")&&Blocked("保存设置"))return false;
            if(tab==3)SaveAI(leaving);
            else if(tab==0){
                var landing=Combo("Landing").SelectedIndex;var density=Combo("Density").SelectedIndex;var search=Combo("SearchDefault").SelectedIndex;
                if(landing<0||density<0||search<0)throw new IOException("请选择有效的常规设置。");
                options=Jobs.SaveDisplay(landing,density,search);
                FillSettings();
                foreach(var f in filters)if(f!=null)f.Match=options.SearchDefault;
                Tell("已保存启动页、列表密度和搜索方式。");
            }else{
                if(tab>2||Blocked("保存检查规则"))return false;
                SaveRules();
            }
            RefreshUnsaved();savedNotice=true;
            return true;
        }catch(Exception ex){Tell("未保存。"+ex.GetBaseException().Message,true);return false;}
    }
    void SaveRules(){
        var current=Jobs.Settings;
        var next=new Options{
            Landing=current.Landing,Density=current.Density,SearchDefault=current.SearchDefault,
            Ignore=Box("Ignore").Text,ReportRoot=Box("ReportRoot").Text.Trim().Trim('"'),
            LinkedTemps=Check("LinkedTemps").IsChecked==true,Temp=Check("Temp").IsChecked==true,
            Dumps=Check("Dumps").IsChecked==true,Shaders=Check("Shaders").IsChecked==true,
            Period=Combo("Period").SelectedIndex,Hour=Combo("Hour").SelectedIndex,Day=Combo("Week").SelectedIndex};
        Jobs.Save(current,next);options=next;
        FillSettings();Txt("NextTime").Text=Schedule.State();
        Invalidate();Tell("检查设置已保存，下次检查时生效。");
    }
    void ShowLocation(){
        Btn("OpenData").ToolTip=Store.Data;
        Box("DataPath").Text=Store.Data;
        DescribeLocation();
        Btn("ResetData").ToolTip=Storage.Default;
    }
    void DescribeLocation(){
        string draft=Box("DataPath").Text.Trim().Trim('"');
        bool changed=!Storage.Same(draft,Store.Data);
        Txt("DataFolder").Text=changed?"当前目录    "+Store.Data:"选择空目录，确认并校验成功后切换。";
        Txt("DataFolder").ToolTip=Store.Data;
        Btn("MoveData").IsEnabled=changed&&!String.IsNullOrWhiteSpace(draft);
    }
    void WireStorage(){
        ShowLocation();
        Box("DataPath").TextChanged+=(s,e)=>{
            var box=Box("DataPath");box.ToolTip=box.Text;
            DescribeLocation();
        };
        Btn("MoveData").IsEnabled=false;
        Btn("BrowseData").Click+=(s,e)=>{
            if(pickingFolder||approved!=null)return;
            try{
                pickingFolder=true;
                var box=Box("DataPath");
                var path=FolderPicker.Choose(Window.GetWindow(Root),box.Text,"选择配置与报告目录");
                if(path!=null){box.Text=DirectoryPath(path);box.CaretIndex=box.Text.Length;}
            }catch(Exception ex){Tell("无法选择文件夹。"+ex.GetBaseException().Message,true);}
            finally{pickingFolder=false;}
        };
        Btn("OpenData").Click+=(s,e)=>{
            try{
                Storage.Ensure();
                string path=DirectoryPath(Store.Data);
                using(var process=Process.Start(new ProcessStartInfo(path){UseShellExecute=true,ErrorDialog=false})){}
            }catch(Exception ex){Tell("无法打开当前目录。"+ex.GetBaseException().Message,true);}
        };
        Btn("ResetData").Click+=(s,e)=>{
            Box("DataPath").Text=Storage.Default;
            if(!Storage.Same(Storage.Default,Store.Data))PreviewMove();
        };
        Btn("MoveData").Click+=(s,e)=>PreviewMove();
    }
    void PreviewMove(Action proceed=null){
        if(Blocked("迁移配置与报告",true))return;
        int revision=navigationRevision;
        string target=Box("DataPath").Text;
        MovePlan plan=null;
        Work("核对目录",(token,send)=>{
            plan=Storage.Plan(target);return "";
        },false,()=>{
            if(revision!=navigationRevision||page!=4||tab!=4||target!=Box("DataPath").Text||approved!=null){
                Tell("目录或页面已变化，本次未迁移。");return;
            }
            string details="从   "+plan.From+"\n到   "+plan.To+"\n\n共 "+plan.Names.Length+" 个文件，"+Store.Size(plan.Bytes)+"。校验通过后切换目录，原文件会备份到 数据盘。";
            Ask("确认迁移配置与报告？",details,"确认迁移",()=>{
                if(Blocked("迁移配置与报告",true))return;
                Work("迁移数据",(token,send)=>Storage.Transfer(plan,send),false,()=>{
                    ShowLocation();ReloadResults();RefreshUnsaved();
                    if(proceed!=null&&revision==navigationRevision)proceed();
                });
            },plan.Names.Length==0?null:plan.Names);
            SheetStyle("存储与安全","\uE8B7");
        });
    }
}
}
