namespace Xuji.Core;

public sealed partial class NativeCreator {
    readonly Dictionary<(long Uid,long Aid),(string Digest,DateTimeOffset Next)> returnReadAfter=new();

    // Read the owner explanation before allocating an encoder. A list may
    // show only the generic text, even for a specific restriction.
    internal async Task<bool> ReviewBeforePreparationAsync(Store db,NativeReview row,CreatorDirectory directory,
        Func<bool> current,OwnerReadPace pace,CancellationToken ct){
        if(row.Restricted||row.Action==NativeReview.SexualHold||row.PendingEdit!=null)return false;
        if(row.RemovedSource!=null||row.Reason==NativeReview.ConfirmedRemoval)return true;
        if(!current()||Account is not {} user||user.Uid!=row.Uid||!db.EligibleReview(row,directory))return false;
        var matches=directory.Videos.Where(v=>v.Aid==row.Aid||v.Bvid==row.Bvid).ToArray();
        if(matches.Length>1||matches.Length==0&&!row.NewSplitSubmission)return false;
        // The list often reduces a rights complaint to "已锁定 · 稿件中发现问题".
        // Check the owner before preparing a repair even if the post used to be public.
        if(!row.NewSplitSubmission&&(row.ReviewedRestart||
           matches[0].State!=-4&&!HistoricalReturnProof.Generic(matches[0])))return true;
        if(db.NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} post||
           db.RemovedCopyrightProtected(post))return false;
        var now=DateTimeOffset.UtcNow;
        var key=(row.Uid,row.Aid);
        IDisposable? turn;
        lock(returnReadAfter){
            if(returnReadAfter.TryGetValue(key,out var held)&&held.Digest==post.Sha256&&held.Next>now)return false;
            ct.ThrowIfCancellationRequested();
            if((turn=pace.TryBegin())==null)return false;
            if(returnReadAfter.Count>=256){
                foreach(var expired in returnReadAfter.Where(x=>x.Value.Next<=now).Select(x=>x.Key).ToArray())
                    returnReadAfter.Remove(expired);
            }
            returnReadAfter[key]=(post.Sha256,now.AddMinutes(2));
        }
        using var lease=turn;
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
                (detail.State==-4?LockedRevisionReason(listed,detail):
                 EquivalentArchiveReason(detail.State,actual,listed.Reason)||Store.CorrectableEpisodeReturn(actual));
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

    // A rights label or a withdrawal alone explains neither the current lock
    // nor an entitlement to resubmit. Keep it in the recheck lane.
    static bool InconclusiveRightsNotice(NativeArchiveReadback detail){
        if(detail.State!=-4||string.IsNullOrWhiteSpace(detail.Explanation))return false;
        var value=string.Concat(detail.Explanation.Where(c=>!char.IsWhiteSpace(c))).TrimEnd('。','.');
        return value is "版权声明" or "版权类型" or "版权类型待确认" or "无版权问题" or "无侵权" or
            "不存在版权问题" or "没有版权问题" or "不涉及版权" or "权利人已撤回投诉" or "已撤销投诉" or
            "侵权投诉已撤销" or "著作权投诉已撤销" or "版权投诉已撤销" or "权利投诉已撤销" or
            "著作权投诉申诉通过" or "版权投诉申诉通过" or "侵权投诉申诉通过";
    }
    internal static bool LockedRevisionReason(DirectoryVideo listed,NativeArchiveReadback detail){
        if(detail.State!=-4||listed.State!=-4||InconclusiveRightsNotice(detail)||!detail.OwnerConfirmed||detail.ReviewPending||
           detail.Aid!=listed.Aid||detail.Bvid!=listed.Bvid||detail.Title!=listed.Title||
           string.IsNullOrWhiteSpace(detail.Explanation)||string.IsNullOrWhiteSpace(detail.Status))return false;
        var reason=ArchiveReason(detail.Status,detail.Explanation);
        if(EditProhibited(reason))return false;
        return NativeRepairPlan.HistoricalRepostReason(listed with{Reason=reason})||
            Store.SafeCorrectionDetail(detail.Explanation)&&
            detail.Status.TrimEnd('。','.') is "已锁定" or "锁定" or "稿件已锁定";
    }
    internal static string ReturnHoldCode(NativeReview row,NativeArchiveReadback detail)=>
        ReturnHoldCode(row.HadPublicReceipt,detail);
    internal static string ReturnHoldCode(bool hadPublicReceipt,NativeArchiveReadback detail){
        if(InconclusiveRightsNotice(detail))return "";
        var reason=ArchiveReason(detail.Status,detail.Explanation);
        return NativeReview.RightsComplaint(reason)?"rights_complaint":
            Store.RemovedCopyrightReason(reason)||reason.Contains("版权")||reason.Contains("著作权")?"copyright_restricted":
            NativeReview.SexualReason(reason,hadPublicReceipt)?"sexual_hold":
            detail.State==-4&&NativeReview.SubmissionForbidden(reason)?"locked_publication_restricted":"";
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
