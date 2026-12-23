using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task ManualChoice(Store db,NativeCreator creator,Fixture fixture,NativeAutoSlot permit,
        CreatorDirectory current,CancellationToken ct){
        if(RuntimePaths.TestDirectory==null||CreatorProfile.Exists||CreatorProfile.Paused)
            throw new InvalidOperationException("仅使用独立测试目录");
        var panel=new CreatorWorkspace();
        var shell=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=1080,Height=740,Content=panel};
        CreatorVisual.WindowStyle(shell);
        var queue=Read<AutoQueuePanel>(panel,"queue");
        var chooser=Read<ComboBox>(queue,"chooseEpisode");
        var submit=Read<Button>(panel,"submit");
        var covers=Read<VideoCoverPanel>(panel,"covers");
        var pick=Read<TextBlock>(panel,"pick");
        Write(panel,"client",creator);
        Read<ComboBox>(panel,"tid").ItemsSource=creator.Categories;
        Read<TextBlock>(panel,"account").Text="离线模拟账号";
        async Task WaitFor(int episode){
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(25));
            while(queue.Current?.Episode!=episode||!submit.IsEnabled)
                await Task.Delay(40,deadline.Token);
            await Read<Task>(panel,"inspection");
            Assert(pick.Text.StartsWith(Label(episode)),"标题与所选成片不一致");
        }
        try{
            shell.Show();
            await shell.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            await queue.UseDirectory(current,99);
            await WaitFor(2);
            Assert(chooser.IsVisible&&chooser.Items.Count==2&&chooser.SelectedIndex==1,"仅列已通过排片的两集");
            var snapshotForQueue=queue.NativePlan!.Snapshot;
            var order=snapshotForQueue.Queue.Items.Where(x=>x.Enabled&&x.Upload=="pending"&&x.Render=="done")
                .ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Episode==1?0:1,StringComparer.Ordinal);
            var orderedPick=CreatorSelection.Pick(snapshotForQueue.Queue,snapshotForQueue.Titles.Plans,
                snapshotForQueue.Titles.History,DateTimeOffset.UtcNow,directory:current,cancellation:ct,
                byCollection:NativeAlias.Index(db),receipts:db.NativePosts(99),manualOrder:order);
            Assert(orderedPick.Next?.Episode==1&&orderedPick.Choices.Select(x=>x.Episode).SequenceEqual([1,2]),
                $"自动选择遵从本地持久化顺序且展示完整候选清单 · next {orderedPick.Next?.Episode} · choices {string.Join(',',orderedPick.Choices.Select(x=>x.Episode))} · mapped {string.Join(',',order.Select(x=>x.Key+'='+x.Value))}");
            var parkedPick=CreatorSelection.Pick(snapshotForQueue.Queue,snapshotForQueue.Titles.Plans,
                snapshotForQueue.Titles.History,DateTimeOffset.UtcNow,directory:current,cancellation:ct,
                byCollection:NativeAlias.Index(db),receipts:db.NativePosts(99),manualOrder:order,
                removed:new HashSet<string>([snapshotForQueue.Queue.Items.Single(x=>x.Episode==2).Collection+"/2"],StringComparer.Ordinal));
            Assert(parkedPick.Next?.Episode==1&&parkedPick.ParkedChoices is [{Episode:2}],
                $"移出项目不被自动选中且仍在可恢复名单中 · next {parkedPick.Next?.Episode} · parked {string.Join(',',parkedPick.ParkedChoices.Select(x=>x.Episode))}");
            chooser.SelectedIndex=0;
            await WaitFor(1);
            var selected=queue.Current!;
            var snapshot=queue.NativePlan!.Snapshot;
            CreatorPick Select(CreatorQueueItem item,NativePost[] receipts)=>CreatorSelection.Pick(
                snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                directory:current,cancellation:ct,byCollection:NativeAlias.Index(db),receipts:receipts,requested:item);
            var held=new NativePost(99,72,1,selected.Title,selected.FreshSha256!,0,"","提交待核",DateTimeOffset.UtcNow);
            Assert(Select(selected,[held]) is {Next:null,Eligible:1},"有本机回执时不换投其他集");
            Assert(Select(selected with{File=selected.File+".changed"},[]) is {Next:null,Eligible:2},
                "文件发生变化时不换投其他集");
            Assert(Select(selected,[]).Next==selected,"重验仍是同一条");
            Console.WriteLine("PASS 同集回执和文件变化使手选失效，未回落到其他稿件");
            queue.Scope=permit;
            Assert(queue.Current==null&&!chooser.IsVisible&&!submit.IsEnabled,"授权自动化时清空手选和手动提交");
            await queue.UseDirectory(current,99);
            await WaitFor(2);
            Assert(!chooser.IsVisible,"自动模式恢复默认第 2 集并隐藏手选");
            queue.Scope=null;
            await queue.UseDirectory(current,99);
            await WaitFor(2);
            chooser.SelectedIndex=0;
            await WaitFor(1);
            Console.WriteLine("PASS 切到自动模式清空手选并重排，退出后可重新选第 1 集");
            using var stream=File.OpenRead(queue.Current!.File);
            fixture.Source=stream;fixture.SubmitEpisode=1;fixture.ReverseMode=false;
            fixture.CaptureSelection=async()=>await panel.Dispatcher.InvokeAsync(()=>{
                Assert(queue.Current is {Episode:1} item&&item.File==selected.File&&item.Title==selected.Title,
                    "实际待投稿件发生变化");
                Artwork=covers.Selected(selected.File,selected.FreshSha256!)??throw new Exception("未读取所选成片封面");
                Evidence(panel,"manual.png");
            });
            Press(submit);
            while(panel.IsSyncing)await Task.Delay(50,ct);
            var state=Read<TextBlock>(panel,"status").Text;
            Assert(fixture.Created==1&&fixture.Starts==1&&fixture.Submits==1&&
                db.NativePosts(99) is [{Episode:1,Stage:"已受理"}]&&!submit.IsEnabled,state);
            Console.WriteLine("PASS 实际点手工投稿按钮，模拟平台校验第 1 集标题、文件、分区、封面与回执，未提交第 2 集");
            Write(panel,"slot",permit);
            Assert(panel.CancelForScopePause("已暂停本次全流程")&&!permit.ValidAt(DateTimeOffset.UtcNow),"未取消自动授权");
            fixture.Visible=true;fixture.Episodes=[2];fixture.State=0;
            await Invoke(panel,"Refresh",ct);
            Assert(fixture.Submits==1&&fixture.Added==1&&fixture.Sorted==0&&db.NativePosts(99).Single().Stage=="等待排序",
                "停止全流程不应撤销单次独立投稿的回查授权");
            Console.WriteLine("PASS 撤销全流程授权后，先前单独手工投稿仍可回查入集且未重投");
        }finally{panel.EndSession();shell.Close();}
    }
}
