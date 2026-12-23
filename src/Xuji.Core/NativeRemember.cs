using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.Desktop")]
namespace Xuji.Core;

// Private desktop adapter, never the business DB, worker, export or a QR response.
internal interface ICreatorProfile {
    void ProtectAndSave(byte[] payload);
    byte[] OpenProtected();
}
public sealed partial class NativeCreator {
    sealed record PersistentEntry(string Name,string Value,DateTime ExpiresUtc,bool HttpOnly);
    sealed record LocalSignIn(int Format,long Owner,DateTime SavedUtc,PersistentEntry[] Entries);
    static readonly object expiredKey=new();
    static InvalidDataException Expired()=>new("登录已失效，已停止任务。需要时请重新扫码。"){Data={[expiredKey]=true}};
    internal static bool NeedsLogin(Exception error)=>error.Data.Contains(expiredKey);
    static bool Recognized(string key)=>key is "SESSDATA" or "bili_jct" or "DedeUserID" or "DedeUserID__ckMd5" or "sid";
    internal bool Remember(ICreatorProfile profile){
        if(Account==null)throw new InvalidOperationException("尚未核验账号。");
        var now=DateTime.UtcNow;
        // Only this client's own persistent first-party site cookies. Never extend a
        // server expiry, broaden a host/path, or persist session-only cookies.
        var persistent=jar.GetCookies(new Uri(Member)).Cast<Cookie>()
            .Where(c=>(c.Domain.Equals(".bilibili.com",StringComparison.OrdinalIgnoreCase)||
                c.Domain.Equals("bilibili.com",StringComparison.OrdinalIgnoreCase))&&c.Path=="/"&&
                c.Port.Length==0&&c.Expires!=DateTime.MinValue&&c.Expires.ToUniversalTime()>now&&!c.Expired&&
                Recognized(c.Name)&&c.Value.Length is >0 and <=4096)
            .Select(c=>new PersistentEntry(c.Name,c.Value,c.Expires.ToUniversalTime(),c.HttpOnly)).ToArray();
        if(!persistent.Any(c=>c.Name=="SESSDATA")||!persistent.Any(c=>c.Name=="bili_jct")||
            persistent.DistinctBy(c=>c.Name).Count()!=persistent.Length)return false;
        var payload=JsonSerializer.SerializeToUtf8Bytes(new LocalSignIn(1,Account.Uid,now,persistent));
        try{profile.ProtectAndSave(payload);}
        finally{CryptographicOperations.ZeroMemory(payload);}
        return true;
    }
    internal async Task<NativeIdentity> RestoreRemembered(ICreatorProfile profile,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(Account!=null||jar.Count!=0)throw new InvalidOperationException("已有账号连接。");
        var payload=profile.OpenProtected();
        LocalSignIn saved;
        try{
            saved=JsonSerializer.Deserialize<LocalSignIn>(payload,new JsonSerializerOptions{AllowDuplicateProperties=false,MaxDepth=5})
                ??throw new InvalidDataException("本机登录记录不完整。");
        }finally{CryptographicOperations.ZeroMemory(payload);}
        var now=DateTime.UtcNow;
        if(saved.Format!=1||saved.Owner<=0||saved.SavedUtc.Kind!=DateTimeKind.Utc||saved.SavedUtc>now||
            saved.Entries is not {Length:>=2 and <=5}||saved.Entries.Any(x=>x==null||!Recognized(x.Name)||
            x.Value is not {Length:>0 and <=4096}||x.ExpiresUtc.Kind!=DateTimeKind.Utc)||
            saved.Entries.DistinctBy(x=>x.Name).Count()!=saved.Entries.Length)
            throw new InvalidDataException("本机登录信息无法核实，请清除后重新登录。");
        var valid=saved.Entries.Where(x=>x.ExpiresUtc>now).ToArray();
        if(now-saved.SavedUtc>=TimeSpan.FromDays(30)||!valid.Any(c=>c.Name=="SESSDATA")||
            !valid.Any(c=>c.Name=="bili_jct"))throw Expired();
        foreach(var item in valid)
            jar.Add(new Cookie(item.Name,item.Value,"/",".bilibili.com"){
                Secure=true,HttpOnly=item.HttpOnly,Expires=item.ExpiresUtc
            });
        ct.ThrowIfCancellationRequested();
        var identity=await Identity(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if(saved.Owner!=identity.Uid)throw Expired();
        return Account=identity;
    }
}
