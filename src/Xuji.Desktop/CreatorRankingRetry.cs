using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A locked local read may postpone only pre-claim work. It is not a
    // network retry and must never authorize replay of a transfer or a POST.
    DateTimeOffset? retryRankingAt;
    NativeAutoSlot? rankingGrant;
    NativeIdentity? rankingOwner;
    int rankingReadFailures;
    DateTimeOffset? ReadBarrier=>retryRankingAt is {} local&&(retryDirectoryAt==null||local>retryDirectoryAt)?
        local:retryDirectoryAt;
    void ClearRankingRetry(){
        retryRankingAt=null;rankingGrant=null;rankingOwner=null;rankingReadFailures=0;
    }
    bool OwnsRankingRead(NativeAutoSlot grant,NativeIdentity user)=>
        !closed&&grant.Continuous&&grant==slot&&grant.ValidAt(DateTimeOffset.UtcNow)&&
        ReferenceEquals(user,client?.Account)&&client?.Directory!=null&&flowOwner?.PreparingFlow==true&&
        rights.SelectedIndex==0&&follow.IsChecked==true&&!CreatorProfile.Paused&&!VerificationPending&&
        (retryRankingAt==null||rankingGrant==grant&&ReferenceEquals(rankingOwner,user));
    bool DeferRankingRead(NativeAutoSlot grant,NativeIdentity user,string reason){
        if(!OwnsRankingRead(grant,user))return false;
        var now=DateTimeOffset.UtcNow;
        // Multiple observations of the same conflict (e.g. the journal at
        // the end of a scan) must not count as additional failed attempts.
        if(retryRankingAt==null||retryRankingAt<=now){
            rankingGrant=grant;rankingOwner=user;
            retryRankingAt=now.AddSeconds(15<<Math.Min(rankingReadFailures,3));
            rankingReadFailures=Math.Min(rankingReadFailures+1,4);
        }
        if(!queue.RankingFailed)queue.BeginRecheck();
        var due=NextReadAt??retryRankingAt.Value;
        autoState="waiting";
        status.Text=automaticHint.Text=flowHint.Text=
            $"{reason}，{due.ToLocalTime():HH:mm:ss} 后重新读取并排片。保留原计划，复核前不领取新稿。";
        ScheduleDirectoryRetry(due);
        return true;
    }
    // Check the original account object as well as the UID. Signing back
    // into the same account must not revive a previous run.
    bool AwaitRankingRead(){
        if(retryRankingAt==null)return false;
        if(rankingGrant==null||rankingOwner==null||!OwnsRankingRead(rankingGrant,rankingOwner)){
            Disarm("held","账号、原授权或准备任务已变化，已取消排片复查。");
            Controls();
            return true;
        }
        if(NextReadAt is not {} due||due<=DateTimeOffset.UtcNow)return false;
        ScheduleDirectoryRetry(due);
        return true;
    }
}
