using System.Globalization;

namespace Xuji.Core;

public sealed partial class Store {
    // Repair and recovery use the same eligible sources and language tiers as
    // initial downloads. Actual media access still requires the current grant,
    // account, series binding, blocklist and availability checks.
    bool RepairLine(SourceRoute route,string? line=null)=>WatchSupported(route.Source)&&
        EligibleWatchCaption(route,line);
    internal async Task<string> AcquireRepairRawAsync(string show,int subject,int season,int episode,
        Func<PlayPageRequest,CancellationToken,Task<PlayMedia>> resolve,Action check,
        IProgress<string>? progress,CancellationToken ct,Func<HttpMessageHandler>? transport=null,
        Func<Uri,CancellationToken,Task<string>>? reader=null){
        ShelfStopped();
        if(!MediaLibraryPaths.Enabled||!MainLibrary)throw new InvalidOperationException("请先指定本机媒体目录。");
        var owner=ShelfShow(show,season);
        var settings=MediaLibraryPaths.Read();
        var start=Control();
        var path=Path.GetFullPath(db.DataSource)+".auto-feed.lock";
        MediaEngine.RejectLinks(path);
        using var lease=File.Open(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var proof=Proof(show);
        var now=DateTimeOffset.UtcNow;
        var day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        if(proof==null||proof.Subject!=subject||proof.Title!=owner.Site||proof.Season!=season||
           proof.At>now||now-proof.At>TimeSpan.FromHours(8)||!WatchEpisodeDue(proof.Air,episode,day)||
           !ProgrammeEpisodeAllowed(show,subject,season,episode))
            throw new InvalidDataException("尚无同番同季已播的有效日历和来源记录。");
        var repair=ReadRepair(show,season,episode);
        void Guard(){
            ct.ThrowIfCancellationRequested();check();
            if(repair is {Ready:false}||ReadRepair(show,season,episode)!=repair)
                throw new InvalidOperationException("原稿状态不支持自动备片，请重新同步。");
            if(Control()!=start||!owner.Download||!WatchAllowed(owner,subject,season)||ShelfShow(show,season)!=owner||
               MediaLibraryPaths.Read()!=settings||IsReviewBlocked(show,season,episode)||
               !ReceptionRule(show,season).Includes(episode)||ReadVerifiedPublished(show,season,episode))
                throw new InvalidOperationException("账号、排期、保存目录、名单或原稿状态变化。");
        }
        Guard();
        InitWatchReceipts();
        var before=ReadWatch(show,season,episode);
        bool upgrade=before!=null&&await NeedsWatchUpgrade(before,ct).ConfigureAwait(false);
        if(!upgrade&&LocalEpisodeIndex.Read(settings.Download,Shows().ToArray(),ct).Any(f=>f.Show==show&&f.Episode==episode))
            return "下载目录已有本集原片，不重复下载。";
        if(before!=null&&!upgrade)return "已有本集接收凭据，请核对原片路径。";
        if(upgrade)progress?.Report($"第 {episode} 集已有原片低于 1080p，先换线验片再替换。");
        if(Intakes().Any(j=>j.Show==show&&j.Season==season&&j.Episode==episode))return "已有本集队列记录，不重复接收。";
        if(PriorArrival(show,season,episode,localRepair:repair!=null) is {} reason)return reason;
        var routes=SourceOptions(show,season).Where(r=>r.Episode==episode&&
            RepairLine(r)&&ProofHasRoute(proof,r)&&
            WatchRouteAllowed(r,subject)&&!WatchHostPaused(OnlineWatchHolds(),WatchHost(r))).ToArray();
        if(routes.Length==0)throw new InvalidDataException("可用来源均无本集可核对线路。");
        var options=await CompareWatchDurations(routes,resolve,ct,transport,reader,progress,Guard).ConfigureAwait(false);
        var captions=CaptionPlan(options);
        foreach(var option in captions.Choices()){
            Guard();
            var route=option.Route;
            var holds=OnlineWatchHolds();
            if(!RepairLine(route,option.Line)||WatchHostPaused(holds,WatchHost(route))||
               option.AniCh?.Media is {} uri&&WatchHostPaused(holds,uri.IdnHost))continue;
            if(option.Media is {} media&&(PlaybackLineBlocklist.Listed(media.Url)||PlaybackLineBlocklist.Listed(media.Page)||
               WatchMediaHeld(media)||WatchMediaCooling(route,option.AniCh?.StableAdLine??option.Line,media,DateTimeOffset.UtcNow)))continue;
            try{
                var result=await ReceiveWatch(option,captions,"",resolve,ct,transport,reader,progress,Guard,repairOnly:true).ConfigureAwait(false);
                if(result!=null)return result;
            }
            catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                Guard();
                progress?.Report($"{route.Provider} · {option.Line} · {WatchReason(e)}");
                if(ReadWatch(show,season,episode)!=before)throw;
                if(WatchHold(e))PauseWatchHost(option.AniCh?.Media?.IdnHost??WatchHost(route),e);
            }
        }
        throw new InvalidDataException("本集暂未取得可核实的 1080p 或更高的中文字幕正片。");
    }
}
