using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

// This records the last *accepted* recipe and CID sequence. An outstanding
// revision uses Split for its proposed recipe. Planning, rendering and failed
// transfers cannot advance the recorded level.
internal sealed record NativeSeriesRound(Guid Token,string Show,int Subject,int Season,string Source,
    string SourceHash,EpisodeSplit Base,int Level,string Digest,string Cids){
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool SelectedForEpisode{get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal EpisodePostingChoice? AutoSplit{get;init;}
    internal static int Start(EpisodeSplit recipe)=>recipe.NoTail?0:1+(int)recipe.Tail;
    // Keep the saved policy (including per-part overrides) for identity
    // checks. A new plain cycle changes only the recipe for this episode.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool PlainCycle {get;init;}
    internal NativeSeriesRound WithoutEndings()=>Base.NoTail&&Base.PartTails==null?this:this with{PlainCycle=true};
    internal int FirstLevel=>PlainCycle?0:Start(Base);
    internal int NextLevel(bool passed)=>Level<3?Level+1:passed?FirstLevel:-1;
    internal EpisodeSplit? Recipe(int level){
        var start=PlainCycle?Base with{NoTail=true,TailFile=null,PartTails=null,Tail=AutoTailKind.Quick}:Base;
        return level==FirstLevel?start:level is >=1 and <=3&&level>FirstLevel&&start.TailFile==null?
            start with{NoTail=false,Tail=(AutoTailKind)(level-1)}:null;
    }
    internal static string LevelName(int level)=>level switch{
        0=>"不加片尾",1=>"短片尾",2=>"加长片尾",3=>"最长片尾",_=>"待核对"};
}

public sealed partial class Store {
    EpisodePart[]? SeriesManifest(NativePost post){
        if(post.Aid<=0||PartMembershipManifest(post) is not {Length:>0} json)return null;
        try{
            if(JsonSerializer.Deserialize<EpisodePart[]>(json) is not [var head,_,..] parts||head==null||
               head.Sha256!=post.Sha256||parts.Length>10000||
               parts.Where((p,i)=>p==null||p.Number!=i+1||!ValidRevisionDigest(p.Sha256)||
                   p.UploadedCid is <=0 or >9007199254740991).Any()||
               parts.Select(p=>p.UploadedCid).Distinct().Count()!=parts.Length)return null;
            return parts;
        }catch(JsonException){return null;}
    }
    static string SeriesCids(EpisodePart[] parts)=>JsonSerializer.Serialize(parts.Select(p=>p.UploadedCid));
    bool SeriesHistoryStep(NativeSeriesRound accepted,NativePost post,NativeReview prior,NativePost old){
        if(accepted.Base==null||accepted.Token==Guid.Empty||accepted.Digest!=post.Sha256||
           prior.Action!=NativeReview.ReplacedAction||prior.Attempt!=-1||prior.Digest!=post.Sha256||
           prior.Input?.Digest!=accepted.SourceHash||prior.Input?.File!=accepted.Source||
           prior.Split==null||prior.Split!=accepted.Recipe(accepted.Level))return false;
        if(prior.SeriesRound is {} earlier){
            var target=prior.ManualSource is {} manual&&manual.Matches(prior)?
                manual.Accepted(earlier,accepted.Digest,accepted.Cids):
                prior.ProposedRound! with{Level=accepted.Level,Digest=accepted.Digest,Cids=accepted.Cids};
            if(earlier.Base==null||earlier.Digest!=old.Sha256||prior.NextAttempt!=accepted.Level||target!=accepted)return false;
        }else if(!prior.SeriesChoice||prior.BeforeRestart==null||prior.SeriesToken!=accepted.Token||
            prior.AutoSplit!=accepted.AutoSplit||prior.AutoSplit is {} choice&&!FallbackReceipt(prior.BeforeRestart,old,choice)||
            accepted.Level!=NativeSeriesRound.Start(accepted.Base))return false;
        if(prior.Aid!=post.Aid)return true; // Explicit Replaces is checked by the caller.
        try{
            if(accepted.Cids==null||JsonSerializer.Deserialize<long[]>(accepted.Cids) is not [var first,_,..])return false;
            using var query=Cmd("""
                SELECT record FROM native_edit_history WHERE uid=$0 AND aid=$1 AND cid=$2 AND prior=$3
                """,post.Uid,post.Aid,first,old.Sha256);
            return query.ExecuteScalar() is string json&&
                JsonSerializer.Deserialize<NativeReview>(json) is {PendingEdit:{} receipt} edit&&
                (edit with{PendingEdit=null})==prior&&receipt.PartCids==accepted.Cids&&
                receipt.BeforePartCids==(prior.SeriesRound?.Cids??ReviewedBeforePartCids(prior))&&receipt.TargetCids()!=null;
        }catch(JsonException){return false;}
    }
    internal EpisodePart[]? PriorSeriesParts(NativePost post,NativeReview row){
        if(row.SeriesRound is not {} round||!ReceiptIdentityMatches(post,row)||round.Digest!=post.Sha256||
           SeriesManifest(post) is not {} parts||round.Cids!=SeriesCids(parts))return null;
        return parts;
    }

    // Version 0.56.31 has a claim, the original render digest and the full
    // manifest, but no round record yet. Require all three and the exact
    // render-to-source binding. An old manual or one-off split has no claim.
    NativeSeriesRound? AcceptedSeriesRound(NativePost post,NativeReview? sent){
        if(sent?.SingleSplit!=null||sent?.WebOrigin!=null||sent?.RemovedSource!=null||
           sent!=null&&sent.SeriesRound==null&&!sent.SeriesChoice)return null;
        try{
            if(sent==null&&SeriesPartPurpose(post)==null)return null;
            if(SeriesManifest(post) is not {} parts)return null;
            var ids=SeriesCids(parts);
            if(sent?.SeriesRound is {} prior){
                if(sent.ManualSource is {} manual){
                    if(!manual.Matches(sent)||sent.Digest!=post.Sha256||sent.Uid!=post.Uid||
                       sent.Collection!=post.Collection||sent.Episode!=post.Episode||
                       sent.PartList!=JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=0})))return null;
                    return manual.Accepted(prior,post.Sha256,ids);
                }
                var proposal=sent.ProposedRound!;
                if(sent.Digest!=post.Sha256||sent.NextAttempt is <0 or >3||sent.Split==null||
                   proposal.Recipe(sent.NextAttempt)!=sent.Split||sent.Input?.Digest!=prior.SourceHash||
                   sent.Input.File!=prior.Source||sent.PartList!=JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=0})))return null;
                return proposal with{Level=sent.NextAttempt,Digest=post.Sha256,Cids=ids};
            }
            var automatic=sent?.AutoSplit;
            if(automatic!=null&&!AutomaticRoundCurrent(sent!,automatic))return null;
            if((automatic?.Setting??CurrentEpisodeSetting(post.Uid,post.Collection,post.Episode)) is not {} policy||
               Shows().Where(s=>s.Season==post.Collection.ToString()).ToArray() is not [var owner]||
               owner.Id!=policy.Show||NativeSubjectsFor(post.Uid).GetValueOrDefault(owner.Id)!=policy.Subject||
               BangumiEntries().SingleOrDefault(x=>x.Id==policy.Subject) is not {} entry)return null;
            int season=LocalOrdinal(owner,entry);
            if(season<=0)return null;
            var recipe=policy.Recipe;
            recipe.Validate();
            string source,hash;
            if(sent!=null){
                if(sent is not {SeriesChoice:true,BeforeRestart:not null,Input:{Digest:{} expected} input}||
                   sent.SeriesToken!=null&&sent.SeriesToken!=policy.Token||
                   sent.Split!=recipe||sent.Digest!=post.Sha256||sent.RestartAid!=sent.Aid||
                   sent.Collection!=post.Collection||sent.Episode!=post.Episode||sent.Uid!=post.Uid)return null;
                source=input.File;hash=expected;
            }else{
                var origin=PostedParts(post).Original;
                using(var query=Cmd("""
                    SELECT origin FROM native_series_part_claim
                    WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND token=$4
                    """,post.Uid,post.Collection,post.Episode,post.Sha256,policy.Token.ToString("N")))
                    if(!ValidRevisionDigest(origin)||query.ExecuteScalar() as string!=origin)return null;
                var jobs=Intakes().Where(j=>j.Show==owner.Id&&j.Episode==post.Episode).ToArray();
                if(jobs.Length>0){
                    if(jobs is not [{State:"ready",Bind:false,Error:""} job]||job.Season!=season||
                       DeskClipIdentity(owner.Id,season,post.Episode,job.Id,true).Hash!=origin)return null;
                    (source,hash,_)=DeskClipIdentity(owner.Id,season,post.Episode,job.Id,false);
                }else{
                    if(!MediaLibraryPaths.Enabled)return null;
                    var dirs=MediaLibraryPaths.Read();
                    var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
                    source=MediaLibraryPaths.EpisodePath(dirs.Download,name,post.Episode);
                    var output=MediaLibraryPaths.EpisodePath(dirs.Output,name,post.Episode);
                    if(LocalEpisodeRender.Read(source,output) is not {} evidence||evidence.OutputHash!=origin)return null;
                    hash=evidence.SourceHash;
                }
            }
            if(!ValidRevisionDigest(hash)||!Path.IsPathFullyQualified(source))return null;
            return new(policy.Token,owner.Id,policy.Subject,season,source,hash,recipe,NativeSeriesRound.Start(recipe),
                post.Sha256,ids){AutoSplit=automatic};
        }catch(Exception e)when(CreatorFreshProof.Rejected(e)){
            // Never make a successful POST unrecordable because a local
            // source or the optional automatic revision policy has changed.
            return null;
        }
    }

    // Historical ownership survives a change of recipe. It does not survive
    // moving a collection to a different show, subject or local season.
    bool SeriesReceiptOwner(NativeReview row,string show,int subject,int season){
        if(subject<=0||season<=0||Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray() is not [var owner]||
           owner.Id!=show||NativeSubjectsFor(row.Uid).GetValueOrDefault(show)!=subject||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)return false;
        return LocalOrdinal(owner,entry)==season;
    }
    bool SeriesPolicyMatches(NativeReview row,NativeSeriesRound round){
        if(round.AutoSplit is {} automatic&&!AutomaticRoundCurrent(row,automatic))return false;
        if(round.Token==Guid.Empty||round.Level is <0 or >3||round.Subject<=0||round.Season<=0||
           !ValidRevisionDigest(round.SourceHash)||string.IsNullOrWhiteSpace(round.Source)||
           !Path.IsPathFullyQualified(round.Source)||round.Base==null||round.Level<round.FirstLevel||
           (round.AutoSplit?.Setting??CurrentEpisodeSetting(row.Uid,row.Collection,row.Episode)) is not {} policy||
           policy.Token!=round.Token||policy.Show!=round.Show||policy.Subject!=round.Subject||!round.SelectedForEpisode&&policy.Recipe!=round.Base||
           Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray() is not
               [{Tracking:true,Download:true,Upload:true} owner]||owner.Id!=round.Show||
           IsOfflineSample(owner)||MigrationExcluded(owner.Id)||IsShowRemoved(owner.Id)||
           NativeSubjectsFor(row.Uid).GetValueOrDefault(owner.Id)!=round.Subject||
           BangumiEntries().SingleOrDefault(x=>x.Id==round.Subject) is not {} entry||LocalOrdinal(owner,entry)!=round.Season||
           HasSeriesStop(row.Uid,row.Collection)||IsReviewBlocked(owner.Id,round.Season,row.Episode)||
           !ReceptionRule(owner.Id,round.Season).Includes(row.Episode))return false;
        return true;
    }
    static bool SafeSeriesReturn(string reason,bool passed)=>NativeTrafficEdit.ReturnLabel(-2,reason)&&
        NativeReview.NormalReturn(reason,passed)&&!NativeTrafficEdit.RestrictedReason(reason)&&
        !NativeTrafficEdit.StillProcessing(reason);

    internal bool SeriesRevisionPermission(NativeReview row)=>SeriesRevisionScope(row,false);
    bool SeriesRevisionScope(NativeReview row,bool preparing){
        if(row.ManualSource is {} manual)return ManualSourceAllowed(row,manual,preparing);
        if(row is not {SeriesRound:{} round,Action:NativeReview.ReplacedAction,Attempt:-1,CanSubmitRevision:true,
            Split:not null,Input:{} input,BeforeRestart:null,SingleSplit:null,RemovedSource:null,PendingEdit:null,
            WebOrigin:null,Edit:null,Passed:false}||row.Aid!=row.RestartAid||row.Split!=row.ProposedRound!.Recipe(row.NextAttempt)||
           input.File!=round.Source||input.Digest!=round.SourceHash||!SafeSeriesReturn(row.Reason,row.HadPublicReceipt)||
           !SeriesPolicyMatches(row,round)||
           Pauses().Any(p=>p.Paused&&(p.Scope==(preparing?"preparation":"upload")||p.Scope=="show"&&p.Key==round.Show)))return false;
        return true;
    }
    internal bool AuthorizedSeriesRevision(NativeReview row)=>ValidSeriesRevision(row,false);
    bool CanRenderSeriesRevision(NativeReview row)=>ValidSeriesRevision(row,true);
    bool ValidSeriesRevision(NativeReview row,bool preparing)=>SeriesRevisionScope(row,preparing)&&
        NativeReviews(row.Uid).Contains(row)&&
        NativePosts(row.Uid).Where(p=>p.Aid==row.Aid||p.Bvid==row.Bvid).ToArray() is [var post]&&
        PriorSeriesParts(post,row)!=null;

    NativeReview? ObserveSeriesRound(NativePost post,NativeReview before,NativeReview observed,
        DirectoryVideo video,CreatorDirectory directory,DateTimeOffset checkedAt){
        if(before.SingleSplit!=null||before.PendingEdit!=null)return null;
        if(before.ManualSource is {} approved&&before.BeforeRestart is {} held){
            // The same rejected CIDs can be read many times while rendering.
            // Only an accepted replacement consumes this one-episode grant.
            if(before==observed&&before.SameHeldReturn(video.State,video.Reason)&&
               approved.Matches(before)&&PriorSeriesParts(post,before)!=null&&
                CurrentEpisodeSetting(before.Uid,before.Collection,before.Episode) is {} current&&
               current.Token==approved.PolicyToken&&current.Show==before.SeriesRound!.Show&&
               current.Subject==before.SeriesRound.Subject)return before;
            before=held;
            observed=held.Observe(video.State,video.Reason);
        }
        var round=before.SeriesRound;
        if(round==null){
            if(before.Attempt<0||!before.SeriesChoice&&(video.State is not (-2 or -4)||!HasSeriesReservation(post)))return null;
            var token=SubmittedSeriesToken(post);
            if(!before.SeriesChoice||token!=null&&before.SeriesToken==token&&before.RestartAid==0)
                round=AcceptedSeriesRound(post,null);
            if(round==null)return observed with{
                Action=observed.Action==NativeReview.SexualHold?NativeReview.SexualHold:"整部分 P 原片与回执待核",
                SeriesChoice=true,SeriesToken=before.SeriesToken??token,Output="",Digest="",Input=null,PartList=null,Edit=null};
        }
        bool published=before.SplitPublished||before.Passed||video.State==0||
            post.Stage is "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核";
        bool passed=published||before.HadPublicReceipt||observed.HadPublicReceipt;
        NativeReview Hold(string status)=>observed with{Action=status,Attempt=round.Level,Passed=false,PreviouslyPublic=passed,
            SplitPublished=published,
            SeriesRound=round,Output="",Digest="",Input=null,PartList=null,OutputCaption=null,SplitCaption=null,
            BeforeRestart=null,RestartAid=0,Split=null,SeriesChoice=false,SeriesToken=null,ManualSource=null,Edit=null,AutoSplit=null};
        if(video.State==0&&!NativeReview.TrafficAffected(0,video.Reason))
            return Hold(NativeReview.Public) with{Passed=true,PreviouslyPublic=before.PreviouslyPublic};
        if(video.State==0)return Hold("分 P 公开限流待核") with{Passed=true};
        if(observed.Action==NativeReview.SexualHold)return Hold(NativeReview.SexualHold);
        if(video.State is not (-2 or -4))
            return before.Action==NativeReview.ReplacedAction?Hold("分 P 审核状态待核"):observed;
        if(video.State!=-2||!SafeSeriesReturn(video.Reason,passed)||
           NativeTrafficEdit.RestrictedReason(before.Reason)||NativeReview.SexualReason(before.Reason,passed))
            return Hold("分 P 退回原因待核") with{Reason=NativeTrafficEdit.RestrictedReason(before.Reason)?before.Reason:video.Reason};
        if(checkedAt<=post.Updated)return before;
        var receipt=before with{SeriesRound=round};
        if(!SeriesReceiptOwner(receipt,round.Show,round.Subject,round.Season))return Hold("分 P 名单或绑定待核");
        if(!NativeRepairPlan.Complete(directory)||directory.Seasons.Count(x=>x.Id==post.Collection&&x.State==0)!=1||
           directory.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid))||
           directory.Videos.Any(v=>v.Aid!=post.Aid&&v.Title==post.Title&&v.State is not (-2 or -4))||
           PriorSeriesParts(post,receipt)==null)return Hold("分 P 编号或合集待核");
        int level=published?0:round.NextLevel(passed);
        // The receipt still belongs to this episode after a recipe change.
        // Counting an actual terminal return needs no new upload permission.
        if(level<0){
            var terminal=Hold(NativeReview.Stop);
            return TracePublicHistory(terminal,post,NativeReviews(post.Uid),PreviousForCleanup(post.Uid))==false?
                terminal:Hold("分 P 历史回执待核");
        }
        if(!SeriesPolicyMatches(receipt,round))return Hold("分 P 名单或绑定待核");
        var next=(published?round.WithoutEndings():round).Recipe(level);
        if(next==null||!published&&next==round.Recipe(round.Level))return Hold("分 P 自定义片尾待核");
        // A second observation of the same rejection preserves finished
        // media and its pinned input. Only a new CID receipt can advance.
        if(before is {Action:NativeReview.ReplacedAction,Attempt:-1,Input:{} input,Passed:false}&&
           before.SplitPublished==published&&before.Split==next&&before.SeriesRound==round&&before.RestartAid==post.Aid&&
           input.File==round.Source&&input.Digest==round.SourceHash&&before.PreviouslyPublic==passed)
            return before with{Reason=video.Reason};
        var ready=Hold(NativeReview.ReplacedAction) with{Attempt=-1,RestartAid=post.Aid,Split=next,
            Input=new(round.Source,0,0,round.SourceHash),Reason=video.Reason};
        var cause=published?"本稿通过后退回":"明确退回";
        Event("NATIVE_SERIES_REVIEW",$"{post.Collection} E{post.Episode} · {cause} · 分 P 转{NativeSeriesRound.LevelName(level)}，核对原稿后另投新稿");
        return ready;
    }
}
