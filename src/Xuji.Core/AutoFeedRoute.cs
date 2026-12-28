using System.Text.Json;

namespace Xuji.Core;

// A proposal is scoped to one local store, one gap and one specific attachment.
// Neither the source URL nor an authorization is accepted from the presentation layer.
public sealed class AutoFeedRoute {
    public SourceRoute Route {get;}
    public string Host=>new Uri(Mp4).IdnHost;
    public string Language {get;}
    internal string Mp4 {get;}
    internal FsdmDirect? Direct {get;}
    internal ArrivalTicket Ticket {get;}
    internal string Stamp {get;}
    internal string? PrimaryStamp {get;init;}
    internal AutoFeedRoute(SourceRoute route,string mp4,ArrivalTicket ticket,string language,string stamp,FsdmDirect? direct=null){
        Route=route;Mp4=mp4;Ticket=ticket;Language=language;Stamp=stamp;Direct=direct;
    }
}

public sealed partial class Store {
    public AutoFeedRoute NextFeedRoute(string show,int season)=>ReadFeedPlan(show,season,false).Route!;

    (AutoFeedRoute? Route,FsdmPlan? Page) ReadFeedPlan(string show,int season,bool direct){
        (AutoFeedRoute?,FsdmPlan?) result=default;
        ReadHome(()=>result=SelectFeedRoute(show,season,direct));
        return result;
    }

