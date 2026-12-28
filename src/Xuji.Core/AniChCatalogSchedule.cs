namespace Xuji.Core;

// Manual and automatic metadata requests share this gate. A delayed request must
// validate the account, watch policy and any newly persisted hold before I/O.
internal sealed class AniChCatalogSchedule(TimeSpan interval){
    readonly SemaphoreSlim gate=new(1,1);
    long next;
    internal async Task<T> Read<T>(Func<Task<T>> request,Action guard,Action<Exception> denied,CancellationToken ct){
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try{
            guard();
            long wait=next-Environment.TickCount64;
            if(wait>0)await Task.Delay(TimeSpan.FromMilliseconds(wait),ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            guard();
            next=Environment.TickCount64+(long)interval.TotalMilliseconds;
            try{return await request().ConfigureAwait(false);}
            catch(Exception e)when(e is InvalidDataException or HttpRequestException or PlayRateLimitedException){
                // Do this before waking another request, including on downloader
                // and discovery threads using different database connections.
                if(WatchCatalogBackoff.Of(e)!=null||Store.WatchHold(e)||e is InvalidDataException&&
                    (e.Message.Contains("返回网页")||e.Message.Contains("登录已失效")))denied(e);
                throw;
            }
        }finally{gate.Release();}
    }
}

public sealed partial class Store {
    internal static readonly AniChCatalogSchedule AniChRequests=new(TimeSpan.FromSeconds(5));
    void HoldAniChCatalog(Exception error,bool savedSession=true){
        if(WatchCatalogBackoff.Of(error) is {} retry)
            PauseCatalogResponse(AniChWatchHost,savedSession?retry:retry with{Catalog=false});
        else if(error is InvalidDataException&&error.Message.Contains("返回网页"))PauseWatchHost(AniChWatchHost,"站点要求验证");
        else PauseWatchHost(AniChWatchHost,error);
    }
    Task<T> ReadAniChMetadata<T>(Func<Task<T>> request,Action guard,CancellationToken ct)=>
        AniChRequests.Read(request,()=>AniChWatchGuard(guard,ct),e=>HoldAniChCatalog(e),ct);

    internal string AniChCatalogPause(){
        if(WatchHostPaused(OnlineWatchHolds(),AniChWatchHost)){
            var state=WatchHostStatuses().FirstOrDefault(s=>s.Held&&s.Host.Equals(AniChWatchHost,StringComparison.OrdinalIgnoreCase));
            string at=state?.HeldSince is {} since?$" · {since.ToLocalTime():MM-dd HH:mm}":"";
            string why=state?.Reason is {} reason?" · "+reason:"";
            string due=state?.ReviewAfter is {} reviewAt&&reviewAt>DateTimeOffset.UtcNow?
                $"最早可在 {reviewAt.ToLocalTime():MM-dd HH:mm} 复核。":"";
            return $"AniCh 目录已暂停{why}{at}。{due}可在「我的追番」中查看「暂停站点」。";
        }
        if(FeedPauses().Any(p=>p.Source=="AniCh"||WatchHostPaused([p.Host],AniChWatchHost)))
            return "AniCh 来源已暂停，未发送目录请求。";
        return Provider("AniCh").Enabled?"":"AniCh 来源已停用，未发送目录请求。";
    }

    // Browsing is independent of download authorisation. Recheck the saved
    // session after waiting, and never bind stale results to a changed login.
    internal async Task<T> ReadManualAniChMetadata<T>(Func<Task<T>> request,string? savedToken,
        CancellationToken ct,Action? guard=null,AniChCatalogSchedule? schedule=null){
        void Check(){
            ct.ThrowIfCancellationRequested();
            guard?.Invoke();
            if(AniChCatalogPause() is {Length:>0} pause)throw new InvalidDataException(pause);
            if(savedToken!=null&&AniChAccount()?.Token!=savedToken)
                throw new InvalidDataException("AniCh 登录信息已变化，请重新打开窗口核对。");
        }
        bool held=false;
        try{
            var response=await (schedule??AniChRequests).Read(request,Check,e=>{
                HoldAniChCatalog(e,savedToken is {Length:>0}&&AniChAccount()?.Token==savedToken);
                held=true;
            },ct)
                .ConfigureAwait(false);
            Check();
            return response;
        }catch(Exception)when(held){
            throw new InvalidDataException(AniChCatalogPause() is {Length:>0} why?why:"AniCh 站点拒绝请求，请查看暂停状态。");
        }
    }

    // Reuse a previously confirmed work identity for up to one catalogue cycle
    // plus a margin. Never extend the original match date on a direct refresh.
    // No playback URL, account material or subtitle choice is cached.
    internal static SourceCheck MarkAniChCheck(SourceCheck check,AniChWatchWork work,long generation)=>
        check with{CatalogWork=CatalogWorkKey(work.Link),AniChMatchAt=work.MatchedAt,
            ObservedAt=work.ObservedAt,AniChGeneration=generation,AniChScreened=work.Catalog!=null};

    internal AniChWatchWork? RecentAniChCatalog(string show,int season,DateTimeOffset now){
        var control=Control();
        if(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||!SourceDownloadAllowed("AniCh")||
            PinnedSource(show,season) is not ("" or "AniCh")||WatchHostPaused(OnlineWatchHolds(),AniChWatchHost)||
            FeedPauses().Any(p=>p.Source=="AniCh"||p.Host.Equals(AniChWatchHost,StringComparison.OrdinalIgnoreCase)))return null;
        var row=ShelfShow(show,season);
        if(!row.Download||BangumiFor(show) is not int subject||!WatchAllowed(row,subject,season)||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry||WatchSeason(row,entry)!=season)return null;
        var prior=SourceCandidates(show,season).Where(x=>x.Source=="AniCh"&&x.Bound).ToArray();
        if(prior is not [{Verdict:"精确"} hit]||!hit.Link.StartsWith("AniCh-",StringComparison.Ordinal)||
           !long.TryParse(hit.Link.AsSpan(6),out long id)||id<=0||hit.Link!="AniCh-"+id)return null;
        if(Proof(show) is not {Sites:not null} proof||proof.Subject!=subject||proof.Title!=row.Site||
           proof.Season!=season||proof.At>now)return null;
        var checks=proof.Sites.Where(s=>s!=null&&s.Provider==hit.Provider).ToArray();
        if(checks is not [{CatalogSource:"",Selected.Length:>0,AniChMatchAt:{} at,ObservedAt:{} read,AniChScreened:true} check]||
           check.AniChGeneration!=control.Generation||check.CatalogWork!=CatalogWorkKey(hit.Link)||
           check.ExactTitle!=hit.Title||check.Line!=AniChCatalogLine||at>read||read>proof.At||now-at>TimeSpan.FromHours(8))
            return null;
        var pack=CurrentPack(hit);
        if(PackLine(pack.Revision) is not {} map||map!=(hit.Link,AniChCatalogLine,check.Shift)||
           !pack.Episodes.SequenceEqual(check.Selected))return null;
        return new(id,hit.Title,check.Selected.Select(n=>n-check.Shift).ToArray()){MatchedAt=at,ObservedAt=read};
    }
}
