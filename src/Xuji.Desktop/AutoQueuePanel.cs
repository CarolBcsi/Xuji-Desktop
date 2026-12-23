using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class AutoQueuePanel : UserControl {
    public event Action<CreatorQueueItem?>? Picked;
    public CreatorQueueItem? Current { get; private set; }
    NativeAutoSlot? scope;
    internal NativeAutoSlot? Scope {
        get=>scope;
        set{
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
    internal LocalQueueEntry? NextLocal=>NativePlan?.Next(Priority,Ascending,Scope);
    internal readonly Button PrepareLocal=new(){Name="PrepareLocal",Visibility=Visibility.Collapsed,
        Content="仅出片，不投稿",Padding=new Thickness(10,5,10,5),HorizontalAlignment=HorizontalAlignment.Left};
    readonly TextBlock upcoming=Note("LocalNext"),list=Note("LocalQueueList");
    readonly Expander files=new(){Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,4)};
    readonly DataGrid uploadRows=new(){Name="AutomaticUploadOrder",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,SelectionUnit=DataGridSelectionUnit.FullRow,Height=185,Margin=new(0,5,0,3),
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly DataGrid parkedRows=new(){Name="RemovedUploadOrder",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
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
    sealed record QueueRow(CreatorQueueItem Item,string Show,int Episode,string BangumiCollection,string File);
    sealed record PlanRow(CreatorQueueItem Item,int Index,string Show,int Episode,string Collection,string Title,
        string State,string Stage,int? Sequence,int? RemovedSequence,string Reason,string PriorityReason,
        string Source,string File,string Render,string Upload,bool Enabled,bool HasReceipt,bool Review,bool Active);
    PlanRow[] visiblePlanRows=[];
    QueueRow[] visibleQueueRows=[],visibleParkedRows=[];
    CreatorQueueIndex? workflowIndex;
    CreatorPick? workflowPick;
    NativePost[] workflowPosts=[];
    CreatorQueueWorkflowItem? localActivity;
    CreatorQueueWorkflowSnapshot? recheckSnapshot;
    internal CreatorQueueWorkflowItem? LocalActivitySnapshot=>localActivity;
    CreatorQueueWorkflowSnapshot workflowSnapshot=CreatorQueueWorkflowSnapshot.Empty;
    public CreatorQueueWorkflowSnapshot WorkflowSnapshot=>GetWorkflowSnapshot(0,CreatorQueueWorkflowSnapshot.MaxPageSize,0,CreatorQueueWorkflowSnapshot.MaxPageSize);
    internal CreatorQueueWorkflowSnapshot GetWorkflowSnapshot(int itemOffset,int itemLimit,int groupOffset,int groupLimit){
        var snapshot=Volatile.Read(ref workflowSnapshot);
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
    bool queueEditBusy,applyingPriority;
    internal bool ConfigurationLocked {get;set;}
    internal void UpdateLiveControls(){
        bool editable=!ConfigurationLocked&&ranking==null;
        refresh.IsEnabled=priority.IsEnabled=episodeOrder.IsEnabled=coverMode.IsEnabled=
            chooseEpisode.IsEnabled=PrepareLocal.IsEnabled=editable;
        savePreferences.IsEnabled=editable&&saved!=SelectedPreferences;
        UpdateQueueEditControls();
    }
    void ResetLocal(){
        recheckSnapshot=null;
        ClearChoices();
        NativePlan=null;upcoming.Text=list.Text="";
        Current=null;CurrentKind="";RankingFailed=false;
        title.Text=meta.Text=basis.Text=excluded.Text="";
        PrepareLocal.Visibility=files.Visibility=Visibility.Collapsed;
        visiblePlanRows=[];visibleQueueRows=[];visibleParkedRows=[];
        workflowIndex=null;workflowPick=null;workflowPosts=[];localActivity=null;
        planRows.ItemsSource=uploadRows.ItemsSource=parkedRows.ItemsSource=null;
        planRows.Visibility=manualQueuePanel.Visibility=Visibility.Collapsed;
        PublishWorkflowSnapshot();
    }
    internal bool RankingFailed {get;private set;}
    internal string CurrentKind {get;private set;}="";
    internal bool Ascending=>episodeOrder.SelectedIndex==1;
    internal PriorityMode Priority=>priority.SelectedIndex switch{1=>PriorityMode.Gaps,2=>PriorityMode.Repairs,_=>PriorityMode.Normal};
    internal void ChoosePriority(PriorityMode mode){
        saved=saved with{Priority=mode};
        priority.SelectedIndex=mode switch{PriorityMode.Gaps=>1,PriorityMode.Repairs=>2,_=>0};
        ShowPreferenceState();
    }
    internal event Action<DispatchSettings>? PrioritySaved;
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
    void RetainPlanForRecheck(CreatorQueueWorkflowSnapshot previous,PlanRow[] previousRows,QueueRow[] previousParked){
        if(closed||uid<=0||!previous.Available||previous.AccountUid!=uid)return;
        const string reason="账号目录待复核，保留上次计划；复核完成前不能执行或修改上传顺序。";
        static string AppendReason(string existing)=>existing.Contains(reason,StringComparison.Ordinal)?existing:
            existing.Length==0?reason:existing+" · "+reason;
        var items=previous.Items.Select(item=>item with{
            ExecutionSequence=null,ControlKey=null,Active=false,Enabled=false,
            State=item.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Transmitting
                ?CreatorQueueWorkflowStates.Blocked:item.State,
            Stage=item.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Transmitting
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
        planRows.ItemsSource=visiblePlanRows;
        planRows.Visibility=visiblePlanRows.Length==0?Visibility.Collapsed:Visibility.Visible;
        uploadRows.ItemsSource=visibleQueueRows;
        parkedRows.ItemsSource=visibleParkedRows;
        manualQueuePanel.Visibility=Visibility.Visible;
        queueEditHint.Text=summary.Text=reason;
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
        ranking?.Cancel();
        directory=null;Current=null;
        ResetLocal();Picked=null;
    }
    long uid;
    internal void SelectRevision(CreatorQueueItem item){
        ranking?.Cancel();
        ResetLocal();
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
        if(uid!=account)ResetLocal();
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
            if(bindingChoices||Scope!=null||ranking!=null||!IsEnabled||directory==null||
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
        UploadColumns(uploadRows);UploadColumns(parkedRows);
        uploadRows.Columns[0].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
        parkedRows.Columns[0].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
        planRows.Columns.Add(new DataGridTextColumn{Header="作品",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Show)),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        planRows.Columns.Add(new DataGridTextColumn{Header="集",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Episode)),Width=48});
        planRows.Columns.Add(new DataGridTextColumn{Header="投稿序号",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Sequence)),Width=68});
        planRows.Columns.Add(new DataGridTextColumn{Header="移出序号",Binding=new System.Windows.Data.Binding(nameof(PlanRow.RemovedSequence)),Width=68});
        planRows.Columns.Add(new DataGridTextColumn{Header="状态",Binding=new System.Windows.Data.Binding(nameof(PlanRow.State)),Width=105});
        planRows.Columns.Add(new DataGridTextColumn{Header="阶段",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Stage)),Width=88});
        planRows.Columns.Add(new DataGridTextColumn{Header="原因 / 下一步",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Reason)),Width=new DataGridLength(1.25,DataGridLengthUnitType.Star)});
        planRows.Columns.Add(new DataGridTextColumn{Header="优先级依据",Binding=new System.Windows.Data.Binding(nameof(PlanRow.PriorityReason)),Width=150});
        planRows.Columns.Add(new DataGridTextColumn{Header="原片",Binding=new System.Windows.Data.Binding(nameof(PlanRow.Source)),Width=175});
        planRows.Columns.Add(new DataGridTextColumn{Header="成片",Binding=new System.Windows.Data.Binding(nameof(PlanRow.File)),Width=175});
        planRows.IsReadOnly=true;
        planRows.ToolTip="这是当前同步结果识别到的完整计划。只有状态为‘可上传’的项目进入下面的最终上传顺序；其余项目会在条件满足后自动转为可上传。";
        manualQueuePanel.Children.Add(new TextBlock{Text="自动上传顺序 · 根据当前投稿名单、账号目录和本地成片核定。仅影响未开始项目；移出项目保留在下方，之后可恢复。",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold});
        manualQueuePanel.Children.Add(uploadRows);
        manualQueuePanel.Children.Add(new WrapPanel{Children={moveUp,moveDown,removeFromQueue}});
        manualQueuePanel.Children.Add(new TextBlock{Text="已移出（可恢复）",FontWeight=FontWeights.SemiBold,Margin=new(0,5,0,0)});
        manualQueuePanel.Children.Add(parkedRows);
        manualQueuePanel.Children.Add(restoreToQueue);
        manualQueuePanel.Children.Add(queueEditHint);
        Content=new StackPanel{Children={
            CreatorVisual.Heading("\uE8FD","排片与选集",refresh),
            sorting,preferences,preferenceHint,choices,summary,planRows,manualQueuePanel,upcoming,PrepareLocal,files,title,meta,basis,Actions,breakdown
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
        episodeOrder.SelectionChanged+=async (_,_)=>{ShowPreferenceState();if(started||directory!=null)await Reload();};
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
            var (plan,total,pick,report,posts)=await Task.Run(async ()=>{
                if(!File.Exists(RuntimePaths.Database))throw new InvalidDataException("未找到当前追番权限，暂停排片。");
                using var db=new Store(RuntimePaths.Database);
                var receipts=account>0?db.NativePosts(account):[];
                var rebuilt=NativeLibraryQueue.Build(db,batch,account,source.Token);
                if(rebuilt.Pending.Length>0)
                    rebuilt=await rebuilt.PreflightAsync(db.ConfiguredEncoder(),mode,ascending,allowed,source.Token).ConfigureAwait(false);
                var snapshot=rebuilt.Snapshot;
                if(allowed!=null)snapshot=snapshot with{Queue=new(snapshot.Queue.Items.Select(x=>
                    allowed.Includes(x)?x:x with{Enabled=false}).ToArray())};
                var aliases=NativeAlias.Index(db);
                var details=new List<string>();
                var days=db.BangumiEntries().ToDictionary(x=>x.Id,x=>x.Weekday);
                var owners=db.Shows().Where(x=>x.Season!="").ToLookup(x=>x.Season);
                var controls=account>0?db.ManualUploadQueue(account):[];
                var manualOrder=controls.ToDictionary(x=>x.Collection+"/"+x.Episode,x=>x.Position,StringComparer.Ordinal);
                var removed=controls.Where(x=>x.Removed).Select(x=>x.Collection+"/"+x.Episode).ToHashSet(StringComparer.Ordinal);
                var result=CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,
                    DateTimeOffset.Now,gaps,batch,source.Token,(item,plan)=>{
                        if(plan.Action=="已匹配")return;
                        if(plan.Action is "新建候选" or "重建候选" && owners[item.Collection].Count()==1){
                            var subject=db.BangumiFor(owners[item.Collection].Single().Id);
                            plan=CreatorDirectoryPlan.Evaluate(batch!,item,days.GetValueOrDefault(subject??0),aliases.GetValueOrDefault(item.Collection)??[]);
                        }
                        details.Add($"#{item.Index} {item.Show} 第{item.Episode}集 · {plan.Action} {plan.Title}\n{plan.Message}");
                },aliases,receipts,ascending,requested,manualOrder,removed,mode);
                if(result.Next is {} candidate){
                    var latest=snapshot.ApplyLibrary(db).Queue.Items.Single(x=>x.Index==candidate.Index);
                    if(!latest.Enabled||latest.Review)throw new InvalidDataException("排片期间权限发生变化，暂不选片。");
                }
                return (rebuilt,snapshot.Queue,result,details,receipts);
            });
            if(closed||source.IsCancellationRequested)return;
            NativePlan=plan;
            workflowPosts=posts;
            ShowFullPlan(total,pick);
            summary.Text=batch==null?"请在投稿工作台同步账号，按当前名单和下载目录重建队列。":
                $"按 {batch.Captured.ToLocalTime():HH:mm} 账号目录重排  ·  本地 {plan.Files} 集  ·  已有或在途 {plan.Occupied} 集\n"+
                $"待出片 {plan.Pending.Length} 集  ·  需复核 {plan.Held} 集  ·  计划项目 {total.Items.Length} 集  ·  可投 {pick.Eligible} 集";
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
            PublishWorkflowSnapshot();
        }catch(Exception e){
            if(closed||source.IsCancellationRequested)return;
            RankingFailed=true;
            summary.Foreground=CreatorVisual.Danger;
            summary.Text=e switch{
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

    static void UploadColumns(DataGrid grid){
        foreach(var (header,path,width) in new[]{("作品",nameof(QueueRow.Show),2.2),("集",nameof(QueueRow.Episode),.45),
                ("合集",nameof(QueueRow.BangumiCollection),.8),("本地素材",nameof(QueueRow.File),1.3)})
            grid.Columns.Add(new DataGridTextColumn{Header=header,Binding=new System.Windows.Data.Binding(path),
                Width=new DataGridLength(width,DataGridLengthUnitType.Star)});
    }
    QueueRow Display(CreatorQueueItem item)=>new(item,item.Show,item.Episode,item.Collection,Path.GetFileName(item.File));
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
    static bool NeedsWorkflowReview(CreatorQueueWorkflowItem item)=>
        item.Review||item.State is CreatorQueueWorkflowStates.Blocked or CreatorQueueWorkflowStates.Membership;
    const string UncertainPostReason="投稿结果尚未确认，需先复核；不能直接重投。";
    static bool IsObservedPostStage(string stage)=>stage is "传输中" or "提交待核" or "已受理" or
        "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序" or "未提交，待复核";
    void ShowFullPlan(CreatorQueueIndex index,CreatorPick pick){
        workflowIndex=index;workflowPick=pick;
        var ready=pick.Choices.Select((x,n)=>(Key:QueueKey(x.Collection,x.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var parked=pick.ParkedChoices.Select((x,n)=>(Key:QueueKey(x.Collection,x.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var posts=workflowPosts.GroupBy(x=>QueueKey(x.Collection.ToString(),x.Episode),StringComparer.Ordinal)
            .ToDictionary(x=>x.Key,x=>x.OrderByDescending(p=>p.Updated).First(),StringComparer.Ordinal);
        visiblePlanRows=index.Items.Select(item=>{
            var key=QueueKey(item.Collection,item.Episode);
            var sequence=ready.GetValueOrDefault(key);
            var removedSequence=parked.GetValueOrDefault(key);
            var post=posts.GetValueOrDefault(key);
            string state,stage,reason=pick.ExcludedByIndex.GetValueOrDefault(item.Index,"");
            if(post!=null){
                var workflow=PostWorkflowState(post);state=workflow.State;stage=post.Stage;
                reason=post.Stage is "入集待核" or "等待排序" or "排序待核"?"等待合集成员或集数顺序核验":
                    post.Stage=="传输中"?"稿件正在传输":post.Stage=="提交待核"?"等待提交回执核对":
                    post.Stage=="未提交，待复核"?UncertainPostReason:reason;
            }
            else if(sequence>0){state="可上传";stage="就绪";reason="已进入最终上传顺序，可上移、下移或移出";}
            else if(removedSequence>0){state="已移出";stage="暂停";reason="已移出最终上传顺序，可在下方恢复";}
            else if(item.HasReceipt||item.Upload is "submitted" or "done" or "uploading")
            {state="已有回执";stage=CreatorQueueWorkflowStates.NotObserved;reason="账号记录已有投稿或回执；具体平台状态未观察";}
            else if(item.Review||item.Render=="blocked")
            {state="待复核";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"需要先完成复核或解除暂停":reason;}
            else if(!item.Enabled)
            {state="未纳入";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"追踪、下载、投稿开关或唯一映射未满足":reason;}
            else if(item.Render!="done"&&string.IsNullOrWhiteSpace(item.File))
            {state="等待原片";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"本地原片未找到；下载是否已排入或正在执行未观察":reason;}
            else if(item.Render!="done")
            {state="待出片";stage=CreatorQueueWorkflowStates.NotObserved;reason=reason.Length==0?"成片尚未就绪；当前是否正在渲染未观察":reason;}
            else if(reason.Length>0){state="待处理";stage=CreatorQueueWorkflowStates.NotObserved;}
            else{state="待核对";stage=CreatorQueueWorkflowStates.NotObserved;reason="当前项目未进入可执行顺序，未找到具体阶段记录";}
            return new PlanRow(item,item.Index,item.Show,item.Episode,item.Collection,item.Title,state,stage,
                sequence>0?sequence:null,removedSequence>0?removedSequence:null,reason,
                pick.PriorityReasonsByIndex.GetValueOrDefault(item.Index,""),
                Leaf(item.Fresh?.Local?.Raw.Path),Leaf(item.File),item.Render,item.Upload,item.Enabled,
                item.HasReceipt,item.Review||post?.Stage=="未提交，待复核",post?.Stage=="传输中"||Scope!=null&&Current is {} active&&
                    active.Collection==item.Collection&&active.Episode==item.Episode);
        }).ToArray();
        // The account index contains identified inventory and virtual schedule rows.
        // Local work that has not rendered yet, quality/permission holds, and a
        // missing remote schedule are separate plan inputs and must remain visible
        // in this same table. Replace an index row for the same identity when a
        // concrete hold gives a more specific observed reason.
        var extras=new List<PlanRow>();
        var replace=new HashSet<string>(StringComparer.Ordinal);
        if(NativePlan is {} native){
            foreach(var pending in native.Pending){
                var key=QueueKey(pending.Collection.ToString(),pending.Raw.Episode);
                replace.Add(key);
                var synthetic=new CreatorQueueItem(900000000+pending.Raw.Episode,pending.Collection.ToString(),pending.Name,
                    pending.Raw.Episode,pending.Title,pending.Output,"pending","pending",false,false,false,false,null,true,[]);
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,synthetic.Title,
                    "待出片","本地原片",null,null,"成片尚未就绪；当前是否正在渲染未观察",
                    pending.Kind=="缺口"?"缺口优先依据":"常规顺序 · 待出片",Leaf(pending.Raw.Path),Leaf(pending.Output),
                    "pending","pending",true,false,false,false));
            }
            foreach(var hold in native.Holds){
                var key=QueueKey(hold.Collection,hold.Episode);replace.Add(key);
                var synthetic=new CreatorQueueItem(800000000+hold.Episode,hold.Collection,hold.Show,hold.Episode,
                    hold.Show+(hold.Episode>0?$" 第{hold.Episode}集":""),"","pending","pending",false,true,false,false,null,true,[]);
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,synthetic.Title,
                    "待复核",hold.Stage,null,null,hold.Reason,"",hold.SourceFileName,"","pending","pending",
                    false,false,true,false));
            }
            foreach(var notice in native.Notices){
                var key=QueueKey(notice.Collection,0);replace.Add(key);
                var synthetic=new CreatorQueueItem(700000000+extras.Count,notice.Collection,notice.Show,0,notice.Show,
                    "","pending","pending",false,true,false,false,null,true,[]);
                extras.Add(new(synthetic,synthetic.Index,synthetic.Show,0,synthetic.Collection,synthetic.Title,
                    "等待元数据",notice.Stage,null,null,notice.Reason,"","","","unknown","pending",
                    false,false,true,false));
            }
        }
        foreach(var post in workflowPosts){
            var collection=post.Collection.ToString();
            var key=QueueKey(collection,post.Episode);
            replace.Add(key);
            var mapped=PostWorkflowState(post);
            var show=index.Items.FirstOrDefault(x=>x.Collection==collection)?.Show??collection;
            var synthetic=new CreatorQueueItem(600000000+post.Episode,collection,show,post.Episode,
                post.Title,"",post.Stage,post.Stage,false,false,false,false,null,true,[]);
            var reason=post.Stage is "入集待核" or "等待排序" or "排序待核"
                ?"等待合集成员或集数顺序核验":post.Stage=="传输中"?"稿件正在传输":
                post.Stage=="提交待核"?"等待提交回执核对":post.Stage=="未提交，待复核"?UncertainPostReason:
                "账号记录已有投稿或回执";
            extras.Add(new(synthetic,synthetic.Index,synthetic.Show,synthetic.Episode,synthetic.Collection,
                synthetic.Title,mapped.State,post.Stage,null,null,reason,"","","",post.Stage,post.Stage,
                false,true,post.Stage=="未提交，待复核",post.Stage=="传输中"));
        }
        visiblePlanRows=visiblePlanRows.Where(x=>!replace.Contains(QueueKey(x.Collection,x.Episode)))
            .Concat(extras).OrderBy(x=>x.Show,StringComparer.Ordinal).ThenBy(x=>x.Episode).ToArray();
        RefreshPlanRows();
    }
    void RefreshPlanRows(){
        var ready=visibleQueueRows.Select((row,n)=>(Key:QueueKey(row.Item.Collection,row.Item.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        var parked=visibleParkedRows.Select((row,n)=>(Key:QueueKey(row.Item.Collection,row.Item.Episode),Sequence:n+1))
            .ToDictionary(x=>x.Key,x=>x.Sequence,StringComparer.Ordinal);
        visiblePlanRows=visiblePlanRows.Select(row=>{
            var key=QueueKey(row.Collection,row.Episode);
            if(IsObservedPostStage(row.Stage))return row with{Sequence=null,RemovedSequence=null};
            if(ready.TryGetValue(key,out int sequence))return row with{State="可上传",Stage="就绪",Sequence=sequence,
                RemovedSequence=null,Reason="已进入最终上传顺序，可上移、下移或移出"};
            if(parked.TryGetValue(key,out int removed))return row with{State="已移出",Stage="暂停",Sequence=null,
                RemovedSequence=removed,Reason="已移出最终上传顺序，可在下方恢复"};
            return row with{Sequence=ready.GetValueOrDefault(key)>0?ready.GetValueOrDefault(key):null,
                RemovedSequence=parked.GetValueOrDefault(key)>0?parked.GetValueOrDefault(key):null};
        }).ToArray();
        planRows.ItemsSource=visiblePlanRows;
        planRows.Visibility=visiblePlanRows.Length==0?Visibility.Collapsed:Visibility.Visible;
    }

    void ShowManualQueue(CreatorPick pick){
        manualQueuePanel.Visibility=Visibility.Visible;
        visibleQueueRows=pick.Choices.Select(Display).ToArray();
        visibleParkedRows=pick.ParkedChoices.Select(Display).ToArray();
        uploadRows.ItemsSource=visibleQueueRows;
        parkedRows.ItemsSource=visibleParkedRows;
        queueEditHint.Text=pick.Choices.Length==0&&pick.ParkedChoices.Length==0
            ?"目前没有符合当前名单和本机成片条件的待上传项目。已停投、未绑定或已投稿项目不会出现在这里。"
            :$"待上传 {pick.Choices.Length} 项 · 已移出 {pick.ParkedChoices.Length} 项。自动选择将遵循此顺序；新加入名单的本地项目排在已保存顺序之后。";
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
    void PublishWorkflowSnapshot(){
        var now=DateTimeOffset.UtcNow;
        if(recheckSnapshot is {} retained&&!closed){
            Volatile.Write(ref workflowSnapshot,retained with{CapturedAt=now,IsRanking=ranking!=null,
                RankingFailed=RankingFailed,State=RankingFailed?"排片失败，已保留上次完整计划":retained.State,
                CurrentReason=RankingFailed?summary.Text:retained.CurrentReason});
            return;
        }
        var available=NativePlan!=null&&workflowIndex!=null&&!RankingFailed;
        var empty=CreatorQueueWorkflowSnapshot.Empty with{
            CapturedAt=now,DirectoryCapturedAt=directory?.Captured,AccountUid=uid>0?uid:null,
            AccountSynchronized=directory!=null,Available=false,IsRanking=ranking!=null,RankingFailed=RankingFailed,
            State=closed?"工作台已关闭":ranking!=null?"正在排片":RankingFailed?"排片失败":
                directory==null?"未同步":"账号目录已同步",
            PriorityMode=Priority.ToString(),PriorityLabel=priority.SelectedItem?.ToString()??"常规顺序",
            EpisodeOrder=Ascending?"同番按集号升序":"同番最新集优先",CurrentKind=CurrentKind,CurrentEpisode=Current?.Episode,
            CurrentCollection=Current?.Collection,CurrentReason=queueEditBusy?"正在保存队列顺序":basis.Text,
            Groups=[],Items=[]
        };
        if(!available){Volatile.Write(ref workflowSnapshot,empty);return;}

        var rows=new Dictionary<(string Collection,int Episode),CreatorQueueWorkflowItem>();
        foreach(var row in visiblePlanRows){
            var item=row.Item;
            string state,stage;
            if(row.Stage=="未提交，待复核"){state=CreatorQueueWorkflowStates.Unknown;stage=row.Stage;}
            else if(row.Stage=="传输中"){state=CreatorQueueWorkflowStates.Transmitting;stage="upload";}
            else if(row.Stage=="提交待核"){state=CreatorQueueWorkflowStates.AwaitingReceipt;stage="receipt";}
            else if(row.Stage=="已受理"){state=CreatorQueueWorkflowStates.AwaitingReceipt;stage="review";}
            else if(row.Stage is "入集待核" or "等待排序" or "排序待核")
            {state=CreatorQueueWorkflowStates.Membership;stage=row.Stage;}
            else if(row.Stage=="已公开入集并核序")
            {state=CreatorQueueWorkflowStates.Completed;stage="membershipVerified";}
            else if(row.Sequence is >0){state=CreatorQueueWorkflowStates.Ready;stage="ready";}
            else if(row.RemovedSequence is >0){state=CreatorQueueWorkflowStates.Parked;stage="removedFromQueue";}
            else if(row.Item.Upload=="uploading"){state=CreatorQueueWorkflowStates.Transmitting;stage=CreatorQueueWorkflowStates.NotObserved;}
            else if(row.Item.HasReceipt||row.Item.Upload is "submitted" or "done")
            {state=CreatorQueueWorkflowStates.AwaitingReceipt;stage=CreatorQueueWorkflowStates.NotObserved;}
            else if(row.Item.Review||row.Item.Render=="blocked"||!row.Item.Enabled)
            {state=CreatorQueueWorkflowStates.Blocked;stage=CreatorQueueWorkflowStates.NotObserved;}
            else if(row.Item.Render!="done"&&string.IsNullOrWhiteSpace(row.Item.File))
            {state=CreatorQueueWorkflowStates.WaitingDownload;stage=CreatorQueueWorkflowStates.NotObserved;}
            else if(row.Item.Render!="done")
            {state=CreatorQueueWorkflowStates.WaitingRender;stage=CreatorQueueWorkflowStates.NotObserved;}
            else if(row.Reason.Length>0)
            {state=CreatorQueueWorkflowStates.Blocked;stage=CreatorQueueWorkflowStates.NotObserved;}
            else{state=CreatorQueueWorkflowStates.Unknown;stage=CreatorQueueWorkflowStates.NotObserved;}
            var reason=row.Stage=="未提交，待复核"?UncertainPostReason:
                state is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked?"":row.Reason;
            var source=string.IsNullOrWhiteSpace(row.Source)?Leaf(item.Fresh?.Local?.Raw.Path):row.Source;
            rows[(row.Collection,row.Episode)]=new(item.Index,row.Show,row.Episode,row.Collection,row.Title,state,stage,
                row.Sequence,row.RemovedSequence,row.PriorityReason,reason,source,Leaf(row.File),row.Render,row.Upload,
                row.Enabled,row.HasReceipt,row.Review||row.Stage=="未提交，待复核",row.Active);
        }
        foreach(var pending in NativePlan!.Pending){
            var key=(pending.Collection.ToString(),pending.Raw.Episode);
            if(rows.TryGetValue(key,out var current)&&current.State is CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Parked)continue;
            var item=current??new CreatorQueueWorkflowItem(0,pending.Name,pending.Raw.Episode,key.Item1,pending.Title,
                CreatorQueueWorkflowStates.WaitingRender,CreatorQueueWorkflowStates.NotObserved,null,null,"",
                "",Leaf(pending.Raw.Path),Leaf(pending.Output),"pending","pending",true,false,false,false);
            rows[key]=item with{State=CreatorQueueWorkflowStates.WaitingRender,Stage=CreatorQueueWorkflowStates.NotObserved,
                BlockingReason="原片已找到，成片尚未就绪；当前是否正在渲染未观察。",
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
            var item=current??new CreatorQueueWorkflowItem(0,hold.Show,hold.Episode,hold.Collection,
                hold.Show+" 第"+hold.Episode+"集",CreatorQueueWorkflowStates.Blocked,hold.Stage,null,null,"",
                hold.Reason,hold.SourceFileName,"","","pending",false,false,true,false);
            rows[key]=item with{State=CreatorQueueWorkflowStates.Blocked,Stage=hold.Stage,BlockingReason=hold.Reason,
                SourceFileName=hold.SourceFileName,Review=true};
        }
        foreach(var notice in NativePlan.Notices){
            var key=(notice.Collection,0);
            rows[key]=new(0,notice.Show,0,notice.Collection,notice.Show,CreatorQueueWorkflowStates.MetadataWait,
                "metadata",null,null,"",notice.Reason,"","","unknown","pending",false,false,true,false);
        }
        foreach(var post in workflowPosts){
            var key=(post.Collection.ToString(),post.Episode);
            var mapped=PostWorkflowState(post);
            bool uncertain=post.Stage=="未提交，待复核",observed=IsObservedPostStage(post.Stage);
            rows.TryGetValue(key,out var current);
            rows[key]=current is null?new(0,key.Item1,post.Episode,key.Item1,post.Title,mapped.State,post.Stage,
                null,null,"",uncertain?UncertainPostReason:"","","",CreatorQueueWorkflowStates.NotObserved,post.Stage,false,true,uncertain,
                post.Stage=="传输中"):
                current with{Title=post.Title,State=mapped.State,Stage=post.Stage,UploadState=post.Stage,
                    ExecutionSequence=observed?null:current.ExecutionSequence,
                    RemovedSequence=observed?null:current.RemovedSequence,Enabled=uncertain?false:current.Enabled,
                    Review=uncertain||current.Review,BlockingReason=uncertain?UncertainPostReason:current.BlockingReason,
                    Active=post.Stage=="传输中"||current.Active};
        }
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
        Volatile.Write(ref workflowSnapshot,snapshot);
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
        uid<=0||directory==null?"请先同步当前账号目录。":!File.Exists(RuntimePaths.Database)?"本机账号资料库不可用。":"";
    void UpdateQueueEditControls(){
        var selected=(uploadRows.SelectedItem as QueueRow)?.Item;
        string block=QueueEditBlock();
        bool active=Scope!=null&&selected!=null&&Current is {} current&&
            selected.Collection==current.Collection&&selected.Episode==current.Episode;
        moveUp.IsEnabled=removeFromQueue.IsEnabled=block.Length==0&&selected!=null&&!active;
        moveDown.IsEnabled=block.Length==0&&selected!=null&&!active;
        restoreToQueue.IsEnabled=block.Length==0&&parkedRows.SelectedItem is QueueRow;
        if(active)queueEditHint.Text="当前领取或传输中的集固定不动；其他待上传项目可以调整。";
    }
    async Task ReorderSelected(int delta){
        if(QueueEditBlock().Length>0||uploadRows.SelectedItem is not QueueRow selected)return;
        var rows=uploadRows.Items.Cast<QueueRow>().ToList();int at=rows.FindIndex(x=>x.Item.Collection==selected.Item.Collection&&x.Item.Episode==selected.Item.Episode);
        int next=at+delta;if(at<0||next<0||next>=rows.Count)return;
        await MoveQueueItemAsync(CreatorQueueControlKey.For(selected.Item.Collection,selected.Item.Episode),
            CreatorQueueControlKey.For(rows[next].Item.Collection,rows[next].Item.Episode),delta);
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
                row.Item.Collection,row.Item.Episode,!restore);
            var parked=parkedRows.Items.Cast<QueueRow>().Where(x=>x!=row).ToList();
            if(!restore)parked.Add(row);
            visibleQueueRows=pending.ToArray();visibleParkedRows=parked.ToArray();
            uploadRows.ItemsSource=visibleQueueRows;parkedRows.ItemsSource=visibleParkedRows;
            RefreshPlanRows();
            queueEditHint.Text="已保存，下次领取任务时生效；当前任务保持不变。";
            PublishWorkflowSnapshot();
            return Task.FromResult(new CreatorQueueControlResult(true,restore?"restored":"parked",queueEditHint.Text));
        }catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException){
            queueEditHint.Foreground=CreatorVisual.Danger;queueEditHint.Text="名单未更改："+ex.Message;
            return Task.FromResult(new CreatorQueueControlResult(false,"rejected",queueEditHint.Text));
        }finally{queueEditBusy=false;UpdateQueueEditControls();}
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
    bool IsCurrentTask(CreatorQueueItem item)=>Scope!=null&&Current is {} current&&
        item.Collection==current.Collection&&item.Episode==current.Episode;
    Task<CreatorQueueControlResult> SaveQueueOrder(List<QueueRow> rows){
        queueEditBusy=true;UpdateQueueEditControls();
        PublishWorkflowSnapshot();
        try{
            using var db=new Store(RuntimePaths.Database);
            var previous=uploadRows.Items.Cast<QueueRow>().Select(x=>(x.Item.Collection,x.Item.Episode)).ToArray();
            db.ReorderManualUploadQueue(uid,rows.Select(x=>(x.Item.Collection,x.Item.Episode)).ToArray(),previous);
            visibleQueueRows=rows.ToArray();uploadRows.ItemsSource=visibleQueueRows;
            RefreshPlanRows();queueEditHint.Text="顺序已保存，下次领取任务时生效；当前任务保持不变。";
            PublishWorkflowSnapshot();
            return Task.FromResult(new CreatorQueueControlResult(true,"moved",queueEditHint.Text));
        }catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException){
            queueEditHint.Foreground=CreatorVisual.Danger;queueEditHint.Text="顺序未更改："+ex.Message;
            return Task.FromResult(new CreatorQueueControlResult(false,"rejected",queueEditHint.Text));
        }finally{queueEditBusy=false;UpdateQueueEditControls();}
    }
}
