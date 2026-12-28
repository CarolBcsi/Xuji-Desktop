using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

// Only the normal account dispatcher is allowed to release the final write.
// The staged file stays private to this run and has no submission receipt yet.
internal sealed class EditCommitTurn {
    internal static bool RequiresRefresh(TimeSpan age)=>age<TimeSpan.Zero||age>=TimeSpan.FromMinutes(38);
    readonly TaskCompletionSource turn=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Waiting {get;private set;}
    public bool Committing=>turn.Task.IsCompletedSuccessfully;
    public async Task WaitAsync(Action ready,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(Waiting||Committing)throw new InvalidOperationException("本次编辑已排队。");
        Waiting=true;
        try {
            ready();
            // Allow one slow foreground transfer and the following full read.
            // A timeout never releases the POST or extends the account grant.
            await turn.Task.WaitAsync(TimeSpan.FromMinutes(45),ct);
            ct.ThrowIfCancellationRequested();
        }finally{Waiting=false;}
    }
    public bool Release()=>Waiting&&turn.TrySetResult();
}

public sealed partial class CreatorWorkspace {
    sealed class ParallelEdit(CreatorQueueItem? primary,NativeAutoSlot grant,long targetAid=0):IDisposable{
        public readonly CreatorQueueItem? Primary=primary;
        public readonly long TargetAid=targetAid;
        public readonly NativeAutoSlot Grant=grant;
        public readonly CancellationTokenSource Source=new();
        public readonly EditCommitTurn Turn=new();
        public Task Work=Task.CompletedTask;
        public NativeReview? Row;
        public string State="checking",Message="核对待修订稿件";
        public void Dispose()=>Source.Dispose();
    }
    ParallelEdit? parallelEdit;
    string parallelEditResult="";
    string ParallelEditLabel=>parallelEdit?.Row is {} row?
        $" · 修订 {row.Title} · {parallelEdit.Message}":"";
    void CancelParallelEdit(){
        try{parallelEdit?.Source.Cancel();}catch(AggregateException){}
    }

    internal static bool CanStageTrafficEdit(NativeReview candidate)=>
        candidate is {Restricted:true,CanEdit:true,Action:NativeReview.First,Edit:null,PendingEdit:null,Aid:>0}&&
        candidate.Output.Length>0&&candidate.Digest.Length==64&&!NativeReview.SubmissionForbidden(candidate.Reason);

    internal static bool CanEditBeside(CreatorQueueItem primary,NativeReview candidate)=>
        primary.Revision==null&&CanStageTrafficEdit(candidate)&&primary.Title!=candidate.Title&&
        !(primary.Collection==candidate.Collection.ToString()&&primary.Episode==candidate.Episode);

    // The ready queue may be empty when a replacement starts. Stage that
    // exact edit independently so a later worker completion can take the
    // ordinary upload lane. Only the account dispatcher may release its POST.
    bool StageWhileWaiting(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,NativeReview row){
        if(closed||VerificationPending||slot!=grant||grant!=cleanupGrant||!grant.Continuous||parallelEdit!=null||
            queue.Current!=null||!CanStageTrafficEdit(row)||flowOwner?.PreparingFlow!=true||CreatorProfile.Paused||
            client!=active||active.Account!=user||active.Directory!=directory||!grant.ValidAt(DateTimeOffset.UtcNow))return false;
        var run=parallelEdit=new ParallelEdit(null,grant,row.Aid){Row=row};
        autoState="waiting";
        status.Text=automaticHint.Text="正在后台修订原稿，普通投稿队列可继续接收成片。";
        run.Work=ProcessParallelEdit(active,user,grant,directory,run);
        return true;
    }

    void BeginParallelEdit(NativeAutoSlot grant,NativeIdentity user,CreatorQueueItem primary){
        if(closed||VerificationPending||parallelEdit!=null||slot!=grant||grant!=cleanupGrant||!grant.Continuous||
           primary.Revision!=null||flowOwner?.PreparingFlow!=true||CreatorProfile.Paused||
           client is not {} active||active.Account!=user||active.Directory is not {} directory||
           !grant.ValidAt(DateTimeOffset.UtcNow)||autoState!="transferring")return;
        var run=parallelEdit=new ParallelEdit(primary,grant);
        run.Work=ProcessParallelEdit(active,user,grant,directory,run);
    }

