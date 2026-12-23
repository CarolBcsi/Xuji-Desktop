using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CreatorLiveWindow:Window {
    public CreatorLiveWindow(PostDraft? draft=null,bool standalone=false){
        CreatorVisual.WindowStyle(this);
        Title="序集  ·  投稿工作台";Width=1250;Height=830;MinWidth=880;MinHeight=610;
        WindowStartupLocation=standalone?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner;
        var panel=new CreatorWorkspace(draft);
        Content=panel;
        Closed+=(_,_)=>panel.EndSession();
    }
}

public sealed partial class CreatorWorkspace:UserControl {
    public event Action<NativeIdentity?>? IdentityChanged;
    readonly NativeArchivePanel library=new();
    readonly NativeMapPanel map=new();
    readonly NativeRepairPanel repairs=new();
    readonly RepairPlanPanel repairPlan=new();
    readonly LegacyReceiptPanel olderReceipts=new();
    readonly ExistingOrderPanel existingOrder=new();
    readonly AutoQueuePanel queue=new();
    readonly CreatorMediaPanel media=new();
    readonly VideoCoverPanel covers=new();
    readonly Button newSeason=Button("新建合集…");
    readonly TabControl tabs=new();
    readonly Image qr=new(){Width=244,Height=244,Visibility=Visibility.Collapsed,Margin=new Thickness(8)};
    readonly TextBlock loginHint=Note("请在手机上打开哔哩哔哩扫一扫");
    readonly TextBlock account=Note("未登录"),status=Note("扫码后自动同步本人稿件和合集。不会读取其他软件的登录。"),
        pick=Note("等待账号目录"),result=Note("未提交"),summary=Note("等待同步");
    readonly Button sign=Button("扫码登录"),leave=Button("退出账号"),sync=Button("同步全部"),cancel=Button("停止"),
        submit=Button("上传并公开提交 1 条");
    readonly ComboBox tid=new(){MinWidth=172,MaxWidth=295,Padding=new Thickness(7),IsTextSearchEnabled=true,
        DisplayMemberPath=nameof(NativeCategory.Label),ToolTip="默认动画。输入分区名称首字可跳转。"};
    readonly TextBlock categoryHint=Note("默认动画，登录后加载可选分区。");
    readonly TextBox origin=new(){MinWidth=200,MaxLength=200,Padding=new Thickness(7),Visibility=Visibility.Collapsed};
    readonly Dictionary<string,int> overrides=new();
    readonly HashSet<long> acceptedThisSession=new();
    readonly HashSet<long> standaloneAccepted=new();
    bool restoredLogin,standaloneOnly;
    bool? followBeforeFlow;
    bool CanFollow(long aid,long collection)=>follow.IsChecked==true&&
        (slot is {Continuous:true} grant?grant.HasCollection(collection):
         standaloneOnly?standaloneAccepted.Contains(aid):!restoredLogin||acceptedThisSession.Contains(aid));
    bool assigning;
    readonly ComboBox rights=new(){ItemsSource=new[]{"自制","转载"},SelectedIndex=0,Padding=new Thickness(6)};
    readonly TextBlock readiness=Note("登录后自动核对可投条件。");
    readonly CheckBox follow=new(){Content="受理后自动回查、入集并按集号排序",Margin=new Thickness(4,6,4,8),IsChecked=true};
    readonly DataGrid journal=new(){IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,RowHeight=33};
    readonly TextBlock journalStatus=Note("登录后显示当前账号的本机投稿回执与平台回查结果。");
    readonly CreatorResultPanel notes=new();
    readonly ProgressBar bar=new(){Height=5,Maximum=1};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMinutes(30)};
    NativeCreator? client;
    CancellationTokenSource? running;
    bool closed;
    string? renderedSubmitContent;
    string? renderedReadiness;
    bool? renderedSubmitEnabled;
    bool? renderedSubmitAction;
    Task inspection=Task.CompletedTask;
    long version;
    static readonly SemaphoreSlim accountLease=new(1,1);
    static TextBlock Note(string text)=>new(){Text=text,FontSize=13,Foreground=CreatorVisual.Muted,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,5,0,5),VerticalAlignment=VerticalAlignment.Center};
    static Button Button(string name)=>new(){Content=name,Margin=new Thickness(0,3,6,3),Padding=new Thickness(12,6,12,6)};
    static ScrollViewer Scroll(UIElement child)=>new(){Content=child,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};

    public CreatorWorkspace():this(null){}
    public CreatorWorkspace(PostDraft? draft){
        covers.Prefer(queue.SelectedPreferences.Cover);
        queue.CoverChanged+=covers.Prefer;
        queue.PrioritySaved+=dispatch=>flowOwner?.SyncPostingPriority(dispatch);
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/CreatorTheme.xaml",UriKind.Relative)});
        FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=14;UseLayoutRounding=true;
        Background=CreatorVisual.Surface;Foreground=CreatorVisual.Ink;
        var root=new DockPanel{Margin=new Thickness(8)};
        var header=new WrapPanel{Margin=new Thickness(2,0,0,10)};
        var open=Button("开放平台只读查询");
        account.FontSize=14;account.FontWeight=FontWeights.SemiBold;account.Foreground=CreatorVisual.Ink;
        account.Margin=new Thickness(7,2,11,2);
        foreach(UIElement x in new UIElement[]{pagePicker,accountIcon,account,sign,sync,cancel,leave,newSeason,restoreMissing,open,more})header.Children.Add(x);
        WireMissingSeason();
        newSeason.Click+=async(_,_)=>{
            if(slot!=null||controlling||CreatorProfile.Paused||client?.Directory==null){status.Text="请先停止自动投稿并完整同步。";return;}
            await Run(async ct=>{
                var dialog=new SeasonCreationWindow(client,RuntimePaths.Database){Owner=Window.GetWindow(this)};
                using(var registration=ct.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();})))
                    dialog.ShowDialog();
                ct.ThrowIfCancellationRequested();
                if(dialog.Failure is {} error&&(NativeCreator.RequiresPause(error)||NativeCreator.NeedsLogin(error)))throw error;
                if(!CreatorProfile.Paused)await RefreshDirectory(ct,false);
            });
        };
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        AddFlow(root);
        var statusIcon=CreatorVisual.Icon("\uE946",CreatorVisual.Muted,14);
        statusIcon.Margin=new Thickness(2,1,5,1);
        bar.Background=CreatorVisual.Edge;bar.Foreground=CreatorVisual.Accent;bar.BorderThickness=new(0);
        var bottom=new StackPanel{Children={bar,new DockPanel{Children={statusIcon,status}}}};
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var home=BuildPostPage(draft);
        void Tab(string name,UIElement child)=>tabs.Items.Add(new TabItem{Header=name,Tag=child,
            Content=child==home?child:CreatorVisual.Card(child,2),Padding=new Thickness(10,6,10,7)});
        Tab("排片与投稿",home);Tab("稿件与合集",library);Tab("详情与名单对照",map);
        library.DeleteRequested+=async row=>await RequestRemoval(row);
        repairs.Navigate+=LocateArchive;
        Tab("补档与复核",new TabControl{Name="RepairViews",Items={
            new TabItem{Header="补档对照",Content=repairs,Padding=new Thickness(12,6,12,6)},
            new TabItem{Header="锁定与退回 · 原片核对",Content=repairPlan,Padding=new Thickness(12,6,12,6)}
        }});
        Tab("回执与核序",BuildJournal());
        Tab("审核与修订",ReviewTab());
        notes.NavigateRequested+=LocateArchive;
        Tab("手工记录",notes);
        Tab("旧回执核对",olderReceipts);
        Tab("合集核序",existingOrder);
        Tab("管理合集",seasonManagement);
        Tab("批量投稿",batchPost);
        BindBatchPage();
        WireSeasonManagement();
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,tabs)){PopulateSelectedView();UpdateFlowStrip();}};
        existingOrder.NavigateRequested+=LocateArchive;
        existingOrder.SubmitRequested+=async ()=>{
            if(slot!=null||controlling||waitingForFlow||CreatorProfile.Paused||client?.Directory==null){
                status.Text="请先停止自动投稿并完整同步。";return;
            }
            await Run(async ct=>{
                status.Text="核对待移出的合集成员…";
                var message=await existingOrder.SubmitAsync(client,RuntimePaths.Database,ct);
                if(!CreatorProfile.Paused&&!message.StartsWith("已取消",StringComparison.Ordinal))await RefreshDirectory(ct,false);
                status.Text=message;
            });
        };
        existingOrder.RepairRequested+=async id=>{
            if(slot!=null||controlling||waitingForFlow||CreatorProfile.Paused||client?.Directory==null){
                status.Text="请先停止自动投稿并完整同步。";return;
            }
            await Run(async ct=>{
                status.Text="核对选中合集的稿件、章节与发布时间…";
                var message=await existingOrder.RepairAsync(client,RuntimePaths.Database,id,ct);
                if(!CreatorProfile.Paused&&!message.StartsWith("已取消",StringComparison.Ordinal))await RefreshDirectory(ct,false);
                status.Text=message;
            });
        };
        root.Children.Add(new Grid{Children={tabs,inlineArea}});Content=root;
        ConfigureLayout(root,header,open,bottom,home);
        ConfigureContinuity();
        sign.Click+=async(_,_)=>await BeginLogin();
        sync.Click+=async(_,_)=>{
            if(slot==null&&!waitingForFlow&&!controlling&&CanConnectManually())await Run(Refresh);
        };
        timer.Tick+=async(_,_)=>{
            if(slot==null&&!CreatorProfile.Paused&&running==null&&!waitingForFlow&&!controlling&&client?.Account!=null)
                await Run(Refresh);
        };
        submit.Click+=async(_,_)=>await Run(Upload);
        leave.Click+=(_,_)=>Logout();
        cancel.Click+=(_,_)=>{if(slot!=null||waitingForFlow)CancelAutomation();running?.Cancel();};
        open.Click+=(_,_)=>new CreatorOpenWindow{Owner=Window.GetWindow(this)}.ShowDialog();
        queue.Picked+=item=>inspection=Inspect(item);
        rights.SelectionChanged+=(_,_)=>{origin.Visibility=rights.SelectedIndex==1?Visibility.Visible:Visibility.Collapsed;Controls();};
        tid.SelectionChanged+=(_,_)=>{
            if(assigning)return;
            if(queue.Current is {} item&&tid.SelectedItem is NativeCategory c)overrides[item.Collection]=c.Tid;
            Controls();
        };
        origin.TextChanged+=(_,_)=>Controls();
        media.CandidateChanged+=_=>Controls();
        queue.BeginSync();Controls();
    }
    bool CanConnectManually(){
        if(closed||running!=null)return false;
        if(!CreatorProfile.Paused)return true;
        try{profile.ContinueManually();return true;}
        catch{status.Text="另一工作台正在使用登录区，或无法恢复连接。";return false;}
    }
    internal Task BeginLogin(){
        tabs.SelectedIndex=0;
        if(client?.Account!=null||!CanConnectManually())return Task.CompletedTask;
        return CreatorProfile.Exists?Run(Restore):Run(Login);
    }
    internal void EndSession(){
        if(closed)return;
        ClearReconnect();
        waitingForFlow=false;
        Disarm("closed","工作台已关闭。");
        Store.ClearPublished(this);
        ReleaseViews();
        ClearJournal();
        closed=true;timer.Stop();running?.Cancel();queue.EndSession();media.Reset();covers.Reset();
        repairPlan.Reset();
        if(running==null){client?.Dispose();client=null;profile.Dispose();}
        IdentityChanged?.Invoke(null);
    }
    void Controls(){
        bool idle=running==null,logged=client?.Account!=null;
        notes.BindAccount(client?.Account?.Uid??0);
        MissingControls();
        covers.IsEnabled=idle&&slot==null&&!waitingForFlow&&!controlling;
        existingOrder.IsEnabled=idle&&slot==null&&!controlling&&!waitingForFlow;
        seasonManagement.IsEnabled=existingOrder.IsEnabled&&logged&&client?.Directory!=null&&!CreatorProfile.Paused;
        library.AllowRemoval=seasonManagement.IsEnabled;
        newSeason.IsEnabled=idle&&logged&&slot==null&&client?.Directory!=null&&!CreatorProfile.Paused;
        remember.IsEnabled=idle;forget.IsEnabled=idle;
        forget.Visibility=CreatorProfile.Exists?Visibility.Visible:Visibility.Collapsed;
        sign.IsEnabled=idle&&!logged;leave.IsEnabled=idle&&logged;sync.IsEnabled=idle&&logged;
        cancel.IsEnabled=!idle;media.IsEnabled=rights.IsEnabled=origin.IsEnabled=tid.IsEnabled=follow.IsEnabled=idle;
        queue.IsEnabled=true;queue.ConfigurationLocked=!idle||slot!=null||controlling||waitingForFlow;queue.UpdateLiveControls();
        var item=queue.Current;
        var original=rights.SelectedIndex==0;
        var block=CreatorProfile.Paused?"平台要求暂停，暂不提交。":!logged?"等待登录。":
            CurrentQuota is {} due?QuotaLabel(due):
            client!.SubmissionBlock(item,tid.SelectedItem as NativeCategory,item==null?null:media.Verified(item),original,origin.Text.Trim());
        var submitContent=original?"确认自制及发布权，公开投稿 1 条":"确认转载授权，公开投稿 1 条";
        if(!String.Equals(renderedSubmitContent,submitContent,StringComparison.Ordinal)){
            submit.Content=submitContent;renderedSubmitContent=submitContent;
        }
        var submitEnabled=idle&&block==null;
        if(renderedSubmitEnabled!=submitEnabled){submit.IsEnabled=submitEnabled;renderedSubmitEnabled=submitEnabled;}
        var readinessText=!idle?"正在处理，请勿重复操作。":block??$"将以 {client!.Account!.Name} 的名义公开投稿 · {((NativeCategory)tid.SelectedItem).Label} · 仅当前第 {item!.Episode} 话";
        if(!String.Equals(renderedReadiness,readinessText,StringComparison.Ordinal)){
            readiness.Text=readinessText;renderedReadiness=readinessText;
        }
        AutoControls();
        UpdateHeader();
        UpdatePostingHoldControls();
        BatchControls();
        if(renderedSubmitAction!=submit.IsEnabled){
            CreatorVisual.SetAction(submit,submit.IsEnabled);renderedSubmitAction=submit.IsEnabled;
        }
        // A shell start request may become actionable after a login, directory
        // refresh, rights change, or pause recovery. Keep the decision in the
        // workspace so any of those paths continues the same request once.
        if(startRequested&&client?.Account!=null&&client.Directory!=null&&
            !IsSyncing&&rights.SelectedIndex==0&&!CreatorProfile.Paused)
            ScheduleRequestedWorkflow();
    }
    void Logout(string message="已退出本机账号，重新登录需扫码。"){
        Disarm("offline","本次授权已清除。");receiptCount=0;
        Store.ClearPublished(this);
        timer.Stop();version++;queue.BeginSync();media.Reset();covers.Reset();client?.Dispose();client=null;
        ForgetSaved();
        if(!CreatorProfile.Exists)remember.IsChecked=true;
        profile.Dispose();
        account.Text="未登录";status.Text=message;summary.Text="等待同步";
        quotaOwner=0;quotaUntil=null;
        loginHint.Visibility=Visibility.Collapsed;
        IdentityChanged?.Invoke(null);
        acceptedThisSession.Clear();standaloneAccepted.Clear();standaloneOnly=false;restoredLogin=false;lastAccepted=null;
        follow.Content="受理后自动回查、入集并按集号排序";
        ClearJournal();journalStatus.Text="登录后显示当前账号的本机投稿回执与平台回查结果。";
        ReleaseViews();
        reviewGrid.ItemsSource=null;reviewNote.Text="未登录";
        repairPlan.Reset();categoryHint.Text="默认动画，登录后加载可选分区。";
        rights.SelectedIndex=0;origin.Clear();tid.ItemsSource=null;overrides.Clear();result.Text="未提交";bar.Value=0;Controls();
    }
    CreatorFlowIssue step=new("投稿工作台");
    void RecordIssue(Exception error,bool deferred=false){
        lastWorkflowIssue=new(DateTimeOffset.UtcNow,step.Stage,step.Subject,step.Episode,
            step.Code(error),step.Explain(error),deferred);
        try{
            using var db=new Store(RuntimePaths.Database);
            db.RecordCreatorIssue(step,error,deferred);
        }catch(Exception){
            // A busy or unavailable database must not obscure the original failure.
        }
    }
    async Task Run(Func<CancellationToken,Task> job){
        if(closed||running!=null)return;
        if(!accountLease.Wait(0)){status.Text="另一投稿工作台正在同步或投稿。";return;}
        ClearReconnect(false);
        using var cts=new CancellationTokenSource();
        running=cts;timer.Stop();Controls();bar.Value=0;bar.IsIndeterminate=true;
        step=new("投稿工作台");
        bool ok=false,expired=false;
        try{await job(cts.Token);ok=true;}
        catch(UploadQuotaWaitException hold)when(!closed&&client?.Account?.Uid==hold.Uid&&!cts.IsCancellationRequested){
            MarkQuota(hold.Uid,hold.Until);
            status.Text=result.Text=QuotaLabel(hold.Until);
            if(slot is not null)Disarm("held",status.Text);
            ok=true;
        }
        catch(Exception ex){
            if(ScheduleReconnect(job,ex,cts.Token))return;
            if(!cts.IsCancellationRequested)RecordIssue(ex);
            if(slot!=null)Disarm("held","工作台操作中断，已停止自动投稿。");
            if(NativeCreator.RequiresPause(ex)){
                queue.BeginRecheck();
                try{profile.Pause();}catch{rememberNote.Text="未保存暂停标记，请勿频繁重试。";}
            }
            if(NativeCreator.NeedsLogin(ex)&&!closed){
                expired=true;Logout("登录已失效或账号不符，已暂停同步和投稿。请按需扫码。");return;
            }
            status.Text=ex switch{
                GpuRenderException gpu=>gpu.Message,
                EpisodeSynopsisException synopsis=>synopsis.Message,
                InvalidDataException bad=>bad.Message,
                OperationCanceledException when autoState=="cancelled"=>automaticHint.Text,
                OperationCanceledException=>"已取消或超时。若已提交，先核实回执，不自动重投。",
                _=>$"{step.Where} · {step.Explain(ex)}（{step.Code(ex)}）。请查看运行记录。"
            };
            if(autoState=="held"){
                if(flowOwner?.PreparationFailure is {} reason)status.Text=reason;
                automaticHint.Text="自动任务已暂停 · "+status.Text;
            }
            if(!closed&&client?.Account!=null&&client.Directory==null){
                try{ShowData();}catch{summary.Text="本次目录不完整，不允许排片。";}
            }
        }finally{
            if(reconnectAt==null)reconnectFailures=0;
            accountLease.Release();running=null;bar.IsIndeterminate=false;
            qr.Source=null;qr.Visibility=loginHint.Visibility=Visibility.Collapsed;
            if(closed){client?.Dispose();client=null;profile.Dispose();}
            else{
                if(client?.Account==null){
                    client?.Dispose();client=null;
                    profile.Dispose();
                    if(!ok&&!expired){
                        loginHint.Text=status.Text;loginHint.Visibility=Visibility.Visible;
                        sign.Content=CreatorProfile.Exists?"重试登录核验":"扫码登录";
                    }
                }
                else{
                    try{UpdateJournal();}
                    catch(Exception ex){
                        ok=false;
                        ClearReconnect();
                        step=new("读取本机投稿回执");
                        RecordIssue(ex);
                        const string message="未能读取本机回执，自动操作已停止。请先同步目录并核对平台稿件，避免重复提交。";
                        Disarm("held",message);
                        queue.BeginRecheck();
                        ClearJournal();
                        journalStatus.Text=status.Text=message;
                    }
                    if(ok){
                        if(NextReadAt is {} due&&slot!=null)ScheduleDirectoryRetry(due);
                        timer.Start();
                    }
                }
                Controls();
                // The shell can request the continuous flow before this read-only
                // restore/sync finishes. Continue that request after the workspace
                // is idle instead of requiring a second click in the posting page.
                ScheduleRequestedWorkflow();
            }
        }
    }
    void UpdateJournal(){
        if(client?.Account is not {} user)return;
        using var db=new Store(RuntimePaths.Database);
        var records=db.NativePosts(user.Uid);
        receiptCount=records.Length;
        var views=records.Select(r=>NativeReceiptView.From(r,client.Directory)).ToArray();
        if(lastAccepted is {} prior&&views.FirstOrDefault(v=>v.Aid==prior.Aid&&v.Bvid==prior.Bvid) is {} view){
            lastAccepted=view;
            if(result.Text.StartsWith("平台已受理 ·",StringComparison.Ordinal))
                result.Text=$"平台已受理 · {view.Online}\n{view.Title}\nav{view.Aid} / {view.Bvid}";
            if(queue.Current==null&&view.Online!="等待回查")queue.ShowReceipt(view);
        }
        timer.Interval=TimeSpan.FromMinutes(records.Zip(views).Any(x=>CanFollow(x.First.Aid,x.First.Collection)&&
            x.Second.Online is not ("退回" or "锁定" or "仅自见" or "身份待核")&&
            x.First.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")?5:30);
        // Trial rows are for display only, outside the follow, retry and scheduling inputs.
        var rows=views.Concat(SeasonTrialReceipts.Read(user.Uid,client.Directory)).ToArray();
        BindJournal(user.Uid,rows,views.Length);
        UpdateMembershipAudit();
    }
    public static BitmapImage RenderQr(string link){
        using var code=QRCodeGenerator.GenerateQrCode(link,QRCodeGenerator.ECCLevel.M);
        using var png=new PngByteQRCode(code);
        using var buffer=new MemoryStream(png.GetGraphic(8));
        var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=buffer;image.EndInit();image.Freeze();return image;
    }
    async Task Login(CancellationToken ct){
        AcquireProfile();
        if(CreatorProfile.Exists){await Restore(ct);return;}
        status.Text="请求登录二维码…";tabs.SelectedIndex=0;
        sign.Content="扫码登录";
        loginHint.Visibility=Visibility.Visible;loginHint.Text=status.Text;
        var active=client=new NativeCreator();
        var watch=new Progress<NativeScan>(x=>{
            if(closed||client!=active||active.Account!=null||ct.IsCancellationRequested)return;
            status.Text=x.Message;
            loginHint.Text=x.Message;
            qr.Visibility=x.Code==null?Visibility.Collapsed:Visibility.Visible;
            if(x.Code==null){qr.Source=null;return;}
            try{
                qr.Source=RenderQr(x.Code);
                qr.BringIntoView();
            }catch{running?.Cancel();qr.Source=null;}
        });
        var user=await active.Login(watch,ct);
        ct.ThrowIfCancellationRequested();
        account.Text=user.Name;qr.Visibility=loginHint.Visibility=Visibility.Collapsed;qr.Source=null;
        IdentityChanged?.Invoke(user);
        if(remember.IsChecked==true)SaveCurrent();
        await Refresh(ct);
    }
    void ShowData(){
        var data=client!.Directory;var details=client.Details;
        if(data==null||!repairPlan.Matches(client.Account?.Uid??0,data))repairPlan.Reset();
        ReleaseViews();
        displayUid=client.Account?.Uid??0;displayDirectory=data;displayDetails=details;
        ShowDirectoryLinks(data);
        PopulateSelectedView();
        summary.Text=data==null?$"目录未完整同步 · 已读取 {details.Length} 条稿件，仅供查看":
            $"目录快照 {data.Captured.ToLocalTime():HH:mm} · 已核对 {data.Pages} 页 · 合集 {data.Seasons.Length} 个 · 稿件 {data.Videos.Length} 条"+
            $" · 锁定 {data.Videos.Count(x=>x.State==-4)} · 退回 {data.Videos.Count(x=>x.State==-2)}"+
            $" · 公开限流 {data.Videos.Count(v=>NativeReview.TrafficAffected(v.State,v.Reason))}";
        if(data!=null&&client.MemberChecks is {} checks&&checks.Read+checks.Reused==data.Seasons.Length)
            summary.Text+=$"\n合集成员 · 实查 {checks.Read} 个 · 复用 {checks.Reused} 个";
        summary.ToolTip=data==null?null:summary.Text+"\n"+client.DirectoryTiming;
    }
    internal Task<NativeRepairItem[]> RepairPlanAsync(long uid,CreatorDirectory data,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(closed||uid<=0||client?.Account?.Uid!=uid||!ReferenceEquals(client.Directory,data))
            throw new InvalidOperationException("账号或目录已变化，请重新同步。");
        return repairPlan.LoadAsync(uid,data,ct);
    }
    Task Refresh(CancellationToken ct)=>RefreshDirectory(ct,true);
    CreatorDirectory? recentlyChecked;
    DateTimeOffset checkedAt;
    // Always re-read both possible heads. Priority can select an unrendered local
    // episode ahead of an already finished candidate in the same turn.
    internal static HashSet<long> StartTargets(NativeAutoSlot permit,CreatorQueueItem? ready,LocalQueueEntry? local){
        var targets=new HashSet<long>();
        if(!permit.Continuous||!permit.ValidAt(DateTimeOffset.UtcNow))return targets;
        if(ready is {Fresh:not null}&&permit.Includes(ready)&&long.TryParse(ready.Collection,out long id)&&id>0)
            targets.Add(id);
        if(permit.IncludesLocal&&local is {Collection:>0}&&permit.OriginReady(local.Subject,DateTimeOffset.UtcNow)&&
            permit.Approved.Contains((local.Raw.Show,local.Subject,local.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture))))
            targets.Add(local.Collection);
        return targets;
    }
    Task RefreshDirectory(CancellationToken ct,bool allowActions,bool starting=false)=>
        RefreshAccount(ct,allowActions,starting,false);
    async Task RefreshAccount(CancellationToken ct,bool allowActions,bool starting,bool afterRender,bool readOnlyLogin=false){
        step=new("同步账号稿件和合集");
        var active=client!;var user=active.Account!;
        var previous=recentlyChecked;
        recentlyChecked=null;
        var elapsed=DateTimeOffset.UtcNow-checkedAt;
        long target=0;
        HashSet<long>? receipts=null;
        if(starting&&slot is {Continuous:true} permit&&approvedRestores.Count==0&&acceptedThisSession.Count==0&&
            previous!=null&&ReferenceEquals(previous,active.Directory)&&elapsed>=TimeSpan.Zero&&elapsed<=TimeSpan.FromMinutes(2)){
            var targets=StartTargets(permit,queue.Current,queue.NextLocal);
            if(targets.Count>0&&targets.All(id=>previous.Seasons.Any(s=>s.Id==id&&s.Complete&&s.State==0))){
                using var db=new Store(RuntimePaths.Database);
                var records=db.NativePosts(user.Uid);
                if(!records.Any(p=>p.Stage=="未提交，待复核")){
                    target=targets.First();
                    receipts=records.Select(x=>x.Collection).ToHashSet();
                    receipts.UnionWith(targets);
                }
            }
        }
        // Keep this owner's last verified index while a read-only refresh is
        // in flight. Logout, close and a successful replacement invalidate it.
        ReleaseViews();
        queue.BeginRecheck();repairPlan.Reset();tid.ItemsSource=null;
        summary.Text="正在核对本轮稿件与合集，完成后更新统计。";
        status.Text="读取账号目录与小节…";
        bool reading=true;
        var updates=new Progress<string>(s=>{
            if(reading&&!closed&&running?.Token==ct&&active.Directory==null)status.Text=s;
        });
        CreatorDirectory data;
        try{
            data=await Task.Run(()=>receipts==null?active.Sync(updates,ct):
                active.SyncForStart(previous!,user.Uid,target,receipts,updates,ct),ct);
            ct.ThrowIfCancellationRequested();
            step=new("读取投稿分区");
            status.Text="正在核对本账号可用分区…";
            await active.LoadCategories(ct,slot is {Continuous:true}||allowActions||readOnlyLogin);
            ct.ThrowIfCancellationRequested();
            if(active!=client||active.Account!=user||!ReferenceEquals(active.Directory,data))
                throw new InvalidDataException("账号或目录已变化，停止本次核对。");
            retryDirectoryAt=null;directoryFailures=deferredTransferEpisode=0;
            ResetFocusedReviews();
            // A completed refresh consumes its due time even if the GPU is
            // still busy. Do not spin the full read every 500 ms in that case.
            if(allowActions&&nextAfterReceipt<=DateTimeOffset.UtcNow)nextAfterReceipt=null;
        }
        catch(Exception ex)when((allowActions||afterRender)&&slot is {Continuous:true}&&!ct.IsCancellationRequested&&
            active==client&&active.Account==user&&!NativeCreator.RequiresPause(ex)&&!NativeCreator.NeedsLogin(ex)&&
            (CreatorReadRecovery.Temporary(ex)||NativeCreator.LocalProxyRefused(ex))){
            autoState="waiting";
            summary.Text="目录同步未完成，已保留原有回执，暂不投稿。";
            library.SetDirectory(null);
            map.SetData([],null,[],[]);
            retryDirectoryAt=DateTimeOffset.UtcNow+CreatorReadRecovery.Delay(++directoryFailures);
            var due=nextAfterReceipt is {} receipt&&receipt>retryDirectoryAt?receipt:retryDirectoryAt.Value;
            RecordIssue(ex,true);
            string reason=CreatorDirectory.Refreshable(ex)&&ex.InnerException is InvalidDataException
                ?"同步期间稿件状态变化":step.Explain(ex.InnerException??ex);
            status.Text=automaticHint.Text=$"{step.Stage} · {reason}，保留队列。{due.ToLocalTime():HH:mm:ss} 后重新核对目录，未重复提交。";
            if(afterRender)throw new ReadDeferredException();
            return;
        }
        finally{reading=false;}
        ct.ThrowIfCancellationRequested();
        step=new("核对审核回执与分区");
        int recovered;
        using(var reviewStore=new Store(RuntimePaths.Database)){
            MarkQuota(user.Uid,reviewStore.UploadQuotaUntil(user.Uid,DateTimeOffset.UtcNow));
            recovered=reviewStore.RecoverUnsubmitted(active,user.Uid,data,slot);
            reviewStore.ObserveReviews(user.Uid,data);
            slot?.DropStoppedShows(reviewStore,user.Uid,DateTimeOffset.UtcNow);
            reviewStore.IndexPublished(this,user.Uid,data);
            UpdateReviews(reviewStore,user.Uid);
        }
        ct.ThrowIfCancellationRequested();
        assigning=true;
        try{
            tid.ItemsSource=active.Categories;
            tid.SelectedItem=NativeCreator.Preferred(active.Categories,[]);
            categoryHint.Text=active.CategoryStatus;
        }finally{assigning=false;}
        ShowData();UpdateJournal();
        if(recovered>0)result.Text=$"已完整核对账号，{recovered} 条中断任务尚未提交，已解除占位并重新检查排片条件。";
        step=new("核对历史稿件和本地原片");
        status.Text="正在核对历史公开记录与本地原片…";
        var localRepairs=await RepairPlanAsync(user.Uid,data,ct);
        ct.ThrowIfCancellationRequested();
        using(var index=new Store(RuntimePaths.Database))
            index.IndexRepairPlan(this,user.Uid,data,localRepairs);
        try{
            string root=RuntimePaths.TestDirectory is {} lab?Path.Combine(lab,"CreatorReports"):
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorReports");
            await NativeArchiveHistory.SaveChangedAsync(root,user.Uid,data,ct);
        }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){summary.Text+=" · 历史未写入";}
        ct.ThrowIfCancellationRequested();
        step=new("回读投稿回执与合集顺序");
        if(allowActions&&follow.IsChecked==true&&await FollowReceipts(active,user,data,ct))return;
        step=new("核对目录与排片");
        status.Text="正在按当前名单与线上目录自动排片…";
        await queue.UseDirectory(data,user.Uid);
        await inspection;
        ct.ThrowIfCancellationRequested();
        if(allowActions&&slot!=null){await TryAutoSubmit(ct);return;}
        if(slot==null&&ReferenceEquals(active.Directory,data)&&!queue.RankingFailed){
            recentlyChecked=data;
            checkedAt=DateTimeOffset.UtcNow;
        }
        status.Text="已同步 · "+DateTime.Now.ToString("HH:mm:ss")+" · 关闭工作台将停止自动回查。";
    }
    async Task Inspect(CreatorQueueItem? item){
        long request=++version;
        origin.Clear();media.Reset();covers.Reset();
        rights.SelectedIndex=0;
        if(item==null){pick.Text="等待可投稿的成片";Controls();return;}
        pick.Text=item.Title+"\n"+CreatorTitles.DefaultTags(item.Show);
        if(client?.Directory is {} directory&&long.TryParse(item.Collection,out var id)){
            var ids=directory.Seasons.SingleOrDefault(s=>s.Id==id)?.Members.ToHashSet()??[];
            assigning=true;
            try{
                tid.SelectedItem=slot?.SelectedCategory is {} chosen?client.Categories.SingleOrDefault(c=>c==chosen):
                    client.Categories.FirstOrDefault(c=>c.Tid==overrides.GetValueOrDefault(item.Collection))??
                    NativeCreator.Preferred(client.Categories,client.Details.Where(x=>ids.Contains(x.Aid)));
                categoryHint.Text=tid.SelectedItem==null&&client.Categories.Length>0?"未确定唯一动画子区，请选择具体分区。":client.CategoryStatus;
            }finally{assigning=false;}
        }
        await media.PrepareQueueItem(item);
        if(closed||request!=version)return;
        if(media.Verified(item)==null)pick.Text+="\n本地成片未通过核验。";
        else if(media.Verified(item) is {} proof)covers.LoadVideo(item.File,proof,item.Fresh?.Local?.Raw.Path);
        Controls();
    }
    async Task<NativePost> Upload(CancellationToken ct){
        recentlyChecked=null;
        lastAccepted=null;
        bool standalone=slot is not {Continuous:true};
        var active=client!;
        if(active.Account is not {} user||queue.Current is not {} row||media.Verified(row) is not {} digest||
            CreatorProfile.Paused||tid.SelectedItem is not NativeCategory category||!active.Categories.Contains(category)||rights.SelectedIndex is not (0 or 1))
            throw new InvalidDataException("排片、账号、分区或授权已变化。");
        step=new("核对投稿分区与视频封面",row.Fresh?.Subject??0,row.Episode);
        using(var check=new Store(RuntimePaths.Database)){
            if(check.UploadQuotaUntil(user.Uid,DateTimeOffset.UtcNow) is {} due)
                throw new UploadQuotaWaitException(user.Uid,due);
        }
        var uploadItem=row;
        if(slot is {Continuous:true} permit&&row.Fresh!=null){
            EpisodeSplit? split;
            using(var plan=new Store(RuntimePaths.Database))split=plan.SeriesSplitFor(user.Uid,row);
            if(split!=null){
                step=new("核对分 P 原片并 GPU 出片",row.Fresh.Subject,row.Episode);
                IProgress<string> splitProgress=new Progress<string>(message=>{
                    if(!closed&&running?.Token==ct){status.Text=message;flowHint.Text=message;}
                });
                void Guard(){
                    ct.ThrowIfCancellationRequested();
                    using var current=new Store(RuntimePaths.Database);
                    if(!permit.SameScope(current,user.Uid,DateTimeOffset.UtcNow)||
                       current.SeriesSplitFor(user.Uid,row)!=split)
                        throw new InvalidOperationException("分 P 期间投稿授权、Bangumi 范围或保存方案已变化。");
                }
                var parts=await NativePartRender.RenderFreshAsync(RuntimePaths.Database,user.Uid,row,split,
                    splitProgress,ct,Guard);
                using var bind=new Store(RuntimePaths.Database);
                uploadItem=permit.BindSeriesParts(bind,user.Uid,row,split,parts);
                digest=NativePartUpload.ReceiptDigest(uploadItem)??throw new InvalidDataException("分 P 首集指纹缺失。");
            }
        }
        var submission=slot is {Continuous:true} grant?uploadItem with{ContinuousReview=(grant,grant.AcceptedThisRun)}:uploadItem;
        var command=active.PrepareSubmission(submission,category,digest,rights.SelectedIndex==0,origin.Text.Trim());
        var jpeg=await covers.SelectedAsync(uploadItem.File,digest,ct);
        if(slot is {Continuous:true}&&jpeg==null)throw new InvalidDataException("自动抽帧未取得视频封面，未上传。");
        var transfer=System.Diagnostics.Stopwatch.StartNew();
        bool signalled=false;
        var report=new Progress<NativeProgress>(x=>{
            if(closed||running?.Token!=ct)return;
            status.Text=x.Step;
            if(x.Total>0){
                if(!signalled&&x.Bytes>0&&slot is {Continuous:true} permit&&autoState=="transferring"){
                    signalled=true;
                    BeginParallelReview(permit,user,row);
                }
                bar.IsIndeterminate=false;bar.Value=(double)x.Bytes/x.Total;
                var speed=x.Bytes/Math.Max(.01,transfer.Elapsed.TotalSeconds);
                if(speed>0){
                    var remaining=TimeSpan.FromSeconds(Math.Clamp((x.Total-x.Bytes)/speed,0,86400));
                    status.Text+=$" · {bar.Value:P0} · {speed/1048576:F1} MiB/s · 预计剩余 {remaining:hh\\:mm\\:ss}";
                }
            }
        });
        result.Text="正在重新核对指纹、账号和名单…";
        step=new("传输与平台提交，先查回执",row.Fresh?.Subject??0,row.Episode);
        try{
            Task<NativePost> StartTransfer(CancellationToken token)=>
                Task.Run(()=>command.SubmitAsync(RuntimePaths.Database,report,token,jpeg),token);
            var post=submission.ContinuousReview is {} run
                ?await TransferWithReviews(active,user,run.Grant,row,StartTransfer,ct)
                :await StartTransfer(ct);
            acceptedThisSession.Add(post.Aid);
            if(standalone)standaloneAccepted.Add(post.Aid);
            lastAccepted=NativeReceiptView.From(post,active.Directory);
            result.Text=$"平台已受理 · av{post.Aid} / {post.Bvid} · 等待审核与公开回查。";
            status.Text="已记录回执，不重复投稿。";
            return post;
        }catch(PreSubmitInterruption ex){result.Text=ex.Message+" 请同步全部，核对目录后再排片。";throw;}
        catch(EpisodeSynopsisException ex){result.Text=ex.Message;throw;}
        catch{result.Text="没有确认受理。请查看回执与账号稿件，不自动重投。";throw;}
        finally{
            queue.BeginRecheck();
            if(lastAccepted!=null)queue.ShowReceipt(lastAccepted);
        }
    }
}
