using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace DiskTidy {
public partial class View {
    void Secondary(){
        var chosen=visible.Where(e=>e.Pick).ToList();
        if(page==1){
            var entry=table.SelectedItem as Entry;
            if(chosen.Count==0 && entry!=null)chosen.Add(entry);
            if(chosen.Count==0)return;
            Clipboard.SetText(String.Join(Environment.NewLine,chosen.Select(e=>e.Full)));
            Tell("已复制 "+chosen.Count+" 个完整路径。");return;
        }
        if(chosen.Count==0 || Blocked("修改忽略规则"))return;
        Ask("忽略 "+chosen.Count+" 个文件","之后的磁盘检查会跳过这些完整路径，文件仍留在原处。","加入忽略",()=>{
            Options updated=null;
            Work("更新忽略规则",(token,send)=>{
                using(Jobs.Lock()){
                    var current=Jobs.Settings;
                    current.Ignore=String.Join("\n",current.Exclusions().Concat(chosen.Select(e=>e.Full)).Distinct(StringComparer.OrdinalIgnoreCase));
                    Store.Space(0);Store.Write(Store.FileOf("options.json"),current);
                    updated=current;
                    FileActions.Prune("last.json",new HashSet<string>(chosen.Select(e=>e.Full),StringComparer.OrdinalIgnoreCase));
                    Store.Note("加入忽略",chosen.Count+" 个文件");
                    return "已忽略 "+chosen.Count+" 个文件。";
                }
            },false,()=>{
                bool editingIgnore=IgnoreLines(Box("Ignore").Text)!=IgnoreLines(options.Ignore);
                options=updated;
                if(!editingIgnore)Box("Ignore").Text=IgnoreLines(updated.Ignore).Replace("\n","\r\n");
                RefreshUnsaved();ReloadResults();
            });
        },chosen.Select(e=>e.Full).ToArray());
        SheetStyle("检查规则","\uE8D0");
    }
    static string SummaryOf(IList<Entry> entries){
        return entries.Count.ToString("N0")+" 个文件，共 "+Store.Size(entries.Sum(e=>e.Bytes));
    }
    void RemoveSelected(bool direct){
        if(page>1||displayed==null||filterPending||Blocked("删除文件"))return;
        if(page==1 && !Advice.Live(displayed)){
            Tell("此报告只供复核。若要删除文件，请先扫描本机目录。",true);return;
        }
        var chosen=visible.Where(e=>e.Pick).ToList();
        if(chosen.Count==0){Tell("请先勾选要删除的文件。");return;}
        string root=page==1?displayed.Origin:null;
        int source=page;
        string warning=chosen.Any(e=>e.Rank!=1)?"其中有 "+chosen.Count(e=>e.Rank!=1)+" 项需要确认或建议保留。":"请确认相关程序已经退出。";
        var permanent=Find<RadioButton>("ToPermanent");
        Find<RadioButton>("ToRecycle").IsChecked=!direct;permanent.IsChecked=direct;
        Ask("核对文件与删除方式",SummaryOf(chosen)+"。"+warning,"下一步",()=>{
            bool purge=permanent.IsChecked==true;
            var ready=new List<Entry>();
            var skipped=new List<string>();
            Work("核对文件",(token,send)=>{
                using(Jobs.Lock()){
                    var config=Jobs.Settings;
                    foreach(var item in chosen){
                        token.ThrowIfCancellationRequested();
                        try{ready.Add(FileActions.Prepare(item,config,root));}
                        catch(Exception ex){skipped.Add("已跳过  ·  "+item.Full+"  ·  "+ex.GetBaseException().Message);}
                    }
                }
                return "";
            },true,()=>{
                if(page!=source || approved!=null || !visible.Where(e=>e.Pick).SequenceEqual(chosen)){
                    Tell("复核页面或选择已变更，本次删除已取消。");return;
                }
                if(ready.Count==0){
                    Ask("没有可处理的文件","文件受到保护、已变化、被占用或不在本次检查范围内。没有删除任何文件。","知道了",()=>{},skipped);
                    SheetStyle("核对结果","\uE72E");return;
                }
                ConfirmRemoval(ready,skipped,root,purge);
            });
        },chosen.Select(e=>e.Verdict+"   ·   "+e.Size+"   ·   "+e.Full).ToArray());
        Show("Disposition",true);SheetStyle("步骤 1 / 2","\uE74D",direct);
    }
    void ConfirmRemoval(List<Entry> ready,List<string> skipped,string root,bool permanent){
        string action=permanent?"永久删除":"移到 Windows 回收站";
        string message=SummaryOf(ready)+"。"+(skipped.Count==0?"":"另外 "+skipped.Count+" 项已跳过。")+
            (permanent?"文件将直接删除，无法从回收站还原。请在下方输入“删除”。":"可在 Windows 回收站中还原。无法回收的文件会留在原处。");
        var items=ready.Select(e=>e.Full+"   ·   "+e.Size+"   ·   "+e.When).Concat(skipped).ToArray();
        Ask(permanent?"确认永久删除？":"确认移到 Windows 回收站？",message,permanent?"永久删除":"确认移入",()=>{
            Work(action,(token,send)=>{
                using(Jobs.Lock()){
                    Store.Space(0);
                    var config=Jobs.Settings;
                    var done=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var errors=new List<string>();
                    Action handle=()=>{
                        int i=0;
                        foreach(var e in ready){
                            send((++i)+" / "+ready.Count+"   ·   "+e.Name);
                            try{
                                FileActions.Execute(e,config,root,permanent);
                                done.Add(e.Full);
                            }catch(Exception ex){errors.Add(e.Full+"  ·  "+ex.GetBaseException().Message);}
                        }
                    };
                    if(permanent)handle();else Recycling.Sta(handle);
                    string summary=action+"完成 "+done.Count+" 项，跳过 "+(skipped.Count+errors.Count)+" 项。";
                    Store.Note(action,summary+String.Join("  |  ",errors.Take(3)));
                    if(done.Count>0){
                        try{FileActions.Prune("last.json",done);FileActions.Prune("report.json",done);}
                        catch(Exception ex){return summary+" 清单更新失败，请重新检查。"+ex.Message;}
                    }
                    return summary+(errors.Count>0?"  "+errors[0]:"");
                }
            },false,ReloadResults);
        },items,permanent?"":null,permanent,permanent?"已核对清单，了解永久删除无法撤销":"已核对清单，确认将这些文件移到 Windows 回收站");
        SheetStyle("步骤 2 / 2","\uE74D",permanent);
    }
}
}