    (AutoFeedRoute?,FsdmPlan?) SelectFeedRoute(string show,int season,bool direct){
        var mode=Dispatch();
        if(Control().Intent!="simulation"||!mode.Receive||!CanRunScope("preparation",show))
            throw new InvalidOperationException("请先开启新端的准备接收，并解除该番的准备暂停。");
        var item=ShelfShow(show,season);
        if(!item.Tracking||!item.Download)
            throw new InvalidOperationException("此番尚未同时开启追踪与下载。");
        var edition=CurrentEdition(show,season);
        if(edition.Active)
            throw new InvalidOperationException("本季已限定字幕或版本，请用核准的本机附件镜像接收，网络接收暂不支持此规则。");
        var now=DateTimeOffset.UtcNow;
        var desk=ProjectDesk(show,season,now);
        var gaps=CurrentGaps(now).Where(g=>g.Id==show&&g.Season==season).ToLookup(g=>g.Episode);
        var bindings=SourceCandidates(show,season).Where(x=>x.Bound).ToLookup(x=>x.Source);
        var health=HealthSnapshot().Rows.Where(x=>x.Show==show&&x.Season==season)
            .GroupBy(x=>x.Source).ToDictionary(g=>g.Key,g=>g.MaxBy(x=>x.Id)!.Result);
        var observations=FeedObservations();
        var byEpisode=observations.Where(x=>x.Show==show&&x.Season==season&&x.Mp4!="").ToLookup(x=>x.Episode);
        // A newly copied local file may not be reflected in the last accepted scan.
        // Local presence can veto an automatic transfer, never authorize one.
        HashSet<int>? local=null;
        if(direct&&gaps.Count!=0&&TrackedLocalFiles.Locate() is {} root){
            try{local=TrackedLocalFiles.Scan(root,Shows()).GetValueOrDefault(show)?.ToHashSet();}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                throw new InvalidOperationException("本机素材暂时不可读，暂停自动接收。",e);
            }
        }
        string? reason=null;
        // ProjectDesk already applies the per-season order, pins, subscription and pauses.
        // Never swap a higher-priority choice just because a lower row has a URL.
        foreach(var row in desk.Rows.Where(x=>x.CanReceive&&!x.Review&&x.Route!=null&&
                    (x.Route.Attachment||direct&&x.Route.Source=="FSDM"))
                    .OrderBy(x=>DispatchSettings.Rank(mode.Priority,x.Gap)).ThenByDescending(x=>x.Episode)){
            var route=row.Route!;
            if(!SourceDownloadAllowed(route.Source)){
                reason??="来源未勾选允许下载，已跳过。";continue;
            }
            if(local?.Contains(route.Episode)==true){
                reason??="本机素材目录或归档已有同集，不重复下载。";continue;
            }
            var matches=gaps[row.Episode].ToArray();
            if(matches.Length!=1||matches[0].Site!=route.Source){
                reason??="分集来源与独立缺集证明不一致，不能跨站借用。";continue;
            }
            var bound=bindings[route.Source].ToArray();
            if(bound.Length!=1||bound[0].Verdict!="精确"||health.GetValueOrDefault(route.Source)=="待复核"){
                reason??="来源绑定或番名仍待复核。";continue;
            }
            var entries=byEpisode[row.Episode].ToArray();
            if(!route.Attachment){
                if(mode.Mode==WorkMode.Prepare&&!entries.Any(e=>e.Source==route.Source)&&
                   PlanFsdm(route,bound[0],matches[0],mode) is {} plan)return (null,plan);
                reason??="原站线路、分集或自动接收授权不符。";continue;
            }
            var current=entries.Where(x=>x.Source==route.Source).ToArray();
            if(current.Length!=1||!FeedMonitor.IsDirectMp4(current[0].Mp4)||
               entries.Any(x=>x.Mp4!=current[0].Mp4)){
                reason??="同集附件不唯一或来源有冲突。";continue;
            }
            var entry=current[0];
            if(!AutoFeedAllowed(bound[0],entry,route.Revision,now)){
                reason??="订阅尚未核实、仅获准保存链接、已过期或已撤销。";continue;
            }
            if(observations.Any(x=>x.Mp4==entry.Mp4&&(x.Show,x.Season,x.Episode)!=(show,season,row.Episode))||
               UsedFsdmAddress(entry.Mp4)){
                reason??="同一附件被多集使用，请先核实。";continue;
            }
            var mark=AutomaticEdition(route.Source,EditionTags.ForAttachment(route.Title,entry.Title,entry.Mp4));
            if(!AutomaticEligible(mark)||!edition.Accepts(mark)){
                reason??="未确认符合本季字幕要求的正片，保留缺集。";continue;
            }
            var ticket=CheckArrival(matches[0]);
            if(!ArrivalFresh(ticket))throw new InvalidOperationException("档案已过期，请先刷新。");
            var stamp=FeedKey(new{database=Path.GetFullPath(db.DataSource),route,entry,ticket,mode,
                policy=BatchPolicy(show,season),bound=bound[0],edition,
                revision=SubscriptionRevision(show,season),review=ReviewEpoch(show,season,row.Episode),
                permission=MigrationTable("mirror_access")?MirrorRevision(show):0});
            return (new(route,entry.Mp4,ticket,mark.Language,stamp),null);
        }
        throw new InvalidOperationException(reason??"暂无同时具备可信缺集与首选授权 MP4 附件的分集。"+desk.Status);
    }

    public async Task<long> PrepareAutoFeedAsync(AutoFeedRoute choice,string tail,bool authorized,
        CancellationToken token=default,IProgress<long>? progress=null){
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(choice);
        if(!authorized)throw new InvalidOperationException("未授权本次附件下载，未联网。");
        if(!string.Equals(Path.GetFullPath(db.DataSource),Path.GetFullPath(RuntimePaths.Database),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅支持当前本机资料库。");
        var route=choice.Route;
        var ticket=choice.Ticket;
        if(ConfiguredEncoder() is not {} encoder||!EnvironmentCheck.Pair(encoder))
            throw new InvalidOperationException("请先配置 FFmpeg 和 ffprobe。");
        void Confirm(){
            token.ThrowIfCancellationRequested();
            if(!AllowedMediaHost(route.Source,new Uri(choice.Mp4))||ConfiguredEncoder()!=encoder||(choice.PrimaryStamp!=null?!CurrentAlternate(choice):
               choice.Direct!=null?!CurrentFsdmChoice(choice):
               NextFeedRoute(route.Show,route.Season).Stamp!=choice.Stamp))
                throw new InvalidOperationException("优先级、分集、文件、权限或来源已变化，请重新核准。");
        }
        InitMirrors();
        Confirm();
        var request=new FeedDownloadRequest(route.Show,route.Season,route.Episode,new Uri(choice.Mp4),true,ticket.Generation);
        var key=EpisodeKey(request);
        var file=LocateFeed(request).Final;
        MediaEngine.RejectLinks(file);
        tail=CheckedShelfFile(tail);
        CheckPair(file,tail);
        using var ending=File.OpenRead(tail);
        if(!AutoTailSettings.AllowedSize(ending))throw new InvalidDataException("片尾必须非空，普通片尾不超过 1 GiB，自动拼接片尾不超过 16 GiB。");
        var tailHash=await MirrorHash(ending,token,Confirm).ConfigureAwait(false);
        if(!File.Exists(file)){
            var tools=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
            // The same network transport and verifier as DownloadFeedAsync, with a live
            // route guard before requests, throughout transfer and before promotion.
            var saved=await DownloadFeedCore(request,FeedTransport(),tools.Probe,token,progress,confirm:Confirm,programme:true).ConfigureAwait(false);
            file=LocateFeed(request).Final;
            if(saved.Path!=file)throw new InvalidDataException("订阅下载位置与登记不一致。");
            CheckPair(file,tail);
        }
        Confirm();
        InitFeedReceipts();
        using var locked=File.OpenRead(CheckedShelfFile(file));
        string digest;
        using(var cmd=Cmd("SELECT digest,bytes FROM feed_receipt WHERE episode_key=$0 AND request_key=$1",key,AttachmentKey(request)))
        using(var r=cmd.ExecuteReader()){
            if(!r.Read()||locked.Length!=r.GetInt64(1))throw new InvalidDataException("下载凭据不匹配，保留现场。");
            digest=r.GetString(0);
        }
        if(await MirrorHash(locked,token,Confirm).ConfigureAwait(false)!=digest)
            throw new InvalidDataException("附件指纹变化，未进入准备队列。");
        await ProgrammeQuality.RequireFileAsync(file,encoder,token).ConfigureAwait(false);
        await MediaEngine.CheckSourceIdentity(file,token).ConfigureAwait(false);
        Confirm();
        // Persist route proof in the very same transaction as the intake; no publishing grant.
        return CommitIntake(ticket.Gap,file,tail,false,ticket.Generation,digest,tailHash,ticket:ticket,network:true,
            beforeInsert:Confirm,onInsert:id=>{
                token.ThrowIfCancellationRequested();
                InitRouteProof();
                Exec("INSERT INTO shelf_receipt(inbox,route,intake) VALUES($0,$1,$2)",-id,JsonSerializer.Serialize(route),id);
                if(choice.Direct is {} media)SaveFsdmReceipt(id,route,media);
                if(choice.PrimaryStamp!=null)SaveAlternateReceipt(id,choice);
                Event("AUTO_FEED_HANDOFF",$"{route.Source} · {route.Show} S{route.Season}E{route.Episode} → #{id}");
            });
    }
}
