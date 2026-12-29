namespace Xuji.Core;

// A request changes the order of one future download check. It does not grant
// access to a source, start the worker, or reserve any upload or render work.
public sealed record WatchDownloadPriority(string Show,int Subject,int Season,int Episode,string Title,
    string Token,DateTimeOffset RequestedAt){
    public bool Matches(string show,int subject,int season,int episode)=>
        Show==show&&Subject==subject&&Season==season&&Episode==episode;
}
public sealed record WatchPriorityState(WatchDownloadPriority? Pending,bool CanRequest,bool Selected,string Reason){
    internal DateTimeOffset? RefreshAfter {get;init;}
}

public sealed partial class Store {
    // Keep the canonical SQLite text for the offline backup allow-list. These
    // are installed only when the first authorized request is written. An off/on
    // pair between worker ticks must revoke the old request in the first commit.
    static string PriorityTrigger(string name,string action,string predicate)=>
        $"CREATE TRIGGER watch_priority_{name} AFTER {action} BEGIN DELETE FROM watch_download_priority WHERE {predicate}; END";
    internal static readonly string[] WatchPriorityTriggers=[
        PriorityTrigger("permission","UPDATE OF tracking,download,site,local ON shows",
            "show=OLD.id AND (NEW.tracking=0 OR NEW.download=0 OR NEW.site<>OLD.site OR NEW.local<>OLD.local)"),
        PriorityTrigger("removed","DELETE ON shows","show=OLD.id"),
        PriorityTrigger("review","INSERT ON review_blocks",
            "show=NEW.show_id AND (NEW.season=0 OR (season=NEW.season AND (NEW.episode=0 OR episode=NEW.episode)))"),
        PriorityTrigger("unbind","DELETE ON bangumi_binding","show=OLD.show_id"),
        PriorityTrigger("binding","UPDATE ON bangumi_binding",
            "show=OLD.show_id AND (show<>NEW.show_id OR subject<>NEW.subject)"),
        PriorityTrigger("rebind","INSERT ON bangumi_binding","show=NEW.show_id AND subject<>NEW.subject"),
        // SaveBangumiCalendar replaces rows. A weekday change is harmless.
        "CREATE TRIGGER watch_priority_calendar BEFORE INSERT ON bangumi_calendar BEGIN DELETE FROM watch_download_priority "+
            "WHERE subject=NEW.subject AND EXISTS(SELECT 1 FROM bangumi_calendar WHERE subject=NEW.subject "+
            "AND (name<>NEW.name OR cn<>NEW.cn OR year<>NEW.year)); END",
        PriorityTrigger("page","INSERT ON source_page","show=NEW.show AND NEW.chosen<>'' AND season<>NEW.season"),
        PriorityTrigger("source","UPDATE OF chosen,season ON source_page",
            "show=NEW.show AND NEW.chosen<>'' AND season<>NEW.season"),
        PriorityTrigger("pin","INSERT ON source_pin","show=NEW.show AND NEW.provider<>'' AND season<>NEW.season")
    ];
    void InitWatchPriority(){
        Exec("""
            CREATE TABLE IF NOT EXISTS watch_download_priority(
                slot INTEGER PRIMARY KEY CHECK(slot=1),show TEXT NOT NULL,subject INTEGER NOT NULL,
                season INTEGER NOT NULL,episode INTEGER NOT NULL,title TEXT NOT NULL,token TEXT NOT NULL,
                requested INTEGER NOT NULL,subscription INTEGER NOT NULL)
            """);
        foreach(var sql in WatchPriorityTriggers)Exec(sql.Replace("CREATE TRIGGER ","CREATE TRIGGER IF NOT EXISTS "));
    }
    public WatchDownloadPriority? GetWatchPriority(){
        if(!MigrationTable("watch_download_priority"))return null;
        WatchDownloadPriority pending;
        long subscription;
        using(var query=Cmd("SELECT show,subject,season,episode,title,token,requested,subscription FROM watch_download_priority WHERE slot=1"))
        using(var row=query.ExecuteReader()){
            // This optional hint is read on every worker tick. Reject an
            // invalid row before narrowing integers or constructing a date.
            if(!row.Read()||row[0] is not string show||string.IsNullOrWhiteSpace(show)||
               row[1] is not long subject||subject is <=0 or >int.MaxValue||
               row[2] is not long season||season is <1 or >9999||
               row[3] is not long episode||episode is <1 or >99999||
               row[4] is not string title||string.IsNullOrWhiteSpace(title)||
               row[5] is not string token||!Guid.TryParseExact(token,"N",out var id)||id==Guid.Empty||
               row[6] is not long ticks||ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks||
               row[7] is not long revision||revision<0)return null;
            pending=new(show,(int)subject,(int)season,(int)episode,title,token,new(ticks,TimeSpan.Zero));
            subscription=revision;
        }
        // An excluded episode must not reappear when the user widens the
        // range later, even if the scheduler was stopped during both edits.
        return subscription==SubscriptionRevision(pending.Show,pending.Season)?pending:null;
    }
    bool ForgetWatchPriority(WatchDownloadPriority expected){
        if(!MigrationTable("watch_download_priority"))return false;
        using var q=Cmd("""
            DELETE FROM watch_download_priority
            WHERE slot=1 AND show=$0 AND subject=$1 AND season=$2 AND episode=$3 AND token=$4
            """,expected.Show,expected.Subject,expected.Season,expected.Episode,expected.Token);
        return q.ExecuteNonQuery()==1;
    }
    public bool CancelWatchPriority(WatchDownloadPriority expected)=>Atomic(()=>{
        if(GetWatchPriority()!=expected||!ForgetWatchPriority(expected))return false;
        Event("WATCH_PRIORITY_CANCEL",$"{expected.Title} 第 {expected.Episode} 集 · 已取消优先检查");
        return true;
    });
    public WatchPriorityState CheckWatchPriority(string show,int subject,int season,int episode){
        WatchPriorityState result=null!;
        ReadHome(()=>result=InspectWatchPriority(show,subject,season,episode,GetWatchPriority()));
        return result;
    }
    public WatchDownloadPriority SetWatchPriority(string show,int subject,int season,int episode,string? expectedToken=null)=>Atomic(()=>{
        var current=GetWatchPriority();
        if(current?.Matches(show,subject,season,episode)==true&&(expectedToken==null||expectedToken==current.Token))return current;
        if(current?.Token!=expectedToken)
            throw new InvalidOperationException("优先请求已更换、取消或领取，请刷新后重新选择。");
        var state=InspectWatchPriority(show,subject,season,episode,current);
        if(!state.CanRequest)throw new InvalidOperationException(state.Reason);
        var title=Shows().Single(s=>s.Id==show).Site;
        var next=new WatchDownloadPriority(show,subject,season,episode,title,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow);
        InitWatchPriority();
        Exec("INSERT OR REPLACE INTO watch_download_priority VALUES(1,$0,$1,$2,$3,$4,$5,$6,$7)",
            show,subject,season,episode,title,next.Token,next.RequestedAt.UtcTicks,SubscriptionRevision(show,season));
        Event("WATCH_PRIORITY",$"{title} 第 {episode} 集 · 已安排一次优先下载检查");
        return next;
    });

