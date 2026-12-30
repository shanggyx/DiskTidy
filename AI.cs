using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace DiskTidy {
public sealed class AiProfile {
    public string Model="",Secret="",ProgramPath="";
}
public sealed class AiPreferences {
    public int Current=0;
    public AiProfile[] Profiles=Enumerable.Range(0,6).Select(i=>new AiProfile()).ToArray();
    public static AiPreferences Read(){
        var a=Store.Read<AiPreferences>(Store.FileOf("ai.json"));
        if(a.Profiles==null || a.Profiles.Length!=6 || a.Profiles.Any(x=>x==null) || a.Current<0 || a.Current>=6)
            throw new IOException("AI 设置不完整，请检查 数据盘配置。");
        return a;
    }
    public void Save(){Store.Space(0);Store.Write(Store.FileOf("ai.json"),this);}
}
public sealed class Vote {
    public int id;
    public string decision,reason;
    public int Rank {get{return decision=="clean"?1:decision=="review"?2:3;}}
}
public sealed class Votes {public List<Vote> items;}
public static partial class Ai {
    public const int Limit=12;
    public static readonly string[] Names={"GPT API","Gemini API","DeepSeek API","Codex","Cursor","Antigravity"};
    public static readonly string[] Defaults={"gpt-6.2-sol","gemini-4-neon","deepseek-flash","","",""};
    public static readonly string[] Env={"OPENAI_API_KEY","GEMINI_API_KEY","DEEPSEEK_API_KEY"};
    static readonly Encoding Utf8=new UTF8Encoding(false);
    public static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=1048576,RecursionLimit=32};}
    public static string Model(int id,AiProfile profile){
        string value=(profile.Model??"").Trim();
        if(value=="")return Defaults[id];
        if(!GoodId(value))throw new IOException("模型 ID 只能包含字母、数字、点、下划线、加号、冒号或短横线。");
        return value;
    }
    public static string Protect(int id,string value){
        if(id>=3||String.IsNullOrWhiteSpace(value))return "";
        var bytes=Utf8.GetBytes(value.Trim());
        try{
            if(bytes.Length>4096 || value.Trim().Any(char.IsControl))throw new IOException("请检查密钥格式。");
            return Convert.ToBase64String(ProtectedData.Protect(bytes,Utf8.GetBytes("DiskTidy/"+Names[id]),DataProtectionScope.CurrentUser));
        }finally{Array.Clear(bytes,0,bytes.Length);}
    }
    public static string EnvironmentKey(int id){
        if(id>=3)return "";
        var user=Environment.GetEnvironmentVariable(Env[id],EnvironmentVariableTarget.User);
        return String.IsNullOrWhiteSpace(user)?(Environment.GetEnvironmentVariable(Env[id])??"").Trim():user.Trim();
    }
    static string Secret(int id,AiProfile profile){
        if(String.IsNullOrEmpty(profile.Secret))return EnvironmentKey(id);
        try{
            var bytes=ProtectedData.Unprotect(Convert.FromBase64String(profile.Secret),Utf8.GetBytes("DiskTidy/"+Names[id]),DataProtectionScope.CurrentUser);
            try{return Utf8.GetString(bytes);}finally{Array.Clear(bytes,0,bytes.Length);}
        }catch{throw new IOException("无法使用已保存的密钥，请在此 Windows 账户重新设置。");}
    }
    public static string State(int id,AiProfile profile){
        if(id<3)return !String.IsNullOrEmpty(profile.Secret)?"已在本机加密保存密钥":
            EnvironmentKey(id)!=""?"已检测到 "+Env[id]:"需要 "+Env[id]+" 或单独填写密钥";
        try{return Agents.Find(id,profile)==null?"尚未找到命令行程序":"已找到命令行程序，使用该工具的登录状态";}
        catch{return "未找到可用的命令行程序";}
    }
    public static string Describe(Entry e,int pos){
        double days=e.Ticks==0?-1:(DateTime.UtcNow.Ticks-e.Ticks)/(double)TimeSpan.TicksPerDay;
        string when=days<0?"未知":days<1?"当天":days<7?"近一周":days<30?"近一月":days<180?"近半年":"更早";
        // Only predefined categories, known extensions, coarse time ranges and rounded sizes leave this view.
        return (pos+1)+" | "+e.Category+" | "+Advice.SafeExtension(e)+" | "+(e.Bytes<1048576?"<1":Math.Ceiling(e.Bytes/1048576d).ToString("0",System.Globalization.CultureInfo.InvariantCulture))+" MB | "+when+" | "+(e.LocalRank==1?"建议清理":e.LocalRank==2?"需确认":"建议保留");
    }
    public static string[] Summary(IList<Entry> items){
        if(items.Count==0||items.Count>Limit)throw new IOException("每次可复核 1 至 "+Limit+" 个文件。");
        return items.Select((entry,i)=>Describe(entry,i)).ToArray();
    }
    public static string Prompt(string[] summaries){
        return "你是 Windows 磁盘清理的分类器。只对提供的匿名摘要作判断。不要访问文件、网址、工作区、终端，不要使用任何工具，也不要执行任何操作。"+
          "每行字段是编号、场景、类型、近似大小、修改时段、本机建议。不得仅按大小、时间推断无用。可重新生成的临时文件才可标 clean。用途不明标 review，系统、个人原件、数据库或备份标 keep。"+
          "仅输出一个 JSON 对象，不要 Markdown。每个编号恰好一次，decision 只能是 clean、review 或 keep；reason 用不超过 36 个中文字符写出依据或需确认的条件。"+
          "格式示例 {\"items\":[{\"id\":1,\"decision\":\"review\",\"reason\":\"确认是否还需要安装包\"}]}。\n"+String.Join("\n",summaries);
    }
    public static List<Vote> Parse(string text,int count){
        try{
            if(String.IsNullOrWhiteSpace(text)||text.Length>65536)throw new FormatException();
            text=text.Trim();
            if(text.StartsWith("\x60\x60\x60") && text.EndsWith("\x60\x60\x60")){
                int end=text.IndexOf('\n');
                if(end<0)throw new FormatException();
                text=text.Substring(end+1,text.Length-end-4).Trim();
            }
            var data=Json().Deserialize<Votes>(text);
            var list=data.items.OrderBy(x=>x.id).ToList();
            if(list.Count!=count || count<1 || count>Limit)throw new FormatException();
            for(int i=0;i<count;i++){
                var v=list[i];
                if(v.id!=i+1 || (v.decision!="review" && v.decision!="clean" && v.decision!="keep") ||
                  String.IsNullOrWhiteSpace(v.reason)|| v.reason.Length>130 || v.reason.Any(char.IsControl) ||
                  v.reason.Contains("://")||v.reason.Contains(@":\"))throw new FormatException();
                v.reason=v.reason.Trim();
            }
            return list;
        }catch{throw new IOException("模型返回的编号、建议或格式不完整。本机建议保持不变。");}
    }
    public static List<Vote> Review(int id,AiProfile profile,string[] summaries,CancellationToken token,bool emptyWorkspaceApproved=false){
        if(id<0||id>=Names.Length||summaries.Length<1||summaries.Length>Limit)throw new IOException("请选择服务及复核范围。");
        string model=Model(id,profile),prompt=Prompt(summaries);
        token.ThrowIfCancellationRequested();
        if(id==4&&!emptyWorkspaceApproved)throw new IOException("请先确认 Cursor 本次专用空目录。");
        string result=id<3?Api(id,profile,model,prompt,token):Agents.Invoke(id,profile,model,prompt,token);
        token.ThrowIfCancellationRequested();
        return Parse(result,summaries.Length);
    }
    internal static object RequestData(int id,string model,string prompt){
        if(id==0)return new {model=model,input=prompt,store=false,max_output_tokens=2400,
            text=new {format=new {type="json_object"}}};
        if(id==1)return new {contents=new[]{new {parts=new[]{new {text=prompt}}}},
            generationConfig=new {responseMimeType="application/json",maxOutputTokens=3200}};
        return new {model=model,stream=false,max_tokens=2400,thinking=new {type="disabled"},
            messages=new[]{new {role="user",content=prompt}},response_format=new {type="json_object"}};
    }
    internal static string Decode(int id,string payload){
        try{
            dynamic data=Json().DeserializeObject(payload);
            if(id==0){
                foreach(dynamic output in data["output"]){
                    if(output["type"]!="message")continue;
                    foreach(dynamic part in output["content"])if(part["type"]=="output_text")return (string)part["text"];
                }
            }else if(id==1){
                foreach(dynamic part in data["candidates"][0]["content"]["parts"]){
                    if(part.ContainsKey("text") && (!part.ContainsKey("thought")||!part["thought"]))return (string)part["text"];
                }
            }else{return (string)data["choices"][0]["message"]["content"];}
        }catch{}
        throw new IOException("未取得模型正文，请检查模型是否支持 JSON 输出。");
    }
    static string Api(int id,AiProfile profile,string model,string prompt,CancellationToken token){
        var endpoint=id==0?"https://api.openai.com/v1/responses":id==1?
            "https://generativelanguage.googleapis.com/v1beta/models/"+Uri.EscapeDataString(model)+":generateContent":
            "https://api.deepseek.com/chat/completions";
        return Transport(id,profile,endpoint,RequestData(id,model,prompt),token);
    }
    static string Transport(int id,AiProfile profile,string endpoint,object body,CancellationToken token){
        token.ThrowIfCancellationRequested();
        string key=Secret(id,profile);
        if(String.IsNullOrWhiteSpace(key)||key.Any(char.IsControl))throw new IOException("请在设置中配置 "+Names[id]+" 密钥。");
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var req=(HttpWebRequest)WebRequest.Create(endpoint);
        bool list=body==null;
        req.Method=list?"GET":"POST";req.Timeout=list?22000:90000;req.ReadWriteTimeout=req.Timeout;req.KeepAlive=false;
        req.AllowAutoRedirect=false;req.UseDefaultCredentials=false;req.ContentType="application/json; charset=utf-8";
        if(id==1)req.Headers["x-goog-api-key"]=key;else req.Headers["Authorization"]="Bearer "+key;
        try{
            using(token.Register(()=>req.Abort())){
                if(!list){
                    byte[] bytes=Utf8.GetBytes(Json().Serialize(body));req.ContentLength=bytes.Length;
                    using(var s=req.GetRequestStream())s.Write(bytes,0,bytes.Length);
                }
                using(var reply=(HttpWebResponse)req.GetResponse()){
                    if(reply.StatusCode!=HttpStatusCode.OK || reply.ContentLength>1048576)throw new IOException("服务响应异常。");
                    using(var src=reply.GetResponseStream())
                    using(var ms=new MemoryStream()){
                        var b=new byte[8192];int n;
                        while((n=src.Read(b,0,b.Length))>0){
                            token.ThrowIfCancellationRequested();
                            if(ms.Length+n>1048576)throw new IOException("模型响应过大，未采纳。");
                            ms.Write(b,0,n);
                        }
                        string payload=Utf8.GetString(ms.ToArray());
                        return list?payload:Decode(id,payload);
                    }
                }
            }
        }catch(WebException ex){
            token.ThrowIfCancellationRequested();
            using(var res=ex.Response as HttpWebResponse){
                int code=res==null?0:(int)res.StatusCode;
                string hint=code==401||code==403?"请检查密钥、区域或模型权限。":code==429?"当前额度不足或请求频繁。":
                    code==404||code==400?"请检查模型 ID、服务权限或 JSON 格式支持。":code==0?"连接失败或超时，请检查网络。":"服务暂不可用。";
                throw new IOException(Names[id]+(code==0?"":" · HTTP "+code)+"  "+hint);
            }
        }catch(OperationCanceledException){throw;}catch(IOException){token.ThrowIfCancellationRequested();throw;}
        catch{token.ThrowIfCancellationRequested();throw new IOException(Names[id]+" 请求失败，保留本机建议。");}
    }
}
}
