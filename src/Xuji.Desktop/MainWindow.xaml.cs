using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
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
        if(WindowState==WindowState.Minimized)timer.Stop();
        else if(IsVisible&&!exiting&&!stopping&&!timer.IsEnabled){timer.Start();RefreshVisible();}
    };
    if(local)Title+=" · 本次未自动登录或恢复队列";
    else{Loaded+=StartCreatorCommands;Loaded+=RestoreStudioLogin;}
    Closed+=(_,_)=>{timer.Stop();scanCancel?.Cancel();renderCancel?.Cancel();discoveryStop?.Cancel();};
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
    if(!IsVisible||WindowState==WindowState.Minimized)return;
    // Refresh only the visible workspace on periodic ticks. Hidden sample tables
    // should not reset selections or perform I/O during a live upload.
    if(ActiveKey is not ("工作台" or "多源追番与自动下载" or "实际逐集进度" or "B站投稿与扫码登录" or
        "剪辑与投稿工具" or "运行记录" or "追番库" or "开发范围" or "环境与路径")){Refresh();return;}
    try{
        using var db=new Store(RuntimePaths.Database);
        if(ActiveKey=="追番库")RefreshLibrary(db);
        UpdateShell(db);
    }catch(Exception ex){Status.Text="刷新未完成 · "+ex.GetType().Name;}
 }
 void Refresh(){try{using var s=new Store(RuntimePaths.Database);
 var page=ActiveKey;
 if(page=="追番库")RefreshLibrary(s);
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
 var deliveries=s.Deliveries();DeliveryRows.ItemsSource=deliveries;
 if(selected!=null)DeliveryRows.SelectedItem=deliveries.FirstOrDefault(x=>x.RenderId==selected);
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
 UpdateShell(s);}catch(Exception e){Status.Text="读取失败（未重置数据库）："+e.Message;}}
 async Task EnsureWorker(Func<bool> current){try{await RuntimePaths.Send(RuntimePaths.Database,"status");return;}catch(TimeoutException){}catch(OperationCanceledException){}catch(IOException){}
 if(!current())return;
 if(RuntimePaths.TestDirectory!=null)throw new InvalidOperationException("隔离验证只能连接已指定临时库的后台。");
 var exe=Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");if(!File.Exists(exe))throw new FileNotFoundException("缺少独立后台，请使用完整发布目录",exe);
 Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true});
 for(int i=0;i<10;i++){if(!current())return;await Task.Delay(300);try{await RuntimePaths.Send(RuntimePaths.Database,"status");return;}catch(TimeoutException){}catch(OperationCanceledException){}catch(IOException){}}throw new IOException("后台启动超时");}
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
 void SearchChanged(object sender,TextChangedEventArgs e){if(Shows!=null)Refresh();}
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
        string message;
        if(!held){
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
 void CancelSelectedRender(object sender,RoutedEventArgs e){if(RenderRows.SelectedItem is not RenderJob job){Status.Text="请选择渲染任务";return;}try{using var s=new Store(RuntimePaths.Database);s.CancelRenderJob(job.Id);Status.Text="取消请求已持久化";Refresh();}catch(Exception ex){Status.Text=ex.Message;}}
 void RetrySelectedRender(object sender,RoutedEventArgs e){if(RenderRows.SelectedItem is not RenderJob job){Status.Text="请选择渲染任务";return;}try{using var s=new Store(RuntimePaths.Database);s.RetryRenderJob(job.Id);Status.Text="已核对源指纹和输出路径，重入队列；未解除全局停机";Refresh();}catch(Exception ex){Status.Text=ex.Message;}}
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
   NavigatePage("投稿准备");PostPanel.SelectJob(job.Id);
   Status.Text="已带入成片 #"+job.Id+"，这里只做本机预检。";
 }
 void ShowRenderEvidence(object sender,RoutedEventArgs e){
   if(RenderRows.SelectedItem is not RenderJob job){Status.Text="请先选择一条渲染任务。";return;}
   new RenderDetails(job){Owner=this}.ShowDialog();
 }
}
