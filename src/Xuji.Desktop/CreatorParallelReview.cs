using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    bool renderReady;
    CancellationTokenSource? concurrentRender;
    sealed class RenderWork(RenderLane lane){
        internal readonly RenderLane Lane=lane;
        internal bool Split=>Lane==RenderLane.Split;
        internal string Episode="",Status="正在匹配下一集的原片、回执与成片。";
        internal bool Encoding;
        internal LocalQueueEntry? Local;
        internal RenderTarget? Target;
    }
    internal readonly record struct RenderTarget(long Collection,int Episode,string Source,string Output){
        static bool Same(string a,string b)=>a.Length!=0&&b.Length!=0&&
            string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        internal bool Conflicts(RenderTarget other)=>
            Collection==other.Collection&&Episode==other.Episode||Same(Output,other.Output)||
                Same(Source,other.Output)||Same(Output,other.Source);
        internal bool InUse(CreatorQueueItem? item){
            var output=Output;
            return item!=null&&(UploadingEpisode(item,Collection,Episode)||Same(output,item.File)||
                item.PartOrigins?.Any(x=>Same(output,x.File))==true);
        }
    }
    internal static bool ExtendedPreparation(NativeReview row)=>row.Action is NativeReview.First or NativeReview.Second||row.Split!=null;
    internal static bool ExtendedPreparation(LocalQueueEntry task)=>task.Traffic!=null;
    internal static bool PreferLocalRender(UploadPriorityOrder order,PriorityMode priority,LocalQueueEntry task,
        NativeReview review,bool selected){
        int local=order.Rank(task.Collection,task.Raw.Episode);
        int edit=order.Rank(review.Collection,review.Episode);
        return local<edit||local==edit&&!selected&&DispatchSettings.Rank(priority,task.Kind)<=
            DispatchSettings.Rank(priority,review.Restricted?"流量受影响":"补档");
    }
    internal static bool UploadingEpisode(CreatorQueueItem? uploading,long collection,int episode)=>
        uploading!=null&&uploading.Collection==collection.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
        (uploading.Episode==episode||uploading.PartOrigins?.Any(p=>p.Episode==episode)==true);
    internal static bool CanPrepareBeside(RenderTarget candidate,RenderTarget? other,bool worker,bool split)=>
        (worker?1:0)+(split?1:0)+(other.HasValue?1:0)<2&&
        (other==null||!candidate.Conflicts(other.Value));
    readonly List<RenderWork> preparations=[];
    readonly System.Collections.Concurrent.ConcurrentDictionary<int,SemaphoreSlim> renderOrigins=new();
    string concurrentEpisode=>string.Concat(preparations.Select(x=>x.Episode));
    string concurrentStatus=>string.Join(" · ",preparations.Where(x=>!concurrentEncoding||x.Encoding)
        .Select(x=>x.Status).Distinct(StringComparer.Ordinal));
    bool concurrentEncoding=>preparations.Any(x=>x.Encoding);
    bool ParallelReviewRunning=>concurrentRender!=null;
    bool refreshRenderPlan;
    NativeQueuePlan? supersededRenderPlan;
    string ParallelReviewLabel=>focusedLabel+priorityReadLabel+(ParallelReviewRunning?" · 后台出片"+concurrentEpisode:"")+ParallelEditLabel+
        (parallelSeries==null?"":" · 分 P "+ParallelSeriesLabel);

    void CancelParallelReview(){
        splitReviewTurn=refreshSeriesPreparation=recheckSeriesFirst=false;
        refreshRenderPlan=false;
        supersededRenderPlan=null;
        renderOrigins.Clear();
        transferReturns.Clear();
        returnsDue.Clear();
        // The task owns disposal. Do not allow another render before it releases its files.
        try{concurrentRender?.Cancel();}catch(AggregateException){}
    }

    internal static bool EligibleForParallel(NativeReview row,CreatorQueueItem? uploading,CreatorDirectory directory,Store? db=null)=>
        // The base cut can follow an earlier public CID, including after
        // both extensions have been returned. It is not a new first review.
        !row.Restricted&&(row.Action==NativeReview.ReplacedAction||
         !row.Passed&&row.Action is NativeReview.First or NativeReview.Second||
         row.HadPublicReceipt&&row.Action==NativeReview.Repair)&&
        row.Output.Length==0&&row.Digest.Length==0&&row.CanEdit&&
        !UploadingEpisode(uploading,row.Collection,row.Episode)&&
        (db?.EligibleReview(row,directory)??Store.AutomaticReview(row,directory));

    void BeginParallelReview(NativeAutoSlot permit,NativeIdentity owner,CreatorQueueItem? uploading){
        if(closed||preparations.Count>=3||concurrentRender?.IsCancellationRequested==true||
            slot!=permit||!permit.Continuous||flowOwner?.PreparingFlow!=true||
            CreatorProfile.Paused||client?.Account!=owner||client.Directory is not {} directory||
            directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)||rights.SelectedIndex!=0||
            follow.IsChecked!=true||!permit.ValidAt(DateTimeOffset.UtcNow))return;
        var run=concurrentRender??=new CancellationTokenSource();
        var database=RuntimePaths.Database;
        if(!ReferenceEquals(queue.NativePlan,supersededRenderPlan))supersededRenderPlan=null;
        var localPlan=supersededRenderPlan==null?queue.NativePlan:null;
        refreshRenderPlan=false;
        // All selectors share the same immutable plan. A refreshed history
        // decision rebuilds locally, never mutating a foreground upload.
        var snapshot=new Lazy<NativeQueuePlan>(()=>{
            if(localPlan!=null)return localPlan;
            using var db=new Store(database);
            return NativeLibraryQueue.BuildForPreparation(db,directory,owner.Uid,permit,run.Token,uploading);
        });
        foreach(var lane in Enum.GetValues<RenderLane>()){
            if(preparations.Any(job=>job.Lane==lane))continue;
            var work=new RenderWork(lane);
            returnsDue.Remove(lane);
            preparations.Add(work);
            _=PrepareInBackground(permit,owner,directory,uploading,run,work,snapshot);
        }
    }

    // Only the dispatcher reserves work and touches controls. The worker can
    // observe a replaced account/slot but cannot grant or change either one.
    // The media worker never calls a publishing method and has a separate DB connection.
    async Task PrepareInBackground(NativeAutoSlot permit,NativeIdentity owner,CreatorDirectory directory,
        CreatorQueueItem? uploading,CancellationTokenSource run,RenderWork work,Lazy<NativeQueuePlan> snapshot){
        var token=run.Token;
        var active=client;
        bool Current()=>!closed&&run==concurrentRender&&preparations.Contains(work)&&slot==permit&&active==client&&ReferenceEquals(client?.Account,owner)&&
            flowOwner?.PreparingFlow==true&&!CreatorProfile.Paused&&rights.SelectedIndex==0&&follow.IsChecked==true&&
            !token.IsCancellationRequested&&permit.ValidAt(DateTimeOffset.UtcNow);
        async Task<bool> Reserve(RenderTarget target){
            try{
                while(Current()&&!permit.IsClaiming(target.Collection,target.Episode)&&!target.InUse(uploading)&&
                    !target.InUse(queue.Current)&&!(parallelEdit?.Row is {} edit&&edit.Collection==target.Collection&&edit.Episode==target.Episode)){
                    bool worker=workerRender is {Job:>0} seen&&DateTimeOffset.UtcNow-seen.At<TimeSpan.FromSeconds(10);
                    bool foreground=splitRendering.Length>0||reviewRenderRunning;
                    var outcome=renderSeats.TryEnter(work.Lane,target,worker,foreground);
                    if(outcome==false)return false;
                    if(outcome==true){work.Target=target;return true;}
                    work.Status=work.Split?"等待分 P 出片位置":"等待普通稿出片位置";
                    try{await renderSeats.Changed.WaitAsync(TimeSpan.FromSeconds(2),token);}
                    catch(TimeoutException){ /* Worker/foreground release has no dispatcher signal. */ }
                }
                return false;
            }finally{if(work.Target==null)renderSeats.Release(work.Lane);}
        }
        Task<bool> ReserveFromWorker(RenderTarget target)=>Dispatcher.InvokeAsync<Task<bool>>(()=>Reserve(target)).Task.Unwrap();
        int episode=0,subject=0;
        bool prepared=false,skippedInput=false,skippedRender=false;
        LocalQueueEntry? reservedLocal=null;
        try{
            await Task.Yield();
            if(!Current())return;
            var priority=queue.Priority;
            var ascending=queue.Ascending;
            var database=RuntimePaths.Database;
            var selected=permit.ApprovedSingleSplits;
            var returned=LocalReturns(owner,permit,directory);
            bool FreshReturn(NativeReview row)=>returned.TryGetValue(row.Aid,out var saved)&&saved.Review==row;
            bool immediate=returned.Values.Any(x=>LaneFor(x.Review)==work.Lane);
            bool Selected(NativeReview row)=>row.SingleSplit!=null&&row.Split!=null&&selected.Any(x=>x.Collection==row.Collection.ToString()&&
                x.Episode==row.Episode&&x.Aid==row.Aid&&x.Token==row.SingleSplit.Token);
            static string Label(NativeReview row)=>row.Split==null?row.Action:"分 P · "+EpisodeSplitEditor.Describe(row.Split).Trim();
            var splitProgress=new Progress<string>(detail=>{
                if(Current()&&work.Encoding)reviewNote.Text=work.Status="分 P 出片"+work.Episode+" · "+detail;
            });
            var notify=new Progress<NativeReview>(row=>{
                if(!Current())return;
                episode=row.Episode;
                work.Episode=$" · {row.Title} · {Label(row)}";
                work.Encoding=true;
                reviewNote.Text=work.Status=$"正在后台出片 · {row.Title} · {Label(row)}，投稿队列独立运行。";
            });
            bool reviewFirst=work.Split&&(immediate||!recheckSeriesFirst&&(queue.PreferPriorityRender||splitReviewTurn&&!queue.PrioritizeSeriesResume));
            if(work.Split&&!reviewFirst&&await PrepareSeriesCandidate(permit,owner,work,Current,Reserve,splitProgress,token)){
                prepared=true;return;
            }
            var result=await Task.Run(async ()=>{
                using var read=new Store(database);
                if(!permit.SameWorkflow(read,owner.Uid,DateTimeOffset.UtcNow))return null;
                var generation=read.Control();
                bool Valid()=>!token.IsCancellationRequested&&permit.ValidAt(DateTimeOffset.UtcNow)&&
                    slot==permit&&active==client&&ReferenceEquals(active?.Account,owner)&&!CreatorProfile.Paused&&read.Control()==generation;
                var now=DateTimeOffset.UtcNow;
                var plan=snapshot.Value;
                var parked=read.ManualUploadQueue(owner.Uid).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
                bool Available(long collection,int ep)=>!parked.Contains((collection.ToString(),ep))&&
                    permit.EpisodeReady(collection.ToString(),ep,now)&&
                    !permit.IsClaiming(collection,ep)&&!UploadingEpisode(uploading,collection,ep);
                bool StillAllowed(long collection,int ep)=>Valid()&&!permit.IsClaiming(collection,ep)&&
                    permit.EpisodeReady(collection.ToString(),ep,DateTimeOffset.UtcNow)&&
                    !read.ManualUploadQueue(owner.Uid).Any(x=>x.Removed&&x.Collection==collection.ToString()&&x.Episode==ep);
                if(work.Split)await read.PrepareSeriesReturnsAsync(owner.Uid,directory,permit,Available,
                    ()=>Valid()&&ReferenceEquals(active?.Directory,directory),token).ConfigureAwait(false);
                if(work.Split&&active!=null){
                    try{await active.ProbePublicSeriesAsync(read,owner.Uid,directory,permit,
                        Available,Valid,token).ConfigureAwait(false);}
                    catch(Exception error)when(NativeCreator.VerificationRequired(error)){
                        await Dispatcher.InvokeAsync(()=>{
                            if(Current()&&client==active&&active.Account==owner&&!VerificationPending)WaitForPlatform(error,new("公开原稿分 P 核对"));
                        });
                    }
                }
                if(!Valid())return null;
                var allowed=read.ReviewScope(owner.Uid,permit,directory,true).ToHashSet();
                if(immediate){
                    var receipts=read.NativePosts(owner.Uid).ToHashSet();
                    foreach(var evidence in returned.Values)
                        if(receipts.Contains(evidence.Post)&&permit.AllowsReview(evidence.Review)&&
                            read.RevisionPreparationCurrent(evidence.Review)&&Store.AutomaticReview(evidence.Review,evidence.Verified))
                            allowed.Add((evidence.Post.Collection,evidence.Post.Episode));
                }
                read.RequeueMissingRevisions(owner.Uid,allowed,directory,row=>LaneFor(row)==work.Lane&&
                    ReferenceEquals(active?.Directory,directory)&&Available(row.Collection,row.Episode)&&
                    StillAllowed(row.Collection,row.Episode)&&permit.AllowsReview(row)&&
                    permit.SameWorkflow(read,owner.Uid,DateTimeOffset.UtcNow),token);
                // The desktop's plan is a snapshot from before the active upload.
                // Its head may now be a receipted episode or the last render.
                var posted=read.NativePosts(owner.Uid).Select(p=>(p.Collection,p.Episode)).ToHashSet();
                var intake=read.Intakes().Select(j=>(j.Show,j.Episode)).ToHashSet();
                var policies=read.SeriesSplitSettings(owner.Uid).Where(x=>x.Collection>0).ToDictionary(x=>x.Collection);
                var singles=read.EpisodePostingModes(owner.Uid).ToDictionary(x=>(x.Collection,x.Episode));
                SeriesSplitSetting? SelectedMode(LocalQueueEntry x)=>singles.GetValueOrDefault((x.Collection,x.Raw.Episode))?.Setting??
                    policies.GetValueOrDefault(x.Collection);
                plan=plan with{Pending=plan.Pending.Where(x=>LaneFor(x,SelectedMode(x))==work.Lane&&Available(x.Collection,x.Raw.Episode)&&
                    !intake.Contains((x.Raw.Show,x.Raw.Episode))&&
                    !posted.Contains((x.Collection,x.Raw.Episode))).ToArray()};
                var task=plan.Next(priority,ascending,permit);
                while(task!=null&&LocalEpisodeRender.Read(task,out _)!=null){
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.InvokeAsync(()=>{if(Current())renderReady=true;});
                    plan=plan with{Pending=plan.Pending.Where(x=>x!=task).ToArray()};
                    task=plan.Next(priority,ascending,permit);
                }
                var preserved=read.ProtectedForCleanup(owner.Uid);
                foreach(var row in read.ReviewCandidates(owner.Uid,allowed).OrderBy(x=>permit.PriorityTurn.Order.Rank(x.Collection,x.Episode)).ThenByDescending(FreshReturn).ThenByDescending(Selected)){
                    if(LaneFor(row)!=work.Lane||!Available(row.Collection,row.Episode)||!permit.AllowsReview(row)||!read.RevisionPreparationCurrent(row)||
                       preserved.Contains(row.Aid))continue;
                    var reference=FreshReturn(row)?returned[row.Aid].Verified:directory;
                    if(task!=null&&PreferLocalRender(permit.PriorityTurn.Order,priority,task,row,Selected(row)||FreshReturn(row)))break;
                    token.ThrowIfCancellationRequested();
                    if(row.Restricted){
                        if(!Store.TrafficDirectoryMatches(row,directory,now)||!Store.AutomaticReview(row,directory))continue;
                    }else if(!EligibleForParallel(row,uploading,reference,read)||active==null||
                        !await active.ReviewBeforePreparationAsync(read,row,reference,Valid,ownerReads,token).ConfigureAwait(false))continue;
                    if(!Valid())return null;
                    var tail=row.Split==null?ResolveReviewTail(row.Tail):row.Tail;
                    if(row.Split==null&&tail.Length==0)continue;
                    ReviewMediaSource? available;
                    try{available=read.FindReviewMedia(row,token);}
                    catch(Exception error)when(CreatorFreshProof.Rejected(error)){available=null;}
                    if(available==null){
                        read.NoteReviewPreparation(row,"等待匹配的本地原片与成片凭据");
                        continue;
                    }
                    if(!await ReserveFromWorker(new(row.Collection,row.Episode,available.Source,available.Output)))continue;
                    bool ReviewValid()=>StillAllowed(row.Collection,row.Episode)&&permit.AllowsReview(row)&&
                        read.RevisionPreparationCurrent(row)&&
                        !read.ProtectedForCleanup(owner.Uid).Contains(row.Aid)&&
                        permit.SameWorkflow(read,owner.Uid,DateTimeOffset.UtcNow);
                    if(!ReviewValid())return null;
                    ((IProgress<NativeReview>)notify).Report(row);
                    read.NoteReviewPreparation(row,"开始");
                    var file=await NativeReviewMedia.RenderAsync(database,row,reference,tail,row.Split==null?null:splitProgress,token,ReviewValid).ConfigureAwait(false);
                    if(file==null){
                        read.NoteReviewPreparation(row,"素材凭据在核对期间变化，等待重新核验");
                        await Dispatcher.InvokeAsync(()=>{work.Target=null;work.Encoding=false;renderSeats.Release(work.Lane);});
                        continue;
                    }
                    read.NoteReviewPreparation(row,"完成");
                    return $"{row.Title} · {Label(row)}";
                }
                if(!Valid()||task==null)return null;
                var localTarget=new RenderTarget(task.Collection,task.Raw.Episode,task.Raw.Path,task.Output);
                if(!await ReserveFromWorker(localTarget))return null;
                reservedLocal=task;
                subject=task.Subject;
                episode=task.Raw.Episode;
                var encoder=read.ConfiguredEncoder()??throw new InvalidOperationException("请先配置 FFmpeg 和 ffprobe。");
                NativeRepairItem? history=null;
                HistoricalRepairEvidence? decision=null;
                void Guard(){
                    token.ThrowIfCancellationRequested();
                    if(history!=null&&(decision?.SameDecision(read.HistoricalEvidence(history),DateTimeOffset.UtcNow)!=true||
                        read.ProtectedForCleanup(owner.Uid).Contains(history.Original.Aid)||
                        read.ManualSeasonExclusions(owner.Uid).Contains((history.Collection,history.Original.Aid))))
                        throw new InvalidDataException("历史原稿的权限或保留设置已变化，停止后台出片。");
                    if(!StillAllowed(task.Collection,task.Raw.Episode)||read.Dispatch().Mode!=WorkMode.Prepare||!LocalScopeCurrent(read,owner.Uid,task,permit)||
                       read.EffectiveEpisodeSplit(owner.Uid,task.Raw.Show,task.Subject,task.Season,task.Collection,task.Raw.Episode)!=SelectedMode(task)||
                        read.Intakes().Any(j=>j.Show==task.Raw.Show&&j.Episode==task.Raw.Episode)||
                        read.BangumiFor(task.Raw.Show)!=task.Subject||
                        read.ConfiguredEncoder()!=encoder||read.IsReviewBlocked(task.Raw.Show,task.Season,task.Raw.Episode)||
                        !read.ReceptionRule(task.Raw.Show,task.Season).Includes(task.Raw.Episode)||
                        read.NativePosts(owner.Uid).Any(x=>x.Collection==task.Collection&&x.Episode==task.Raw.Episode))
                        throw new InvalidDataException("账号回执、追踪名单或目录权限发生变化，停止后台出片。");
                }
                Guard();
                var originGate=renderOrigins.GetOrAdd(task.Subject,static _=>new SemaphoreSlim(1,1));
                await originGate.WaitAsync(token).ConfigureAwait(false);
                try{
                    if(!permit.OriginReady(task.Subject,DateTimeOffset.UtcNow)||!Valid())return null;
                    if(!permit.VerifiedOrigin(task.Subject,DateTimeOffset.UtcNow)){
                        await Dispatcher.InvokeAsync(()=>{if(Current())work.Status=$"{task.Detail} · 正在核对 Bangumi 作品资料";});
                        using var budget=CancellationTokenSource.CreateLinkedTokenSource(token);
                        budget.CancelAfter(TimeSpan.FromSeconds(12));
                        var japan=await readOrigin(task.Subject,budget.Token).ConfigureAwait(false);
                        Guard();
                        if(!permit.VerifyOrigin(task.Subject,japan,DateTimeOffset.UtcNow)){
                            var note=permit.OriginHold(task.Subject,DateTimeOffset.UtcNow)!;
                            read.NoteRenderOrigin(task,note);
                            await Dispatcher.InvokeAsync(()=>{if(Current()){renderReady=true;reviewNote.Text=task.Detail+" · "+note;}});
                            return null;
                        }
                    }
                }catch(Exception error)when(!token.IsCancellationRequested&&
                      (error is InvalidDataException or IOException or System.Net.Http.HttpRequestException or TimeoutException or OperationCanceledException||
                       WatchNetworkRecovery.Temporary(error))){
                    permit.DeferOrigin(task.Subject,DateTimeOffset.UtcNow.AddMinutes(2),"Bangumi 读取中断，2 分钟后重查。");
                    await Dispatcher.InvokeAsync(()=>{if(Current())renderReady=true;});
                    throw;
                }finally{originGate.Release();}
                if(task.Kind=="补档"){
                    history=read.ReadRepair(task.Raw.Show,task.Season,task.Raw.Episode);
                    if(history is not {Ready:true}||history.Uid!=owner.Uid||history.Collection!=task.Collection||
                        history.Subject!=task.Subject||history.Traffic!=task.Traffic||!directory.Videos.Contains(history.Original)||
                        read.HistoricalEvidence(history) is not {Code:"edit_attempt" or "repost_allowed",Cid:>0} proof||
                        proof.Due(DateTimeOffset.UtcNow))return null;
                    decision=proof;
                }
                Guard();
                _=BangumiSynopsis.PrefetchEpisodeAsync(task.Subject,task.Raw.Episode,token);
                if(!await ReserveFromWorker(localTarget))return null;
                if(!await Dispatcher.InvokeAsync<bool>(()=>{
                    if(!Current())return false;
                    work.Episode=" · "+task.Detail;
                    work.Encoding=true;
                    work.Local=task;
                    queue.SetLocalActivity(task,CreatorQueueWorkflowStates.Rendering,"gpuRender");
                    reviewNote.Text=work.Status=$"正在后台出片 · {task.Detail}，投稿队列独立运行。";
                    return true;
                }))return null;
                if(!File.Exists(task.Raw.Path))throw new LocalProgrammeException("本集原片已移走或暂不可读。");
                await LocalEpisodeRender.PrepareAsync(task,encoder,"",null,token,Guard,permit.ReusableTail).ConfigureAwait(false);
                Guard();
                return task.Detail;
            },token);
            if(!Current())return;
            if(result==null){
                if(work.Target==null&&(reviewFirst||work.Split&&refreshSeriesPreparation))
                    prepared=await PrepareSeriesCandidate(permit,owner,work,Current,Reserve,splitProgress,token);
                return;
            }
            if(work.Split)splitReviewTurn=false;
            await Dispatcher.InvokeAsync(() => {
                if(!Current())return;
                using var refreshed=new Store(database);
                UpdateReviews(refreshed,owner.Uid);
                queue.PublishWorkflowSnapshot();
                reviewNote.Text=$"后台出片完成 · {result}，等待排片核对。";
                // A completed local render is an independent upload candidate.
                // Wake the scheduler immediately; ScanQueue will still honor
                // any account quota/frequency deadline, but must not wait for a
                // long receipt poll before rebuilding the local executable queue.
                renderReady=true;
                if(work.Split&&work.Local is {Kind:"缺口" or "新增"})refreshSeriesPreparation=true;
                prepared=true;
            });
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException){
            if(!Current())return;
            if(WaitForPlatform(error,new("后台出片前核对原稿",subject,episode)))return;
            skippedInput=work.Local is {} input&&permit.DeferLocalInput(input,error,DateTimeOffset.UtcNow);
            skippedRender=!skippedInput&&reservedLocal!=null&&!token.IsCancellationRequested&&
                permit.DeferPriorityPreparation(reservedLocal,error,DateTimeOffset.UtcNow);
            if(skippedInput||skippedRender)renderReady=true;
            var issue=new CreatorFlowIssue("后台出片",subject,episode);
            try{using var report=new Store(RuntimePaths.Database);report.RecordCreatorIssue(issue,error,true);}catch(Exception){}
            reviewNote.Text=$"{issue.Where} · {issue.Explain(error)}"+(skippedInput?
                "，此文件 2 分钟后再核对，其他素材继续。":skippedRender?
                "，本集出片 2 分钟后再核对，其他稿件继续。":"，保留待办，当前上传继续。");
        }finally{
            renderSeats.Release(work.Lane);
            preparations.Remove(work);
            if(concurrentRender==run){
                if(preparations.Count==0){concurrentRender=null;run.Dispose();}
                if(!closed&&work.Local!=null){
                    queue.ClearLocalActivity(work.Local);
                    if(preparations.FirstOrDefault(p=>p.Local!=null)?.Local is {} other)
                        queue.SetLocalActivity(other,CreatorQueueWorkflowStates.Rendering,"gpuRender");
                }
                // A durable output or a new history decision can refill one lane.
                // A blocked/empty queue or cancellation cannot spin the dispatcher.
                if((prepared||skippedInput||refreshRenderPlan||returnsDue.Contains(work.Lane))&&!token.IsCancellationRequested)
                    BeginParallelReview(permit,owner,queue.Current);
                if(!closed&&slot==permit&&renderReady&&running==null&&!controlling)
                    ScheduleDirectoryRetry(retryDirectoryAt??DateTimeOffset.UtcNow.AddSeconds(1));
            }
            if(!closed)UpdatePostingHoldControls();
        }
    }
}
