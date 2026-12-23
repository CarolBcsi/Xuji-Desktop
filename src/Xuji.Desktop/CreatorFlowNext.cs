using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    async Task<bool> PrepareNext(NativeAutoSlot permit,NativeIdentity user,CancellationToken ct){
        var active=client!;
        using var db=new Store(RuntimePaths.Database);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(closed||slot!=permit||client!=active||active.Account!=user||CreatorProfile.Paused||
                flowOwner?.PreparingFlow!=true||!permit.SameScope(db,user.Uid,DateTimeOffset.UtcNow)||
                permit.Count==0||rights.SelectedIndex!=0||follow.IsChecked!=true)
                throw new InvalidDataException(flowOwner?.PreparationFailure??"全流程已停止，账号、追踪、名单或准备队列发生变化。");
        }
        Guard();
        var postingHeld=db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow);
        if(!postingHeld&&nextAfterReceipt is {} due&&DateTimeOffset.UtcNow<due){
            autoState="waiting";return false;
        }
        nextAfterReceipt=null;
        if(active.Directory is not {} directory||queue.RankingFailed||permit.SelectedCategory is not {Animation:true} selected||
            !active.Categories.Contains(selected))
            throw new InvalidDataException("排片、账号目录或授权分区未通过核对，全流程已暂停。");
        var priority=queue.Priority;
        var rank=queue.Current==null?int.MaxValue:DispatchSettings.Rank(priority,queue.CurrentKind);
        async Task<bool> TryRevision(bool includeRestricted){
            var revision=db.ManagedRevision(user.Uid,permit,directory);
            if(revision==null){
                if(ParallelReviewRunning)return false;
                var allowed=db.ReviewScope(user.Uid,permit,directory,includeRestricted);
                if(!await RenderNextReview(ct,user.Uid,allowed))return false;
                Guard();
                // Only the edited episode and its membership need to be
                // re-read unless the account baseline is no longer usable.
                var finished=DateTimeOffset.UtcNow;
                var rendered=finishedReview;
                var target=rendered==null?null:db.NativePosts(user.Uid).SingleOrDefault(p=>p.Aid==rendered.Aid&&
                    p.Bvid==rendered.Bvid&&p.Title==rendered.Title&&p.Collection==rendered.Collection&&p.Episode==rendered.Episode);
                bool verified=false;
                if(target!=null&&finished-directory.Captured<FullRefreshAge&&directory.Videos.Any(x=>x.Aid==target.Aid)){
                    var slice=await ReadTargets(active,user,permit,directory,[target],[target.Collection],0,ct);
                    Guard();
                    if(slice is {NeedsFullSync:false}&&slice.CheckedAids.Contains(target.Aid)&&active.AdoptPrefetch(slice,ct)&&
                       active.VerifiedSince(active.Directory!,target.Aid,finished,target.Collection)){
                        ApplyReviewChanges(active,user,permit,[target.Aid]);
                        await queue.UseDirectory(active.Directory!,user.Uid);
                        await inspection;
                        verified=true;
                    }
                }
                if(!verified)await RefreshAccount(ct,false,false,true);
                Guard();
                if(active.Directory is not {} refreshed||!verified&&refreshed.Captured<finished||
                    !active.Categories.Contains(selected)||queue.RankingFailed)
                    throw new InvalidDataException("修订已保留，请重新核对目录和分区。");
                directory=refreshed;
                revision=db.ManagedRevision(user.Uid,permit,directory);
            }
            if(revision==null)return false;
            queue.SelectRevision(revision);
            await inspection;
            Guard();
            if(media.Verified(revision)!=revision.Revision!.Digest)
                throw new InvalidDataException("修订成片指纹已变化，停止提交。");
            return true;
        }
        // Never create an empty collection while a ready, higher priority item
        // will use this turn. The new binding and its first submission stay paired.
        if(priority==PriorityMode.Repairs&&await TryRevision(false))return true;
        if(priority==PriorityMode.Repairs&&!ParallelReviewRunning&&queue.Current==null&&queue.NextLocal is {} fallback){
            await PrepareLibraryItem(fallback,permit,user,ct);
            Guard();
            if(queue.Current!=null)return true;
        }
        if(rank>DispatchSettings.Rank(priority,"新增")&&permit.Pending.Count>0){
            var missing=permit.Pending;
            if(db.Intakes().Any(j=>missing.Contains(j.Show)&&j.State=="ready"&&!j.Bind)){
                status.Text="正在核对首集成片、线上同名合集与 Bangumi 封面…";
                var result=await SeasonCreationWindow.EnsureFirstSeasonAsync(active,RuntimePaths.Database,user.Uid,missing,Guard,ct,queue.Ascending);
                if(result is {} binding){
                    ct.ThrowIfCancellationRequested();
                    permit.Bound(db,user.Uid,binding.Show,binding.Collection,DateTimeOffset.UtcNow);
                    Guard();
                    await RefreshDirectory(ct,false);
                    Guard();
                    if(queue.Current is not {Fresh:{} proof} item||proof.ShowId!=binding.Show||
                       item.Collection!=binding.Collection.ToString()||!permit.Includes(item))
                        throw new InvalidDataException("已绑定合集但未重新核实同一部首集，已停止，请同步目录后检查。");
                    return true;
                }
            }
        }
        Guard();
        if(priority!=PriorityMode.Repairs&&rank>DispatchSettings.Rank(priority,"补档")&&await TryRevision(false))return true;
        if(!ParallelReviewRunning&&ShouldPrepareTraffic(priority,queue.Current==null?null:queue.CurrentKind)){
            // Never let a long revision take the GPU from a ready first release.
            // Evaluate after local rendering, new collections and archive repairs.
            if(await PrepareTraffic(active,user,directory,permit,Guard,ct) is bool trafficStep)
                return trafficStep;
        }
        if(queue.Current==null&&!ParallelReviewRunning){
            // Restricted items stay visible. Only prepare a local draft once
            // regular uploads, returned items and gaps have no work this turn.
            var remaining=db.ReviewScope(user.Uid,permit,directory,true);
            if(remaining.Count>0)await RenderNextReview(ct,user.Uid,remaining);
            Guard();
        }
        return true;
    }
    internal static bool ShouldPrepareTraffic(PriorityMode priority,string? readyKind)=>
        readyKind==null||DispatchSettings.Rank(priority,"流量受影响")<DispatchSettings.Rank(priority,readyKind);
}
