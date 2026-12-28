namespace Xuji.Core;

// A feed is an attachment source, never sufficient evidence of a gap or permission.
public sealed partial class Store {
    void InitFeedReceipts()=>Exec("""
        CREATE TABLE IF NOT EXISTS feed_receipt(
          episode_key TEXT PRIMARY KEY,request_key TEXT NOT NULL,digest TEXT NOT NULL,bytes INTEGER NOT NULL)
        """);
    static string EpisodeKey(FeedDownloadRequest request)=>FeedKey(new{request.Show,request.Season,request.Episode})[..32];
    static string AttachmentKey(FeedDownloadRequest request)=>FeedKey(new{request.Url.AbsoluteUri,request.Sha256,request.Length})[..32];
    internal async Task<IReadOnlyList<long>> RefreshAndPrepare(string source,string show,int season,Uri feed,
        string tail,bool authorized,CancellationToken ct,
        Func<CancellationToken,Task<FeedReport>>? read=null,
        Func<FeedDownloadRequest,CancellationToken,Task<FeedDownloadResult>>? receive=null){
        var start=Control();
        var queued=new List<long>();
        if(!authorized||start.Intent!="simulation"||CurrentEdition(show,season).Active)return queued;
        var report=await (read?.Invoke(ct)??RefreshFeedAsync(source,show,season,feed,true,ct)).ConfigureAwait(false);
        if(report.Status!="ok"||Control()!=start)return queued;
        var gaps=DiscoveryQueue(DateTimeOffset.UtcNow).Where(x=>x.Site==source&&x.Id==show&&x.Season==season)
            .OrderBy(x=>x.Episode).ToList();
        foreach(var gap in gaps){
            ct.ThrowIfCancellationRequested();
            if(Control()!=start)break;
            var id=await PrepareFeedEpisode(report,gap,tail,true,receive??((r,t)=>DownloadFeedAsync(r,t)),ct).ConfigureAwait(false);
            if(id.HasValue)queued.Add(id.Value);
        }
        return queued;
    }
    internal async Task<long?> PrepareFeedEpisode(FeedReport report,DiscoveryEpisode gap,string tail,bool authorized,
        Func<FeedDownloadRequest,CancellationToken,Task<FeedDownloadResult>> download,
        CancellationToken ct=default){
        ct.ThrowIfCancellationRequested();
        var start=Control();
        if(!authorized||report.Status!="ok"||start.Intent!="simulation"||CurrentEdition(gap.Id,gap.Season).Active||
            !CanRunScope("preparation",gap.Id)||!DiscoveryQueue(DateTimeOffset.UtcNow).Contains(gap))return null;
        if(Inbox().Any(x=>x.Status is "等待" or "复检"&&x.Gap.Id==gap.Id&&x.Gap.Season==gap.Season&&x.Gap.Episode==gap.Episode))return null;
        var ticket=CheckArrival(gap);
        var hits=report.Entries.Where(x=>x.Source==gap.Site&&x.Show==gap.Id&&x.Season==gap.Season&&
            x.Episode==gap.Episode&&FeedMonitor.IsDirectMp4(x.Mp4)).ToArray();
        if(hits.Length!=1||!FeedObservations().Contains(hits[0]))return null;
        var entry=hits[0];
        bool Allowed()=>SourceDownloadAllowed(entry.Source)&&
            (!MainLibrary||!MediaLibraryPaths.Enabled||AllowedMediaHost(entry.Source,new Uri(entry.Mp4)));
        if(!Allowed()||
           !AutomaticEligible(gap.Id,gap.Season,AutomaticEdition(entry.Source,EditionTags.ForAttachment("",entry.Title,entry.Mp4))))return null;
        if(FeedObservations().Any(x=>x.Show==gap.Id&&x.Season==gap.Season&&x.Episode==gap.Episode&&
            x.Mp4!=""&&x.Mp4!=entry.Mp4))return null;
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置媒体工具");
        tail=Path.GetFullPath(tail);IntakePath(tail);
        using var tailLock=File.OpenRead(tail);
        if(tailLock.Length==0)throw new InvalidDataException("尾段为空");
        var request=new FeedDownloadRequest(entry.Show,entry.Season,entry.Episode,new Uri(entry.Mp4),true,start.Generation);
        var key=EpisodeKey(request);
        var file=LocateFeed(request).Final;
        MediaEngine.RejectLinks(file);
        if(!File.Exists(file)){
            var saved=await download(request,ct).ConfigureAwait(false);
            file=LocateFeed(request).Final;
            if(saved.Path!=file)throw new InvalidDataException("订阅下载位置与登记不一致。");
        }
        ct.ThrowIfCancellationRequested();
        if(Control()!=start||ConfiguredEncoder()!=encoder||!CanRunScope("preparation",gap.Id))return null;
        InitFeedReceipts();
        MediaEngine.RejectLinks(file);
        using var locked=File.OpenRead(file);
        using(var cmd=Cmd("SELECT digest,bytes FROM feed_receipt WHERE episode_key=$0 AND request_key=$1",key,AttachmentKey(request))){
            using var row=cmd.ExecuteReader();
            if(!row.Read()||locked.Length!=row.GetInt64(1)||MediaEngine.Hash(file)!=row.GetString(0))
                throw new InvalidDataException("同集素材与下载凭据不一致，不能自动接收");
        }
        // Only the main library can receive programme downloads. Independent
        // replay databases also exercise the generic attachment handoff here.
        if(MainLibrary)await ProgrammeQuality.RequireFileAsync(file,encoder,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Preparation is never authorization to submit.
        if(ConfiguredEncoder()!=encoder||!Allowed()||!ArrivalFresh(ticket)||PriorArrival(gap.Id,gap.Season,gap.Episode)!=null)return null;
        return AddIntake(gap,file,tail,false,start.Generation,ticket);
    }
}
