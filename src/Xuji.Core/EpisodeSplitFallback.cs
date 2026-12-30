namespace Xuji.Core;

public sealed partial class Store {
    // A generic status is enough to ask the owner for details, not enough
    // to authorize a new route. The explanation must actually permit revision.
    internal static bool CorrectableEpisodeReturn(string reason){
        if(!SafeSeriesReturn(reason,false)||reason.Split(" · ",2,StringSplitOptions.TrimEntries) is not [_,var detail]||
           detail.Length==0)return false;
        return SafeCorrectionDetail(detail);
    }
    internal static bool SafeCorrectionDetail(string detail){
        if(new[]{"色情","裸露","露点","涉黄","低俗","淫秽","性暗示","版权","版權","侵权","著作","权利","權利",
            "投诉","申诉","授权","授權","许可","资格","禁止","不允许","不支持","不可","不能","无法","不得","勿",
            "不予","免于","无需","无需修改","不建议","不接受","拒绝","限制","锁定","删除","撤销","移除","验证","登录",
            "登陆","网络","异常","超时","待核","待审","复核","审核中","风控","频率","上限","额度","HTTP","406","500"}
            .Any(word=>detail.Contains(word,StringComparison.OrdinalIgnoreCase)))return false;
        return new[]{"请修改","请调整","请编辑","请修正","请更正","请更换","可修改","可以修改","修改后重新",
            "修改后再","修改后提交","调整后重新","调整后再","更正后重新","重新编辑后","编辑后重新"}.Any(detail.Contains);
    }
    NativeReview WithEpisodeSplitFallback(NativePost post,NativeReview? prior,NativeReview row,CreatorDirectory data,DateTimeOffset checkedAt){
        if(row.SeriesRound!=null||row.SeriesChoice||row.Split!=null)return row;
        if(row is not {Action:NativeReview.Stop,Attempt:2,HadPublicReceipt:false,PendingEdit:null,Edit:null,
                BeforeRestart:null,SingleSplit:null,RemovedSource:null,WebOrigin:null,RestartAid:0}||
           !CorrectableEpisodeReturn(row.Reason))return row.AutoSplit==null?row:row with{AutoSplit=null};
        if(prior?.Action==NativeReview.Stop)
            return row.AutoSplit==null||prior.Reason==row.Reason?row:row with{AutoSplit=null};
        if(prior is not {Attempt:2,HadPublicReceipt:false,PendingEdit:null,Edit:null,Split:null,SeriesRound:null,
            SeriesChoice:false,SingleSplit:null,BeforeRestart:null,AutoSplit:null}||
           !FinalReceipt(post,row)||!ReceiptIdentityMatches(post,prior)||post.Updated>=checkedAt||
           NativeTrafficEdit.RestrictedReason(prior.Reason)||NativeReview.SexualReason(prior.Reason)||
           data.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is not {State:-2} video||
           video.Title!=row.Title||video.Bvid!=row.Bvid||video.Reason!=row.Reason||
           PartMembershipManifest(post)!=null||HasSeriesReservation(post)||
           Shows().Where(x=>x.Season==row.Collection.ToString()).ToArray() is not [var owner]||
           NativeSubjectsFor(row.Uid).GetValueOrDefault(owner.Id) is not (>0 and var subject)||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry||LocalOrdinal(owner,entry) is not (>0 and var season)||
           row.Replaces is {} link&&(link.ShowId!=owner.Id||link.Subject!=subject||link.Season!=season)||
           !EpisodeOwnerAllows(row.Uid,owner,subject,season,row.Collection,row.Episode,data)||
           ProtectedForCleanup(row.Uid).Contains(row.Aid)||ManualSeasonExclusions(row.Uid).Contains((row.Collection,row.Aid))||
           Pauses().Any(p=>p.Paused&&p.Scope=="show"&&p.Key==owner.Id))return row;
        var records=NativeReviews(row.Uid);
        var previous=PreviousForCleanup(row.Uid);
        if(!StopReceiptsConfirmed(row,post,records,previous)||TracePublicHistory(row,post,records,previous)!=false||
           !ConsistentFinalDirectory(row,post,records,data))return row;
        var choice=new EpisodePostingChoice(owner.Id,subject,season,row.Collection,row.Episode,Guid.NewGuid(),
            EpisodeSplit.DefaultSeries,true){Uid=row.Uid,OriginalAid=post.Aid,OriginalDigest=post.Sha256};
        Event("NATIVE_EPISODE_FALLBACK",$"{row.Collection} E{row.Episode} · 普通修订已用尽，核验本集分 P 原片与编辑权限");
        return row with{AutoSplit=choice};
    }
    internal static bool FallbackReceipt(NativeReview row,NativePost post,EpisodePostingChoice choice)=>
        row.PendingEpisodeSplit&&row.AutoSplit==choice&&FinalReceipt(post,row)&&post.Sha256==choice.OriginalDigest;
    bool AutomaticRoundCurrent(NativeReview row,EpisodePostingChoice choice){
        if(!choice.Automatic||choice.OriginalAid<=0||!ValidRevisionDigest(choice.OriginalDigest)||
           !choice.Matches(row.Uid,choice.Show,choice.Subject,choice.Season,row.Collection,row.Episode)||
           choice.Recipe!=EpisodeSplit.DefaultSeries||!SeriesReceiptOwner(row,choice.Show,choice.Subject,choice.Season)||
           !TryCurrentEpisodeSetting(row.Uid,row.Collection,row.Episode,out var explicitMode)||
           FinalSeriesBlocked(row.Uid,choice.Show,choice.Subject,choice.Collection))return false;
        if(row.SeriesRound is {} round)return (explicitMode==null||explicitMode.Show==choice.Show&&
            explicitMode.Subject==choice.Subject&&explicitMode.Recipe==choice.Recipe)&&
            round.AutoSplit==choice&&round.Token==choice.Token&&
            round.Show==choice.Show&&round.Subject==choice.Subject&&round.Season==choice.Season&&round.Base==choice.Recipe;
        return explicitMode==null&&row.SeriesChoice&&row.SeriesToken==choice.Token&&row.Aid==choice.OriginalAid&&
            row.BeforeRestart is {Action:NativeReview.Stop,Attempt:2,HadPublicReceipt:false} before&&
            before.AutoSplit==choice&&before.Reason==row.Reason&&CorrectableEpisodeReturn(row.Reason);
    }

