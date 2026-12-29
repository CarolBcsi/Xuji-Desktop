using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

// Explicit settings live in a per-account table. A fallback decision is
// bound only to a returned receipt and is never a preference for a new source.
internal sealed record EpisodePostingChoice(string Show,int Subject,int Season,long Collection,int Episode,
    Guid Token,EpisodeSplit Recipe,bool Automatic=false){
    public long Uid {get;init;}
    public long OriginalAid {get;init;}
    public string OriginalDigest {get;init;}="";
    internal SeriesSplitSetting Setting=>new(Show,Subject,Collection,Recipe){Token=Token};
    internal bool Matches(long uid,string show,int subject,int season,long collection,int episode)=>
        Uid==uid&&Show==show&&Subject==subject&&Season==season&&Collection==collection&&Episode==episode&&
        uid>0&&subject>0&&season>0&&collection>0&&episode is >0 and <=99999&&Token!=Guid.Empty;
}

public sealed partial class Store {
    internal EpisodePostingChoice[] EpisodePostingModes(long uid)=>ReadEpisodeModes(uid,0,0);
    EpisodePostingChoice[] ReadEpisodeModes(long uid,long collection,int episode){
        if(uid<=0||!MigrationTable("native_episode_posting_mode"))return [];
        using var query=Cmd("""
            SELECT show_id,subject,ordinal,season,ep,token,recipe FROM native_episode_posting_mode
            WHERE uid=$0 AND enabled=1 AND ($1=0 OR season=$1) AND ($2=0 OR ep=$2) ORDER BY season,ep
            """,uid,collection,episode);
        using var rows=query.ExecuteReader();
        var result=new List<EpisodePostingChoice>();
        while(rows.Read()){
            var recipe=JsonSerializer.Deserialize<EpisodeSplit>(rows.GetString(6));
            if(recipe==null||!Guid.TryParseExact(rows.GetString(5),"N",out var token)||token==Guid.Empty||
               rows.GetString(0).Length==0||rows.GetInt32(1)<=0||rows.GetInt32(2)<=0||
               rows.GetInt64(3)<=0||rows.GetInt32(4) is <=0 or >99999)
                throw new InvalidDataException("单集分 P 方案不完整，请核对原选择。");
            recipe.Validate();
            result.Add(new(rows.GetString(0),rows.GetInt32(1),rows.GetInt32(2),rows.GetInt64(3),rows.GetInt32(4),token,recipe){Uid=uid});
        }
        return result.ToArray();
    }
    internal EpisodePostingChoice? EpisodePostingMode(long uid,string show,int subject,int season,long collection,int episode){
        if(uid<=0||collection<=0||episode<=0)return null;
        var saved=ReadEpisodeModes(uid,collection,episode).SingleOrDefault();
        if(saved!=null&&!saved.Matches(uid,show,subject,season,collection,episode))
            throw new InvalidDataException("单集分 P 与当前番剧、季号或合集绑定不一致，暂缓该集。");
        return saved;
    }
    internal SeriesSplitSetting? EffectiveEpisodeSplit(long uid,string show,int subject,int season,long collection,int episode){
        var series=ActiveSeriesSplit(uid,show,subject,collection);
        return EpisodePostingMode(uid,show,subject,season,collection,episode)?.Setting??series;
    }
    // Do not infer the current ordinal from a title or from a submitted CID.
    SeriesSplitSetting? CurrentEpisodeSetting(long uid,long collection,int episode)=>
        TryCurrentEpisodeSetting(uid,collection,episode,out var setting)?setting:null;
    bool TryCurrentEpisodeSetting(long uid,long collection,int episode,out SeriesSplitSetting? setting){
        setting=null;
        if(uid<=0||collection<=0||episode<=0)return false;
        var series=ReadSeriesSplitSettings(uid,true,collection).SingleOrDefault();
        var single=ReadEpisodeModes(uid,collection,episode).SingleOrDefault();
        if(single==null){setting=series;return true;}
        if(series!=null&&(series.Show!=single.Show||series.Subject!=single.Subject)||
           Shows().Where(s=>s.Season==collection.ToString(CultureInfo.InvariantCulture)).ToArray() is not [var show]||
           show.Id!=single.Show||NativeSubjectsFor(uid).GetValueOrDefault(show.Id)!=single.Subject||
           BangumiEntries().SingleOrDefault(b=>b.Id==single.Subject) is not {} entry||LocalOrdinal(show,entry)!=single.Season)
            return false;
        setting=single.Setting;
        return true;
    }
    bool EpisodeOwnerAllows(long uid,ShowRow owner,int subject,int season,long collection,int ep,CreatorDirectory directory){
        if(uid<=0||subject<=0||season<=0||ep is <=0 or >99999||collection<=0||
           owner is not {Tracking:true,Download:true,Upload:true}||IsOfflineSample(owner)||
           owner.Season!=collection.ToString(CultureInfo.InvariantCulture)||BangumiFor(owner.Id)!=subject||
           NativeSubjectsFor(uid).GetValueOrDefault(owner.Id)!=subject||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||LocalOrdinal(owner,entry)!=season||
           FinalSeriesBlocked(uid,owner.Id,subject,collection)||SeriesUploadHeld(owner.Id)||HasSeriesStop(uid,collection)||
           IsShowRemoved(owner.Id)||MigrationExcluded(owner.Id)||IsReviewBlocked(owner.Id,season,ep)||
           !ReceptionRule(owner.Id,season).Includes(ep)||!NativeRepairPlan.Complete(directory)||
           ManualUploadQueue(uid).Any(x=>x.Removed&&x.Collection==owner.Season&&x.Episode==ep)||
           PendingHistoricalEdits(uid).Select(x=>x.Target).Concat(PendingHistoricalReposts(uid).Select(x=>x.Target))
               .Any(x=>x.Collection==collection&&x.Episode==ep)||
           HistoricalProhibitions(uid).Any(x=>x.Collection==collection&&x.Episode==ep&&x.Proof.Prohibited)||
           PartCoverage(uid).Contains((collection,ep)))return false;
        if(directory.Seasons.SingleOrDefault(s=>s.Id==collection) is not {State:0} group)return false;
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,directory));
        return names.Usable&&names.Exact(group.Title)&&directory.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))==1;
    }
    internal string SetEpisodePostingMode(long uid,string show,int subject,int season,long collection,int episode,
        CreatorDirectory directory,EpisodePostingChoice? expected,EpisodeSplit? recipe,Action? recheck=null)=>Atomic(()=>{
        recheck?.Invoke();
        recipe?.Validate();
        if(Shows().Where(s=>s.Season==collection.ToString(CultureInfo.InvariantCulture)).ToArray() is not [var owner]||
           owner.Id!=show||!EpisodeOwnerAllows(uid,owner,subject,season,collection,episode,directory)||
           EpisodePostingMode(uid,show,subject,season,collection,episode)!=expected)
            throw new InvalidOperationException("账号、单集模式、名单开关或目录已变化，请刷新后重新选择。");
        if(recipe!=null&&EffectiveEpisodeTotal(show,subject,season) is int limit&&episode>limit)
            throw new InvalidOperationException("本集超过当前核对的总集数，请先更新追番进度。");
        var whole=ActiveSeriesSplit(uid,show,subject,collection);
        var post=NativePosts(uid).SingleOrDefault(p=>p.Collection==collection&&p.Episode==episode);
        NativeReview? prior=null;
        bool futureOnly=false;
        if(post!=null){
            var records=NativeReviews(uid);
            if(post.Aid<=0||post.Updated>=directory.Captured||ProtectedForCleanup(uid).Contains(post.Aid)||
               ManualSeasonExclusions(uid).Contains((collection,post.Aid))||
               records.SingleOrDefault(r=>r.Aid==post.Aid) is not {PendingEdit:null,Edit:null,SingleSplit:null} current||
               !ReceiptIdentityMatches(post,current)||current.RemovedOriginal||
               current.ManualSource!=null||current.RemovedSource!=null||current.WebOrigin!=null||
               current.ReviewedRestart||
               directory.Videos.SingleOrDefault(v=>v.Aid==post.Aid) is not {} video||
               video.Title!=post.Title||video.Bvid!=post.Bvid||video.State is not (0 or -2)||
               current.Action==NativeReview.SexualHold||NativeReview.SubmissionForbidden(current.Reason)||
               NativeReview.SubmissionForbidden(video.Reason)||NativeReview.TrafficAffected(video.State,video.Reason)||
               NativeTrafficEdit.RestrictedReason(video.Reason)||current.Restricted||
               directory.Seasons.Any(s=>s.Id!=collection&&s.Members.Contains(post.Aid)))
                throw new InvalidOperationException("本集正在传输、待核或受保护，不能更改投稿模式。");
            // A confirmed public archive keeps its receipt and CID history.
            // Only its future preference can be withdrawn.
            futureOnly=recipe==null&&expected!=null&&current is {Action:NativeReview.Public,Passed:true}&&video.State==0;
            if(!futureOnly){
                if(video.State!=-2||video.Reason!=current.Reason||
                   !SafeSeriesReturn(video.Reason,current.HadPublicReceipt)||current.Observe(-2,video.Reason)!=current)
                    throw new InvalidOperationException("本集未核实可修订的退回，不更改现有授权。");
                // Unsent proposals can restore the original receipt. Never
                // relabel already accepted CIDs as an ordinary draft.
                prior=current is {Action:NativeReview.ReplacedAction,SeriesChoice:true,Attempt:-1,BeforeRestart:{} original,
                    SeriesRound:null}&&current.RestartAid==post.Aid?original:current;
                if(!ReceiptIdentityMatches(post,prior)||prior.Reason!=video.Reason||PartMembershipManifest(post)!=null||
                   HasSeriesReservation(post)||
                   prior.SeriesRound!=null||prior.Split!=null||prior.BeforeRestart!=null||
                   prior.Action is not (NativeReview.First or NativeReview.Second or NativeReview.Repair or NativeReview.Stop)||
                   prior.Action==NativeReview.Stop&&prior.AutoSplit==null||
                   !ConsistentFinalDirectory(prior,post,records,directory))
                    throw new InvalidOperationException("本集已有单独停投、分 P 回执或不完整的历史，请到审核与修订核对。");
            }
        }else{
            var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,directory));
            if(directory.Videos.Any(v=>ExistingOrder.Episode(v.Title)==episode&&names.Exact(ExistingOrder.Stem(v.Title)))||
               NativeReviews(uid).Any(r=>r.Collection==collection&&r.Episode==episode)||
               PreviousForCleanup(uid).Any(p=>p.Collection==collection&&p.Episode==episode))
                throw new InvalidOperationException("本集有其他投稿或历史回执，未更改模式。");
        }
        if(expected?.Recipe==recipe)return "本集投稿模式未变化。";
        recheck?.Invoke();
        Exec("""
            CREATE TABLE IF NOT EXISTS native_episode_posting_mode(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,show_id TEXT NOT NULL,
                subject INTEGER NOT NULL,ordinal INTEGER NOT NULL,token TEXT NOT NULL,recipe TEXT NOT NULL,
                enabled INTEGER NOT NULL,PRIMARY KEY(uid,season,ep))
            """);
        if(recipe==null)
            Exec("DELETE FROM native_episode_posting_mode WHERE uid=$0 AND season=$1 AND ep=$2",uid,collection,episode);
        else Exec("INSERT OR REPLACE INTO native_episode_posting_mode VALUES($0,$1,$2,$3,$4,$5,$6,$7,1)",
            uid,collection,episode,show,subject,season,Guid.NewGuid().ToString("N"),JsonSerializer.Serialize(recipe));
        // Legacy one-off backlog entries must not silently become active
        // again when a later explicit episode choice is withdrawn.
        if(MigrationTable("native_series_split"))
            Exec("DELETE FROM native_series_split WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3 AND ep=$4",
                uid,collection,show,subject,episode);
        if(prior!=null&&NativeReviews(uid).Single(r=>r.Aid==prior.Aid)!=prior)WriteReview(prior);
        string message=recipe!=null?"已指定本集分 P，其他集不变。":
            whole==null?"已撤销本集分 P，恢复普通投稿规则。":"已撤销单集方案，继续沿用整部分 P。";
        if(futureOnly)message+="已公开稿件不变。";
        Event("NATIVE_EPISODE_MODE",$"{collection} E{episode} · "+message);
        return message;
    });
}
