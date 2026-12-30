namespace Xuji.Core;

// A manual restoration of a single episode never edits the saved series
// recipe. Keep the last accepted round intact until all new CIDs are read.
internal sealed record ManualSeriesSource(Guid PolicyToken,string File,string Hash,EpisodeSplit Recipe,string Inspection){
    // Pre-existing approvals were issued exclusively for state -2.
    public int HeldState {get;init;}=-2;
    internal bool Matches(NativeReview row){
        if(PolicyToken==Guid.Empty||!Store.ValidRevisionDigest(Inspection)||!Store.ValidRevisionDigest(Hash)||
           row is not {Attempt:-1,Action:NativeReview.ReplacedAction,Passed:false,SeriesRound:{} old,
               BeforeRestart:{Action:NativeReview.SexualHold or NativeReview.Stop,PendingEdit:null,Edit:null,
                   ManualSource:null,BeforeRestart:null} prior,Input:{} input,WebOrigin:null,Edit:null,
               SingleSplit:null,RemovedSource:null,SeriesChoice:false,SeriesToken:null}||
           row.Aid<=0||row.Aid!=row.RestartAid||row.ManualSource!=this||row.Split==null||Recipe!=row.Split||
           old!=prior.SeriesRound||old.Source!=File||old.SourceHash.Equals(Hash,StringComparison.OrdinalIgnoreCase)||
           input.Digest!=Hash||input.File!=File||row.Replaces!=prior.Replaces||row.PreviouslyPublic!=prior.HadPublicReceipt||
           (row.Uid,row.Collection,row.Episode,row.Aid,row.Bvid,row.Title,row.Reason)!=
           (prior.Uid,prior.Collection,prior.Episode,prior.Aid,prior.Bvid,prior.Title,prior.Reason))return false;
        if(HeldState==-100)return prior.HeldSeriesSource&&row.Reviewed is {State:-100,Accepted:null,Deletion:{} proof} review&&
            review.Hash==Hash&&review.Previous==old.SourceHash&&review.Inspection==Inspection&&
            review.Token==PolicyToken&&review.Recipe==Recipe&&review.OldCids==old.Cids&&
            review.Binds(row,proof.Post)&&review.Reason==prior.Reason&&
            !NativeReview.SubmissionForbidden(prior.Reason)&&!NativeTrafficEdit.RestrictedReason(prior.Reason);
        if(prior.HeldSeriesSource)return HeldState is -2 or -4&&
            (prior.Reason==NativeReview.OwnerSexualHold||prior.MatchesSourceDetail(HeldState,prior.Reason));
        return HeldState==-2&&NativeTrafficEdit.ReturnLabel(-2,prior.Reason)&&!NativeReview.PlatformHold(prior.Reason)&&
            !NativeTrafficEdit.RestrictedReason(prior.Reason)&&!NativeTrafficEdit.StillProcessing(prior.Reason)&&
            (prior.Action==NativeReview.SexualHold)==NativeReview.SexualReason(prior.Reason,prior.HadPublicReceipt);
    }
    internal NativeSeriesRound Accepted(NativeSeriesRound old,string digest,string cids)=>old with{
        Token=PolicyToken,Source=File,SourceHash=Hash,Base=Recipe,Level=NativeSeriesRound.Start(Recipe),
        Digest=digest,Cids=cids,SelectedForEpisode=true,AutoSplit=null};
}

public sealed partial class Store{
    bool ManualSourceAllowed(NativeReview row,ManualSeriesSource approval,bool preparing){
        if(!approval.Matches(row)||row.SeriesRound is not {} old||row.PendingEdit!=null||
            !row.CanSubmitRevision||row.Uid<=0)return false;
        var target=approval.Accepted(old,old.Digest,old.Cids);
        return SeriesPolicyMatches(row,target)&&!Pauses().Any(p=>p.Paused&&
            (p.Scope==(preparing?"preparation":"upload")||p.Scope=="show"&&p.Key==old.Show));
    }
}
