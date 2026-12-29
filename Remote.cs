using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Runtime.Serialization.Json;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Security.Cryptography;

namespace DiskTidy {
public class Envelope { public string payload; public string signature; }
public class ReleaseInfo {
    public string product,version,asset,sha256;
    public long bytes;
    public bool Newer {get{return new Version(version)>new Version(Program.Version);}}
}
public static class Remote {
    public const string Repo="https://github.com/shanggyx/DiskTidy";
    public const string Latest=Repo+"/releases/latest/download/latest.json";
    static readonly string[] Hosts={"github.com","release-assets.githubusercontent.com","objects.githubusercontent.com","github-releases.githubusercontent.com"};
    static T Decode<T>(byte[] data){
        using(var ms=new MemoryStream(data))return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
    }
    public static ReleaseInfo Verify(byte[] bytes){
        if(bytes.Length==0 || bytes.Length>65536)throw new InvalidDataException("更新清单大小异常。");
        Envelope m=Decode<Envelope>(bytes);
        if(m==null || String.IsNullOrWhiteSpace(m.payload) || String.IsNullOrWhiteSpace(m.signature))
            throw new InvalidDataException("缺少更新清单签名。");
        byte[] data=Encoding.UTF8.GetBytes(m.payload);
        using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
        using(var r=new StreamReader(Assembly.GetEntryAssembly().GetManifestResourceStream("public.xml"))){
            rsa.PersistKeyInCsp=false;rsa.FromXmlString(r.ReadToEnd());
            if(!rsa.VerifyData(data,"SHA256",Convert.FromBase64String(m.signature)))throw new InvalidDataException("GitHub 更新清单签名无效。");
        }
        ReleaseInfo item=Decode<ReleaseInfo>(data);Version v;
        if(item==null || item.product!="DiskTidy.Windows.x64" || !Version.TryParse(item.version,out v) ||
            v.Build<0 || v.ToString(3)!=item.version || item.asset!="DiskTidy-"+item.version+".dtu" ||
            item.bytes<257 || item.bytes>16*1024*1024 || !Regex.IsMatch(item.sha256??"",@"\A[0-9A-Fa-f]{64}\z"))
            throw new InvalidDataException("更新清单与本程序不匹配。");
        if(v.Major!=0)throw new InvalidDataException("该版本需要新版启动器，请从 GitHub Releases 获取完整安装包。");
        return item;
    }
    static byte[] Fetch(string url,long max,CancellationToken token){
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        var uri=new Uri(url);
        for(int hop=0;hop<6;hop++){
            token.ThrowIfCancellationRequested();
            if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length>0||!Hosts.Contains(uri.Host,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("更新链接不是受支持的 GitHub 地址。");
            var request=(HttpWebRequest)WebRequest.Create(uri);
            request.Method="GET";request.UserAgent="DiskTidy/"+Program.Version;
            request.Timeout=15000;request.ReadWriteTimeout=20000;request.AllowAutoRedirect=false;
            request.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            request.UseDefaultCredentials=false;
            using(token.Register(()=>request.Abort()))
            using(var response=(HttpWebResponse)request.GetResponse()){
                if((int)response.StatusCode>=300 && (int)response.StatusCode<=399){
                    uri=new Uri(uri,response.Headers["Location"]);continue;
                }
                if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>max)throw new InvalidDataException("下载响应大小或状态异常。");
                using(var s=response.GetResponseStream())
                using(var output=new MemoryStream()){
                    byte[] chunk=new byte[32768];int n;
                    while((n=s.Read(chunk,0,chunk.Length))>0){
                        token.ThrowIfCancellationRequested();
                        if(output.Length+n>max)throw new InvalidDataException("下载内容超过限制。");
                        output.Write(chunk,0,n);
                    }
                    if(response.ContentLength>=0 && output.Length!=response.ContentLength)throw new InvalidDataException("下载内容不完整。");
                    return output.ToArray();
                }
            }
        }
        throw new InvalidDataException("GitHub 重定向次数过多。");
    }
#if QA
    public static byte[] TestManifest;
#endif
    public static ReleaseInfo Check(CancellationToken token){
#if QA
        if(TestManifest!=null)return Verify(TestManifest);
#endif
        try{
            return Verify(Fetch(Latest,65536,token));
        }catch(WebException ex){
            token.ThrowIfCancellationRequested();
            throw new IOException("无法连接 GitHub Releases，请检查网络后重试。"+ex.Status);
        }catch(System.Runtime.Serialization.SerializationException){throw new InvalidDataException("GitHub 返回的更新清单无法解析。");}
    }
    public static byte[] Download(ReleaseInfo r,CancellationToken token){
        byte[] bytes;
        try{bytes=Fetch(Repo+"/releases/download/v"+r.version+"/"+r.asset,r.bytes,token);}
        catch(WebException ex){token.ThrowIfCancellationRequested();throw new IOException("GitHub 下载失败，请稍后再试。"+ex.Status);}
        ValidateBytes(r,bytes);
        return bytes;
    }
    public static void ValidateBytes(ReleaseInfo r,byte[] bytes){
        using(var ms=new MemoryStream(bytes))
            if(bytes.LongLength!=r.bytes || !String.Equals(Store.Hash(ms),r.sha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("下载包大小或 SHA-256 校验失败，已保留当前版本。");
    }
    public static void Record(string status){
        Store.Space(0);
        Store.Write(Store.FileOf("update-check.json"),new UpdateRecord{At=Store.Now,Result=status,Source="GitHub"});
    }
    public static string Summary(ReleaseInfo r){
        return r.Newer?"发现新版 v"+r.version:new Version(r.version)==new Version(Program.Version)?"已是最新版本 v"+r.version:"当前版本高于远端 v"+r.version;
    }
    public static string Install(ReleaseInfo r,Action<string> status){
        if(!r.Newer)throw new IOException("更新必须高于当前版本。");
        Store.Space(r.bytes);
        status("正在从 GitHub 下载 v"+r.version+"  ·  "+Store.Size(r.bytes));
        var bytes=Download(r,CancellationToken.None);
        using(Jobs.Lock()){
            status("正在验证签名并安装更新…");
            string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Updates");
            if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("更新目录包含链接。");
            string file=Path.Combine(dir,r.asset);
            if(File.Exists(file)){
                if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("同名包路径异常。");
                using(var s=File.OpenRead(file))if(s.Length!=r.bytes || !String.Equals(Store.Hash(s),r.sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("存在校验值不同的同名文件，已停止。");
            }else{
                using(var f=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    try{f.Write(bytes,0,bytes.Length);f.Flush(true);}
                    catch{f.Close();File.Delete(file);throw;}
                }
            }
            // The installed launcher independently validates the signed module before replacing it.
            string result=Program.Update(r.version);
            Record("已安装 v"+r.version+"，重新打开后生效。");
            return result;
        }
    }
}
}