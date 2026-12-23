using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed record SiteCookie(string Name,string Value,string Domain,string Path,DateTimeOffset? Expires,bool Secure,bool HttpOnly);

// Site state passed by a person in the verification window. Cookies are scoped on
// every use and are never written to logs, receipts or source metadata.
public static class SiteCookieStore {
    const int FileLimit=256*1024,CookieLimit=128;
    static readonly JsonSerializerOptions Options=new(){AllowDuplicateProperties=false,MaxDepth=8};
    static string Folder=>System.IO.Path.Combine(RuntimePaths.Data,"site-cookies");
    static string PathFor(string host){
        var name=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(host.ToLowerInvariant())))[..32]+".json";
        var path=System.IO.Path.Combine(Folder,name);
        MediaEngine.RejectLinks(path);return path;
    }
    public static void Save(string host,IReadOnlyList<SiteCookie> cookies){
        if(string.IsNullOrWhiteSpace(host)||cookies.Count>CookieLimit)throw new InvalidDataException("站点 Cookie 数量异常。");
        if(cookies.Any(c=>!Valid(c)))throw new InvalidDataException("站点 Cookie 内容非法。");
        var clean=cookies.DistinctBy(c=>(c.Name,c.Domain,c.Path)).ToArray();
        Directory.CreateDirectory(Folder);
        foreach(var group in clean.GroupBy(c=>c.Domain.TrimStart('.').ToLowerInvariant())){
            var path=PathFor(group.Key);var temp=path+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(temp,JsonSerializer.Serialize(group.ToArray(),Options));
            if(new FileInfo(temp).Length>FileLimit)throw new InvalidDataException("站点 Cookie 文件过大。");
            File.Move(temp,path,true);
        }
    }
    static bool Valid(SiteCookie cookie)=>
        !string.IsNullOrWhiteSpace(cookie.Name)&&cookie.Name.Length<=128&&cookie.Name.All(c=>!char.IsControl(c)&&c is not (';' or '=' or ' '))&&
        cookie.Value.Length<=4096&&cookie.Value.All(c=>!char.IsControl(c)&&c!=';')&&
        !string.IsNullOrWhiteSpace(cookie.Domain)&&cookie.Domain.Length<=253&&!cookie.Domain.Contains('/')&&
        !string.IsNullOrWhiteSpace(cookie.Path)&&cookie.Path.StartsWith('/')&&cookie.Path.Length<=512;
    public static string Header(Uri uri){
        if(!uri.IsAbsoluteUri||uri.Scheme!="https")return "";
        var now=DateTimeOffset.UtcNow;var host=uri.IdnHost.ToLowerInvariant();var requestPath=uri.AbsolutePath.Length==0?"/":uri.AbsolutePath;
        var cookies=new List<SiteCookie>();
        var labels=host.Split('.');
        for(int start=0;start<labels.Length;start++){
            var candidate=string.Join('.',labels[start..]);
            if(!candidate.Contains('.'))break;
            var path=PathFor(candidate);
            if(!File.Exists(path)||new FileInfo(path).Length>FileLimit)continue;
            try{cookies.AddRange(JsonSerializer.Deserialize<SiteCookie[]>(File.ReadAllText(path),Options)??[]);}catch(JsonException){}
        }
        var selected=cookies.Where(c=>Valid(c)&&(!c.Expires.HasValue||c.Expires.Value>now)&&(!c.Secure||uri.Scheme=="https")&&
            DomainMatches(host,c.Domain)&&PathMatches(requestPath,c.Path)).DistinctBy(c=>(c.Name,c.Domain,c.Path))
            .OrderByDescending(c=>c.Path.Length).Take(CookieLimit).ToArray();
        return string.Join("; ",selected.Select(c=>c.Name+"="+c.Value));
    }
    static bool DomainMatches(string host,string domain){
        var value=domain.ToLowerInvariant();
        if(value.Length==0)return false;
        if(!value.StartsWith('.'))return host==value;
        value=value[1..];
        return host==value||host.EndsWith("."+value,StringComparison.Ordinal);
    }
    static bool PathMatches(string request,string cookie)=>request==cookie||request.StartsWith(cookie.TrimEnd('/')+"/",StringComparison.Ordinal)||cookie=="/";
}

