using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task EditReceiptChecks(){
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory))throw new InvalidOperationException("未启用测试目录。");
        using var db=new Store(RuntimePaths.Database);
        using var remote=new DirectoryFixture{Offline=true};
        using var creator=new NativeCreator(remote,remote);
        var pane=new CreatorWorkspace();
        Set(pane,"client",creator);
        using var listener=new CreatorCommandServer(Dispatcher.CurrentDispatcher,pane.HandleCommandAsync);
        var queue=Read<AutoQueuePanel>(pane,"queue");
        const long uid=99;
        Set(queue,"uid",uid);
        void Owner(long? id)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,
            id is {} v?new NativeIdentity(v,"隔离昵称-SENSITIVE"):null);
        void DirectoryFor(CreatorDirectory? dir)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,dir);
        const string name="list_edit_receipts";
        Task<CreatorReply> Call(object args)=>pane.HandleCommandAsync(CreatorControlProtocol.Encode(name,JsonSerializer.SerializeToElement(args)));
        async Task<JsonElement> Page(object args){
            var reply=await Call(args);if(!reply.Ok)throw new Exception(reply.State+" "+reply.Message);
            return JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
        }
        async Task<JsonElement> Mcp(object args,bool envelope){
            MethodInfo M(string s)=>typeof(CreatorMcpServer).GetMethod(s,BindingFlags.NonPublic|BindingFlags.Static)!;
            Task<object> pending;
            if(envelope)pending=(Task<object>)M("DesktopControlCallAsync").Invoke(null,
                [JsonSerializer.SerializeToElement(new{arguments=new{operation=name,arguments=args}})])!;
            else{
                var command=(string)M("BuildDesktopOperationCommand").Invoke(null,
                    [name,JsonSerializer.SerializeToElement(new{arguments=args})])!;
                pending=(Task<object>)M("QueueMutationAsync").Invoke(null,[command,true])!;
            }
            return JsonSerializer.SerializeToElement(await pending.WaitAsync(TimeSpan.FromSeconds(10)),JsonSerializerOptions.Web);
        }
        async Task<JsonElement> Row(long aid)=>(await Page(new{offset=0,limit=50,aid})).GetProperty("items")[0];
        static string State(JsonElement item)=>item.GetProperty("state").GetString()!;
        static bool Ready(JsonElement item)=>item.GetProperty("executable").GetBoolean();
        var first=new{offset=0,limit=50};
        Check((await Call(first)).State=="loginRequired","未登录不读取其他账号的原稿编辑回执");
        Owner(uid);
        Check((await Page(first)).GetProperty("total").GetInt32()==0,"空数据库无虚构的历史回执");
        foreach(var invalid in new object[]{new{limit=1},new{offset=-1,limit=1},new{offset=0,limit=51},
            new{offset=0,limit=1,aid=0},new{offset=0,limit=1,collection_id=-1},
            new{offset=0,limit=1,state="confirmed "},new{offset=0,limit=1,url="invalid"}})
            Check((await Call(invalid)).State=="invalid","严格拒绝无效分页、状态和额外字段");
        var dup=JsonDocument.Parse("""{"offset":0,"limit":2,"aid":3,"aid":5}""");
        Check((await pane.HandleCommandAsync(CreatorControlProtocol.Encode(name,dup.RootElement))).State=="invalid","拒绝重复筛选字段");
        db.UpsertLibraryShow("test","测试","测试",[],"72");
        db.SaveBangumiCalendar([new(345,"测试","测试",3,2026)]);
        db.BindBangumi("test",345);
        foreach(var p in new[]{"tracking","download","upload"})db.SetPermission("test",p,true);
        var videos=new List<DirectoryVideo>();
        CreatorDirectory DirectoryNow()=>new(DateTimeOffset.UtcNow,videos.ToArray(),[new(72,"测试",0,0,[],true)],
            Math.Max(1,(videos.Count+49)/50));
        NativeReview Save(NativeReview row){
            typeof(Store).GetMethod("WriteReview",Flags)!.Invoke(db,[row]);return row;
        }
        NativePost Post(long aid)=>db.NativePosts(uid).Single(p=>p.Aid==aid);
        NativeReview Add(int id,long collection=72,bool publicPost=false){
            var bv=TransferReviewApi.Bv(id);
            var title=$"第{id}话【SENSITIVE】";
            var t=new NativePost(uid,collection,id,title,id.ToString("X64"),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(t);
            db.AdvancePost(db.AdvancePost(t,"提交待核"),"已受理",id,bv);
            string reason=publicPost?"稿件流量受到影响":"审核退回";
            videos.Add(new(id,bv,title,publicPost?0:-2,reason));
            var r=new NativeReview(uid,collection,id,id,bv,title,0,publicPost,NativeReview.First,reason,
                @"D:\SENSITIVE\video.mp4",(1000+id).ToString("X64")){
                Input=new(@"E:\SENSITIVE\input.mkv",1920,1080,(3000+id).ToString("X64"))};
            return Save(r);
        }
        NativeArchiveReadback ReadBack(NativeReview r,long cid)=>new(uid,r.Aid,r.Bvid,r.Title,-30,"审核中","",1,605,cid,1,1,false,true){OwnerConfirmed=true};
        var a=Add(11);DirectoryFor(DirectoryNow());
        Check(State(await Row(11))=="deferred"&&!Ready(await Row(11)),"修订文件和锁定文案不能证明正在传输或不可编辑");
        var wrong=a with{Uid=100};queue.SetEditActivity(wrong,"transmitting");
        Check(State(await Row(11))=="deferred","其他账号的实时事件不能命中当前稿件");
        queue.SetEditActivity(a with{Bvid=TransferReviewApi.Bv(151)},"transmitting");
        Check(State(await Row(11))=="deferred","其他 BV 的实时活动不算本稿传输");
        foreach(var (phase,state) in new[]{("checking","checking"),("transmitting","transmitting"),
            ("waitingCommit","waiting_commit"),("submitting","submitting")}){
            queue.SetEditActivity(a,phase);
            var item=await Row(11);
            Check(State(item)==state&&item.GetProperty("active").GetBoolean()&&!Ready(item),"仅采用工作台同一稿实时状态 "+state);
        }
        queue.EndEditActivity(a);
        var pending=db.BeginOriginalEdit(Post(11),a,812,800);
        var uncertain=await Row(11);
        Check(State(uncertain)=="unconfirmed"&&uncertain.GetProperty("expectedCid").GetInt64()==812&&
            uncertain.GetProperty("confirmedCid").ValueKind==JsonValueKind.Null&&!Ready(uncertain),"已登记发送不能误判受理或新 CID");
        var accepted=db.FinishOriginalEdit(pending,NativeEditOutcome.Submitted);
        Check(!db.MatchOriginalEdit(Post(11),accepted,ReadBack(a,800))&&State(await Row(11))=="accepted",
            "受理后仍读到旧 CID，保留回执待查");
        Check(db.MatchOriginalEdit(Post(11),accepted,ReadBack(a,812)),"真实业务回读写入同稿新 CID 历史表");
        var verified=await Row(11);
        Check(State(verified)=="confirmed"&&verified.GetProperty("confirmedCid").GetInt64()==812&&
            verified.GetProperty("beforeCid").GetInt64()==800&&!Ready(verified),"同一稿 CID 的独立读回与当前审核状态分开");
        var second=Save(a with{Attempt=1,Action=NativeReview.Second,Digest=4000.ToString("X64")});
        var secondPending=db.BeginOriginalEdit(Post(11),second,760,812);
        Check(db.MatchOriginalEdit(Post(11),secondPending,ReadBack(second,760)),"受理响应缺失仍可以同稿 CID 读回确认");
        var both=(await Page(new{offset=0,limit=10,aid=11})).GetProperty("items");
        Check(both.GetArrayLength()==2&&both[0].GetProperty("confirmedCid").GetInt64()==760&&
            !both[0].GetProperty("acceptanceRecorded").GetBoolean()&&both[1].GetProperty("historical").GetBoolean()&&
            both[1].GetProperty("confirmedCid").GetInt64()==812,"历史同稿两次替换逐条保留，不能按 CID 大小猜测顺序");
        var traffic=Add(12,publicPost:true);
        var marker=new NativeTrafficEdit(uid,12,traffic.Bvid,72,12,traffic.Digest,501,200,605,
            NativeTrafficEdit.Editing,DateTimeOffset.UtcNow.AddHours(-2));
        var staged=Save(traffic with{Edit=marker});
        var sent=db.BeginOriginalEdit(Post(12),staged,502,501);
        var earlier=Save(sent with{PendingEdit=sent.PendingEdit! with{Sent=DateTimeOffset.UtcNow.AddHours(-1)}});
        var accepted2=db.FinishOriginalEdit(earlier,NativeEditOutcome.Submitted);
        Check(db.MatchOriginalEdit(Post(12),accepted2,ReadBack(traffic,502)),"流量修订同稿新 CID 已回读");
        var wait=await Row(12);
        Check(State(wait)=="traffic_recheck"&&wait.GetProperty("confirmedCid").GetInt64()==502&&
            wait.GetProperty("recheckAt").GetDateTimeOffset()==earlier.PendingEdit!.Sent+NativeTrafficEdit.Delay,
            "受理、核实和等待流量复查可同时表达");
        var watching=db.NativeReviews(uid).Single(r=>r.Aid==12);
        Save(watching with{Action=NativeReview.Public,Edit=watching.Edit! with{Phase=NativeTrafficEdit.Restored,Checked=DateTimeOffset.UtcNow}});
        Check(State(await Row(12))=="restored","只有结构化复查结果才能报流量恢复");
        Save(watching with{Action=NativeReview.Second,Edit=watching.Edit! with{Phase=NativeTrafficEdit.Alternate,Checked=DateTimeOffset.UtcNow}});
        Check(State(await Row(12))=="traffic_alternate","已受理后仍限流不能误报平台不可编辑");
        var denied=Add(13,publicPost:true);
        Save(denied with{Action=NativeReview.Second,Edit=marker with{Aid=13,Episode=13,Bvid=denied.Bvid,
            FirstDigest=denied.Digest,Phase=NativeTrafficEdit.Alternate,Checked=DateTimeOffset.UtcNow}});
        Check(State(await Row(13))=="unavailable","明确单稿不可编辑才转核验另投条件");
        Save(Add(14) with{Reason="权利人投诉 https://sensitive.invalid/?cookie=SENSITIVE"});
        Save(Add(15) with{Reason="账号限制投稿"});
        Save(Add(16) with{Action=NativeReview.SexualHold});
        Save(Add(17) with{Output="",Digest="",Input=null});
        var ordinary=Add(18);Add(19,73);
        videos.RemoveAll(v=>v.Aid==19);
        var current=DirectoryNow();DirectoryFor(current);
        Check(State(await Row(14))=="rights_restricted"&&State(await Row(15))=="permission_restricted"&&
            State(await Row(16))=="review_hold","版权、投稿权限和审核停投分别呈现");
        Check(State(await Row(17))=="waiting_render"&&State(await Row(19))=="original_missing","等待出片和完整目录原稿缺失独立");
        DirectoryFor(current with{Captured=DateTimeOffset.UtcNow.AddHours(-2)});
        Check(State(await Row(19))!="original_missing"&&(await Row(19)).GetProperty("originalStatus").GetString()=="unverified",
            "陈旧目录不得断言缺稿");
        DirectoryFor(current);
        db.SetScopePaused("show","test",true);
        Check(State(await Row(18))=="user_hold"&&!Ready(await Row(18)),"用户暂停的节目不可执行");
        db.SetScopePaused("show","test",false);
        var evidence=db.ReadEditJournal(uid,18,72,current,_=>new(null,false,true,false,false),DateTimeOffset.UtcNow);
        Check(evidence.Rows.Single() is {State:"queued",Executable:true},"同一绑定和修订均有效，且执行名单中有该稿时可补档");
        var withdrawn=db.ReadEditJournal(uid,18,72,current,_=>new(null,true,false,false,true),DateTimeOffset.UtcNow);
        Check(withdrawn.Rows.Single() is {State:"unavailable",Executable:false},"另投仍受暂缓或权限门控，不因不可编辑自动宣告可执行");
        Save(ordinary with{PendingEdit=new(400,DateTimeOffset.UtcNow,true,400)});
        var bad=await Row(18);
        Check(State(bad)=="unknown"&&bad.GetProperty("expectedCid").ValueKind==JsonValueKind.Null,"相同新旧 CID 不构成受理证据");
        Save(ordinary);
        var all=await Page(first);
        var privacy=all.GetRawText();
        Check(!privacy.Contains("SENSITIVE")&&!privacy.Contains("http")&&!privacy.Contains(ordinary.Digest)&&
            !privacy.Contains("cookie")&&!privacy.Contains("api/"),"不回传标题、路径、原始文案、网址、凭据或文件指纹");
        var combined=await Page(new{offset=0,limit=1,collection_id=72,aid=11,state="confirmed"});
        Check(combined.GetProperty("has_more").GetBoolean()&&combined.GetProperty("total").GetInt32()==2&&
            (await Page(new{offset=1,limit=1,collection_id=72,aid=11,state="confirmed"}))
                .GetProperty("items")[0].GetProperty("historical").GetBoolean(),"组合筛选和历史回执分页稳定");
        Check((await Page(new{offset=0,limit=1,aid=11,collection_id=73})).GetProperty("total").GetInt32()==0,
            "不同合集下的同集不串稿");
        var before=db.NativeReviews(uid);var logs=db.RecentEvents(100);
        foreach(bool envelope in new[]{false,true}){
            var routed=await Mcp(new{offset=0,limit=10,aid=11},envelope);
            Check(routed.GetProperty("accepted").GetBoolean()&&routed.GetProperty("snapshot").GetProperty("items")[0]
                .GetProperty("confirmedCid").GetInt64()==760,"隔离管道读取同稿新 CID · "+(envelope?"desktop_control":"独立工具"));
        }
        Check(db.NativeReviews(uid).SequenceEqual(before)&&logs.SequenceEqual(db.RecentEvents(100))&&
            remote.Requests==0&&remote.Writes==0,"监控不会请求平台、更新回执或追加事件");
        // Two real, independently read back edits on the same original.
        // Attempt=2 on its own proves neither eligibility nor a series stop.
        void OrdinaryLastReturn(int n,bool correctable){
            string why=correctable?"审核退回 · 请调整画面后重新提交":"审核退回";
            var row=Add(n);
            videos[^1]=videos[^1] with{Reason=why};
            long cid=10000+n*10;
            for(int attempt=0;attempt<2;attempt++){
                var ready=Save(row with{Attempt=attempt,Action=attempt==0?NativeReview.First:NativeReview.Second,
                    Reason=why,Output=System.IO.Path.Combine(RuntimePaths.TestDirectory!,$"edit-{n}-{attempt}.mp4"),
                    Digest=(10000+n*10+attempt).ToString("X64")});
                var post=Post(n);
                var sent=db.FinishOriginalEdit(db.BeginOriginalEdit(post,ready,cid+1,cid),NativeEditOutcome.Submitted);
                if(!db.MatchOriginalEdit(post,sent,ReadBack(ready,++cid)))throw new Exception("隔离修订回执未匹配");
            }
        }
        int[] oldEpisodes=[23,29,35];
        foreach(int n in oldEpisodes)OrdinaryLastReturn(n,false);
        OrdinaryLastReturn(41,true);
        var updated=DirectoryNow();
        db.ObserveReviews(uid,updated);
        db.ObserveReviews(uid,updated);
        DirectoryFor(updated);
        var rows=db.NativeReviews(uid);
        var oldStops=rows.Where(x=>oldEpisodes.Contains(x.Episode)).ToArray();
        var fallback=rows.Single(x=>x.Aid==41);
        Check(oldStops.Length==3&&oldStops.All(x=>x is {Action:NativeReview.Stop,Attempt:2,SeriesRound:null,AutoSplit:null})&&
            db.NativeSeriesHolds(uid).Length==0&&db.Shows().Single(s=>s.Id=="test") is {Tracking:true,Download:true,Upload:true}&&
            State(await Row(23))=="review_hold"&&State(await Row(18))=="deferred",
            "三集普通末档退回不触发整部终局，缺少明确修改建议的集不自动转分 P");
        var next=await Row(41);
        var live=db.ReadEditJournal(uid,41,72,updated,_=>new(null,false,true,false,false),DateTimeOffset.UtcNow)
            .Rows.Single(x=>!x.Historical);
        Check(fallback.PendingEpisodeSplit&&fallback.AutoSplit?.OriginalDigest==Post(41).Sha256&&
            State(next)=="deferred"&&!Ready(next)&&next.GetProperty("reason").GetString()!.Contains("待转分 P")&&
            next.GetProperty("confirmedCid").GetInt64()==10412&&
            live is {State:"deferred",Executable:false}&&live.ExecutionReason.Contains("待转分 P"),
            "明确可修改的普通末档仅待转本集分 P，保留同稿 CID，不冒充审核停投或可执行");
        Save(fallback with{AutoSplit=fallback.AutoSplit! with{OriginalDigest=new string('E',64)}});
        Check(State(await Row(41))=="review_hold"&&!Ready(await Row(41)),
            "其他成片摘要的单集转轨提案不适用于当前回执");
        Save(fallback with{Reason="权利人投诉"});
        Check(State(await Row(41))=="rights_restricted"&&!Ready(await Row(41)),
            "同集有旧转轨提案时仍优先展示明确权利限制");
        Save(fallback);
        var noEdit=db.ReadEditJournal(uid,41,72,updated,_=>new(null,true,true,false,false),DateTimeOffset.UtcNow)
            .Rows.Single(x=>!x.Historical);
        Check(noEdit is {State:"unavailable",Executable:false}&&noEdit.ExecutionReason.Contains("不可编辑"),
            "同稿已有不可编辑证据不能用待转分 P 覆盖");
        db.SetScopePaused("upload","",true);
        var manualPause=await Row(41);
        Check(!Ready(manualPause)&&manualPause.GetProperty("executionReason").GetString()!.Contains("暂停"),
            "人工暂停自动投稿不误报为平台限额");
        db.SetScopePaused("upload","",false);
        db.SetPermission("test","upload",false);
        Check(db.NativeSeriesHolds(uid).Length==0&&State(await Row(18))=="user_hold"&&State(await Row(41))=="user_hold"&&
            !Ready(await Row(41)),"用户主动关闭投稿优先于待转分 P，不生成审核停投凭据");

        // This reader must still understand both on-disk generations. The
        // actual three-episode CID threshold is exercised by EditHistoryTests.
        void FixtureSql(string sql,params object[] args)=>typeof(Store).GetMethod("Exec",Flags)!.Invoke(db,[sql,args]);
        var legacy=new NativeSeriesHold(uid,72,"test",345,"测试","第 23、29、35 集各退回至少三次，累计三集停投",
            DateTimeOffset.UtcNow,rows.Length);
        FixtureSql("INSERT INTO native_series_holds(uid,season,show_id,active,resume_seq,record) VALUES($0,72,'test',1,0,$1)",
            uid,JsonSerializer.Serialize(legacy));
        Check(db.NativeSeriesHolds(uid).Single()==legacy&&!db.FinalSeriesBlocked(uid,"test",345,72)&&
            db.Shows().Single(s=>s.Id=="test") is {Tracking:true,Download:true,Upload:false}&&
            State(await Row(18))=="review_hold"&&!Ready(await Row(18)),
            "旧版三集自动停投可回读，保持追踪和下载，与用户主动关闭投稿分开");
        var final=legacy with{Final=true,Reason="第 23、29、35 话分 P 档位全部用尽，整部最终停投。"};
        FixtureSql("UPDATE native_series_holds SET record=$0 WHERE uid=$1 AND season=72 AND show_id='test'",
            JsonSerializer.Serialize(final),uid);
        FixtureSql("UPDATE shows SET tracking=0,download=0,upload=0 WHERE id='test'");
        Check(db.FinalSeriesBlocked(uid,"test",345,72)&&!db.FinalSeriesBlocked(100,"test",345,72)&&
            State(await Row(18))=="review_hold"&&State(await Row(41))=="review_hold"&&!Ready(await Row(41))&&
            remote.Requests==0&&remote.Writes==0,
            "整部最终停投优先于单集待转分 P，保留账号边界且不访问平台");
        for(int n=50;n<105;n++)Add(n);
        DirectoryFor(DirectoryNow());
        var full=(await Mcp(first,true)).GetProperty("snapshot");
        Check(full.GetProperty("items").GetArrayLength()==50&&full.GetProperty("has_more").GetBoolean(),
            "五十条原稿回执可从隔离管道读取，后续页明确提示");
        typeof(Store).GetMethod("Exec",Flags)!.Invoke(db,[
            "UPDATE native_edit_history SET record=$0 WHERE uid=$1 AND aid=$2 AND cid=$3",
            new object[]{JsonSerializer.Serialize(accepted with{Bvid=TransferReviewApi.Bv(151)}),uid,11,812}]);
        var wrongProof=await Page(new{offset=0,limit=50,aid=11});
        Check(wrongProof.GetProperty("summary").GetProperty("confirmed").GetInt32()==1&&
            wrongProof.GetProperty("summary").GetProperty("unverifiedRecords").GetInt32()==1&&
            wrongProof.GetProperty("items").EnumerateArray().Any(x=>x.GetProperty("confirmedCid").ValueKind==JsonValueKind.Number&&
                x.GetProperty("confirmedCid").GetInt64()==760),
            "历史行 BV 与同稿回执不一致时不承认该行，不影响另一次已独立核实的替换");
        Owner(100);
        Check((await Page(first)).GetProperty("total").GetInt32()==0,"换账号不读取原账号的当前和历史记录");
    }
}
