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
