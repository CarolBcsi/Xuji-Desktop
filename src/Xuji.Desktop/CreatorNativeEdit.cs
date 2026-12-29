using Xuji.Core;
using System.IO;
using System.Windows.Threading;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    internal static void CheckEditUi(Dispatcher dispatcher,Action check,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(dispatcher.HasShutdownStarted||dispatcher.HasShutdownFinished)
            throw new IOException("工作台正在关闭，未继续编辑。");
        if(dispatcher.CheckAccess()){check();return;}
        var operation=dispatcher.InvokeAsync(check,DispatcherPriority.Send,ct);
        try{operation.Task.WaitAsync(TimeSpan.FromSeconds(8),ct).GetAwaiter().GetResult();}
        catch(Exception error)when(error is TimeoutException or OperationCanceledException){
            operation.Abort();
            ct.ThrowIfCancellationRequested();
            throw new IOException("无法及时复核工作台授权，未继续编辑。",error);
        }
    }
    readonly Dictionary<long,DateTimeOffset> editReadAfter=new();
    string editTransferTitle="";
    NativeReview? foregroundEdit;
    async Task ReadPendingEdit(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CancellationToken ct,
        CreatorQueueItem? transferring=null){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var row=db.NativeReviews(user.Uid).Where(r=>r.PendingEdit!=null&&grant.CoversEpisode(r.Collection,r.Episode)&&
            (transferring==null||r.Aid!=transferring.Revision?.Aid&&
             (r.Collection.ToString()!=transferring.Collection||r.Episode!=transferring.Episode))&&
            editReadAfter.GetValueOrDefault(r.Aid)<=now)
            .OrderByDescending(r=>r.PendingEdit!.Accepted&&now-r.PendingEdit.Sent<TimeSpan.FromMinutes(5))
            .ThenBy(r=>editReadAfter.GetValueOrDefault(r.Aid)).ThenByDescending(r=>r.PendingEdit!.Sent).FirstOrDefault();
        if(row==null){
            await ReadHistoricalEdit(active,user,grant,ct,transferring);
            return;
        }
        editReadAfter[row.Aid]=now+row.PendingEdit!.ReadInterval(now);
        var post=db.NativePosts(user.Uid).SingleOrDefault(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title);
        if(post==null)return;
        try{
            var read=await active.ReadPendingArchiveAsync(post with{Title=row.SubmittedTitle},row.PendingEdit!,ct);
            CheckTargetScope(active,user,grant,ct);
            if(db.RestoreRejectedPayload(post,row,read,active.Directory)){
                editReadAfter.Remove(row.Aid);
                trafficDeferred.Remove((row.Uid,row.Aid));
                UpdateReviews(db,user.Uid);
                return;
            }
            if(!db.MatchOriginalEdit(post,row,read)){
                ObservePendingProcessing(active,user,grant,post,row.PendingEdit!,read,ct);
                return;
            }
            if(row.Restricted&&row.PendingEdit is {} accepted){
                var due=accepted.Sent+NativeTrafficEdit.Delay;
                if(trafficReadAt==null||due<trafficReadAt)trafficReadAt=due;
            }
            editReadAfter.Remove(row.Aid);
            reviewNotBefore.Remove(row.Aid);
            changedCollections.Add(row.Collection);
            reviewNote.Text=$"{row.Title} · 平台已回读原稿的新视频。";
            UpdateReviews(db,user.Uid);
        }catch(Exception error)when(!ct.IsCancellationRequested&&ReadTrouble(error)){
            db.RecordCreatorIssue(new CreatorFlowIssue("回读原稿编辑",0,row.Episode),error,true);
        }
    }

    async Task<NativeEditOutcome> RunOriginalEdit(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        NativePost post,NativeReview row,CreatorDirectory directory,CreatorQueueItem item,CancellationToken ct,
        NativeArchiveReadback? draft=null,ParallelEdit? parallel=null){
        using var db=new Store(RuntimePaths.Database);
        if(row.NewSplitSubmission)throw new InvalidDataException("已退回的分 P 通过新稿提交，不编辑原稿。");
        NativeReview? sent=null;
        var original=draft==null?row:row with{Edit=null};
        void CheckUi(){
            ct.ThrowIfCancellationRequested();
            if(closed||client!=active||active.Account!=user||slot!=grant||
                (parallel==null?active.Directory!=directory:parallelEdit!=parallel||
                    active.Directory==null&&(!active.RefreshingDirectory||parallel.Turn.Committing))||
                flowOwner?.PreparingFlow!=true||CreatorProfile.Paused||rights.SelectedIndex!=0||follow.IsChecked!=true||
                !grant.ValidAt(DateTimeOffset.UtcNow)||!grant.AllowsReview(row))
                throw new InvalidDataException("编辑期间账号或授权发生变化。");
        }
        void Check(){
            ct.ThrowIfCancellationRequested();
            if(row.SingleSplit==null)db.RequireSeriesOpen(user.Uid,row.Collection);
            // Later parts can arrive on a worker continuation. Never read
            // WPF controls there or wait indefinitely for a closing window.
            CheckEditUi(Dispatcher,CheckUi,ct);
        }
        void Verify(){
            Check();
            NativePreuploadGate.Check(db,user.Uid);
            if(!grant.SameScope(db,user.Uid,DateTimeOffset.UtcNow)||!grant.AllowsReview(row)||!db.NativePosts(user.Uid).Contains(post)||
               !db.NativeReviews(user.Uid).Contains(original)||!db.CurrentRevisionMode(row)||
               row.SeriesRound!=null&&!db.AuthorizedSeriesRevision(row)||
               db.ProtectedForCleanup(user.Uid).Contains(post.Aid)||
               db.PostingHoldActive(user.Uid,DateTimeOffset.UtcNow)||
               db.ManualUploadQueue(user.Uid).Any(x=>x.Removed&&x.Collection==item.Collection&&x.Episode==item.Episode))
                throw new InvalidDataException("本集权限或回执发生变化，未提交编辑。");
        }
        bool started=false,finished=false;
        var progress=new Progress<NativeProgress>(value=>{
            if(finished||sent!=null)return;
            if(parallel!=null){
                if(closed||parallelEdit!=parallel||slot!=grant||ct.IsCancellationRequested||parallel.Turn.Waiting||parallel.Turn.Committing)return;
                if(value.Total>0&&value.Bytes>0){
                    parallel.State="transmitting";
                    queue.SetEditActivity(row,"transmitting");
                    parallel.Message=$"{(double)value.Bytes/value.Total:P0}";
                }else parallel.Message=value.Step;
                return;
            }
            if(closed||running?.Token!=ct||slot!=grant)return;
            if(row.Split!=null)splitUploading=value.Step;
            status.Text=flowHint.Text=$"{row.Title} · {value.Step}";
            if(value.Total>0&&value.Bytes>0){
                autoState="transferring";
                if(!started){
                    started=true;
                    queue.SetEditActivity(row,"transmitting");
                    BeginParallelReview(grant,user,item);
                }
                bar.IsIndeterminate=false;bar.Value=(double)value.Bytes/value.Total;
            }
        });
        if(parallel==null)step=new("核实原稿编辑权限",0,row.Episode);
        try{
            Verify();
            if(parallel==null){foregroundEdit=row;editTransferTitle=row.Title;}
            queue.SetEditActivity(row,"checking");
            grant.BeginReviewedCheck(item);
            using var reviewedInput=db.PinReviewedInput(row);
            await db.RequirePublishQualityAsync(item,ct);
            Verify();
            async Task<(NativeEditOutcome Outcome,long NewCid)> Send(CancellationToken token){
                // The parallel review task may throw while its monitor unwinds.
                // Only this request may record or cancel its own reservation.
                (NativeEditOutcome Outcome,long NewCid) reply;
                try{
                    void Register(long cid,long originalCid){
                        Verify();
                        queue.SetEditActivity(row,"submitting");
                        sent=draft==null?db.BeginOriginalEdit(post,row,cid,originalCid):
                            db.BeginStagedEdit(post,original,row,draft,active.Directory!,grant,cid,originalCid);
                    }
                    void RegisterParts(long[] cids,long originalCid,long[]? before){
                        Verify();
                        if(!grant.Includes(item)||row.SingleSplit!=null&&!db.SingleSplitAuthorized(user.Uid,row))
                            throw new InvalidDataException("原稿分 P 授权已变化，未提交。");
                        queue.SetEditActivity(row,"submitting");
                        sent=db.BeginOriginalEdit(post,row,cids[0],originalCid,cids,before);
                    }
                    var parts=row.Split==null?null:new NativeCreator.SplitEdit(db,item,(ids,old)=>RegisterParts(ids,old,null)){
                        RegisterSeries=(ids,old)=>RegisterParts(ids,old[0],old)
                    };
                    reply=await active.EditOriginalAsync(post,row,Check,progress,token,parts==null?Register:null,
                        code=>db.NoteOriginalDecision(sent??original,code),
                    parallel==null?null:token=>AwaitEditTurn(parallel,token),splitEdit:parts,
                    checkSeries:row.SingleSplit==null?token=>active.CheckSeriesBeforeCommit(db,user.Uid,row.Collection,row.Episode,token):null,
                    preuploadStore:db,reviewedDenial:(detail,code,permission)=>{
                        Verify();
                        grant.RecordReviewedDenial(item,detail,code,permission);
                    });
                }catch(Exception error)when(sent!=null){
                    bool refusal=NativeCreator.NeedsLogin(error)||NativeCreator.DailyQuotaReached(error)||
                        NativeCreator.SubmissionFrequencyRestricted(error);
                    if(!refusal||!db.CancelRejectedOriginalEdit(sent,error))db.RecordInterruptedEdit(sent,error);
                    throw;
                }
                if(sent!=null)db.FinishOriginalEdit(sent,reply.Outcome);
                if(row.ReviewedRestart&&reply.Outcome==NativeEditOutcome.Unavailable&&!grant.HasReviewedDenial(item))
                    return (NativeEditOutcome.NeedsAttention,0);
                return reply;
            }
            var edited=parallel!=null?await Send(ct):await TransferWithReviews(active,user,grant,item,Send,ct);
            return edited.Outcome;
        }catch(NativePreuploadWait wait)when(sent==null&&wait.Uid==user.Uid){
            ct.ThrowIfCancellationRequested();
            if(!closed&&slot==grant&&client==active&&ReferenceEquals(active.Account,user)){
                if(wait.EpisodeOnly){
                    grant.HoldEpisode(item.Collection,item.Episode,wait.Until);
                    trafficDeferred[(user.Uid,row.Aid)]=wait.Until;
                }else preuploadUntil=wait.Until;
            }
            if(wait.InnerException is {} refusal)
                db.RecordCreatorIssue(new CreatorFlowIssue(parallel==null?"原稿编辑预上传":"并行原稿编辑预上传",0,row.Episode),refusal,true);
            return NativeEditOutcome.NeedsAttention;
        }catch(Exception ex)when(NativeCreator.DailyQuotaReached(ex)||NativeCreator.SubmissionFrequencyRestricted(ex)||NativeCreator.NeedsLogin(ex)){
            if(sent==null&&draft==null&&row.Edit?.Phase==NativeTrafficEdit.Editing)db.RecordTrafficOutcome(row,NativeEditOutcome.NeedsAttention);
            if(NativeCreator.DailyQuotaReached(ex))
                throw new UploadQuotaWaitException(user.Uid,db.StartUploadQuota(user.Uid,DateTimeOffset.UtcNow,ex),ex);
            throw;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&!NativeCreator.SubmissionFrequencyRestricted(ex)&&!NativeCreator.RequiresPause(ex)&&(ReadTrouble(ex)||ex is IOException)){
            if(parallel==null)RecordIssue(ex,true);
            else db.RecordCreatorIssue(new CreatorFlowIssue("并行原稿编辑",0,row.Episode),ex,true);
            return sent==null?NativeEditOutcome.NeedsAttention:NativeEditOutcome.Unconfirmed;
        }finally{
            finished=true;
            if(parallel==null){editTransferTitle="";foregroundEdit=null;splitUploading="";}
            queue.EndEditActivity(row);
        }
    }

    // false authorizes only the ordinary, separately verified replacement path.
    async Task<bool> TryOriginalEdit(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorQueueItem item,CancellationToken ct){
        if(item.Revision is not {CanSubmitRevision:true} row||
            row.Action==NativeReview.ReplacedAction&&row.Split==null&&!row.ReviewedRestart||
            active.Directory is not {} directory||row.Reason=="用户确认退回后已移除")return false;
        using var db=new Store(RuntimePaths.Database);
        if(db.NativePosts(user.Uid).Where(p=>p.Aid==row.Aid||p.Bvid==row.Bvid||
                p.Collection==row.Collection&&p.Episode==row.Episode).ToArray() is not [var post]||
            post.Uid!=row.Uid||post.Aid!=row.Aid||post.Bvid!=row.Bvid||post.Title!=row.Title||
            post.Collection!=row.Collection||post.Episode!=row.Episode||!db.CurrentRevisionMode(row)){
            fullReadRequired=true;
            grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
            Handoff($"{row.Title} · 原稿或投稿方式变化，先回查本集，其他任务继续。");
            return true;
        }
        if(!db.EligibleReview(row,directory)||!grant.Includes(item)||NativeReview.SubmissionForbidden(row.Reason)){
            Handoff("本集的原稿状态已更新，正在重新排片。");
            return true;
        }
        if(row.NewSplitSubmission){
            grant.BeginSplitCheck();
            bool Current()=>!closed&&!ct.IsCancellationRequested&&ReferenceEquals(client,active)&&
                ReferenceEquals(active.Account,user)&&ReferenceEquals(active.Directory,directory)&&
                ReferenceEquals(slot,grant)&&ReferenceEquals(queue.Current,item)&&grant.Includes(item)&&
                !CreatorProfile.Paused&&grant.ValidAt(DateTimeOffset.UtcNow)&&grant.AllowsReview(row);
            SplitReturnRead? read=null;
            try{read=await active.ReadSplitReturnAsync(db,post,row,directory,Current,ct);}
            catch(Exception e)when(!ct.IsCancellationRequested&&!NativeCreator.VerificationRequired(e)&&ReadTrouble(e)){
                db.RecordCreatorIssue(new CreatorFlowIssue("核对分 P 原稿",0,row.Episode),e,true);
            }
            if(read==null||!Current()){
                grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(2));
                UpdateReviews(db,user.Uid);
                Handoff($"{row.Title} · 原分 P 或退回要求尚未核准，保留成片和原档位，稍后再查。");
                return true;
            }
            grant.AllowSplitSubmission(item,read);
            status.Text=$"{row.Title} · 已核对原分 P，按{NativeSeriesRound.LevelName(row.NextAttempt)}另投一条新稿，原稿不变。";
            return false;
        }
        var outcome=await RunOriginalEdit(active,user,grant,post,row,directory,item,ct);
        if(outcome==NativeEditOutcome.Unavailable&&row.WebOrigin!=null){
            grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(30));
            Handoff($"{row.Title} · 平台未开放原稿编辑，保留原稿及创作声明，不按自制另投。");
            return true;
        }
        if(outcome==NativeEditOutcome.Unavailable){
            grant.ConfirmEditUnavailable(item);
            status.Text=$"{row.Title} · 平台确认原稿不可编辑，按{(row.Split==null?row.Action:"分 P 方案")}核验新稿。";
            return false;
        }
        if(outcome==NativeEditOutcome.NeedsAttention){
            if(db.PreuploadUntil(user.Uid,DateTimeOffset.UtcNow) is {} due){
                Handoff(PreuploadLabel(due));
                return true;
            }
            if(db.PartRefusalUntil(post) is {} retry&&retry>DateTimeOffset.UtcNow){
                grant.HoldEpisode(item.Collection,item.Episode,retry);
                Handoff($"{row.Title} · 本集申请上传地址返回 406，{retry.ToLocalTime():HH:mm:ss} 后复核，继续其他稿。");
                return true;
            }
            grant.HoldEpisode(item.Collection,item.Episode,DateTimeOffset.UtcNow.AddMinutes(5));
            Handoff($"{row.Title} · 暂时无法核实编辑条件，5 分钟后仅重查本集。");
        }else{
            Handoff($"{row.Title} · "+(outcome==NativeEditOutcome.Submitted?"已受理编辑":"编辑回执未确认")+"，定点回查视频编号，继续其他集。");
        }
        return true;
    }
}
