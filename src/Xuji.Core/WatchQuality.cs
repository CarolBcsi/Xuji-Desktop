using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    enum WatchChange { None, Upgrade, Recover }
    static bool MatchesWatch(WatchReceipt saved,string show,int season,int episode,int subject)=>
        saved.Subject==subject&&subject>0&&saved.Gap is {Kind:WatchKind} gap&&saved.Route is {Attachment:false} r&&
        (gap.Id,gap.Season,gap.Episode)==(show,season,episode)&&(r.Show,r.Season,r.Episode)==(show,season,episode)&&
        gap.Site==r.Source&&!string.IsNullOrWhiteSpace(r.Source)&&!string.IsNullOrWhiteSpace(r.Title)&&
        !string.IsNullOrWhiteSpace(saved.Line)&&saved.Source is {Length:>3} path&&char.IsAsciiLetter(path[0])&&
        path[1]==':'&&path[2]==Path.DirectorySeparatorChar&&!path.AsSpan(2).Contains(':')&&!path.Contains('\0')&&saved.Size>0&&
        saved.Digest is {Length:64}&&saved.Digest.All(char.IsAsciiHexDigit);

    // Missing historical archives have no native_posts row. Reuse the
    // account-bound queue decision at the hand-off, even when the collection
    // has disappeared. A local download alone cannot clear that decision.
    internal NativeQueueHold? WatchRenderRestriction(ShowRow owner,int subject,int season,int episode){
        if(owner.Season.Length==0||subject<=0||season<=0||episode<=0||CurrentPublicIndex() is not {} index)return null;
        var owners=Shows().ToArray();
        if(!owners.Any(x=>x.Id==owner.Id&&x.Season==owner.Season)||BangumiFor(owner.Id)!=subject||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry||
           LocalOrdinal(owner,entry)!=season)return null;
        var match=NativeLibraryQueue.RestrictedEpisodes(this,index.Uid,owners,index.Directory)
            .GetValueOrDefault((owner.Season,episode));
        return match?.ShowId==owner.Id?match:null;
    }

    // NativeLibraryQueue owns an existing local render. The legacy intake
    // would use the same destination and cannot overwrite or adopt that file.
    // This is a scheduling hint only. VerifyLocal still checks both videos
    // before publication, including their actual bytes and resolution.
    string? WatchOutputStatus(WatchReceipt saved,ShowRow owner){
        if(!MainLibrary||!MediaLibraryPaths.Enabled||saved.RepairOf!=null)return null;
        var r=saved.Route;
        string label=$"{owner.Site} 第 {r.Episode} 话 · ";
        try{
            if(WatchRenderRestriction(owner,saved.Subject,r.Season,r.Episode) is {} hold)
                return label+hold.Stage+"，已保留下载原片，不重复出片。";
            var paths=MediaLibraryPaths.Read();
            var title=ManualName(owner);
            var output=MediaLibraryPaths.EpisodePath(paths.Output,title,r.Episode);
            if(saved.Source!=MediaLibraryPaths.EpisodePath(paths.Download,title,r.Episode))
                return Path.Exists(output)?label+"同集已有成片，原片路径与当前目录不符，请核对。":null;
            if(!LocalEpisodeRender.Occupied(saved.Source,output))return null;
            var evidence=LocalEpisodeRender.Read(saved.Source,output,out var issue);
            if(issue!=null)return label+issue;
            if(evidence==null||evidence.SourceHash!=saved.Digest)
                return label+"同集文件或排片凭据不完整、已变化，请核对，已保留原文件。";
            if(LocalProgrammeQuality.Issue(output) is {} problem)return label+"成片"+problem;
            var file=new FileInfo(saved.Source);
            var raw=new LocalEpisodeFile(owner.Id,r.Episode,saved.Source,file.Length,file.LastWriteTimeUtc);
            if(!LocalProgrammeQuality.TryGet(saved.Source,out int width,out int height)||!ProgrammeQuality.MeetsMinimum(width,height)||
               !CanWatch(LibraryCaption(raw,owner,r.Season,saved.Subject,evidence.SourceHash))||
               !WatchRouteAllowed(r,saved.Subject,local:true)||!WatchPreparationOwner(owner,saved.Subject))
                return label+"已有排片记录，原片、字幕线路或合集绑定待核对。";
            return label+"已有本地成片，由本地排片队列核对，不重复收件。";
        }catch(Exception ex)when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException){
            return label+"无法核实本地成片或排片凭据，请核对媒体目录。";
        }
    }

    // Desktop and Worker may observe different in-memory captions. Check the
    // current detector's digest-bound cache too. Cache misses only suppress
    // polling. They are never evidence that a replacement is allowed.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,long> CaptionMisses=new();
    static string? InspectedLanguage(WatchReceipt receipt,MediaInfo media){
        if(ProgrammeAdGuard.ScreenCaption(receipt.Digest) is {} current)return current;
        var report=ProgrammeAdCache.For(receipt.Digest,receipt.Size,media).Get(media);
        return report is {State:ProgrammeAdState.NoEvidence}?report.Caption:null;
    }
    static async Task<bool> ForeignWatchSource(WatchReceipt receipt,string encoder,CancellationToken ct){
        if(ProgrammeAdGuard.ScreenCaption(receipt.Digest) is {} current)return current=="非中文";
        if(!File.Exists(Path.Combine(RuntimePaths.Data,"programme-analysis.db")))return false;
        string key=RuntimePaths.Data+"/"+receipt.Digest;
        long now=Environment.TickCount64;
        if(CaptionMisses.TryGetValue(key,out long due)&&now<due)return false;
        var media=await LocalProgrammeQuality.ProbeAsync(receipt.Source,encoder,ct).ConfigureAwait(false);
        if(InspectedLanguage(receipt,media)=="非中文")return true;
        if(CaptionMisses.Count>=8192)CaptionMisses.Clear();
        CaptionMisses[key]=now+300000;
        return false;
    }
    bool ForeignSourceFree(WatchReceipt saved,ShowRow owner,MediaFolders paths){
        var route=saved.Route;
        if(saved.RepairOf!=null||saved.Gap.FirstSeen==default||saved.Gap.FirstSeen>DateTimeOffset.UtcNow||
           route.Original<=0||PackLine(route.Revision) is not {} map||route.Original!=route.Episode-map.Shift||
           ReadRepair(route.Show,route.Season,route.Episode)!=null||
           !WatchRouteAllowed(route,saved.Subject,local:true))return false;
        string output=MediaLibraryPaths.EpisodePath(paths.Output,ManualName(owner),route.Episode);
        if(LocalEpisodeRender.Occupied(saved.Source,output))return false;
        // Reuse the read-only dependency check (including shared paths,
        // active locks, private edits, retained revisions and multipart files).
        // An empty archive list deliberately rejects any archived derivative.
        try{
            if(TrackingBusy(new(owner,saved.Subject,route.Season,paths,DateTime.UtcNow.Ticks),
                new(route.Episode,saved.Source,output,saved.Digest,saved,null,null,null,[],"[]")))return false;
        }catch(Exception ex)when(ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException){
            return false;
        }
        if(MigrationTable("local_intake")){
            using var query=Cmd("SELECT 1 FROM local_intake WHERE (show_id=$0 AND season=$1 AND episode=$2) OR digest=$3 LIMIT 1",
                route.Show,route.Season,route.Episode,saved.Digest);
            if(query.ExecuteScalar()!=null)return false;
        }
        if(MigrationTable("render_jobs")){
            using var query=Cmd("SELECT 1 FROM render_jobs WHERE source_hash=$0 OR tail_hash=$0 LIMIT 1",saved.Digest);
            if(query.ExecuteScalar()!=null)return false;
        }
        if(long.TryParse(owner.Season,out long collection)&&MigrationTable("native_posts")){
            using var query=Cmd("SELECT 1 FROM native_posts WHERE season=$0 AND ep=$1 LIMIT 1",collection,route.Episode);
            if(query.ExecuteScalar()!=null)return false;
        }
        return true;
    }

    // Only upgrade a file the app received, before it has been consumed by a
    // render or intake job. A user's unrelated file is never a replacement target.
    async Task<bool> NeedsWatchUpgrade(WatchReceipt saved,CancellationToken ct)=>
        await WatchChangeFor(saved,ct).ConfigureAwait(false)!=WatchChange.None;
    async Task<WatchChange> WatchChangeFor(WatchReceipt saved,CancellationToken ct){
        if(!MainLibrary||!MediaLibraryPaths.Enabled||saved.Route is not {} r||string.IsNullOrWhiteSpace(r.Show)||
           !MatchesWatch(saved,r.Show,r.Season,r.Episode,BangumiFor(r.Show)??0))return WatchChange.None;
        var paths=MediaLibraryPaths.Read();
        var owner=ShelfShow(r.Show,r.Season);
        var name=ManualName(owner);
        if(saved.Source!=MediaLibraryPaths.EpisodePath(paths.Download,name,r.Episode)||
           ConfiguredEncoder() is not {} encoder)return WatchChange.None;
        var file=new FileInfo(saved.Source);
        if(file.Exists){
            if(file.Length!=saved.Size)return WatchChange.None;
            if(!LocalProgrammeQuality.TryGet(saved.Source,out var w,out var h)){
                var media=await LocalProgrammeQuality.ProbeAsync(saved.Source,encoder,ct).ConfigureAwait(false);
                w=media.Width;h=media.Height;
            }
            if(ProgrammeQuality.MeetsMinimum(w,h)){
                if(!await ForeignWatchSource(saved,encoder,ct).ConfigureAwait(false)||!ForeignSourceFree(saved,owner,paths))
                    return WatchChange.None;
                // Even readers that allow renames must finish before we try
                // replacing their source. Repeated before the final hash.
                using var exclusive=new FileStream(CheckedShelfFile(saved.Source),FileMode.Open,FileAccess.Read,FileShare.None);
                if(!SingleLocalMedia(exclusive)||exclusive.Length!=saved.Size)return WatchChange.None;
            }
        }else return CanRecoverWatch(saved,owner,paths,ct)?WatchChange.Recover:WatchChange.None;
        if(LocalEpisodeRender.Occupied(saved.Source,MediaLibraryPaths.EpisodePath(paths.Output,name,r.Episode)))return WatchChange.None;
        using var cmd=Cmd("SELECT 1 FROM watch_play WHERE show=$0 AND season=$1 AND episode=$2 AND intake IS NULL",r.Show,r.Season,r.Episode);
        return cmd.ExecuteScalar()==null?WatchChange.None:WatchChange.Upgrade;
    }

    // A missing file has no bytes to compare. Require the original map, subject,
    // line and library slot, and reject evidence that another job used the slot.
    bool CanRecoverWatch(WatchReceipt saved,ShowRow owner,MediaFolders paths,CancellationToken ct){
        var r=saved.Route;
        int ep=r.Episode;
        var repair=ReadRepair(r.Show,r.Season,ep);
        var original=OriginalForReview(owner,saved.Subject,r.Season,ep);
        bool restore=original?.Digest==saved.Digest;
        if(Control().Intent!="simulation"||Dispatch().Mode!=WorkMode.Prepare||
           saved.RepairOf!=null&&saved.RepairOf!=(original?.Bvid??repair?.Original.Bvid)||
           saved.Gap.FirstSeen==default||saved.Gap.FirstSeen>DateTimeOffset.UtcNow||r.Original<=0||
           string.IsNullOrWhiteSpace(r.Revision)||string.IsNullOrWhiteSpace(r.Line)||Path.Exists(saved.Source)||
           Path.Exists(saved.Source+".download.json")||repair is {Ready:false}||
           original==null&&ReadVerifiedPublished(r.Show,r.Season,ep)||PriorArrival(r.Show,r.Season,ep,localRepair:repair!=null)!=null||
           PackLine(r.Revision) is not {} map||r.Original!=ep-map.Shift||
           !WatchRouteAllowed(r,saved.Subject)&&!(saved.ProgrammeWork==CatalogWorkKey(map.Work)&&
              ConfirmedAdditionalEpisodes(owner,saved.Subject,r.Season,ep-1,DateTimeOffset.UtcNow).Contains(ep))||
           !EligibleWatchCaption(r,saved.Line)||ReadWatch(r.Show,r.Season,ep)!=saved)return false;
        var output=MediaLibraryPaths.EpisodePath(paths.Output,ManualName(owner),ep);
        var evidence=LocalEpisodeRender.BeforeSourceChange(saved.Source,output);
        using var linked=Cmd("SELECT intake FROM watch_play WHERE show=$0 AND season=$1 AND episode=$2",r.Show,r.Season,ep);
        var intake=linked.ExecuteScalar() as long?;
        var job=intake==null?null:Intakes().SingleOrDefault(j=>j.Id==intake&&j.State=="ready"&&j.Source==saved.Source&&
            j.Digest==saved.Digest&&j.Size==saved.Size&&j.Show==r.Show&&j.Season==r.Season&&j.Episode==ep);
        if(intake!=null&&(!restore||job==null)||LocalEpisodeRender.Occupied(saved.Source,output)&&
            (!restore||evidence?.SourceHash!=saved.Digest&&job?.Output!=output))return false;
        if(MigrationTable("render_jobs")){
            using var q=Cmd("""
                SELECT 1 FROM render_jobs WHERE (source=$0 COLLATE NOCASE OR source_hash=$1)
                AND NOT (id=$2 AND state='completed' AND source_hash=$1) LIMIT 1
                """,saved.Source,saved.Digest,job?.RenderId??-1);
            if(q.ExecuteScalar()!=null)return false;
        }
        if(MigrationTable("local_intake")){
            using var q=Cmd("""
                SELECT 1 FROM local_intake WHERE ((show_id=$0 AND season=$1 AND episode=$2)
                OR source=$3 COLLATE NOCASE OR local_file=$3 COLLATE NOCASE OR digest=$4) AND id<>$5 LIMIT 1
                """,r.Show,r.Season,ep,saved.Source,saved.Digest,job?.Id??-1);
            if(q.ExecuteScalar()!=null)return false;
        }

        var aliases=string.IsNullOrWhiteSpace(owner.Aliases)?"{}":owner.Aliases;
        var titles=new[]{owner.Site,owner.Local}.Concat(AliasNames(aliases)).Concat(AliasNames(aliases,"localAliases"))
            .Where(x=>!string.IsNullOrWhiteSpace(x)).ToArray();
        var names=new NativeAlias.Names(owner.Site,titles);
        bool SameEpisode(string title){
            var text=title.Normalize(NormalizationForm.FormKC);
            var labels=NativeOrder.Labels.Matches(text);
            return labels.Count==1&&NativeOrder.TryNumber(labels[0],out int n)&&n==ep&&names.Exact(NativeOrder.Labels.Replace(text,"").Trim());
        }
        if(CurrentPublicIndex()?.Directory.Videos.Any(v=>SameEpisode(v.Title)&&v.Aid!=(original?.Aid??repair?.Original.Aid))==true)return false;
        if(MigrationTable("native_posts")){
            using var q=Cmd("SELECT season,title FROM native_posts WHERE ep=$0 AND NOT (uid=$1 AND season=$2 AND aid=$3)",
                ep,original?.Uid??-1,original?.Collection??-1,original?.Aid??-1);
            using var row=q.ExecuteReader();
            while(row.Read())if(row.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture)==owner.Season||
                SameEpisode(row.GetString(1)))return false;
        }
        // The general inventory omits small, ambiguous and zero-byte media.
        // Here even those files must be left alone, including alternate padding.
        static string Key(string title)=>string.Concat(title.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)));
        var keys=titles.Select(t=>Key(MediaLibraryPaths.Title(t))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string root in new[]{paths.Download,paths.Output}){
            var folders=Directory.EnumerateDirectories(root).Where(dir=>keys.Contains(Key(Path.GetFileName(dir)))||
                Path.GetFileName(dir)==".待移出_已上传B站").Prepend(root);
            foreach(string dir in folders){
                ct.ThrowIfCancellationRequested();
                foreach(string path in Directory.EnumerateFiles(ShelfFiles.Folder(dir))){
                    ct.ThrowIfCancellationRequested();
                    if(restore&&path==output&&(job?.Output==output||evidence?.SourceHash==saved.Digest))continue;
                    if(LocalEpisodeIndex.Episode(path,out var title)==ep&&keys.Contains(Key(title)))return false;
                }
            }
        }
        return true;
    }

    async Task UpgradeWatch(WatchReceipt prior,WatchReceipt next,string staged,string encoder,Action guard,CancellationToken ct){
        var route=next.Route;
        var dest=next.Source;
        if(dest!=prior.Source||prior.Subject!=next.Subject||prior.Route.Show!=route.Show||
            prior.Route.Season!=route.Season||prior.Route.Episode!=route.Episode||
            await WatchChangeFor(prior,ct).ConfigureAwait(false)!=WatchChange.Upgrade)
            throw new InvalidDataException("原片与接收记录已变化，未覆盖。");
        using var original=new FileStream(CheckedShelfFile(dest),FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(original.Length!=prior.Size||await MirrorHash(original,ct).ConfigureAwait(false)!=prior.Digest)
            throw new InvalidDataException("原片已由用户更改，未替换。");
        var oldMedia=await LocalProgrammeQuality.ProbeAsync(dest,encoder,ct,true).ConfigureAwait(false);
        var newMedia=await LocalProgrammeQuality.ProbeAsync(staged,encoder,ct,true).ConfigureAwait(false);
        ProgrammeQuality.Require(newMedia.Width,newMedia.Height);
        bool foreign=InspectedLanguage(prior,oldMedia)=="非中文";
        if(!foreign&&ProgrammeQuality.MeetsMinimum(oldMedia.Width,oldMedia.Height)||
           !double.IsFinite(oldMedia.Duration)||!double.IsFinite(newMedia.Duration)||Math.Abs(newMedia.Duration-oldMedia.Duration)>8)
            throw new InvalidDataException("原片已经合格或新旧片长不一致，未替换。");
        using var candidate=new FileStream(CheckedShelfFile(staged),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!SingleLocalMedia(original)||!SingleLocalMedia(candidate)||candidate.Length!=next.Size||
            await MirrorHash(candidate,ct).ConfigureAwait(false)!=next.Digest)
            throw new InvalidDataException("原片或候选片源的指纹、链接已变化，未替换。");
        if(foreign&&(next.Digest==prior.Digest||next.InspectedCaption is not ("简中" or "简繁" or "繁中")||
            InspectedLanguage(next,newMedia)!=next.InspectedCaption))
            throw new InvalidDataException("候选片源未核实中文字幕，保留原片，继续换源。");
        string old=staged+"."+Guid.NewGuid().ToString("N")+".previous";
        bool moved=false;
        try{
            Atomic(()=>{
                guard();
                CheckWatchDigest(route,next.Digest,ct);
                if(ReadWatch(route.Show,route.Season,route.Episode)!=prior)
                    throw new InvalidOperationException("接收记录已变化，未覆盖。");
                var paths=MediaLibraryPaths.Read();
                var owner=ShelfShow(route.Show,route.Season);
                var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
                if(MediaLibraryPaths.EpisodePath(paths.Download,name,route.Episode)!=dest||
                   LocalEpisodeRender.Occupied(dest,MediaLibraryPaths.EpisodePath(paths.Output,name,route.Episode)))
                    throw new InvalidOperationException("目录变化或已有成片，保留原片。");
                if(foreign&&(!ForeignSourceFree(prior,owner,paths)||!WatchRouteAllowed(route,next.Subject,local:true)||
                    ReceiptLineBlocked(next)||!CurrentEdition(route.Show,route.Season).Accepts(VerifiedCaption(next))))
                    throw new InvalidOperationException("原片已有引用或线路条件变化，保留原片。");
                VerifyTrackingPin(original,new(dest,prior.Digest,prior.Size),DateTime.MaxValue.Ticks);
                VerifyTrackingPin(candidate,new(staged,next.Digest,next.Size),DateTime.MaxValue.Ticks);
                using var update=Cmd("UPDATE watch_play SET receipt=$0 WHERE show=$1 AND season=$2 AND episode=$3 AND intake IS NULL",
                    JsonSerializer.Serialize(next),route.Show,route.Season,route.Episode);
                if(update.ExecuteNonQuery()!=1)throw new InvalidOperationException("已有接收任务，保留原片。");
                Exec("DELETE FROM watch_retry WHERE show=$0 AND season=$1 AND episode=$2",route.Show,route.Season,route.Episode);
                string reason=foreign?$"非中文 → {next.InspectedCaption}":$"{oldMedia.Width}×{oldMedia.Height} → {newMedia.Width}×{newMedia.Height}";
                Event("WATCH_UPGRADE",$"{route.Title} 第 {route.Episode} 话 · {reason} · {next.Line}");
                MediaEngine.RejectLinks(dest);
                ct.ThrowIfCancellationRequested();
                candidate.Dispose();
                File.Replace(staged,dest,old,true);
                moved=true;
                return true;
            });
        }catch{
            if(moved){original.Dispose();File.Replace(old,dest,null,true);}
            throw;
        }
        original.Dispose();
        LocalProgrammeQuality.Remember(dest,newMedia.Width,newMedia.Height);
        File.Delete(old);
    }
}
