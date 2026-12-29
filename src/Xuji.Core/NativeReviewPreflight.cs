namespace Xuji.Core;

public sealed partial class NativeCreator {
    readonly Dictionary<(long Uid,long Aid),(string Digest,DateTimeOffset Next)> returnReadAfter=new();

    // Read the owner explanation before allocating an encoder. A list may
    // show only the generic text, even for a specific restriction.
    internal async Task<bool> ReviewBeforePreparationAsync(Store db,NativeReview row,CreatorDirectory directory,
        Func<bool> current,CancellationToken ct){
        if(row.Restricted||row.Action==NativeReview.SexualHold||row.PendingEdit!=null)return false;
        if(row.RemovedSource!=null||row.Reason==NativeReview.ConfirmedRemoval)return true;
        if(!current()||Account is not {} user||user.Uid!=row.Uid||!db.EligibleReview(row,directory))return false;
        var matches=directory.Videos.Where(v=>v.Aid==row.Aid||v.Bvid==row.Bvid).ToArray();
        if(matches.Length>1||matches.Length==0&&!row.NewSplitSubmission)return false;
        if(!row.NewSplitSubmission&&(!HistoricalReturnProof.Generic(matches[0])||row.ReviewedRestart))return true;
        if(db.NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} post||
           db.RemovedCopyrightProtected(post))return false;
        var now=DateTimeOffset.UtcNow;
        var key=(row.Uid,row.Aid);
        lock(returnReadAfter){
            if(returnReadAfter.TryGetValue(key,out var held)&&held.Digest==post.Sha256&&held.Next>now)return false;
            if(returnReadAfter.Count>=256){
                foreach(var expired in returnReadAfter.Where(x=>x.Value.Next<=now).Select(x=>x.Key).ToArray())
                    returnReadAfter.Remove(expired);
            }
            returnReadAfter[key]=(post.Sha256,now.AddMinutes(2));
        }
        bool allowed=false;
        try{
            if(matches.Length==0){
                allowed=await RecheckDeletedSplit(db,post,row,directory,current,ct).ConfigureAwait(false)&&
                    db.ConfirmedRemovedSplit(post,row,directory);
                return allowed;
            }
            var listed=matches[0];
            var detail=await ReadOwnArchiveAsync(post,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(!current()||!ReferenceEquals(Account,user)||
               !db.NativePosts(row.Uid).Contains(post)||!db.NativeReviews(row.Uid).Contains(row))return false;
            if(detail.State!=listed.State||!db.SameReturnedFile(post,row,detail)){
                db.RevokeChangedDecision(post,row,detail);
                return false;
            }
            if(row.NewSplitSubmission&&Store.AllowsSplitCorrection(row,listed,detail)){
                allowed=row.ManualSource!=null||db.NoteCorrectableSplit(post,row,directory,detail);
                return allowed;
            }
            db.RevokeChangedDecision(post,row,detail);
            if(RecordReturnHold(db,post,row,directory,listed,detail))return false;
            var actual=ArchiveReason(detail.Status,detail.Explanation);
            allowed=!row.NewSplitSubmission&&!EditProhibited(actual)&&
                (EquivalentArchiveReason(detail.State,actual,listed.Reason)||Store.CorrectableEpisodeReturn(actual));
            if(!allowed)db.NoteReviewPreparation(row,"退回详情尚未确认可修订，保留原档位，定时复查");
            return allowed;
        }catch(Exception error)when(!ct.IsCancellationRequested&&!RequiresPause(error)&&!NeedsLogin(error)&&
            !VerificationRequired(error)&&error is HttpRequestException or TimeoutException or TaskCanceledException or
                InvalidDataException or System.Text.Json.JsonException){
            if(current()&&ReferenceEquals(Account,user))db.NoteReviewPreparation(row,"读取原稿暂不可用，保留进度等待复查");
            return false;
        }finally{
            lock(returnReadAfter){
                if(allowed||ct.IsCancellationRequested)returnReadAfter.Remove(key);
            }
        }
    }

    internal static string ReturnHoldCode(NativeReview row,NativeArchiveReadback detail){
        var reason=ArchiveReason(detail.Status,detail.Explanation);
        return NativeReview.RightsComplaint(reason)?"rights_complaint":
            Store.RemovedCopyrightReason(reason)||reason.Contains("版权")||reason.Contains("著作权")?"copyright_restricted":
            NativeReview.SexualReason(reason,row.HadPublicReceipt)?"sexual_hold":"";
    }

    static bool RecordReturnHold(Store db,NativePost post,NativeReview row,CreatorDirectory directory,
        DirectoryVideo listed,NativeArchiveReadback detail){
        if(!db.SameReturnedFile(post,row,detail)||detail.State!=listed.State)return false;
        var code=ReturnHoldCode(row,detail);
        if(code.Length==0)return false;
        if(code=="copyright_restricted")db.ObserveCopyrightDetail(post,row,directory,listed,detail);
        db.NoteOriginalDecision(row,code);
        return true;
    }
}
