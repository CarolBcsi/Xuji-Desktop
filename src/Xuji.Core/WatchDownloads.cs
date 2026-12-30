using System.Text.Json;

namespace Xuji.Core;

// This receipt is distinct from a catalog scan. It never creates a library entry,
// invents a region or grants the offline submission worker permission to publish.
public sealed partial class Store {
    const string WatchKind="日历接力";
    sealed class WatchProgress(string prefix,IProgress<string> downstream):IProgress<string>{
        public void Report(string value)=>downstream.Report(prefix+" · "+value);
    }
    static IProgress<string>? ForEpisode(string label,string line,IProgress<string>? progress)=>
        progress==null?null:new WatchProgress(line==""?label:label+" · "+PlaybackIdentity.Site(line),progress);
    static string WatchDisplay(string name)=>name switch{
        "xfdmnext"=>"稀饭动漫","girigiri愛動漫"=>"GiriGiri","AniCh 备选"=>"AniCh","原站 FSDM"=>"番薯动漫",_=>name
    };
    static readonly string PublicIndexSource=FlowId("girigiri愛動漫");
    public static bool WatchSupported(string source)=>source=="AniCh"||source==PublicIndexSource||SupportsPlayPage(source);
    static string WatchHost(SourceRoute route)=>route.Source=="AniCh"?AniChWatchHost:
        route.Source==PublicIndexSource?"m3u8.girigirilove.com":PlayOrigin(route).IdnHost;
    static bool AutoLine(string source,EditionMark mark)=>CanWatch(mark);
    static bool TimingReference(string source,EditionMark mark)=>!mark.Extra&&mark.Language=="未知";
    bool EligibleWatchCaption(SourceRoute route,string? actual=null){
        var mark=PlaybackMark(route,actual);
        return CanStageLine(route.Source,mark)&&CurrentEdition(route.Show,route.Season).Accepts(mark);
    }
    sealed record WatchReceipt(DiscoveryEpisode Gap,int Subject,SourceRoute Route,string Source,string Digest,long Size,string Line){
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? MediaStamp{get;init;}
        public string? RepairOf{get;init;}
        public string AdLine{get;init;}="";
        public string InspectedCaption{get;init;}="";
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? ProgrammeWork{get;init;}
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int ProgrammeVotes{get;init;}
    }
    static readonly JsonSerializerOptions WatchJson=new(){AllowDuplicateProperties=false};
    void InitWatchReceipts()=>Exec("""
        CREATE TABLE IF NOT EXISTS watch_play(
            show TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
            receipt TEXT NOT NULL,intake INTEGER UNIQUE,PRIMARY KEY(show,season,episode));
        CREATE TABLE IF NOT EXISTS watch_retry(
            show TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
            due INTEGER NOT NULL,PRIMARY KEY(show,season,episode));
        """);
    WatchReceipt? ReadWatch(string show,int season,int episode,long? intake=null){
        if(!MigrationTable("watch_play"))return null;
        using var q=Cmd("SELECT receipt,intake FROM watch_play WHERE show=$0 AND season=$1 AND episode=$2",show,season,episode);
        using var row=q.ExecuteReader();
        if(!row.Read()||intake.HasValue&&(row.IsDBNull(1)||row.GetInt64(1)!=intake))return null;
        try{
            return JsonSerializer.Deserialize<WatchReceipt>(row.GetString(0),WatchJson)
                ??throw new InvalidDataException("接收记录为空，请核对本集原片。");
        }catch(JsonException ex){throw new InvalidDataException("接收记录损坏，请核对本集原片。",ex);}
    }
    bool KnownArrivalGap(DiscoveryEpisode gap)=>gap.Kind==WatchKind?
        ReadWatch(gap.Id,gap.Season,gap.Episode)?.Gap==gap:ReadGaps().Contains(gap);

    bool WatchRouteAllowed(SourceRoute route,int subject,bool timingOnly=false,bool local=false){
        if(PlaybackLineBlocklist.Listed(route.Source,route.Line))return false;
        var owner=ShelfShow(route.Show,route.Season);
        var mark=PlaybackMark(route);
        return subject>0&&owner.Download&&WatchAllowed(owner,subject,route.Season)&&
            ProgrammeEpisodeAllowed(route.Show,subject,route.Season,route.Episode,local)&&
            BangumiEntries().FirstOrDefault(e=>e.Id==subject) is {} entry&&WatchSeason(owner,entry)==route.Season&&
            !IsReviewBlocked(owner.Id,route.Season,route.Episode)&&ReceptionRule(route.Show,route.Season).Includes(route.Episode)&&
            !route.Attachment&&WatchSupported(route.Source)&&SourceDownloadAllowed(route.Source)&&
            (timingOnly?TimingReference(route.Source,mark):CanStageLine(route.Source,mark))&&
            CurrentEdition(route.Show,route.Season).Accepts(mark)&&
            SourceCandidates(route.Show,route.Season).Any(h=>h.Source==route.Source&&h.Verdict=="精确"&&h.Bound)&&
            SourceOptions(route.Show,route.Season).Any(x=>SameOrigin(route,x));
    }
    static bool ReceiptLineBlocked(WatchReceipt saved)=>
        PlaybackLineBlocklist.Listed(saved.Gap.Site,saved.Line)||
        !string.IsNullOrEmpty(saved.AdLine)&&PlaybackLineBlocklist.Listed(saved.Gap.Site,saved.AdLine);
    EditionMark VerifiedCaption(WatchReceipt saved){
        if(ProgrammeAdGuard.NoSubtitles(saved.InspectedCaption))return new("冲突",false,ProgrammeAdGuard.SubtitleProblem(saved.InspectedCaption));
        var inspected=ProgrammeAdGuard.ScreenCaption(saved.Digest)??saved.InspectedCaption;
        if(ProgrammeAdGuard.NoSubtitles(inspected))return new("冲突",false,ProgrammeAdGuard.SubtitleProblem(inspected));
        return inspected is "简中" or "繁中" or "简繁"?new(inspected,false,"实片字幕"):PlaybackMark(saved.Route,saved.Line);
    }
    bool WatchGapOpen(DiscoveryEpisode gap)=>ReadWatch(gap.Id,gap.Season,gap.Episode) is {RepairOf:null} saved&&saved.Gap==gap&&
        ShelfShow(gap.Id,gap.Season).Upload&&WatchRouteAllowed(saved.Route,saved.Subject,local:true)&&
        !string.IsNullOrWhiteSpace(saved.Line)&&!ReceiptLineBlocked(saved)&&
        CanWatch(VerifiedCaption(saved))&&CurrentEdition(gap.Id,gap.Season).Accepts(VerifiedCaption(saved));
    bool WatchLineBlocked(IntakeJob job)=>
        ReadWatch(job.Show,job.Season,job.Episode,job.Id) is {} saved&&ReceiptLineBlocked(saved);
    internal bool WatchPlayVerified(IntakeJob job,SourceRoute route,int subject)=>
        ReadWatch(job.Show,job.Season,job.Episode,job.Id) is {} saved&&
        saved.Subject==subject&&saved.Route==route&&saved.Gap.Site==job.Site&&saved.Gap.FirstSeen==job.FirstSeen&&
        saved.Source==job.Source&&saved.Digest==job.Digest&&saved.Size==job.Size&&WatchGapOpen(saved.Gap);

