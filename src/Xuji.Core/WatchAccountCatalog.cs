namespace Xuji.Core;

public sealed partial class Store {
    // A query constraint, not a subtitle attestation. The episode API must
    // subsequently return a distinct explicitly labelled stream for this work.
    internal const string AniChCatalogLine="AniCh · 简中优先（逐集待核）";

    internal SourceCandidate BindAniChCatalog(string show,int season,AniChWatchWork work,Action guard){
        SourceCandidate? result=null;
        Atomic(()=>{
            guard();
            var provider=Provider("AniCh");
            var row=ShelfShow(show,season);
            if(!row.Tracking||!row.Download||BangumiFor(show) is not int subject||!WatchAllowed(row,subject,season)||
               !provider.Enabled||!provider.DownloadAllowed||WatchProviderPaused(provider)||
               PinnedSource(show,season) is not ("" or "AniCh")||work.Id<=0||work.Episodes.Length==0)
                throw new InvalidOperationException("AniCh 名单、下载授权或分集已变化。");
            var prior=SourceCandidates(show,season).Where(x=>x.Source=="AniCh"&&x.Bound).ToArray();
            var desired=new SourceCandidate(show,season,"AniCh",provider.Name,work.Title,work.Link,"精确",true);
            if(prior.Length>0){
                if(prior.Length!=1||prior[0]!=desired)throw new InvalidDataException("AniCh 原绑定与本次匹配不符。");
                result=prior[0];
                return false;
            }
            SaveSourceHits("AniCh",show,season,[new(work.Title,work.Link)]);
            Exec("UPDATE source_page SET chosen=$0 WHERE provider='AniCh' AND show=$1 AND season=$2 AND chosen=''",work.Link,show,season);
            if(!SourceCandidates(show,season).Contains(desired))throw new InvalidDataException("AniCh 未得到唯一精确匹配。");
            result=desired;
            Event("SOURCE_BIND",$"{show} S{season} · AniCh · 已核对唯一匹配");
            return true;
        });
        return result!;
    }

    internal FeedReport SaveAniChCatalog(SourceCandidate hit,AniChWatchWork work,CalendarEpisode[] air,Action guard){
        if(hit.Source!="AniCh"||hit.Verdict!="精确"||!hit.Bound||hit.Link!=work.Link||hit.Title!=work.Title||
           work.Id<=0||work.Episodes.Length==0)throw new InvalidDataException("AniCh 作品与绑定不一致。");
        int offset=CalendarShift(hit.Title,work.Episodes,air);
        if(hit.Season>1&&SourceMatching.Cour(hit.Title)<2&&air.Length>0)
            offset=MappedSeasonOffset(work.Episodes,air);
        var pack=new EpisodePack(hit.Source,hit.Link,hit.Title,hit.Season,[new(AniChCatalogLine,work.Episodes)]);
        var report=pack.Select(hit,AniChCatalogLine,offset);
        return Atomic(()=>{
            guard();
            CurrentChoice(hit);
            if(!SourceDownloadAllowed("AniCh")||WatchProviderPaused(Provider("AniCh"))||
               PinnedSource(hit.Show,hit.Season) is not ("" or "AniCh"))
                throw new InvalidOperationException("AniCh 下载授权、选择或暂停状态已变化。");
            InitShelfWatch();
            var saved=SavePack(hit,AniChCatalogLine,offset,report,true);
            if(saved.Status=="ok")RecordAniChNotes(hit,work,offset,air);
            return saved;
        });
    }
}
