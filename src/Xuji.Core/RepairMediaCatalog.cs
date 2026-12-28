namespace Xuji.Core;

public sealed partial class Store {
    // Single-title intake shares the desktop catalogue and normal source grants.
    // This action never starts a queue or submits a video.
    internal async Task<CalendarEpisode[]> RefreshRepairCatalog(string show,int subject,int season,Action guard,
        IProgress<string>? progress,CancellationToken ct){
        ShelfStopped();
        var owner=ShelfShow(show,season);
        var initial=Control();
        var entry=BangumiEntries().Single(x=>x.Id==subject);
        var sources=SeasonProviders(show,season);
        string pin=PinnedSource(show,season);
        void Check(){
            ct.ThrowIfCancellationRequested();guard();
            if(!owner.Download||!WatchAllowed(owner,subject,season)||!sources.SequenceEqual(SeasonProviders(show,season))||
               ShelfShow(show,season)!=owner||Control()!=initial||PinnedSource(show,season)!=pin||WatchSeason(owner,entry)!=season)
                throw new InvalidOperationException("补档名单、季号或来源设置已变化。");
        }
        Check();
        var air=await LoadAir(show,subject,ct).ConfigureAwait(false);
        if(air.Length==0)progress?.Report("Bangumi 无正片排期，逐集核对已授权来源的正片目录。");
        Check();
        var proof=new List<SourceCheck>();
        foreach(var provider in sources.Where(p=>p.Enabled&&p.DownloadAllowed&&WatchSupported(p.Id)&&
                 (pin==""||p.Id==pin))){
            Check();
            var id=provider.Id;
            var label=provider.Name+" · ";
            if(WatchProviderPaused(provider)){progress?.Report(label+"暂停中，跳过");continue;}
            try{
                SourceCandidate hit;
                FeedReport report;
                AniChWatchWork? accountCatalog=null;
                if(id=="AniCh"){
                    var work=await AniChWatchWorkAsync(show,season,Check,ct).ConfigureAwait(false);
                    accountCatalog=work;
                    hit=BindAniChCatalog(show,season,work,Check);
                    report=SaveAniChCatalog(hit,work,air,Check);
                }else{
                    hit=SourceCandidates(show,season).SingleOrDefault(h=>h.Source==id&&h.Bound&&h.Verdict=="精确")!;
                    if(hit==null){
                        var result=(await SearchOnlineCoreAsync(show,season,new WatchHandler(this,Check,catalogRequest:true),
                            progress,ct,onlySource:id,watchSpellings:true).ConfigureAwait(false)).Single();
                        Check();
                        if(result.ExactLink=="")throw new InvalidDataException(result.Status);
                        if(id=="FSDM"&&LegacyFsdmDetail(show) is {} legacy&&result.ExactLink!=legacy.AbsoluteUri)
                            throw new InvalidDataException("番薯的作品编号与原名单不一致。");
                        hit=FollowExactResult(show,season,result);
                    }
                    report=await RefreshOnlineEpisodesCoreAsync(hit,true,new WatchHandler(this,Check,catalogRequest:true),ct,null,air).ConfigureAwait(false);
                }
                Check();
                if(report.Status!="ok")throw new InvalidDataException(report.Reason);
                var pack=CurrentPack(hit);
                var map=PackLine(pack.Revision)??throw new InvalidDataException("缺少可追溯的分集映射。");
                var real=report.Entries.Select(e=>e.Episode).Distinct().Order().ToArray();
                var lines=EpisodeLines(pack.Revision);
                var check=new SourceCheck(provider.Name,"精确匹配",report.Reason,real.Length){
                    Numbers=real,Selected=real,ExactTitle=hit.Title,Line=map.Line,Lines=lines,Shift=map.Shift,
                    CatalogWork=CatalogWorkKey(hit.Link),ObservedAt=DateTimeOffset.UtcNow,ProgrammeTotal=report.ProgrammeTotal,
                    ProgrammeComplete=report.ProgrammeComplete,
                    Simplified=id=="AniCh"?[]:real.Where(n=>PlaybackMark(hit,lines.GetValueOrDefault(n,map.Line)) is {Extra:false} mark&&EditionRule.HasHans(mark)).ToArray()
                };
                proof.Add(accountCatalog==null?check:MarkAniChCheck(check,accountCatalog,Control().Generation));
                progress?.Report($"{label}《{hit.Title}》 · {real.Length} 集 · 季内 {string.Join("、",real)} · 偏移 {map.Shift}");
            }catch(Exception e)when(!ct.IsCancellationRequested&&WatchFailure(e)){
                Check();
                if(WatchHold(e)){
                    var host=id=="AniCh"?AniChWatchHost:LookupAddress(provider,"")?.IdnHost;
                    if(host!=null)PauseWatchHost(host,e);
                }
                progress?.Report(label+WatchReason(e));
            }
        }
        Check();
        SaveProof(owner,season,subject,air,proof.ToArray());
        return air;
    }
}
