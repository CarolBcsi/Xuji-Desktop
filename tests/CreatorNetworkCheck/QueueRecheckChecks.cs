using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task QueueRecheckChecks(){
        var pane=new CreatorWorkspace();
        var panel=Read<AutoQueuePanel>(pane,"queue");
        using var fixture=new DirectoryFixture();
        using var creator=new NativeCreator(fixture,fixture);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        Set(pane,"client",creator);
        var captured=DateTimeOffset.UtcNow.AddMinutes(-2);
        var ready=new CreatorQueueWorkflowItem(1,"作品",8,"72","第8话",CreatorQueueWorkflowStates.Ready,
            "ready",1,null,"常规顺序","","raw.mp4","out.mp4","done","pending",true,false,false,false);
        var parked=ready with{Index=2,Episode=9,State=CreatorQueueWorkflowStates.Parked,ExecutionSequence=null,RemovedSequence=1};
        var original=CreatorQueueWorkflowSnapshot.Empty with{
            Available=true,AccountSynchronized=true,AccountUid=99,DirectoryCapturedAt=captured,
            TotalCount=2,GroupCount=1,ExecutableCount=1,RemovedCount=1,Items=[ready,parked],
            Groups=[new("72","作品",2,1,1,0,0,0,0,0)]
        };
        Set(panel,"uid",99L);
        foreach(var invalid in new[]{captured.AddHours(-2),captured.AddHours(2)}){
            var done=ready with{Episode=10,State=CreatorQueueWorkflowStates.Completed,Stage="已公开入集并核序",
                ExecutionSequence=null,HasReceipt=true};
            var active=ready with{Episode=11,State=CreatorQueueWorkflowStates.Transmitting,Stage="传输中",
                ExecutionSequence=null,Active=true};
            Set(panel,"workflowSnapshot",original with{DirectoryCapturedAt=invalid,Items=[ready,parked,done,active],TotalCount=4});
            var stale=CreatorCommandServer.SafeQueueSnapshot(panel.GetWorkflowSnapshot(0,20,0,20));
            Check(stale.Available&&!stale.AccountSynchronized&&stale.State.Contains("待同步")&&
                stale.ExecutableCount==0&&stale.Groups.Single().ExecutableCount==0&&
                stale.Items.All(i=>i.ControlKey==null&&i.ExecutionSequence==null)&&
                stale.Items.Single(i=>i.Episode==8).State==CreatorQueueWorkflowStates.Blocked&&
                stale.Items.Single(i=>i.Episode==9).RemovedSequence==1&&
                stale.Items.Single(i=>i.Episode==10).Stage=="目录待同步"&&
                stale.Items.Single(i=>i.Episode==11).Active,
                "空闲后目录时间失效，保留移出和在途状态，撤回旧控制键、序号及已核序结论");
        }
        Set(panel,"workflowSnapshot",original);
        var begin=typeof(AutoQueuePanel).GetMethod("BeginRecheck",Flags);
        Check(begin!=null,"上传结束与只读刷新具有保留计划的待复核入口");
        begin!.Invoke(panel,null);
        var retained=panel.GetWorkflowSnapshot(0,20,0,20);
        Check(retained.Available&&!retained.AccountSynchronized&&retained.TotalCount==2&&
            retained.DirectoryCapturedAt==captured&&retained.State.Contains("复核"),
            "目录待复核时完整计划和原目录时间仍可读，不将未知当空计划");
        Check(retained.ExecutableCount==0&&retained.Items.All(x=>x.ExecutionSequence==null&&!x.Active)&&
            retained.Groups.All(x=>x.ExecutableCount==0)&&retained.CurrentEpisode==null&&panel.Current==null&&panel.NextLocal==null,
            "保留计划取消所有旧执行资格，不能继续按旧目录投稿或领取本地任务");
        Check(retained.RemovedCount==1&&retained.Items.Single(x=>x.Episode==9).RemovedSequence==1&&
            retained.Items.Single(x=>x.Episode==9).State==CreatorQueueWorkflowStates.Parked,
            "待复核不丢失已移出项目及其身份");
        var unsafeCopy=original with{AccountSynchronized=false};
        Check(CreatorCommandServer.SafeQueueSnapshot(unsafeCopy).Items.All(x=>x.ControlKey==null),
            "未同步的保留计划不会生成可编辑控制键");
        using(var response=JsonDocument.Parse(pane.HandleCommand("queue-snapshot").Line())){
            var root=response.RootElement;
            Check(root.GetProperty("ok").GetBoolean()&&root.GetProperty("snapshot").GetProperty("totalCount").GetInt32()==2&&
                !root.GetProperty("snapshot").GetProperty("accountSynchronized").GetBoolean()&&
                root.GetProperty("snapshot").GetProperty("items").EnumerateArray().All(x=>x.GetProperty("controlKey").ValueKind==JsonValueKind.Null),
                "MCP 可读取同账号的待复核计划，且没有可编辑键");
        }
        begin.Invoke(panel,null);
        Check(panel.WorkflowSnapshot.TotalCount==2&&fixture.Writes==0,
            "重复开始目录回查不会清空已保留计划，也不触发平台写入");
        Check(panel.WorkflowSnapshot.Items.Select(x=>x.BlockingReason).SequenceEqual(retained.Items.Select(x=>x.BlockingReason)),
            "重复回查保留相同原因，不重复追加提示");
        Check(retained.HeldCount==1&&retained.NeedsReviewCount==1&&retained.Groups.Single().HeldCount==1&&
            retained.Groups.Single().NeedsReviewCount==1,
            "待复核计划汇总与逐集状态一致，执行项转为阻塞后重新计算复核计数");
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(100,"other"));
        Check(!pane.HandleCommand("queue-snapshot").Ok,
            "不同账号不能读取保留计划，不把旧账号记录投影到新账号");
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"offline"));
        Set(panel,"directory",new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1));
        var previousDatabase=RuntimePaths.TestDirectory;
        var missing=System.IO.Path.Combine(previousDatabase!,"missing-plan-"+Guid.NewGuid().ToString("N"));
        RuntimePaths.TestDirectory=missing;
        try{
            await (Task)typeof(AutoQueuePanel).GetMethod("Reload",Flags)!.Invoke(panel,new object?[]{null})!;
            var failed=panel.WorkflowSnapshot;
            Check(failed.Available&&failed.RankingFailed&&failed.TotalCount==2&&failed.DirectoryCapturedAt==captured&&
                !failed.AccountSynchronized&&failed.ExecutableCount==0&&panel.Current==null&&panel.NextLocal==null,
                "重新排片失败仍保留完整计划和原时间，不恢复旧执行资格");
            Check(failed.CurrentReason.Contains("未找到")&&!failed.IsRanking&&fixture.Writes==0,
                "排片失败回读具体原因且结束排片状态，不触发远端请求");
        }finally{RuntimePaths.TestDirectory=previousDatabase;}
        panel.BeginSync();
        Check(!panel.WorkflowSnapshot.Available&&panel.WorkflowSnapshot.TotalCount==0&&panel.WorkflowSnapshot.AccountUid==null,
            "退出或切换账号仍彻底清除旧账号计划");
        pane.EndSession();
    }
}