    // This runs in the same BEGIN IMMEDIATE as the worker's cursor and retry
    // writes. A normal or repair turn can still win while a request is pending.
    bool ClaimWatchPriority(WatchDownloadPriority priority,WatchGroup group){
        var route=group.Routes[0];
        if(group.RepairTier||group.Original!=null||group.Missing!=null||GetWatchPriority()!=priority||
           !priority.Matches(route.Show,BangumiFor(route.Show)??0,route.Season,route.Episode))return false;
        using(var q=Cmd("SELECT 1 FROM watch_retry WHERE show=$0 AND season=$1 AND episode=$2",
                  route.Show,route.Season,route.Episode))
            if(q.ExecuteScalar()!=null)return false;
        if(!InspectWatchPriority(route.Show,priority.Subject,route.Season,route.Episode,null).CanRequest)return false;
        var holds=OnlineWatchHolds();
        var proof=Proof(route.Show);
        var now=DateTimeOffset.UtcNow;
        if(proof!=null&&(proof.Subject!=priority.Subject||proof.Season!=priority.Season||proof.Title!=priority.Title||
           proof.At>now||now-proof.At>TimeSpan.FromHours(8)))return false;
        group.Routes.RemoveAll(r=>r.Show!=priority.Show||r.Season!=priority.Season||r.Episode!=priority.Episode||
            r.Original<=0||WatchHostPaused(holds,WatchHost(r))||!WatchRouteAllowed(r,priority.Subject)||
            proof!=null&&!ProofHasRoute(proof,r));
        return group.Routes.Count>0&&ForgetWatchPriority(priority);
    }

