using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // The original receipt remains immutable. The operator's separate authorization
    // pins a source path and SHA for this round, including its subsequent revisions.
    sealed record SourceAnchor(string File,string Original,string Prior,string Output,string OutputHash,
        string Show,int Season,int Episode,int Subject,long Uid,string? Approved);

    SourceAnchor ResolveChangedSource(NativeReview row,bool resumed,CancellationToken ct,out HashSet<string> used){
        ct.ThrowIfCancellationRequested();
        static InvalidDataException Missing()=>new("没有找到本账号、同剧同季同集且可追溯到原片的完整回执。");
        static bool Valid(string? hash)=>hash is {Length:64}&&hash.All(char.IsAsciiHexDigit);
        used=new(StringComparer.OrdinalIgnoreCase);
        if(row.Uid<=0||row.Aid<=0||row.Collection<=0||row.Episode<=0||row.RestartAid<0||
           ExistingOrder.Episode(row.Title)!=row.Episode||
           (resumed?row.RestartAid==0||!row.CanEdit:row.Action is not (NativeReview.Stop or NativeReview.SexualHold)))
            throw Missing();
        var reviews=NativeReviews(row.Uid);
        var posts=NativePosts(row.Uid);
        if(!reviews.Contains(row)||posts.Where(x=>x.Aid==row.Aid||x.Bvid==row.Bvid).ToArray() is not [var post]||
           post.Aid!=row.Aid||post.Bvid!=row.Bvid||post.Collection!=row.Collection||
           post.Episode!=row.Episode||post.Title!=row.Title||!Valid(post.Sha256))throw Missing();
        var owners=Shows().ToArray();
        if(owners.Where(x=>x.Season==row.Collection.ToString()).ToArray() is not [var owner]||
           IsOfflineSample(owner)||IsShowRemoved(owner.Id)||MigrationExcluded(owner.Id)||
           !NativeSubjectsFor(row.Uid).TryGetValue(owner.Id,out var subject)||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)throw Missing();
        int season=LocalOrdinal(owner,entry);
        if(season<=0||resumed&&(!NativeAutoSlot.Preview(this,row.Uid).Contains((owner.Id,subject,owner.Season))||
           IsReviewBlocked(owner.Id,season,row.Episode)||!ReceptionRule(owner.Id,season).Includes(row.Episode)))throw Missing();
        var jobs=Intakes().Where(j=>j.Show==owner.Id&&j.Episode==row.Episode).ToArray();
        string source,original,output,outputHash;
        if(jobs.Length>0){
            if(jobs is not [{State:"ready",Bind:false,Error:""} job]||job.Season!=season)throw Missing();
            (source,original,_)=DeskClipIdentity(owner.Id,season,row.Episode,job.Id,false);
            (output,outputHash,_)=DeskClipIdentity(owner.Id,season,row.Episode,job.Id,true);
        }else{
            if(!MediaLibraryPaths.Enabled)throw Missing();
            var dirs=MediaLibraryPaths.Read();
            var raw=LocalEpisodeIndex.Read(dirs.Download,owners,ct).SingleOrDefault(x=>x.Show==owner.Id&&x.Episode==row.Episode)
                ??throw new InvalidDataException("请将正片保留在本集原下载路径，核对文件名、集号及同集重复文件。");
            source=raw.Path;
            output=MediaLibraryPaths.EpisodePath(dirs.Output,string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local,row.Episode);
            var proof=LocalEpisodeRender.BeforeSourceChange(source,output)??throw Missing();
            original=proof.SourceHash;outputHash=proof.OutputHash;
        }
        if(!Valid(original)||!Valid(outputHash)||NativeReviewMedia.SourceFile(source)!=source)throw Missing();
        used.Add(original);
        var history=PreviousForCleanup(row.Uid).ToDictionary(p=>p.Aid);
        var link=row.Replaces;
        string? approved=null;
        long priorRound=row.RestartAid;
        if(row.RestartAid==row.Aid){
            if(!resumed||row.Action!=NativeReview.ReplacedAction||row.Input?.File!=source||!Valid(row.Input.Digest)||
               row.BeforeRestart is not {BeforeRestart:null,Action:NativeReview.Stop or NativeReview.SexualHold} before||
               before.Aid!=row.Aid||before.Uid!=row.Uid||before.Bvid!=row.Bvid||before.Collection!=row.Collection||
               before.Episode!=row.Episode||before.Title!=row.Title||before.Reason!=row.Reason||before.Replaces!=row.Replaces)
                throw Missing();
            priorRound=before.RestartAid;
            approved=row.Input.Digest;
        }
        string prior=original;
        bool needRound=priorRound>0;
        string? roundDigest=null;
        while(post.Sha256!=outputHash||link!=null){
            ct.ThrowIfCancellationRequested();
            if(link==null&&PostedParts(post) is {Count:1} manual&&manual.Original==outputHash)break;
            if(link!=null&&(link.ShowId!=owner.Id||link.Subject!=subject||link.Season!=season||
               link.Collection!=row.Collection||link.Episode!=row.Episode))throw Missing();
            var candidates=reviews.Where(r=>r.Uid==row.Uid&&r.Title==row.Title&&r.Collection==row.Collection&&
                r.Episode==row.Episode&&r.Digest==post.Sha256&&history.ContainsKey(r.Aid)&&
                (link==null||r.Aid==link.OriginalAid&&r.Bvid==link.OriginalBvid)).ToArray();
            if(candidates is not [var previous]||!history.Remove(previous.Aid,out var old)||
               old.Bvid!=previous.Bvid||old.Title!=row.Title||old.Collection!=row.Collection||old.Episode!=row.Episode||
               previous.Input?.File!=source||!Valid(previous.Input.Digest))throw Missing();
            var hash=previous.Input.Digest!;
            used.Add(hash);
            if(needRound){
                if(link==null||previous.RestartAid!=priorRound||roundDigest!=null&&roundDigest!=hash)throw Missing();
                roundDigest=hash;
                if(previous.Aid==priorRound){
                    if(previous.Action!=NativeReview.ReplacedAction)throw Missing();
                    prior=hash;
                    if(resumed)approved??=hash;
                    needRound=false;
                }
            }
            post=old;
            link=previous.Replaces;
        }
        if(needRound||resumed&&approved==null||row.Aid==row.RestartAid&&approved!=null&&used.Contains(approved)&&
           (row.BeforeRestart?.Action==NativeReview.SexualHold||approved!=prior))throw Missing();
        return new(source,original,prior,output,outputHash,owner.Id,season,row.Episode,subject,row.Uid,approved);
    }

    internal async Task<(string File,string Digest,bool Changed)> ChangedEpisodeSourceAsync(NativeReview row,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        try{
            var evidence=ResolveChangedSource(row,false,ct,out var used);
            var encoder=ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
            using var pin=File.OpenRead(evidence.File);
            var hash=await CheckReplacementBytes(evidence,pin,encoder,ct).ConfigureAwait(false);
            bool changed=!string.Equals(hash,evidence.Prior,StringComparison.OrdinalIgnoreCase);
            if((changed||row.Action==NativeReview.SexualHold)&&used.Contains(hash))
                throw new InvalidDataException("该文件仍是本集已使用过的原片，请核对替换内容。");
            if(encoder!=ConfiguredEncoder()||ResolveChangedSource(row,false,ct,out var current)!=evidence||!current.SetEquals(used))
                throw new InvalidDataException("核对期间账号、原片或季集绑定变化，请重新核对。");
            return (evidence.File,hash,changed);
        }catch(Exception e)when(e is not InvalidDataException&&CreatorFreshProof.Rejected(e)){
            ct.ThrowIfCancellationRequested();
            throw new InvalidDataException("无法核对本集原片或本机回执。"+e.Message,e);
        }
    }

    ReviewMediaSource RestartMedia(NativeReview row,CancellationToken ct){
        var proof=ResolveChangedSource(row,true,ct,out _);
        return new(proof.File,proof.Approved!,proof.Output,proof.OutputHash,null,null){Restart=row};
    }
    async Task<bool> VerifyRestartAsync(NativeReview row,ReviewMediaSource media,string encoder,CancellationToken ct){
        var evidence=ResolveChangedSource(row,true,ct,out _);
        if(evidence.File!=media.Source||evidence.Approved!=media.SourceDigest||evidence.Output!=media.Output||
            evidence.OutputHash!=media.OutputDigest||encoder!=ConfiguredEncoder())return false;
        using var pin=File.OpenRead(evidence.File);
        return await CheckReplacementBytes(evidence,pin,encoder,ct).ConfigureAwait(false)==media.SourceDigest;
    }
    async Task<string> CheckReplacementBytes(SourceAnchor evidence,FileStream pin,string encoder,CancellationToken ct){
        if(!EnvironmentCheck.Pair(encoder)||!SingleLocalMedia(pin)||pin.Length<1048576)
            throw new InvalidDataException("请核对本机正片、文件链接和 FFmpeg 配置。");
        var media=await LocalProgrammeQuality.ProbeAsync(evidence.File,encoder,ct,refresh:true).ConfigureAwait(false);
        ProgrammeQuality.Require(media.Width,media.Height);
        if(!media.Audio||!double.IsFinite(media.Duration)||media.Duration<=0)
            throw new InvalidDataException("正片缺少可核实的音轨或时长。");
        var hash=await MirrorHash(pin,ct).ConfigureAwait(false);
        if(evidence.Approved!=null&&hash!=evidence.Approved)
            throw new InvalidDataException("原片在恢复确认后又有变化，请重新核对。");
        bool Other(string show,int season,int episode)=>(show,season,episode)!=(evidence.Show,evidence.Season,evidence.Episode);
        static InvalidDataException Conflict()=>new("该文件与其他剧集原片或既有成片相同，已阻止错集。");
        if(NativePosts(evidence.Uid).Concat(PreviousForCleanup(evidence.Uid)).Any(x=>x.Sha256==hash)||
           Intakes().Any(j=>j.Digest==hash&&Other(j.Show,j.Season,j.Episode)))throw Conflict();
        if(MigrationTable("watch_play")){
            using var query=Cmd("SELECT show,season,episode,receipt FROM watch_play WHERE instr(receipt,$0)>0",hash);
            using var rows=query.ExecuteReader();
            while(rows.Read()){
                ct.ThrowIfCancellationRequested();
                if(JsonSerializer.Deserialize<WatchReceipt>(rows.GetString(3),WatchJson) is {} saved&&saved.Digest==hash&&
                   (Other(rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2))||saved.Subject!=evidence.Subject))throw Conflict();
            }
        }
        if(MediaLibraryPaths.Enabled)
            foreach(var raw in LocalEpisodeIndex.Read(MediaLibraryPaths.Read().Download,Shows(),ct)){
                if(raw.Bytes!=pin.Length||raw.Path.Equals(evidence.File,StringComparison.OrdinalIgnoreCase))continue;
                using var other=File.OpenRead(raw.Path);
                if(await MirrorHash(other,ct).ConfigureAwait(false)==hash)throw Conflict();
            }
        if(!SingleLocalMedia(pin))throw Conflict();
        ct.ThrowIfCancellationRequested();
        return hash;
    }
}