    internal async Task BindWatchSources(string show,int season,Action guard,IProgress<string>? progress,CancellationToken ct,
        Func<string,HttpMessageHandler>? transport=null,Action<AniChWatchWork>? accountCatalog=null,Action<int>? pending=null){
        if(BangumiFor(show) is not {} subject||BangumiEntries().FirstOrDefault(x=>x.Id==subject) is not {} entry||
            ShelfShow(show,season) is not {Tracking:true,Download:true} owner||WatchSeason(owner,entry)!=season||
            !WatchAllowed(owner,subject,season)||Control().Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)
            throw new InvalidOperationException("自动关联需要已授权的日历条目和准备队列。");
        var pin=PinnedSource(show,season);
        var providers=SeasonProviders(show,season).Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)&&(pin==""||pin==p.Id)).ToArray();
        var bound=SourceCandidates(show,season).Where(h=>h.Bound).Select(h=>h.Source).ToHashSet();
        var slice=pin==""&&providers.Length>4&&SourcePoolActive()
            ?ScheduleDiscoveries(owner,subject,season,providers.Where(p=>p.Id!="AniCh"&&!bound.Contains(p.Id)&&!MetadataPaused(p)).Select(p=>p.Id),pending)
            :null;
        // Do not replay a stale site failure as the last event of every show.
        // Persist hold attribution for a targeted wake-up, with one live summary.
        var held=MetadataHolds();
        var skipped=providers.Where(p=>WatchCatalogHost(p) is {} host&&WatchHostPaused(held,host)).ToArray();
        if(skipped.Length>0)progress?.Report(skipped.Length==providers.Length
            ?$"{owner.Site} · 当前选择的 {skipped.Length} 个站点暂不可用，保留缺集。"
            :$"{owner.Site} · 跳过 {skipped.Length} 个受限站点，继续查询其余 {providers.Length-skipped.Length} 个来源。");
        foreach(var provider in providers){
            guard();
            if(skipped.Contains(provider)||MetadataPaused(provider)){
                watchOutcome?.Note(provider.Name,"暂停待复核");
                continue;
            }
            if(provider.Id=="AniCh"){
                if(accountCatalog==null)continue;
                try{
                    var work=await AniChWatchWorkAsync(show,season,guard,ct).ConfigureAwait(false);
                    BindAniChCatalog(show,season,work,guard);
                    accountCatalog(work);
                    progress?.Report($"AniCh · 已匹配《{work.Title}》 · {work.Episodes.Length} 集，逐集核实字幕，简中和简繁优先。");
                }catch(Exception ex)when(!ct.IsCancellationRequested&&WatchFailure(ex)){
                    guard();
                    watchOutcome?.Note("AniCh",ex);
                    if(WatchHold(ex))PauseWatchHost(AniChWatchHost,ex);
                    else WatchConnectionIssue(AniChWatchHost,ex);
                    progress?.Report("AniCh · "+WatchReason(ex));
                }
                continue;
            }
            if(bound.Contains(provider.Id)||slice!=null&&!slice.Contains(provider.Id))continue;
            if(slice!=null)RememberDiscovery(owner,subject,season,provider.Id);
            var inspection=new SourceInspection();
            var result=await SearchOnlineCoreAsync(show,season,transport?.Invoke(provider.Id)??new WatchHandler(this,guard,catalogRequest:true),
                progress,ct,inspection,provider.Id,watchSpellings:true).ConfigureAwait(false);
            foreach(var row in result)progress?.Report($"{row.Name} · {row.Status}");
            if(result.FirstOrDefault(r=>WatchDenied(r.Status)) is {} refusal&&LookupAddress(provider,"") is {} url)
                PauseWatchHost(url.IdnHost,refusal.Status);
            if(!inspection.Hits.TryGetValue(provider.Id,out var hit)||result.Single().ExactLink!=hit.Link){
                watchOutcome?.Note(provider.Name,result.FirstOrDefault()?.Status??"无可识别候选");
                continue;
            }
            Atomic(()=>{
                guard();
                if(SourceCandidates(show,season).Any(h=>h.Source==provider.Id&&h.Bound))return false;
                SaveSourceHits(provider.Id,show,season,[new(hit.Title,hit.Link)]);
                if(!SourceCandidates(show,season).Contains(hit))throw new InvalidOperationException("候选变化，停止关联。");
                Exec("UPDATE source_page SET chosen=$0 WHERE provider=$1 AND show=$2 AND season=$3 AND chosen=''",hit.Link,hit.Source,show,season);
                Event("SOURCE_BIND",$"{show} S{season} · {provider.Name} · 日历唯一精确匹配");
                return true;
            });
        }
    }

    async IAsyncEnumerable<(SourceRoute Route,WatchReceipt? Missing,bool RepairTier,WatchOriginal? Original,
        bool Accelerated,bool Manual,UploadPriorityTarget? Upload)> WatchPlan(Action<string> waiting,
        DateTimeOffset now,HashSet<(string,int,int)> clock,
        IEnumerable<(string,int,int)> retries,Func<bool> complete,Func<string,int,int,bool> needed,WatchDownloadPriority? priority,
        WatchUploadTurn? uploads,
        [System.Runtime.CompilerServices.EnumeratorCancellation]CancellationToken ct){
        var seen=Intakes().Select(j=>(j.Show,j.Season,j.Episode)).ToHashSet();
        var native=new HashSet<(string,int)>();
        if(MigrationTable("native_posts")){
            using var q=Cmd("SELECT season,ep FROM native_posts");
            using var r=q.ExecuteReader();
            while(r.Read())native.Add((r.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),r.GetInt32(1)));
        }
        var owners=Shows().Where(x=>!IsOfflineSample(x)).ToArray();
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var root=TrackedLocalFiles.Locate();
        var local=root==null?null:TrackedLocalFiles.Scan(root,owners,ct);
        var paused=OnlineWatchHolds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var repairKeys=CurrentPublicIndex()?.Repairs.Values.Select(PromoteRepair)
            .Where(r=>r.Ready&&!clock.Contains((r.ShowId,r.Season,r.Episode)))
            .Select(r=>(r.ShowId,r.Subject,r.Season,r.Episode)).ToHashSet()??[];
        var repairShows=repairKeys.Select(x=>x.ShowId).ToHashSet();
        var gaps=FindWatchGaps(owners,local,clock,retries.ToHashSet(),now,ct);
        foreach(var (owner,gap,accelerated,repairTier,manual,upload) in RotateWatchOwners(owners,repairShows,gaps,priority,uploads)){
            ct.ThrowIfCancellationRequested();
            if(complete())yield break;
            if(BangumiFor(owner.Id) is not {} subject||!calendar.TryGetValue(subject,out var entry))continue;
            int season=WatchSeason(owner,entry);
            if(season<=0||!WatchAllowed(owner,subject,season))continue;
            if(manual&&priority?.Matches(owner.Id,subject,season,gap)!=true)continue;
            if(upload!=null&&(uploads==null||upload.Subject!=subject||upload.Collection!=owner.Season))continue;
            bool IsRepair(int episode)=>repairKeys.Contains((owner.Id,subject,season,episode));
            if(gap>0&&IsRepair(gap)!=repairTier)continue;
            var proof=Proof(owner.Id);
            var old=PublicVodShelf.LocalEpisodes(owner.Id,subject,season);
            if(manual&&(local?.GetValueOrDefault(owner.Id)?.Contains(gap)==true||old.Contains(gap))){
                ForgetWatchPriority(priority!);
                continue;
            }
            var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
            var vote=ProgrammeTotal(owner,subject,season,now);
            var window=new EpisodeWindow(proof?.Air??[],today,vote.Total);
            var originals=new Dictionary<int,WatchOriginal?>();
            int? pending=null;
            int previous=0;
            bool skip=false;
            var routes=SourceOptions(owner.Id,season).Where(x=>(gap==0||x.Episode==gap)&&IsRepair(x.Episode)==repairTier);
            if(upload!=null)routes=routes.Where(x=>!uploads!.Removed.Contains((upload.Collection,x.Episode)));
            foreach(var route in routes.OrderByDescending(x=>x.Episode).ThenBy(x=>InspectionRank(PlaybackMark(x)))){
                ct.ThrowIfCancellationRequested();
                int ep=route.Episode;
                // Every route for an episode is contiguous. Stop before a
                // potentially expensive library scan of unrelated episodes.
                if(previous!=ep){
                    if(complete())yield break;
                    if(upload!=null&&previous>0)clock.Add((owner.Id,season,previous));
                    previous=ep;
                    skip=!needed(owner.Id,season,ep);
                }
                if(skip)continue;
                var key=(owner.Id,season,ep);
                if(!window.Allows(ep)&&!(ep>vote.Total&&vote.Providers==0&&ReceivedProgramme(owner.Id,subject,season,ep))||
                    clock.Contains(key)||
                    !WatchSupported(route.Source)||route.Attachment)continue;
                var repair=ReadRepair(owner.Id,season,ep);
                // A replacement/expired public index can invalidate a pending
                // turn. Do not silently switch the selected episode's lane.
                if(repair is {Ready:false}||repairTier!=(repair is {Ready:true}))continue;
                WatchOriginal? original=null;
                if(seen.Contains(key)||native.Contains((owner.Season,ep))||ReadVerifiedPublished(owner.Id,season,ep)){
                    if(manual)continue;
                    if(!originals.TryGetValue(ep,out original)){
                        try{originals[ep]=original=OriginalForReview(owner,subject,season,ep);}
                        catch(Exception ex)when(WatchFailure(ex)||ex is JsonException){originals[ep]=null;}
                    }
                    if(original==null||proof==null)continue;
                }
                WatchReceipt? saved;
                try{saved=ReadWatch(owner.Id,season,ep);}
                catch(InvalidDataException){
                    if(clock.Add(key)){
                        Exec("INSERT OR REPLACE INTO watch_retry VALUES($0,$1,$2,$3)",owner.Id,season,ep,now.AddHours(1).UtcTicks);
                        Event("WATCH_DOWNLOAD_PAUSE",$"{owner.Site} 第 {ep} 话 · 接收记录损坏，仅跳过本集，请核对本地原片。");
                    }
                    continue;
                }
                WatchChange change=WatchChange.None;
                if(original!=null&&(saved!=null&&Path.Exists(saved.Source)||saved==null&&seen.Contains(key)))continue;
                if(saved!=null){
                    if(manual)continue;
                    if(!MatchesWatch(saved,owner.Id,season,ep,subject))continue;
                    try{change=await WatchChangeFor(saved,ct).ConfigureAwait(false);}
                    catch(Exception ex)when(!ct.IsCancellationRequested&&WatchFailure(ex)){continue;}
                }
                if(saved!=null&&change==WatchChange.None){
                    var file=new FileInfo(saved.Source);
                    if(!file.Exists){
                        waiting($"{owner.Site} 第 {ep} 话 · 原片缺失，已有其他记录或路径变化，请核对本集。");
                        continue;
                    }
                    if(LocalProgrammeQuality.KnownLow(saved.Source)){
                        waiting($"{owner.Site} 第 {ep} 话 · 原片低于 1080p，无法安全替换，已保留，请核对本集。");
                        continue;
                    }
                    if(file.Length!=saved.Size){
                        waiting($"{owner.Site} 第 {ep} 话 · 本地原片和接收凭据不符，已保留，请核对本集。");
                        continue;
                    }
                    if(repair==null&&saved.RepairOf==null&&saved.Route!=null&&owner.Upload&&saved.Subject==subject&&SameOrigin(saved.Route,route)&&
                        WatchRouteAllowed(route,subject,local:true)&&PriorArrival(owner.Id,season,ep)==null){
                        if(WatchOutputStatus(saved,owner) is {} status)waiting(status);
                        else yield return (saved.Route,null,repairTier,null,accelerated,false,upload);
                    }
                    continue;
                }
                if(WatchHostPaused(paused,WatchHost(route)))continue;
                if(proof is {} currentProof&&
                    (currentProof.Subject!=subject||currentProof.Title!=owner.Site||currentProof.Season!=season||
                     currentProof.At>now||now-currentProof.At>TimeSpan.FromHours(8)))continue;
                if((repair!=null||saved?.RepairOf!=null||change==WatchChange.Recover)&&!RepairLine(route)){
                    waiting($"{owner.Site} 第 {ep} 话 · 补档和原片恢复等待符合字幕设置的正片线路。");
                    continue;
                }
                if(saved==null&&root!=null&&MediaLibraryPaths.Enabled){
                    string file;
                    try{file=MediaLibraryPaths.EpisodePath(root,ManualName(owner),ep);}
                    catch(Exception ex)when(WatchFailure(ex)){continue;}
                    string flat=Path.Combine(root,Path.GetFileName(file));
                    string[] candidates=[file,Path.ChangeExtension(file,".mkv"),flat,Path.ChangeExtension(flat,".mkv")];
                    if(candidates.Any(Path.Exists)){
                        if(candidates.Any(LocalProgrammeQuality.KnownLow))
                            waiting($"{owner.Site} 第 {ep} 话 · 本地原片低于 1080p，缺少接收凭据，已保留，请手动更换高清原片。");
                        continue;
                    }
                }
                if(change!=WatchChange.Upgrade&&(local?.GetValueOrDefault(owner.Id)?.Contains(ep)==true||old.Contains(ep)))continue;
                if(!WatchRouteAllowed(route,subject)||PriorArrival(owner.Id,season,ep,localRepair:repair!=null)!=null)continue;
                // With no usable Bangumi proof, SourceOptions is the explicit
                // upstream authority. A fresh proof still requires exact route
                // evidence as before.
                if(proof!=null&&!ProofHasRoute(proof,route))continue;
                if(PlaybackMark(route).Language=="繁中"&&(pending??=PendingSimplifiedSearch(owner,subject,season))>0&&
                   AwaitSimplified(owner,subject,season,ep,now,true)){
                    waiting($"{owner.Site} 第 {ep} 话 · 已找到繁中候补，另有 {pending} 个来源待查简中，最多等 {CaptionWaitMinutes} 分钟。");
                    continue;
                }
                yield return (route,change==WatchChange.Recover?saved:null,repairTier,original,accelerated,manual,upload);
            }
            // Only skip a second inspection within this pass. Persistent
            // cooldowns and cursor updates belong to the chosen group alone.
            if(upload!=null&&previous>0)clock.Add((owner.Id,season,previous));
            else if(upload==null&&gap>0&&!manual)clock.Add((owner.Id,season,gap));
        }
    }

    static bool ProofHasRoute(TrackProof proof,SourceRoute route)=>proof.Sites!=null&&proof.Sites.Any(s=>
        s is {Selected.Length:>0,Lines:not null,CatalogSource:""}&&s.Provider==route.Provider&&
        s.Selected.Contains(route.Episode)&&s.Lines.GetValueOrDefault(route.Episode,s.Line)==route.Line&&s.ExactTitle==route.Title);

    // Exact upstream episode evidence is still required by the caller. Use
    // that evidence for missing dates, never override a known future date.
    internal static bool WatchEpisodeDue(CalendarEpisode[] air,int episode,DateOnly today,int? declared=null)=>
        new EpisodeWindow(air,today,declared).Allows(episode);

    internal bool WatchReceivedThisPass{get;private set;}
    internal const string WatchQueueBusy="本机目录或队列暂被占用，30 秒后核对原任务。";
    public Task<string> WatchDownloadAsync(string defaultTail,Func<PlayPageRequest,CancellationToken,Task<PlayMedia>> resolve,
        CancellationToken ct,IProgress<string>? progress=null)=>WatchDownloadCore(defaultTail,resolve,ct,progress:progress);
    internal async Task<string> WatchDownloadCore(string defaultTail,Func<PlayPageRequest,CancellationToken,Task<PlayMedia>> resolve,CancellationToken ct,
        Func<HttpMessageHandler>? transport=null,Func<Uri,CancellationToken,Task<string>>? reader=null,IProgress<string>? progress=null,
        long? expectedGeneration=null){
        WatchReceivedThisPass=false;
        ct.ThrowIfCancellationRequested();
        bool Busy(Exception error)=>expectedGeneration.HasValue&&!ct.IsCancellationRequested&&LocalReadContention.IsTemporary(error);
        (string Intent,long Generation) start;
        try{
            start=Control();
            if(expectedGeneration.HasValue&&expectedGeneration!=start.Generation)return "准备代次已变。";
            if(start.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare)return "请先启动仅准备队列。";
        }catch(Exception error)when(Busy(error)){return WatchQueueBusy;}
        string path=Path.GetFullPath(db.DataSource);
        if(!string.Equals(path,Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("资料库不一致。");
        string mutex=path+".auto-feed.lock";
        MediaEngine.RejectLinks(mutex);
        FileStream lease;
        try{lease=File.Open(mutex,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){return "自动接收正在运行或资料库锁不可用。";}
        using var owned=lease;
        WatchGroup? next;
        WatchReceipt? before;
        NativeRepairItem? repair;
        try{
            InitWatchReceipts();
            string? waiting=null;
            next=await NextWatchGroup(note=>waiting??=note,ct).ConfigureAwait(false);
            if(next==null)return WatchWaiting(waiting??"等待日历排期和已核准来源，或本机已收齐。");
            ct.ThrowIfCancellationRequested();
            if(expectedGeneration.HasValue&&Control()!=start)return "准备代次已变。";
            var route=next.Routes[0];
            before=ReadWatch(route.Show,route.Season,route.Episode);
            repair=ReadRepair(route.Show,route.Season,route.Episode);
        }catch(Exception error)when(Busy(error)){
            // Rebuild from committed turns and cooldowns on a later tick. Do
            // not catch any errors from probing, file moves or intake commits.
            return WatchQueueBusy;
        }
        ct.ThrowIfCancellationRequested();
        var (group,missing,_,original,_)=next;
        var first=group[0];
        bool repairOnly=repair!=null||before?.RepairOf!=null||missing!=null;
        var selected=await CompareWatchDurations(group,resolve,ct,transport,reader,progress).ConfigureAwait(false);
        if(selected.Length==0)return WatchWaiting($"{first.Title} 第 {first.Episode} 话 · 可用时长或线路待复核，本次未下载。");
        string last="";
        var planCaptions=CaptionPlan(selected);
        foreach(var choice in planCaptions.Choices()){
            var route=choice.Route;
            if(Control()!=start)return "准备代次已变。";
            if(ReadRepair(first.Show,first.Season,first.Episode)!=repair)
                return WatchWaiting("补档状态已变化，等待重新同步。");
            if(repairOnly&&!RepairLine(route,choice.Line))continue;
            if(WatchHostPaused(OnlineWatchHolds(),WatchHost(route)))continue;
            if(PlaybackLineBlocklist.Listed(route.Source,choice.Line)||
               choice.AniCh is {} origin&&PlaybackLineBlocklist.Listed(route.Source,origin.StableAdLine))continue;
            if(choice.Media is {} candidate&&(PlaybackLineBlocklist.Listed(candidate.Url)||
               PlaybackLineBlocklist.Listed(candidate.Page)||WatchMediaHeld(candidate)||
               WatchMediaCooling(route,choice.AniCh?.StableAdLine??choice.Line,candidate,DateTimeOffset.UtcNow)))continue;
            bool inspectUnknown=choice.Media!=null&&choice.StagedTraditional==null&&PlaybackMark(route,choice.Line).Language=="未知";
            if(inspectUnknown&&!planCaptions.TryProbe(route.Source))continue;
            try{
                var result=await ReceiveWatch(choice,planCaptions,defaultTail,resolve,ct,transport,reader,progress,
                    missing:missing,repairOnly:repairOnly,original:original).ConfigureAwait(false);
                if(result!=null)return result;
            }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                if(inspectUnknown&&(MissingWatchMedia(e)||e is EpisodeConflict))planCaptions.Missing(route.Source);
                last=$"{route.Title} 第 {route.Episode} 话 · {route.Provider} · {WatchReason(e)}";
                Event("WATCH_DOWNLOAD_PAUSE",last);
                progress?.Report(last);
                if(ReadWatch(route.Show,route.Season,route.Episode)!=before)break;
                if(WatchHold(e))PauseWatchHost(choice.AniCh?.Media?.IdnHost??WatchHost(route),e);
            }
        }
        return WatchWaiting((last==""?"当前来源暂不可用":last.TrimEnd('。','，'))+"，稍后复查。");
    }
    static bool WatchFailure(Exception e)=>e is InvalidOperationException or InvalidDataException or IOException or
        TimeoutException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException;
    static bool WatchDenied(string message)=>new[]{"验证","拒绝访问","站点拒绝","限流","HTTP 401","HTTP 403","HTTP 407",
        "HTTP 412","HTTP 429","HTTP 451","HTTP 456"}.Any(message.Contains);
    internal static bool WatchHold(Exception e){
        // Windows localizes ECONNREFUSED as “目标计算机积极拒绝”. It is not an
        // HTTP response. Explicit status codes and site challenges still win.
        for(Exception? error=e;error!=null;error=error.InnerException){
            if(error.Data["AdReport"] is ProgrammeAdReport)continue;
            if(error is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)continue;
            if(error is InvalidDataException&&error.Message.StartsWith("线路黑名单",StringComparison.Ordinal)||
               error is InvalidOperationException&&error.Message.Contains("暂停状态已变化"))continue;
            if(error is PlayRateLimitedException||
               error is HttpRequestException {StatusCode:{} code}&&(int)code is 401 or 403 or 407 or 412 or 429 or 451 or 456||
               WatchDenied(error.Message)||error.Message.Contains("暂停"))return true;
            if(error.Message.Contains("拒绝")&&!WatchNetworkRecovery.ConnectionRefused(error))return true;
        }
        return false;
    }
    internal static string WatchReason(Exception e){
        if(e is PlayRateLimitedException rate)return rate.Message+"站点暂停，待复核。";
        if(WatchHold(e)){
            if(e.Message.Contains("验证"))return "站点要求验证，暂停待复核";
            if(e.Message.Contains("限流"))return "站点限频，暂停待复核";
            return "站点暂停，待复核";
        }
        if(WatchNetworkRecovery.Temporary(e))return WatchOutcome.Transport(e);
        return e switch{
            HttpRequestException {StatusCode:{} code}=>$"媒体请求 HTTP {(int)code}",
            HttpRequestException=>"媒体请求失败",
            UnauthorizedAccessException=>"本机文件访问受限",
            FileNotFoundException or DirectoryNotFoundException=>"本机原片、片尾或目录缺失",
            IOException io when (io.HResult&65535) is 32 or 33=>"文件正在使用，稍后复查",
            IOException io when (io.HResult&65535) is 39 or 112=>"目标盘空间不足",
            InvalidDataException or InvalidOperationException when !e.Message.Contains("://")=>e.Message,
            _=>"媒体或文件读取未完成"
        };
    }

    // The stored map pins a work, offset and episode. When its preferred label was just
    // blacklisted we may select a different label only from this same verified page.
    SourceRoute NextWatchLine(SourceRoute previous,string line,int subject){
        if(!PlaybackLineBlocklist.Listed(previous.Source,previous.Line))return previous;
        PlaybackLineBlocklist.Check(previous.Source,line);
        if(previous.Source=="AniCh"||previous.Source==PublicIndexSource||!EligibleWatchCaption(previous,line))
            throw new InvalidDataException(PlaybackLineBlocklist.Rejected);
        return Atomic(()=>{
            var hit=AutoBindingChoice(previous.Show,previous.Season,previous.Source);
            var pack=CurrentPack(hit);
            if(!pack.Episodes.Contains(previous.Episode)||pack.Revision!=previous.Revision||
                PackLine(pack.Revision) is not {} binding||binding.Work!=hit.Link||
                previous.Original!=previous.Episode-binding.Shift||
                PinnedEpisodeLines(hit,pack.Revision).ContainsKey(previous.Episode))
                throw new InvalidDataException("该集已有接收记录或线路归属变化，未切换。");
            var chosen=EpisodeLines(pack.Revision);
            var old=chosen.GetValueOrDefault(previous.Episode,binding.Line);
            if(old!=line&&!PlaybackLineBlocklist.Listed(previous.Source,old))throw new InvalidDataException("线路映射已变化。");
            chosen[previous.Episode]=line;
            SaveEpisodeLines(pack.Revision,binding.Line,chosen);
            var updated=previous with{Line=line};
            if(!WatchRouteAllowed(updated,subject))throw new InvalidDataException("备选线路与当前追踪设置不符。");
            Event("WATCH_LINE_CHANGED",$"{previous.Title} 第 {previous.Episode} 话 · {previous.Provider} · 已跳过黑名单，采用 {line}");
            return updated;
        });
    }

    async Task<string?> ReceiveWatch(WatchOption choice,WatchCaptionPlan<WatchOption> captions,string tail,Func<PlayPageRequest,CancellationToken,Task<PlayMedia>> resolve,
        CancellationToken ct,Func<HttpMessageHandler>? transport,Func<Uri,CancellationToken,Task<string>>? reader,IProgress<string>? progress,
        Action? localGuard=null,WatchReceipt? missing=null,bool repairOnly=false,WatchOriginal? original=null){
        var route=choice.Route;
        PlaybackLineBlocklist.Check(route.Source,choice.Line);
        if(route.Source=="AniCh"&&choice.Media!=null&&
           (choice.AniCh is not {} verified||!CanStageLine("AniCh",AniChMark(verified))||verified.Media!=choice.Media.Url||
            verified.WorkTitle!=route.Title||verified.Episode!=route.Original||AniChMark(verified).Language!=PlaybackMark(route,choice.Line).Language||!EligibleWatchCaption(route,choice.Line)))
            throw new InvalidDataException("AniCh 当前集号、字幕或线路不符。");
        var start=Control();
        int subject=BangumiFor(route.Show)??0;
        var repair=ReadRepair(route.Show,route.Season,route.Episode);
        var encoder=ConfiguredEncoder()??throw new InvalidOperationException("请配置媒体工具。");
        var tracked=ShelfShow(route.Show,route.Season);
        string display=string.IsNullOrWhiteSpace(tracked.Local)?tracked.Site:tracked.Local;
        string label=$"{display} 第 {route.Episode} 话 · {WatchDisplay(route.Provider)}";
        IProgress<string>? ProgressFor(string actual)=>ForEpisode(label,choice.AniCh!=null?
            $"线路 {choice.AniCh.LineIndex} · {AniChMark(choice.AniCh).Language}":actual switch{
                "cht"=>"繁中","chs"=>"简中",_=>actual
            },progress);
        if(choice.Media!=null&&route.Line!=choice.Line)route=NextWatchLine(route,choice.Line,subject);
        if(choice.AniCh!=null)CheckAniChLine(choice.AniCh);
        progress?.Report(label+" · 核对来源与本地接力记录…");
        void Guard(){
            ct.ThrowIfCancellationRequested();
            localGuard?.Invoke();
            if(repair is {Ready:false}||ReadRepair(route.Show,route.Season,route.Episode)!=repair)
                throw new InvalidOperationException("原稿归属或补档状态变化，等待下轮同步。");
            if((localGuard==null?start.Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare:start.Intent!="stopped")||Control()!=start||
               ConfiguredEncoder()!=encoder||!WatchRouteAllowed(route,subject,local:true)||
               (original==null?
                Intakes().Any(x=>x.Show==route.Show&&x.Season==route.Season&&x.Episode==route.Episode)||
                ReadVerifiedPublished(route.Show,route.Season,route.Episode)||ExistingWatchPost(tracked,route.Episode):
                OriginalForReview(tracked,subject,route.Season,route.Episode)!=original)||
               PriorArrival(route.Show,route.Season,route.Episode,localRepair:repair!=null)!=null)
                throw new InvalidOperationException("名单、来源、媒体工具或任务状态变化，请重新核对。");
        }
        Guard();
        Action DuringTransfer(string actualLine){
            var gate=new object();
            long next=0;
            return ()=>{
                ct.ThrowIfCancellationRequested();
                lock(gate){
                    if(Environment.TickCount64<next)return;
                    Guard();
                    if(MainLibrary&&MediaLibraryPaths.Enabled)CheckWatchSpace(MediaLibraryPaths.Read().Download);
                    PlaybackLineBlocklist.Check(route.Source,actualLine);
                    if(choice.AniCh is {} line)CheckAniChLine(line);
                    next=Environment.TickCount64+750;
                }
            };
        }
        var saved=ReadWatch(route.Show,route.Season,route.Episode);
        if(saved!=null&&!MatchesWatch(saved,route.Show,route.Season,route.Episode,subject))
            throw new InvalidOperationException("本地下载凭据与本集不符。");
        var change=saved==null?WatchChange.None:await WatchChangeFor(saved,ct).ConfigureAwait(false);
        if((change==WatchChange.Recover?saved:null)!=missing)
            throw new InvalidOperationException("缺失原片或接收记录已变化，未替换。");
        repairOnly|=repair!=null||missing!=null||saved?.RepairOf!=null;
        void CheckRepairLine(string actual){
            if(!EligibleWatchCaption(route,actual)||repairOnly&&!WatchSupported(route.Source))
                throw new InvalidOperationException("实际正片线路与本季字幕设置不符。");
        }
        CheckRepairLine(choice.Line);
        var upgrading=change==WatchChange.Upgrade?saved:null;
        if(change!=WatchChange.None)saved=null;
        if(saved==null){
            var pages=new List<(string Line,Uri Page)>();
            var library=MainLibrary&&MediaLibraryPaths.Enabled?MediaLibraryPaths.Read():null;
            var owner=ShelfShow(route.Show,route.Season);
            var title=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
            var destination=library==null?null:MediaLibraryPaths.EpisodePath(library.Download,title,route.Episode);
            var root=library==null?RuntimePaths.Data:MediaLibraryPaths.PrepareFolder(Path.Combine(library.Download,".序集工作区"));
            var folder=Path.Combine(root,"watch-downloads",$"BGM{subject}-S{route.Season}-E{route.Episode}");
            if(destination!=null){
                CheckWatchSpace(destination,missing?.Size??0);
                if(upgrading==null&&Path.Exists(destination)||File.Exists(Path.ChangeExtension(destination,".mkv")))
                    throw new InvalidOperationException("本地已有同名正片，已停止接收，未覆盖。");
                MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(destination)!);
            }
            if(upgrading!=null){
                if(upgrading.Source!=destination)throw new InvalidOperationException("下载目录已变化，不覆盖原片。");
                folder=Path.Combine(folder,"full-hd");
            }else if(missing!=null){
                if(missing.Source!=destination)throw new InvalidOperationException("下载目录已变化，不补收原片。");
                folder=Path.Combine(folder,"recover");
            }
            string? source=null;
            string? mediaStamp=null;
            string line="";
            // Retain the checked handle through the move or upgrade handoff.
            // A deferred traditional fallback is opened and verified again.
            async Task<(FileStream Pin,MediaInfo Info,string Digest,string Identity,string Caption)> Inspect(string file,string actual,PlayMedia? inspectedMedia){
                Guard();
                PlaybackLineBlocklist.Check(route.Source,actual);
                CheckRepairLine(actual);
                if(choice.AniCh is {} received)CheckAniChLine(received);
                // A prior render also pins the original file's timestamp.
                // Restore it only on a byte-identical private staging file.
                // The normal read-only inspection hashes it again afterwards.
                if(original?.Digest is {} digestToRestore&&destination!=null&&library!=null){
                    string stagedPath=CheckedShelfFile(file);
                    if(!stagedPath.StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("补收暂存目录变化，未归档。");
                    string output=MediaLibraryPaths.EpisodePath(library.Output,title,route.Episode);
                    if(LocalEpisodeRender.OriginalWriteTime(destination,output,digestToRestore,new FileInfo(stagedPath).Length) is {} written){
                        using var temporary=new FileStream(stagedPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
                        if(await MirrorHash(temporary,ct,Guard).ConfigureAwait(false)!=digestToRestore)
                            throw new InvalidDataException("原片与历史排片凭据不符，等待其他来源。");
                        File.SetLastWriteTimeUtc(temporary.SafeFileHandle,written);
                    }
                }
                var pin=new FileStream(CheckedShelfFile(file),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
                try{
                    var mediaInfo=await LocalProgrammeQuality.ProbeAsync(file,encoder,ct).ConfigureAwait(false);
                    ProgrammeQuality.Require(mediaInfo.Width,mediaInfo.Height);
                    if(choice.Verdict is {Reference:not null} verdict&&verdict.Outlier(mediaInfo.Duration))
                        throw new InvalidDataException($"实片 {mediaInfo.Duration:F2} 秒与跨站时长不一致，未交给出片。");
                    var proof=Path.ChangeExtension(file,"sha256");
                    MediaEngine.RejectLinks(proof);
                    if(new FileInfo(proof).Length!=64)throw new InvalidDataException("媒体凭据无效。");
                    var sha=await File.ReadAllTextAsync(proof,ct).ConfigureAwait(false);
                    if(sha.Length!=64||!sha.All(char.IsAsciiHexDigit)||await MirrorHash(pin,ct).ConfigureAwait(false)!=sha)
                        throw new InvalidDataException("已下载正片与接收指纹不符，未归档。");
                    CheckWatchDigest(route,sha,ct,inspectedMedia,choice.AniCh?.StableAdLine??actual);
                    mediaStamp=WatchDirectStamp(inspectedMedia);
                    var identity=choice.AniCh?.StableAdLine??PlaybackIdentity.Site(actual);
                    ProgrammeAdReport report;
                    try{
                        report=await InspectPlayback(pin,encoder,mediaInfo,sha,route.Source,identity,title,route.Episode,ct,progress).ConfigureAwait(false);
                    }catch(InvalidDataException error)when(!ct.IsCancellationRequested&&inspectedMedia!=null&&
                        error.Data["AdReport"] is ProgrammeAdReport {State:ProgrammeAdState.NoEvidence,Caption:"非中文"}){
                        RememberNonChineseMedia(route,choice.AniCh?.StableAdLine??actual,inspectedMedia,error,DateTimeOffset.UtcNow);
                        throw;
                    }
                    Guard();
                    var caption=report.Caption is "简中" or "繁中" or "简繁"?report.Caption:"";
                    var claimed=PlaybackMark(route,actual);
                    if(!CanWatch(claimed)&&caption=="")
                        throw new InvalidDataException("线路未标字幕，实片对白不足以确认简中或繁中，已跳过。");
                    if((caption=="繁中"||caption==""&&claimed.Language=="繁中")&&localGuard==null&&
                        PendingSimplifiedSearch(owner,subject,route.Season)>0&&
                        AwaitSimplified(owner,subject,route.Season,route.Episode,DateTimeOffset.UtcNow,true))
                        throw new InvalidDataException("实片为繁中，保留候补，继续查找简中。");
                    if(caption!=""&&!CurrentEdition(route.Show,route.Season).Accepts(new(caption,false,"实片字幕")))
                        throw new InvalidDataException($"实片为{caption}，与本季字幕选择不符，已跳过。");
                    return (pin,mediaInfo,sha,identity,caption);
                }catch{pin.Dispose();throw;}
            }
            (FileStream Pin,MediaInfo Info,string Digest,string Identity,string Caption)? inspected=null;
            if(route.Source=="AniCh"&&choice.Media==null)throw new InvalidDataException("AniCh 缺少已核实的本集线路。");
            async Task<string> DownloadMedia(PlayMedia media,string actual){
                var identity=choice.AniCh?.StableAdLine??actual;
                PlaybackLineBlocklist.Check(route.Source,actual);
                PlaybackLineBlocklist.Check(route.Source,identity);
                PlaybackLineBlocklist.Check(media.Url);
                PlaybackLineBlocklist.Check(media.Page);
                if(WatchMediaHeld(media))throw new InvalidDataException("该地址已受限，等待复核。");
                if(WatchMediaCoolingReason(route,identity,media,DateTimeOffset.UtcNow) is {} reason)
                    throw new InvalidDataException(reason+"，稍后重查。");
                try{
                    CheckWatchAddress(route,subject,identity,media,ct);
                    return await DirectMedia.DownloadAsync(media,folder,encoder,ProgressFor(actual),ct,DuringTransfer(actual),transport,
                        programme:true,verifyDigest:hash=>CheckWatchDigest(route,hash,ct,media,identity)).ConfigureAwait(false);
                }catch(Exception e)when(!ct.IsCancellationRequested&&MissingWatchMedia(e)){
                    RememberMissingMedia(route,identity,media,DateTimeOffset.UtcNow);
                    throw;
                }
            }
            if(choice.StagedTraditional is {} staged){
                line=choice.Line;
                source=staged.File;
                if(!Path.GetFullPath(source).StartsWith(Path.GetFullPath(folder)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("候补原片目录变化，未归档。");
                progress?.Report(label+" · 简中线路未通过，重新核验已下载的繁中候补。");
            }else if(route.Source==PublicIndexSource){
                line=route.Line;
                var target=WatchTarget(route,subject);
                try{
                    source=await PublicVodDownload.DownloadAsync(target,folder,encoder,ProgressFor(line),ct,DuringTransfer(line),choice.Media?.Url,choice.Verdict).ConfigureAwait(false);
                }catch(Exception e)when(choice.Media!=null&&!ct.IsCancellationRequested&&MissingWatchMedia(e)){
                    RememberMissingMedia(route,line,choice.Media,DateTimeOffset.UtcNow);
                    throw;
                }
            }else if(choice.Media is {} resolved){
                line=choice.Line;
                progress?.Report(label+" · "+line+" · "+PlaybackMark(route,line).Language+" · 按时长核对结果接收");
                source=await DownloadMedia(resolved,line).ConfigureAwait(false);
            }else await ResolveBoundPage(route,ct,reader,pages).ConfigureAwait(false);
            int subtitleSkips=0,blockedSkips=0,pausedSkips=0,coolingSkips=0,failed=0;
            string lastReason="";
            int unmarkedAttempts=0;
            bool deferred=false;
            for(int index=0;index<pages.Count;index++){
                var candidate=pages[index];
                ct.ThrowIfCancellationRequested();
                if(!EligibleWatchCaption(route,candidate.Line)){subtitleSkips++;continue;}
                if(PlaybackLineBlocklist.Listed(route.Source,candidate.Line)||PlaybackLineBlocklist.Listed(candidate.Page)){blockedSkips++;continue;}
                if(WatchHostPaused(OnlineWatchHolds(),candidate.Page.IdnHost)){pausedSkips++;continue;}
                bool unmarked=PlaybackMark(route,candidate.Line).Language=="未知",attempted=false;
                if(unmarked&&unmarkedAttempts>=2){subtitleSkips++;continue;}
                try{
                    route=NextWatchLine(route,candidate.Line,subject);
                    Guard();
                    progress?.Report(label+" · "+candidate.Line+" · 正在读取播放地址…");
                    var media=await resolve(new(route.Source,route.Show,route.Season,route.Episode,candidate.Page),ct).ConfigureAwait(false);
                    PlaybackLineBlocklist.CheckCapture(candidate.Page,media);
                    Guard();
                    if(WatchMediaHeld(media)){pausedSkips++;continue;}
                    if(WatchMediaCooling(route,candidate.Line,media,DateTimeOffset.UtcNow)){coolingSkips++;continue;}
                    if(unmarked){unmarkedAttempts++;attempted=true;}
                    source=await DownloadMedia(media,candidate.Line).ConfigureAwait(false);
                    line=candidate.Line;
                    bool moreLines=pages.Skip(index+1).Any(p=>InspectionRank(PlaybackMark(route,p.Line))<2);
                    inspected=await Inspect(source,line,media).ConfigureAwait(false);
                    if(inspected.Value.Caption=="繁中"&&captions.Defer(choice with{
                        Route=route,Line=line,Media=media,StagedTraditional=(source,inspected.Value.Digest)
                    },moreLines)){
                        inspected.Value.Pin.Dispose();
                        inspected=null;
                        source=null;
                        deferred=true;
                        progress?.Report(label+" · 实片为繁中，先核对其余简中候选。");
                        continue;
                    }
                    break;
                }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)&&!WatchHold(e)){
                    if(attempted&&(MissingWatchMedia(e)||e is EpisodeConflict))unmarkedAttempts--;
                    source=null;failed++;lastReason=WatchReason(e);
                    Event("WATCH_LINE_FAILED",label+" · "+candidate.Line+" · "+lastReason);
                    progress?.Report(label+" · "+candidate.Line+" · "+lastReason);
                }
            }
            if(source==null){
                if(deferred)return null;
                var reasons=new List<string>();
                if(failed>0)reasons.Add($"{failed} 条接收失败，最后原因 {lastReason}");
                if(subtitleSkips>0)reasons.Add($"{subtitleSkips} 条字幕不符");
                if(blockedSkips>0)reasons.Add($"{blockedSkips} 条在黑名单");
                if(pausedSkips>0)reasons.Add($"{pausedSkips} 条需复核");
                if(coolingSkips>0)reasons.Add($"{coolingSkips} 条媒体地址暂缓");
                throw new InvalidDataException(reasons.Count==0?"未取得本集可核线路。":string.Join(" · ",reasons));
            }
            var checkedMedia=inspected??await Inspect(source,line,choice.Media).ConfigureAwait(false);
            using var sourceLock=checkedMedia.Pin;
            if(choice.StagedTraditional is {} expected){
                if(checkedMedia.Digest!=expected.Digest||checkedMedia.Caption!="繁中")
                    throw new InvalidDataException("候补原片指纹或字幕变化，未归档。");
            }else if(inspected==null&&checkedMedia.Caption=="繁中"&&
                captions.Defer(choice with{Route=route,StagedTraditional=(source,checkedMedia.Digest)},false)){
                progress?.Report(label+" · 实片为繁中，先核对其余简中候选。");
                return null;
            }
            var digest=checkedMedia.Digest;
            if(original?.Digest is {} expectedHash&&expectedHash!=digest)
                throw new InvalidDataException("新取得的原片与历史出片指纹不同，保留原凭据，等待换源。");
            var info=checkedMedia.Info;
            var now=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            saved=new(new(route.Source,route.Show,route.Season,route.Episode,WatchKind,now),subject,route,destination??source,digest,sourceLock.Length,line){
                AdLine=checkedMedia.Identity,InspectedCaption=checkedMedia.Caption,MediaStamp=mediaStamp,
                ProgrammeVotes=route.Episode>DeclaredEpisodes(subject)?
                    ProgrammeTotal(owner,subject,route.Season,DateTimeOffset.UtcNow).Providers:0,
                ProgrammeWork=PackLine(route.Revision) is {} map&&
                    ConfirmedAdditionalEpisodes(owner,subject,route.Season,route.Episode-1,DateTimeOffset.UtcNow).Contains(route.Episode)
                    ?CatalogWorkKey(map.Work):null,
                RepairOf=original?.Bvid??repair?.Original.Bvid??upgrading?.RepairOf
            };
            if(upgrading!=null){
                sourceLock.Dispose();
                await UpgradeWatch(upgrading,saved,source,encoder,Guard,ct).ConfigureAwait(false);
                progress?.Report(label+$" · 已换用符合要求的原片 {info.Width}×{info.Height}。");
            }else Atomic(()=>{
                Guard();
                CheckWatchDigest(route,digest,ct);
                PlaybackLineBlocklist.Check(route.Source,line);
                PlaybackLineBlocklist.Check(route.Source,checkedMedia.Identity);
                CheckRepairLine(line);
                if(missing!=null){
                    if(library==null||MediaLibraryPaths.Read()!=library||ShelfShow(route.Show,route.Season)!=owner||
                       WatchHostPaused(OnlineWatchHolds(),WatchHost(route))||
                       !CanRecoverWatch(missing,owner,library,ct))
                        throw new InvalidOperationException("本集已有其他记录或文件发生变化，未补收。");
                    if(original?.Digest==null){
                        using var update=Cmd("UPDATE watch_play SET receipt=$0 WHERE show=$1 AND season=$2 AND episode=$3 AND intake IS NULL",
                            JsonSerializer.Serialize(saved),route.Show,route.Season,route.Episode);
                        if(update.ExecuteNonQuery()!=1)throw new InvalidOperationException("本集已被接收，未补收。");
                    }else if(missing.Digest!=digest||missing.Size!=saved.Size)
                        throw new InvalidDataException("原片与已有接收凭据不符，未覆盖。");
                }else Exec("INSERT INTO watch_play(show,season,episode,receipt) VALUES($0,$1,$2,$3)",route.Show,route.Season,route.Episode,JsonSerializer.Serialize(saved));
                Exec("DELETE FROM watch_retry WHERE show=$0 AND season=$1 AND episode=$2",route.Show,route.Season,route.Episode);
                Event("WATCH_DOWNLOADED",label+" · "+line+(missing==null?"":" · 已补收缺失原片"));
                if(destination!=null){
                    if(MediaLibraryPaths.Read()!=library||ShelfShow(route.Show,route.Season)!=owner)
                        throw new InvalidOperationException("目录或番名已变化，未归档。");
                    MediaEngine.RejectLinks(destination);
                    File.Move(source,destination,false);
                }
                return true;
            });
            WatchReceivedThisPass=true;
            if(destination!=null){
                LocalProgrammeQuality.Remember(destination,info.Width,info.Height);
                progress?.Report(label+" · 已归档到 "+destination);
            }
        }
        if(saved.Subject!=subject||saved.Route!=route)throw new InvalidOperationException("本地下载凭据与本集不符。");
        if(ReceiptLineBlocked(saved))throw new InvalidDataException(PlaybackLineBlocklist.Rejected);
        var verifiedSize=await LocalProgrammeQuality.ProbeAsync(saved.Source,encoder,ct).ConfigureAwait(false);
        ProgrammeQuality.Require(verifiedSize.Width,verifiedSize.Height);
        if(ProgrammeAdGuard.NoSubtitles(saved.InspectedCaption)||ProgrammeAdGuard.NoSubtitles(InspectedLanguage(saved,verifiedSize)))
            throw new InvalidDataException("原片缺少中文字幕，暂缓本集，未交给出片。");
        if(repair!=null||saved.RepairOf!=null)return label+" · 已保存补档原片，原稿仍在平台，未重复投稿。";
        if(localGuard!=null)return label+" · 已保存补档原片，未启动出片和上传。";
        var current=ShelfShow(route.Show,route.Season);
        if(!current.Upload)return label+" · 已下载，投稿未开启，不出片。";
        if(WatchOutputStatus(saved,current) is {} local)return local;
        try{
            progress?.Report(label+" · 核对分集凭据与片尾，准备交接…");
            CheckWatchDigest(route,saved.Digest,ct);
            var ticket=CheckArrival(saved.Gap);
            var history=Intakes().Where(x=>x.Show==route.Show&&x.Season==route.Season&&x.State=="ready")
                .Select(x=>(x.Tail,x.TailHash)).Distinct().Take(2).ToArray();
            var chosen=await AutomaticTail.SelectAsync(tail,history,encoder,ct,progress:ProgressFor(saved.Line)).ConfigureAwait(false);
            Guard();
            using var pin=File.OpenRead(CheckedShelfFile(saved.Source));
            using var ending=File.OpenRead(CheckedShelfFile(chosen.Path));
            if(pin.Length!=saved.Size||await MirrorHash(pin,ct).ConfigureAwait(false)!=saved.Digest||
                !AutoTailSettings.AllowedSize(ending)||chosen.Digest!=null&&await MirrorHash(ending,ct).ConfigureAwait(false)!=chosen.Digest)
                throw new InvalidDataException("下载原片或片尾已变化。");
            await MediaEngine.CheckSourceIdentity(saved.Source,ct).ConfigureAwait(false);
            var id=CommitIntake(saved.Gap,saved.Source,chosen.Path,false,start.Generation,saved.Digest,chosen.Digest,
                ticket:ticket,network:true,beforeInsert:()=>{
                    Guard();
                    CheckWatchDigest(route,saved.Digest,ct);
                    if(WatchRenderRestriction(current,subject,route.Season,route.Episode) is {} hold)
                        throw new InvalidOperationException(hold.Stage+"，已保留原片，未交给出片。");
                },onInsert:key=>{
                    InitRouteProof();
                    Exec("INSERT INTO shelf_receipt(inbox,route,intake) VALUES($0,$1,$2)",-key,JsonSerializer.Serialize(route),key);
                    Exec("UPDATE watch_play SET intake=$0 WHERE show=$1 AND season=$2 AND episode=$3",key,route.Show,route.Season,route.Episode);
                    Event("WATCH_HANDOFF",label+" → #"+key);
                });
            WatchReceivedThisPass=true;
            return label+" · 已交给后台出片。";
        }catch(Exception ex)when(!ct.IsCancellationRequested&&WatchFailure(ex)){
            if(Control()!=start)return "准备代次已变。";
            if(WatchOutputStatus(saved,current) is {} status)return status;
            string reason=ex switch{
                FileNotFoundException or DirectoryNotFoundException=>"找不到原片、片尾或媒体目录。",
                UnauthorizedAccessException=>"无法访问原片、片尾或出片目录。",
                InvalidOperationException or InvalidDataException when !ex.Message.Contains("://")=>ex.Message,
                _=>"请核对原片、片尾、出片目录及文件占用情况。"
            };
            string note=$"{route.Title} 第 {route.Episode} 话 · 本地交接暂缓 · {reason}";
            Exec("INSERT OR IGNORE INTO watch_retry VALUES($0,$1,$2,$3)",route.Show,route.Season,route.Episode,DateTimeOffset.UtcNow.AddMinutes(10).UtcTicks);
            Event("WATCH_HANDOFF_PAUSE",note);
            progress?.Report(note);
            return note;
        }
    }
}