    static NativeAlias.Names PriorityWatchNames(ShowRow owner,BangumiEntry entry)=>
        new(owner.Site,[owner.Site,owner.Local,entry.Name,entry.Chinese,
            ..AliasNames(owner.Aliases),..AliasNames(owner.Aliases,"localAliases")]);
    // A collection may have been detached since a receipt was written. Use
    // the exact work name only to veto acceleration, never to bind an AID.
    bool HasUnboundPriorityPost(ShowRow owner,BangumiEntry entry,int episode){
        if(owner.Season!=""||owner.Upload||!MigrationTable("native_posts"))return false;
        using var query=Cmd("SELECT title FROM native_posts WHERE ep=$0",episode);
        using var rows=query.ExecuteReader();
        NativeAlias.Names? names=null;
        while(rows.Read()){
            names??=PriorityWatchNames(owner,entry);
            if(!names.Usable||names.Exact(ExistingOrder.Stem(rows.GetString(0))))return true;
        }
        return false;
    }

    // Called only for an explicit click or for the one selected request. Use
    // exact receipt keys. Never turn an already received file into a fast render.
    string WatchPriorityBlock(string show,int subject,int season,int episode,out ShowRow? owner){
        owner=null;
        if(string.IsNullOrWhiteSpace(show)||subject<=0||season is <1 or >9999||episode is <1 or >99999)
            return "请先选择已关联的作品、季和集。";
        owner=Shows().SingleOrDefault(x=>x.Id==show);
        if(owner==null||IsOfflineSample(owner)||IsShowRemoved(show))return "当前作品已移出或仅供离线演示。";
        if(!owner.Tracking||!owner.Download)return "请先在「我的追番」开启追踪和下载。";
        if(BangumiFor(show)!=subject||BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry||
           LocalOrdinal(owner,entry)!=season)return "条目或季号已变化，请刷新逐集进度。";
        if(IsReviewBlocked(show,season)||IsReviewBlocked(show,season,episode)||ReadRepair(show,season,episode) is {Ready:false})
            return "本集正在等待审核复核，请先处理复核。";
        if(!ReceptionRule(show,season).Includes(episode))return "本集不在分集订阅的接收范围内。";
        if(MigrationTable("watch_play")){
            using var query=Cmd("SELECT 1 FROM watch_play WHERE show=$0 AND season=$1 AND episode=$2",show,season,episode);
            if(query.ExecuteScalar()!=null)return "本集已有接收记录，缺失或替换原片由原流程核对。";
        }
        if(MigrationTable("local_intake")){
            using var query=Cmd("SELECT 1 FROM local_intake WHERE show_id=$0 AND season=$1 AND episode=$2",show,season,episode);
            if(query.ExecuteScalar()!=null)return "本集已进入接收或出片流程。";
        }
        if(ExistingWatchPost(owner,episode)||HasUnboundPriorityPost(owner,entry,episode)||ReadVerifiedPublished(show,season,episode)||
           RequiresPublicSeriesOriginal(show,subject,season,episode)||PriorArrival(show,season,episode)!=null)
            return "本集已有稿件或提交记录，请先在投稿工作台核对。";
        return "";
    }
    WatchPriorityState InspectWatchPriority(string show,int subject,int season,int episode,WatchDownloadPriority? pending){
        bool selected=pending?.Matches(show,subject,season,episode)==true;
        WatchPriorityState Stop(string reason)=>new(pending,false,selected,reason);
        WatchPriorityState Ready(string reason)=>new(pending,!selected,selected,reason);
        var block=WatchPriorityBlock(show,subject,season,episode,out var owner);
        if(block!="")return Stop(block);
        if(!WatchAllowed(owner!,subject,season))return Stop("准备队列或本番已暂停，恢复后再检查。");
        if(ReadRepair(show,season,episode)!=null)return Stop("本集已在补档流程中，按补档顺序处理。");
        if(!ProgrammeEpisodeAllowed(show,subject,season,episode))return Stop("集号超出本季核实范围，请先核对集数。");
        var state=ReadQueueSourceState();
        var probe=new EpisodeSourceProbe(episode);
        var preview=QueueDownloadPreview(owner!,subject,season,state,probe).GetValueOrDefault(episode);
        if(preview==null)return Stop("没有本集的可用分集记录，请先查看选源。");
        if(preview.WaitingSimplified)return Ready("仍在查找简中，等待结束后再检查本集。") with{RefreshAfter=state.Now.AddMinutes(1)};
        if(preview.Candidate==""){
            if(probe.HeldHosts.Count>0)return Stop("线路暂时受限，恢复后再检查本集。");
            if(preview.RefreshRequired)return Stop("来源记录已变化或过期，请更新分集后重试。");
            return Stop(preview.Status+"，请先查看选源。");
        }
        if(state.Retries.TryGetValue((show,season,episode),out var due))
            return Ready($"本集正在等待重试，最早于 {due.ToLocalTime():MM-dd HH:mm} 再检查。") with{RefreshAfter=due};
        return Ready("下次可用时优先检查这一集，不打断当前下载。");
    }
}
