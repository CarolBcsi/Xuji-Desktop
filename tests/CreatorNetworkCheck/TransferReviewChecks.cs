using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    sealed class TransferProfile:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="offline-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class TransferReviewApi:HttpMessageHandler {
        public const string Name="星港 第二季";
        public static string Label(int episode)=>$"第{episode}话【{Name}】【简中字幕】";
        public static string Bv(int n)=>"BV"+n.ToString("D10");
        public int[] Episodes=[10,1];
        public int ArchiveLists,GroupLists,Details,Adds,Sorts;
        public bool LoseAdd {get;set;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token){
            object data;
            var section=new{id=8,title="正片",type=1,seasonId=72,mid=99,epCount=Episodes.Length,state=0};
            var season=new{id=72,title=Name+" 周二更新",mid=99,state=0,epCount=Episodes.Length};
            var episodes=Episodes.Select(n=>new{id=n+100,aid=n,sectionId=8,title=Label(n),
                archive=new{aid=n,mid=99,bvid=Bv(n),title=Label(n)}}).ToArray();
            switch(r.RequestUri!.AbsolutePath){
                case "/x/web-interface/nav": data=new{mid=99,isLogin=true,uname="fixture"};break;
                case "/x/web/archives":
                    ArchiveLists++;
                    data=new{page=new{count=3},arc_audits=new[]{1,2,10}.Select(n=>new{Archive=new{
                        aid=n,mid=99,title=Label(n),state=n==2?-60:0,state_desc=n==2?"转码中":"开放浏览",bvid=Bv(n),videos=1}})};break;
                case "/x2/creative/web/seasons":GroupLists++;data=new{total=1,seasons=new[]{new{season}}};break;
                case "/x/vupre/web/archive/view":
                    if(!r.RequestUri.Query.EndsWith(Bv(2),StringComparison.Ordinal))throw new Exception("read the transferring item");
                    Details++;
                    data=new{archive=new{aid=2,bvid=Bv(2),mid=99,title=Label(2),state=Details==1?-30:0,
                        state_desc=Details==1?"审核中":"开放浏览",duration=1400},videos=new[]{new{cid=22}}};break;
                case "/x/web-interface/view":
                    data=new{aid=2,bvid=Bv(2),title=Label(2),state=0,cid=22,owner=new{mid=99},pages=new[]{new{cid=22}},season_id=0};break;
                case "/x2/creative/web/season":data=new{season,sections=new[]{new{section,episodes}}};break;
                case "/x2/creative/web/season/section":data=new{section,episodes=new{episodes}};break;
                case "/x2/creative/web/season/section/episodes/add":
                    var add=JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(token));
                    if(++Adds!=1||Details<2||add.GetProperty("episodes")[0].GetProperty("aid").GetInt32()!=2)
                        throw new Exception("Unverified, duplicate or unrelated membership write");
                    Episodes=[..Episodes,2];
                    if(LoseAdd)throw new HttpRequestException("fixture ack lost");
                    data=new{};break;
                case "/x2/creative/web/season/section/edit":
                    var body=JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(token));
                    var order=body.GetProperty("sorts").EnumerateArray().Select(x=>x.GetProperty("id").GetInt32());
                    if(++Sorts!=1||!order.SequenceEqual([101,102,110]))throw new Exception("Invalid section edit");
                    Episodes=[1,2,10];data=new{};break;
                default:throw new Exception("Unexpected request "+r.RequestUri.AbsolutePath);
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }

    static async Task SeriesCommitCancellationChecks(CreatorQueueItem row){
        var request=new SeriesPartRequest(99,72,Guid.NewGuid(),EpisodeSplit.DefaultSeries,row);
        EpisodePart[] parts=[new(1,"P1","1.mp4",new string('A',64),0,10),
            new(2,"P2","2.mp4",new string('B',64),10,10)];
        using var stop=new CancellationTokenSource();
        int notifications=0;
        bool escaped=false;
        NativeSeriesTransfer? previous=null;
        previous=new(request,parts,()=>{
            notifications++;
            stop.Cancel();
            escaped=previous!.Release();
        });
        previous.Start();
        try{await previous.AwaitCommit(stop.Token);throw new Exception("旧分 P 取消后放行");}
        catch(OperationCanceledException){}
        Check(!escaped&&!previous.Committing&&!previous.Waiting&&!previous.Release(),
            "分 P 等待时取消，迟到的放行信号不能把它标为提交中");
        async Task CannotReuse(NativeSeriesTransfer transfer){
            try{await transfer.AwaitCommit(default).WaitAsync(TimeSpan.FromSeconds(1));throw new Exception("旧分 P 重复等待");}
            catch(InvalidOperationException){}
        }
        await CannotReuse(previous);
        var beforeWait=new NativeSeriesTransfer(request,parts,()=>notifications++);
        beforeWait.Start();
        try{await beforeWait.AwaitCommit(stop.Token);throw new Exception("已取消分 P 开始等待");}
        catch(OperationCanceledException){}
        await CannotReuse(beforeWait);
        var current=new NativeSeriesTransfer(request,parts,()=>notifications++);
        current.Start();
        var pending=current.AwaitCommit(default);
        previous.Cancel();
        Check(current.Waiting&&!pending.IsCompleted&&current.Release()&&!current.Release(),
            "上一轮取消不影响新分 P，只有本轮可获得一次提交许可");
        await pending;
        await CannotReuse(current);
        Check(current.Committing&&notifications==2,"已取消和已放行的分 P 均不可再次排队或重复唤醒");
    }

    static async Task PriorityReadClockChecks(CreatorQueueItem row){
        using var clock=new CreatorWorkspace.PriorityReadClock(row);
        var turn=new UploadPriorityTurn(new([new("74",0,"priority",101)]),0);
        var due=DateTimeOffset.UtcNow;
        var next=due.AddSeconds(30);
        var idle=TimeSpan.FromMinutes(5);
        var zero=TimeSpan.Zero;
        Check(clock.Delay(turn,due,due,null,null)==idle,"未开始传文件时不抢在普通稿占位前读目录");
        clock.Started(row with{});
        Check(clock.Delay(turn,due,due,null,null)==idle,"别的窗口或同名记录的进度不能唤醒本次复核");
        var signal=clock.Wait(TimeSpan.FromMinutes(1),default);
        clock.Started(row);
        await signal.WaitAsync(TimeSpan.FromSeconds(1));
        Check(clock.Delay(turn,due.AddSeconds(-1),due,next,null)==TimeSpan.FromSeconds(1)&&
            clock.Delay(turn,due,next,due,null)==zero&&clock.Delay(turn,due,due,next,next)==TimeSpan.FromSeconds(30),
            "普通传输中取最早到点的优先分 P，但不越过读退避");
        clock.Checked(due,next);
        Check(clock.Delay(turn,due,due,due,null)==TimeSpan.FromSeconds(30)&&
            clock.Delay(turn,next,due,null,null)==zero,"已经完整复核的旧值不反复唤醒，第二话到点仍可触发");
        clock.Failed(next);
        Check(clock.Delay(turn,next,due,next,null)==TimeSpan.FromMinutes(2)&&
            clock.Delay(UploadPriorityTurn.None,next,due,next,null)==idle,"只读失败有退避，取消优先不再扫账号");
        var later=next.AddMinutes(2);
        Check(clock.Delay(turn,later,due,next,null)==zero,"传输中重新指定同一优先目标需再查本次证据");
        clock.Checked(later,null);
        Check(clock.Delay(turn,later,due,next,null)==idle,"完成后不轮询已核销任务");
        using var stop=new CancellationTokenSource();
        var pending=clock.Wait(TimeSpan.FromMinutes(5),stop.Token);
        stop.Cancel();
        try{await pending;throw new Exception("优先回查未结束");}
        catch(OperationCanceledException){Check(true,"前台结束能立即唤醒并释放在途回查");}
    }

    static async Task TransferReviewChecks(){
        ReviewHandoffChecks();
        var commit=new EditCommitTurn();
        Check(EditCommitTurn.RequiresRefresh(TimeSpan.FromMinutes(38))&&
            EditCommitTurn.RequiresRefresh(TimeSpan.FromSeconds(-1))&&
            !EditCommitTurn.RequiresRefresh(TimeSpan.FromMinutes(37)),"并行编辑交接前预留目录复核时间");
        bool ready=false;
        var waiting=commit.WaitAsync(()=>ready=true,default);
        Check(ready&&!waiting.IsCompleted&&commit.Waiting&&!commit.Committing,"后台修订传完文件不自动发起编辑");
        Check(commit.Release()&&!commit.Release(),"原稿编辑提交只能由调度释放一次");
        await waiting;
        Check(commit.Committing&&!commit.Waiting,"修订只在取得独立提交时段后发送");
        using(var stop=new CancellationTokenSource()){
            var cancelled=new EditCommitTurn();
            bool escaped=false;
            var task=cancelled.WaitAsync(()=>{stop.Cancel();escaped=cancelled.Release();},stop.Token);
            try{await task;throw new Exception("取消后竟可提交");}catch(OperationCanceledException){}
            Check(!escaped&&!cancelled.Release()&&!cancelled.Committing,"停机与调度交叠时不放行已取消编辑");
            try{await cancelled.WaitAsync(()=>cancelled.Release(),default);throw new Exception("旧编辑重复排队");}
            catch(InvalidOperationException){}
        }
        var foreground=new CreatorQueueItem(1,"72","星港",3,"第3话【星港】","ordinary.mp4","done","pending",false,false,false,false,null,true);
        await PriorityReadClockChecks(foreground);
        await SeriesCommitCancellationChecks(foreground);
        var edit=new NativeReview(99,72,2,17,"BV0000000017","第2话【星港】",0,true,NativeReview.First,"稿件流量受影响","repair.mp4",new string('B',64));
        var revision=foreground with{Revision=edit};
        var other=foreground with{Collection="73",Index=3};
        var ordered=new CreatorPick(revision,"补档",3,new()){Choices=[revision,foreground,other],Kind="补档"};
        var available=AutoQueuePanel.AvailableLane(ordered,edit);
        Check(available.Next==other&&available.Choices.SequenceEqual(ordered.Choices)&&
            AutoQueuePanel.AvailableLane(ordered,null).Next==revision&&
            AutoQueuePanel.AvailableLane(ordered with{Choices=[revision,foreground],ParkedChoices=[other]},edit).Next==revision,
            "修订占用时按原顺序选择其他合集普通稿，不跨越移出名单，空闲后恢复原顺序");
        Check(CreatorWorkspace.CanStageTrafficEdit(edit)&&
            !CreatorWorkspace.CanStageTrafficEdit(edit with{Aid=0})&&
            !CreatorWorkspace.CanStageTrafficEdit(edit with{PendingEdit=new(700,DateTimeOffset.UtcNow)})&&
            !CreatorWorkspace.CanStageTrafficEdit(edit with{Reason="权利人投诉，禁止投稿"})&&
            !CreatorWorkspace.CanStageTrafficEdit(edit with{Action=NativeReview.Second}),
            "新稿未就绪时仅允许暂存可独立核实的首档编辑，不能提前另投或重复发送");
        foreach(var order in Enum.GetValues<PriorityMode>())
            Check(CreatorWorkspace.ShouldPrepareTraffic(order,null)&&
                new[]{"新增","补档","缺口"}.All(kind=>!CreatorWorkspace.ShouldPrepareTraffic(order,kind)),
                $"{order} 普通队列就绪时修订只占后台传输位");
        Check(CreatorWorkspace.CanEditBeside(foreground,edit)&&!CreatorWorkspace.CanEditBeside(foreground with{Episode=2},edit)&&
              !CreatorWorkspace.CanEditBeside(foreground,edit with{Reason="权利人投诉，禁止投稿"})&&
              !CreatorWorkspace.CanEditBeside(foreground,edit with{Output=""})&&
              !CreatorWorkspace.CanEditBeside(foreground,edit with{Passed=false}),
            "仅允许另一集的合规已完成流量修订并行传输");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(32));
        var ct=timeout.Token;
        using var db=new Store(RuntimePaths.Database);
        string name=TransferReviewApi.Name;
        void Prepare(Store store){
            var entry=new BangumiEntry(101,name,name,2,2026);
            store.SaveBangumiCalendar([entry]);
            var show=store.TrackBangumi(entry);
            store.UpsertLibraryShow(show,name,name,[],"72");
            foreach(var field in new[]{"tracking","download","upload"})store.SetPermission(show,field,true);
            store.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));store.StartDrill();
        }
        Prepare(db);
        await SeriesRefreshChecks(db);
        var api=new TransferReviewApi();
        using var creator=new NativeCreator(api,api);
        await creator.RestoreRemembered(new TransferProfile(),ct);
        var directory=await creator.Sync(null,ct);
        var baseline=(api.ArchiveLists,api.GroupLists);
        var grant=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
        QueueTransferObservationChecks(grant);
        var owner=creator.Account!;
        var host=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var board=new SourceWorkspace();
        Set(host,"SourceHost",new ContentControl{Content=board});
        var watch=Read<object>(board,"watch");
        using var receive=new CancellationTokenSource();
        using var cycle=new CancellationTokenSource();
        Set(watch,"accepting",receive);Set(watch,"cycle",cycle);Set(watch,"joined",true);
        var panel=new CreatorWorkspace();
        panel.AttachFlow(host);
        Set(panel,"client",creator);Set(panel,"slot",grant);
        Set(panel,"reviewRefreshInterval",TimeSpan.FromMilliseconds(120));
        NativePost Claim(int i){
            var post=new NativePost(99,72,i,TransferReviewApi.Label(i),new string((char)('a'+i),64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(post);return post;
        }
        var sent=db.AdvancePost(Claim(2),"提交待核");
        var accepted=db.AdvancePost(sent,"已受理",2,TransferReviewApi.Bv(2));
        var current=Claim(3);
        var upload=new CreatorQueueItem(0,"72",name,3,current.Title,"input.mp4","done","pending",false,false,false,false,null,true);
        NativePost Receipt()=>db.NativePosts(99).Single(p=>p.Episode==2);
        async Task<int> Send(CancellationToken token){
            var until=DateTimeOffset.UtcNow.AddSeconds(14);
            while(Receipt().Stage!="已公开入集并核序"&&DateTimeOffset.UtcNow<until)
                await Task.Delay(50,token);
            Check(Receipt().Stage=="已公开入集并核序",
                $"传输未结束即已独立入集和核序 · {Receipt().Stage} · 单查 {api.Details} 添加 {api.Adds} 排序 {api.Sorts} · "+
                Read<TextBlock>(panel,"membershipAuditNote").Text);
            Check(ReferenceEquals(creator.Directory,directory)&&directory.Seasons.Single().Members.SequenceEqual([10L,1])&&
                directory.Videos.Single(v=>v.Aid==2).State==-60&&db.NativePosts(99).Contains(current),
                "正在传输的原始目录、状态和本集回执均未改动");
            Check(creator.ObservedDirectory!.Seasons.Single().Members.SequenceEqual([1L,2,10])&&
                creator.ObservedDirectory!.Videos.Single(v=>v.Aid==2).State==0,"工作台可见独立回读后的公开状态和正确成员顺序");
            var transfer=Read<NativeCreator.TransferMembership>(creator,"inFlightMembership");
            var expected=await transfer.Seal(directory.Seasons.Single().Members,token);
            Check(expected.SequenceEqual([1L,2,10])&&!expected.SequenceEqual([2L,1,10]),"最终核对只接纳程序独立回读的确切顺序");
            return 123;
        }
        try{
            var method=typeof(CreatorWorkspace).GetMethod("TransferWithReviews",Flags)!.MakeGenericMethod(typeof(int));
            var task=(Task<int>)method.Invoke(panel,[creator,owner,grant,upload,(Func<CancellationToken,Task<int>>)Send,ct])!;
            Check(await task==123&&api.Adds==1&&api.Sorts==1&&(api.ArchiveLists,api.GroupLists)==baseline,
                "长传并行审核通过、入集一次和核序一次，未重复全量扫描");
            Check(NativeAutoSlot.SameReceiptOrMembership(accepted,Receipt())&&
                NativeAutoSlot.SameReceiptOrMembership(accepted with{Stage="排序待核"},Receipt())&&
                !NativeAutoSlot.SameReceiptOrMembership(Receipt(),Receipt() with{Stage="等待排序"})&&
                !NativeAutoSlot.SameReceiptOrMembership(accepted,Receipt() with{Sha256="changed"})&&
                !NativeAutoSlot.SameReceiptOrMembership(accepted,Receipt() with{Aid=999})&&
                !NativeAutoSlot.SameReceiptOrMembership(accepted,Receipt() with{Updated=accepted.Updated.AddSeconds(-1)}),
                "同回执阶段进展可识别，其他 AID、指纹变化和倒退时间均拒绝");
            Check(Read<object?>(creator,"inFlightMembership")==null,"结束后释放传输期合集授权");
            var preview=await creator.PrefetchDirectoryAsync(directory,99,new HashSet<long>{72},[Receipt()],null,ct);
            using(var next=creator.BeginTransferMembership(owner,directory,grant,upload))
                Check(await next.Reconcile(RuntimePaths.Database,Receipt(),preview,ct)==null&&api.Adds==1&&api.Sorts==1,
                    "下次传输不沿用前一笔授权，也不接受开传前未经确认的外部成员变更");
            var second=Path.Combine(RuntimePaths.TestDirectory!,"lost-membership.db");
            using var lost=new Store(second);Prepare(lost);
            var nextGrant=NativeAutoSlot.Arm(lost,99,null,true,DateTimeOffset.UtcNow,true);
            var claim=accepted with{Stage="传输中",Aid=0,Bvid="",Updated=DateTimeOffset.UtcNow};
            lost.ClaimPost(claim);
            var unconfirmed=lost.AdvancePost(lost.AdvancePost(claim,"提交待核"),"已受理",2,accepted.Bvid);
            api.Episodes=[10,1];api.Adds=api.Sorts=0;api.LoseAdd=true;
            var baseline2=await creator.Sync(null,ct);
            var read=await creator.PrefetchDirectoryAsync(baseline2,99,new HashSet<long>{72},[unconfirmed],null,ct);
            using(var busy=creator.BeginTransferMembership(owner,baseline2,nextGrant,upload with{Episode=2}))
                Check(await busy.Reconcile(second,unconfirmed,read,ct)==null&&api.Adds==0,
                    "同集即使定点读到公开也不得加入或修改合集");
            using(var retry=creator.BeginTransferMembership(owner,baseline2,nextGrant,upload)){
                var manual=new ManualSeasonEdit(99,72,name,2,accepted.Bvid,8,false,DateTimeOffset.UtcNow.ToString("O"));
                lost.ReserveManualEdit(manual);
                api.LoseAdd=false;
                try{
                    var blocked=await retry.Reconcile(second,unconfirmed,read,ct);
                    Check(blocked!=null&&api.Adds==0&&api.Sorts==0&&lost.NativePosts(99).Single()==unconfirmed&&
                        lost.ManualSeasonEdits(99).Contains(manual),"同合集手动加入待核，定点回执不重复写入或代替确认");
                }finally{lost.CompleteManualEdit(manual,true);api.LoseAdd=true;}
                try{await retry.Reconcile(second,unconfirmed,read,ct);throw new Exception("Missing lost acknowledgement");}
                catch(HttpRequestException){}
                var pending=lost.NativePosts(99).Single();
                Check(pending.Stage=="入集待核"&&api.Adds==1&&api.Sorts==0,
                    "提交入集后连接中断，保留持久化待核回执");
                var again=await creator.PrefetchDirectoryAsync(baseline2,99,new HashSet<long>{72},[pending],null,ct);
                var skipped=await retry.Reconcile(second,pending,again,ct);
                Check(skipped==null&&api.Adds==1&&api.Sorts==0&&
                    (await retry.Seal([10,1],ct)).SequenceEqual([10L,1]),
                    "未得到独立回读的变动不放宽上传门禁，也不重发入集");
            }
        }finally{Set(panel,"slot",null);panel.EndSession();}
    }
}
