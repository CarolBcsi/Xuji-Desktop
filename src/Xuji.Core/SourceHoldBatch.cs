namespace Xuji.Core;

internal sealed record SourceHoldBatch(int Held,int Eligible,SourceHoldReview[] Results,bool Interrupted){
    internal int Resumed=>Results.Count(r=>r.Resumed);
    internal int Scheduled=>Results.Sum(r=>r.Scheduled);
    internal int Skipped=>Held-Results.Length;
    internal string Message=>(Interrupted?"设置或运行状态已变化，已停止本次复查。":"")+
        (Held==0?"当前没有暂停的站点。":Eligible==0?"当前没有已到期且可复查的授权目录。":
            $"已复查 {Results.Length} 站，恢复 {Resumed} 站，仍暂停 {Results.Length-Resumed} 站，跳过 {Skipped} 站。")+
        (Scheduled>0?$"已提前安排 {Scheduled} 部查集。":"");
}

public sealed partial class Store {
    sealed record BatchSite(SourceProvider Provider,string Host,long Since,
        (ShowRow Owner,BangumiEntry Entry,int Season,string Keyword,SourceCandidate? Bound) Target);

    static bool BatchSiteFailure(Exception e)=>e is InvalidOperationException or InvalidDataException or
        ArgumentException or IOException or UnauthorizedAccessException or TimeoutException or
        HttpRequestException or System.Text.Json.JsonException;

    bool BatchAvailable()=>Control().Intent is "stopped"||
        Control().Intent=="simulation"&&Dispatch().Mode==WorkMode.Prepare&&
        !Pauses().Any(p=>p.Paused&&p.Scope=="preparation");

    (int Held,BatchSite[] Sites) SourceHoldCandidates(CancellationToken ct){
        var held=WatchHostStatuses().Where(x=>x.Held).ToArray();
        if(held.Length==0||!BatchAvailable())return (held.Length,[]);
        var hosts=OnlineWatchHolds();
        var now=DateTimeOffset.UtcNow;
        var sites=new List<BatchSite>();
        foreach(var row in held.OrderBy(r=>r.ReviewAfter).ThenBy(r=>r.Host,StringComparer.Ordinal)){
            ct.ThrowIfCancellationRequested();
            if(row.HeldSinceUnix is not >0||row.ReviewAfter is not {} due||due>now||
               hosts.Any(h=>h!=row.Host&&WatchHostPaused([h],row.Host)))continue;
            try{
                var provider=ReviewProvider(row.Host);
                if(provider.Id=="AniCh"&&AniChAccount()==null)continue;
                sites.Add(new(provider,row.Host,row.HeldSinceUnix.Value,ReviewTarget(provider)));
            }catch(Exception e)when(BatchSiteFailure(e)){/* Unavailable, ambiguous or not authorized. */}
        }
        return (held.Length,sites.ToArray());
    }
    internal int ReviewableSourceHoldCount()=>SourceHoldCandidates(default).Sites.Length;

    long BatchPermissionEpoch(){
        using var q=Cmd("""
            SELECT coalesce(max(id),0) FROM events
            WHERE kind IN ('PERMISSION','ANICH_LOGIN','ANICH_LOGOUT')
            """);
        return (long)q.ExecuteScalar()!;
    }

    // One explicit click, one frozen set. Skip a newly delayed or independently
    // cleared host. A new hold never joins this batch. Only the single-site
    // reviewer may record fresh evidence for a later public catalogue read.
    internal async Task<SourceHoldBatch> ReviewSourceHoldsAsync(CancellationToken ct,
        IProgress<SourceHoldReview>? progress=null,Func<string,HttpMessageHandler>? transport=null,
        AniChCatalogSchedule? schedule=null){
        ct.ThrowIfCancellationRequested();
        var control=Control();
        var network=SourceNetwork.Mode;
        var epoch=SourcePolicyEpoch();
        var permissions=BatchPermissionEpoch();
        var (held,sites)=SourceHoldCandidates(ct);
        var results=new List<SourceHoldReview>();
        bool Current()=>Control()==control&&SourceNetwork.Mode==network&&BatchAvailable()&&
            SourcePolicyEpoch()==epoch&&BatchPermissionEpoch()==permissions;
        SourceHoldBatch Finish(bool interrupted)=>new(held,sites.Length,results.ToArray(),interrupted);
        foreach(var site in sites){
            ct.ThrowIfCancellationRequested();
            if(!Current())return Finish(true);
            if(OnlineWatchHolds().Any(h=>h!=site.Host&&WatchHostPaused([h],site.Host)))continue;
            SourceHoldReview result;
            try{
                var provider=ReviewProvider(site.Host);
                if(provider!=site.Provider||ReviewTarget(provider)!=site.Target)return Finish(true);
                if(!WatchHostStatuses().Any(r=>r.Held&&r.Host==site.Host&&r.HeldSinceUnix==site.Since&&
                    r.ReviewAfter<=DateTimeOffset.UtcNow))continue;
                using var handler=transport?.Invoke(site.Host);
                if(!Current())return Finish(true);
                // The single-site path owns the database reservation, shared
                // request gate, exact URL, timeout, validation and Retry-After.
                result=await ReviewSourceHoldAsync(provider.Id,site.Host,site.Since,ct,handler,schedule:schedule)
                    .ConfigureAwait(false);
            }catch(Exception e)when(!ct.IsCancellationRequested&&BatchSiteFailure(e)){
                if(!Current())return Finish(true);
                continue;
            }
            ct.ThrowIfCancellationRequested();
            results.Add(result);
            progress?.Report(result);
            if(!Current())return Finish(true);
        }
        ct.ThrowIfCancellationRequested();
        return Finish(false);
    }
}
