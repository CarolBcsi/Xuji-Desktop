using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel : UserControl {
    internal static Window StandaloneWindow(){
        var dialog=new Window{
            Title="序集 · 自动排片",Width=615,Height=610,MinWidth=410,MinHeight=330,
            Content=new ScrollViewer{
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Content=new AutoQueuePanel{Margin=new Thickness(16)}
            }
        };
        CreatorVisual.WindowStyle(dialog);
        return dialog;
    }
    public event Action<CreatorQueueItem?>? Picked;
    public CreatorQueueItem? Current { get; private set; }
    CreatorQueueItem? claimedItem;
    // A highlighted candidate remains editable while e.g. a quota hold is
    // active. Pin it only while this submission owns it, including edit I/O
    // before there is a transfer row in native_posts.
    internal void SetClaimedItem(CreatorQueueItem item){
        if(claimedItem!=null||!ReferenceEquals(Current,item))
            throw new InvalidDataException("待投项目已变化，未领取。");
        claimedItem=item;
        try{UpdateQueueEditControls();PublishWorkflowSnapshot();}
        catch{claimedItem=null;throw;}
    }
    internal void ReleaseClaimedItem(CreatorQueueItem item){
        if(!ReferenceEquals(claimedItem,item))return;
        claimedItem=null;
        UpdateQueueEditControls();
        PublishWorkflowSnapshot();
    }
    NativeAutoSlot? scope;
    internal NativeAutoSlot? Scope {
        get=>scope;
        set{
            if(!ReferenceEquals(scope,value))ClearPriorityWaits();
            scope=value;
            if(value==null){PublishWorkflowSnapshot();return;}
            bool manual=manualSelection;
            ClearChoices();
            if(!manual){PublishWorkflowSnapshot();return;}
            ranking?.Cancel();
            Current=null;CurrentKind="";
            title.Text=meta.Text=basis.Text="";
            summary.Text="已退出手选，正在按当前名单重新排片。";
            Picked?.Invoke(null);
            PublishWorkflowSnapshot();
        }
    }
    readonly ComboBox chooseEpisode=new(){Name="ChooseUploadEpisode",DisplayMemberPath=nameof(CreatorQueueItem.Title),
        IsTextSearchEnabled=true,Padding=new(6),Margin=new(0,3,0,6),ToolTip="选择后会重查本机回执、合集和成片。重新排片或启动自动任务时恢复自动顺序。"};
    readonly StackPanel choices=new(){Visibility=Visibility.Collapsed};
    bool bindingChoices,manualSelection;
    internal CreatorQueueItem[] BatchChoices {get;private set;}=[];
    void ClearChoices(){
        BatchChoices=[];
        manualSelection=false;
        choices.Visibility=Visibility.Collapsed;
        chooseEpisode.ItemsSource=null;
    }
    void ShowChoices(CreatorPick pick,bool manual){
        BatchChoices=Scope==null&&directory!=null?pick.Choices.Where(x=>x.Fresh!=null).ToArray():[];
        if(Scope!=null||directory==null||pick.Choices.Length==0||pick.Choices.Length==1&&!manual)return;
        bindingChoices=true;
        try{
            chooseEpisode.ItemsSource=pick.Choices.OrderBy(x=>x.Show).ThenBy(x=>x.Episode).ToArray();
            chooseEpisode.SelectedItem=pick.Next;
            choices.Visibility=Visibility.Visible;
        }finally{bindingChoices=false;}
    }
    internal NativeQueuePlan? NativePlan {get;private set;}
    internal Func<long,IReadOnlySet<long>>? DeferredEdits;
    internal Func<NativeReview?>? TransmittingEdit;
    internal static CreatorPick AvailableLane(CreatorPick pick,NativeReview? editing){
        if(editing==null||pick.Next?.Revision==null)return pick;
        var next=pick.Choices.FirstOrDefault(x=>x.Enabled&&x.Revision==null&&x.HistoricalCandidate==null&&
            x.PartOrigins==null&&x.BatchGate==null&&x.ContinuousReview==null&&x.Collection!=editing.Collection.ToString());
        if(next==null)return pick;
        return pick with{Next=next,Kind=pick.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
            Basis="修订正在传输，先处理其他合集的普通稿。"};
    }
    NativeReview[] plannedEdits=[];
    internal LocalQueueEntry? NextLocal=>NativePlan?.Next(Priority,Ascending,Scope);
    internal readonly Button PrepareLocal=new(){Name="PrepareLocal",Visibility=Visibility.Collapsed,
        Content="仅出片，不投稿",Padding=new Thickness(10,5,10,5),HorizontalAlignment=HorizontalAlignment.Left};
    readonly TextBlock upcoming=Note("LocalNext"),list=Note("LocalQueueList");
    readonly Expander files=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,4)};
    readonly DataGrid uploadRows=new(){Name="AutomaticUploadOrder",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=false,
        SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,Height=185,Margin=new(0,5,0,3),
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly DataGrid parkedRows=new(){Name="RemovedUploadOrder",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=false,
        SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,Height=115,Margin=new(0,5,0,3),
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly DataGrid planRows=new(){Name="FullUploadPlan",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,Height=230,Margin=new(0,5,0,3),
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly Button moveUp=new(){Content="上移",Padding=new(9,4,9,4),Margin=new(0,0,5,0)},
        moveDown=new(){Content="下移",Padding=new(9,4,9,4),Margin=new(0,0,5,0)},
        removeFromQueue=new(){Content="移出上传顺序",Padding=new(9,4,9,4)},
        restoreToQueue=new(){Content="恢复到上传顺序",Padding=new(9,4,9,4)};
    readonly TextBlock queueEditHint=Note("UploadQueueEditHint");
    readonly StackPanel manualQueuePanel=new(){Visibility=Visibility.Collapsed};
    const string SingleSplitStage="单集分 P";
    // A released episode pins a raw source. Parts are first bound by the
    // submission path after the foreground claim, never by the display grid.
    static bool CutsAtSubmission(CreatorQueueItem item)=>item.Fresh?.Local?.HeldSplit!=null&&item.Parts is not {Length:>1};
    static (string State,string Stage,string Reason) ReadyDetail(CreatorQueueItem item)=>
        CutsAtSubmission(item)&&item.Fresh?.Local?.HeldSplit is {} single?
            ("可上传",SingleSplitStage,"领取后切分，合为一稿 · "+EpisodeSplitEditor.Describe(single.Recipe).Trim()):
            ("可上传","就绪","已进入最终上传顺序，可上移、下移或移出");
    sealed record QueueRow(CreatorQueueItem Item,string Show,int Episode,string BangumiCollection,string File,int Position=0){
        internal string? SeriesAction{get;init;}
        public string Action=>SeriesAction??(CutsAtSubmission(Item)?SingleSplitStage:Item.Historical!=null?"编辑补档":Item.HistoricalRepost!=null?"另投补档":
            Item.Revision!=null?"修订":Item.Replacement?"补档":Item.Parts is {Length:>1}?"分 P 投稿":
            Item.Fresh?.Local?.Kind=="缺口"?"补缺集":"常规投稿");
    }
    sealed record PlanRow(CreatorQueueItem Item,int Index,string Show,int Episode,string Collection,string Title,
        string State,string Stage,int? Sequence,int? RemovedSequence,string Reason,string PriorityReason,
        string Source,string File,string Render,string Upload,bool Enabled,bool HasReceipt,bool Review,bool Active){
        public bool ScheduleOnly {get;init;}
        public bool ReceiptOnly {get;init;}
        internal bool Projected {get;init;}
        public string DisplayEpisode=>Episode>0?Episode.ToString():"待定";
        public string DisplayState=>Stage switch{
            PriorityWaitStage=>Stage,
            SingleSplitStage or "目录未见" or "身份待核" or "目录待同步" or "仅自见" or "状态待核" or "转码中" or "处理中" or
            "已删除·保留保护" or "已删除·待复核" or "原稿受保护" or "原稿待复核" or "权利限制"=>Stage,
            "未提交，待复核"=>"提交前中断",
            "已公开入集并核序"=>"已核序","已受理"=>"待审核","入集待核"=>"核对入集",
            "等待排序"=>"待排序","排序待核"=>"核对排序","提交待核"=>"核对回执",
            "本集暂缓" or "本集停投" or "稿件锁定" or "公开限流" or "审核中" or "传输中"=>Stage,
            "核对编辑条件" or "编辑传输中" or "编辑待提交" or "编辑提交中" or "编辑已受理" or
            "等待复查" or "等待播出" or "单集停投" or "整部停投" or "本次范围外" or
            "来源暂停" or "来源待刷新" or "待补查来源" or "仅查集" or "原片已在库" or "下载待复查" or
            "已公开入集" or "补档待下载" or "同集多稿" or "集号待核" or "合集待核" or "集数待核"=>Stage,
            "已公开待入集"=>"公开待入集","编辑回执待核"=>"待核回执",
            _=>LocalState(State)
        };
        public string DisplayDetail=>Stage is "已公开入集并核序" or "已受理"||Stage==CreatorQueueWorkflowStates.NotObserved||LocalState(Stage)==DisplayState?
            DisplayState:DisplayState+"  ·  "+LocalState(Stage);
    }
    PlanRow[] visiblePlanRows=[];
    QueueRow[] visibleQueueRows=[],visibleParkedRows=[];
    WorkNames workNames=WorkNames.Empty;
    CreatorQueueIndex? workflowIndex;
    CreatorPick? workflowPick;
    NativePost[] workflowPosts=[];
    NativePost[]? indexedPosts;
    readonly Dictionary<(string Collection,int Episode),NativePost> receiptsBySlot=[];
    readonly HashSet<string> receivedTitles=new(StringComparer.Ordinal);
    void IndexReceipts(){
        if(ReferenceEquals(indexedPosts,workflowPosts))return;
        receiptsBySlot.Clear();receivedTitles.Clear();
        foreach(var post in workflowPosts){
            if(post.Uid!=uid)continue;
            receivedTitles.Add(post.Title);
            receiptsBySlot.TryAdd((post.Collection.ToString(),post.Episode),post);
        }
        indexedPosts=workflowPosts;
    }
    // The local post stage is only a submission receipt. Keep the latest
    // directory observation beside it so returned, locked and traffic-affected
    // posts cannot be projected as ordinary "accepted" work.
    Dictionary<long,(int State,string Reason)> workflowOnlineStates=[];
    Dictionary<long,string> workflowReviewActions=[];
    Dictionary<long,MissingReceiptDiagnostic> workflowMissing=[];
    Dictionary<NativePost,(string State,string Stage,string Reason)> workflowDirectoryIssues=[];
    Dictionary<NativePost,DateTimeOffset> workflowRefusals=[];
    Dictionary<long,NativeReview> eligiblePredecessors=[];
    // An expired inspection may keep a parked item discoverable. It may
    // never supply an executable sequence until a fresh account inspection.
    readonly Dictionary<CreatorQueueItem,bool> eligibleHistory=[];
    Dictionary<NativePost,string> workflowRights=[];
    Dictionary<(long Collection,int Episode),string> revisionReasons=[];
    CreatorQueueWorkflowItem? localActivity;
    CreatorQueueWorkflowSnapshot? recheckSnapshot;
    internal CreatorQueueWorkflowItem? LocalActivitySnapshot=>localActivity;
    CreatorQueueWorkflowSnapshot workflowSnapshot=CreatorQueueWorkflowSnapshot.Empty;
    public CreatorQueueWorkflowSnapshot WorkflowSnapshot=>GetWorkflowSnapshot(0,CreatorQueueWorkflowSnapshot.MaxPageSize,0,CreatorQueueWorkflowSnapshot.MaxPageSize);
    internal CreatorQueueWorkflowSnapshot GetWorkflowSnapshot(int itemOffset,int itemLimit,int groupOffset,int groupLimit){
        var snapshot=Volatile.Read(ref workflowSnapshot);
        // The last publication can age out while Studio is idle. This is a
        // display-only copy. It does not cancel transfers or edit the plan.
        if(snapshot.Available&&snapshot.AccountSynchronized&&snapshot.DirectoryCapturedAt is {} captured&&
           !NativeRepairPlan.CurrentTimestamp(captured,DateTimeOffset.UtcNow))
            snapshot=expiredPlans.GetValue(snapshot,static plan=>AwaitDirectory(plan));
        int itemStart=Math.Clamp(itemOffset,0,snapshot.Items.Length);
        int groupStart=Math.Clamp(groupOffset,0,snapshot.Groups.Length);
        int takeItems=Math.Clamp(itemLimit,1,CreatorQueueWorkflowSnapshot.MaxPageSize);
        int takeGroups=Math.Clamp(groupLimit,1,CreatorQueueWorkflowSnapshot.MaxPageSize);
        var items=snapshot.Items.Skip(itemStart).Take(takeItems).Select(CapWorkflowItem).ToArray();
        var groups=snapshot.Groups.Skip(groupStart).Take(takeGroups).Select(CapWorkflowGroup).ToArray();
        return snapshot with{
            State=ClipField(snapshot.State,32),PriorityLabel=ClipField(snapshot.PriorityLabel,64),
            CurrentKind=ClipField(snapshot.CurrentKind,32),CurrentCollection=ClipField(snapshot.CurrentCollection,64),
            CurrentReason=ClipField(snapshot.CurrentReason,256),
            ItemOffset=itemStart,ItemPageSize=items.Length,ItemsHaveMore=itemStart+items.Length<snapshot.Items.Length,Items=items,
            GroupOffset=groupStart,GroupPageSize=groups.Length,GroupsHaveMore=groupStart+groups.Length<snapshot.Groups.Length,Groups=groups
        };
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CreatorQueueWorkflowSnapshot,
        CreatorQueueWorkflowSnapshot> expiredPlans=new();
    static CreatorQueueWorkflowSnapshot AwaitDirectory(CreatorQueueWorkflowSnapshot snapshot){
        const string reason="账号目录待同步，保留本机计划。同步后重新核对可投顺序。";
        var items=snapshot.Items.Select(row=>{
            bool stale=!row.Active&&(row.State is CreatorQueueWorkflowStates.Completed or CreatorQueueWorkflowStates.Ready||
                row.HasReceipt&&row.State is not (CreatorQueueWorkflowStates.Parked or CreatorQueueWorkflowStates.Unknown)&&
                row.Stage is not ("目录待同步" or "未提交，待复核" or "提交待核" or "传输中" or
                    "整部停投" or "单集停投" or "停投·涉色情" or "本集停投" or "本次范围外"));
            return row with{
                ExecutionSequence=null,ControlKey=null,Enabled=false,
                State=stale?CreatorQueueWorkflowStates.Blocked:row.State,
                Stage=stale?"目录待同步":row.Stage,
                UploadState=stale?"目录待同步":row.UploadState,
                BlockingReason=stale?$"上次记录为「{row.Stage}」。{reason}":row.BlockingReason
            };
        }).ToArray();
        var groups=BuildWorkflowGroups(items);
        bool active=items.Any(row=>row.Active&&row.Episode==snapshot.CurrentEpisode&&row.Collection==snapshot.CurrentCollection);
        return snapshot with{
            AccountSynchronized=false,ExecutableCount=0,State=reason,
            CurrentKind=active?snapshot.CurrentKind:"",CurrentEpisode=active?snapshot.CurrentEpisode:null,
            CurrentCollection=active?snapshot.CurrentCollection:null,CurrentReason=active?snapshot.CurrentReason:reason,
            LocalCandidate=snapshot.LocalCandidate is {Active:true}?snapshot.LocalCandidate:null,
            HeldCount=items.Count(i=>i.State==CreatorQueueWorkflowStates.Blocked),
            NeedsReviewCount=items.Count(NeedsWorkflowReview),WaitingRenderCount=groups.Sum(g=>g.WaitingRenderCount),
            WaitingDownloadCount=groups.Sum(g=>g.WaitingDownloadCount),MetadataWaitCount=groups.Sum(g=>g.MetadataWaitCount),
            Groups=groups,GroupCount=groups.Length,Items=items
        };
    }
    bool queueEditBusy,applyingPriority;
    string? planSummaryPrefix;
    ManualUploadQueueEntry[]? manualSnapshot;
    internal bool ConfigurationLocked {get;set;}
    internal void UpdateLiveControls(){
        RefreshMultipartExpiry(DateTimeOffset.UtcNow);
        bool editable=!ConfigurationLocked&&ranking==null;
        refresh.IsEnabled=priority.IsEnabled=episodeOrder.IsEnabled=coverMode.IsEnabled=
            chooseEpisode.IsEnabled=PrepareLocal.IsEnabled=editable;
        CollectionCoverOptions.IsEnabled=editable;
        savePreferences.IsEnabled=editable&&saved!=SelectedPreferences;
        UpdateQueueEditControls();
    }
    void ResetLocal(){
        recheckSnapshot=null;
        planSummaryPrefix=null;
        ClearChoices();
        NativePlan=null;plannedEdits=[];upcoming.Text=list.Text="";
        ClearPriorityWaits();
        seriesQueue=new();
        Current=null;CurrentKind="";RankingFailed=false;RankingReadIssue="";
        title.Text=meta.Text=basis.Text=excluded.Text="";
        PrepareLocal.Visibility=files.Visibility=Visibility.Collapsed;
        workNames=WorkNames.Empty;
        visiblePlanRows=[];visibleQueueRows=[];visibleParkedRows=[];
        manualSnapshot=null;
        workflowIndex=null;workflowPick=null;workflowPosts=[];IndexReceipts();
        workflowOnlineStates=[];workflowReviewActions=[];localActivity=null;
        workflowMissing=[];workflowRefusals=[];workflowRights=[];workflowDirectoryIssues=[];eligiblePredecessors=[];eligibleHistory.Clear();
        projectedPlan=[];findPlan.Clear();planScope.SelectedIndex=0;
        planRows.ItemsSource=uploadRows.ItemsSource=parkedRows.ItemsSource=null;
        planRows.Visibility=manualQueuePanel.Visibility=Visibility.Collapsed;
        PublishWorkflowSnapshot();
    }
    internal bool RankingFailed {get;private set;}
    internal string RankingReadIssue {get;private set;}="";
    internal string CurrentKind {get;private set;}="";
    internal bool Ascending=>episodeOrder.SelectedIndex==1;
    internal PriorityMode Priority=>priority.SelectedIndex switch{1=>PriorityMode.Gaps,2=>PriorityMode.Repairs,_=>PriorityMode.Normal};
    internal void ChoosePriority(PriorityMode mode){
        saved=saved with{Priority=mode};
        priority.SelectedIndex=mode switch{PriorityMode.Gaps=>1,PriorityMode.Repairs=>2,_=>0};
        ShowPreferenceState();
    }
    internal event Action<DispatchSettings>? PrioritySaved;
    internal readonly ContentControl CollectionCoverOptions=new(){HorizontalContentAlignment=HorizontalAlignment.Stretch};
    internal event Action<PostingCoverMode>? CoverChanged;
    internal PostingPreferences SelectedPreferences=>new(Priority,Ascending,(PostingCoverMode)coverMode.SelectedIndex);
    PostingPreferences saved=new();
    readonly ComboBox coverMode=new(){Name="VideoCoverPreference",Items={"视频封面 · 细节优先","视频封面 · 靠前","视频封面 · 中间","视频封面 · 靠后"},
        SelectedIndex=0,FontSize=13,Padding=new(5,4,5,4),VerticalContentAlignment=VerticalAlignment.Center,
        ToolTip="从当前抽帧候选中选封面。细节优先按同规格图片大小估计。单集可手选覆盖，合集仍用 Bangumi 封面。"};
    readonly Button savePreferences=new(){Name="SavePostingPreferences",Content="保存偏好",Padding=new(9,4,9,4),Margin=new(8,0,0,0),
        ToolTip="停止后保存本机排序和视频封面偏好。优先级也会同步到主窗调度，不保存投稿或删除授权。"};
    readonly TextBlock preferenceHint=Note("PostingPreferenceState");
    void ShowPreferenceState(){
        savePreferences.IsEnabled=saved!=SelectedPreferences;
        preferenceHint.Foreground=CreatorVisual.Muted;
        preferenceHint.Text=savePreferences.IsEnabled?"已用于当前排片。保存后下次自动带入，优先级与主窗同步。":"";
    }
    void LoadPreferences(){
        try{
            if(File.Exists(RuntimePaths.Database)){
                using var db=new Store(RuntimePaths.Database);
                saved=db.GetPostingPreferences();
            }
            episodeOrder.SelectedIndex=saved.Ascending?1:0;
            coverMode.SelectedIndex=(int)saved.Cover;
            ChoosePriority(saved.Priority);
        }catch{
            preferenceHint.Foreground=CreatorVisual.Danger;
            preferenceHint.Text="未能读取投稿偏好，请核对本机资料库。";
        }
    }
    void SavePreferences(){
        if(!IsEnabled||closed||ranking!=null||Scope!=null)return;
        var selected=SelectedPreferences;
        try{
            if(!File.Exists(RuntimePaths.Database))throw new FileNotFoundException();
            using var db=new Store(RuntimePaths.Database);
            var previous=saved;
            var dispatch=db.SetPostingPreferences(selected);
            saved=selected;
            ShowPreferenceState();
            preferenceHint.Foreground=CreatorVisual.Success;
            preferenceHint.Text="已保存到本机，下次启动自动带入。";
            if(previous.Priority!=saved.Priority)PrioritySaved?.Invoke(dispatch);
        }catch(Exception ex){
            preferenceHint.Foreground=CreatorVisual.Danger;
            preferenceHint.Text=ex is InvalidOperationException?ex.Message:"未能保存偏好，请检查本机资料库。";
        }
    }
    public StackPanel Actions { get; }=new();

    readonly ComboBox priority=new(){Name="QueuePriority",Items={"常规顺序","缺口优先","补档优先"},
        SelectedIndex=0,MinWidth=115,VerticalContentAlignment=VerticalAlignment.Center};
    readonly ComboBox episodeOrder=new(){Name="EpisodeOrder",Items={"同番最新集优先","同番按集号升序"},
        SelectedIndex=0,MinWidth=132,Margin=new Thickness(8,0,0,0),VerticalContentAlignment=VerticalAlignment.Center,
        ToolTip="控制同优先级的投稿次序。合集内始终按集号升序排列。"};
    readonly Button refresh=new(){Name="QueueRefresh",Content="重新排片",Padding=new Thickness(12,5,12,5),
        Margin=new Thickness(8,0,0,0)};
    readonly TextBlock summary=Note("QueueSummary"),title=Note("QueueTitle"),meta=Note("QueueMeta"),
        basis=Note("QueueBasis"),excluded=Note("QueueExcluded");
    readonly Expander breakdown=new(){Margin=new Thickness(0,8,0,8),Visibility=Visibility.Collapsed};
    bool started,closed,requiresDirectory;
    CreatorDirectory? directory;
    CancellationTokenSource? ranking;
    internal void InvalidateDirectory(){
        if(!requiresDirectory)return;
        directory=null;
        SetMultipartMode(0,default);
        ResetLocal();
        ranking?.Cancel();
        Current=null;
        Picked?.Invoke(null);
        summary.Foreground=CreatorVisual.Muted;
        summary.Text="同步账号目录后自动排片。";
        title.Text=meta.Text=basis.Text=excluded.Text="";
        breakdown.Visibility=Visibility.Collapsed;
    }
    internal void BeginSync(){
        uploadOrder=UploadPriorityOrder.Empty;
        uid=0;
        requiresDirectory=true;
        InvalidateDirectory();
    }
    // A completed or interrupted upload invalidates execution, but it must not
    // erase the user's complete plan while the same account awaits readback.
    internal void BeginRecheck(){
        var previous=recheckSnapshot??Volatile.Read(ref workflowSnapshot);
        var previousRows=visiblePlanRows;
        var previousParked=visibleParkedRows;
        requiresDirectory=true;
        InvalidateDirectory();
        RetainPlanForRecheck(previous,previousRows,previousParked);
    }
    // A completed submission only invalidates the rows that were just sent.
    // Keep the verified account directory and rebuild the remaining plan so
    // unrelated episodes can continue while the new receipt is checked.
    internal Task BeginTargetedRecheck(){
        if(closed||uid<=0||directory==null)return Task.CompletedTask;
        requiresDirectory=false;
        recheckSnapshot=null;
        summary.Foreground=CreatorVisual.Muted;
        summary.Text="正在定点核对新稿件回执，其余排片继续…";
        return Reload();
    }
    void RetainPlanForRecheck(CreatorQueueWorkflowSnapshot previous,PlanRow[] previousRows,QueueRow[] previousParked){
        if(closed||uid<=0||!previous.Available||previous.AccountUid!=uid)return;
        const string reason="账号目录待复核，保留上次计划；复核完成前不能执行或修改上传顺序。";
        static string AppendReason(string existing)=>existing.Contains(reason,StringComparison.Ordinal)?existing:
            existing.Length==0?reason:existing+" · "+reason;
        var items=previous.Items.Select(item=>item with{
            ExecutionSequence=null,ControlKey=null,Active=false,Enabled=false,
            State=item.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Preparing or CreatorQueueWorkflowStates.Transmitting or CreatorQueueWorkflowStates.Editing
                ?CreatorQueueWorkflowStates.Blocked:item.State,
            Stage=item.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Preparing or CreatorQueueWorkflowStates.Transmitting or CreatorQueueWorkflowStates.Editing
                ?"accountRecheck":item.Stage,
            BlockingReason=AppendReason(item.BlockingReason)
        }).ToArray();
        recheckSnapshot=previous with{
            AccountSynchronized=false,IsRanking=false,ExecutableCount=0,
            State="账号目录待复核，已保留完整计划",CurrentKind="",CurrentEpisode=null,CurrentCollection=null,
            CurrentReason=reason,LocalCandidate=null,Items=items,
            HeldCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.Blocked),
            NeedsReviewCount=items.Count(NeedsWorkflowReview),
            Groups=previous.Groups.Select(group=>group with{
                ExecutableCount=0,HeldCount=items.Count(x=>x.Collection==group.Collection&&x.Show==group.Show&&
                    x.State==CreatorQueueWorkflowStates.Blocked),
                NeedsReviewCount=items.Count(x=>x.Collection==group.Collection&&x.Show==group.Show&&NeedsWorkflowReview(x))
            }).ToArray()
        };
        visiblePlanRows=previousRows.Select(row=>row with{
            Sequence=null,Active=false,Enabled=false,
            State=row.Sequence!=null||row.Active?"待复核":row.State,
            Reason=AppendReason(row.Reason)
        }).ToArray();
        visibleParkedRows=previousParked;
        SetPlanView(visiblePlanRows);
        planRows.Visibility=visiblePlanRows.Length==0?Visibility.Collapsed:Visibility.Visible;
        uploadRows.ItemsSource=visibleQueueRows;
        parkedRows.ItemsSource=visibleParkedRows;
        manualQueuePanel.Visibility=Visibility.Visible;
        queueEditHint.Text=summary.Text=reason;
        ShowOrderView();
        UpdateQueueEditControls();
        PublishWorkflowSnapshot();
    }
    internal void ShowReceipt(NativeReceiptView receipt){
        if(closed||directory!=null||Current!=null)return;
        summary.Foreground=CreatorVisual.Success;
        summary.Text=$"第 {receipt.Episode} 话 · {receipt.Stage}。"+
            (Scope is {Continuous:true}?"继续排片，后台回查审核状态。":"下次同步后继续排片。");
        PublishWorkflowSnapshot();
    }
    internal void EndSession(){
        closed=true;
        ClearTransferObservations();
        edits.Clear();
        ranking?.Cancel();
        directory=null;Current=null;
        ResetLocal();Picked=null;
    }
    long uid;
    internal void SelectRevision(CreatorQueueItem item){
        ranking?.Cancel();
        // Selecting a linked revision under the same continuous account does
        // not invalidate the independently verified plan for other episodes.
        if(Scope is not {Continuous:true}||uid!=item.Revision?.Uid||directory==null||workflowIndex==null)ResetLocal();
        Current=item;
        CurrentKind="补档";
        title.Text=item.Title;
        summary.Text="已载入修订成片 · 重新排片可退出";
        meta.Text=item.File;
        basis.Text=item.Revision!.Action+" · 原稿 "+item.Revision.Bvid;
        breakdown.Visibility=Visibility.Collapsed;
        PublishWorkflowSnapshot();
        Picked?.Invoke(item);
    }
    internal Task UseDirectory(CreatorDirectory verified,long account){
        if(uid!=account){ClearTransferObservations();SetMultipartMode(0,default);ResetLocal();}
        if(uid!=account)uploadOrder=UploadPriorityOrder.Empty;
        uid=account;
        directory=verified;
        return Reload();
    }
    static TextBlock Note(string name)=>new(){Name=name,TextWrapping=TextWrapping.Wrap,FontSize=13,
        Foreground=CreatorVisual.Muted,Margin=new Thickness(0,5,0,3)};

    public AutoQueuePanel(){
        LoadPreferences();
        choices.Children.Add(new TextBlock{Text="手动选集 · 仅本次投稿",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,6,0,0)});
        choices.Children.Add(chooseEpisode);
        chooseEpisode.SelectionChanged+=async(_,_)=>{
            if(bindingChoices||Scope!=null||ranking!=null||ConfigurationLocked||!IsEnabled||directory==null||
                chooseEpisode.SelectedItem is not CreatorQueueItem desired||desired==Current)return;
            await Reload(desired);
        };
        title.FontSize=15;
        title.FontWeight=FontWeights.SemiBold;
        title.Foreground=CreatorVisual.Ink;basis.Foreground=CreatorVisual.Muted;
        foreach(var line in new[]{title,meta,basis,summary,upcoming,preferenceHint})CreatorVisual.HideEmpty(line,TextBlock.TextProperty);
        refresh.Margin=new Thickness(4,0,0,0);
        refresh.Padding=new Thickness(9,4,9,4);
        priority.MinWidth=0;episodeOrder.MinWidth=0;
        var sorting=new Grid{Margin=new Thickness(0,0,0,7)};
        sorting.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        sorting.ColumnDefinitions.Add(new(){Width=new GridLength(1.28,GridUnitType.Star)});
        Grid.SetColumn(episodeOrder,1);sorting.Children.Add(priority);sorting.Children.Add(episodeOrder);
        DockPanel.SetDock(savePreferences,Dock.Right);
        var preferences=new DockPanel{Margin=new Thickness(0,0,0,4),Children={savePreferences,coverMode}};
        savePreferences.Click+=(_,_)=>SavePreferences();
        coverMode.SelectionChanged+=(_,_)=>{
            ShowPreferenceState();
            CoverChanged?.Invoke(SelectedPreferences.Cover);
        };
        priority.ToolTip="投稿优先级";priority.Padding=episodeOrder.Padding=new Thickness(5,4,5,4);
        priority.FontSize=episodeOrder.FontSize=13;
        breakdown.Content=excluded;
        files.Content=new ScrollViewer{MaxHeight=225,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list};
        BuildOrderView();
        Content=new StackPanel{Children={
            CreatorVisual.Heading("\uE8FD","排片与选集",refresh),
            sorting,BuildMultipartControl(),manualQueuePanel,preferences,preferenceHint,CollectionCoverOptions,choices,summary,upcoming,PrepareLocal,files,title,meta,basis,Actions,breakdown
        }};
        Loaded+=async (_,_)=>{
            // WPF unloads a TabItem's content on every tab switch. Only a closed
            // owner invalidates an in-flight result and its associated media lock.
            if(started)return;
            started=true;
            // A workspace can finish UseDirectory while its page is still hidden.
            // Only the standalone --queue window needs a scan on the first load.
            if(!requiresDirectory){
                if(Window.GetWindow(this) is {} owner)owner.Closed+=(_,_)=>EndSession();
                await Reload();
            }
        };
        refresh.Click+=async (_,_)=>{if(!ConfigurationLocked)await Reload();};
        moveUp.Click+=async(_,_)=>await ReorderSelected(-1);
        moveDown.Click+=async(_,_)=>await ReorderSelected(1);
        removeFromQueue.Click+=async(_,_)=>await ChangeQueueState(false);
        restoreToQueue.Click+=async(_,_)=>await ChangeQueueState(true);
        uploadRows.SelectionChanged+=(_,_)=>UpdateQueueEditControls();
        parkedRows.SelectionChanged+=(_,_)=>UpdateQueueEditControls();
        priority.SelectionChanged+=async (_,_)=>{ShowPreferenceState();if(!applyingPriority&&(started||directory!=null))await Reload();};
        episodeOrder.SelectionChanged+=async (_,_)=>{ShowPreferenceState();if(!applyingPriority&&(started||directory!=null))await Reload();};
    }

    // Includes() may have screened out an episode before its short local
    // hold elapsed. If that hold disappeared while ranking, do not dispatch
    // a lower priority from the old snapshot. Rebuild, never infer eligibility.
    internal static bool RetryCrossedDuringPick(NativeAutoSlot.InterruptedTransfer[] before,
        UploadPriorityTurn turn,ManualUploadQueueEntry[] manual,DateTimeOffset now){
        if(!turn.Order.Any)return false;
        foreach(var wait in before){
            if(wait.Cleared==null||wait.Until>now||wait.Original.Fresh is not {} proof)continue;
            int rank=turn.Order.Rank(wait.Post.Collection,wait.Post.Episode);
            if(rank>=turn.First||turn.Order.Targets[rank].Show!=proof.ShowId||
               turn.Order.Targets[rank].Subject!=proof.Subject||manual.Any(x=>x.Removed&&
               x.Collection==wait.Original.Collection&&x.Episode==wait.Post.Episode))continue;
            return true;
        }
        return false;
    }
    async Task Reload(CreatorQueueItem? requested=null){
        if(closed||requiresDirectory&&directory==null)return;
        if(requested!=null&&(Scope!=null||directory==null))return;
        ranking?.Cancel();
        using var source=new CancellationTokenSource();
        ranking=source;
        var batch=directory;
        var allowed=Scope;
        var retained=recheckSnapshot??Volatile.Read(ref workflowSnapshot);
        var retainedRows=visiblePlanRows;
        var retainedParked=visibleParkedRows;
        RankingFailed=false;
        CurrentKind="";
        ResetLocal();
        RetainPlanForRecheck(retained,retainedRows,retainedParked);
        manualSelection=requested!=null;
        refresh.IsEnabled=priority.IsEnabled=episodeOrder.IsEnabled=savePreferences.IsEnabled=false;
        Current=null;
        summary.Foreground=CreatorVisual.Muted;
        summary.Text="正在读取本机队列并核对成片…";
        title.Text=meta.Text=basis.Text=excluded.Text="";
        breakdown.Visibility=Visibility.Collapsed;
        var gaps=priority.SelectedIndex==1;
        var ascending=Ascending;
        var mode=Priority;
        Picked?.Invoke(null);
        try{
            var account=uid;
            var deferred=DeferredEdits?.Invoke(account)??new HashSet<long>();
            var retryWindow=allowed?.InterruptedTransfers(account,DateTimeOffset.UtcNow)??[];
            var (plan,total,pick,report,posts,causes,editing,names,series,orderSnapshot,priorities)=await Task.Run(async ()=>{
                if(!File.Exists(RuntimePaths.Database))throw new InvalidDataException("未找到当前追番权限，暂停排片。");
                using var db=new Store(RuntimePaths.Database);
                var labels=WorkNames.Read(db,batch);
                var receipts=account>0?db.NativePosts(account):[];
                var rebuilt=NativeLibraryQueue.BuildForPreparation(db,batch,account,allowed,source.Token);
                if(rebuilt.Pending.Length>0)
                    rebuilt=await rebuilt.PreflightAsync(db.ConfiguredEncoder(),mode,ascending,allowed,source.Token).ConfigureAwait(false);
                var snapshot=rebuilt.Snapshot;
                if(allowed!=null)snapshot=snapshot with{Queue=new(snapshot.Queue.Items.Select(x=>
                    allowed.Includes(x)?x:x with{Enabled=false}).ToArray())};
                var aliases=NativeAlias.Index(db,batch);
                var details=new List<string>();
                var days=db.BangumiEntries().ToDictionary(x=>x.Id,x=>x.Weekday);
                var owners=db.Shows().Where(x=>x.Season!="").ToLookup(x=>x.Season);
                var controls=account>0?db.ManualUploadQueue(account):[];
                var order=db.CheckSeriesPriorities(account,db.UploadPriorities(account),batch,controls,rebuilt,source.Token,aliases);
                var manualOrder=controls.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position,StringComparer.Ordinal);
                foreach(var selectedSplit in snapshot.Queue.Items.Where(x=>x.Fresh?.Local?.HeldSplit!=null))
                    manualOrder.TryAdd(selectedSplit.Collection+"/"+selectedSplit.Episode,int.MinValue);
                var removed=controls.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet(StringComparer.Ordinal);
                var result=CreatorSelection.PickForPreparation(allowed,account,snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,
                    DateTimeOffset.Now,gaps,batch,source.Token,(item,plan)=>{
                        if(plan.Action=="已匹配")return;
                        if(plan.Action is "新建候选" or "重建候选" && owners[item.Collection].Count()==1){
                            var subject=db.BangumiFor(owners[item.Collection].Single().Id);
                            plan=CreatorDirectoryPlan.Evaluate(batch!,item,days.GetValueOrDefault(subject??0),aliases.GetValueOrDefault(item.Collection)??[]);
                        }
                        details.Add($"{labels.Resolve(item.Collection,item.Show,item.Title)} 第{item.Episode}集 · {plan.Action} {plan.Title}\n{plan.Message}");
                },aliases,receipts,ascending,requested,manualOrder,removed,mode,order.Rank);
                if(result.Next is {} candidate){
                    var preparation=NativePreparation.For(db,account,allowed);
                    var latest=snapshot.ApplyForPreparation(db,preparation).Queue.Items.Single(x=>x.Index==candidate.Index);
                    bool scoped=!latest.Enabled&&allowed is {Continuous:true}&&candidate.Fresh?.Local is {} local&&
                        local.HeldSplit!=null&&allowed.MayPrepareLocal(db,account,local);
                    if(!latest.Enabled&&!scoped||latest.Review)throw new InvalidDataException("排片期间权限发生变化，暂不选片。");
                }
                var causes=new Dictionary<(long,int),string>();
                var index=snapshot.Queue;
                if(allowed is {Continuous:true}&&batch!=null){
                    var revisions=db.ManagedRevisions(account,allowed,batch,causes);
                    if(rebuilt.HistoricalEdits.Length!=0||rebuilt.HistoricalReposts.Length!=0){
                        var occupied=revisions.Select(r=>(r.Collection,r.Episode)).ToHashSet();
                        var history=rebuilt.HistoricalEdits.Concat(rebuilt.HistoricalReposts);
                        revisions=[..revisions,..history.Where(r=>r.HistoricalCandidate!=null&&allowed.Includes(r)&&
                            occupied.Add((r.Collection,r.Episode)))];
                    }
                    (index,result)=Store.MergeRevisions(index,result,revisions,mode,ascending,manualOrder,removed,order);
                }
                var editing=batch!=null&&allowed is {Continuous:true}?
                    CreatorWorkspace.PlannedTrafficEdits(db,account,batch,allowed,deferred):[];
                var splits=allowed is {Continuous:true}&&batch!=null?
                    SeriesQueue.Build(db,account,allowed,ref result,source.Token,snapshot,manualOrder,requested==null,order):new SeriesQueue();
                return (rebuilt,index,result,details,receipts,causes,editing,labels,splits,controls,order);
            });
            if(closed||source.IsCancellationRequested)return;
            revisionReasons=causes;
            NativePlan=plan;
            using(var reviewDb=new Store(RuntimePaths.Database)){
                // A freshly persisted receipt can arrive while the directory
                // scan is validating files. Never drop it for the older scan.
                workflowPosts=account>0?reviewDb.NativePosts(account):[];
                if(account>0&&account==uid&&ReferenceEquals(batch,directory))ReadMultipartMode(reviewDb,account);
                ObserveReceiptDetails(reviewDb,account,reviewDb.NativeReviews(account).ToDictionary(r=>r.Aid));
                if(allowed is {Continuous:true}&&requested==null)
                    RefreshPriorityRechecks(reviewDb,allowed,priorities);
            }
            pick=WithoutStaleRevisions(pick,posts);
            manualSnapshot=orderSnapshot;
            uploadOrder=priorities;
            if(allowed is {Continuous:true}&&requested==null){
                var turn=BuildTurn(allowed,priorities,pick.Choices,plan,editing,series);
                if(ReferenceEquals(allowed,Scope)&&ReferenceEquals(batch,directory)&&account==uid&&
                   RetryCrossedDuringPick(retryWindow,turn,orderSnapshot,DateTimeOffset.UtcNow)){
                    // A new capture excludes the elapsed deadline. No timer,
                    // submission, or repeated delay is created by this pass.
                    await Reload();
                    return;
                }
                allowed.PriorityTurn=turn;
                series.ApplyResume(allowed,pick);
                series.RetainPreparation(allowed,pick.Choices);
                var executable=ForTurn(series.Executable(pick),turn);
                var chosen=AvailableLane(ForegroundPick(series,executable,allowed),TransmittingEdit?.Invoke());
                pick=series.WithVisibleOrder(chosen,pick.Choices);
            }
            seriesQueue=series;
            pick=WithOrderReasons(pick,pick.Choices,pick.ParkedChoices,true);
            workNames=names;
            plannedEdits=editing;
            ShowFullPlan(total,pick);
            // The durable receipt is recorded before the caller increments
            // this run's counter. Show it even while the next row is selected.
            var accepted=workflowPosts.Count(p=>p.Stage=="已受理"&&p.Aid>0&&!workflowOnlineStates.ContainsKey(p.Aid)&&
                !workflowMissing.ContainsKey(p.Aid)&&!workflowDirectoryIssues.ContainsKey(p));
            planSummaryPrefix=batch==null?null:
                (accepted>0?$"已受理待回查 {accepted} 条  ·  ":"")+
                $"按 {batch.Captured.ToLocalTime():HH:mm} 账号目录重排  ·  本地 {plan.Files} 集  ·  已有或在途 {plan.Occupied} 集\n"+
                $"待出片 {plan.Pending.Length} 集  ·  需复核 {plan.Held} 集";
            summary.Text=planSummaryPrefix??"请在投稿工作台同步账号，按当前名单和下载目录重建队列。";
            if(NextLocal is {} local){
                upcoming.Text="下一个本地任务  ·  "+local.Detail;
                PrepareLocal.Visibility=Visibility.Visible;
            }
            if(plan.Pending.Length+plan.Held>0){
                files.Header=$"查看待出片和暂缓项目  ·  中间缺集 {plan.Pending.Count(x=>x.Kind=="缺口")} 集";
                files.Visibility=Visibility.Visible;
                list.Text=string.Join("\n",plan.Pending.Select(x=>x.Detail+" · 待出片").Concat(plan.Notes));
            }
            basis.Text=pick.Basis;
            CurrentKind=pick.Kind;
            int count=pick.Excluded.Values.Sum();
            int handled=pick.Excluded.Where(p=>p.Key.Contains("回执")||p.Key=="合集已有本集").Sum(p=>p.Value);
            int repair=pick.Excluded.GetValueOrDefault("补档需原稿证据");
            int scope=pick.Excluded.GetValueOrDefault("未唯一映射或追踪、下载、投稿未全开");
            breakdown.Header=Note("ExclusionCounts");
            ((TextBlock)breakdown.Header).Text=$"本轮跳过 {count} 条（非报错数） · 展开详情\n已处理或在途 {handled} · 名单外或映射不明 {scope} · 补档待核 {repair} · 其他 {count-handled-scope-repair}";
            excluded.Text=string.Join("\n",pick.Excluded.OrderByDescending(pair=>pair.Value)
                .Select(pair=>$"{pair.Value} 条  ·  {pair.Key}"));
            if(report.Count>0)excluded.Text+="\n\n"+string.Join("\n\n",report);
            breakdown.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
            ShowChoices(pick,requested!=null);
            ShowManualQueue(pick);
            if(pick.Next is {} next){
                title.Text=choices.Visibility==Visibility.Visible?"":next.Title;
                meta.Text=$"第 {next.Episode} 集  ·  {pick.Kind}"+(next.Fresh?.Caption is {Length:>0} caption?$"  ·  {caption}":"");
                Current=next;
            }
            recheckSnapshot=null;
            ProjectWorkflowSnapshot(true);
        }catch(Exception e){
            if(closed||source.IsCancellationRequested)return;
            // A late read can fail after the plan is populated. Keep only
            // the previous read-only projection, never the partial selection.
            ResetLocal();
            RetainPlanForRecheck(retained,retainedRows,retainedParked);
            RankingFailed=true;
            if(LocalReadContention.IsTemporary(e))
                RankingReadIssue=e is IOException?"本机排片文件暂被占用":"本机排片数据库正忙";
            summary.Foreground=CreatorVisual.Danger;
            summary.Text=RankingReadIssue.Length>0?RankingReadIssue+"，等待重新读取。":e switch{
                FileNotFoundException=>"媒体文件已变化，请重新排片。",
                UnauthorizedAccessException=>"无法读取本机队列，请检查目录访问权限。",
                InvalidDataException invalid=>invalid.Message,
                IOException=>"本机队列暂时不可用，请稍后重新排片。",
                _=>"无法核对队列，请检查追踪名单与账号目录。"
            };
            PublishWorkflowSnapshot();
        }finally{
            if(ranking==source){
                ranking=null;
                refresh.IsEnabled=priority.IsEnabled=episodeOrder.IsEnabled=true;
                savePreferences.IsEnabled=saved!=SelectedPreferences;
                UpdateLiveControls();
                PublishWorkflowSnapshot();
            }
        }
        if(Current!=null&&!closed)Picked?.Invoke(Current);
    }

    string DisplayShow(string collection,string fallback,string title="")=>workNames.Resolve(collection,fallback,title);
    QueueRow Display(CreatorQueueItem item)=>new(item,DisplayShow(item.Collection,item.Show,item.Title),item.Episode,item.Collection,Path.GetFileName(item.File)){
        SeriesAction=seriesQueue.Waiting(item)?"待分 P":seriesQueue.Request(item)!=null?"分 P 投稿":null
    };
    static string QueueKey(string collection,int episode)=>collection+"/"+episode;
    static string Leaf(string? path){
        if(string.IsNullOrWhiteSpace(path))return "";
        try{return Path.GetFileName(path);}catch(ArgumentException){return "";}
    }
    static string ClipField(string? value,int maxLength){
        if(string.IsNullOrWhiteSpace(value))return "";
        var safe=new string(value.Where(ch=>!char.IsControl(ch)||char.IsWhiteSpace(ch)).ToArray());
        safe=string.Join(" ",safe.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
        return safe.Length<=maxLength?safe:safe[..(maxLength-1)]+"…";
    }
    static CreatorQueueWorkflowItem CapWorkflowItem(CreatorQueueWorkflowItem item)=>item with{
        Show=ClipField(item.Show,96),Title=ClipField(item.Title,128),Collection=ClipField(item.Collection,64),
        State=ClipField(item.State,32),Stage=ClipField(item.Stage,48),PriorityReason=ClipField(item.PriorityReason,128),
        BlockingReason=ClipField(item.BlockingReason,256),SourceFileName=ClipField(Leaf(item.SourceFileName),128),
        OutputFileName=ClipField(Leaf(item.OutputFileName),128),RenderState=ClipField(item.RenderState,32),UploadState=ClipField(item.UploadState,32)
    };
    static CreatorQueueWorkflowGroup CapWorkflowGroup(CreatorQueueWorkflowGroup group)=>group with{
        Collection=ClipField(group.Collection,64),Show=ClipField(group.Show,96)
    };
    static (string State,string Stage) PostWorkflowState(NativePost post)=>post.Stage switch{
        "传输中"=>(CreatorQueueWorkflowStates.Transmitting,"upload"),
        "提交待核"=>(CreatorQueueWorkflowStates.AwaitingReceipt,"receipt"),
        "已受理"=>(CreatorQueueWorkflowStates.AwaitingReceipt,"review"),
        "入集待核"=>(CreatorQueueWorkflowStates.Membership,"membership"),
        "等待排序"=>(CreatorQueueWorkflowStates.Membership,"sorting"),
        "排序待核"=>(CreatorQueueWorkflowStates.Membership,"sortReview"),
        "已公开入集并核序"=>(CreatorQueueWorkflowStates.Completed,"membershipVerified"),
        _=>(CreatorQueueWorkflowStates.Unknown,CreatorQueueWorkflowStates.NotObserved)
    };
    void ObserveReceiptDetails(Store db,long account,IReadOnlyDictionary<long,NativeReview> reviews,bool? verified=null){
        workflowOnlineStates=[];
        workflowReviewActions=[];
        workflowRights=[];
        workflowRefusals=[];
        workflowMissing=[];
        workflowDirectoryIssues=[];
        eligiblePredecessors=[];eligibleHistory.Clear();
        IndexReceipts();
        if(account<=0)return;
        var snapshot=directory;
        bool current=snapshot!=null&&(verified??NativeRepairPlan.Complete(snapshot));
        if(current&&NativePlan is {} plan&&(plan.HistoricalEdits.Length>0||plan.HistoricalReposts.Length>0))
            ObserveHistoricalCandidates(db,account,snapshot!,plan,reviews);
        if(workflowPosts.Length==0)return;
        var index=current?new NativeReceiptIndex(snapshot):null;
        var revisions=current?new CreatorWorkspace.ReceiptReviewIndex(snapshot,db.RemovedSplitReady):null;
        Dictionary<long,MissingReceiptDiagnostic>? missing=null;
        foreach(var post in workflowPosts){
            if(post.Uid!=account)continue;
            if(post is {Stage:"未提交，待复核",Aid:0,Bvid:""}&&db.ReceiptPartRefusalUntil(post) is {} due)
                workflowRefusals[post]=due;
            if(post.Aid<=0||post.Stage is "传输中" or "提交待核" or "未提交，待复核")continue;
            bool ordered=post.Stage=="已公开入集并核序";
            if(index==null||snapshot==null){
                workflowDirectoryIssues[post]=(post.Stage is "等待排序" or "排序待核" or "入集待核"?
                    CreatorQueueWorkflowStates.Membership:CreatorQueueWorkflowStates.Blocked,
                    "目录待同步",$"本机历史为「{post.Stage}」。等待完整账号目录确认当前稿件与合集。");
                continue;
            }
            var review=reviews.GetValueOrDefault(post.Aid);
            if(index.Exact(post) is {} video){
                // Never attach states by AID alone, even for a previously accepted item.
                workflowOnlineStates[post.Aid]=(video.State,video.Reason);
                if(review!=null&&MatchesReviewIdentity(review,post)){
                    workflowReviewActions[post.Aid]=video.State==-2&&video.Reason==review.Reason&&
                        review.AutoSplit is {} pending&&Store.FallbackReceipt(review,post,pending)?"待转分 P":review.Action;
                    if(revisions!.CanRevise(post,index,review,video,false,null,null))
                        eligiblePredecessors[post.Aid]=review;
                    if(review.Reason==NativeReview.OriginalCopyrightRestriction)workflowRights[post]="copyright_restricted";
                    else if(NativeReview.RightsComplaint(review.Reason))workflowRights[post]="rights_complaint";
                }
                if(video.State==0&&!NativeReview.TrafficAffected(video.State,video.Reason)&&
                   post.Stage is "已受理" or "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序"){
                    if(!index.Verified(post.Collection)||index.Collection(post.Collection)?.State!=0)
                        workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,"目标合集待核",
                            "稿件当前公开，原目标合集未找到、受限或成员未核全。请核对绑定。");
                    else if(index.InAnotherCollection(post))
                        workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,"合集归属待核",
                            "稿件当前公开，目录显示已在其他合集。请先核对合集归属。");
                    else if(!index.IsMember(post)){
                        string? conflict=review?.Replaces?.Kind==NativeTrafficEdit.Linked?null:
                            NativeCreator.OccupiedReceiptEpisode(snapshot,index.Collection(post.Collection),post);
                        workflowDirectoryIssues[post]=conflict!=null
                            ?(CreatorQueueWorkflowStates.Blocked,"同集多稿",conflict)
                            :(CreatorQueueWorkflowStates.Membership,"入集待核",
                              "稿件当前公开，目标合集中未核实该稿件。请在回执与核序中核对成员。");
                    }
                    else if(post.Stage is "已受理" or "入集待核")
                        workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Membership,"排序待核",
                            "稿件已公开并入集，等待核对合集顺序。");
                }
                continue;
            }
            if(!index.NoTrace(post)){
                workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,"身份待核",
                    "稿件编号、BV 或标题与本机记录不一致，请先核对原稿，不能直接重投。");
                continue;
            }
            // A freshly accepted upload can legitimately be newer than the
            // list. Never turn absence into a deletion or a new upload grant.
            if(post.Updated==default||post.Updated>=snapshot.Captured){
                if(ordered)workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,"目录待同步",
                    "本机记录较新，等待核对最新目录。");
                continue;
            }
            missing??=db.MissingReceiptDiagnostics(account).ToDictionary(r=>r.Aid);
            var record=missing.GetValueOrDefault(post.Aid);
            if(revisions?.AbsentHold(post,index,review,record) is {} held){
                workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,held.Online,held.Message);
                continue;
            }
            if(revisions?.ConfirmedRemoval(post,index,review,record)==true){
                eligiblePredecessors[post.Aid]=review!;
                workflowDirectoryIssues[post]=(CreatorQueueWorkflowStates.Blocked,
                    CreatorWorkspace.RemovedRevisionLabel,CreatorWorkspace.RemovedRevisionMessage(review!));
                continue;
            }
            if(record!=null&&record.Describes(post)){
                workflowMissing[post.Aid]=record;
                continue;
            }
            workflowDirectoryIssues[post]=(post.Stage is "等待排序" or "排序待核" or "入集待核"
                ?CreatorQueueWorkflowStates.Membership:CreatorQueueWorkflowStates.Blocked,"目录未见",
                $"本机历史为「{post.Stage}」。当前目录未找到原稿，待核对删除记录与同集稿件，不能直接重投。");
        }
    }
    (string State,string Stage,string Reason) ObservedPostWorkflowState(NativePost post){
        var baseState=PostWorkflowState(post);
        if(post.Uid==uid&&workflowDirectoryIssues.TryGetValue(post,out var issue))return issue;
        if(post.Uid!=uid||!workflowOnlineStates.TryGetValue(post.Aid,out var online)){
            if(workflowRefusals.TryGetValue(post,out var due))
                return (CreatorQueueWorkflowStates.Blocked,post.Stage,CreatorLabels.PreuploadReason(due));
            if(post.Uid==uid&&workflowMissing.TryGetValue(post.Aid,out var missing)&&missing.Describes(post)){
                bool deleted=missing.Evidence is {Deleted:true,ArchiveState:-100};
                bool hold=missing.Result=="Protected";
                return (CreatorQueueWorkflowStates.Blocked,
                    deleted?hold?"已删除·保留保护":"已删除·待复核":hold?"原稿受保护":"原稿待复核",
                    missing.Message+(hold?"。本集暂不重投。":"。核对同集及回执后再排片。"));
            }
            return (baseState.State,post.Stage,PostProgress(post.Stage));
        }
        string action=workflowReviewActions.GetValueOrDefault(post.Aid,"");
        if(online.State is -2 or -4&&action!=NativeReview.SexualHold&&workflowRights.TryGetValue(post,out var rights))
            return (CreatorQueueWorkflowStates.Blocked,"权利限制",CreatorWorkspace.LockHint(rights));
        if(online.State is -2 or -4&&revisionReasons.TryGetValue((post.Collection,post.Episode),out var why)){
            bool pending=why.StartsWith("待出片",StringComparison.Ordinal);
            return (pending?CreatorQueueWorkflowStates.WaitingRender:CreatorQueueWorkflowStates.Blocked,
                pending?("待出片 · "+action):"本集暂缓",why);
        }
        if(online.State is -2 or -4&&action is NativeReview.SexualHold or NativeReview.Stop||online.State==-2){
            string stage=action switch{
                NativeReview.SexualHold=>"停投·涉色情",
                NativeReview.Stop=>"本集停投",
                "待转分 P"=>"待转分 P",
                NativeReview.Repair=>"退回·补档",
                NativeReview.First or NativeReview.Second or NativeReview.Final=>"退回·修订",
                _=>"退回待复核"
            };
            string reason=stage switch{
                "停投·涉色情"=>"平台退回且审核记录标记涉色情；本集保持停投，等待替换素材。",
                "本集停投"=>"本集已达到退回停止条件，进入停投名单。",
                "待转分 P"=>"普通修订档位已用尽，等待核对本集原片和编辑权限。其他集的投稿方式不变。",
                "退回·补档"=>"公开稿件被退回，进入补档/修订流程。",
                "退回·修订"=>"稿件被退回，按当前审核档位进入加长修订流程。",
                _=>"平台已退回稿件，等待审核记录与补档策略核对。"
            };
            return (CreatorQueueWorkflowStates.Blocked,stage,reason);
        }
        if(online.State==-4)
            return (CreatorQueueWorkflowStates.Blocked,"稿件锁定",action switch{
                NativeReview.Repair=>"曾经公开，按短版补档核对原稿与素材。",
                NativeReview.First or NativeReview.Second=>$"初审未通过，按{action}核对素材。",
                _=>"等待平台返回与原稿一致的身份及状态。"
            });
        if(NativeReview.TrafficAffected(online.State,online.Reason))
            return (CreatorQueueWorkflowStates.Blocked,"公开限流","公开稿件流量受影响，进入换源或修订核对。" );
        if(online.State is -30 or -1 or -60 or -6)
            return (CreatorQueueWorkflowStates.AwaitingReceipt,online.State switch{-60=>"转码中",-6=>"处理中",_=>"审核中"},
                "平台仍在审核或处理，等待本集回执。");
        if(online.State==-50)return (CreatorQueueWorkflowStates.Blocked,"仅自见","本稿仅自己可见，请核对审核记录。");
        if(online.State!=0)return (CreatorQueueWorkflowStates.Blocked,"状态待核","平台状态尚未识别，等待复核，不能直接重投。");
        return (baseState.State,post.Stage,PostProgress(post.Stage));
    }
    static string PostProgress(string stage)=>stage switch{
        "已公开入集并核序"=>"已公开，已加入合集并核对顺序。",
        "已公开入集"=>"已加入合集，等待核对顺序。",
        "入集待核"=>"正在确认本集是否已加入合集。",
        "等待排序"=>"已加入合集，等待按集号排序。",
        "排序待核"=>"正在核对合集中的集数顺序。",
        "传输中"=>"正在上传视频。",
        "已受理"=>"平台已受理，等待审核结果。",
        "提交待核"=>"已发送投稿请求，正在核对平台回执。",
        "未提交，待复核"=>UncertainPostReason,
        _=>""
    };
    static bool NeedsWorkflowReview(CreatorQueueWorkflowItem item)=>
        item.Review||item.State==CreatorQueueWorkflowStates.Membership||
        item.State==CreatorQueueWorkflowStates.Blocked&&item.Stage is not ("整部停投" or "单集停投" or "本次范围外");
    const string UncertainPostReason="投稿结果尚未确认，需先复核；不能直接重投。";
    static bool IsObservedPostStage(string stage)=>stage is "传输中" or "提交待核" or "已受理" or
        "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序" or "未提交，待复核" or
        "退回·补档" or "退回·修订" or "退回待复核" or "停投·涉色情" or "本集停投" or
        "锁定待核" or "公开限流" or "审核中";
    void ShowFullPlan(CreatorQueueIndex index,CreatorPick pick){
        pick=WithoutStaleRevisions(pick);
        workflowIndex=index;workflowPick=pick;
        var ready=pick.Choices.Where(x=>!seriesQueue.Waiting(x)).Select((x,n)=>(Key:QueueKey(x.Collection,x.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var parked=pick.ParkedChoices.Select((x,n)=>(Key:QueueKey(x.Collection,x.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var revisionKeys=pick.Choices.Concat(pick.ParkedChoices).Where(x=>x.Revision!=null)
            .Select(i=>QueueKey(i.Collection,i.Episode)).ToHashSet(StringComparer.Ordinal);
        var posts=workflowPosts.GroupBy(x=>QueueKey(x.Collection.ToString(),x.Episode),StringComparer.Ordinal)
            .ToDictionary(x=>x.Key,x=>x.OrderByDescending(p=>p.Updated).First(),StringComparer.Ordinal);
        visiblePlanRows=index.Items.Select(item=>{
            var key=QueueKey(item.Collection,item.Episode);
            var sequence=ready.GetValueOrDefault(key);
            var removedSequence=parked.GetValueOrDefault(key);
            var post=posts.GetValueOrDefault(key);
            string state,stage,reason=pick.ExcludedByIndex.GetValueOrDefault(item.Index,"");
            if(post!=null&&item.Revision==null){
                var workflow=ObservedPostWorkflowState(post);state=workflow.State;stage=workflow.Stage;
                reason=workflow.Reason.Length>0?workflow.Reason:post.Stage is "入集待核" or "等待排序" or "排序待核"?"等待合集成员或集数顺序核验":
                    post.Stage=="传输中"?"稿件正在传输":post.Stage=="提交待核"?"等待提交回执核对":
                    post.Stage=="未提交，待复核"?UncertainPostReason:reason;
            }
            else if(removedSequence==0&&seriesQueue.Waiting(item)){
                state="待分 P";stage=SeriesStage;reason=SeriesWait;
            }
            else if(sequence>0)(state,stage,reason)=ReadyDetail(item);
            else if(removedSequence>0){state="已移出";stage="暂停";reason="可在「已移出」中恢复到上传顺序";}
            else if(item.HasReceipt||item.Upload is "submitted" or "done" or "uploading")
            {state="已有回执";stage=CreatorQueueWorkflowStates.NotObserved;reason="已有投稿记录，等待平台确认最新状态。";}
            else if(item.Review||item.Render=="blocked")
            {state="待复核";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"需要先完成复核或解除暂停":reason;}
            else if(!item.Enabled)
            {state="未纳入";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"追踪、下载、投稿开关或唯一映射未满足":reason;}
            else if(item.Render!="done"&&string.IsNullOrWhiteSpace(item.File))
            {state="等待原片";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"尚未找到本集原片，等待检查可用来源。":reason;}
            else if(item.Render!="done")
            {state="待出片";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"尚未生成成片，等待出片。":reason;}
            else if(reason.Length>0){state="待处理";stage=CreatorQueueWorkflowStates.NotObserved;}
            else{state="待核对";stage=CreatorQueueWorkflowStates.NotObserved;reason="当前项目未进入可执行顺序，未找到具体阶段记录";}
            return new PlanRow(item,item.Index,DisplayShow(item.Collection,item.Show,item.Title),item.Episode,item.Collection,item.Title,state,stage,
                sequence>0?sequence:null,removedSequence>0?removedSequence:null,reason,
                pick.PriorityReasonsByIndex.GetValueOrDefault(item.Index,""),
                Leaf(item.Revision?.Input?.File??item.Fresh?.Local?.Raw.Path),CutsAtSubmission(item)?"":Leaf(item.File),
                CutsAtSubmission(item)?"pending":item.Render,item.Upload,item.Enabled,
                item.HasReceipt,item.Review||post?.Stage=="未提交，待复核",post?.Stage=="传输中");
        }).ToArray();
        // The account index contains identified inventory and virtual schedule rows.
        // Local work that has not rendered yet, quality/permission holds, and a
        // missing remote schedule are separate plan inputs and must remain visible
        // in this same table. Replace an index row for the same identity when a
        // concrete hold gives a more specific observed reason.
        var extras=new List<PlanRow>();
        // Episode numbers repeat across collections. Keep all presentation
        // rows in a separate range from executable revisions (900 million).
        var used=index.Items.Select(i=>i.Index).ToHashSet();
        int nextExtra=800_000_000;
        int ExtraIndex(){while(!used.Add(nextExtra))nextExtra++;return nextExtra++;}
        var replace=new HashSet<string>(StringComparer.Ordinal);
        if(NativePlan is {} native){
            var occupied=index.Items.Select(i=>QueueKey(i.Collection,i.Episode)).Concat(posts.Keys)
                .Concat(native.Pending.Select(p=>QueueKey(p.Collection.ToString(),p.Raw.Episode)))
                .Concat(native.Holds.Select(h=>QueueKey(h.Collection,h.Episode))).ToHashSet(StringComparer.Ordinal);
            foreach(var row in native.Schedule){
                if(!occupied.Add(QueueKey(row.Collection,row.Episode)))continue;
                var plan=row.State==CreatorQueueWorkflowStates.WaitingDownload&&Scope!=null&&!Scope.CoversPlan(row)
                    ?row with{State=CreatorQueueWorkflowStates.Blocked,Stage="本次范围外",Reason="该番剧未列入本次自动投稿名单。"}
                    :row;
                // This placeholder only backs the display grid. It is omitted
                // from workflowIndex, all executable choices and reorder controls.
                var upload=plan.State switch{
                    CreatorQueueWorkflowStates.Completed=>"done",
                    CreatorQueueWorkflowStates.Membership or CreatorQueueWorkflowStates.AwaitingReceipt=>"submitted",
                    CreatorQueueWorkflowStates.Blocked=>"blocked",
                    _=>"pending"
                };
                var render=upload is "done" or "submitted"?CreatorQueueWorkflowStates.NotObserved:"pending";
                var synthetic=new CreatorQueueItem(ExtraIndex(),plan.Collection,plan.Show,plan.Episode,plan.Title,
                    "",render,upload,false,plan.Review,false,false,null,false);
                extras.Add(new PlanRow(synthetic,synthetic.Index,DisplayShow(plan.Collection,plan.Show,plan.Title),plan.Episode,
                    plan.Collection,plan.Title,plan.State,plan.Stage,null,null,plan.Reason,"","","",
                    render,upload,false,false,plan.Review,false){ScheduleOnly=true});
            }
            foreach(var pending in native.Pending){
                var key=QueueKey(pending.Collection.ToString(),pending.Raw.Episode);
                if(revisionKeys.Contains(key))continue;
                replace.Add(key);
                var synthetic=new CreatorQueueItem(ExtraIndex(),pending.Collection.ToString(),pending.Name,
                    pending.Raw.Episode,pending.Title,pending.Output,"pending","pending",false,false,false,false,null,true,[]);
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,synthetic.Title,
                    "待出片","已排片待出片",null,null,"已找到原片，成片尚未就绪。",
                    pending.Kind=="缺口"?"缺口优先依据":"常规顺序 · 待出片",Leaf(pending.Raw.Path),Leaf(pending.Output),
                    "pending","pending",true,false,false,false));
            }
            foreach(var hold in native.Holds){
                var key=QueueKey(hold.Collection,hold.Episode);
                if(revisionKeys.Contains(key))continue;
                replace.Add(key);
                var synthetic=new CreatorQueueItem(ExtraIndex(),hold.Collection,hold.Show,hold.Episode,
                    hold.Show+(hold.Episode>0?$" 第{hold.Episode}集":""),"","pending","pending",false,true,false,false,null,true,[]);
                string status=hold.Stage is "权利限制" or "平台限制" or "本集停投" or "原片重复"?hold.Stage:"pending";
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,synthetic.Title,
                    "待复核",hold.Stage,null,null,hold.Reason,"",hold.SourceFileName,"",status,status,
                    false,false,true,false));
            }
            foreach(var notice in native.Notices){
                var key=QueueKey(notice.Collection,0);replace.Add(key);
                var synthetic=new CreatorQueueItem(ExtraIndex(),notice.Collection,notice.Show,0,notice.Show,
                    "","pending","pending",false,true,false,false,null,true,[]);
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,0,synthetic.Collection,synthetic.Title,
                    "等待元数据",notice.Stage,null,null,notice.Reason,"","","","unknown","pending",
                    false,false,true,false));
            }
        }
        foreach(var post in workflowPosts){
            var collection=post.Collection.ToString();
            var key=QueueKey(collection,post.Episode);
            if(revisionKeys.Contains(key)&&index.Items.Any(i=>MatchesPredecessor(i.Revision,post)))continue;
            replace.Add(key);
            var mapped=ObservedPostWorkflowState(post);
            var show=DisplayShow(collection,index.Items.FirstOrDefault(x=>x.Collection==collection)?.Show??"",post.Title);
            var synthetic=new CreatorQueueItem(ExtraIndex(),collection,show,post.Episode,
                post.Title,"",mapped.Stage,mapped.Stage,false,false,false,false,null,true,[]);
            var reason=mapped.Reason.Length>0?mapped.Reason:post.Stage is "入集待核" or "等待排序" or "排序待核"
                ?"等待合集成员或集数顺序核验":post.Stage=="传输中"?"稿件正在传输":
                post.Stage=="提交待核"?"等待提交回执核对":post.Stage=="未提交，待复核"?UncertainPostReason:
                "已有投稿记录，等待平台更新状态。";
            extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,
                synthetic.Title,mapped.State,mapped.Stage,null,null,reason,"","","",mapped.Stage,mapped.Stage,
                false,true,mapped.State==CreatorQueueWorkflowStates.Blocked||post.Stage=="未提交，待复核",post.Stage=="传输中")
                {ReceiptOnly=true});
        }
        visiblePlanRows=visiblePlanRows.Where(x=>!replace.Contains(QueueKey(x.Collection,x.Episode)))
            .Concat(extras)
            .Select(x=>x with{Show=DisplayShow(x.Collection,x.Show,x.Title)})
            .OrderBy(x=>x.Show,StringComparer.CurrentCulture).ThenBy(x=>x.Episode).ToArray();
        RefreshPlanRows();
    }
    void RefreshPlanRows(){
        var ready=visibleQueueRows.Where(row=>!seriesQueue.Waiting(row.Item)).Select((row,n)=>(Key:QueueKey(row.Item.Collection,row.Item.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var parked=visibleParkedRows.Select((row,n)=>(Key:QueueKey(row.Item.Collection,row.Item.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        visiblePlanRows=visiblePlanRows.Select(row=>{
            var key=QueueKey(row.Collection,row.Episode);
            if(row.ScheduleOnly||row.ReceiptOnly||IsObservedPostStage(row.Stage))return row with{Sequence=null,RemovedSequence=null};
            if(workflowPick?.PriorityReasonsByIndex.TryGetValue(row.Item.Index,out var why)==true)
                row=row with{PriorityReason=why};
            if(row.Item.Revision==null&&receiptsBySlot.TryGetValue((row.Collection,row.Episode),out var post)){
                var current=ObservedPostWorkflowState(post);
                return row with{State=current.State,Stage=current.Stage,Title=post.Title,Sequence=null,RemovedSequence=null,
                    Enabled=false,HasReceipt=true,Review=current.State==CreatorQueueWorkflowStates.Blocked,
                    Active=post.Stage=="传输中",Reason=current.Reason,Upload=current.Stage};
            }
            if(!CurrentRevision(row.Item,parked.ContainsKey(key))&&!IsCurrentTask(row.Item))
                return row with{State="待复核",Stage="原稿待复核",Sequence=null,RemovedSequence=null,
                    Enabled=false,Review=true,Reason="原稿状态或修订条件已变化，请重新排片。"};
            if(ready.TryGetValue(key,out int sequence)){
                var status=ReadyDetail(row.Item);
                return row with{State=status.State,Stage=status.Stage,Sequence=sequence,RemovedSequence=null,Reason=status.Reason};
            }
            if(parked.TryGetValue(key,out int removed))return row with{State="已移出",Stage="暂停",Sequence=null,
                RemovedSequence=removed,Reason="可在「已移出」中恢复到上传顺序"};
            if(seriesQueue.Waiting(row.Item))return row with{State="待分 P",Stage=SeriesStage,Sequence=null,RemovedSequence=null,Reason=SeriesWait};
            return row with{Sequence=ready.GetValueOrDefault(key)>0?ready.GetValueOrDefault(key):null,
                RemovedSequence=parked.GetValueOrDefault(key)>0?parked.GetValueOrDefault(key):null};
        }).ToArray();
        SetPlanView(visiblePlanRows);
        planRows.Visibility=visiblePlanRows.Length==0?Visibility.Collapsed:Visibility.Visible;
        ShowOrderView();
    }

    void ShowManualQueue(CreatorPick pick){
        pick=WithoutStaleRevisions(pick);
        manualQueuePanel.Visibility=Visibility.Visible;
        visibleQueueRows=Numbered(pick.Choices.Select(Display));
        visibleParkedRows=Numbered(pick.ParkedChoices.Select(Display));
        uploadRows.ItemsSource=visibleQueueRows;
        parkedRows.ItemsSource=visibleParkedRows;
        queueEditHint.Text=pick.Choices.Length==0&&pick.ParkedChoices.Length==0
            ?"目前没有符合当前名单和本机成片条件的待上传项目。已停投、未绑定或已投稿项目不会出现在这里。"
            :OrderScheme+"。"+(pick.Choices.Any(item=>pick.PriorityReasonsByIndex.GetValueOrDefault(item.Index,"").StartsWith("手动排序",StringComparison.Ordinal))?
                "手动排序优先。恢复自动排序后，未开始的项目按当前方案排列。":"可上移、下移或移出未开始的项目。");
        RefreshPlanRows();
        UpdateQueueEditControls();
    }
    // Group by collection ID because rows may carry either a numeric fallback
    // show name or the resolved title for the same collection.
    internal static CreatorQueueWorkflowGroup[] BuildWorkflowGroups(CreatorQueueWorkflowItem[] items){
        ArgumentNullException.ThrowIfNull(items);
        var groups=new Dictionary<string,List<CreatorQueueWorkflowItem>>(StringComparer.Ordinal);
        var order=new List<string>();
        foreach(var item in items){
            if(!groups.TryGetValue(item.Collection,out var rows)){
                rows=[];
                groups[item.Collection]=rows;
                order.Add(item.Collection);
            }
            rows.Add(item);
        }
        return order.Select(collection=>{
            var rows=groups[collection];
            var show=rows.Select(x=>x.Show)
                .FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)&&!string.Equals(x,collection,StringComparison.Ordinal))
                ??collection;
            return new CreatorQueueWorkflowGroup(collection,show,rows.Count,
                rows.Count(x=>x.ExecutionSequence!=null),
                rows.Count(x=>x.RemovedSequence!=null),
                rows.Count(x=>x.State==CreatorQueueWorkflowStates.WaitingDownload),
                rows.Count(x=>x.State==CreatorQueueWorkflowStates.WaitingRender),
                rows.Count(x=>x.State==CreatorQueueWorkflowStates.Blocked),
                rows.Count(NeedsWorkflowReview),
                rows.Count(x=>x.State==CreatorQueueWorkflowStates.MetadataWait));
        }).ToArray();
    }
    // Manual archives have no local predecessor. A matching inspection and
    // repair target are required instead. Never grant either path from the other.
    void ObserveHistoricalCandidates(Store db,long account,CreatorDirectory current,NativeQueuePlan plan,
        IReadOnlyDictionary<long,NativeReview> reviews){
        var targets=(Scope is {Continuous:true} permit?db.HistoricalForPreparation(account,current,permit,inspect:false):
            db.HistoricalRepairTargets(account,current,includeParked:true)).ToHashSet();
        if(targets.Count==0)return;
        var now=DateTimeOffset.UtcNow;
        var used=workflowPosts.Concat(db.PreviousForCleanup(account)).Select(p=>p.Sha256)
            .Concat(reviews.Values.Select(r=>r.Digest)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var item in plan.HistoricalEdits.Concat(plan.HistoricalReposts)){
            if(item.HistoricalCandidate is not {} candidate||item.Index is <=850000000 or >=900000000||
                candidate.Target is not {Ready:true} target||target.Uid!=account||!targets.Contains(target)||
                candidate.Inspection is not {Code:"edit_attempt" or "repost_allowed",Cid:>0} proof||
                proof.Identity!=HistoricalRepairEvidence.Key(target)||used.Contains(candidate.Render.OutputHash)||
                item!=candidate.QueueItem(item.Index-850000000)||
                !db.ReceptionRule(target.ShowId,target.Season).Includes(target.Episode))continue;
            var latest=db.HistoricalEvidence(target);
            if(proof.SameDecision(latest,now))eligibleHistory[item]=!latest!.Due(now);
        }
    }
    bool CurrentRevision(CreatorQueueItem item,bool parked=false)=>item.HistoricalCandidate!=null?
        eligibleHistory.TryGetValue(item,out var fresh)&&(fresh||parked):
        item.Revision is not {} revision?!receiptsBySlot.ContainsKey((item.Collection,item.Episode))&&!receivedTitles.Contains(item.Title):
        eligiblePredecessors.GetValueOrDefault(revision.Aid)==revision&&
        item.Collection==revision.Collection.ToString()&&item.Episode==revision.Episode;
    // A scan runs off the UI thread. A new directory observation or a stop may
    // have arrived before its candidates can become visible and selectable.
    CreatorPick WithoutStaleRevisions(CreatorPick pick,NativePost[]? scanned=null){
        var changed=scanned==null?null:workflowPosts.Except(scanned).Concat(scanned.Except(workflowPosts))
            .Select(p=>(p.Collection.ToString(),p.Episode)).ToHashSet();
        bool Valid(CreatorQueueItem item)=>changed?.Contains((item.Collection,item.Episode))!=true&&CurrentRevision(item);
        bool Parked(CreatorQueueItem item)=>changed?.Contains((item.Collection,item.Episode))!=true&&CurrentRevision(item,true);
        if(pick.Choices.All(Valid)&&pick.ParkedChoices.All(Parked)&&
           (pick.Next==null||Valid(pick.Next)))return pick;
        var ready=pick.Choices.Where(Valid).ToArray();
        var parked=pick.ParkedChoices.Where(Parked).ToArray();
        bool replaced=pick.Next!=null&&!Valid(pick.Next);
        var next=replaced?ready.FirstOrDefault():pick.Next;
        return pick with{Next=next,Choices=ready,ParkedChoices=parked,Eligible=ready.Length,
            Kind=!replaced?pick.Kind:next==null?"":next.Revision!=null||next.HistoricalCandidate!=null?"补档":
                pick.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
            Basis=!replaced?pick.Basis:next==null?"原稿或回执已变化，等待核对。":"已跳过状态有变化的稿件，继续处理其他项目。"};
    }
    void WithdrawStaleRevisions(){
        if(closed||ranking!=null||queueEditBusy||workflowPick is not {} displayed||workflowIndex==null)return;
        var valid=WithoutStaleRevisions(displayed);
        if(ReferenceEquals(valid,displayed))return;
        workflowPick=valid;
        ShowManualQueue(valid);
        var previous=Current;
        if(previous==null||CurrentRevision(previous)||IsCurrentTask(previous)||
           !displayed.Choices.Contains(previous))return;
        // Never silently replace a selected manual operation with the next
        // unrelated title. The normal dispatcher picks again on the next scan.
        Current=null;CurrentKind="";
        ClearChoices();
        title.Text=meta.Text="";
        basis.Text="原稿、授权或回执已变化，等待重新排片。";
        Picked?.Invoke(null);
    }
    bool MatchesPredecessor(NativeReview? revision,NativePost post)=>
        revision is {CanSubmitRevision:true}&&MatchesReviewIdentity(revision,post)&&
        eligiblePredecessors.GetValueOrDefault(post.Aid)==revision;
    static bool MatchesReviewIdentity(NativeReview revision,NativePost post)=>
        post.Aid>0&&post.Aid==revision.Aid&&post.Bvid==revision.Bvid&&
        post.Uid==revision.Uid&&post.Collection==revision.Collection&&post.Episode==revision.Episode&&
        post.Title==revision.Title&&post.Stage is "已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核";
    // Keep display filters and the read-only queue snapshot on the same
    // state codes, even while the grid is showing localized descriptions.
    (string State,string Stage) PlanStatus(PlanRow row){
        if(row.Projected||row.ReceiptOnly||row.ScheduleOnly)return (row.State,row.Stage);
        if(row.Stage is "历史稿待复核" or "原稿待复核")return (CreatorQueueWorkflowStates.Blocked,row.Stage);
        if(row.Stage=="未提交，待复核")return (CreatorQueueWorkflowStates.Unknown,row.Stage);
        if(row.Stage=="传输中")return (CreatorQueueWorkflowStates.Transmitting,"upload");
        if(row.Stage=="提交待核")return (CreatorQueueWorkflowStates.AwaitingReceipt,"receipt");
        if(row.Stage=="已受理")return (CreatorQueueWorkflowStates.AwaitingReceipt,"review");
        if(row.Stage is "入集待核" or "等待排序" or "排序待核")return (CreatorQueueWorkflowStates.Membership,row.Stage);
        if(row.Stage=="已公开入集并核序")return (CreatorQueueWorkflowStates.Completed,"membershipVerified");
        if(row.Stage==SeriesStage){
            bool active=RenderingSeries is {} job&&job.Item.Collection==row.Collection&&job.Item.Episode==row.Episode;
            return active?(CreatorQueueWorkflowStates.Rendering,"gpuRender"):(CreatorQueueWorkflowStates.WaitingRender,SeriesStage);
        }
        if(row.Sequence is >0)return (CreatorQueueWorkflowStates.Ready,CutsAtSubmission(row.Item)?SingleSplitStage:"ready");
        if(row.RemovedSequence is >0)return (CreatorQueueWorkflowStates.Parked,"removedFromQueue");
        const string unseen=CreatorQueueWorkflowStates.NotObserved;
        if(row.Item.Upload=="uploading")return (CreatorQueueWorkflowStates.Transmitting,unseen);
        if(row.Item.HasReceipt||row.Item.Upload is "submitted" or "done")return (CreatorQueueWorkflowStates.AwaitingReceipt,unseen);
        if(row.Item.Review||row.Item.Render=="blocked"||!row.Item.Enabled)return (CreatorQueueWorkflowStates.Blocked,unseen);
        if(row.Item.Render!="done")return (string.IsNullOrWhiteSpace(row.Item.File)?CreatorQueueWorkflowStates.WaitingDownload:
            CreatorQueueWorkflowStates.WaitingRender,unseen);
        return (row.Reason.Length>0?CreatorQueueWorkflowStates.Blocked:CreatorQueueWorkflowStates.Unknown,unseen);
    }
    internal void PublishWorkflowSnapshot()=>ProjectWorkflowSnapshot(false);
    void ProjectWorkflowSnapshot(bool duringReload){
        var now=DateTimeOffset.UtcNow;
        if(recheckSnapshot is {} retained&&!closed){
            Volatile.Write(ref workflowSnapshot,DuringRefresh(retained) with{CapturedAt=now,IsRanking=ranking!=null,
                RankingFailed=RankingFailed,State=RankingFailed?"排片失败，已保留上次完整计划":retained.State,
                CurrentReason=RankingFailed?summary.Text:retained.CurrentReason});
            return;
        }
        var available=NativePlan!=null&&workflowIndex!=null&&!RankingFailed;
        bool currentDirectory=available&&directory!=null&&NativeRepairPlan.Complete(directory);
        var empty=CreatorQueueWorkflowSnapshot.Empty with{
            CapturedAt=now,DirectoryCapturedAt=directory?.Captured,AccountUid=uid>0?uid:null,
            AccountSynchronized=currentDirectory,Available=false,IsRanking=ranking!=null,RankingFailed=RankingFailed,
            State=closed?"工作台已关闭":ranking!=null?"正在排片":RankingFailed?"排片失败":
                directory==null?"未同步":"账号目录已同步",
            PriorityMode=Priority.ToString(),PriorityLabel=priority.SelectedItem?.ToString()??"常规顺序",
            EpisodeOrder=Ascending?"同番按集号升序":"同番最新集优先",CurrentKind=CurrentKind,CurrentEpisode=Current?.Episode,
            CurrentCollection=Current?.Collection,CurrentReason=RankingFailed?summary.Text:queueEditBusy?"正在保存队列顺序":basis.Text,
            Groups=[],Items=[]
        };
        if(!available){Volatile.Write(ref workflowSnapshot,empty);return;}

        // Refresh the small status maps from the current in-memory directory
        // before projecting posts. This keeps the monitor consistent after a
        // targeted receipt read without rebuilding the whole upload plan.
        workflowOnlineStates=[];
        Dictionary<long,NativeReview> reviews=[];
        if(uid>0){
            try{
                using var reviewDb=new Store(RuntimePaths.Database);
                reviews=reviewDb.NativeReviews(uid).ToDictionary(x=>x.Aid);
                ObserveReceiptDetails(reviewDb,uid,reviews,currentDirectory);
            }catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or
                Microsoft.Data.Sqlite.SqliteException or System.Text.Json.JsonException or FormatException){
                if(duringReload)throw;
                // The journal error path itself publishes a snapshot while
                // disarming. Never let projection failure interrupt shutdown
                // or expose controls based on a previous receipt.
                workflowReviewActions=[];workflowOnlineStates=[];
                workflowMissing=[];workflowRights=[];workflowRefusals=[];workflowDirectoryIssues=[];eligiblePredecessors=[];eligibleHistory.Clear();
                Volatile.Write(ref workflowSnapshot,empty with{
                    AccountSynchronized=false,RankingFailed=true,State="本机回执暂不可读",
                    CurrentKind="",CurrentEpisode=null,CurrentCollection=null,CurrentReason="回执未核实，暂停执行和名单修改。"});
                return;
            }
        }
        if(currentDirectory)WithdrawStaleRevisions();
        var candidates=workflowIndex!.Items.Where(i=>i.Revision!=null).ToDictionary(i=>i.Index,i=>i.Revision!);

        var rows=new Dictionary<(string Collection,int Episode),CreatorQueueWorkflowItem>();
        foreach(var sourceRow in visiblePlanRows){
            var row=sourceRow;
            var item=row.Item;
            if((row.Sequence>0||row.RemovedSequence>0)&&item.HistoricalCandidate!=null&&!CurrentRevision(item,row.RemovedSequence>0))
                row=row with{State="原稿待复核",Stage="历史稿待复核",Sequence=null,RemovedSequence=null,Enabled=false,Review=true,
                    Reason="历史稿件或编辑条件已变化，请重新核对。"};
            var (state,stage)=PlanStatus(row);
            var reason=row.Stage=="未提交，待复核"?UncertainPostReason:
                state is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked or CreatorQueueWorkflowStates.Completed?"":row.Reason;
            var source=string.IsNullOrWhiteSpace(row.Source)?Leaf(item.Fresh?.Local?.Raw.Path):row.Source;
            rows[(row.Collection,row.Episode)]=new(item.Index,DisplayShow(row.Collection,row.Show),row.Episode,row.Collection,row.Title,state,stage,
                row.Sequence,row.RemovedSequence,row.PriorityReason,reason,source,Leaf(row.File),row.Render,row.Upload,
                row.Enabled,row.HasReceipt,row.Review||row.Stage=="未提交，待复核",row.Active&&row.Stage!="传输中"||IsCurrentTask(item));
        }
        foreach(var pending in NativePlan!.Pending){
            var key=(pending.Collection.ToString(),pending.Raw.Episode);
            if(rows.TryGetValue(key,out var current)&&current.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked)continue;
            var item=current??new CreatorQueueWorkflowItem(0,DisplayShow(key.Item1,pending.Name),pending.Raw.Episode,key.Item1,pending.Title,
                CreatorQueueWorkflowStates.WaitingRender,"已排片待出片",null,null,"",
                "",Leaf(pending.Raw.Path),Leaf(pending.Output),"pending","pending",true,false,false,false);
            rows[key]=item with{State=CreatorQueueWorkflowStates.WaitingRender,Stage="已排片待出片",
                BlockingReason="已找到原片，成片尚未就绪。",
                SourceFileName=Leaf(pending.Raw.Path),OutputFileName=Leaf(pending.Output),RenderState="pending",
                UploadState="pending"};
        }
        if(localActivity is {} activeLocal){
            var key=(activeLocal.Collection,activeLocal.Episode);
            rows.TryGetValue(key,out var current);
            rows[key]=current is null?activeLocal:current with{
                State=activeLocal.State,Stage=activeLocal.Stage,BlockingReason=activeLocal.BlockingReason,
                SourceFileName=activeLocal.SourceFileName,OutputFileName=activeLocal.OutputFileName,
                RenderState=activeLocal.RenderState,Active=true
            };
        }
        foreach(var hold in NativePlan.Holds){
            var key=(hold.Collection,hold.Episode);
            if(rows.TryGetValue(key,out var current)&&current.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked)continue;
            var item=current??new CreatorQueueWorkflowItem(0,DisplayShow(hold.Collection,hold.Show),hold.Episode,hold.Collection,
                hold.Show+" 第"+hold.Episode+"集",CreatorQueueWorkflowStates.Blocked,hold.Stage,null,null,"",
                hold.Reason,hold.SourceFileName,"","","pending",false,false,true,false);
            bool protectedEpisode=hold.Stage is "权利限制" or "平台限制" or "本集停投" or "原片重复";
            rows[key]=item with{State=CreatorQueueWorkflowStates.Blocked,Stage=hold.Stage,BlockingReason=hold.Reason,
                RenderState=protectedEpisode?hold.Stage:item.RenderState,UploadState=protectedEpisode?hold.Stage:item.UploadState,
                SourceFileName=hold.SourceFileName,Review=true};
        }
        foreach(var notice in NativePlan.Notices){
            var key=(notice.Collection,0);
            rows[key]=new(rows.GetValueOrDefault(key)?.Index??0,DisplayShow(notice.Collection,notice.Show),0,notice.Collection,notice.Show,CreatorQueueWorkflowStates.MetadataWait,
                "metadata",null,null,"",notice.Reason,"","","unknown","pending",false,false,true,false);
        }
        foreach(var post in workflowPosts){
            var key=(post.Collection.ToString(),post.Episode);
            var mapped=ObservedPostWorkflowState(post);
            bool uncertain=post.Stage=="未提交，待复核";
            rows.TryGetValue(key,out var current);
            if(current is {State:CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked}&&
               candidates.TryGetValue(current.Index,out var draft)&&MatchesPredecessor(draft,post))continue;
            rows[key]=current is null?new(0,DisplayShow(key.Item1,"",post.Title),post.Episode,key.Item1,post.Title,mapped.State,mapped.Stage,
                null,null,"",mapped.Reason.Length>0?mapped.Reason:uncertain?UncertainPostReason:"","","",CreatorQueueWorkflowStates.NotObserved,mapped.Stage,false,true,uncertain||mapped.State==CreatorQueueWorkflowStates.Blocked,
                post.Stage=="传输中"):
                current with{Title=post.Title,State=mapped.State,Stage=mapped.Stage,UploadState=mapped.Stage,
                    ExecutionSequence=null,RemovedSequence=null,Enabled=false,HasReceipt=true,ControlKey=null,
                    Review=uncertain||mapped.State==CreatorQueueWorkflowStates.Blocked||current.Review,
                    BlockingReason=mapped.State==CreatorQueueWorkflowStates.Completed?"":mapped.Reason.Length>0?mapped.Reason:uncertain?UncertainPostReason:current.BlockingReason,
                    // The transfer flag comes from this receipt, not the
                    // earlier upload placeholder captured during ranking.
                    Active=post.Stage=="传输中"||current.Active};
        }
        ProjectEdits(rows,reviews);
        var items=rows.Values.OrderBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Episode)
            .ThenBy(x=>x.Collection,StringComparer.Ordinal).ToArray();
        var groups=BuildWorkflowGroups(items);
        var activePost=workflowPosts.FirstOrDefault(x=>x.Stage=="传输中");
        var snapshot=empty with{
            Available=true,State=queueEditBusy?"正在保存队列顺序":directory==null?"本机计划已载入，账号目录未同步":"账号目录与完整计划已同步",
            CurrentKind=activePost==null?CurrentKind:"传输中",CurrentEpisode=activePost?.Episode??Current?.Episode,
            CurrentCollection=activePost?.Collection.ToString()??Current?.Collection,
            CurrentReason=queueEditBusy?"正在保存队列顺序":basis.Text,
            TotalCount=items.Length,GroupCount=groups.Length,ExecutableCount=items.Count(x=>x.ExecutionSequence!=null),
            RemovedCount=items.Count(x=>x.RemovedSequence!=null),
            WaitingDownloadCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.WaitingDownload),
            WaitingRenderCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.WaitingRender),
            HeldCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.Blocked),
            NeedsReviewCount=items.Count(NeedsWorkflowReview),
            MetadataWaitCount=items.Count(x=>x.State==CreatorQueueWorkflowStates.MetadataWait),
            LocalFileCount=items.Count(x=>x.SourceFileName.Length>0||x.OutputFileName.Length>0),
            OccupiedCount=NativePlan.Occupied,NativeHeldCount=NativePlan.Held,Groups=groups,Items=items
        };
        // The dispatchable count can change without a new disk scan, for
        // instance when a priority is cancelled or an upload is claimed.
        // Never overwrite a newer receipt or a manual-selection message.
        if(currentDirectory&&planSummaryPrefix is {} prefix&&summary.Text.StartsWith(prefix,StringComparison.Ordinal))
            summary.Text=prefix+$"  ·  计划项目 {snapshot.TotalCount} 项  ·  当前可领 {snapshot.ExecutableCount} 项";
        Volatile.Write(ref workflowSnapshot,directory!=null&&!currentDirectory?AwaitDirectory(snapshot):snapshot);
    }
    internal void SetLocalActivity(LocalQueueEntry task,string state,string stage,string reason=""){
        ArgumentNullException.ThrowIfNull(task);
        localActivity=new(0,task.Name,task.Raw.Episode,task.Collection.ToString(),task.Title,state,stage,
            null,null,"",reason,Leaf(task.Raw.Path),Leaf(task.Output),state,"pending",true,false,false,true);
        PublishWorkflowSnapshot();
    }
    internal void ClearLocalActivity(LocalQueueEntry task){
        if(localActivity is not {} active||active.Collection!=task.Collection.ToString()||active.Episode!=task.Raw.Episode)return;
        localActivity=null;
        PublishWorkflowSnapshot();
    }
    string QueueEditBlock()=>closed?"工作台已关闭。":ranking!=null||queueEditBusy?"正在重排，请稍后。":
        !IsEnabled?"工作台当前不可编辑。":
        uid<=0||directory==null||!NativeRepairPlan.CurrentTimestamp(directory.Captured,DateTimeOffset.UtcNow)||
        Volatile.Read(ref workflowSnapshot) is {Available:true,AccountSynchronized:false}?
            "请先同步当前账号目录。":!File.Exists(RuntimePaths.Database)?"本机账号资料库不可用。":"";
    void UpdateQueueEditControls(){
        UpdateViewedChoice();
        RefreshPriorityControls();
        var selected=(uploadRows.SelectedItem as QueueRow)?.Item;
        string block=QueueEditBlock();
        int at=uploadRows.SelectedIndex;
        bool enabled=block.Length==0&&selected!=null&&!IsCurrentTask(selected);
        bool Movable(int n)=>enabled&&n>=0&&n<uploadRows.Items.Count&&
            uploadRows.Items[n] is QueueRow row&&!IsCurrentTask(row.Item)&&uploadOrder.Rank(selected!)==uploadOrder.Rank(row.Item);
        removeFromQueue.IsEnabled=enabled;
        restoreAutomatic.IsEnabled=block.Length==0&&workflowPick!=null&&manualSnapshot?.Any(r=>!r.Removed)==true;
        moveUp.IsEnabled=Movable(at-1);
        moveDown.IsEnabled=Movable(at+1);
        restoreToQueue.IsEnabled=block.Length==0&&parkedRows.SelectedItem is QueueRow parked&&!IsCurrentTask(parked.Item);
        if(selected!=null&&IsCurrentTask(selected))queueEditHint.Text="当前领取或传输中的集固定不动；其他待上传项目可以调整。";
    }
    async Task ReorderSelected(int delta){
        if(QueueEditBlock().Length>0||uploadRows.SelectedItem is not QueueRow selected)return;
        var rows=uploadRows.Items.Cast<QueueRow>().ToList();int at=rows.FindIndex(x=>x.Item.Collection==selected.Item.Collection&&x.Item.Episode==selected.Item.Episode);
        int next=at+delta;if(at<0||next<0||next>=rows.Count)return;
        var result=await MoveQueueItemAsync(CreatorQueueControlKey.For(selected.Item.Collection,selected.Item.Episode),
            CreatorQueueControlKey.For(rows[next].Item.Collection,rows[next].Item.Episode),delta);
        if(result.Ok&&next<visibleQueueRows.Length&&ReferenceEquals(visibleQueueRows[next].Item,selected.Item)){
            uploadRows.SelectedIndex=next;
            uploadRows.ScrollIntoView(visibleQueueRows[next]);
        }
    }
    async Task ChangeQueueState(bool restore){
        var row=(restore?parkedRows.SelectedItem:uploadRows.SelectedItem) as QueueRow;
        if(row==null)return;
        await ChangeQueueItemStateAsync(CreatorQueueControlKey.For(row.Item.Collection,row.Item.Episode),restore);
    }
    internal async Task<CreatorQueueControlResult> MoveQueueItemAsync(string itemKey,string neighborKey,int direction){
        string block=QueueEditBlock();
        if(block.Length>0)return new(false,"blocked",block);
        if(direction is not (-1 or 1)||!CreatorQueueControlKey.IsValid(itemKey)||!CreatorQueueControlKey.IsValid(neighborKey)||itemKey==neighborKey)
            return new(false,"invalid","队列项目或移动方向无效。");
        var rows=uploadRows.Items.Cast<QueueRow>().ToList();
        int at=rows.FindIndex(x=>CreatorQueueControlKey.For(x.Item.Collection,x.Item.Episode)==itemKey);
        int neighbor=at+direction;
        if(at<0||neighbor<0||neighbor>=rows.Count||CreatorQueueControlKey.For(rows[neighbor].Item.Collection,rows[neighbor].Item.Episode)!=neighborKey)
            return new(false,"stale","队列顺序已变化，请重新读取后再移动。");
        if(uploadOrder.Rank(rows[at].Item)!=uploadOrder.Rank(rows[neighbor].Item))
            return new(false,"blocked","两个项目的优先级不同。请先取消优先，或把目标集设为优先。");
        if(IsCurrentTask(rows[at].Item)||IsCurrentTask(rows[neighbor].Item))
            return new(false,"active","当前领取或传输中的集固定不动；请调整其他未开始项目。");
        (rows[at],rows[neighbor])=(rows[neighbor],rows[at]);
        return await SaveQueueOrder(rows);
    }
    internal Task<CreatorQueueControlResult> ChangeQueueItemStateAsync(string itemKey,bool restore){
        string block=QueueEditBlock();
        if(block.Length>0)return Task.FromResult(new CreatorQueueControlResult(false,"blocked",block));
        if(!CreatorQueueControlKey.IsValid(itemKey))return Task.FromResult(new CreatorQueueControlResult(false,"invalid","队列项目无效。"));
        var source=restore?parkedRows.Items.Cast<QueueRow>().ToList():uploadRows.Items.Cast<QueueRow>().ToList();
        var row=source.SingleOrDefault(x=>CreatorQueueControlKey.For(x.Item.Collection,x.Item.Episode)==itemKey);
        if(row==null)return Task.FromResult(new CreatorQueueControlResult(false,"stale",restore?"此项目已在上传顺序中或已不在暂缓名单。":"此项目不在当前上传顺序中；请重新读取队列。"));
        if(IsCurrentTask(row.Item))return Task.FromResult(new CreatorQueueControlResult(false,"active","当前领取或传输中的集固定不动；请调整其他未开始项目。"));
        queueEditBusy=true;UpdateQueueEditControls();
        PublishWorkflowSnapshot();
        try{
            using var db=new Store(RuntimePaths.Database);
            var pending=uploadRows.Items.Cast<QueueRow>().Where(x=>x!=row).ToList();
            if(restore)pending.Add(row);
            db.SaveManualUploadQueueState(uid,pending.Select(x=>(x.Item.Collection,x.Item.Episode)).ToArray(),
                row.Item.Collection,row.Item.Episode,!restore,row.Item,Scope,directory);
            manualSnapshot=db.ManualUploadQueue(uid);
            ReviewUploadPriorities(db,uploadOrder);
            var parked=parkedRows.Items.Cast<QueueRow>().Where(x=>x!=row).ToList();
            if(!restore)parked.Add(row);
            visibleQueueRows=Numbered(pending);visibleParkedRows=Numbered(parked);
            uploadRows.ItemsSource=visibleQueueRows;parkedRows.ItemsSource=visibleParkedRows;
            ApplyQueueEdit();
            queueEditHint.Text=$"已保存 · 待上传 {pending.Count} 项 · 已移出 {parked.Count} 项。已领取的任务保持不变。";
            return Task.FromResult(new CreatorQueueControlResult(true,restore?"restored":"parked",queueEditHint.Text));
        }catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException){
            queueEditHint.Foreground=CreatorVisual.Danger;queueEditHint.Text="名单未更改："+ex.Message;
            return Task.FromResult(new CreatorQueueControlResult(false,"rejected",queueEditHint.Text));
        }finally{queueEditBusy=false;UpdateQueueEditControls();PublishWorkflowSnapshot();}
    }
    internal CreatorQueueControlResult SetPriorityFromCommand(PriorityMode mode){
        if(!Enum.IsDefined(mode))return new(false,"invalid","投稿优先级无效。");
        string block=QueueEditBlock();
        if(block.Length>0)return new(false,"blocked",block);
        if(Scope!=null)return new(false,"running","全流程运行中不能更改投稿优先级；请先停止全流程。");
        if(ConfigurationLocked)return new(false,"locked","当前工作台配置已锁定。");
        try{
            var selected=saved with{Priority=mode};
            using var db=new Store(RuntimePaths.Database);
            var dispatch=db.SetPostingPreferences(selected);
            saved=selected;
            applyingPriority=true;
            try{
                priority.SelectedIndex=mode switch{PriorityMode.Gaps=>1,PriorityMode.Repairs=>2,_=>0};
                episodeOrder.SelectedIndex=selected.Ascending?1:0;
                coverMode.SelectedIndex=(int)selected.Cover;
            }finally{applyingPriority=false;}
            ShowPreferenceState();
            preferenceHint.Foreground=CreatorVisual.Success;
            preferenceHint.Text="投稿优先级已保存到本机；正在按新偏好更新队列。";
            PrioritySaved?.Invoke(dispatch);
            _=Reload();
            return new(true,"saved",preferenceHint.Text);
        }catch(InvalidOperationException ex){return new(false,"blocked",ex.Message);}
        catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException){
            return new(false,"failed","优先级未更改；本机资料库无法保存设置。");
        }
    }
    bool IsCurrentTask(CreatorQueueItem item)=>ObservedTransfer(item)||claimedItem is {} current&&
        item.Collection==current.Collection&&item.Episode==current.Episode||
        TransmittingEdit?.Invoke() is {} edit&&edit.Uid==uid&&edit.Collection.ToString()==item.Collection&&edit.Episode==item.Episode||
        long.TryParse(item.Collection,out long collection)&&Scope?.IsClaiming(collection,item.Episode)==true;
    void ApplyQueueEdit(IReadOnlySet<(string Collection,int Episode)>? pinned=null){
        seriesQueue.ManualOrderChanged();
        if(workflowPick is not {} old)return;
        if(uploadOrder.Any||pinned!=null)SortPendingPriority(pinned);
        var pending=visibleQueueRows.Select(x=>x.Item).ToArray();
        var turn=UploadPriorityTurn.None;
        if(Scope is {Continuous:true} permit){
            turn=BuildTurn(permit,uploadOrder,pending,NativePlan,plannedEdits);
            permit.PriorityTurn=turn;
            seriesQueue.RetainPreparation(permit,pending);
        }
        var now=DateTimeOffset.UtcNow;
        bool Free(CreatorQueueItem item)=>turn.Allows(item)&&!seriesQueue.Waiting(item)&&!IsCurrentTask(item)&&
            (Scope is not {Continuous:true} scope||DispatchReady(scope,item,now))&&
            pinned?.Contains((item.Collection,item.Episode))!=true;
        var available=pending.Where(Free).ToArray();
        var next=claimedItem??(manualSelection&&Current!=null&&available.Contains(Current)?Current:
            Scope is {Continuous:true}?LaneHead(seriesQueue,available,turn):available.FirstOrDefault());
        var kind=next==null?"":next.Revision!=null?"补档":old.KindsByIndex.GetValueOrDefault(next.Index,"新增");
        var pick=old with{Choices=pending,ParkedChoices=visibleParkedRows.Select(x=>x.Item).ToArray(),
            Eligible=available.Length,Next=next,Kind=kind};
        pick=WithOrderReasons(pick,pending,pick.ParkedChoices,false);
        workflowPick=pick;
        RefreshPlanRows();
        if(claimedItem!=null)return;
        bool manual=manualSelection&&next!=null;
        ClearChoices();
        manualSelection=manual;
        ShowChoices(pick,manual);
        title.Text=choices.Visibility==Visibility.Visible?"":next?.Title??"";
        basis.Text=next==null?turn.Active?PriorityWaitReason(PriorityRecheckAt,PriorityLocalRetryAt,turn):"当前没有待投项目。":
            pick.PriorityReasonsByIndex.GetValueOrDefault(next.Index,"按已保存顺序投稿");
        if(ReferenceEquals(Current,next))return;
        Current=next;
        CurrentKind=kind;
        ShowOrderDetails();
        meta.Text=next==null?"":$"第 {next.Episode} 集  ·  {kind}"+(next.Fresh?.Caption is {Length:>0} caption?$"  ·  {caption}":"");
        Picked?.Invoke(next);
    }
    Task<CreatorQueueControlResult> SaveQueueOrder(List<QueueRow> rows){
        queueEditBusy=true;UpdateQueueEditControls();
        PublishWorkflowSnapshot();
        try{
            using var db=new Store(RuntimePaths.Database);
            var previous=uploadRows.Items.Cast<QueueRow>().Select(x=>x.Item).ToArray();
            db.ReorderManualUploadQueue(uid,rows.Select(x=>(x.Item.Collection,x.Item.Episode)).ToArray(),previous,Scope,directory);
            manualSnapshot=db.ManualUploadQueue(uid);
            visibleQueueRows=Numbered(rows);uploadRows.ItemsSource=visibleQueueRows;
            ApplyQueueEdit();queueEditHint.Text="顺序已保存，下次领取任务时生效；当前任务保持不变。";
            return Task.FromResult(new CreatorQueueControlResult(true,"moved",queueEditHint.Text));
        }catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException){
            queueEditHint.Foreground=CreatorVisual.Danger;queueEditHint.Text="顺序未更改："+ex.Message;
            return Task.FromResult(new CreatorQueueControlResult(false,"rejected",queueEditHint.Text));
        }finally{queueEditBusy=false;UpdateQueueEditControls();PublishWorkflowSnapshot();}
    }
}