    async Task ProcessParallelEdit(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,ParallelEdit run){
        var token=run.Source.Token;
        bool Current()=>!closed&&ReferenceEquals(client,active)&&active.Account==user&&
            slot==grant&&parallelEdit==run&&!token.IsCancellationRequested;
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(!Current()||!grant.ValidAt(DateTimeOffset.UtcNow)||flowOwner?.PreparingFlow!=true||
               rights.SelectedIndex!=0||follow.IsChecked!=true||CreatorProfile.Paused)
                throw new InvalidDataException("账号或全流程范围发生变化，取消本次并行编辑。");
        }
        try{
            await Task.Yield();
            Guard();
            using(var db=new Store(RuntimePaths.Database)){
                if(db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)||!grant.SameScope(db,user.Uid,DateTimeOffset.UtcNow))return;
            }
            await PrepareTraffic(active,user,directory,grant,Guard,token,run);
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException){
            if(!Current())return;
            // A login or platform-wide challenge must also stop the foreground
            // job. A target-specific failure never cancels another episode.
            if(error is UploadQuotaWaitException||NativeCreator.DailyQuotaReached(error)||NativeCreator.SubmissionFrequencyRestricted(error)){
                // A submission-only gate also carries the generic hold flag.
                // Its commit owner handles the response. Never pause the profile.
                if(run.Turn.Committing)throw;
                using var limits=new Store(RuntimePaths.Database);
                RememberPostingLimit(limits,user.Uid,error);
                parallelEditResult="投稿额度或频率受限，保留修订成片，下载和回查继续。";
                return;
            }
            if(WaitForPlatform(error))return;
            if(NativeCreator.RequiresPause(error)||NativeCreator.NeedsLogin(error)){
                if(NativeCreator.RequiresPause(error))try{profile.Pause();}catch(IOException){}
                StopAutomaticRun("账号登录已失效或平台要求暂停，已停止提交。");
                return;
            }
            if(run.Row is {} row)
                trafficDeferred[(row.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(2);
            try{
                using var db=new Store(RuntimePaths.Database);
                if(error is NativeTransferException {PreuploadRefused406:true} refusal)
                    preuploadUntil=db.HoldPreupload(user.Uid,DateTimeOffset.UtcNow,refusal.RetryAfter);
                db.RecordCreatorIssue(new CreatorFlowIssue("并行原稿编辑",0,run.Row?.Episode??0),error,true);
            }catch(Exception logging)when(logging is not OutOfMemoryException){
                System.Diagnostics.Trace.TraceError("并行编辑记录失败 "+logging.GetType().Name);
            }
            parallelEditResult="本次修订未确认，保留原稿和成片，下一轮先回查。";
        }finally{
            if(parallelEdit==run)parallelEdit=null;
            run.Dispose();
        }
    }
    Task AwaitEditTurn(ParallelEdit edit,CancellationToken ct)=>edit.Turn.WaitAsync(()=>{
        edit.State="waitingCommit";
        edit.Message="传输完成，等待回查后提交";
        if(edit.Row is {} row)queue.SetEditActivity(row,edit.State);
        if(!closed&&slot==edit.Grant){
            // Do not let a receipt deadline delay a staged edit's commit.
            renderReady=true;
            if(running==null&&!controlling)
                ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
        }
    },ct);

    // Called inside TryAutoSubmit and its exclusive account lease. Do not
    // await the binary transfer here. Only wait for the final bounded POST.
    async Task CommitReadyEdit(NativeAutoSlot grant,CancellationToken ct){
        if(parallelEdit is not {} run||run.Grant!=grant||!run.Turn.Waiting)return;
        ct.ThrowIfCancellationRequested();
        if(run.Source.IsCancellationRequested||!run.Turn.Release())return;
        run.State="submitting";
        run.Message="核对原稿并提交";
        if(run.Row is {} row)queue.SetEditActivity(row,run.State);
        using var reg=ct.Register(static state=>{try{((CancellationTokenSource)state!).Cancel();}catch(ObjectDisposedException){}},run.Source);
        await run.Work;
        ct.ThrowIfCancellationRequested();
    }
}
