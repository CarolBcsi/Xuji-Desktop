namespace Xuji.Core;

internal sealed record SourceHoldReview(string SourceId,string Host,long HeldSince,bool Resumed,int Scheduled,string Message);

public sealed partial class Store {
    // The host and timestamp identify an existing hold. They are never used to
    // construct a request. Only the corresponding built-in catalog may be read.
    internal SourceProvider ReviewProvider(string host){
        var matches=CatalogOwners(host);
        if(matches.Length!=1)
            throw new InvalidOperationException("该主机没有唯一的内置目录。媒体线路和其他服务的暂停不能通过目录查询解除。");
        var provider=matches[0];
        if(!AllowedCatalogOwner(provider,host))
            throw new InvalidOperationException("该来源未开启、未授权下载或尚未适配，保留暂停。");
        if(provider.Id!="AniCh"&&!provider.IsAnimekoRule&&LookupAddress(provider,"")?.IdnHost!=host)
            throw new InvalidOperationException("原始公开目录入口不符，保留暂停。");
        if(FeedPauses().Any(p=>p.Source==provider.Id||WatchHostPaused([p.Host],host)))
            throw new InvalidOperationException("该来源另有订阅暂停，保留目录暂停。");
        return provider;
    }

    (ShowRow Owner,BangumiEntry Entry,int Season,string Keyword,SourceCandidate? Bound) ReviewTarget(SourceProvider provider,int offset=0){
        var entries=BangumiEntries().ToDictionary(e=>e.Id);
        var bound=new HashSet<string>(StringComparer.Ordinal);
        using(var q=Cmd("SELECT show FROM source_page WHERE provider=$0 AND chosen<>''",provider.Id))
        using(var r=q.ExecuteReader())while(r.Read())bound.Add(r.GetString(0));
        var targets=new List<(ShowRow,BangumiEntry,int,string,SourceCandidate?)>();
        foreach(var row in Shows().Where(s=>s.Tracking&&(s.Download||provider.IsAnimekoRule)&&!IsOfflineSample(s)).OrderByDescending(s=>bound.Contains(s.Id))){
            if(BangumiFor(row.Id) is not int id||!entries.TryGetValue(id,out var entry))continue;
            var season=WatchSeason(row,entry);
            if(season<=0||!WatchAllowed(row,id,season))continue;
            var pin=PinnedSource(row.Id,season);
            if(pin!=""&&pin!=provider.Id)continue;
            var hit=SourceCandidates(row.Id,season).SingleOrDefault(x=>x.Source==provider.Id&&x.Bound);
            if(hit!=null&&hit.Verdict!="精确")continue;
            try{targets.Add((row,entry,season,SearchSpellings(row,entry,season)[0],hit));}
            catch(InvalidDataException){continue;}
            if(targets.Count>offset)return targets[offset];
        }
        if(targets.Count>0)return targets[offset%targets.Count];
        throw new InvalidOperationException("没有该站可复核的已授权追踪条目，未请求站点。");
    }

    sealed class ReviewLookup(HttpMessageHandler inner,string host,Action guard,bool anonymous):DelegatingHandler(inner){
        internal bool Sent{get;private set;}
        internal bool Refused{get;private set;}
        internal WatchCatalogBackoff? Denial{get;private set;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(Sent||request.RequestUri is not {Scheme:"https",IsDefaultPort:true,UserInfo.Length:0} url||url.IdnHost!=host)
                throw new InvalidOperationException("目录复核目标不符。");
            if(anonymous){
                request.Headers.Remove("Cookie");
                if(request.Headers.NonValidated.Contains("Proxy-Authorization")||
                   (request.Headers.NonValidated.Contains("Authorization")||request.Headers.NonValidated.Contains("apikey")||
                    host==RiceCatalog)&&!BuiltInPublicSearch(request))
                    throw new InvalidOperationException("该站需要身份授权，保留暂停。");
            }
            guard();Sent=true;
            var response=await base.SendAsync(request,ct).ConfigureAwait(false);
            bool retry=response.Headers.NonValidated.Contains("Retry-After");
            if(retry||response.StatusCode!=System.Net.HttpStatusCode.OK||
               response.Headers.NonValidated.Contains("WWW-Authenticate")||
               response.Headers.NonValidated.Contains("Proxy-Authenticate")||
               response.RequestMessage?.RequestUri is {} actual&&actual!=url){
                Refused=retry||(int)response.StatusCode is 401 or 403 or 407 or 412 or 429 or 451 or 456;
                Denial=WatchCatalogBackoff.Measure(response,url,true);
                response.Dispose();
                throw new InvalidDataException("目录未返回可用响应。");
            }
            return response;
        }
    }

