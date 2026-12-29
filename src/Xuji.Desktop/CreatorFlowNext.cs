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
                flowOwner?.PreparingFlow!=true||!permit.SameWorkflow(db,user.Uid,DateTimeOffset.UtcNow)||
                permit.Count==0||rights.SelectedIndex!=0||follow.IsChecked!=true)
                throw new InvalidDataException(flowOwner?.PreparationFailure??"全流程已停止，账号、追踪、名单或准备队列发生变化。");
        }
        Guard();
        // Receipt polling has its own deadline. Never hold a ready upload
        // behind a different episode's review or a local FFmpeg task.
        if(active.Directory is not {} directory||queue.RankingFailed||permit.SelectedCategory is not {Animation:true} selected||
            !active.Categories.Contains(selected))
            throw new InvalidDataException("排片、账号目录或授权分区未通过核对，全流程已暂停。");
        BeginParallelReview(permit,user,queue.Current);
        if(parallelSeries is {} series&&series.Grant==permit&&series.Transfer.Waiting){
            if(db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)||db.ManualUploadPaused())CancelParallelSeries();
            else if(EditCommitTurn.RequiresRefresh(DateTimeOffset.UtcNow-directory.Captured)){
                fullReadRequired=renderReady=true;
                autoState="waiting";
                status.Text=automaticHint.Text=flowHint.Text="分 P 传输完成，刷新账号目录后再核实本集。";
                ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
                return false;
            }
            else if(await CommitReadySeries(series,ct))return false;
            Guard();
        }
        if(parallelEdit!=null){
            if(db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow))CancelParallelEdit();
            else if(parallelEdit.Turn.Waiting&&EditCommitTurn.RequiresRefresh(DateTimeOffset.UtcNow-directory.Captured)){
                fullReadRequired=renderReady=true;
                autoState="waiting";
                status.Text=automaticHint.Text=flowHint.Text="修订传输完成，先刷新目录并复核原稿。";
                ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
                return false;
            }
            else await CommitReadyEdit(permit,ct);
            Guard();
        }
        var priority=queue.Priority;
        var rank=queue.Current==null?int.MaxValue:DispatchSettings.Rank(priority,queue.CurrentKind);
        // A second foreground edit would monopolize the dispatcher while
        // the staged edit waits to commit. A fresh upload can still use its lane.
        if(parallelEdit!=null&&queue.Current?.Revision!=null){
            autoState="waiting";
            var due=DateTimeOffset.UtcNow.AddSeconds(30);
            if(nextAfterReceipt==null||nextAfterReceipt>due)nextAfterReceipt=due;
            status.Text=automaticHint.Text=flowHint.Text="原稿修订正在传输，完成后接续下一份编辑。"+ParallelEditLabel;
            return false;
        }
        // Ready repairs are ranked with ordinary uploads in AutoQueuePanel.
        // Do not override the user's saved order or re-render synchronously.
        if(queue.Current!=null||db.ManualUploadPaused())return true;
        if(!permit.PriorityTurn.Active&&rank>DispatchSettings.Rank(priority,"新增")&&permit.Pending.Count>0){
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
                    if(queue.PendingSeries.Any(x=>x.Item.Fresh?.ShowId==binding.Show&&x.Collection==binding.Collection)){
                        BeginParallelReview(permit,user,queue.Current);
                        return true;
                    }
                    if(queue.Current is not {Fresh:{} proof} item||proof.ShowId!=binding.Show||
                       item.Collection!=binding.Collection.ToString()||!permit.Includes(item))
                        throw new InvalidDataException("已绑定合集但未重新核实同一部首集，已停止，请同步目录后检查。");
                    return true;
                }
            }
        }
        Guard();
        // A ready episode owns the ordinary lane. Its first transmitted
        // bytes start a separate edit transfer, leaving both lanes active.
        if(parallelEdit==null&&ShouldPrepareTraffic(priority,queue.Current==null?null:queue.CurrentKind)&&
           !db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)&&AllowOrdinaryEdit(db,user.Uid)){
            trafficInspecting=true;
            try{
                if(await PrepareTraffic(active,user,directory,permit,Guard,ct) is bool trafficStep)return trafficStep;
            }finally{trafficInspecting=false;}
        }
        return true;
    }
    internal static bool ShouldPrepareTraffic(PriorityMode priority,string? readyKind)=>
        readyKind==null||DispatchSettings.Rank(priority,"流量受影响")<DispatchSettings.Rank(priority,readyKind);
}
