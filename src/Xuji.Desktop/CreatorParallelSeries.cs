using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    sealed class ParallelSeries(NativeAutoSlot grant,NativeSeriesTransfer transfer){
        internal readonly NativeAutoSlot Grant=grant;
        internal readonly NativeSeriesTransfer Transfer=transfer;
        internal readonly SeriesRefreshGate Refresh=new();
        internal readonly CancellationTokenSource Source=new();
        internal AutoQueuePanel.TransferObservation? Observation;
        internal bool Exclusive;
        internal Task Work=Task.CompletedTask;
        internal string State="checking",Message="核对原片和分段";
        internal string Label=>Transfer.Item.Title+" · "+Message;
        internal void Cancel(){
            try{Source.Cancel();}catch(Exception e)when(e is ObjectDisposedException or AggregateException){}
        }
    }
    ParallelSeries? parallelSeries;
    internal static bool UseSecondSeriesLane(NativeAutoSlot permit,CreatorQueueItem item,NativeSeriesTransfer? other){
        var turn=permit.PriorityTurn;
        return turn.Active&&turn.Allows(item)&&other is {Committing:false,Waiting:false}&&
            !other.Conflicts(item)&&long.TryParse(item.Collection,out var id)&&!permit.IsClaiming(id,item.Episode);
    }
    string ParallelSeriesLabel=>parallelSeries?.Label??"";
    void CancelParallelSeries()=>parallelSeries?.Cancel();
    void WakeSeries(ParallelSeries run){
        if(closed||slot!=run.Grant)return;
        renderReady=true;
        if(running==null&&!controlling)
            ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
    }
    // Capture the current queue selection on the UI thread, including an
    // unsaved choice. The sampler only needs the mode and the first P's frames.
    internal Func<VideoCoverFrame[],byte[]> CaptureParallelCover()=>CaptureSeriesCover(0);
    internal Func<VideoCoverFrame[],byte[]> CaptureSeriesCover(long collection){
        var mode=CoverFor(collection);
        return frames=>PostingPreferences.SelectFrame(frames,mode).Jpeg;
    }
    // Can start on a queue refresh or when a render finishes mid-upload.
    // A preparation lease is not a submission. Recheck it before claiming.
    void TryStartParallelSeries(NativeAutoSlot permit,NativeIdentity user,SeriesPartRequest request){
        if(parallelSeries!=null||closed||VerificationPending||slot!=permit||!permit.Continuous||!permit.PriorityTurn.Allows(request.Item)||
           request.Uid!=user.Uid||client is not {} active||!ReferenceEquals(active.Account,user)||
           flowOwner?.PreparingFlow!=true||CreatorProfile.Paused||uploadScopePaused||rights.SelectedIndex!=0||
           follow.IsChecked!=true||queue.RankingFailed||active.RefreshingDirectory||active.Directory is not {} data||
           EditCommitTurn.RequiresRefresh(DateTimeOffset.UtcNow-data.Captured)||!NativeRepairPlan.Complete(data)||
           tid.SelectedItem is not NativeCategory category||category!=permit.SelectedCategory||
           !permit.PreparedSeries.Has(request))return;
        var item=request.Item;
        PreparedSeriesParts? batch=null;
        NativeSeriesTransfer? staged=null;
        try{
            using var db=new Store(RuntimePaths.Database);
            if(!permit.AllowsNewUpload(user.Uid,data,item)||!AllowSeriesStart(db,user.Uid,item,out bool exclusive)||
               !permit.SameScope(db,user.Uid,DateTimeOffset.UtcNow)||db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)||
               db.ManualUploadPaused()||!request.Allowed(db,permit)||
               parallelEdit?.Row is {} edit&&edit.Collection==request.Collection&&edit.Episode==item.Episode)return;
            if(active.WorkflowSubmissionBlock(permit,item,category,item.Fresh?.Digest,out _) is {} reason)
                throw new InvalidDataException(reason);
            batch=permit.PreparedSeries.Take(request);
            if(batch==null)return;
            var selectCover=CaptureSeriesCover(request.Collection);
            ParallelSeries? owner=null;
            staged=permit.StageSeries(db,user.Uid,request,batch,category,()=>{
                _=Dispatcher.InvokeAsync(()=>{
                    if(owner==null||parallelSeries!=owner||closed||!owner.Transfer.Waiting)return;
                    owner.State="waitingCommit";
                    owner.Message="全部传完，正在等待提交前复核";
                    queue.MarkSeriesWaiting(owner.Observation);
                    WakeSeries(owner);
                });
            });
            var run=parallelSeries=owner=new ParallelSeries(permit,staged){Exclusive=exclusive};
            run.Observation=queue.BeginTransferObservation(user.Uid,item,staged);
            run.Work=ProcessParallelSeries(active,user,category,run,batch,selectCover);
            batch=null;
            staged=null;
        }catch(PrioritySelectionChangedException){
            renderReady=true;
        }catch(Exception error)when(error is not OutOfMemoryException){
            if(staged!=null)permit.EndSeries(staged);
            permit.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
            RecordSeriesFailure(item,error,"分 P 领取前核对");
        }finally{
            if(batch!=null&&!permit.PreparedSeries.Offer(batch))batch.Dispose();
        }
    }
    static void RecordSeriesFailure(CreatorQueueItem item,Exception error,string stage){
        try{
            using var db=new Store(RuntimePaths.Database);
            db.RecordCreatorIssue(new CreatorFlowIssue(stage,item.Fresh?.Subject??0,item.Episode),error,true);
        }catch(Exception logging)when(logging is not OutOfMemoryException){
            System.Diagnostics.Trace.TraceError("分 P 运行记录失败 "+logging.GetType().Name);
        }
    }
    internal static DateTimeOffset? DeferSeriesTransfer(Store db,NativeAutoSlot grant,CreatorQueueItem item,
        NativePost? receipt,Exception error,DateTimeOffset now){
        var recheck=NativeAutoSlot.RefusalRecheck(db,receipt);
        // A longer platform hold still applies. A confirmed 406 does not
        // also start the local transport retry, even at its exact deadline.
        if(receipt!=null&&db.PartRefusalUntil(receipt) is {} retry&&retry>now)
            grant.HoldEpisode(item.Collection,item.Episode,retry);
        if(receipt?.Stage=="提交待核")grant.HoldPendingSubmission(db,item.Collection,receipt);
        else if(recheck==null&&(receipt?.Aid is null or 0)){
            var retryAt=error is EpisodeSynopsisException?now.AddMinutes(10):now.AddMinutes(2);
            grant.HoldEpisode(item.Collection,item.Episode,retryAt);
            if(error is PreSubmitInterruption||NativeCreator.RecoverablePreSubmit(error))
                grant.RememberInterruptedTransfer(receipt,item,retryAt);
        }
        return recheck;
    }
    async Task ProcessParallelSeries(NativeCreator active,NativeIdentity user,NativeCategory category,
        ParallelSeries run,PreparedSeriesParts batch,Func<VideoCoverFrame[],byte[]> selectCover){
        await Task.Yield();
        var grant=run.Grant;
        var transfer=run.Transfer;
        var request=transfer.Request;
        var original=request.Item;
        var token=run.Source.Token;
        NativePost? observedReceipt=null;
        bool returned=false;
        bool Current()=>!closed&&parallelSeries==run&&client==active&&ReferenceEquals(active.Account,user)&&slot==grant;
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(!Current()||flowOwner?.PreparingFlow!=true||CreatorProfile.Paused||uploadScopePaused||
               rights.SelectedIndex!=0||follow.IsChecked!=true||VerificationPending||
               !grant.ValidAt(DateTimeOffset.UtcNow))
                throw new InvalidDataException("分 P 授权已变化，未继续投稿。");
            if(grant.SelectedCategory!=category||tid.SelectedItem as NativeCategory!=category||
               SeriesRefreshGate.ExactCategory(active.Categories,category)==null)
                throw new InvalidDataException("分 P 原授权分区已变化，未继续投稿。");
        }
        try{
            if(!await run.Refresh.WaitAsync(active,user,grant,category,token))throw new ReadDeferredException();
            Guard();
            var digest=transfer.Item.Parts![0].Sha256;
            // Never replace the ordinary foreground video's selected cover.
            var jpeg=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                if(!await batch.VerifyAsync(db,request,token).ConfigureAwait(false)||
                   db.ConfiguredEncoder() is not {} encoder)
                    throw new InvalidDataException("分 P 原片或成片校验已失效。");
                var file=transfer.Item.File;
                var seconds=await db.CoverProgrammeAsync(encoder,file,digest,token,null).ConfigureAwait(false);
                var frames=await VideoCoverFrames.SampleAsync(encoder,file,token,seconds).ConfigureAwait(false);
                return selectCover(frames);
            },token);
            if(!await run.Refresh.WaitAsync(active,user,grant,category,token))throw new ReadDeferredException();
            Guard();
            using(var db=new Store(RuntimePaths.Database)){
                if(!grant.SameScope(db,user.Uid,DateTimeOffset.UtcNow)||db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)||
                   SeriesPartRequest.For(db,user.Uid,original) is not {} current||!request.Same(current)||
                   !batch.Current(db)||active.RefreshingDirectory)
                    throw new InvalidDataException("分 P 授权、成片或账号目录变化，等待复核。");
            }
            var submission=transfer.Item with{ContinuousReview=(grant,grant.AcceptedThisRun)};
            var command=active.PrepareSubmission(submission,category,digest,true,"");
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            var progress=new Progress<NativeProgress>(p=>{
                if(!Current()||token.IsCancellationRequested||transfer.Waiting||transfer.Committing)return;
                queue.ObserveTransferProgress(run.Observation,p);
                if(p.NewBytes>0)run.State="transmitting";
                run.Message=DescribeTransfer(p,elapsed.Elapsed).Label;
                if(running==null&&!controlling)automaticHint.Text=flowHint.Text=run.Label;
            });
            Guard();
            batch.HandOff();
            var post=await Task.Run(()=>command.SubmitAsync(RuntimePaths.Database,progress,token,jpeg),token);
            if(!Current())return;
            observedReceipt=post;
            using(var db=new Store(RuntimePaths.Database))grant.FinishSeries(db,transfer,post);
            acceptedThisSession.Add(post.Aid);
            lastAccepted=NativeReceiptView.From(post,active.Directory);
            result.Text=$"分 P 稿已受理 · {post.Title} · {post.Bvid}";
            queue.ShowReceipt(lastAccepted);
            Handoff($"分 P 稿已受理 · {post.Title} · 继续排片和独立回查。");
        }catch(ReadDeferredException){
            if(Current()){
                fullReadRequired=true;
                // Only unclaimed, still-pinned files can return to the original grant's empty buffer.
                // The next dispatch rechecks the directory, source, permissions and all file proofs.
                if(!token.IsCancellationRequested&&grant.ValidAt(DateTimeOffset.UtcNow)&&grant.SelectedCategory==category&&
                   !CreatorProfile.Paused&&!uploadScopePaused&&rights.SelectedIndex==0&&follow.IsChecked==true&&
                   flowOwner?.PreparingFlow==true)
                    returned=grant.PreparedSeries.Offer(batch);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){
            if(Current())fullReadRequired=true;
        }catch(Exception error)when(error is not OutOfMemoryException){
            if(!Current())return;
            try{
                using var db=new Store(RuntimePaths.Database);
                var now=DateTimeOffset.UtcNow;
                var receipt=db.NativePosts(user.Uid).SingleOrDefault(x=>x.Collection==request.Collection&&x.Episode==original.Episode);
                observedReceipt??=receipt;
                bool uncertain=receipt?.Stage=="提交待核";
                bool restriction=error is UploadQuotaWaitException||IsPostingOnlyLimit(error);
                if(restriction)RememberPostingLimit(db,user.Uid,error);
                else if(error is NativePreuploadWait wait){
                    if(wait.EpisodeOnly)grant.HoldEpisode(original.Collection,original.Episode,wait.Until);
                    else preuploadUntil=wait.Until;
                }
                else if(error is NativeTransferException{PreuploadRefused406:true} refusal)
                    preuploadUntil=db.HoldPreupload(user.Uid,now,refusal.RetryAfter);
                else if(WaitForPlatform(error))return;
                else if(NativeCreator.NeedsLogin(error)||NativeCreator.RequiresPause(error)){
                    if(NativeCreator.RequiresPause(error))try{profile.Pause();}catch(IOException){}
                    StopAutomaticRun("登录失效或平台要求暂停，已停止投稿。");
                    return;
                }
                if(error is SeriesPostingStopped)grant.DropStoppedShows(db,user.Uid,now);
                fullReadRequired|=receipt!=null||error is PreSubmitInterruption{RequiresDirectoryRefresh:true};
                if(DeferSeriesTransfer(db,grant,transfer.Item,receipt,error,now) is {} due)
                    ScheduleUnsubmittedCheck(grant,receipt,due);
                RecordSeriesFailure(original,error,uncertain?"分 P 提交结果待核":"分 P 预检或传输中断");
                if(run.Transfer.Committing)Handoff(original.Title+(uncertain?
                    " · 分 P 已登记提交，先查回执，不重复投稿。":" · 分 P 暂缓，继续核对其他任务。"));
            }catch(Exception failure)when(failure is not OutOfMemoryException){
                RecordSeriesFailure(original,failure,"分 P 中断回查");
                StopAutomaticRun("无法核实分 P 的当前占位或平台限制，已停止任务。");
            }
        }finally{
            grant.EndSeries(transfer);
            queue.EndTransferObservation(run.Observation,observedReceipt,checkMissing:token.IsCancellationRequested);
            if(!returned)batch.Dispose();
            if(parallelSeries==run)parallelSeries=null;
            run.Source.Dispose();
            WakeSeries(run);
            RefreshAfterTransferExit();
        }
    }
    // Only called from the single foreground account dispatcher. Never
    // await a file transfer here, only its guarded final check and POST.
    async Task<bool> CommitReadySeries(ParallelSeries run,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(run.Source.IsCancellationRequested||run.Grant!=slot||run!=parallelSeries||
           run.Grant.SelectedCategory!=tid.SelectedItem as NativeCategory||
           !run.Grant.AllowSeriesCommit(run.Transfer))return false;
        run.State="submitting";
        queue.MarkSeriesSubmitting(run.Observation);
        run.Message="复核原片、账号、回执和合集并提交";
        using var cancel=ct.Register(run.Cancel);
        await run.Work;
        ct.ThrowIfCancellationRequested();
        if(slot==run.Grant&&autoState=="checking")autoState="waiting";
        return true;
    }
}
