using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace DiskTidy {
public partial class View {
    int SelectedLanding(){
        return Combo("Landing").SelectedIndex==2?3:Combo("Landing").SelectedIndex;
    }
    void Save(){
        if((taskName=="迁移数据"||taskName=="安装更新"||taskName=="更新忽略规则")&&Blocked("保存设置"))return;
        if(tab==3){SaveAI();return;}
        if(tab==0){
            options=Jobs.SaveDisplay(SelectedLanding(),Combo("Density").SelectedIndex,Combo("SearchDefault").SelectedIndex);
            table.RowHeight=options.Density==1?49:64;
            foreach(var f in filters)if(f!=null)f.Match=options.SearchDefault;
            Tell("已保存启动页、列表密度和搜索方式。");return;
        }
        if(tab>2||Blocked("保存检查规则"))return;
        var current=Jobs.Settings;
        var next=new Options{
            Landing=current.Landing,Density=current.Density,SearchDefault=current.SearchDefault,
            Ignore=Box("Ignore").Text,ReportRoot=Box("ReportRoot").Text.Trim().Trim('"'),
            LinkedTemps=Check("LinkedTemps").IsChecked==true,Temp=Check("Temp").IsChecked==true,
            Dumps=Check("Dumps").IsChecked==true,Shaders=Check("Shaders").IsChecked==true,
            Period=Combo("Period").SelectedIndex,Hour=Combo("Hour").SelectedIndex,Day=Combo("Week").SelectedIndex};
        Jobs.Save(current,next);options=next;
        Txt("RuleSummary").Text=(Scanner.Rules(next).Count+(next.LinkedTemps?1:0))+" 条规则已开启    ·    定期检查"+(next.Period==0?"未开启":"  "+Schedule.Description(next));
        Txt("PlanLabel").Text=Schedule.Description(next);Btn("Plan").ToolTip="定期检查  ·  "+Txt("PlanLabel").Text;Txt("NextTime").Text=Schedule.State();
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
    void PreviewMove(){
        if(Blocked("迁移配置与报告",true))return;
        string target=Box("DataPath").Text;
        MovePlan plan=null;
        Work("核对目录",(token,send)=>{
            plan=Storage.Plan(target);return "";
        },false,()=>{
            if(page!=4||tab!=4||target!=Box("DataPath").Text||approved!=null){
                Tell("目录或页面已变化，本次未迁移。");return;
            }
            string details="从   "+plan.From+"\n到   "+plan.To+"\n\n共 "+plan.Names.Length+" 个文件，"+Store.Size(plan.Bytes)+"。校验通过后切换目录，原文件会备份到 F 盘。";
            Ask("确认迁移配置与报告？",details,"确认迁移",()=>{
                if(Blocked("迁移配置与报告",true))return;
                Work("迁移数据",(token,send)=>Storage.Transfer(plan,send),false,()=>{
                    ShowLocation();ReloadResults();
                });
            },plan.Names.Length==0?null:plan.Names);
            SheetStyle("存储与安全","\uE8B7");
        });
    }
}
}
