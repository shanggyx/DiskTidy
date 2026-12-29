using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace DiskTidy {
public static partial class Ai {
    sealed class CatalogItem {
        public string id {get;set;}
        public string name {get;set;}
        public string slug {get;set;}
        public string visibility {get;set;}
        public string[] supportedGenerationMethods {get;set;}
    }
    sealed class CatalogPage {
        public CatalogItem[] data {get;set;}
        public CatalogItem[] models {get;set;}
        public string nextPageToken {get;set;}
    }
    internal static string CatalogEndpoint(int id,string page){
        switch(id){
            case 0:return "https://api.openai.com/v1/models";
            case 1:return "https://generativelanguage.googleapis.com/v1beta/models?pageSize=1000"+
                    (String.IsNullOrEmpty(page)?"":"&pageToken="+Uri.EscapeDataString(page));
            case 2:return "https://api.deepseek.com/models";
            default:throw new ArgumentOutOfRangeException("id");
        }
    }
    static bool GoodId(string value){
        return !String.IsNullOrEmpty(value)&&Regex.IsMatch(value,@"\A[a-zA-Z0-9][a-zA-Z0-9._:+-]{0,99}\z");
    }
    internal static List<string> ReadModels(int id,string raw,out string next){
        next=null;
        var models=new List<string>();
        try{
            if(id<=3){
                var serializer=Json();serializer.MaxJsonLength=12582912;
                var page=serializer.Deserialize<CatalogPage>(raw);
                foreach(var m in (id==1||id==3?page.models:page.data)){
                    if(m==null)continue;
                    if(id==1){
                        if(String.IsNullOrEmpty(m.name)||!m.name.StartsWith("models/",StringComparison.Ordinal)||
                            m.supportedGenerationMethods==null||!m.supportedGenerationMethods.Contains("generateContent"))continue;
                        models.Add(m.name.Substring(7));
                    }else if(id==3){
                        if(String.IsNullOrEmpty(m.visibility)||m.visibility=="list")models.Add(m.slug);
                    }else models.Add(m.id);
                }
                if(id==1)next=page.nextPageToken;
            }else{
                string plain=Regex.Replace(raw,@"\x1b\[[0-9;?]*[A-Za-z]","");
                foreach(string row in plain.Split('\n')){
                    var line=row.Trim();
                    int split=id==4?line.IndexOf(" - ",StringComparison.Ordinal):line.IndexOf('\t');
                    if(split<=0)continue;
                    string slug=line.Substring(0,split).Trim();
                    if(!String.Equals(slug,"id",StringComparison.OrdinalIgnoreCase)&&!String.Equals(slug,"model",StringComparison.OrdinalIgnoreCase))models.Add(slug);
                }
            }
        }catch(Exception){throw new IOException("未识别模型列表，仍可手动输入模型 ID。");}
        return models.Where(GoodId).Distinct(StringComparer.Ordinal).ToList();
    }
    public static List<string> ListModels(int id,AiProfile profile,CancellationToken token){
        if(id<0||id>=Names.Length)throw new IOException("请选择 AI 服务。");
        token.ThrowIfCancellationRequested();
        var models=new HashSet<string>(StringComparer.Ordinal);
        var pages=new HashSet<string>(StringComparer.Ordinal);
        string next=null;
        do{
            token.ThrowIfCancellationRequested();
            string raw=id<3?Transport(id,profile,CatalogEndpoint(id,next),null,token):Agents.Catalog(id,profile,token);
            models.UnionWith(ReadModels(id,raw,out next));
            if(!String.IsNullOrEmpty(next)&&(next.Length>4096||!pages.Add(next)||pages.Count>15))throw new IOException("服务分页异常，保留上次模型列表。");
        }while(!String.IsNullOrEmpty(next));
        token.ThrowIfCancellationRequested();
        if(models.Count==0)throw new IOException("未取得可用的模型 ID，请检查账号权限或手动填写。");
        return models.OrderByDescending(m=>m==Defaults[id]).ThenBy(m=>m,StringComparer.OrdinalIgnoreCase).ToList();
    }
}
}
