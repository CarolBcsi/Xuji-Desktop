using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Owned by one foreground transfer on the dispatcher. Waking a read is
    // separate from changing the foreground queue or the submission grant.
    internal sealed class PriorityReadClock(CreatorQueueItem row):IDisposable {
        readonly SemaphoreSlim signal=new(0,1);
        bool received;
        UploadPriorityTurn? selection;
        DateTimeOffset? checkedThrough,next,backoff;
        internal void Wake(){
            if(signal.CurrentCount==0)signal.Release();
        }
        internal void Started(CreatorQueueItem current){
            if(!received&&ReferenceEquals(current,row)){received=true;Wake();}
        }
        internal Task Wait(TimeSpan delay,CancellationToken ct)=>signal.WaitAsync(delay,ct);
        internal TimeSpan Delay(UploadPriorityTurn turn,DateTimeOffset now,DateTimeOffset? priority,
            DateTimeOffset? snapshot,DateTimeOffset? barrier){
            if(!ReferenceEquals(selection,turn)){
                selection=turn;
                checkedThrough=next=null;
            }
            var idle=TimeSpan.FromMinutes(5);
            if(!received||!turn.Active)return idle;
            DateTimeOffset? first=null;
            void Consider(DateTimeOffset? value){
                if(value is {} due&&!(due<=checkedThrough)&&(first==null||due<first))first=due;
            }
            Consider(priority);Consider(snapshot);Consider(next);
            if(first==null)return idle;
            if(barrier>first)first=barrier;
            if(backoff>first)first=backoff;
            var span=first.Value-now;
            return span<=TimeSpan.Zero?TimeSpan.Zero:span<idle?span:idle;
        }
        internal void Checked(DateTimeOffset started,DateTimeOffset? nextAt){
            checkedThrough=started;
            next=nextAt;
            backoff=null;
        }
        internal void Failed(DateTimeOffset now)=>backoff=now.AddMinutes(2);
        public void Dispose()=>signal.Dispose();
    }

    PriorityReadClock? priorityReadClock;
    string priorityReadLabel="";
    bool recheckSeriesFirst;

    async Task WatchPriorityDuringUpload(NativeCreator active,NativeIdentity owner,NativeAutoSlot grant,
        CreatorQueueItem row,NativeCreator.TransferMembership session,PriorityReadClock clock,CancellationToken ct){
        bool Current()=>!closed&&client==active&&slot==grant&&ReferenceEquals(active.Account,owner)&&
            session.Current&&!ct.IsCancellationRequested&&ReferenceEquals(priorityReadClock,clock);
        bool Allowed()=>Current()&&!VerificationPending&&!CreatorProfile.Paused&&!uploadScopePaused&&
            !active.RefreshingDirectory&&!queue.RankingFailed&&flowOwner?.PreparingFlow==true&&
            follow.IsChecked==true&&rights.SelectedIndex==0&&tid.SelectedItem is NativeCategory category&&
            category==grant.SelectedCategory&&grant.ValidAt(DateTimeOffset.UtcNow)&&!(ReadBarrier>DateTimeOffset.UtcNow);
        while(Current()){
            var turn=grant.PriorityTurn;
            var now=DateTimeOffset.UtcNow;
            var delay=clock.Delay(turn,now,PriorityRecheck,nextPartSnapshot,ReadBarrier);
            if(delay>TimeSpan.Zero||!Allowed()){
                await clock.Wait(delay>TimeSpan.Zero?delay:TimeSpan.FromSeconds(15),ct);
                continue;
            }
            try{
                using var request=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token=request.Token;
                priorityReadLabel=" · 正在复核优先分 P 的提交前断点";
                var task=Task.Run(async ()=>{
                    var released=await session.RecheckPriorityPartsAsync(RuntimePaths.Database,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    using var db=new Store(RuntimePaths.Database);
                    return (released,db.NextPartRecheck(owner.Uid,now));
                },token);
                // A change of account, selection or platform gate invalidates
                // the private proof. The transfer's final check also seals it.
                while(!task.IsCompleted){
                    if(await Task.WhenAny(task,Task.Delay(1000,token))==task)break;
                    if(!Allowed()||!ReferenceEquals(turn,grant.PriorityTurn)){request.Cancel();break;}
                }
                var (count,next)=await task;
                if(!Current())return;
                if(token.IsCancellationRequested||!ReferenceEquals(turn,grant.PriorityTurn))continue;
                clock.Checked(now,next);
                if(count==0)continue;
                fullReadRequired=renderReady=true;
                if(!Allowed())continue;
                // Only rebuild the local candidates. No private response may
                // be published as the active directory, or authorize a POST.
                supersededRenderPlan=queue.NativePlan;
                refreshSeriesPreparation=recheckSeriesFirst=true;
                reviewNote.Text=$"已确认 {count} 集优先分 P 未提交，正在检查原片和断点。";
                BeginParallelReview(grant,owner,row);
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception ex)when(!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&
                !IsPostingOnlyLimit(ex)&&ex is not OutOfMemoryException){
                if(!Current())return;
                clock.Failed(DateTimeOffset.UtcNow);
                fullReadRequired=true;
                try{
                    using var db=new Store(RuntimePaths.Database);
                    db.RecordCreatorIssue(new CreatorFlowIssue("传输期间复核优先分 P"),ex,true);
                }catch(Exception log)when(log is not OutOfMemoryException){
                    System.Diagnostics.Trace.TraceError($"优先复核 {ex.GetType().Name}，事件记录 {log.GetType().Name}");
                }
                reviewNote.Text="优先分 P 复核暂缓，保留原有回执和正在传输的稿件。";
            }finally{
                if(ReferenceEquals(priorityReadClock,clock))priorityReadLabel="";
            }
        }
    }
}
