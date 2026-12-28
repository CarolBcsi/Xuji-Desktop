using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

// Separate from the login. Only the explicit launch dialog may create this
// one-use receipt. No password, cookie, cleanup grant or queued POST is saved.
internal sealed record InterruptedFlow(long Generation,DateTimeOffset Issued,string Scope){
    internal static string Fingerprint(long uid,NativeCategory category,PostingPreferences preferences,
        IEnumerable<(string Show,int Subject,string Collection)> owners,
        IEnumerable<(string Show,int Subject,string Collection,int Episode,long Aid,Guid Token)> episodes,
        IEnumerable<MissingSeasonPlan> missing){
        var data=JsonSerializer.SerializeToUtf8Bytes(new{
            uid,category,preferences,
            owners=owners.OrderBy(x=>x.Show,StringComparer.Ordinal).Select(x=>new{x.Show,x.Subject,x.Collection}),
            episodes=episodes.OrderBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Episode).ThenBy(x=>x.Token)
                .Select(x=>new{x.Show,x.Subject,x.Collection,x.Episode,x.Aid,x.Token}),
            missing=missing.OrderBy(x=>x.OldId)
        });
        return Convert.ToHexString(SHA256.HashData(data));
    }
    internal bool Matches((string Intent,long Generation) control,string scope,DateTimeOffset now)=>
        control==("simulation",Generation)&&Scope==scope&&Issued<=now&&now-Issued<=TimeSpan.FromDays(90);
}

internal sealed partial class CreatorProfile {
    static string InterruptedPath=>Path.Combine(Folder,"interrupted-flow.bin");
    internal static bool HasInterruptedFlow=>File.Exists(InterruptedPath);
    static readonly byte[] FlowPurpose="Xuji.Studio.InterruptedFlow.v1"u8.ToArray();
    internal void ClearInterruptedFlow(){
        if(!HasInterruptedFlow)return;
        if(lease==null){
            using var temporary=new CreatorProfile();
            temporary.Acquire();
            temporary.ClearInterruptedFlow();
            return;
        }
        MediaEngine.RejectLinks(InterruptedPath);
        File.Delete(InterruptedPath);
    }
    internal void SaveInterruptedFlow(InterruptedFlow grant){
        Acquire();
        ClearInterruptedFlow();
        var protectedBytes=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(grant),FlowPurpose,DataProtectionScope.CurrentUser);
        using var stream=new FileStream(InterruptedPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(protectedBytes);
        stream.Flush(true);
    }
    internal InterruptedFlow? TakeInterruptedFlow(){
        if(lease==null||!File.Exists(InterruptedPath))return null;
        MediaEngine.RejectLinks(InterruptedPath);
        byte[] data;
        using(var input=new FileStream(InterruptedPath,FileMode.Open,FileAccess.Read,FileShare.None)){
            data=input.Length is >0 and <=4096?new byte[(int)input.Length]:[];
            input.ReadExactly(data);
        }
        ClearInterruptedFlow();
        if(data.Length==0||Paused||!Exists)return null;
        try{
            return JsonSerializer.Deserialize<InterruptedFlow>(ProtectedData.Unprotect(data,FlowPurpose,DataProtectionScope.CurrentUser));
        }catch(Exception e)when(e is JsonException or CryptographicException){return null;}
    }
}

public sealed partial class CreatorWorkspace {
    bool resumeRevoked,resumeOnStartup;
    void RevokeInterruptedFlow(){
        resumeRevoked=true;
        try{profile.ClearInterruptedFlow();}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){
            rememberNote.Text="未能清除接续许可，请检查登录目录权限并全部停止准备队列。";
        }
    }
    async Task ResumeInterruptedFlow(){
        if(!resumeOnStartup||closed||client?.Account==null||client.Directory==null||!restoredLogin||running!=null)return;
        resumeOnStartup=false;
        InterruptedFlow? grant;
        try{grant=profile.TakeInterruptedFlow();}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){
            rememberNote.Text="接续许可无法核实，保持只读。";
            return;
        }
        if(grant==null||resumeRevoked||startRequested||waitingForFlow||slot!=null||flowOwner==null||CreatorProfile.Paused)return;
        await BeginVerifiedFlow(true,grant);
    }
}