    // The ordinary receipt still owns the slot until the first P set has
    // actually been accepted. Switching the whole show invalidates only the
    // unsent proposal, never an edit awaiting acknowledgement or a new AID.
    void ReplanEpisodeFallbacks(long uid,long collection,string show,int subject){
        var records=NativeReviews(uid).Where(r=>r.Collection==collection&&r is
            {Action:NativeReview.ReplacedAction,Attempt:-1,SeriesChoice:true,SeriesRound:null,
             AutoSplit:{Automatic:true},PendingEdit:null,Edit:null,SingleSplit:null,ManualSource:null,
             BeforeRestart:{Action:NativeReview.Stop}}).ToArray();
        if(records.Length==0)return;
        var posts=NativePosts(uid).Where(p=>p.Collection==collection&&p.Aid>0).ToDictionary(p=>p.Aid);
        foreach(var row in records){
            var choice=row.AutoSplit!;
            var prior=row.BeforeRestart!;
            if(choice.Show==show&&choice.Subject==subject&&row.SeriesToken==choice.Token&&
               row.RestartAid==row.Aid&&row.Reason==prior.Reason&&posts.TryGetValue(row.Aid,out var post)&&
               ReceiptIdentityMatches(post,row)&&FallbackReceipt(prior,post,choice))WriteReview(prior);
        }
    }
}
