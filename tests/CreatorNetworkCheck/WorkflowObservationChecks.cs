using System.IO;
using System.Text.Json;
using System.Reflection;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void WorkflowObservationChecks(){
        var pane=new CreatorWorkspace();
        JsonElement Snapshot(){
            using var document=JsonDocument.Parse(pane.HandleCommand("status").Line());
            return document.RootElement.Clone();
        }
        var initial=Snapshot();
        Check(initial.TryGetProperty("workflow",out var runtime)&&runtime.ValueKind==JsonValueKind.Object,
            "未同步队列也能独立观察运行门控，不把历史快照冒充实时状态");
        Check(runtime.GetProperty("source").GetString()=="live_desktop_memory"&&runtime.GetProperty("current").GetBoolean()&&
            runtime.GetProperty("gate").GetProperty("state").GetString()=="loginRequired"&&
            runtime.GetProperty("gate").GetProperty("submissionBlocked").GetBoolean(),
            "未登录明确门控，状态读取不申请投稿授权");
        var stages=runtime.GetProperty("stages").EnumerateArray().Select(x=>x.GetProperty("stage").GetString()).ToArray();
        Check(new[]{"sourceWatch","download","render","upload","receipt","membership"}.All(stages.Contains),
            "查集、下载、GPU出片、投稿、回执和合集各有独立观测入口");
        var projection=typeof(CreatorMcpServer).GetMethod("WorkflowRuntime",BindingFlags.Static|BindingFlags.NonPublic)!;
        JsonElement Project(JsonElement source){
            using var output=JsonDocument.Parse(JsonSerializer.Serialize(projection.Invoke(null,[source])));
            return output.RootElement.Clone();
        }
        var projected=Project(initial);
        var projectedJson=JsonSerializer.Serialize(projected);
        Check(projectedJson.Contains("live_desktop_memory")&&projectedJson.Contains("loginRequired")&&
            !projectedJson.Contains("accountUid")&&!projectedJson.Contains(@"E:\"),
            "MCP 明确投影实时状态、门控及脱敏字段，不泄露账号标识和磁盘路径");
        Check(runtime.GetProperty("lastIssue").ValueKind==JsonValueKind.Null&&
            projected.GetProperty("lastIssue").ValueKind==JsonValueKind.Null,
            "没有实时故障时桌面与 MCP 明确返回 lastIssue=null，不借用历史事件");
        using(var legacy=JsonDocument.Parse("{\"ok\":true,\"state\":\"waiting\"}"))
            Check(projection.Invoke(null,[legacy.RootElement])==null,
                "旧版桌面没有阶段快照时明确返回空，不虚构工作空闲或权限开放");
        var worker=new WorkerRenderActivity(42,3,5,"星港",7,DateTimeOffset.UtcNow);
        pane.ObserveWorkerRender(worker);
        JsonElement RenderStage()=>Project(Snapshot()).GetProperty("stages").EnumerateArray()
            .Single(x=>x.GetProperty("stage").GetString()=="render");
        Check(RenderStage().GetProperty("state").GetString()=="rendering"&&
            RenderStage().GetProperty("message").GetString()!.Contains("星港 · 第 7 话"),
            "桌面未发起出片时，MCP 仍能看到在岗 Worker 的本轮集号");
        Check(!(worker with{Job=6}).CompletedSince(worker)&&(worker with{Completed=4}).CompletedSince(worker)&&
            !(worker with{Generation=43,Completed=0}).CompletedSince(worker),
            "仅本轮新增的完工记录发出唤醒，新任务领取和换代清空不触发");
        pane.ObserveWorkerRender(worker with{At=DateTimeOffset.UtcNow.AddMinutes(-1)});
        Check(RenderStage().GetProperty("state").GetString()=="idle","过期的工作进程心跳不冒充实时编码");
        pane.ObserveWorkerRender(null);
        Check(RenderStage().GetProperty("state").GetString()=="idle"&&!Read<bool>(pane,"renderReady"),
            "未启动全流程的后台观察不能打开投稿授权或唤醒排片");
        WorkflowIssueProjectionChecks(pane,Snapshot,Project);
        ProcessIdentityProjectionChecks(initial);
        using var fixture=new DirectoryFixture();
        using var creator=new NativeCreator(fixture,fixture);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        Set(pane,"client",creator);
        Set(pane,"autoState","held");
        Read<System.Windows.Controls.TextBlock>(pane,"automaticHint").Text="分片合并未确认，尚未提交。";
        var held=Snapshot();
        Check(held.GetProperty("workflow").GetProperty("gate").GetProperty("state").GetString()=="held"&&
            held.GetProperty("workflow").GetProperty("gate").GetProperty("reason").GetString()!.Contains("分片合并"),
            "故障解除布防后仍报告实际暂停原因，不能改写成未授权");
        var currentIdentity=CreatorProcessIdentity.Current;
        Check(held.TryGetProperty("identity",out var identity)&&identity.GetProperty("processId").GetInt32()==Environment.ProcessId&&
            identity.GetProperty("appVersion").GetString()==currentIdentity.AppVersion&&
            !string.IsNullOrWhiteSpace(currentIdentity.AppVersion)&&!currentIdentity.AppVersion.Contains('+')&&
            identity.GetProperty("buildKind").GetString()==(RuntimePaths.IsInstalled?"installed":"development")&&
            identity.GetProperty("pipeProtocolVersion").GetString()=="creator-pipe-v1"&&
            identity.GetProperty("instanceId").GetString()==currentIdentity.InstanceId&&
            identity.GetProperty("startedAt").GetDateTimeOffset()==currentIdentity.StartedAt&&
            currentIdentity.StartedAt<=DateTimeOffset.UtcNow&&
            Guid.TryParseExact(identity.GetProperty("instanceId").GetString(),"N",out _),
            "状态回执报告实际进程、实例、应用版本和 pipe 协议");
        Set(pane,"autoState","idle");
        var due=DateTimeOffset.UtcNow.AddHours(24);
        Set(pane,"quotaOwner",99L);Set(pane,"quotaUntil",due);
        var gate=Snapshot().GetProperty("workflow").GetProperty("gate");
        Check(gate.GetProperty("quotaUntil").GetDateTimeOffset()==due&&gate.GetProperty("state").GetString()=="unarmed"&&
            !gate.GetProperty("armed").GetBoolean(),"投稿额度期限可观察，未布防仍不自动获得授权");
        Set(pane,"postingFrequencyUntil",due.AddMinutes(1));
        gate=Snapshot().GetProperty("workflow").GetProperty("gate");
        Check(gate.GetProperty("frequencyUntil").GetDateTimeOffset()==due.AddMinutes(1)&&
            gate.GetProperty("quotaUntil").GetDateTimeOffset()==due,"每日额度和投稿频率限制独立呈现");
        Set(pane,"quotaUntil",DateTimeOffset.UtcNow.AddSeconds(-1));
        Set(pane,"postingFrequencyUntil",DateTimeOffset.UtcNow.AddSeconds(-1));
        gate=Snapshot().GetProperty("workflow").GetProperty("gate");
        Check(gate.GetProperty("quotaUntil").ValueKind==JsonValueKind.Null&&
            gate.GetProperty("frequencyUntil").ValueKind==JsonValueKind.Null,"到期门控不继续呈现为有效限制");
        Check(fixture.Writes==0&&!pane.ContinuousRunning,"整个观测回归没有平台写入，也没有开启自动投稿");
        MembershipWriteActivityChecks(pane,Snapshot);
        PersistedPostingGateChecks(pane,creator,Snapshot,Project);
        Check(fixture.Writes==0&&!pane.ContinuousRunning,"启动期限观测没有平台写入，隔离授权已移除");
    }

    static void PersistedPostingGateChecks(CreatorWorkspace pane,NativeCreator creator,
        Func<JsonElement> snapshot,Func<JsonElement,JsonElement> project){
        var previous=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅使用隔离库");
        var account=typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!;
        var original=creator.Account;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(previous,"gate-observation")).FullName;
        try{
            using var db=new Store(RuntimePaths.Database);
            db.UpsertLibraryShow("local","星港","星港",[],"72");
            db.SaveBangumiCalendar([new(901,"星港","星港",1,2026)]);
            db.BindBangumi("local",901);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("local",key,true);
            db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
            db.StartDrill();
            var now=DateTimeOffset.UtcNow;
            var permit=NativeAutoSlot.Arm(db,99,new NativeCategory(1,"动画","动画综合"),true,now,true);
            var frequency=db.StartSubmissionFrequencyHold(99,now);
            var quota=db.StartUploadQuota(100,now);
            db.HoldPreupload(101,now,now.AddMinutes(7));
            db.StartSubmissionFrequencyHold(102,now.AddHours(-25));
            db.StartSubmissionFrequencyHold(103,now);
            using(var conn=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
                conn.Open();
                using var command=conn.CreateCommand();
                command.CommandText="UPDATE native_submission_frequency SET until_utc=9223372036854775807 WHERE uid=103";
                command.ExecuteNonQuery();
            }
            Set(pane,"quotaUntil",null);
            Set(pane,"postingFrequencyUntil",null);
            Set(pane,"preuploadUntil",null);
            Set(pane,"startRequested",true);
            var starting=pane.CaptureWorkflowRuntime().Gate;
            Check(starting is {State:"starting",Armed:false,SubmissionBlocked:true}&&starting.FrequencyUntil==frequency,
                "启动目录尚未就绪也能观察账号限频，不更改未授权状态");
            Set(pane,"startRequested",false);
            Set(pane,"slot",permit);
            var gate=project(snapshot()).GetProperty("gate");
            Check(gate.GetProperty("state").GetString()=="frequencyWait"&&gate.GetProperty("submissionBlocked").GetBoolean()&&
                gate.GetProperty("frequencyUntil").GetDateTimeOffset()==frequency&&gate.GetProperty("quotaUntil").ValueKind==JsonValueKind.Null,
                "首次完成布防即向 MCP 报告已落库的限频，无需等首次自动投稿检查");
            var memo=Read<object>(pane,"observedPostingLimits");
            for(int i=0;i<8;i++)pane.CaptureWorkflowRuntime();
            Check(memo!=null&&ReferenceEquals(memo,Read<object>(pane,"observedPostingLimits"))&&
                ReferenceEquals(permit,Read<object>(pane,"slot"))&&
                new[]{"quotaUntil","postingFrequencyUntil","preuploadUntil","nextAfterReceipt"}.All(k=>Member(pane,k).GetValue(pane)==null)&&
                db.SubmissionFrequencyUntil(99,now)==frequency,"高频查询复用只读快照，不改变授权、调度、下次轮询及库内期限");
            CreatorWorkflowGateSnapshot Switch(long uid){
                account.SetValue(creator,new NativeIdentity(uid,"offline"));
                return pane.CaptureWorkflowRuntime().Gate;
            }
            var other=Switch(100);
            Check(other is {State:"quotaWait",FrequencyUntil:null}&&other.QuotaUntil==quota,
                "切换账号立即重读日额度，不显示上一账号限频");
            Check(Switch(101) is {State:"preuploadWait",SubmissionBlocked:true,QuotaUntil:null,FrequencyUntil:null},
                "预上传等待独立于日额度和投稿限频");
            Check(Switch(102) is {State:"open",SubmissionBlocked:false,FrequencyUntil:null},
                "已到期的库内限制不能延长");
            Check(Switch(103) is {State:"limitCheck",SubmissionBlocked:true,FrequencyUntil:null},
                "越界期限不显示为开放，也不捏造截止时间");
            db.SetScopePaused("upload","",true);
            Check(Switch(99) is {State:"uploadPaused",SubmissionBlocked:true},"本机已暂停投稿时保留手动暂停优先级");
            RuntimePaths.TestDirectory=Path.Combine(previous,"gate-missing");
            Check(pane.CaptureWorkflowRuntime().Gate is {State:"limitCheck",SubmissionBlocked:true}&&
                !File.Exists(RuntimePaths.Database),"观察期间库不可用应报告待核，不初始化新库");
        }finally{
            Set(pane,"slot",null);
            Set(pane,"startRequested",false);
            Set(pane,"observedPostingLimits",null);
            account.SetValue(creator,original);
            RuntimePaths.TestDirectory=previous;
        }
    }

    static void WorkflowIssueProjectionChecks(CreatorWorkspace pane,Func<JsonElement> snapshot,Func<JsonElement,JsonElement> project){
        var at=DateTimeOffset.UtcNow.AddMinutes(-1);
        var issue=new CreatorWorkflowIssueSnapshot(at,"transfer",1234,8,"UPLOAD_TIMEOUT","上传等待已到期",true);
        Set(pane,"lastWorkflowIssue",issue);
        var desktop=snapshot();
        var liveIssue=desktop.GetProperty("workflow").GetProperty("lastIssue");
        var mcpIssue=project(desktop).GetProperty("lastIssue");
        bool Matches(JsonElement value)=>value.GetProperty("at").GetDateTimeOffset()==at&&
            value.GetProperty("stage").GetString()==issue.Stage&&value.GetProperty("subject").GetInt32()==issue.Subject&&
            value.GetProperty("episode").GetInt32()==issue.Episode&&value.GetProperty("code").GetString()==issue.Code&&
            value.GetProperty("reason").GetString()==issue.Reason&&value.GetProperty("deferred").GetBoolean()==issue.Deferred;
        Check(Matches(liveIssue)&&Matches(mcpIssue)&&mcpIssue.EnumerateObject().Count()==7,
            "实时最近故障完整保留时间、阶段、作品、集号、错误码、原因与暂缓标记");
        Set(pane,"lastWorkflowIssue",issue with{Stage=@"E:\private\transfer",Code="av12345678",Reason="Cookie: fixture-secret"});
        var sanitized=project(snapshot()).GetProperty("lastIssue");
        Check(sanitized.GetProperty("stage").GetString()=="[本机路径]"&&
            sanitized.GetProperty("code").GetString()=="[稿件编号]"&&
            sanitized.GetProperty("reason").GetString()=="[敏感详情已隐藏]"&&
            !sanitized.GetRawText().Contains("fixture-secret",StringComparison.Ordinal),
            "MCP 最近故障投影隐藏磁盘路径、稿件编号和含凭据的异常详情");
        using(var absent=JsonDocument.Parse("{\"workflow\":{\"gate\":{}}}"))
        using(var nullIssue=JsonDocument.Parse("{\"workflow\":{\"gate\":{},\"lastIssue\":null}}"))
            Check(project(absent.RootElement).GetProperty("lastIssue").ValueKind==JsonValueKind.Null&&
                project(nullIssue.RootElement).GetProperty("lastIssue").ValueKind==JsonValueKind.Null,
                "旧版没有最近故障字段或显式为空时 MCP 保留未知，不合成故障");
        Set(pane,"lastWorkflowIssue",null);
    }

    static void ProcessIdentityProjectionChecks(JsonElement desktop){
        var projection=typeof(CreatorMcpServer).GetMethod("ProcessIdentity",BindingFlags.Static|BindingFlags.NonPublic)!;
        var source=desktop.GetProperty("identity");
        using(var result=JsonDocument.Parse(JsonSerializer.Serialize(projection.Invoke(null,[desktop])))){
            var actual=result.RootElement;
            Check(actual.EnumerateObject().Count()==6&&
                new[]{"appVersion","buildKind","instanceId","pipeProtocolVersion"}.All(key=>
                    actual.GetProperty(key).GetString()==source.GetProperty(key).GetString())&&
                actual.GetProperty("processId").GetInt32()==Environment.ProcessId&&
                actual.GetProperty("startedAt").GetDateTimeOffset()==source.GetProperty("startedAt").GetDateTimeOffset(),
                "MCP 桌面身份投影保留实际版本、构建类型、进程、实例、启动时间和协议");
        }
        Check(new[]{"{}","{\"identity\":null}","{\"identity\":\"legacy\"}"}.All(json=>{
            using var legacy=JsonDocument.Parse(json);return projection.Invoke(null,[legacy.RootElement])==null;
        }),"旧版缺少身份或身份无效时 MCP 明确返回空，不冒用监控进程身份");
        using var unsafeIdentity=JsonDocument.Parse(JsonSerializer.Serialize(new{identity=new{
            appVersion="Cookie: fixture-secret",buildKind=@"E:\private\build",processId=73,
            instanceId="uid=12345678",startedAt="not-a-date",pipeProtocolVersion="creator-pipe-v1",extra="fixture-extra"
        }}));
        using var safeIdentity=JsonDocument.Parse(JsonSerializer.Serialize(projection.Invoke(null,[unsafeIdentity.RootElement])));
        var safe=safeIdentity.RootElement;
        Check(safe.GetProperty("appVersion").GetString()=="[敏感详情已隐藏]"&&
            safe.GetProperty("buildKind").GetString()=="[本机路径]"&&
            safe.GetProperty("instanceId").GetString()=="[账号编号]"&&
            safe.GetProperty("processId").GetInt32()==73&&safe.GetProperty("startedAt").ValueKind==JsonValueKind.Null&&
            !safe.TryGetProperty("extra",out _),
            "MCP 身份只投影允许字段并脱敏自由文本，无效启动时间保留为空");
    }

    static void MembershipWriteActivityChecks(CreatorWorkspace pane,Func<JsonElement> snapshot){
        var startDefinition=typeof(CreatorWorkspace).GetMethods(Flags).Single(x=>x.Name=="TrackMembershipWrite"&&x.IsGenericMethodDefinition);
        var start=startDefinition.MakeGenericMethod(typeof(int));
        async Task<T> Track<T>(string stage,Func<Task<T>> work)=>(T)(await ((Task<T>)start.Invoke(pane,[stage,work])!).ConfigureAwait(false));
        TaskCompletionSource<int> First()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first=First();var second=First();
        var one=Track("读取合集与稿件",()=>first.Task);
        Check(Read<int>(pane,"membershipWritesInFlight")==1&&Read<string>(pane,"membershipWriteStage")=="读取合集与稿件",
            "真实合集核对任务开始后发布单独的 reconciliation 活动");
        var activeStage=snapshot().GetProperty("workflow").GetProperty("stages").EnumerateArray()
            .Single(x=>x.GetProperty("stage").GetString()=="membership");
        Check(activeStage.GetProperty("state").GetString()=="reconciling"&&
            activeStage.GetProperty("active").GetBoolean()&&
            activeStage.GetProperty("message").GetString()=="读取合集与稿件",
            "实时快照将真正的合集核对标记为 reconciling，而不是元数据计划检查");
        var two=Track("恢复排序待核",()=>second.Task);
        Check(Read<int>(pane,"membershipWritesInFlight")==2&&Read<string>(pane,"membershipWriteStage")=="恢复排序待核",
            "并发合集核对各自登记，展示最近登记的活动阶段");
        first.SetResult(1);
        Check(one.GetAwaiter().GetResult()==1&&Read<int>(pane,"membershipWritesInFlight")==1&&
            Read<string>(pane,"membershipWriteStage")=="恢复排序待核",
            "一个合集核对结束不会清除另一个仍在运行的活动");
        second.SetResult(2);
        Check(two.GetAwaiter().GetResult()==2&&Read<int>(pane,"membershipWritesInFlight")==0&&
            Read<string>(pane,"membershipWriteStage")=="",
            "最后一个合集核对正常完成后活动计数归零");
        try{Track("模拟回读异常",()=>Task.FromException<int>(new IOException("fixture"))).GetAwaiter().GetResult();}
        catch(IOException){}
        Check(Read<int>(pane,"membershipWritesInFlight")==0,"回读异常通过 finally 清除合集活动");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        try{Track("模拟取消",()=>Task.FromCanceled<int>(cancel.Token)).GetAwaiter().GetResult();}
        catch(OperationCanceledException){}
        Check(Read<int>(pane,"membershipWritesInFlight")==0,"取消通过 finally 清除合集活动");
    }
}
