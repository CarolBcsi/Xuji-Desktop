using System.Reflection;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program
{
    // Entry signature for Program.Main: static void QueueGroupingChecks().
    // It exercises AutoQueuePanel.BuildWorkflowGroups through its internal
    // reflection boundary so the test remains independent of a live WPF page.
    static void QueueGroupingChecks()
    {
        var build = typeof(AutoQueuePanel).GetMethod(
            "BuildWorkflowGroups", Flags | BindingFlags.Static);
        Check(build != null, "队列分组测试入口找到内部分组函数");

        CreatorQueueWorkflowGroup[] Groups(params CreatorQueueWorkflowItem[] items)
            => (CreatorQueueWorkflowGroup[])build!.Invoke(null, [items])!;

        var sameCollection = Groups(
            Item("72", "72", 1, CreatorQueueWorkflowStates.WaitingRender, ready: false),
            Item("72", "侦探已经死了。 第二季", 2, CreatorQueueWorkflowStates.Ready, ready: true));
        Check(sameCollection.Length == 1 && sameCollection[0].Collection == "72" &&
              sameCollection[0].Show == "侦探已经死了。 第二季" &&
              sameCollection[0].TotalCount == 2 && sameCollection[0].ExecutableCount == 1 &&
              sameCollection[0].WaitingRenderCount == 1,
              "同一合集的数字后备名称与已解析名称合并，并保留状态计数");

        var fallbackAndTitle = Groups(
            Item("701", "701", 1, CreatorQueueWorkflowStates.Blocked, review: true),
            Item("701", "隔离作品", 2, CreatorQueueWorkflowStates.Completed),
            Item("701", "隔离作品", 3, CreatorQueueWorkflowStates.AwaitingReceipt));
        Check(fallbackAndTitle.Length == 1 && fallbackAndTitle[0].Show == "隔离作品" &&
              fallbackAndTitle[0].TotalCount == 3 && fallbackAndTitle[0].HeldCount == 1 &&
              fallbackAndTitle[0].NeedsReviewCount == 1,
              "同一合集优先采用非数字作品名且不丢失暂缓与复核汇总");

        var separateCollections = Groups(
            Item("701", "隔离作品", 1, CreatorQueueWorkflowStates.Ready, ready: true),
            Item("702", "隔离作品", 1, CreatorQueueWorkflowStates.Ready, ready: true),
            Item("701", "隔离作品", 2, CreatorQueueWorkflowStates.WaitingDownload));
        Check(separateCollections.Length == 2 &&
              separateCollections.Select(x => x.Collection).SequenceEqual(["701", "702"]) &&
              separateCollections[0].TotalCount == 2 && separateCollections[1].TotalCount == 1,
              "不同合集编号仍保持独立分组及输入顺序");

        var collectionBacklog = Groups(
            Item("72", "作品", 1, CreatorQueueWorkflowStates.Membership) with { Stage = "等待排序" },
            Item("72", "作品", 2, CreatorQueueWorkflowStates.Membership) with { Stage = "入集待核" },
            Item("72", "作品", 3, CreatorQueueWorkflowStates.Completed));
        Check(collectionBacklog.Single().NeedsReviewCount == 2 && collectionBacklog.Single().HeldCount == 0,
              "待入集与待排序计入合集复核待办，不误计为上传阻塞");

        var panel = new AutoQueuePanel();
        var candidate = new CreatorQueueItem(8, "72", "作品", 8, "第8话", "out.mp4", "done", "pending",
            false, false, false, false, null, true);
        var pick = new CreatorPick(candidate, "测试顺序", 1, []) { Choices = [candidate] };
        var post = new NativePost(99, 72, 8, candidate.Title, new string('a', 64), 0, "",
            "未提交，待复核", DateTimeOffset.UtcNow);
        Set(panel, "uid", 99L);
        Set(panel, "directory", new CreatorDirectory(DateTimeOffset.UtcNow, [], [], 1));
        Set(panel, "workflowPosts", new[] { post });
        typeof(AutoQueuePanel).GetProperty("NativePlan", Flags)!.SetValue(panel,
            new NativeQueuePlan(null!, [], 0, 0, 0, []));
        typeof(AutoQueuePanel).GetMethod("ShowFullPlan", Flags)!.Invoke(panel,
            [new CreatorQueueIndex([candidate]), pick]);
        // Even a stale ready selection must not override an observed uncertain post.
        typeof(AutoQueuePanel).GetMethod("ShowManualQueue", Flags)!.Invoke(panel, [pick]);
        typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot", Flags)!.Invoke(panel, null);
        var snapshot = panel.WorkflowSnapshot;
        var uncertain = snapshot.Items.Single();
        Check(snapshot.NeedsReviewCount == 1 && snapshot.Groups.Single().NeedsReviewCount == 1 && uncertain.Review,
              "未提交待复核回执在逐集、合集和总计中一致计入待复核");
        Check(uncertain.State == CreatorQueueWorkflowStates.Unknown && uncertain.Stage == "未提交，待复核" &&
              uncertain.ExecutionSequence == null && uncertain.RemovedSequence == null && !uncertain.Enabled &&
              snapshot.ExecutableCount == 0 && uncertain.BlockingReason.Contains("不能直接重投") &&
              CreatorCommandServer.SafeQueueSnapshot(snapshot).Items.Single().ControlKey == null,
              "未确认投稿结果保留未知状态且不能获得执行序号或可编辑键");
        var planRow = Read<System.Windows.Controls.DataGrid>(panel, "planRows").Items.Cast<object>().Single();
        Check(planRow.GetType().GetProperty("Sequence")!.GetValue(planRow) == null &&
              planRow.GetType().GetProperty("Stage")!.GetValue(planRow) as string == "未提交，待复核",
              "完整计划不被旧的可上传名单覆盖未提交待复核阶段");

        Set(panel, "workflowPosts", Array.Empty<NativePost>());
        typeof(AutoQueuePanel).GetMethod("ShowFullPlan", Flags)!.Invoke(panel,
            [new CreatorQueueIndex([candidate]), pick]);
        Set(panel, "workflowPosts", new[] { post });
        typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot", Flags)!.Invoke(panel, null);
        var observedAfterRanking = panel.WorkflowSnapshot.Items.Single();
        Check(observedAfterRanking.State == CreatorQueueWorkflowStates.Unknown && observedAfterRanking.Review &&
              !observedAfterRanking.Enabled && observedAfterRanking.ExecutionSequence == null &&
              observedAfterRanking.RemovedSequence == null && observedAfterRanking.BlockingReason.Contains("不能直接重投"),
              "排片完成后才观察到的未知投稿同样撤销旧执行资格并保留待复核原因");

        Set(panel, "workflowPosts", new[] { post with { Episode = 7, Stage = "等待排序", Aid = 77, Bvid = "BV0000000077" } });
        var emptyPick = new CreatorPick(null, "", 0, []);
        typeof(AutoQueuePanel).GetMethod("ShowManualQueue", Flags)!.Invoke(panel, [emptyPick]);
        typeof(AutoQueuePanel).GetMethod("ShowFullPlan", Flags)!.Invoke(panel,
            [new CreatorQueueIndex([]), emptyPick]);
        typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot", Flags)!.Invoke(panel, null);
        var sorting = panel.WorkflowSnapshot;
        Check(sorting.NeedsReviewCount == 1 && sorting.Groups.Single().NeedsReviewCount == 1 &&
              sorting.Items.Single().State == CreatorQueueWorkflowStates.Membership && sorting.ExecutableCount == 0,
              "脱离上传顺序的等待排序回执仍出现在队列与合集待办汇总");
        var project=typeof(AutoQueuePanel).GetMethod("ObservedPostWorkflowState",Flags)!
            .CreateDelegate<Func<NativePost,(string State,string Stage,string Reason)>>(panel);
        var accepted=post with{Stage="已受理",Aid=101,Bvid="BV0000000101"};
        var evidence=new RemovalEvidence(0,-100,"Deleted",true,false,[],"已删除，原保护保留");
        var missing=new MissingReceiptDiagnostic(101,72,8,"Protected","Copyright",evidence.Summary,DateTimeOffset.UtcNow){Evidence=evidence};
        var records=new Dictionary<long,MissingReceiptDiagnostic>{{101,missing}};
        Set(panel,"workflowMissing",records);
        Check(project(accepted) is {State:CreatorQueueWorkflowStates.Blocked,Stage:"已删除·保留保护"}&&
            project(accepted with{Stage="已公开入集并核序"}).Stage=="已删除·保留保护",
            "明确删除且有保护时不沿用旧受理和公开状态");
        Check(project(accepted with{Episode=7}).Stage=="已受理"&&project(accepted with{Uid=98}).Stage=="已受理"&&
            project(accepted with{Updated=DateTimeOffset.UtcNow.AddHours(1)}).Stage=="已受理",
            "过期、不同账号或不同集号的缺失证据不覆盖回执");
        records[101]=missing with{Evidence=null};
        Check(project(accepted).Stage=="原稿受保护","没有明确删除证据时不标已删除");
        records[101]=missing;
        Set(panel,"workflowOnlineStates",new Dictionary<long,(int,string)>{{101,(-30,"审核中")}});
        Check(project(accepted).Stage=="审核中","原稿重新出现优先采用线上状态");
        Set(panel,"workflowOnlineStates",new Dictionary<long,(int,string)>{{101,(-2,"退回")}});
        var rights=new Dictionary<NativePost,string>{{accepted,"copyright_restricted"}};
        Set(panel,"workflowRights",rights);
        Check(project(accepted).Stage=="权利限制"&&project(accepted).Reason.Contains("版权限制")&&
              !project(accepted).Reason.Contains("投诉"),"已核实的版权原因不误显示普通退回或权利投诉");
        Set(panel,"workflowOnlineStates",new Dictionary<long,(int,string)>{{101,(-4,"锁定")}});
        rights[accepted]="rights_complaint";
        Check(project(accepted).Stage=="权利限制"&&project(accepted).Reason.Contains("权利投诉")&&
              !project(accepted).Reason.Contains("版权限制")&&project(accepted with{Bvid="BV0000000888"}).Stage!="权利限制",
              "同一原稿的投诉和版权限制分别显示，替换稿不继承原稿提示");
        var due=DateTimeOffset.UtcNow.AddHours(1);
        Set(panel,"workflowRefusals",new Dictionary<NativePost,DateTimeOffset>{{post,due}});
        Check(project(post).Reason.Contains("HTTP 406")&&project(post).Reason.Contains(due.ToLocalTime().ToString("HH:mm:ss"))&&
            !project(post with{Stage="提交待核"}).Reason.Contains("406"),"精确未提交记录显示 406 与本集复查时间，不覆盖提交待核");
        Check(project(post).State==CreatorQueueWorkflowStates.Blocked&&project(post).Reason.Contains("仅本集")&&
            !project(post).Reason.Contains("已到"),"明确 406 的等待只标记本集，未到期不显示已到期");
        Set(panel,"workflowRefusals",new Dictionary<NativePost,DateTimeOffset>{{post,DateTimeOffset.UtcNow.AddHours(-1)}});
        Check(project(post).Reason.Contains("复核时间已到")&&project(post).Reason.Contains("不能直接重投")&&
            !project(post).Reason.Contains("后复核")&&!project(post with{Episode=post.Episode+1}).Reason.Contains("406"),
            "复查时间已过明确显示待核条件，不沿用旧倒计时或影响其他集");
        // Publication deliberately rebuilds refusal evidence from the
        // account database. Inject the exact expired event in the test DB.
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("仅使用隔离库");
        using(var db=new Store(RuntimePaths.Database))db.RememberPartRefusal(post,1,3,null);
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+RuntimePaths.Database)){
            connection.Open();
            using var change=connection.CreateCommand();
            change.CommandText="UPDATE native_part_refusal SET due=$now WHERE uid=99 AND season=72 AND ep=8";
            change.Parameters.AddWithValue("$now",DateTimeOffset.UtcNow.AddHours(-1).UtcTicks);
            Check(change.ExecuteNonQuery()==1,"复核到期事件只注入本账号本集");
        }
        Set(panel,"workflowPosts",new[] {post});
        typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot",Flags)!.Invoke(panel,null);
        var held=CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot).Items.Single(i=>i.Episode==post.Episode);
        Check(held.State==CreatorQueueWorkflowStates.Blocked&&held.Review&&!held.Enabled&&held.ExecutionSequence==null&&
            held.ControlKey==null&&held.BlockingReason.Contains("复核时间已到"),"已到期 406 的 MCP 行无执行序号和控制键，保留复核原因");
        var ordered=accepted with{Stage="已公开入集并核序",Updated=DateTimeOffset.UtcNow.AddMinutes(-15)};
        var exact=new DirectoryVideo(ordered.Aid,ordered.Bvid,ordered.Title,0,"");
        var season=new DirectorySeason(ordered.Collection,"作品",0,1,[ordered.Aid],true);
        var current=new CreatorDirectory(DateTimeOffset.UtcNow,[exact],[season],1);
        CreatorQueueWorkflowItem ObservePost(NativePost receipt,CreatorDirectory snapshot){
            Set(panel,"directory",snapshot);
            Set(panel,"workflowPosts",new[]{receipt});
            typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot",Flags)!.Invoke(panel,null);
            return CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot).Items.Single(i=>i.Episode==receipt.Episode);
        }
        var vanished=current with{Videos=[],Seasons=[season with{Count=0,Members=[]}]};
        var unseen=ObservePost(ordered,vanished);
        Check(unseen.State==CreatorQueueWorkflowStates.Blocked&&unseen.Stage=="目录未见"&&unseen.HasReceipt&&
            unseen.BlockingReason.Contains("不能直接重投")&&unseen.Review&&!unseen.Active&&!unseen.Enabled&&
            unseen.ExecutionSequence==null&&unseen.ControlKey==null,
            "上轮已核序而本轮消失，既不算完成也不当成已删除");
        Check(ObservePost(ordered with{Stage="已受理"},vanished).Stage=="目录未见"&&
            ObservePost(ordered with{Stage="已受理",Updated=current.Captured.AddMinutes(1)},vanished).Stage=="已受理",
            "新受理时间晚于目录时等待新回执，旧受理消失才提示目录未见");
        Check(ObservePost(ordered,vanished with{Captured=current.Captured.AddHours(-2)}).Stage=="目录待同步"&&
            ObservePost(ordered,current with{Seasons=[season with{Complete=false}]}).Stage=="目录待同步",
            "过期、未核全目录都不展示当前已核序或删除结论");
        Check(ObservePost(ordered,current with{Videos=[exact with{Title="改名"}]}).Stage=="身份待核"&&
            ObservePost(ordered,current with{Videos=[exact with{Bvid="BV0000000555"}]}).Stage=="身份待核"&&
            ObservePost(ordered,vanished with{Videos=[exact with{Aid=55}]}).Stage=="身份待核",
            "AID、BV 及标题任意失配都不能沿用历史已核序");
        foreach(var history in new[]{"已受理","入集待核","等待排序","排序待核","已公开入集并核序"}){
            var stale=current with{Captured=current.Captured.AddHours(-2),
                Videos=[exact with{State=-4,Bvid="BV0000000555",Title="别的稿件"}]};
            var previous=ordered with{Stage=history};
            var waiting=ObservePost(previous,stale);
            var incomplete=ObservePost(previous,stale with{Captured=current.Captured,Seasons=[season with{Complete=false}]});
            Check(!panel.WorkflowSnapshot.AccountSynchronized&&waiting.Stage=="目录待同步"&&incomplete.Stage=="目录待同步"&&waiting.ControlKey==null&&
                waiting.ExecutionSequence==null&&!waiting.Enabled&&waiting.BlockingReason.Contains(history)&&
                waiting.State!=CreatorQueueWorkflowStates.Completed,
                "旧目录或缺页中的同编号锁定状态不覆盖本地"+history);
        }
        Check(ObservePost(ordered,current with{Seasons=vanished.Seasons}).State==CreatorQueueWorkflowStates.Membership&&
            ObservePost(ordered,current).State==CreatorQueueWorkflowStates.Completed,
            "稿件还在但已不在目标合集与重新入集能够区分");
        var waitingForCollection=ObservePost(ordered with{Stage="已受理"},current with{Seasons=vanished.Seasons});
        var linked=ObservePost(ordered with{Stage="已受理"},current);
        Check(waitingForCollection.State==CreatorQueueWorkflowStates.Membership&&waitingForCollection.Stage=="入集待核"&&
            waitingForCollection.BlockingReason.Contains("公开")&&!waitingForCollection.BlockingReason.Contains("等待审核")&&
            waitingForCollection.ControlKey==null&&waitingForCollection.ExecutionSequence==null,
            "已受理后确认公开但不在目标合集，转到入集核对");
        Check(linked.State==CreatorQueueWorkflowStates.Membership&&linked.Stage=="排序待核"&&
            linked.BlockingReason.Contains("入集")&&!linked.Enabled&&linked.ControlKey==null,
            "已受理且平台已入集时等待核序，不能把成员身份当成排序完成");
        var originalCopy=exact with{Aid=102,Bvid="BV0000000102"};
        var duplicate=current with{Videos=[exact,originalCopy],Seasons=[season with{Members=[originalCopy.Aid]}]};
        var conflict=ObservePost(ordered with{Stage="已受理"},duplicate);
        Check(conflict is {State:CreatorQueueWorkflowStates.Blocked,Stage:"同集多稿",ControlKey:null,Enabled:false,
            ExecutionSequence:null}&&conflict.BlockingReason.Contains("保留")&&conflict.BlockingReason.Contains("第 8 话"),
            "同集另一稿已经入集，排片提示保留两条，不显示为正在补入");
        Check(ObservePost(ordered with{Stage="已受理"},vanished with{Videos=[exact,originalCopy]}).Stage=="入集待核"&&
            ObservePost(ordered with{Stage="已受理"},current).Stage=="排序待核",
            "另一稿不在目标合集或原稿已经归位后重新判断，不固化集号冲突");
        var wrong=ObservePost(ordered with{Stage="已受理"},current with{
            Seasons=[..vanished.Seasons,season with{Id=999,Title="另一部作品"}]});
        Check(wrong.State==CreatorQueueWorkflowStates.Blocked&&wrong.Stage=="合集归属待核"&&
            wrong.ControlKey==null&&!wrong.Enabled,"已公开但在其他合集时不直接建议加入本合集");
        Check(ObservePost(ordered with{Stage="已受理"},current with{Seasons=[]}).Stage=="目标合集待核"&&
            ObservePost(ordered,current with{Seasons=[season with{State=-4}]}).Stage=="目标合集待核",
            "目标合集已不存在或被锁定时不再算已核序");
        foreach(var (code,expected) in new[]{(-50,"仅自见"),(-6,"处理中"),(-60,"转码中"),(-33,"状态待核"),(-30,"审核中"),(-4,"稿件锁定")}){
            var changed=ObservePost(ordered,current with{Videos=[exact with{State=code}]});
            Check(changed.Stage==expected&&changed.State!=CreatorQueueWorkflowStates.Completed&&changed.ControlKey==null,
                "已核序后状态变化优先采用当前观察 "+expected);
        }
        var missingHold=new NativeQueuePlan(new(DateTimeOffset.UtcNow,new([]),new([],[])),[],0,0,1,[]){
            Holds=[new("74","test","测试",3,"权利限制","原合集未见 · 历史稿 av3 · 版权限制","")]};
        typeof(AutoQueuePanel).GetProperty("NativePlan",Flags)!.SetValue(panel,missingHold);
        Set(panel,"workflowPosts",Array.Empty<NativePost>());
        Set(panel,"directory",current);
        typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Flags)!.Invoke(panel,[new CreatorQueueIndex([]),emptyPick]);
        typeof(AutoQueuePanel).GetMethod("PublishWorkflowSnapshot",Flags)!.Invoke(panel,null);
        var restricted=CreatorCommandServer.SafeQueueSnapshot(panel.WorkflowSnapshot).Items.Single(i=>i.Collection=="74");
        Check(restricted is {State:CreatorQueueWorkflowStates.Blocked,Stage:"权利限制",RenderState:"权利限制",UploadState:"权利限制",
            Enabled:false,ExecutionSequence:null,ControlKey:null}&&restricted.BlockingReason.Contains("版权限制"),
            "旧合集未见时排片、出片和上传列均展示历史限制，没有执行序号或控制键");
        panel.EndSession();
        QueuePredecessorChecks();
        QueueHistoricalChecks();
    }

    static CreatorQueueWorkflowItem Item(
        string collection, string show, int episode, string state,
        bool ready = false, bool review = false)
        => new(episode, show, episode, collection, $"第{episode}集", state,
            ready ? "ready" : CreatorQueueWorkflowStates.NotObserved,
            ready ? episode : null, null, "测试", "测试", "raw.mp4", "out.mp4",
            state == CreatorQueueWorkflowStates.WaitingRender ? "pending" : "done",
            "pending", true, state == CreatorQueueWorkflowStates.AwaitingReceipt, review, false);
}
