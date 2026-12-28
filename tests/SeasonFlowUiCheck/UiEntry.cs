using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

internal static class UiEntry {
    [STAThread] internal static int Main(string[] args){
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.DispatcherUnhandledException+=(_,e)=>{Console.Error.WriteLine(e.Exception);e.Handled=true;app.Shutdown(2);};
        app.Startup+=async (_,_)=>{
            try{
                await Program.RunUi(args);
                app.Shutdown(0);
            }catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        return app.Run();
    }
}

static partial class Program {
    const BindingFlags Fields=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
    static FieldInfo Member(object owner,string name)=>owner.GetType().GetField(name,Fields)??throw new MissingFieldException(name);
    static T Read<T>(object owner,string name)=>(T)Member(owner,name).GetValue(owner)!;
    static void Write(object owner,string name,object value)=>Member(owner,name).SetValue(owner,value);
    static Task Invoke(object owner,string name,params object[] args)=>(Task)owner.GetType().GetMethod(name,Fields)!.Invoke(owner,args)!;
    static void Press(Button button){
        Assert(button.IsEnabled,button.Name+" disabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    }
    static string scenario="";
    internal static Task RunUi(string[] args){
        if(args is ["--legacy",var snapshot,var profile,var projection])return LegacyCheck(snapshot,profile,projection);
        scenario=args.Length==2?args[1]:"--review";
        if(scenario=="--manual")return Reverse(Path.GetFullPath(args[0]));
        if(scenario is not ("--review" or "--queue" or "--cancel" or "--close" or "--cancel-transfer" or "--disconnect"
             or "--next-public" or "--next-pending" or "--next-rejected" or "--stop-receipt" or "--before-submit" or "--next-fast" or "--next-warm"
             or "--target-order" or "--warm-order" or "--next-synopsis" or "--next-long"))
            throw new ArgumentException("unknown scenario");
        return Handoff(Path.GetFullPath(args[0]),scenario=="--cancel");
    }
    // Render the test control itself. This never reads the screen or other windows.
    static void Evidence(FrameworkElement panel,string filename){
        panel.UpdateLayout();
        var canvas=new RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
        canvas.Render(panel);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(canvas));
        using var stream=File.Create(Path.Combine(RuntimePaths.TestDirectory!,filename));
        encoder.Save(stream);
    }
    sealed partial class Fixture {
        internal Func<Task> CaptureSelection=()=>throw new InvalidOperationException("missing test hook");
        internal Func<Task> OnFirstPart=()=>Task.CompletedTask;
    }
    static async Task DesktopHandoff(Store db,NativeCreator creator,Fixture fixture,NativeAutoSlot permit,
        CreatorQueueItem fresh,string ffmpeg,bool cancel,CancellationToken ct){
        if(RuntimePaths.TestDirectory==null||CreatorProfile.Exists||CreatorProfile.Paused)throw new InvalidOperationException("not isolated");
        // Do not load MainWindow or SourceWorkspace: their startup hooks may restore a queue or open a network client.
        var owner=(MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var board=new SourceWorkspace();
        Write(owner,"SourceHost",new ContentControl{Content=board});
        var watch=Read<object>(board,"watch");
        using var receive=new CancellationTokenSource();
        using var cycle=new CancellationTokenSource();
        Write(watch,"accepting",receive);Write(watch,"cycle",cycle);Write(watch,"joined",true);
        Assert(owner.PreparingFlow&&!board.IsLoaded,"source workspace state");
        var panel=new CreatorWorkspace();
        var tabs=Read<TabControl>(panel,"tabs");
        var queue=Read<AutoQueuePanel>(panel,"queue");
        var flow=Read<Button>(panel,"flow");
        var covers=Read<VideoCoverPanel>(panel,"covers");
        var shell=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=1250,Height=820,Content=panel};
        CreatorVisual.WindowStyle(shell);
        shell.Closed+=(_,_)=>panel.EndSession();
        Write(panel,"client",creator);
        // The mock identity has already been restored. Label it so evidence cannot be mistaken for a public post.
        Read<TextBlock>(panel,"account").Text="隔离测试账号 · 模拟平台";
        panel.AttachFlow(owner);
        var images=await VideoCoverFrames.SampleAsync(ffmpeg,fresh.File,ct);
        var poster=SeasonCreationWindow.Prepare(images[^1].Jpeg);
        Assert(poster.Preview.PixelWidth==1146&&poster.Preview.PixelHeight==717,"poster");
        int posters=0,selections=0;
        SeasonCreationWindow.TestSeasonCover=async (subject,token)=>{
            Assert(subject==fresh.Fresh!.Subject&&++posters==1,"cover subject");
            if(cancel){
                await panel.Dispatcher.InvokeAsync(()=>Press(Read<Button>(panel,"cancel")));
                token.ThrowIfCancellationRequested();
            }
            return poster.Bytes;
        };
        fixture.CaptureSelection=async ()=>{
            await panel.Dispatcher.InvokeAsync(()=>{
                var choice=Read<WrapPanel>(covers,"choices").Children.OfType<RadioButton>().ToArray();
                var selected=covers.Selected(fresh.File,fresh.FreshSha256!);
                Assert(choice.Length>=2&&choice.Count(x=>x.IsChecked==true)==1&&selected!=null,"video choices");
                Artwork=selected!;
                selections=choice.Length;
                Assert(queue.Current?.Title==fresh.Title&&Read<TextBlock>(panel,"pick").Text.Contains(fresh.Title),"visible queue");
                if(scenario=="--queue")Evidence(panel,"queue.png");
            });
        };
        using var media=File.OpenRead(fresh.File);
        fixture.Source=media;
        fixture.Disconnect=scenario=="--disconnect";
        CreatorQueueWorkflowSnapshot? beforeInterruption=null;
        CreatorQueueItem? interruptedItem=null;
        fixture.OnFirstPart=async ()=>{
            if(fixture.Starts==1&&scenario is "--before-submit" or "--disconnect")
                await panel.Dispatcher.InvokeAsync(()=>{
                    beforeInterruption=queue.WorkflowSnapshot;
                    interruptedItem=queue.Current;
                    Assert(beforeInterruption.Available&&beforeInterruption.AccountSynchronized&&
                        beforeInterruption.Items.Any(x=>x.Episode==fresh.Episode&&x.Collection=="72")&&
                        interruptedItem?.Episode==fresh.Episode,"fixture plan before interruption");
                });
            if(scenario=="--before-submit"&&fixture.Starts==1){
                fixture.InterruptedStarts++;
                throw new HttpRequestException(HttpRequestError.ConnectionError,"模拟关闭代理",
                    new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
            }
            if(scenario=="--cancel-transfer")await panel.Dispatcher.InvokeAsync(()=>Press(Read<Button>(panel,"cancel")));
            else if(scenario=="--close")await panel.Dispatcher.InvokeAsync(()=>shell.Close());
        };
        // Emulate the already-confirmed scope only. Do not launch a worker or the confirmation dialog.
        queue.Scope=permit;
        Write(panel,"slot",permit);
        Write(panel,"flowAttached",true);
        tabs.SelectedIndex=scenario=="--queue"?0:1;
        try{
            shell.Show();
            await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"tab={tabs.SelectedIndex} loaded={queue.IsLoaded} visible={queue.IsVisible}");
            Assert(queue.IsVisible==(scenario=="--queue")&&panel.IsLoaded,"tab");
            await Invoke(panel,"CheckLocal",true,true);
            string Text(string field)=>Read<TextBlock>(panel,field).Text;
            Console.WriteLine($"UI {Read<string>(panel,"autoState")} {Text("status")} {Text("automaticHint")} {Text("result")}");
            if(cancel){
                Assert(posters==1&&fixture.Created==0&&fixture.Starts==0&&fixture.Submits==0&&db.NativePosts(99).Length==0,"cancel safe");
                Assert(!owner.PreparingFlow&&cycle.IsCancellationRequested&&receive.IsCancellationRequested,"stop watch");
                Assert(Read<object?>(panel,"slot")==null&&!permit.ValidAt(DateTimeOffset.UtcNow),"cancel grant");
                Assert(Read<string>(panel,"autoState")=="cancelled","cancel state");
                Console.WriteLine("PASS 中途停止，授权撤销且未建集、未传输、未提交");
                return;
            }
            if(scenario is "--cancel-transfer" or "--close" or "--disconnect"){
                Assert(!owner.PreparingFlow&&!permit.ValidAt(DateTimeOffset.UtcNow),"stop batch");
                var uncertain=db.NativePosts(99).Single();
                Console.WriteLine($"stage={uncertain.Stage} parts={fixture.Parts} submits={fixture.Submits}");
                if(scenario=="--disconnect"){
                    Assert(uncertain.Stage=="提交待核"&&fixture.Submits==1,"ambiguous submit");
                    AssertRetainedInterruptionPlan(panel,queue,fixture,db,beforeInterruption!);
                }
                else
                    Assert(uncertain.Stage=="未提交，待复核"&&fixture.Parts==1&&!fixture.Merged&&fixture.Submits==0,"unexpected transfer");
                await Invoke(panel,"CheckLocal",true,true);
                Assert(fixture.Starts==1&&fixture.Submits<=1,"unexpected retry");
                if(scenario=="--close")Assert(Read<bool>(panel,"closed"),"close");
                Assert(Read<string>(panel,"autoState")==(scenario switch{
                    "--cancel-transfer"=>"cancelled","--close"=>"closed",_=>"held"}),"state after transfer interruption");
                if(scenario=="--disconnect"){
                    await AssertUncertainSubmissionFence(creator,fixture,db,interruptedItem!,ct);
                    AssertLogoutClearsPlan(panel,queue,fixture,db);
                }
                Console.WriteLine("PASS "+scenario+" 授权作废，保留待核回执，未重复传输");
                return;
            }
            if(scenario=="--before-submit"){
                Assert(owner.PreparingFlow&&panel.ContinuousRunning&&permit.Accepted==0&&
                    fixture.Submits==0&&fixture.Starts==1&&db.NativePosts(99).Single().Stage=="未提交，待复核"&&
                    panel.StageLabel.Contains("未提交"),"interrupt before final submit");
                AssertRetainedInterruptionPlan(panel,queue,fixture,db,beforeInterruption!);
                await Invoke(panel,"CheckLocal",true,true);
                Assert(fixture.Starts==1&&fixture.Submits==0,"retry was too early");
                Write(panel,"retryDirectoryAt",DateTimeOffset.UtcNow.AddSeconds(-1));
                await Invoke(panel,"CheckLocal",true,false);
                Console.WriteLine($"回查后 {panel.StageLabel} {Text("status")} {Text("result")}");
                Assert(db.Events().Count(e=>e.Kind=="NATIVE_TRANSFER_RECOVERED")==1&&
                    db.NativePosts(99).Single().Stage=="已受理"&&fixture.Images==1,"recheck and replan");
                Console.WriteLine("PASS 模拟关闭代理，首个分片断开。先核对全部目录再重新传输，只提交一次");
            }
            Assert(permit.Accepted==1&&fixture.Submits==1&&fixture.Starts==1+fixture.InterruptedStarts&&fixture.Created==1&&selections>1,"workspace submission");
            Assert(Read<DataGrid>(panel,"journal").Items.Count==1&&Text("result").Contains(Code(1)),"receipt");
            Console.WriteLine($"PASS WPF 第 {tabs.SelectedIndex+1} 页排片，确认封面 {selections} 张中选 1，模拟受理后回执表 1 行");
            tabs.SelectedIndex=0;
            await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert(queue.IsLoaded,"queue tab");
            var receiptSummary=Read<TextBlock>(queue,"summary").Text;
            Assert(receiptSummary.Contains("已受理")&&!receiptSummary.Contains("暂停"),
                "队列未显示本次受理结果 · "+receiptSummary);
            Evidence(panel,"accepted.png");
            if(scenario is "--target-order" or "--warm-order"){
                var pages=fixture.ArchivePages;
                var lists=fixture.SeasonLists;
                var stamp=creator.Directory!.Captured;
                fixture.Visible=fixture.FirstOnly=true;
                fixture.State=0;
                await Task.Delay(1300,ct);
                await Invoke(panel,"CheckLocal",true,false);
                await Invoke(panel,"CheckLocal",true,false);
                Console.WriteLine($"{Text("status")} {Text("result")}");
                Assert(fixture.Added==1&&fixture.SingleReviews==1&&db.NativePosts(99).Single().Stage=="等待排序","定点加入");
                await Task.Delay(1300,ct);
                await Invoke(panel,"CheckLocal",true,false);
                Assert(creator.Directory!.Seasons.Single().Members.SequenceEqual([1L])&&fixture.SingleReviews==1&&
                    db.NativePosts(99).Single().Stage=="等待排序","变更后只回读目标合集，不重复查稿件");
                using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                    sql.Open();
                    using var q=sql.CreateCommand();
                    q.CommandText="UPDATE native_posts SET updated=$t";
                    q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.AddMinutes(-6).ToString("O"));
                    q.ExecuteNonQuery();
                }
                Read<Dictionary<long,DateTimeOffset>>(panel,"reviewNotBefore").Clear();
                if(scenario=="--warm-order"){
                    Write(panel,"slot",null!);
                    Read<HashSet<long>>(panel,"acceptedThisSession").Clear();
                    fixture.LimitedState=true;
                    await Invoke(panel,"ReadOnlySync",ct);
                    Write(panel,"slot",permit);
                    queue.Scope=permit;
                    pages=fixture.ArchivePages;
                    lists=fixture.SeasonLists;
                    await Invoke(panel,"ScanQueue",true,true,true);
                    Assert(fixture.ArchivePages==pages&&fixture.SeasonLists==lists&&fixture.SingleReviews==1&&
                        db.NativePosts(99).Single().Stage=="已公开入集并核序"&&db.NativeReviews(99).Single().Restricted,
                        "新鲜完整目录应当直接核对该合集，不以单稿详情覆盖限流");
                    Console.WriteLine("PASS 启动时复用新鲜目录内的流量状态，单独核序，不重复取单稿、稿件列表或合集列表");
                    Press(flow);
                    return;
                }
                await Invoke(panel,"CheckLocal",true,false);
                Assert(fixture.SingleReviews==2&&fixture.Added==1&&fixture.Submits==1&&db.NativePosts(99).Single().Stage=="已公开入集并核序"&&
                    fixture.ArchivePages==pages&&fixture.SeasonLists==lists&&creator.Directory!.Captured==stamp,"定点核序或目录复用失败");
                Console.WriteLine("PASS 受理后单稿回查、入集和核序，模拟本集五分钟到期，稿件列表 0 次、合集列表 0 次、入集 1 次");
                Press(flow);
                return;
            }
            if(scenario is "--next-fast" or "--next-long"){
                var at=Read<DateTimeOffset?>(panel,"nextAfterReceipt");
                Assert(at==null||at<=DateTimeOffset.UtcNow.AddSeconds(2),"上一集已受理，下一集仍被固定等待阻塞");
                fixture.Visible=true;
                await NextEpisode(panel,db,fixture,permit,ffmpeg,ct);
                Press(flow);
                return;
            }
            await Invoke(panel,"CheckLocal",true,false);
            Assert(fixture.Submits==1,"repeated");
            tabs.SelectedIndex=4;
            fixture.Visible=true;
            if(scenario.StartsWith("--next-")){
                await NextEpisode(panel,db,fixture,permit,ffmpeg,ct);
                Press(flow);
                return;
            }
            fixture.Episodes=[2];
            fixture.State=0;
            if(scenario=="--stop-receipt"){
                Press(flow);
                Assert(!owner.PreparingFlow&&!permit.ValidAt(DateTimeOffset.UtcNow),"cancel live flow");
                // The ordinary account timer is allowed to read, never to retain the
                // stopped workflow's permission to add a newly public video.
                await Invoke(panel,"Refresh",ct);
                Assert(fixture.Added==0&&fixture.Sorted==0&&fixture.Submits==1&&fixture.Created==1,"writes after stop");
                Assert(db.NativePosts(99).Single().Stage=="已受理"&&Read<DataGrid>(panel,"journal").Items.Count==1,"post retained");
                Assert(creator.Directory!.Videos.Any(v=>v.Aid==1&&v.State==0),"read-only snapshot missing");
                Console.WriteLine("PASS 等待回查时点击停止，再同步到公开稿件。保留回执，未入集、未排序、未重投");
                return;
            }
            Write(panel,"nextAfterReceipt",DateTimeOffset.UtcNow.AddMinutes(-1));
            await Invoke(panel,"CheckLocal",true,true);
            Console.WriteLine($"入集 {Text("result")} {Text("status")}");
            Assert(fixture.Added==1&&db.NativePosts(99).Single().Stage=="等待排序","join");
            using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                sql.Open();
                using var q=sql.CreateCommand();
                q.CommandText="UPDATE native_posts SET updated=$t";
                q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.AddMinutes(-6).ToString("O"));
                q.ExecuteNonQuery();
            }
            await Invoke(panel,"CheckLocal",true,true);
            Console.WriteLine($"核序 {Text("result")} {Text("status")}");
            Assert(fixture.Sorted==1&&fixture.Submits==1&&fixture.Added==1&&fixture.Created==1,"sort");
            Assert(Read<object?>(panel,"slot")==permit&&permit.Accepted==1,"grant dropped");
            Evidence(panel,"receipts.png");
            Press(flow);
            Assert(!owner.PreparingFlow&&cycle.IsCancellationRequested&&receive.IsCancellationRequested,"source stop");
            Assert(Read<object?>(panel,"slot")==null&&!permit.ValidAt(DateTimeOffset.UtcNow),"grant stop");
            Assert(db.NativePosts(99).Single().Stage=="已公开入集并核序","receipt retained");
            if(scenario=="--before-submit")AssertLogoutClearsPlan(panel,queue,fixture,db);
            Console.WriteLine("PASS 切回排片页、受理间隔防重、停止全流程并保留回执");
        }finally{
            SeasonCreationWindow.TestSeasonCover=null;
            if(!Read<bool>(panel,"closed"))shell.Close();
            db.Stop();
        }
        Assert(Read<bool>(panel,"closed"),"close");
    }
}
