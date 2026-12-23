using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void AssertRetainedInterruptionPlan(CreatorWorkspace panel,AutoQueuePanel queue,Fixture fixture,
        Store db,CreatorQueueWorkflowSnapshot before){
        ArgumentNullException.ThrowIfNull(before);
        Assert(before.Items.Length>0,"missing observed pre-interruption plan");
        var after=queue.WorkflowSnapshot;
        Assert(after.Available&&!after.AccountSynchronized&&after.TotalCount==before.TotalCount&&
            after.DirectoryCapturedAt==before.DirectoryCapturedAt&&after.AccountUid==99&&
            after.Items.Select(x=>(x.Collection,x.Episode)).SequenceEqual(before.Items.Select(x=>(x.Collection,x.Episode))),
            "interruption erased or changed the observed complete plan");
        Assert(after.ExecutableCount==0&&after.CurrentEpisode==null&&
            after.Items.All(x=>x.ExecutionSequence==null&&x.ControlKey==null&&!x.Active&&!x.Enabled)&&
            after.Groups.All(x=>x.ExecutableCount==0)&&queue.Current==null&&queue.NextLocal==null&&
            queue.NativePlan==null&&queue.BatchChoices.Length==0,
            "account recheck retained stale execution eligibility");
        var grid=Read<DataGrid>(queue,"planRows");
        Assert(grid.Visibility==Visibility.Visible&&grid.Items.Count==before.TotalCount&&
            grid.Items.Cast<object>().All(row=>row.GetType().GetProperty("Sequence")!.GetValue(row)==null&&
                !(bool)row.GetType().GetProperty("Active")!.GetValue(row)!),
            "visible plan was erased or retained stale execution rows");
        Assert(Read<DataGrid>(queue,"uploadRows").Items.Count==0&&
            Read<ComboBox>(queue,"chooseEpisode").ItemsSource==null,"old upload choices remained executable");
        var counters=(fixture.Starts,fixture.Submits,fixture.Created,fixture.Added,fixture.Sorted,fixture.Parts,
            fixture.ArchivePages,fixture.SeasonLists,fixture.SingleReviews,Events:db.Events().Count);
        for(int n=0;n<3;n++){
            using var document=JsonDocument.Parse(panel.HandleCommand("queue-snapshot").Line());
            var reply=document.RootElement;
            Assert(reply.GetProperty("ok").GetBoolean(),"read-only retained plan unavailable through command boundary");
            var snapshot=reply.GetProperty("snapshot");
            Assert(snapshot.GetProperty("available").GetBoolean()&&
                !snapshot.GetProperty("accountSynchronized").GetBoolean()&&
                snapshot.GetProperty("totalCount").GetInt32()==before.TotalCount&&
                snapshot.GetProperty("executableCount").GetInt32()==0&&
                snapshot.GetProperty("items").EnumerateArray().All(item=>
                    item.GetProperty("controlKey").ValueKind==JsonValueKind.Null&&
                    item.GetProperty("executionSequence").ValueKind==JsonValueKind.Null&&
                    !item.GetProperty("active").GetBoolean()),"unsafe or incomplete retained command snapshot");
        }
        Assert(counters==(fixture.Starts,fixture.Submits,fixture.Created,fixture.Added,fixture.Sorted,fixture.Parts,
            fixture.ArchivePages,fixture.SeasonLists,fixture.SingleReviews,Events:db.Events().Count),
            "read-only plan requests created network or durable workflow activity");
        Console.WriteLine("PASS 中断后实际完整计划与界面行保留，旧执行资格清除；连续三次命令读取不传输、不提交、不重查稿件或合集、不写事件");
    }

    static async Task AssertUncertainSubmissionFence(NativeCreator creator,Fixture fixture,Store db,
        CreatorQueueItem item,CancellationToken ct){
        var starts=fixture.Starts;
        var submits=fixture.Submits;
        bool rejected=false;
        try{
            await creator.PrepareSubmission(item,creator.Categories.Single(),item.FreshSha256!,true,"")
                .SubmitAsync(RuntimePaths.Database,new Progress<NativeProgress>(),ct,Artwork);
        }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){
            rejected=true;
        }
        using var reopened=new Store(RuntimePaths.Database);
        Assert(rejected&&fixture.Starts==starts&&fixture.Submits==submits&&
            db.NativePosts(99).Single().Stage=="提交待核"&&reopened.NativePosts(99).Single().Stage=="提交待核",
            "uncertain final submission could be blindly retransmitted");
        Console.WriteLine("PASS 最终提交响应丢失后，新建提交命令和重开账本仍保留提交待核，未启动第二次传输");
    }

    static void AssertLogoutClearsPlan(CreatorWorkspace panel,AutoQueuePanel queue,Fixture fixture,Store db){
        var posts=db.NativePosts(99);
        var starts=fixture.Starts;
        var submits=fixture.Submits;
        Press(Read<Button>(panel,"leave"));
        var after=queue.WorkflowSnapshot;
        Assert(Read<NativeCreator?>(panel,"client")==null&&!after.Available&&after.AccountUid==null&&
            after.TotalCount==0&&after.Items.Length==0&&Read<DataGrid>(queue,"planRows").Items.Count==0,
            "logout leaked old-account plan rows");
        using var document=JsonDocument.Parse(panel.HandleCommand("queue-snapshot").Line());
        Assert(!document.RootElement.GetProperty("ok").GetBoolean()&&
            document.RootElement.GetProperty("snapshot").ValueKind==JsonValueKind.Null&&
            fixture.Starts==starts&&fixture.Submits==submits&&db.NativePosts(99).SequenceEqual(posts),
            "logout exposed old plan or changed historical submission evidence");
        Console.WriteLine("PASS 原生退出账号清除界面及命令队列，保留原账号回执账本且不重投");
    }
}
