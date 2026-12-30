using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// Evidence for the accepted multipart predecessor survives rendering, restart
// and user deletion. A proposed render or a list placeholder is never proof.
public sealed partial class Store {
    static string SplitReturnKey(NativePost post,NativeReview row)=>Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new {post.Uid,post.Aid,post.Bvid,post.Collection,post.Episode,
            post.Title,post.Sha256,row.SeriesRound,row.RestartAid,row.Reason,row.Split,row.HadPublicReceipt})));

    internal bool SameReturnedFile(NativePost post,NativeReview row,NativeArchiveReadback detail){
        if(!ReceiptIdentityMatches(post,row)||detail.Uid!=post.Uid||detail.Aid!=post.Aid||detail.Bvid!=post.Bvid||
           detail.Title!=post.Title||!detail.OwnerConfirmed||detail.ReviewPending||detail.State is not (-2 or -4))return false;
        if(row.SeriesRound is {} round)
            return detail.PartCids==round.Cids&&detail.Cid==null&&detail.Parts>1&&
                PriorSeriesParts(post,row)?.Length==detail.Parts;
        if(detail.Parts!=1||detail.Cid is not >0||detail.PartCids!=null||PartMembershipManifest(post)!=null)return false;
        if(RevisionEditSequence(row)==0)return true;
        if(!MigrationTable("native_edit_history"))return false;
        using var q=Cmd("""
            SELECT cid FROM native_edit_history WHERE uid=$0 AND season=$1 AND ep=$2 AND aid=$3
            ORDER BY rowid DESC LIMIT 1
            """,row.Uid,row.Collection,row.Episode,row.Aid);
        return q.ExecuteScalar() is long id&&id==detail.Cid;
    }

    internal static bool AllowsSplitCorrection(NativeReview row,DirectoryVideo listed,NativeArchiveReadback detail){
        if(!row.NewSplitSubmission||detail.Copyright!=1||detail.WebOrigin!=null||detail.Category is not >0||
           detail.State!=listed.State||row.Title!=listed.Title||row.Bvid!=listed.Bvid||row.Aid!=listed.Aid||
           row.ManualSource==null&&listed.Reason!=row.Reason||detail.PartCids!=row.SeriesRound!.Cids||!detail.OwnerConfirmed||
           detail.ReviewPending||detail.Parts<=1||detail.Cid!=null)return false;
        var reason=NativeCreator.ArchiveReason(detail.Status,detail.Explanation);
        if(NativeReview.SubmissionForbidden(reason)||NativeReview.RightsComplaint(reason)||
           RemovedCopyrightReason(reason)||NativeTrafficEdit.StillProcessing(reason)||
           NativeReview.SubmissionForbidden(listed.Reason)||RemovedCopyrightReason(listed.Reason))return false;
        // A separately inspected replacement has its own exact source proof.
        if(row.ManualSource is {} manual)
            return manual.Matches(row)&&row.SameHeldReturn(listed.State,listed.Reason)&&
                manual.HeldState==detail.State&&row.BeforeRestart is {HeldSeriesSource:true} held&&
                held.MatchesSourceDetail(detail.State,reason)&&
                (!row.ReviewedRestart||row.Reviewed!.Matches(row)&&row.Reviewed.OldCids==detail.PartCids);
        return !row.ReviewedRestart&&detail.State==-2&&CorrectableEpisodeReturn(reason)&&
            (HistoricalReturnProof.Generic(listed)||NativeCreator.EquivalentArchiveReason(-2,listed.Reason,reason));
    }

    internal bool NoteCorrectableSplit(NativePost post,NativeReview row,CreatorDirectory directory,NativeArchiveReadback detail){
        if(row.ManualSource!=null||row.ReviewedRestart||!row.NewSplitSubmission||
           !NativeRepairPlan.Complete(directory)||directory.Captured<=post.Updated||
           directory.Captured>DateTimeOffset.UtcNow||directory.Captured<DateTimeOffset.UtcNow.AddMinutes(-40)||
           directory.Videos.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).ToArray() is not [var listed]||
           !AllowsSplitCorrection(row,listed,detail)||!AutomaticReview(row,directory))return false;
        return Atomic(()=>{
            if(!NativePosts(row.Uid).Contains(post)||!NativeReviews(row.Uid).Contains(row)||
               !SameReturnedFile(post,row,detail)||RemovedCopyrightProtected(post)||
               !SeriesPolicyMatches(row,row.SeriesRound!))return false;
            Exec("""
                CREATE TABLE IF NOT EXISTS native_split_return_proof(
                    uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,decision TEXT NOT NULL,
                    seen INTEGER NOT NULL,PRIMARY KEY(uid,aid))
                """);
            var reason=NativeCreator.ArchiveReason(detail.Status,detail.Explanation);
            if(reason.Length>1024)return false;
            Exec("""
                INSERT INTO native_split_return_proof VALUES($0,$1,$2,$3,$4)
                ON CONFLICT(uid,aid) DO UPDATE SET stamp=excluded.stamp,decision=excluded.decision,seen=excluded.seen
                """,row.Uid,row.Aid,SplitReturnKey(post,row),reason,DateTimeOffset.UtcNow.UtcTicks);
            return true;
        });
    }

    internal bool HasCorrectableSplitProof(NativePost post,NativeReview row){
        if(!row.NewSplitSubmission||row.ManualSource!=null||row.ReviewedRestart||
           !MigrationTable("native_split_return_proof")||PriorSeriesParts(post,row)==null)return false;
        using var q=Cmd("""
            SELECT decision FROM native_split_return_proof WHERE uid=$0 AND aid=$1 AND stamp=$2 AND seen>$3 AND seen<=$4
            """,row.Uid,row.Aid,SplitReturnKey(post,row),post.Updated.UtcTicks,DateTimeOffset.UtcNow.UtcTicks);
        return q.ExecuteScalar() is string reason&&reason.Length<=1024&&CorrectableEpisodeReturn(reason);
    }

    internal void ForgetSplitDecision(NativeReview row){
        if(row.SeriesRound!=null&&MigrationTable("native_split_return_proof"))
            Exec("DELETE FROM native_split_return_proof WHERE uid=$0 AND aid=$1",row.Uid,row.Aid);
    }
    internal void RevokeChangedDecision(NativePost post,NativeReview row,NativeArchiveReadback detail){
        if(!row.NewSplitSubmission||!detail.OwnerConfirmed||detail.Uid!=post.Uid||
           detail.Aid!=post.Aid||detail.Bvid!=post.Bvid||!MigrationTable("native_split_return_proof"))return;
        // An owner deletion can precede its directory update. It invalidates
        // this read, not a previously confirmed correction on the same AID.
        // This never grants release. The fresh directory, deletion evidence,
        // identity and independent final read are still required.
        if(detail.State==-100&&detail.Title==post.Title&&!detail.ReviewPending&&
           (detail.Parts==0||detail.Parts>1&&detail.PartCids==row.SeriesRound!.Cids)&&
           NativeCreator.RemovalLabel(detail.Status)&&NativeCreator.RemovalLabel(detail.Explanation))return;
        Atomic(()=>{
            if(!NativePosts(post.Uid).Contains(post)||!NativeReviews(post.Uid).Contains(row))return false;
            ForgetSplitDecision(row);
            return true;
        });
    }
    bool RemovedSplitTargetClear(NativePost post,NativeReview row,NativeSeriesRound round,CreatorDirectory directory){
        var key=post.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(Shows().SingleOrDefault(s=>s.Id==round.Show&&s.Season==key) is not {} show)return false;
        var candidate=new CreatorQueueItem(0,key,show.Site,post.Episode,row.SubmittedTitle,"receipt",
            "done","pending",false,false,false,false,null,true);
        var aliases=NativeAlias.For(this,key,directory);
        return CreatorDirectoryPlan.Evaluate(directory,candidate,aliases:aliases).Action=="已匹配";
    }
    internal bool ConfirmedRemovedSplit(NativePost post,NativeReview row,CreatorDirectory directory){
        if(row.Reviewed is {State:-100}||row.ManualSource is {HeldState:-100})
            return ReviewedRemovedSplit(post,row,directory);
        if(!row.NewSplitSubmission||row.SeriesRound is not {} round||!ReceiptIdentityMatches(post,row)||
           !MigrationTable("native_missing_receipts")||!HasRemovalColumn("diagnostic")||!HasRemovalColumn("evidence")||
           post.Updated>=directory.Captured||!NativeRepairPlan.Complete(directory)||
           directory.Captured>DateTimeOffset.UtcNow||directory.Captured<DateTimeOffset.UtcNow.AddMinutes(-40)||
           directory.Videos.Any(v=>v.Aid==post.Aid||v.Bvid==post.Bvid||v.Title==post.Title||v.Title==row.SubmittedTitle)||
           directory.Seasons.Any(s=>s.Members.Contains(post.Aid))||
           directory.Seasons.Where(s=>s.Id==post.Collection).ToArray() is not [{State:0}]||
           !HasCorrectableSplitProof(post,row)||RemovedCopyrightProtected(post)||!SeriesPolicyMatches(row,round)||
           RetainRemovalParts(post,row,round.Show,round.Subject) is not {} key||
           !NativeReviews(row.Uid).Contains(row))return false;
        using var q=Cmd("""
            SELECT snapshot,checked,evidence FROM native_missing_receipts
            WHERE uid=$0 AND aid=$1 AND stamp=$2 AND result='Protected' AND diagnostic='RemovedSplitReturn'
            """,post.Uid,post.Aid,key);
        using var read=q.ExecuteReader();
        if(!read.Read()||!ParseReceiptTime(read.GetString(0),out var snapshot)||
           !ParseReceiptTime(read.GetString(1),out var when)||snapshot<=post.Updated||snapshot>directory.Captured||
           when<snapshot||when>DateTimeOffset.UtcNow)return false;
        try{
            var json=read.GetString(2);
            if(json.Length is <3 or >16384)return false;
            var evidence=JsonSerializer.Deserialize<RemovalObservation>(json);
            read.Close();
            return evidence.OwnerDeletionOnly&&JsonSerializer.Serialize(evidence)==json&&
                RemovedSplitTargetClear(post,row,round,directory);
        }catch(JsonException){return false;}
    }
    // A rejected predecessor that deliberately stays on the account must
    // not keep a completed priority target open forever. Unlinked copies,
    // public siblings and edited/mismatched media still require review.
    internal bool VerifiedSplitPredecessor(IEnumerable<NativePost> current,IEnumerable<NativeReview> reviews,
        IReadOnlyDictionary<long,NativePost> archived,UploadPriorityDirectory.Entry member,UploadPriorityDirectory.Entry prior){
        if(member.Number!=prior.Number||member.Number<=0||prior.Video.State is not (-2 or -4)||
           !string.IsNullOrEmpty(UploadPriorityDirectory.Online(member.Video))||
           current.Where(p=>p.Episode==member.Number).ToArray() is not [{Stage:"已公开入集并核序"} post]||
           post.Aid!=member.Video.Aid||post.Bvid!=member.Video.Bvid||post.Title!=member.Video.Title)return false;
        var records=reviews.Where(r=>r.Episode==post.Episode).ToDictionary(r=>r.Aid);
        if(!records.TryGetValue(post.Aid,out var row)||row.Action!=NativeReview.Public||!row.Passed||
           PriorSeriesParts(post,row)==null)return false;
        HashSet<long> seen=[post.Aid];
        while(row.Replaces is {Kind:null} link&&row.SeriesRound is {} accepted&&
              seen.Add(link.OriginalAid)&&records.TryGetValue(link.OriginalAid,out var parent)&&
              parent.NewSplitSubmission&&RefersTo(link,parent)&&link.ShowId==accepted.Show&&link.Subject==accepted.Subject&&
              link.Season==accepted.Season&&archived.TryGetValue(parent.Aid,out var old)&&
              old.Uid==post.Uid&&old.Collection==post.Collection&&old.Episode==post.Episode&&
              parent.SubmittedTitle==post.Title&&PriorSeriesParts(old,parent)!=null&&
              SeriesHistoryStep(accepted,post,parent,old)){
            if(old.Aid==prior.Video.Aid)return old.Bvid==prior.Video.Bvid&&old.Title==prior.Video.Title&&
                parent.Reason==prior.Video.Reason;
            post=old;
            row=parent;
        }
        return false;
    }
    internal bool EligibleReview(NativeReview row,CreatorDirectory directory)=>
        AutomaticReview(row,directory)||RemovedSplitReady(row,directory);
    internal bool RemovedSplitReady(NativeReview row,CreatorDirectory directory)=>
        row.NewSplitSubmission&&!directory.Videos.Any(v=>v.Aid==row.Aid||v.Bvid==row.Bvid)&&
        NativePosts(row.Uid).Where(p=>p.Aid==row.Aid||p.Bvid==row.Bvid).ToArray() is [var post]&&
        ConfirmedRemovedSplit(post,row,directory);
}
