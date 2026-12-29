using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskTidy {
public partial class View {
    bool ranged;
    DatePicker DateBox(string id){return Find<DatePicker>(id);}
    void WireFilters(){
        Combo("Range").ItemsSource=new[]{"今天","昨天","最近 7 天","最近 30 天","本周","上周","本月","上月","今年","自定义"};
        Combo("SizeRange").ItemsSource=new[]{"全部大小","小于 1 MB","1 至 10 MB","10 至 100 MB","100 MB 至 1 GB","1 GB 及以上"};
        Combo("MatchMode").ItemsSource=new[]{"模糊搜索","精确匹配"};
        Combo("MatchMode").ToolTip="模糊搜索支持按顺序跳字。精确匹配按完整字段匹配，忽略大小写。";
        Combo("SizeRange").ToolTip="大小区间包含下限，不包含上限。";
        Btn("AnyTime").Click+=(s,e)=>{ranged=false;Filter();};
        Btn("RangeTime").Click+=(s,e)=>{ranged=true;Filter();};
        Btn("Reset").Click+=(s,e)=>{loading=true;try{ResetFilters();}finally{loading=false;}Filter();};
        foreach(string id in new[]{"DateField","Range","SizeRange","MatchMode"})
            Combo(id).SelectionChanged+=(s,e)=>Filter();
        foreach(string id in new[]{"StartDate","EndDate"}){
            DateBox(id).SelectedDateChanged+=(s,e)=>Filter();
            DateBox(id).DateValidationError+=(s,e)=>{e.ThrowException=false;Tell("日期无效，已保留上次有效日期。",true);};
        }
    }
    void ResetFilters(){
        ranged=false;Box("Search").Text="";
        Combo("Filter").SelectedIndex=0;
        Combo("Range").SelectedIndex=0;Combo("SizeRange").SelectedIndex=0;Combo("MatchMode").SelectedIndex=options.SearchDefault;
        Combo("DateField").ItemsSource=page==2?new[]{"移入时间","修改时间","创建时间"}:page==0?new[]{"修改时间","创建时间"}:new[]{"修改时间"};
        Combo("DateField").SelectedIndex=0;
        DateBox("StartDate").SelectedDate=DateTime.Today;DateBox("EndDate").SelectedDate=DateTime.Today;
    }
    static bool TextMatches(Entry e,string q,bool exact,DateTime day){
        if(q.Length==0)return true;
        string date=day==DateTime.MinValue?"":day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        if(!exact){
            if(e.Full.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0 || e.Kind.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0 ||
                date.Contains(q))return true;
            int pos=0;
            foreach(char ch in e.Name){
                if(Char.ToUpperInvariant(ch)==Char.ToUpperInvariant(q[pos]) && ++pos==q.Length)return true;
            }
            return false;
        }
        string ext=Path.GetExtension(e.Full);
        return new[]{e.Full,e.Name,e.Dir,e.Kind,ext,ext.TrimStart('.'),date,date.Length>=7?date.Substring(0,7):""}
            .Contains(q,StringComparer.OrdinalIgnoreCase);
    }
    static DateTime FileDate(Entry e,string field){
        if(field=="移入时间"){
            DateTime t;
            return DateTime.TryParseExact(e.Stamp,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out t)?t.Date:DateTime.MinValue;
        }
        long ticks=field=="创建时间"?e.Created:e.Ticks;
        return ticks<=0?DateTime.MinValue:new DateTime(ticks,DateTimeKind.Utc).ToLocalTime().Date;
    }
    static bool SizeMatches(long bytes,int mode){
        long mb=1024L*1024;
        switch(mode){
            case 1:return bytes<mb;
            case 2:return bytes>=mb && bytes<10*mb;
            case 3:return bytes>=10*mb && bytes<100*mb;
            case 4:return bytes>=100*mb && bytes<1024*mb;
            case 5:return bytes>=1024*mb;
            default:return true;
        }
    }
    bool Period(out DateTime from,out DateTime to){
        var today=DateTime.Today;
        DateTime monday=today.AddDays(-((int)today.DayOfWeek+6)%7);
        DateTime month=new DateTime(today.Year,today.Month,1);
        from=to=today;
        switch(Combo("Range").SelectedIndex){
            case 1:from=to=today.AddDays(-1);break;
            case 2:from=today.AddDays(-6);break;
            case 3:from=today.AddDays(-29);break;
            case 4:from=monday;break;
            case 5:from=monday.AddDays(-7);to=monday.AddDays(-1);break;
            case 6:from=month;break;
            case 7:from=month.AddMonths(-1);to=month.AddDays(-1);break;
            case 8:from=new DateTime(today.Year,1,1);break;
            case 9:
                var a=DateBox("StartDate").SelectedDate;var b=DateBox("EndDate").SelectedDate;
                if(!a.HasValue||!b.HasValue||a.Value.Date>b.Value.Date)return false;
                from=a.Value.Date;to=b.Value.Date;break;
        }
        return true;
    }
    void Filter(){
        if(loading || page>2 || approved!=null)return;
        Show("TimeTools",ranged);Show("Custom",ranged&&Combo("Range").SelectedIndex==9);
        foreach(string id in new[]{"AnyTime","RangeTime"}){
            bool active=(id=="RangeTime")==ranged;
            Btn(id).Background=Color(active?"#007968":"Transparent");
            Btn(id).Foreground=Color(active?"White":"#496274");
        }
        DateTime from,to;
        bool valid=Period(out from,out to) || !ranged;
        Txt("DateHint").Text=valid?"含起止当天":"请填写有效的起止日期";
        Txt("DateHint").Foreground=Color(valid?"#63798A":"#A13F23");
        string field=(string)Combo("DateField").Items[ranged?Combo("DateField").SelectedIndex:0];
        string q=Box("Search").Text.Trim();
        Show("Hint",Box("Search").Text.Length==0);
        bool exact=Combo("MatchMode").SelectedIndex==1;
        int size=Combo("SizeRange").SelectedIndex;
        var kind=Combo("Filter").SelectedIndex<=0?null:(string)Combo("Filter").SelectedItem;
        visible=new List<Entry>();
        foreach(var e in all){
            e.Pick=false;
            if(!valid || (kind!=null && kind!=e.Kind) || !SizeMatches(e.Bytes,size))continue;
            var date=FileDate(e,field);
            if(ranged && (date<from || date>to))continue;
            if(TextMatches(e,q,exact,date))visible.Add(e);
        }
        if(table.Columns.Count>0 && (string)table.Columns.Last().Header!=field){
            table.Columns.RemoveAt(table.Columns.Count-1);
            table.Columns.Add(field=="创建时间"?Column(field,"CreatedWhen",153,"Created"):
                field=="移入时间"?Column(field,"Stamp",157):Column(field,"When",153,"Ticks"));
        }
        table.ItemsSource=visible;
        table.Items.Refresh();
        Txt("TableTitle").Text=new[]{"待复核","大文件","可还原"}[page]+"  "+visible.Count.ToString("N0");
        long total=visible.Sum(e=>e.Bytes);
        string count=visible.Count.ToString("N0");
        bool filtering=ranged || size>0 || q.Length>0 || kind!=null;
        string label=filtering?"筛选结果大小":new[]{"候选文件大小","大文件总计","回收站占用"}[page];
        string note=filtering?"已筛出 "+count+" / "+all.Count.ToString("N0")+" 个文件":
            count+new[]{" 个文件待复核"," 个文件 ≥ 1 MB"," 个文件"}[page];
        Metric(1,label,page!=2 && displayed.Time==""?"—":Store.Size(total),note);
        Txt("TableTitle").ToolTip="筛选结果合计 "+Store.Size(total)+"，全部 "+all.Count.ToString("N0")+" 个";
        Show("Empty",visible.Count==0);
        Txt("EmptyTitle").Text=all.Count>0?"没有匹配结果":new[]{"暂无待复核文件","还没有大文件记录","拾空回收站为空"}[page];
        Txt("EmptyTip").Text=all.Count>0?"调整条件或点击「重置筛选」":new[]{"点击「立即检查」按当前规则扫描","点击「扫描目录」或导入已有 CSV","从磁盘检查移入的文件会出现在这里"}[page];
        Counts();
    }
}
}