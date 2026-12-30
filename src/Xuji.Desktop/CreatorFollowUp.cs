using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> recheckAfter=new();
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> lastFollowAttempt=new();
    readonly MembershipReadSchedule membershipReads=new();
    Dictionary<long,MissingSeasonPlan> approvedRestores=new();
    HashSet<long>? initiallyPresent;

    static string RecoveryNotice(MissingSeasonPlan[] rows){
        var ready=rows.Where(r=>r.Ready).ToArray();
        var watching=rows.Where(r=>r.WaitingForPublic).ToArray();
        var details=ready.Length==0?"当前没有可立即恢复的缺失合集。":
            "本次可恢复的合集有 "+string.Join("、",ready.Select(r=>r.Label))+"。";
        if(watching.Length>0)details+="\n等待原稿重新公开的合集有 "+string.Join("、",
            watching.Select(r=>$"《{r.Title}》{r.Watched!.Length} 条"))+"。仅当本人原稿恢复公开并确认原合集已解散，才按原编号补回。";
        return details+"\n允许恢复上述合集及本次运行中新消失且有完整历史的合集。只补回已确认归属的公开原稿，含同番唯一匹配的投稿回执。重复集号、已手动移出或归属不明的稿件留待核对。若曾主动删除或不允许重建，请先停用该番。\n\n";
    }
    void AllowRecovery(CreatorDirectory initial,MissingSeasonPlan[] rows){
        approvedRestores=rows.ToDictionary(r=>r.OldId);
        initiallyPresent=initial.Seasons.Where(s=>s.Complete&&s.State==0).Select(s=>s.Id).ToHashSet();
    }
    void ClearRecoveryGrant(){
        CancelLockReads();
        cleanupGrant=null;
        cleanupRetry.Clear();
        trafficReadAt=null;
        trafficDeferred.Clear();
        trafficProbeAfter.Clear();
        editReadAfter.Clear();
        nextHistoryCheck=default;
        historyRetry.Clear();
        initiallyPresent=null;
        approvedRestores.Clear();
        recheckAfter.Clear();
        lastFollowAttempt.Clear();
        membershipReads.Clear();
    }

    async Task<bool> RecoverOne(NativeCreator active,NativeIdentity user,CreatorDirectory data,NativeAutoSlot permit,CancellationToken ct){
        if(initiallyPresent==null)return false;
        using var db=new Store(RuntimePaths.Database);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(slot!=permit||active!=client||active.Account!=user||CreatorProfile.Paused||closed||
                flowOwner?.PreparingFlow!=true||!permit.SameWorkflow(db,user.Uid,DateTimeOffset.UtcNow))
                throw new InvalidDataException("恢复期间授权、账号或名单已变化，停止处理。");
        }
        Guard();
        var plans=await Task.Run(()=>{
            using var read=new Store(RuntimePaths.Database);
            return MissingSeasons.Preview(read,user.Uid,data);
        },ct);
        Guard();
        var plan=plans.FirstOrDefault(r=>r.Ready&&permit.Approved.Contains((r.Show,r.Subject,r.CurrentId.ToString()))&&
            (initiallyPresent!.Contains(r.OldId)||approvedRestores.TryGetValue(r.OldId,out var original)&&original.CanResume(r)));
        if(plan==null)return false;
        status.Text=$"正在复核《{plan.Title}》及 {plan.Count} 条原稿，保持原有视频编号。";
        var selected=new HashSet<(string Show,int Subject,string Collection)>{(plan.Show,plan.Subject,plan.CurrentId.ToString())};
        var message=await active.RestoreMissingAsync(RuntimePaths.Database,user.Uid,selected,Guard,
            (show,oldId,newId)=>{
                permit.Rebound(db,user.Uid,show,oldId,newId,DateTimeOffset.UtcNow);
                approvedRestores[oldId]=plan with{CurrentId=newId};
            },MissingSeasonWindow.CoverAsync,ct,plan);
        Guard();
        // One restoration per turn. A changed first or second check also
        // invalidates the old directory held by the upload queue.
        if(message==null||message.Contains("不重复")||message.Contains("暂停")){
            initiallyPresent!.Remove(plan.OldId);
            approvedRestores.Remove(plan.OldId);
        }
        if(active.Directory==data&&message==null)return false;
        await RefreshDirectory(ct,false);
        Guard();
        result.Text=message??"本次恢复的成员清单有变化，保留待核。";
        autoState="waiting";
        automaticHint.Text=status.Text=result.Text+" 已更新目录，下一轮继续排片。";
        return true;
    }

    // Each accepted receipt is independent. A conflicting membership must not
    // starve a later, unrelated series of its chance to join and sort.
    internal static bool DeferredMembershipRead(Exception error)=>!NativeCreator.RequiresPause(error)&&
        !NativeCreator.NeedsLogin(error)&&(error is InvalidDataException||NativeCreator.GatewayResponse(error)||
            CreatorReadRecovery.Temporary(error)||NativeCreator.LocalProxyRefused(error));

    async Task<bool> FollowReceipts(NativeCreator active,NativeIdentity user,CreatorDirectory data,CancellationToken ct,
        IReadOnlySet<long>? checkedAids=null,bool background=false){
        using var db=new Store(RuntimePaths.Database);
        var grant=slot is {Continuous:true} permit?permit:null;
        if(grant!=null){
            if(!grant.SameWorkflow(db,user.Uid,DateTimeOffset.UtcNow)||!grant.ValidAt(DateTimeOffset.UtcNow)||CreatorProfile.Paused){
                Disarm("held","自动范围或授权已变化，停止入集和投稿。");
                return true;
            }
            if(checkedAids==null){
                if(await RecoverOne(active,user,data,grant,ct))return true;
                await ObserveTraffic(active,user,data,grant,ct);
                if(await CleanupOne(active,user,data,grant,ct))return true;
            }
        }
        var now=DateTimeOffset.UtcNow;
        var excluded=db.ManualSeasonExclusions(user.Uid);
        var saved=db.NativePosts(user.Uid)
            .Where(x=>checkedAids==null||checkedAids.Contains(x.Aid))
            .Where(x=>x.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")
            .Where(x=>CanFollow(x.Aid,x.Collection,x.Episode)&&!excluded.Contains((x.Collection,x.Aid))&&
                data.Seasons.Any(g=>g.Id==x.Collection&&g.State>=0&&g.Complete)&&
                data.Videos.Any(v=>v.Aid==x.Aid&&v.Bvid==x.Bvid&&v.Title==x.Title&&v.State==0))
            .Where(x=>recheckAfter.GetValueOrDefault((user.Uid,x.Aid))<=now&&!membershipReads.Waiting(x,data,now))
            .OrderBy(x=>lastFollowAttempt.GetValueOrDefault((user.Uid,x.Aid)))
            .ThenBy(x=>x.Updated).ThenBy(x=>x.Aid).FirstOrDefault();
        if(saved==null)return false;
        lastFollowAttempt[(user.Uid,saved.Aid)]=now;
        string message;
        try{
            message=await Task.Run(()=>active.Reconcile(RuntimePaths.Database,saved,ct,grant),ct);
            result.Text=message;
        }catch(ArchiveRefreshRequiredException)when(grant!=null&&!ct.IsCancellationRequested){
            fullReadRequired=true;
            if(!background)Handoff("原稿或合集有变动，保留入集回执，先重新核对目录。");
            return true;
        }catch(InvalidDataException ex)when(NativeOrder.IsConflict(ex)){
            message="所在合集有重复集号或身份冲突，详见「合集核序」。";
            result.Text=$"{saved.Title} · {message}";
        }catch(Exception ex)when(!ct.IsCancellationRequested&&DeferredMembershipRead(ex)){
            // A single malformed or temporarily rejected response must not
            // cancel unrelated uploads. Defer only this receipt and continue
            // with the next queue turn.
            membershipReads.Forget(saved);
            recheckAfter[(user.Uid,saved.Aid)]=DateTimeOffset.UtcNow.AddSeconds(60);
            // Reconcile fences writes with 入集待核 / 排序待核. Refresh the
            // changed collection before another turn, never replay its POST.
            if(grant!=null&&db.NativePosts(user.Uid).Any(p=>p.Aid==saved.Aid&&p.Collection==saved.Collection&&
                p.Bvid==saved.Bvid&&p!=saved&&p.Stage is "入集待核" or "排序待核")){
                membershipChangedAt=DateTimeOffset.UtcNow;
                changedCollections.Add(saved.Collection);
            }
            db.RecordCreatorIssue(new CreatorFlowIssue($"回查入集与核序 · 合集 {saved.Collection} · AID {saved.Aid}",0,saved.Episode),ex,true);
            result.Text=$"{saved.Title} · 回查暂未完成，60 秒后重试，其他任务继续。";
            return false;
        }
        ct.ThrowIfCancellationRequested();
        var current=db.NativePosts(user.Uid).SingleOrDefault(r=>r.Aid==saved.Aid);
        if(current!=saved){
            membershipReads.Forget(saved);
            membershipChangedAt=DateTimeOffset.UtcNow;
            RefreshMembershipViews(active,user);
        }
        if(current?.Stage=="已公开入集并核序"){
            recheckAfter.Remove((user.Uid,saved.Aid));
            if(grant!=null&&current!=saved){
                changedCollections.Add(saved.Collection);
                if(grant==cleanupGrant&&NativeReplacementCleanup.HasReplacement(db,current,grant)){
                    // A focused membership read keeps the old directory timestamp.
                    // Refresh once for an actual replacement, never every upload.
                    if(grant.AllowCleanup)fullReadRequired=true;
                    else reviewNote.Text=$"第 {current.Episode} 集补档已入集核序，旧稿待复核。本次未授权自动删除。";
                }
                if(background)return false;
                Handoff("已完成核序，正在更新该合集并接续排片。");
                return true;
            }
            return false;
        }
        if(current==saved){
            recheckAfter[(user.Uid,saved.Aid)]=now.AddSeconds(30);
            var delay=membershipReads.Unchanged(saved,data,message,DateTimeOffset.UtcNow);
            result.Text=$"{saved.Title} · {message}"+(delay>TimeSpan.Zero?
                $" {delay.TotalMinutes:0} 分钟后复查本稿，其他任务继续。":"");
            return false;
        }
        // Never rank against a directory predating a membership write.
        if(grant!=null){
            changedCollections.Add(saved.Collection);
            if(background)return false;
            Handoff("入集回执已更新，本集稍后核序，其他任务继续。");
            return true;
        }
        status.Text="已回查上次投稿，下次完整同步后更新排片。";
        return true;
    }
}