    internal async Task<SourceHoldReview> ReviewSourceHoldAsync(string sourceId,string host,long expectedHeldSince,
        CancellationToken ct,HttpMessageHandler? transport=null,WatchCatalogPermit? automatic=null,
        AniChCatalogSchedule? schedule=null){
        ct.ThrowIfCancellationRequested();
        bool catalogOnly=automatic is {Public:true}&&host==RicePlayer&&sourceId==RiceFlowId;
        var catalogHost=catalogOnly?RiceCatalog:host;
        var provider=ReviewProvider(catalogHost);
        if(provider.Id!=sourceId)throw new InvalidOperationException("来源与暂停站点不符，请刷新来源。");
        var control=Control();
        var related=host==RiceCatalog&&automatic!=null?DueRiceMetadata(control.Generation):null;
        var epoch=SourcePolicyEpoch();
        var network=SourceNetwork.Mode;
        int offset=0;
        if(automatic is {Public:true}){
            using var count=Cmd("SELECT failures FROM online_watch_public_review WHERE host=$0 AND since=$1 AND version=$2",
                host,expectedHeldSince,automatic.Version);
            if(count.ExecuteScalar() is long n&&n is >=0 and <=1000000)offset=(int)n;
        }
        var target=ReviewTarget(provider,offset);
        var login=sourceId=="AniCh"?AniChAccount():null;
        if(sourceId=="AniCh"&&login==null)throw new InvalidOperationException("AniCh 未登录，保留暂停。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        long reservedUntil=0;
        WatchCatalogPermit? claimed=null;
        int failures=0;
        void Guard()=>Verify(false);
        void Verify(bool localTimeout){
            if(localTimeout)ct.ThrowIfCancellationRequested();
            else limit.Token.ThrowIfCancellationRequested();
            if(automatic!=null&&(automatic.Host!=host||automatic.Source!=sourceId||automatic.Since!=expectedHeldSince||
               control!=("simulation",automatic.Generation)||Dispatch().Mode!=WorkMode.Prepare||
               Pauses().Any(p=>p.Paused&&p.Scope=="preparation")||
               !CurrentCatalogPermit(automatic,reservedUntil!=0)||
               host==RiceCatalog&&DueRiceMetadata(control.Generation)!=related||
               ConflictingReviewHold(host)))
                throw new InvalidOperationException("目录限频或准备状态已变化，保留暂停。");
            if(reservedUntil!=0){
                if(claimed!=null&&!CurrentCatalogPermit(claimed,true))
                    throw new InvalidOperationException("目录复核资格已变更，保留暂停。");
                using var probe=Cmd("SELECT due FROM online_watch_probe WHERE host=$0 AND since=$1",host,expectedHeldSince);
                if(probe.ExecuteScalar() is not long deadline||deadline!=reservedUntil)
                    throw new InvalidOperationException("复核期限已变化，保留暂停。");
            }
            if(Control()!=control||control.Intent!="stopped"&&(control.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)||
               SourcePolicyEpoch()!=epoch||SourceNetwork.Mode!=network||ReviewProvider(catalogHost)!=provider||
               !WatchAllowed(target.Owner,target.Entry.Id,target.Season)||ShelfShow(target.Owner.Id,target.Season)!=target.Owner||
               !BangumiEntries().Contains(target.Entry)||WatchSeason(target.Owner,target.Entry)!=target.Season||
               SourceCandidates(target.Owner.Id,target.Season).SingleOrDefault(x=>x.Source==sourceId&&x.Bound)!=target.Bound||
               sourceId=="AniCh"&&AniChAccount()!=login)
                throw new InvalidOperationException("运行代次、账号、来源或名单已变化，未解除暂停。");
            using var q=Cmd("SELECT since FROM online_watch_hold WHERE host=$0",host);
            if(q.ExecuteScalar() is not long since||since!=expectedHeldSince||since<=0||
               since>DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds())
                throw new InvalidOperationException("暂停记录已变化或尚未满一小时，请刷新来源。");
        }
        InitOnlineWatch();
        // Reserve before issuing traffic so two windows or a restart cannot
        // duplicate a check. A failed request never deletes or replaces a hold.
        Atomic(()=>{
            WatchProbeTables();
            Guard();
            var now=DateTimeOffset.UtcNow;
            using var q=Cmd("SELECT due FROM online_watch_probe WHERE host=$0 AND since=$1",host,expectedHeldSince);
            var due=q.ExecuteScalar() as long?;
            if(due>now.ToUnixTimeSeconds()||automatic!=null&&(due==null||due<expectedHeldSince+3600))
                throw new InvalidOperationException("本次暂停已复核或正在核实，暂不重复请求。");
            if(automatic!=null){
                if(ReviewTurnBusy(now.ToUnixTimeSeconds()))throw new InvalidOperationException("本分钟已安排目录复核。");
                Exec("INSERT OR REPLACE INTO online_watch_review_turn VALUES(1,$0)",WatchCatalogBackoff.Deadline(now.AddMinutes(1)));
            }
            claimed=ReadCatalogPermit(host,expectedHeldSince,control.Generation);
            if(automatic!=null&&claimed!=automatic)
                throw new InvalidOperationException("本轮目录自动复核已被领取。");
            if(claimed!=null){
                if(claimed.Source!=sourceId)throw new InvalidOperationException("原始目录已变更。");
                if(claimed.Public){
                    using var count=Cmd("SELECT failures FROM online_watch_public_review WHERE host=$0",host);
                    failures=(int)Math.Clamp((long)count.ExecuteScalar()!,0,1000000);
                    Exec("UPDATE online_watch_public_review SET reserved=1 WHERE host=$0",host);
                }else Exec("UPDATE online_watch_catalog_limit SET reserved=1 WHERE host=$0",host);
            }
            reservedUntil=WatchCatalogBackoff.Deadline(now.AddMinutes(claimed?.Public==true?60:1));
            ExtendWatchProbe(host,expectedHeldSince,reservedUntil);
            return true;
        });
        using var probe=new ReviewLookup(transport??new CatalogTransport(SourceNetwork.SingleCatalogRequest(),CatalogRequestPolicy.Shared),
            catalogHost,Guard,provider.IsAnimekoRule||automatic!=null&&sourceId!="AniCh");
        try{
            AnimeSearchHit[] hits;
            var (names,year)=CandidateNames(target.Owner.Id,target.Season);
            if(login is {} account){
                var rows=await (schedule??AniChRequests).Read(
                    ()=>AniChClient.ReadSearchPageAsync(target.Keyword,0,account.Token,limit.Token,probe),
                    Guard,_=>{},limit.Token).ConfigureAwait(false);
                hits=rows.Select(h=>new AnimeSearchHit(h.Title,"AniCh-"+h.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            }else{
                using var client=new HttpClient(probe,false){Timeout=Timeout.InfiniteTimeSpan};
                if(provider.IsAnimekoRule&&provider.Subscription is {} rule){
                    hits=await ReadSubscriptionReview(client,rule,target.Keyword,names,target.Season,year,limit.Token).ConfigureAwait(false);
                }else if(sourceId=="FSDM"){
                    var page=await ReadLookupAsync(client,LookupAddress(provider,"")!,false,limit.Token).ConfigureAwait(false);
                    // The valid seven-day schedule can omit an older target.
                    RejectLoginPage(page);
                    hits=WeekTitles(page,names,target.Season,year);
                }else{
                    var page=await ReadSearchAsync(client,provider.Profile!,target.Keyword,limit.Token).ConfigureAwait(false);
                    RejectLoginPage(page);
                    RejectVerificationPage(page);
                    hits=ReadSourceHits(provider,page);
                }
            }
            if(sourceId!="FSDM"||automatic!=null){
                if(hits.Length is 0 or >500||hits.Any(h=>h.Title.Length is 0 or >512||h.Title.Any(char.IsControl))||
                   hits.GroupBy(h=>h.Link).Any(g=>g.Select(h=>h.Title).Distinct().Skip(1).Any()))
                    throw new InvalidDataException("目录内容不足。");
                var labels=SourceMatching.ClassifyAll(hits.Select(h=>h.Title).ToArray(),names,target.Season,year);
                int exact=Array.IndexOf(labels,"精确");
                if(exact<0||labels.Count(label=>label=="精确")!=1||
                   target.Bound is {} hit&&hits[exact]!=new AnimeSearchHit(hit.Title,hit.Link)||
                   UsesBangumiCatalog(provider.Name)&&hits[exact].Link!=target.Entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    throw new InvalidDataException("无法核实对应作品。");
            }
        }catch(Exception e)when((!ct.IsCancellationRequested||probe.Denial!=null||!probe.Sent)&&e is not OutOfMemoryException){
            if(!probe.Sent){
                // A hold or a cancellation while waiting at the shared gate
                // did not send anything. Keep the existing cooldown.
                if(claimed!=null)Exec(claimed.Public?"""
                    UPDATE online_watch_public_review SET reserved=0 WHERE host=$0 AND since=$1
                    AND provider=$2 AND reserved=1 AND version=$3
                    """:"""
                    UPDATE online_watch_catalog_limit SET reserved=0 WHERE host=$0 AND since=$1
                    AND provider=$2 AND reserved=1 AND version=$3
                    """,host,expectedHeldSince,sourceId,claimed.Version);
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("复核条件变化，未发送目录请求。",e);
            }
            bool denied=probe.Refused||WatchHold(e)||e is UnauthorizedAccessException;
            string reason=denied?"站点暂停":"目录未核实";
            var category=probe.Denial switch{
                {Status:>=300 and <=599} d=>"HTTP "+d.Status,
                {Known:false} or {RetryAt:not null}=>"服务端要求等待（Retry-After）",
                _ when e is TimeoutException or OperationCanceledException or HttpRequestException or IOException=>WatchOutcome.Transport(e),
                _ when denied=>WatchOutcome.HoldReason(e.Message),
                _=>"目录结构或作品匹配未确认"
            };
            bool publicReview=sourceId!="AniCh"&&(probe.Denial?.PublicReview==true||
                catalogOnly&&probe.Denial is {Automatic:true}||
                claimed?.Public==true&&probe.Denial is {Known:true,Catalog:true,Status:408 or 500 or 502 or 503 or 504 or 522}||
                probe.Denial==null&&(category is "站点要求验证" or "站点要求滑块验证"||
                    !denied&&e is InvalidDataException or TimeoutException or OperationCanceledException or
                        HttpRequestException{StatusCode:null} or IOException));
            var due=DateTimeOffset.UtcNow.AddMinutes(publicReview?60*Math.Min(24,1<<Math.Min(5,failures)):denied||claimed?.Public==true?60:1);
            if(probe.Denial?.RetryAt is {} after&&after>due)due=after;
            Atomic(()=>{
                // Never shorten a concurrent server deadline. A stale response
                // can extend a cooldown but cannot recreate revoked permissions.
                bool valid=true;
                try{Verify(limit.IsCancellationRequested&&e is OperationCanceledException);}
                catch(Exception stale)when(stale is InvalidOperationException or OperationCanceledException){valid=false;}
                Exec("UPDATE online_watch_probe SET due=max(due,$0) WHERE host=$1 AND since=$2",
                    WatchCatalogBackoff.Deadline(due),host,expectedHeldSince);
                if(!valid){
                    if(!publicReview&&claimed!=null&&CurrentCatalogPermit(claimed,true))CancelCatalogRecovery(host);
                    return true;
                }
                if(claimed!=null)CancelCatalogRecovery(host);
                if(publicReview||probe.Denial is {Automatic:true}&&claimed!=null)
                    GrantCatalogPermit(host,expectedHeldSince,sourceId,publicReview,Math.Min(1000000,failures+1));
                return true;
            });
            ct.ThrowIfCancellationRequested();
            // Persist only the bounded category and the hold identity. Never log
            // the exception, keywords, redirects, response text or credentials.
            Event("ONLINE_WATCH_RECHECK",$"{host} · {reason} · {category} · {expectedHeldSince}");
            return new(sourceId,host,expectedHeldSince,false,0,reason+"（"+category+"），保留暂停。下次可复核 "+
                DateTimeOffset.FromUnixTimeSeconds(WatchCatalogBackoff.Deadline(due)).ToLocalTime().ToString("MM-dd HH:mm:ss")+"。");
        }
        return Atomic(()=>{
            Guard();
            if(catalogOnly){
                ConfirmRiceMetadata(expectedHeldSince);
                Event("ONLINE_WATCH_RECHECK",catalogHost+" · 目录可读");
                int scheduled=WakeReviewedSource(provider);
                return new SourceHoldReview(sourceId,host,expectedHeldSince,false,scheduled,
                    $"稀饭目录可读，提前查集 {scheduled} 部。播放站点仍暂停，未访问媒体。");
            }
            if(related!=null)ConfirmRiceMetadata(related.Since);
            using var q=Cmd("DELETE FROM online_watch_hold WHERE host=$0 AND since=$1",host,expectedHeldSince);
            if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("暂停记录已变化，请重新读取。");
            Exec("DELETE FROM online_watch_probe WHERE host=$0 AND since=$1",host,expectedHeldSince);
            CancelCatalogRecovery(host);
            Event("ONLINE_WATCH_RECHECK",host+" · "+(sourceId=="FSDM"?"公开周表可读":"目录可读"));
            Event("ONLINE_WATCH_REVIEW",host);
            int count=WakeReviewedSource(provider);
            return new SourceHoldReview(sourceId,host,expectedHeldSince,true,count,
                $"已核实 {provider.Name} 目录并解除本站暂停，提前查集 {count} 部。");
        });
    }
}
