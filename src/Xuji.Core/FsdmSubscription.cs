namespace Xuji.Core;

// An unbound target is an offline proposal, not a search result or a download grant.
public sealed record FsdmFeedTarget(SourceCandidate Hit,int Subject,bool CanDownload,string Host,
    bool Replacing,string PriorStatus,string Stamp){
    public bool RequiresBinding=>!Hit.Bound;
}

public sealed partial class Store {
    public FsdmFeedTarget FsdmSubscriptionTarget(string show,int subject){
        FsdmFeedTarget? result=null;
        ReadHome(()=>result=CurrentFsdmTarget(show,subject));
        return result!;
    }
    FsdmFeedTarget CurrentFsdmTarget(string show,int subject){
        ShelfStopped();
        var owner=Shows().SingleOrDefault(x=>x.Id==show);
        if(owner==null||!owner.Tracking||subject<1||BangumiFor(show)!=subject||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)
            throw new InvalidOperationException("先开启追踪并关联正确的 Bangumi 条目。");
        InitShelf();
        var season=WatchSeason(owner,entry);
        if(season<1||!WatchAllowed(owner,subject,season))
            throw new InvalidOperationException("季号冲突、暂停或待复核，请先核对番剧。");
        if(PinnedSource(show,season) is not ("" or "FSDM"))
            throw new InvalidOperationException($"第 {season} 季已固定其他来源，未更改。");
        if(OnlineWatchHolds().Contains(FsdmHost,StringComparer.OrdinalIgnoreCase)||
           FeedPauses().Any(x=>x.Source=="FSDM"||x.Host.Equals(FsdmHost,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("番薯动漫仍在暂停中。请先核查站点并按原有流程复核，订阅不能解除暂停。");
        var candidates=SourceCandidates(show,season).Where(x=>x.Source=="FSDM").ToArray();
        var matches=candidates.Where(x=>x.Bound).ToArray();
        var prior=AutoFeeds(show).SingleOrDefault(x=>x.Source=="FSDM"&&x.Season==season);
        var hit=matches.Length==0&&prior==null?MigratedFsdmTarget(owner,entry,season,candidates):
            matches.Length==1&&matches[0].Verdict=="精确"?matches[0]:
            throw new InvalidOperationException($"请先在「来源与分集」核对第 {season} 季原站绑定和历史订阅。");
        if(hit.Bound)CurrentChoice(hit);
        var (detail,_)=PublicDetail(hit);
        if(detail.IdnHost!=FsdmHost||LegacyFsdmDetail(show) is {} legacy&&legacy!=detail)
            throw new InvalidOperationException("原站详情地址与旧名单编号不符。");
        var revision=hit.Bound?CurrentPack(hit).Revision:"";
        if(PackLine(revision) is {Shift:not 0})
            throw new InvalidOperationException("当前分集使用偏移量，请核对实际集号后再订阅。");
        return new(hit,subject,owner.Download,FsdmHost,prior is {Url.Length:>0},prior?.Status??"",
            FeedKey(new{binding=AutoBinding(hit),revision,candidates,prior=prior?.Key,epoch=SourcePolicyEpoch()}));
    }
    SourceCandidate MigratedFsdmTarget(ShowRow owner,BangumiEntry entry,int season,SourceCandidate[] candidates){
        const string problem="未找到唯一的旧站编号与 Bangumi 对应关系。请先到「来源与分集」核对原站作品。";
        if(LegacyFsdmDetail(owner.Id) is not {} detail||!Provider("FSDM").Enabled||
           string.IsNullOrWhiteSpace(owner.Site)||owner.Site.Length>512||owner.Site.Any(char.IsControl))
            throw new InvalidOperationException(problem);
        // The migration ledger proves only that the ID came from monitor_map. Recheck both
        // directions against the current calendar, including aliases of removed namesakes.
        static WatchIdentity Names(ShowRow row)=>WatchNames(new[]{row.Site,row.Local}
            .Concat(AliasNames(row.Aliases)).Concat(AliasNames(row.Aliases,"localAliases")));
        static WatchIdentity Subject(BangumiEntry item)=>WatchNames([item.Name,item.Chinese],item.Year);
        static bool Match(WatchIdentity a,WatchIdentity b)=>a.Keys.Intersect(b.Keys).Any()&&
            (a.Conflict||b.Conflict||a.Season==b.Season&&(a.Year==0||b.Year==0||a.Year==b.Year));
        var left=Names(owner);
        var right=Subject(entry);
        var (names,year)=CandidateNames(owner.Id,season);
        if(left.Conflict||right.Conflict||!Match(left,right)||
           (left.Season==0?1:left.Season)!=season||
           Shows().Any(s=>s.Id!=owner.Id&&Match(Names(s),right))||
           BangumiEntries().Any(e=>e.Id!=entry.Id&&Match(left,Subject(e)))||
           SourceMatching.Classify(owner.Site,names,season,year)!="精确")
            throw new InvalidOperationException(problem);
        var proposal=new SourceCandidate(owner.Id,season,"FSDM",Provider("FSDM").Name,
            owner.Site,detail.AbsoluteUri,"精确",false);
        if(candidates.Length!=0&&(candidates.Length!=1||candidates[0]!=proposal))
            throw new InvalidOperationException("原站已有不同的候选，未替换。请在「来源与分集」核对。");
        using var guard=Cmd("""
            SELECT 1 FROM source_page WHERE provider='FSDM' AND
                ((show=$0 AND season=$1 AND (chosen!='' OR revision!='' OR episodes!='[]')) OR
                 (chosen=$2 AND (show!=$0 OR season!=$1)))
            """,owner.Id,season,proposal.Link);
        if(guard.ExecuteScalar()!=null)throw new InvalidOperationException(problem);
        return proposal;
    }
    public void SaveFsdmSubscription(FsdmFeedTarget expected,string address,bool polling,bool download,bool replace,
        bool confirmLegacyBinding=false)=>Atomic(()=>SaveFsdmInTransaction(expected,address,polling,download,replace,confirmLegacyBinding));
    bool SaveFsdmInTransaction(FsdmFeedTarget expected,string address,bool polling,bool download,bool replace,bool confirmLegacyBinding){
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri))
            throw new ArgumentException("请输入站点提供的完整公开 HTTPS 订阅地址。");
        return SaveAutoFeedInTransaction(expected.Hit with{Bound=true},uri,polling,download,()=>{
            var actual=CurrentFsdmTarget(expected.Hit.Show,expected.Subject);
            if(actual!=expected)throw new InvalidOperationException("绑定、权限或订阅已变化，请关闭后重新打开。");
            if(uri.IdnHost!=actual.Host||uri.AbsolutePath=="/"||
               uri.AbsolutePath.StartsWith("/voddetail/",StringComparison.OrdinalIgnoreCase)||
               uri.AbsolutePath.StartsWith("/vodplay/",StringComparison.OrdinalIgnoreCase)||
               uri.AbsolutePath.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"须使用 {actual.Host} 的 RSS / Atom 频道地址，而不是详情、播放或视频地址。");
            if(download&&!actual.CanDownload)throw new InvalidOperationException("此番未开启下载，不能授权接收附件。");
            if(actual.Replacing&&!replace)throw new InvalidOperationException("请先确认替换此季现有的原站订阅。");
            if(actual.RequiresBinding){
                if(!confirmLegacyBinding)throw new InvalidOperationException("须确认旧站编号与本季作品的对应关系。");
                var hit=actual.Hit;
                // No scraping or simulated episode rows. Both this link and the grant are
                // rolled back if the final subscription validation fails.
                Exec("""
                    INSERT INTO source_page(provider,show,season,hits,chosen) VALUES('FSDM',$0,$1,$2,$3)
                    ON CONFLICT(provider,show,season) DO UPDATE SET chosen=excluded.chosen
                    WHERE chosen='' AND episodes='[]' AND revision=''
                    """,hit.Show,hit.Season,System.Text.Json.JsonSerializer.Serialize(new[]{new AnimeSearchHit(hit.Title,hit.Link)}),hit.Link);
                Event("SOURCE_BIND_MIGRATED",$"{hit.Show} S{hit.Season} · Bangumi {actual.Subject} · 手动确认旧站编号，尚未读取频道");
            }
        });
    }
}
