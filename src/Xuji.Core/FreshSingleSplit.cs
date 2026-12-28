using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// A stopped series never grants ordinary publishing. The deliberate exception
// is bound to one raw file, one owner, one season and the current stop epoch.
internal sealed record FreshSingleSplit(NativeSeriesHold Hold,int Season,LocalEpisodeFile Raw,
    string Digest,EpisodeSplit Recipe,Guid Token){
    internal string Collection=>Hold.Collection.ToString(CultureInfo.InvariantCulture);
    internal bool Matches(LocalQueueEntry entry)=>entry.Raw==Raw&&entry.Season==Season&&
        entry.Subject==Hold.Subject&&entry.Collection==Hold.Collection&&Raw.Show==Hold.Show&&
        entry.Traffic==null&&entry.HeldSplit==this;
}

public sealed partial class Store {
    (int Season,LocalEpisodeFile[] Files) FreshChoices(long uid,PostingHold series,CreatorDirectory data,CancellationToken ct){
        if(uid<=0||series.Series is not {} hold||series.Episode!=0||hold.Uid!=uid||!MediaLibraryPaths.Enabled)
            throw new InvalidDataException("请在整部停投记录中选择已有本地原片的未投稿集。");
        RequirePostingHold(uid,series,data);
        var folders=MediaLibraryPaths.Read();
        if(!Directory.Exists(folders.Download))return (0,[]);
        var scope=SeriesPartScope(hold,data,ct);
        var unavailable=NativeReviews(uid).Where(r=>r.Collection==hold.Collection).Select(r=>r.Episode).ToHashSet();
        unavailable.UnionWith(PreviousForCleanup(uid).Where(r=>r.Collection==hold.Collection).Select(r=>r.Episode));
        unavailable.UnionWith(Intakes().Where(j=>j.Show==hold.Show).Select(j=>j.Episode));
        var aliases=NativeAlias.For(this,series.Collection.ToString(CultureInfo.InvariantCulture),data);
        var source=LocalEpisodeIndex.Read(folders.Download,Shows(),ct);
        var result=new List<LocalEpisodeFile>();
        foreach(var raw in source.Where(f=>f.Show==hold.Show&&scope.Fresh.Contains(f.Episode)&&!unavailable.Contains(f.Episode))){
            ct.ThrowIfCancellationRequested();
            if(LocalProgrammeQuality.Issue(raw)!=null)continue;
            var candidate=new CreatorQueueItem(0,hold.Collection.ToString(CultureInfo.InvariantCulture),hold.Title,
                raw.Episode,CreatorTitles.FirstTitle(hold.Title,raw.Episode),raw.Path,"done","pending",false,false,false,false,null,true);
            if(CreatorDirectoryPlan.Evaluate(data,candidate,aliases:aliases).Action=="已匹配")result.Add(raw);
        }
        return (scope.Season,result.OrderBy(f=>f.Episode).ToArray());
    }
    internal int[] FreshSingleSplitEpisodes(long uid,PostingHold series,CreatorDirectory directory,CancellationToken ct)=>
        FreshChoices(uid,series,directory,ct).Files.Select(f=>f.Episode).ToArray();
    async Task<(int Season,LocalEpisodeFile Raw,string Digest)> VerifyFreshSingle(long uid,PostingHold series,int episode,
        CreatorDirectory directory,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var scope=FreshChoices(uid,series,directory,ct);
        if(episode<=0||scope.Files.SingleOrDefault(f=>f.Episode==episode) is not {} raw)
            throw new InvalidDataException("该集缺少唯一原片，已有历史或在途稿件，或本集已暂停，未开启分 P。");
        var encoder=ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
        using var pin=File.OpenRead(raw.Path);
        var evidence=new SourceAnchor(raw.Path,"","","","",series.ShowId,scope.Season,episode,series.Subject,uid,null);
        var digest=await CheckReplacementBytes(evidence,pin,encoder,ct).ConfigureAwait(false);
        var owner=Shows().Single(s=>s.Id==series.ShowId);
        var mark=LibraryCaption(raw,owner,scope.Season,series.Subject,digest);
        if(mark.Extra||mark.Language=="冲突"||CanWatch(mark)&&!CaptionAllowed(owner.Id,scope.Season,mark))
            throw new InvalidDataException("该原片不是正片、字幕冲突或不符合本季设置。");
        if(encoder!=ConfiguredEncoder())throw new InvalidOperationException("媒体工具已变化，请重新核对。");
        return (scope.Season,raw,digest);
    }
    internal async Task<string> FreshSingleSplitDigestAsync(long uid,PostingHold series,int episode,
        CreatorDirectory directory,CancellationToken ct)=>
        (await VerifyFreshSingle(uid,series,episode,directory,ct).ConfigureAwait(false)).Digest;
    internal async Task<string> ResumeFreshSingleSplitAsync(long uid,PostingHold series,int episode,CreatorDirectory directory,
        EpisodeSplit split,CancellationToken ct,Action? recheck=null,string? expectedDigest=null){
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(split);
        split.Validate();
        var control=Control();
        var (season,raw,digest)=await VerifyFreshSingle(uid,series,episode,directory,ct).ConfigureAwait(false);
        if(expectedDigest!=null&&expectedDigest!=digest)throw new InvalidDataException("所选原片指纹已变化，请重新核对。");
        var choice=new FreshSingleSplit(series.Series!,season,raw,digest,split,Guid.NewGuid());
        return Atomic(()=>{
            ct.ThrowIfCancellationRequested();
            recheck?.Invoke();
            var scope=FreshChoices(uid,series,directory,ct);
            if(control!=Control()||scope.Season!=season||!scope.Files.Contains(raw))
                throw new InvalidOperationException("复核期间原片、授权或投稿状态已变化，保留整部停投。");
            Exec("""
                CREATE TABLE IF NOT EXISTS native_held_episode_split(
                    uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,record TEXT NOT NULL,
                    claimed TEXT NOT NULL,PRIMARY KEY(uid,season,ep))
                """);
            Exec("""
                INSERT INTO native_held_episode_split VALUES($0,$1,$2,$3,'')
                ON CONFLICT(uid,season,ep) DO UPDATE SET record=excluded.record,claimed=''
                """,uid,series.Collection,episode,JsonSerializer.Serialize(choice));
            if(!FreshSplitRows(uid).Contains(choice))throw new InvalidDataException("本集当前无法授权，已保留整部停投。");
            var message=$"{series.Title} · 仅第 {episode} 集分 P，每段 {split.TargetSeconds} 秒，浮动 ±{split.JitterSeconds} 秒，整部和其他集保持停投。";
            Event("NATIVE_FRESH_SPLIT",message);
            return message+"重新启动全流程后生效。";
        });
    }
    internal FreshSingleSplit[] FreshSplitRows(long uid,bool maintenance=false){
        if(uid<=0||!MigrationTable("native_held_episode_split"))return [];
        var holds=NativeSeriesHolds(uid);
        if(holds.Length==0)return [];
        var choices=new List<(FreshSingleSplit Choice,string Claimed)>();
        using(var command=Cmd("SELECT season,ep,record,claimed FROM native_held_episode_split WHERE uid=$0",uid))
        using(var rows=command.ExecuteReader())
            while(rows.Read()){
                var row=JsonSerializer.Deserialize<FreshSingleSplit>(rows.GetString(2));
                if(row is {Hold:{} hold,Raw:{} raw,Recipe:not null}&&row.Token!=Guid.Empty&&row.Season>0&&
                   hold.Uid==uid&&holds.Contains(hold)&&hold.Collection==rows.GetInt64(0)&&raw.Episode==rows.GetInt32(1)&&
                   raw.Show==hold.Show&&ValidRevisionDigest(row.Digest))choices.Add((row,rows.GetString(3)));
            }
        if(choices.Count==0)return [];
        var paused=Pauses().Where(p=>p.Paused).ToArray();
        if(paused.Any(p=>p.Scope=="preparation"||!maintenance&&p.Scope=="upload"))return [];
        var shows=Shows().ToLookup(s=>s.Season);
        var subjects=NativeSubjectsFor(uid);
        var removed=ManualUploadQueue(uid).Where(m=>m.Removed).Select(m=>(m.Collection,m.Episode)).ToHashSet();
        var posts=NativePosts(uid).ToLookup(p=>(p.Collection,p.Episode));
        var results=new List<FreshSingleSplit>();
        foreach(var (choice,claimed) in choices){
            var hold=choice.Hold;
            int ep=choice.Raw.Episode;
            if(shows[choice.Collection].ToArray() is not [{Tracking:true,Download:true,Upload:false} show]||
               show.Id!=hold.Show||show.Site!=hold.Title||subjects.GetValueOrDefault(show.Id)!=hold.Subject||
               paused.Any(p=>p.Scope=="show"&&p.Key==show.Id)||IsShowRemoved(show.Id)||MigrationExcluded(show.Id)||
               removed.Contains((choice.Collection,ep))||IsReviewBlocked(show.Id,choice.Season,ep)||
               !ReceptionRule(show.Id,choice.Season).Includes(ep))continue;
            var matching=posts[(hold.Collection,ep)].ToArray();
            if(claimed==""){
                if(matching.Length!=0)continue;
            }else if(matching is not [var post]||post.Sha256!=claimed||
                UnsubmittedEpisodes(post,choice.Digest) is not [var head]||head!=ep||
                post.Aid>0&&NativeReviews(uid).Any(r=>r.Aid==post.Aid&&
                    (r.Action is NativeReview.Stop or NativeReview.SexualHold||NativeReview.SubmissionForbidden(r.Reason))))continue;
            results.Add(choice);
        }
        return results.ToArray();
    }
    internal bool FreshSingleSplitAuthorized(long uid,string show,int subject,string collection,int episode)=>
        FreshSplitRows(uid).Any(c=>c.Hold.Show==show&&c.Hold.Subject==subject&&c.Collection==collection&&c.Raw.Episode==episode);
    internal bool FreshSplitMembership(NativePost post,NativeAutoSlot grant)=>post.Aid>0&&NativePosts(post.Uid).Any(p=>
        p.Aid==post.Aid&&p.Bvid==post.Bvid&&p.Title==post.Title&&p.Collection==post.Collection&&p.Episode==post.Episode&&
        p.Sha256==post.Sha256)&&FreshSplitRows(post.Uid,true).Any(c=>c.Hold.Collection==post.Collection&&
            c.Raw.Episode==post.Episode&&grant.TracksFresh(c));
}
