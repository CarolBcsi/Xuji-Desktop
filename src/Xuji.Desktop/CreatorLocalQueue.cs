using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly Func<int,CancellationToken,Task<JapanSeasonCandidate>> readOrigin=JapanSeason.VerifyAsync;
    internal static bool LocalScopeCurrent(Store db,long uid,LocalQueueEntry task,NativeAutoSlot? permit){
        var collection=task.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(permit is {Continuous:true})return permit.MayPrepareLocal(db,uid,task);
        return (permit==null||permit.CoversFresh(task))&&NativeAutoSlot.Preview(db,uid).Contains((task.Raw.Show,task.Subject,collection));
    }
    async Task PrepareLibraryItem(LocalQueueEntry task,NativeAutoSlot? permit,NativeIdentity account,CancellationToken ct){
        if(client is not {} active||active.Directory is not {} current||active.Account!=account)
            throw new InvalidDataException("请先同步当前账号目录。");
        step=new("准备本地原片",task.Subject,task.Raw.Episode);
        var uid=account.Uid;
        void VerifyUi(){
            ct.ThrowIfCancellationRequested();
            if(closed||client!=active||active.Account!=account||active.Directory!=current||
                CreatorProfile.Paused||slot!=permit||permit?.Continuous==true&&flowOwner?.PreparingFlow!=true||
                permit!=null&&rights.SelectedIndex!=0)
                throw new InvalidDataException(flowOwner?.PreparationFailure??"账号、目录或自动范围有变化，停止本地任务。");
        }
        VerifyUi();
        status.Text=$"核对 Bangumi 和账号缺集 · {task.Detail}";
        step=new("核对 Bangumi 条目",task.Subject,task.Raw.Episode);
        try{
            var japan=await readOrigin(task.Subject,ct);
            if(japan.Type is not (2 or 6)||japan.Entry.Id!=task.Subject)
                throw new InvalidDataException("Bangumi 条目编号或类型与追踪名单不符。");
        }catch(Exception error)when(permit is {Continuous:true}&&!ct.IsCancellationRequested&&
                (error is InvalidDataException or IOException or System.Net.Http.HttpRequestException or TimeoutException||
                 WatchNetworkRecovery.Temporary(error))){
            VerifyUi();
            using var gate=new Store(RuntimePaths.Database);
            if(!permit.SameWorkflow(gate,uid,DateTimeOffset.UtcNow))throw;
            var temporary=WatchNetworkRecovery.Temporary(error);
            permit.DeferOrigin(task.Subject,temporary?DateTimeOffset.UtcNow.AddMinutes(2):DateTimeOffset.MaxValue);
            RecordIssue(error,true);
            if(queue.Current?.Fresh?.Subject==task.Subject){
                await queue.UseDirectory(current,uid);
                await inspection;
                VerifyUi();
            }
            reviewNote.Text=status.Text=$"{task.Detail} · Bangumi 条目未核实，"+
                (temporary?"2 分钟后重查。":"本轮跳过该作品。")+"其他作品继续。";
            return;
        }
        VerifyUi();
        step=new("本地原片与显卡出片",task.Subject,task.Raw.Episode);
        // Public metadata has its own 15-second budget while the GPU works.
        // The following upload can reuse a verified Chinese result immediately.
        _=BangumiSynopsis.PrefetchEpisodeAsync(task.Subject,task.Raw.Episode,ct);
        using var progress=new RenderStatusProgress(status,bar,
            ()=>!closed&&running?.Token==ct&&!ct.IsCancellationRequested,task.Detail);
        string? deferred=null;
        queue.SetLocalActivity(task,CreatorQueueWorkflowStates.Rendering,"gpuRender");
        try{
            await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                var control=db.Control();
                var encoder=db.ConfiguredEncoder()??throw new InvalidOperationException("请先配置 FFmpeg 和 ffprobe。");
                if(permit==null&&control.Intent!="stopped")throw new InvalidOperationException("手动出片前请先停止准备队列。");
                var plan=NativeLibraryQueue.Build(db,current,uid,ct);
                void Guard(){
                    ct.ThrowIfCancellationRequested();
                    Dispatcher.Invoke(VerifyUi);
                    if(db.Control()!=control||db.BangumiFor(task.Raw.Show)!=task.Subject||
                        db.ConfiguredEncoder()!=encoder||db.IsReviewBlocked(task.Raw.Show,task.Season,task.Raw.Episode)||
                        !db.ReceptionRule(task.Raw.Show,task.Season).Includes(task.Raw.Episode)||
                        !LocalScopeCurrent(db,uid,task,permit)||
                        permit!=null&&!permit.SameWorkflow(db,uid,DateTimeOffset.UtcNow)||
                        db.NativePosts(uid).Any(x=>x.Collection==task.Collection&&x.Episode==task.Raw.Episode))
                        throw new InvalidDataException("账号回执、追踪名单或目录权限发生变化，本次不投稿。");
                }
                Guard();
                if(!plan.Pending.Contains(task)){
                    if(LocalProgrammeQuality.Issue(task.Raw) is {} reason){deferred=reason;return;}
                    if(plan.Pending.Any(x=>x.Raw.Path==task.Raw.Path&&x.Raw!=task.Raw)){
                        deferred="原片已变化，重新核对本集";return;
                    }
                    throw new InvalidDataException("本地原片、集号或目录有变化，请重新排片。");
                }
                try{await LocalEpisodeRender.PrepareAsync(task,encoder,"",progress,ct,Guard,
                    permit is {Continuous:true}?permit.ReusableTail:null);}
                catch(LocalProgrammeException e){deferred=e.Message;}
                Guard();
            },ct);
        }finally{queue.ClearLocalActivity(task);}
        string duration=progress.Finish();
        VerifyUi();
        step=new("出片后重新排片",task.Subject,task.Raw.Episode);
        if(deferred==null)status.Text=$"已核验成片 · {duration} · 正在重新排片 · {task.Detail}";
        if(DateTimeOffset.UtcNow-current.Captured>TimeSpan.FromMinutes(35))
            await RefreshAccount(ct,false,false,true);
        else await queue.UseDirectory(current,uid);
        await inspection;
        ct.ThrowIfCancellationRequested();
        if(queue.RankingFailed){
            // A completed render is durable. A transient re-ranking failure
            // must not cancel the whole Bangumi run; the next timer pass will
            // rebuild the account snapshot and retry this queue.
            status.Text=$"{task.Detail} · 成片已保留，等待下一轮重新核对账号目录。";
            return;
        }
        if(deferred!=null){
            status.Text=$"{task.Detail} · 已跳过本集 · {deferred}";
            return;
        }
        if(permit!=null&&queue.Current?.Fresh?.Local!=task)
            status.Text=$"已核验成片 · {duration} · {task.Detail} · 已按当前优先级接续其他待投稿集。";
        else
            status.Text=$"已核验成片 · {duration} · {task.Detail} · {task.Output}";
    }
}
