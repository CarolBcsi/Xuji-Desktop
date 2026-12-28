using System.IO;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void SubmissionDeferralChecks(){
        var path=Path.Combine(RuntimePaths.TestDirectory??throw new InvalidOperationException("仅使用隔离库"),"deferral.db");
        using var db=new Store(path);
        db.UpsertLibraryShow("local","星港","星港",[],"72");
        db.SaveBangumiCalendar([new(901,"星港","星港",1,2026)]);
        db.BindBangumi("local",901);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("local",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var category=new NativeCategory(1,"动画","动画综合");
        var now=DateTimeOffset.UtcNow;
        var delay=TimeSpan.FromMinutes(10);
        var slot=NativeAutoSlot.Arm(db,99,category,true,now,true);
        CreatorQueueItem Item(int ep){
            var item=new CreatorQueueItem(ep,"72","星港",ep,$"『星港』第{ep}话【简中字幕】",$"{ep}.mp4",
                "done","pending",false,false,false,false,null,true);
            return item with{Fresh=new(path,"local",901,1,ep,ep,ep.ToString("X64"),item,"简中")};
        }
        NativePost Reserve(CreatorQueueItem item){
            var post=new NativePost(99,72,item.Episode,item.Title,item.FreshSha256!,0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post);
            return post;
        }
        void Reject(Action action,string label){
            try{action();throw new Exception("未拦截 "+label);}
            catch(InvalidDataException){Check(true,label);}
        }
        var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<JsonElement,string,JsonElement>>();
        InvalidDataException Failure(int code,string message){
            try{parse(JsonSerializer.SerializeToElement(new{code,message}),"/x/vu/web/add/v3");}
            catch(InvalidDataException error){return error;}
            throw new Exception("未返回模拟拒绝");
        }
        // All three messages can contain 稿件. The response flags must win over keyword matching.
        var refusal=Failure(137022,"投稿频率受限");
        var alternate=Failure(121212,"当前投稿频率受限");
        var quota=Failure(-400,"今日投稿次数已达上限");
        var defer=typeof(CreatorWorkspace).GetMethod("CanDeferUploadError",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<Exception,bool>>();
        var targetLimit=PostingResponses(defer);
        Check(NativeCreator.SubmissionFrequencyRestricted(refusal)&&NativeCreator.SubmissionFrequencyRestricted(alternate)&&
              NativeCreator.DailyQuotaReached(quota)&&new[]{refusal,alternate,quota,Failure(-400,"稿件资料有误"),
                  Failure(-101,"需登录"),NativeCreator.AutomationPause("稿件需核验")}
                  .All(e=>!defer(e)&&!CreatorWorkspace.IsEpisodeScopedPublishValidation(e)),
            "5112–5115 平台限频、日上限、明确错误和验证暂停不走单集释放");
        Check(defer(new NativeTransferException(NativeTransferFailure.PreuploadNotConfirmed,406))&&
              !defer(new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,406))&&
              defer(new TaskCanceledException("等待回执超时",new TimeoutException()))&&!defer(new OperationCanceledException()),
            "仅预上传 406 和请求超时可转核对，其他 406 和主动取消不转自动暂缓");
        Check(CreatorWorkspace.IsEpisodeScopedPublishValidation(new InvalidDataException("本集成片排片证据不一致"))&&
              !CreatorWorkspace.IsEpisodeScopedPublishValidation(new InvalidDataException("投稿范围已变化，成片不可用")),
            "单集证据不一致可暂缓，授权变化不可降级");

        var first=Item(1);
        var second=Item(2);
        Reject(()=>slot.DeferPreparation(db,98,first,now,delay),"未领取时拒绝错账号暂缓");
        slot.DeferPreparation(db,99,first,now,delay);
        Check(!slot.Includes(first)&&slot.EpisodeReady("72",1,now+delay)&&slot.Includes(second)&&db.NativePosts(99).Length==0,
            "准备阶段尚未领取，只暂缓本集，不产生占位");
        slot.Take(db,99,second,category,now);
        Reject(()=>slot.DeferPreparation(db,99,second,now,delay),"已领取时不能走未领取路径");
        slot.DeferEpisode(db,99,second,now,delay);
        Check(!slot.Includes(second)&&db.NativePosts(99).Length==0,"领取后未发出请求，安全释放内存名额");

        var uncertain=Item(3);
        slot.Take(db,99,uncertain,category,now);
        var transfer=Reserve(uncertain);
        Check(!slot.TryDeferReserved(db,99,uncertain,now)&&db.NativePosts(99).Contains(transfer),
            "传输中不得提前释放");
        var pending=db.AdvancePost(transfer,"提交待核");
        Reject(()=>slot.DeferEpisode(db,99,uncertain,now,delay),"提交待核不能按未提交释放");
        Check(defer(targetLimit)&&!slot.TryDeferReserved(db,98,uncertain,now)&&!slot.TryDeferReserved(db,99,uncertain with{},now)&&
              slot.TryDeferReserved(db,99,uncertain,now)&&!slot.EpisodeReady("72",3,now.AddDays(2))&&
              !slot.Includes(uncertain)&&db.NativePosts(99).Contains(pending)&&slot.Accepted==0,
            "仅原领取对象能交回名额，未知提交持久防重且不计受理");
        Reject(()=>Reserve(uncertain),"独立二次占位仍受持久化待核回执拦截");
        var challenge=Item(66);
        slot.Take(db,99,challenge,category,now);
        var held=db.AdvancePost(Reserve(challenge),"提交待核");
        Reject(()=>slot.DeferVerification(db,98,challenge,now),"验证不能解领其他账号");
        Reject(()=>slot.DeferVerification(db,99,challenge with{},now),"并行验证不能解领其他任务");
        slot.DeferVerification(db,99,challenge,now);
        Check(db.NativePosts(99).Contains(held)&&slot.Accepted==0,"验证后只交回内存领取，持久待核仍在");
        Reject(()=>Reserve(challenge),"验证后不重发待核稿件");
        var interrupted=Item(4);
        slot.Take(db,99,interrupted,category,now);
        var unsent=db.AdvancePost(Reserve(interrupted),"未提交，待复核");
        Check(slot.TryDeferReserved(db,99,interrupted,now)&&db.NativePosts(99).Contains(unsent),
            "独立集可接续，预提交中断仍需复核");

        var stalled=Item(6);
        slot.Take(db,99,stalled,category,now);
        var transferProof=db.AdvancePost(Reserve(stalled),"未提交，待复核");
        PreSubmitInterruption MediaError(Exception cause)=>new(99,72,901,6,stalled.FreshSha256!,transferProof,cause);
        foreach(var cause in new Exception[]{new NativeTransferException(NativeTransferFailure.PreuploadNotConfirmed,503),
            new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,403),new TimeoutException(),refusal,quota})
            Check(!CreatorWorkspace.HoldInterruptedMedia(slot,stalled,MediaError(cause),now)&&slot.EpisodeReady("72",6,now),
                "预上传、账号拒绝、未知超时、频率和日限不按单集分块中断处理");
        var mediaFailure=MediaError(new NativeTransferException(NativeTransferFailure.ChunkInterrupted,part:2));
        slot.DeferTransfer(db,99,stalled,mediaFailure,now);
        Check(CreatorWorkspace.HoldInterruptedMedia(slot,stalled,mediaFailure,now)&&!slot.Includes(stalled)&&
            slot.EpisodeReady("72",6,now.AddMinutes(5))&&db.NativePosts(99).Contains(transferProof)&&
            db.NativePosts(99).Contains(pending)&&slot.Includes(Item(7)),"仅退避中断集，保留未提交与未知提交占位并允许下一集领取");
        var next=Item(7);
        slot.Take(db,99,next,category,now);
        var elapsed=db.StartUploadQuota(99,now.AddDays(-1).AddSeconds(-1));
        Reject(()=>slot.DeferQuota(db,99,next,now,elapsed.AddTicks(-1)),"到期交接不能使用其他截止时间");
        slot.DeferQuota(db,99,next,now,elapsed);
        Check(slot.Includes(next)&&db.UploadQuotaUntil(99,now)==null&&db.NativePosts(99).Contains(transferProof),
            "日限跨过截止时间后仍按原持久化截止时间交回名额，不触及其他稿件");

        var mismatched=Item(5);
        var separate=NativeAutoSlot.Arm(db,99,category,true,now,true);
        separate.Take(db,99,mismatched,category,now);
        var stale=db.AdvancePost(Reserve(mismatched with{Fresh=mismatched.Fresh! with{Digest=new string('B',64)}}),"提交待核");
        Check(!separate.TryDeferReserved(db,99,mismatched,now)&&db.NativePosts(99).Contains(stale),
            "同集同标题的其他成片指纹不可认领");
        separate.Cancel();

        var limited=Item(10);
        slot.Take(db,99,limited,category,now);
        var final=db.AdvancePost(Reserve(limited),"提交待核");
        db.RecordSubmissionFrequencyRefusal(final,refusal);
        var time=DateTimeOffset.UtcNow;
        slot.DeferFrequency(db,99,time);
        using var readback=new Store(path);
        Check(readback.SubmissionFrequencyUntil(99,time)>time.AddHours(23)&&readback.UploadQuotaUntil(99,time)==null&&
              readback.NativePosts(99).ToHashSet().SetEquals([pending,held,unsent,stale,final,transferProof])&&slot.SameWorkflow(readback,99,time)&&
              slot.Accepted==0,"最终提交限频只暂停投稿，重开库后仍保留待核、未提交及明确限频记录");
        db.SetScopePaused("upload","",true);
        Reject(()=>slot.DeferPreparation(db,99,Item(11),time,delay),"上传授权暂停后拒绝新的单集暂缓");
        var deadline=DateTimeOffset.UtcNow.AddMinutes(18);
        int attempts=0;
        Task<int> HistoricalUpload(){
            attempts++;
            return Task.FromException<int>(new NativeTransferException(NativeTransferFailure.PreuploadNotConfirmed,406){
                RetryAfter=deadline});
        }
        for(int i=0;i<2;i++){
            try{
                NativePreuploadGate.RunAsync(i==0?db:readback,101,HistoricalUpload).GetAwaiter().GetResult();
                throw new Exception("预上传应暂缓");
            }catch(NativePreuploadWait wait){
                Check(wait.Uid==101&&wait.Until==deadline&&attempts==1&&
                    (i==0?wait.InnerException is NativeTransferException:wait.InnerException==null)&&
                    readback.PreuploadUntil(101,time)==deadline&&readback.UploadQuotaUntil(101,time)==null&&
                    readback.SubmissionFrequencyUntil(101,time)==null&&db.NativePosts(99).Contains(pending),
                    "编辑与历史补档共享预上传退避，不重复记账或触碰提交待核");
            }
        }
        var unrelated=new NativeTransferException(NativeTransferFailure.MergeNotConfirmed,406);
        try{
            NativePreuploadGate.RunAsync(db,102,()=>Task.FromException<int>(unrelated)).GetAwaiter().GetResult();
            throw new Exception("合并异常未保留");
        }catch(NativeTransferException error){
            Check(ReferenceEquals(error,unrelated)&&readback.PreuploadUntil(102,time)==null,
                "合并阶段 406 不误判为预上传拒绝");
        }
    }
}
