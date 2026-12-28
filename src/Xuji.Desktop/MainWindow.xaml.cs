using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;
public partial class MainWindow : Window {
 void WatchStudio(object sender,RoutedEventArgs e)=>ShowWatchLibrary();
 void OpenAniCh(object sender,RoutedEventArgs e)=>Studio(()=>new AniChWindow());
 internal void ShowSources()=>NavigatePage("多源追番与自动下载");
 void OpenCut(object sender,RoutedEventArgs e)=>Studio(()=>new CreatorCutWindow());
 void OpenCatalog(object sender,RoutedEventArgs e)=>Studio(()=>new CreatorInventoryWindow());
 void OpenTitles(object sender,RoutedEventArgs e)=>Studio(()=>new CreatorTitleWindow());
 void GoCreator(object sender,RoutedEventArgs e)=>ShowCreator();
 CreatorWorkspace EnsureCreator(PostDraft? draft=null){
    if(StudioHost.Content is CreatorWorkspace current)return current;
    var pane=new CreatorWorkspace(draft);
    pane.AttachFlow(this);
    pane.IdentityChanged+=user=>{
        StudioAccount.Content=user==null?CreatorProfile.Exists?"核验已有登录":"B 站扫码登录":new TextBlock{Text=user.Name,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=138};
        StudioAccount.ToolTip=user==null?"优先核验本机已保存的账号，不自动申请二维码":user.Name+" · 已登录 · 进入投稿与回查";
        if(ActiveKey=="B站投稿与扫码登录")StudioBadge.Text=user==null?"未登录":"已登录";
    };
    StudioHost.Content=pane;
    return pane;
 }
 internal void ShowCreator(PostDraft? draft=null){
    EnsureCreator(draft);NavigatePage("B站投稿与扫码登录");
 }
 async void LoginStudio(object sender,RoutedEventArgs e){
    ShowCreator();
    await EnsureCreator().BeginLogin();
 }
 async void RestoreStudioLogin(object sender,RoutedEventArgs e){
    Loaded-=RestoreStudioLogin;
    if(!CreatorProfile.Exists||stopping||exiting)return;
    StudioAccount.Content="核验已有登录";
    await EnsureCreator().ResumeIfAvailable();
 }
 void CloseCreator(){
    if(SourceHost.Content is SourceWorkspace board)board.StopWork();
    if(StudioHost.Content is CreatorWorkspace pane){pane.EndSession();StudioHost.Content=null;}
 }
 void Studio<T>(Func<T> create) where T:Window{
    try{
        var existing=OwnedWindows.OfType<T>().FirstOrDefault();
        if(existing!=null){existing.WindowState=WindowState.Normal;existing.Activate();return;}
        var child=create();child.Owner=this;child.Show();
    }catch{Status.Text="工作台未能打开，请检查本机资料和程序文件。";}
 }
 CancellationTokenSource? renderCancel;
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
 // Only the dispatcher owns this display connection. WorkerPoll checks the
 // file, schema, stop generation and write protection before every reuse and
 // repeats the full integrity check at most 20 seconds after the last one.
 // Commands, login and background recovery keep their own Store instances.
 Store.WorkerPoll? displayPoll;
 string? displayFile;
 Store? listReader;
 string? listPage;
 string? displayError;
 long listRevision;
 Store DisplayStore(){
    Dispatcher.VerifyAccess();
    var file=RuntimePaths.Database;
    if(file!=displayFile){ReleaseDisplay();displayFile=file;}
    displayPoll??=new Store.WorkerPoll(file);
    return displayPoll.Next(out _);
 }
 void ReleaseDisplay(){
    listReader=null;listPage=null;
    displayPoll?.Dispose();displayPoll=null;
 }
 public MainWindow(){
    InitializeComponent();
    bool local=Application.Current is App {LocalStart:true};
    InitializeWorkerRecovery(!local);
    LoadDispatch();SetupWorkspace();
    if(Application.Current is App {OpenCreator:true})Loaded+=(_,_)=>ShowCreator();
    timer.Tick+=(_,_)=>RefreshVisible();timer.Start();
    StateChanged+=(_,_)=>{
        // Only suspend the shell repaint tick. Worker, account, and recovery
        // clocks must not depend on the window being visible.
        if(WindowState==WindowState.Minimized){timer.Stop();ReleaseDisplay();}
        else if(IsVisible&&!exiting&&!stopping&&!timer.IsEnabled){timer.Start();RefreshVisible();}
    };
    if(local)Title+=" · 本次未自动登录或恢复队列";
    else{Loaded+=StartCreatorCommands;Loaded+=RestoreStudioLogin;}
    Closed+=(_,_)=>{timer.Stop();ReleaseDisplay();scanCancel?.Cancel();renderCancel?.Cancel();discoveryStop?.Cancel();};
 }
 void ToggleTransfer(object sender,RoutedEventArgs e){
  try{
   using var s=new Store(RuntimePaths.Database);
   var held=s.IsTransferOnly();
   if(held&&MessageBox.Show("允许后台继续模拟提交已传完的样片？","仅离线模拟",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
   s.SetTransferOnly(!held);Refresh();
  }catch(Exception ex){Status.Text=ex.Message;}
 }
 void QuotaFixture(object sender,RoutedEventArgs e){
  try{using var s=new Store(RuntimePaths.Database);var code=int.Parse((string)((Button)sender).Tag);s.SetSampleQuotaResponse(code);Refresh();Status.Text="已设置本机模拟平台响应："+code+"；不直接解除已有暂停";}
  catch(Exception ex){Status.Text=ex.Message;}
 }
 void ShowWeekLab(object sender,RoutedEventArgs e)=>new WeekLabWindow{Owner=this}.ShowDialog();
 void ShowScanHistory(object sender,RoutedEventArgs e)=>new ScanHistoryWindow{Owner=this}.ShowDialog();
 void ShowSubmissionTrace(object sender,RoutedEventArgs e){
    if(SubmissionRows.SelectedItem is not SubmissionRow row){Status.Text="请先选择一条提交记录。";return;}
    new SubmissionTraceWindow(row){Owner=this}.ShowDialog();
 }
 void QuotaProbe(object sender,RoutedEventArgs e){
  try{using var s=new Store(RuntimePaths.Database);s.RequestSampleQuotaCheck();Refresh();Status.Text="已请求后台核验模拟额度";}
  catch(Exception ex){Status.Text=ex.Message;}
 }
 long receiptGeneration;
 void RecheckReceipt_Click(object sender,RoutedEventArgs e){
    if(RecoveryRows.SelectedItem is not ReceiptWork item){Status.Text="请先选择一条正在等待回查的记录。";return;}
    try{
        using var store=new Store(RuntimePaths.Database);
        bool queued=store.RequestReceiptCheck(item,receiptGeneration);
        Refresh();
        Status.Text=queued?"已请求后台提前查证，不会重新提交。":"请确认队列已启动且记录仍在退避中，已到期的记录将自动查证。";
    }catch(Exception ex){Status.Text="回查未安排："+ex.Message;}
 }
 void RequestAudit(object sender,RoutedEventArgs e){
  if(AuditRows.SelectedItem is not SeasonAudit a){Status.Text="请先选择待核对的季";return;}
  try{using var s=new Store(RuntimePaths.Database);s.RequestSeasonAudit(a.RenderId);Refresh();Status.Text="已送入后台复核队列";}
  catch(Exception ex){Status.Text=ex.Message;}
 }
 void RefreshVisible(){
    if(IsVisible&&WindowState!=WindowState.Minimized&&!stopping&&!exiting)RefreshPage(true);
 }
 void Refresh()=>RefreshPage(false);
 void RefreshPage(bool periodic){try{var s=DisplayStore();
 var page=ActiveKey;
 // Version is sampled before the query, so a concurrent commit cannot be
 // mistaken for a snapshot that has already been painted.
 if(page is "追番库" or "运行记录"){
    long version=s.DisplayRevision();
    if(!periodic||listPage!=page||!ReferenceEquals(listReader,s)||listRevision!=version){
        if(page=="追番库")RefreshLibrary(s);
        else LogPanel.Refresh(s.Events());
        listReader=s;listPage=page;listRevision=version;
    }
 }
 if(page=="样片接收")RefreshIntake(s);
 if(page=="离线投稿账本")QuotaSummary.Text=s.SampleQuotaSummary();
 if(page=="传输进度"){
 var only=s.IsTransferOnly();TransferRows.ItemsSource=s.Transfers();
 TransferHold.Content=only?"允许模拟提交":"仅传输，暂缓新提交";
 TransferSummary.Text=only?"新提交已暂缓，回账仍可进行":"按权限与队列状态模拟提交";
 }
 if(page=="模拟复核"){
 var audit=AuditRows.SelectedItem as SeasonAudit;
 var audits=s.SeasonAudits();AuditRows.ItemsSource=audits;
 if(audit!=null)AuditRows.SelectedItem=audits.FirstOrDefault(x=>x.Show==audit.Show&&x.Season==audit.Season);
 }
 if(page=="总览 / 演练任务")Jobs.ItemsSource=s.Jobs();
 if(page=="离线投稿账本"){
 var submission=(SubmissionRows.SelectedItem as SubmissionRow)?.Attempt;
 var attempts=s.Submissions();
 if(!SubmissionRows.Items.OfType<SubmissionRow>().SequenceEqual(attempts)){
    SubmissionRows.ItemsSource=attempts;
    if(submission!=null)SubmissionRows.SelectedItem=attempts.FirstOrDefault(x=>x.Attempt==submission);
 }
 }
 if(page=="后台渲染"){
 var renderId=(RenderRows.SelectedItem as RenderJob)?.Id;
 var renders=s.RenderJobs();
 if(!RenderRows.Items.OfType<RenderJob>().SequenceEqual(renders)){
   RenderRows.ItemsSource=renders;
   if(renderId!=null)RenderRows.SelectedItem=renders.FirstOrDefault(x=>x.Id==renderId);
 }
 var selected=(DeliveryRows.SelectedItem as Delivery)?.RenderId;
 var deliveries=s.Deliveries();
 if(!DeliveryRows.Items.OfType<Delivery>().SequenceEqual(deliveries)){
   DeliveryRows.ItemsSource=deliveries;
   if(selected!=null)DeliveryRows.SelectedItem=deliveries.FirstOrDefault(x=>x.RenderId==selected);
 }
 }
 if(page=="回账等待"){
 var pending=s.PendingReceipts();
 var prior=(RecoveryRows.SelectedItem as ReceiptWork)?.Attempt;
 if(!RecoveryRows.Items.OfType<ReceiptWork>().SequenceEqual(pending)){
    RecoveryRows.ItemsSource=pending;
    RecoveryRows.SelectedItem=pending.FirstOrDefault(x=>x.Attempt==prior);
 }
 receiptGeneration=s.Control().Generation;
 ReceiptHint.Text=pending.Count==0?"暂无待查记录。":$"待核实 {pending.Count} 条 · 结果未知 {pending.Count(x=>!x.Accepted)} · 已受理待回读 {pending.Count(x=>x.Accepted)}";
 }
 if(page=="导入冲突")ImportConflicts.ItemsSource=s.LastImportReport()?.Conflicts;
 UpdateShell(s);
 // Never erase a command's newer result when a background refresh succeeds.
 if(Status.Text==displayError||Status.Text=="正在读取本机记录…")
    Status.Text=displayError==null?"本机记录已加载":"本机记录已恢复，已刷新当前页面。";
 displayError=null;
 }catch(Exception e){
    ReleaseDisplay();
    displayError="读取失败（未重置数据库）："+e.Message;
    Status.Text=displayError;
 }}
 // A stopped Worker has no heartbeat until run-queue. Identify the actual
 // server of this database's pipe, never a process found by name or stale PID.
 [System.Runtime.InteropServices.DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
 static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint pid);
 internal WorkerIdentity? IsolatedWorker {get;set;}
 internal static bool SameWorker(WorkerIdentity? expected,WorkerIdentity? live)=>
    expected is {Pid:>0,StartTicks:>0}&&live!=null&&expected.Pid==live.Pid&&expected.StartTicks==live.StartTicks&&
    Path.IsPathFullyQualified(expected.Executable)&&Path.IsPathFullyQualified(live.Executable)&&
    string.Equals(Path.GetFileName(expected.Executable),"Xuji.Worker.exe",StringComparison.OrdinalIgnoreCase)&&
    string.Equals(expected.Executable,live.Executable,StringComparison.OrdinalIgnoreCase);
 static bool HasWorker(string database){
    if(!Mutex.TryOpenExisting("Local\\"+RuntimePaths.Pipe(database),out var mutex))return false;
    mutex.Dispose();return true;
 }
 string ExpectedWorker(string database){
    if(RuntimePaths.TestDirectory==null)
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe"));
    var temp=Path.GetFullPath(Path.GetTempPath());
    var expected=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","engine","Xuji.Worker.exe"));
    if(Path.GetRelativePath(temp,database).Split(Path.DirectorySeparatorChar) is not [var lab,"offline.db"]||
       !lab.StartsWith("Xuji-FlowCheck-",StringComparison.Ordinal)||
       Path.GetRelativePath(temp,expected).Split(Path.DirectorySeparatorChar) is not [var root,"engine","Xuji.Worker.exe"]||
       !root.StartsWith("Xuji-FlowDesktop-",StringComparison.Ordinal)||IsolatedWorker is not {} owner||
       !expected.Equals(owner.Executable,StringComparison.OrdinalIgnoreCase)||!SameWorker(owner,WorkerIdentity.Find(owner.Pid)))
        throw new InvalidOperationException("隔离验证只能复用本次临时资料库的后台。");
    MediaEngine.RejectLinks(database);
    MediaEngine.RejectLinks(expected);
    return expected;
 }
 async Task<(WorkerIdentity Owner,string Reply)> WorkerRequest(string database,string command,WorkerIdentity? expected=null){
    if(database!=RuntimePaths.Database)throw new InvalidOperationException("后台资料库路径已变化。");
    var exe=ExpectedWorker(database);
    using var pipe=new NamedPipeClientStream(".",RuntimePaths.Pipe(database),PipeDirection.InOut,
        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
    await pipe.ConnectAsync(timeout.Token);
    if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out var pid)||pid is 0 or >int.MaxValue||
       WorkerIdentity.Find((int)pid) is not {} live||!SameWorker(expected??live,live)||
       RuntimePaths.TestDirectory!=null&&!SameWorker(IsolatedWorker,live)||database!=RuntimePaths.Database)
        throw new IOException("后台身份或资料库已变化，已取消本次操作。");
    if(!exe.Equals(live.Executable,StringComparison.OrdinalIgnoreCase)){
        // Only a previous full installation may get a generation-scoped exit.
        var parent=Path.GetDirectoryName(live.Executable)!;
        if(RuntimePaths.TestDirectory!=null||!Path.GetFileName(parent).Equals("worker",StringComparison.OrdinalIgnoreCase)||
           !File.Exists(Path.Combine(parent,"..","Xuji.Desktop.exe"))||
           command!="status"&&!command.StartsWith("shutdown:",StringComparison.Ordinal))
            throw new IOException("当前资料库连接的后台不属于本次安装。");
        WorkerHealth.FingerprintOf(live.Executable);
    }
    using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
    using var reader=new StreamReader(pipe,leaveOpen:true);
    await writer.WriteLineAsync(command);
    var reply=await reader.ReadLineAsync(timeout.Token)??throw new IOException("后台无响应。");
    return (live,reply);
 }
 async Task<WorkerIdentity?> EnsureWorker(Func<bool> current){
    string database=RuntimePaths.Database,exe=ExpectedWorker(database);
    if(!File.Exists(exe))throw new FileNotFoundException("缺少独立后台，请使用完整发布目录",exe);
    if(!current())return null;
    if(HasWorker(database)){
        var (live,reply)=await WorkerRequest(database,"status");
        if(!current())return null;
        if(!reply.StartsWith("后台在线 / ",StringComparison.Ordinal))throw new IOException("后台响应不匹配。");
        using var store=new Store(database);
        var beat=store.ReadWorkerBeat();
        if(exe.Equals(live.Executable,StringComparison.OrdinalIgnoreCase)&&
           (beat==null||!SameWorker(beat.Owner,live)||beat.Fingerprint==WorkerHealth.FingerprintOf(exe)))return live;
        await StopMismatchedWorker(database,live);
    }
    if(!current())return null;
    if(RuntimePaths.TestDirectory!=null||HasWorker(database))throw new IOException("无法确认本次后台，未启动第二个进程。");
    using var started=Process.Start(new ProcessStartInfo(exe){
        UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,WorkingDirectory=Path.GetDirectoryName(exe)
    })??throw new IOException("未能启动后台。");
    var owner=new WorkerIdentity(started.Id,started.StartTime.ToUniversalTime().Ticks,exe);
    var ready=await WorkerRequest(database,"status",owner);
    if(!ready.Reply.StartsWith("后台在线 / ",StringComparison.Ordinal))throw new IOException("新版后台未就绪。");
    return ready.Owner;
 }
 async Task StopMismatchedWorker(string database,WorkerIdentity owner){
    using var store=new Store(database);
    var state=store.Control();
    if(RuntimePaths.TestDirectory!=null||state.Intent!="stopped")
        throw new IOException("已有其他版本的后台正在运行，未重复启动。");
    var stopped=await WorkerRequest(database,"shutdown:"+state.Generation,owner);
    if(stopped.Reply!="后台正在退出")throw new IOException("原后台未确认停止，未启动第二个进程。");
    for(int i=0;i<40&&HasWorker(database);i++)await Task.Delay(75);
    if(HasWorker(database))ForceStopRecordedWorker(database,state.Generation,owner);
    if(HasWorker(database))throw new IOException("原后台尚未退出，未启动第二个进程。");
 }
 async void Drill(object sender,RoutedEventArgs e)=>await StartDesktop("drill");
 async void Stop(object sender,RoutedEventArgs e)=>await StopDesktop(false);
 async void Shutdown(object sender,RoutedEventArgs e)=>await StopDesktop(true);
 async void Import(object sender,RoutedEventArgs e){var dialog=new OpenFileDialog{Filter="监控名单 JSON|*.json",Title="选择 monitor_map.json（只读）"};if(dialog.ShowDialog()!=true)return;try{var report=await Task.Run(()=>{using var s=new Store(RuntimePaths.Database);return s.Import(dialog.FileName);});Status.Text=$"导入：源 {report.Source}，新增 {report.Added}，已有 {report.Existing}，冲突 {report.Conflicts.Length}，目标独有 {report.DestinationOnly.Length}（保留新端已有设置）；未迁移启动意图。";Refresh();}catch(Exception ex){Status.Text="导入失败，未提交："+ex.Message;}}
 void Export(object sender,RoutedEventArgs e){
    var dialog=new SaveFileDialog{Filter="运行记录 JSON|*.json",FileName=$"序集-运行记录-{DateTime.Now:yyyyMMdd-HHmmss}.json",
        Title="导出最近 500 条原始运行记录，包含账号信息和本机路径"};
    if(dialog.ShowDialog(this)!=true)return;
    try{
        using var s=new Store(RuntimePaths.Database);
        var events=s.Events();
        File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(events,new JsonSerializerOptions{WriteIndented=true}));
        Status.Text=$"已导出 {events.Count} 条原始运行记录，未应用页面筛选。可能包含账号信息和本机路径，请勿直接转发。";
    }catch(Exception ex){Status.Text="运行记录导出失败。"+ex.Message;}
 }
 void SearchChanged(object sender,TextChangedEventArgs e){if(Shows!=null)ApplyLibraryFilter();}
 async void RenderFixture(object sender,RoutedEventArgs e){
  if(renderCancel!=null){Status.Text="已有出片测试运行";return;}
  string? ffmpeg;
  try{
   using(var s=new Store(RuntimePaths.Database)){
    if(!s.Dispatch().Render)throw new InvalidOperationException("仅投库存模式下不能生成样片");
    ffmpeg=s.ConfiguredEncoder();
   }
   if(ffmpeg==null||!EnvironmentCheck.Pair(ffmpeg))ffmpeg=PickEncoder();
   if(ffmpeg==null)return;
  }catch(Exception ex){Status.Text=ex.Message;return;}
  var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
  renderCancel=MediaWorkScope.Link();var token=renderCancel.Token;
  try{
   Status.Text="正在生成隔离样片并加入后台队列，不读取原素材…";
   var result=await Task.Run(async()=>{
    using var queue=new Store(RuntimePaths.Database);
    return await queue.GenerateFixtureOutput(ffmpeg,probe,token);
   },token);
   Status.Text="已加入渲染队列 #"+result+"，可在「本地渲染任务」查看进度。";Refresh();
  }catch(OperationCanceledException){Status.Text="出片已取消，未发布的临时文件保留";}catch(Exception ex){Status.Text="出片失败："+ex.Message;}finally{renderCancel.Dispose();renderCancel=null;}
 }
 void CancelRender(object sender,RoutedEventArgs e){renderCancel?.Cancel();}
 void TogglePause(string scope,string key,bool? displayed=null){
    bool saved=false;
    try{
        using var s=new Store(RuntimePaths.Database);
        var held=s.Pauses().Any(x=>x.Scope==scope&&x.Key==key&&x.Paused);
        if(displayed.HasValue&&displayed!=held){
            Refresh();
            Status.Text="暂停状态已变化，已刷新显示。本次未更改设置。";
            return;
        }
        var label=scope switch{
            "upload"=>"上传","preparation"=>"准备",
            _=>"番剧「"+s.Shows().Single(x=>x.Id==key).Site+"」"
        };
        s.SetScopePaused(scope,key,!held);
        saved=true;
        (StudioHost.Content as CreatorWorkspace)?.InvalidateMembershipAudit();
        string message;
        if(scope=="upload"&&StudioHost.Content is CreatorWorkspace creator&&creator.ChangePostingScope(!held)){
            message=held?"已恢复投稿，正在核对下一集。":"已暂停新投稿。下载、出片、回查和合集整理继续。";
        }else if(!held){
            var stopped=$"已暂停{label}，本次自动任务已停止。解除暂停后需重新确认启动，已发送的请求请核对回执。";
            message=StudioHost.Content is CreatorWorkspace pane&&pane.CancelForScopePause(stopped,key)
                ?stopped:$"已暂停{label}。已发送的请求请核对回执。";
        }else{
            message=$"已解除{label}暂停。"+(s.Control().Intent=="stopped"?"本地队列仍已停止。":"本地队列按现有设置运行。")+
                (StudioHost.Content is CreatorWorkspace {ContinuousRunning:true}?"":"如需运行 Bangumi 全流程，请重新确认启动。");
        }
        Status.Text=message;
        Refresh();
    }catch(Exception ex){
        Status.Text=(saved?"暂停设置已保存，未能确认任务状态。请检查运行记录。":"未能更新暂停设置。")+ex.Message;
    }
 }
 void PauseUpload(object sender,RoutedEventArgs e)=>TogglePause("upload","",UploadPauseButton.Tag as bool?);
 void PausePreparation(object sender,RoutedEventArgs e)=>TogglePause("preparation","",PreparationPauseButton.Tag as bool?);
 void PauseShow(object sender,RoutedEventArgs e){
    if(Shows.SelectedItems.Count==1&&Shows.SelectedItem is ShowRow row)TogglePause("show",row.Id);
    else Status.Text="请只选一部番剧再暂停或恢复。";
 }
 async void RunRenderQueue(object sender,RoutedEventArgs e)=>await StartDesktop("run-queue");
 bool renderRetryPending;
 void RenderSelectionChanged(object sender,SelectionChangedEventArgs e)=>UpdateRenderActions();
 void UpdateRenderActions(){
  var job=RenderRows.SelectedItem as RenderJob;
  RenderCancelSelected.IsEnabled=job is {State:"queued" or "running",Error:not "CANCEL_REQUESTED"};
  RenderRetrySelected.IsEnabled=!renderRetryPending&&job is {State:"needs_review" or "cancelled"};
  RenderPreflightSelected.IsEnabled=job is {State:"completed"};
  RenderViewSelected.IsEnabled=job!=null;
 }
 void CancelSelectedRender(object sender,RoutedEventArgs e){
  if(RenderRows.SelectedItem is not RenderJob {State:"queued" or "running",Error:not "CANCEL_REQUESTED"} job){
   Status.Text="请选择排队中或正在渲染且尚未申请取消的任务。";return;
  }
  try{
   using var db=new Store(RuntimePaths.Database);
   bool changed=db.CancelRenderJob(job.Id,job.Generation,job.State);
   Refresh();
   Status.Text=!changed?"任务状态已变化，未发送取消请求。":job.State=="queued"?
    $"已取消排队任务 #{job.Id}。":$"已申请取消任务 #{job.Id}，等待后台确认。";
  }catch(Exception ex){Status.Text=ex.Message;}
 }
 async void RetrySelectedRender(object sender,RoutedEventArgs e){
  if(renderRetryPending||stopping||exiting)return;
  if(RenderRows.SelectedItem is not RenderJob {State:"needs_review" or "cancelled"} job){
   Status.Text="请选择待核实或已取消的任务。";return;
  }
  using var work=MediaWorkScope.Link();
  string path=RuntimePaths.Database;
  renderRetryPending=true;UpdateRenderActions();
  Status.Text=$"正在核对任务 #{job.Id} 的原片、尾段和输出路径…";
  try{
   bool changed=await Task.Run(()=>{
    using var db=new Store(path);
    return db.RetryRenderJob(job.Id,job.Generation,job.State,work.Token);
   },work.Token);
   if(stopping||exiting||work.IsCancellationRequested||ActiveKey!="后台渲染")return;
   Refresh();
   Status.Text=changed?$"任务 #{job.Id} 已重新排队，后台启停状态不变。":"任务状态已变化，未重新入队。";
  }catch(OperationCanceledException)when(work.IsCancellationRequested){}
  catch(Exception ex){if(!stopping&&!exiting&&ActiveKey=="后台渲染")Status.Text=ex.Message;}
  finally{renderRetryPending=false;if(!exiting)UpdateRenderActions();}
 }
 async void BindSample(object sender,RoutedEventArgs e){
  if(RenderRows.SelectedItem is not RenderJob job||!int.TryParse(SampleSeason.Text,out var season)||!int.TryParse(SampleEpisode.Text,out var episode)||season<1||episode<1){
   Status.Text="请选择已完成渲染，并填写正整数季、集";return;
  }
  if(MessageBox.Show($"将任务 {job.Id}（{job.Show}）绑定至第 {season} 季第 {episode} 集？绑定后不可改。队列运行且已授权时自动模拟提交。","仅离线模拟",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
  try{using var work=MediaWorkScope.Link();Status.Text="正在验证成片与季集，请稍候…";await Task.Run(()=>{using var s=new Store(RuntimePaths.Database);s.BindDelivery(job.Id,season,episode,token:work.Token);});Refresh();Status.Text="已绑定，未变更权限及运行状态";}
  catch(Exception ex){Status.Text=ex.Message;}
 }
 void OpenPreflight(object sender,RoutedEventArgs e){
   if(RenderRows.SelectedItem is not RenderJob {State:"completed"} job){Status.Text="请在下方选择已出片的任务。";return;}
   NavigatePage("投稿准备");Panel<PostCheckPanel>("投稿准备").SelectJob(job.Id);
   Status.Text="已带入成片 #"+job.Id+"，这里只做本机预检。";
 }
 void ShowRenderEvidence(object sender,RoutedEventArgs e){
   if(RenderRows.SelectedItem is not RenderJob job){Status.Text="请先选择一条渲染任务。";return;}
   new RenderDetails(job){Owner=this}.ShowDialog();
 }
}
