using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    readonly Button orderTab=new(){Name="ShowUploadOrder"},parkedTab=new(){Name="ShowRemovedOrder"},
        planTab=new(){Name="ShowFullPlan"};
    readonly StackPanel orderPane=new(),parkedPane=new(),planPane=new();
    readonly TextBlock rowInfo=Note("OrderRowDetails");
    readonly Button setPostingTarget=new(){Name="SelectPostingTarget",Content="切换到这一集",
        Visibility=Visibility.Collapsed,Padding=new Thickness(9,5,9,5),Margin=new Thickness(0,2,0,5),
        HorizontalAlignment=HorizontalAlignment.Left,
        ToolTip="只更换本次投稿目标。重新核对账号、稿件与文件后，仍需另行确认投稿。"};
    CreatorQueueItem? ViewedChoice(){
        if(planPane.Visibility==Visibility.Visible)
            return planRows.SelectedItem is PlanRow {Sequence:>0,Active:false,ScheduleOnly:false,ReceiptOnly:false} row?row.Item:null;
        return orderPane.Visibility==Visibility.Visible?(uploadRows.SelectedItem as QueueRow)?.Item:null;
    }
    bool CanChooseViewed(CreatorQueueItem item)=>
        !closed&&!ConfigurationLocked&&!RankingFailed&&ranking==null&&!queueEditBusy&&Scope==null&&
        !bindingChoices&&IsEnabled&&choices.Visibility==Visibility.Visible&&chooseEpisode.IsEnabled&&
        item!=Current&&!seriesQueue.Waiting(item)&&!IsCurrentTask(item)&&
        !item.HasReceipt&&!item.Review&&item.Enabled&&uid>0&&directory!=null&&
        NativeRepairPlan.CurrentTimestamp(directory.Captured,DateTimeOffset.UtcNow)&&
        Volatile.Read(ref workflowSnapshot) is {Available:true,AccountSynchronized:true,IsRanking:false,RankingFailed:false} snapshot&&
        snapshot.AccountUid==uid&&snapshot.DirectoryCapturedAt==directory.Captured&&
        visibleQueueRows.Any(x=>x.Item==item)&&chooseEpisode.Items.Contains(item);
    void UpdateViewedChoice(){
        var show=ViewedChoice() is {} item&&CanChooseViewed(item);
        setPostingTarget.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        setPostingTarget.IsEnabled=show;
    }
    void SelectViewedChoice(){
        // Use the normal manual picker. It rechecks the identity, digest and
        // permissions, and refuses to substitute a different episode.
        if(ViewedChoice() is not {} item||!CanChooseViewed(item)||QueueEditBlock().Length!=0){
            UpdateViewedChoice();return;
        }
        chooseEpisode.SelectedItem=item;
    }
    string ViewingLabel(CreatorQueueItem item,string collection)=>
        (Current!=null&&item==Current&&Scope==null&&!RankingFailed?"本次投稿目标":"正在查看")+
        (string.IsNullOrWhiteSpace(collection)?"":"  ·  合集 "+collection);
    readonly Button restoreAutomatic=new(){Name="RestoreAutomaticUploadOrder",Content="恢复自动排序",
        Padding=new(9,4,9,4),Margin=new(5,0,0,0),IsEnabled=false,
        ToolTip="清除当前账号的手动顺序，按当前方案排列。已移出、在传和待核项目保持不变。"};
    string OrderScheme=>(priority.SelectedItem?.ToString()??"常规顺序")+" · "+(Ascending?"同番按集号升序":"同番最新集优先");
    CreatorPick WithOrderReasons(CreatorPick pick,CreatorQueueItem[] choices,CreatorQueueItem[] parked,bool preserveResume){
        var manual=(manualSnapshot??[]).Where(r=>!r.Removed).Select(r=>(r.Collection,r.Episode)).ToHashSet();
        var reasons=new Dictionary<int,string>(pick.PriorityReasonsByIndex);
        foreach(var item in choices.Concat(parked)){
            var prior=reasons.GetValueOrDefault(item.Index,"");
            if(preserveResume&&prior.Contains("断点",StringComparison.Ordinal))continue;
            var automatic=item.Revision!=null?OrderScheme+" · 补档 · "+item.Revision.Action:
                pick.AutomaticReasons.GetValueOrDefault(item.Index,OrderScheme+" · "+pick.KindsByIndex.GetValueOrDefault(item.Index,"新增"));
            reasons[item.Index]=PriorityReason(item,(manual.Contains((item.Collection,item.Episode))?"手动排序 · ":"")+automatic);
        }
        return pick with{PriorityReasonsByIndex=reasons};
    }
    internal CreatorQueueControlResult RestoreAutomaticOrder(){
        string block=QueueEditBlock();
        if(block.Length>0)return new(false,"blocked",block);
        if(manualSnapshot is not {} expected||workflowPick is not {} pick)
            return new(false,"stale","请先读取当前账号的上传顺序。");
        queueEditBusy=true;UpdateQueueEditControls();PublishWorkflowSnapshot();
        try{
            var previous=visibleQueueRows;
            using var db=new Store(RuntimePaths.Database);
            var (remaining,pinned)=db.RestoreAutomaticUploadOrder(uid,expected,previous.Select(r=>r.Item).ToArray(),
                Scope,directory,claimedItem,TransmittingEdit?.Invoke());
            manualSnapshot=remaining;
            int cleared=expected.Length-remaining.Length;
            if(cleared==0){
                queueEditHint.Foreground=CreatorVisual.Muted;
                queueEditHint.Text=OrderScheme+"。没有可清除的手动顺序。已移出、在传和待核项目保持不变。";
                return new(true,"automatic",queueEditHint.Text);
            }
            bool Fixed(QueueRow row)=>pinned.Contains((row.Item.Collection,row.Item.Episode))||IsCurrentTask(row.Item);
            var fixedRows=previous.Where(Fixed).ToHashSet();
            var sourceOrder=workflowIndex?.Items.Select((item,n)=>(item.Index,n))
                .GroupBy(x=>x.Index).ToDictionary(g=>g.Key,g=>g.First().n)??[];
            // Use the original candidate order from Pick, including the first
            // occurrence of each series. Mirror MergeRevisions' stable ties.
            var movable=new Queue<QueueRow>(previous.Where(row=>!fixedRows.Contains(row))
                .OrderBy(row=>row.Item.Fresh?.Local?.HeldSplit!=null?0:1)
                .ThenBy(row=>DispatchSettings.Rank(Priority,row.Item.Revision!=null?"补档":
                    pick.KindsByIndex.GetValueOrDefault(row.Item.Index,"新增")))
                .ThenBy(row=>row.Item.Revision==null?0:1)
                .ThenBy(row=>row.Item.Revision==null?pick.AutomaticPositions.GetValueOrDefault(row.Item.Index,int.MaxValue):
                    Ascending?row.Item.Episode:-row.Item.Episode)
                .ThenBy(row=>sourceOrder.GetValueOrDefault(row.Item.Index,int.MaxValue)));
            var selected=uploadRows.SelectedItem as QueueRow;
            visibleQueueRows=Numbered(previous.Select(row=>fixedRows.Contains(row)?row:movable.Dequeue()));
            int changed=visibleQueueRows.Where((row,n)=>row.Item.Index!=previous[n].Item.Index).Count();
            uploadRows.ItemsSource=visibleQueueRows;
            if(selected!=null)uploadRows.SelectedItem=visibleQueueRows.FirstOrDefault(r=>ReferenceEquals(r.Item,selected.Item));
            ApplyQueueEdit(pinned);
            queueEditHint.Foreground=CreatorVisual.Success;
            queueEditHint.Text=$"{OrderScheme}。已清除 {cleared} 项手动排序，{changed} 项顺位变化。已移出、在传和待核项目保持不变。";
            return new(true,"automatic",queueEditHint.Text);
        }catch(Exception ex)when(ex is Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or FormatException){
            queueEditHint.Foreground=CreatorVisual.Danger;
            queueEditHint.Text="无法核对当前账号的上传顺序，请重新读取队列后重试。";
            return new(false,"unavailable",queueEditHint.Text);
        }catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or IOException){
            queueEditHint.Foreground=CreatorVisual.Danger;
            queueEditHint.Text="请重新读取上传顺序。"+ex.Message;
            return new(false,"rejected",queueEditHint.Text);
        }finally{queueEditBusy=false;UpdateQueueEditControls();PublishWorkflowSnapshot();}
    }
    Button? orderView;
    internal void OpenOrdering(){
        if(closed)return;
        orderView=orderTab;
        manualQueuePanel.Visibility=Visibility.Visible;
        ShowOrderView();
        UpdateQueueEditControls();
        Reveal(orderTab);
    }
    internal void FocusPreferences(){
        if(!closed)Reveal(priority);
    }
    void Reveal(FrameworkElement target){
        Dispatcher.InvokeAsync(()=>{
            if(closed)return;
            target.BringIntoView();
            if(target.IsEnabled)target.Focus();
        },System.Windows.Threading.DispatcherPriority.Loaded);
    }
    readonly TextBox findPlan=new(){Name="PlanSearch",MinWidth=96,Padding=new Thickness(6,3,6,3),
        ToolTip="按番名、稿件标题、集号或原因查找，清空后显示全部。"};
    readonly ComboBox planScope=new(){Name="PlanScope",Width=122,Padding=new Thickness(5,3,4,3),
        ItemsSource=new[]{"全部状态","未完成","待下载","待出片","投稿与审核","合集处理中","暂缓或停投","已完成"},SelectedIndex=0};
    readonly TextBlock planResult=new(){Name="PlanMatchCount",Margin=new Thickness(1,3,0,0),TextWrapping=TextWrapping.Wrap};
    PlanRow[] projectedPlan=[];
    void SetPlanView(PlanRow[] display){
        projectedPlan=display;
        FilterPlan();
    }
    void FilterPlan(){
        var query=findPlan.Text.Trim();
        bool Matches(PlanRow r){
            if(query.Length>0&&!(r.Show.Contains(query,StringComparison.CurrentCultureIgnoreCase)||
                r.Title.Contains(query,StringComparison.CurrentCultureIgnoreCase)||r.Collection==query||
                r.Episode.ToString()==query||r.DisplayState.Contains(query,StringComparison.CurrentCultureIgnoreCase)||
                r.Reason.Contains(query,StringComparison.CurrentCultureIgnoreCase)))return false;
            var status=PlanStatus(r).State;
            bool done=status==CreatorQueueWorkflowStates.Completed;
            return planScope.SelectedIndex switch{
                1=>!done,
                2=>status is CreatorQueueWorkflowStates.WaitingDownload or CreatorQueueWorkflowStates.Downloading||r.DisplayState is "等待原片" or "待补查来源" or "补档待下载" or "下载待复查" or "来源暂停",
                3=>status is CreatorQueueWorkflowStates.Rendering or CreatorQueueWorkflowStates.WaitingRender||r.DisplayState is "待出片" or "出片中",
                4=>status is CreatorQueueWorkflowStates.AwaitingReceipt or CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Preparing or CreatorQueueWorkflowStates.Transmitting or CreatorQueueWorkflowStates.Editing||r.Sequence!=null||r.DisplayState=="已有回执",
                5=>status==CreatorQueueWorkflowStates.Membership||r.Stage is "已公开待入集" or "合集待核",
                6=>!done&&(status==CreatorQueueWorkflowStates.Blocked||r.Review||r.DisplayState.Contains("停投")),
                7=>done,
                _=>true
            };
        }
        bool all=query.Length==0&&planScope.SelectedIndex<=0;
        var rows=all?projectedPlan:projectedPlan.Where(Matches).ToArray();
        planResult.Text=all?"":rows.Length==0?"没有匹配的项目，清空搜索或选择全部状态。":$"符合条件 {rows.Length} / {projectedPlan.Length} 集";
        planResult.Visibility=all?Visibility.Collapsed:Visibility.Visible;
        if(planRows.ItemsSource is PlanRow[] old&&old.SequenceEqual(rows))return;
        var current=planRows.SelectedItem as PlanRow;
        planRows.ItemsSource=rows;
        if(current!=null)planRows.SelectedItem=rows.FirstOrDefault(r=>r.Collection==current.Collection&&r.Episode==current.Episode);
    }

    static QueueRow[] Numbered(IEnumerable<QueueRow> rows)=>rows.Select((row,i)=>row with{Position=i+1}).ToArray();

    // Keep the stable MCP codes and observed stages on the underlying records.
    static string LocalState(string state)=>state switch{
        CreatorQueueWorkflowStates.WaitingDownload=>"待下载", CreatorQueueWorkflowStates.Downloading=>"下载中",
        CreatorQueueWorkflowStates.WaitingRender=>"待出片", CreatorQueueWorkflowStates.Rendering=>"出片中",
        CreatorQueueWorkflowStates.Ready=>"可上传", CreatorQueueWorkflowStates.Transmitting=>"传输中",
        CreatorQueueWorkflowStates.Editing=>"编辑中",CreatorQueueWorkflowStates.Preparing=>"已领取",
        CreatorQueueWorkflowStates.AwaitingReceipt=>"回查中", CreatorQueueWorkflowStates.Membership=>"核对合集",
        CreatorQueueWorkflowStates.Parked or CreatorQueueWorkflowStates.Removed=>"已移出",
        CreatorQueueWorkflowStates.Blocked=>"暂缓",CreatorQueueWorkflowStates.MetadataWait=>"等待资料",
        CreatorQueueWorkflowStates.Completed=>"已完成",CreatorQueueWorkflowStates.Unknown=>"待核对",
        CreatorQueueWorkflowStates.NotObserved=>"暂无记录",
        "accountRecheck"=>"核对账号","receipt"=>"核对回执","membershipVerified"=>"已核序",
        "review"=>"等待审核","sorting"=>"正在排序","sortReview"=>"核对顺序","metadata"=>"等待资料",
        "upload"=>"正在上传","pending"=>"等待处理","done"=>"已完成","removedFromQueue"=>"已移出",
        _=>state
    };

    static void OrderColumn(DataGrid grid,string label,string path,int pixels=0){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(ToolTipProperty,new Binding(path)));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(5,1,3,1)));
        style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        if(pixels==0){
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.LineHeightProperty,18d));
            style.Setters.Add(new Setter(TextBlock.LineStackingStrategyProperty,LineStackingStrategy.BlockLineHeight));
            style.Setters.Add(new Setter(MaxHeightProperty,38d));
        }
        grid.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=style,Binding=new Binding(path),
            MinWidth=pixels>0?pixels:96,
            Width=pixels>0?new DataGridLength(pixels):new DataGridLength(label=="作品"?1.22:1,DataGridLengthUnitType.Star)});
    }
    void BuildOrderView(){
        var links=new WrapPanel{Margin=new Thickness(0,0,0,3)};
        foreach(var tab in new[]{orderTab,parkedTab,planTab}){
            tab.Padding=new(6,4,6,4);tab.Margin=new(0,1,4,2);tab.FontSize=13;
            tab.Click+=(_,_)=>{
                orderView=tab;ShowOrderView();
                manualQueuePanel.BringIntoView();
            };
            links.Children.Add(tab);
        }
        foreach(var table in new[]{uploadRows,parkedRows,planRows}){
            bool plan=table==planRows;
            table.CanUserDeleteRows=false;
            table.FontSize=13;
            table.CanUserResizeColumns=false;
            ScrollViewer.SetHorizontalScrollBarVisibility(table,ScrollBarVisibility.Disabled);
            bool numbered=table==uploadRows;
            if(numbered)OrderColumn(table,"顺位",nameof(QueueRow.Position),52);
            OrderColumn(table,"作品",nameof(QueueRow.Show));
            OrderColumn(table,"集",plan?nameof(PlanRow.DisplayEpisode):nameof(QueueRow.Episode),40);
            if(plan){
                OrderColumn(table,"状态",nameof(PlanRow.DisplayState),82);
                OrderColumn(table,"原因 / 下一步",nameof(PlanRow.Reason));
            }else{
                OrderColumn(table,"任务",nameof(QueueRow.Action),76);
            }
            var work=table.Columns[numbered?1:0];
            var state=plan?table.Columns[^2]:table.Columns[^1];
            var detail=plan?table.Columns[^1]:null;
            work.MinWidth=76;
            table.SizeChanged+=(_,args)=>{
                // Only the executable list has an order. Reserve a readable title
                // before showing the optional detail column on wider cards.
                double room=Math.Floor(args.NewSize.Width-(numbered?52:0)-40-SystemParameters.VerticalScrollBarWidth-4);
                double available=room-state.MinWidth;
                bool showDetail=detail!=null&&available>=256;
                if(detail!=null)detail.Visibility=showDetail?Visibility.Visible:Visibility.Collapsed;
                double title=showDetail?Math.Floor(available*.51):available;
                work.Width=new DataGridLength(Math.Max(76,title));
                if(showDetail)detail!.Width=new DataGridLength(Math.Max(96,available-title));
            };
            table.SelectionChanged+=(_,_)=>ShowOrderDetails();
        }
        OrderColumnTooltips();
        restoreToQueue.HorizontalAlignment=HorizontalAlignment.Left;
        restoreAutomatic.Click+=(_,_)=>RestoreAutomaticOrder();
        orderPane.Children.Add(new WrapPanel{Children={moveUp,moveDown,removeFromQueue,restoreAutomatic}});
        orderPane.Children.Add(CreatorVisual.Table(uploadRows,"暂无可执行项目，查看「完整计划」了解原因"));
        parkedPane.Children.Add(restoreToQueue);
        parkedPane.Children.Add(CreatorVisual.Table(parkedRows,"没有已移出的项目"));
        var filters=new DockPanel{Margin=new Thickness(0,3,0,2)};
        var searchLabel=new Label{Content="查找",Padding=new Thickness(0,2,4,2),Target=findPlan,VerticalAlignment=VerticalAlignment.Center};
        var clear=new Button{Name="ClearPlanSearch",Content="清空",Padding=new Thickness(5,3,5,3),Margin=new Thickness(4,0,4,0)};
        clear.Click+=(_,_)=>{findPlan.Clear();planScope.SelectedIndex=0;};
        System.Windows.Automation.AutomationProperties.SetName(findPlan,"查找番名、集号或原因");
        System.Windows.Automation.AutomationProperties.SetName(planScope,"按完整计划状态筛选");
        DockPanel.SetDock(planScope,Dock.Right);DockPanel.SetDock(clear,Dock.Right);
        filters.Children.Add(planScope);filters.Children.Add(clear);filters.Children.Add(searchLabel);filters.Children.Add(findPlan);
        filters.SizeChanged+=(_,e)=>{planScope.Width=e.NewSize.Width<340?97:122;};
        findPlan.TextChanged+=(_,_)=>FilterPlan();planScope.SelectionChanged+=(_,_)=>FilterPlan();
        planPane.Children.Add(filters);planPane.Children.Add(planResult);
        planPane.Children.Add(CreatorVisual.Table(planRows,"当前没有符合条件的计划项目"));
        CreatorVisual.HideEmpty(rowInfo,TextBlock.TextProperty);
        setPostingTarget.Click+=(_,_)=>SelectViewedChoice();
        BuildPriorityControls();
        foreach(var view in new UIElement[]{links,priorityBar,orderPane,parkedPane,planPane,setPostingTarget,rowInfo,queueEditHint})
            manualQueuePanel.Children.Add(view);
        manualQueuePanel.Margin=new(0,0,0,6);
    }
    void OrderColumnTooltips(){
        orderTab.ToolTip="当前账号可执行的自动上传顺序。正在传输的项目不参与移动。";
        parkedTab.ToolTip="手动移出的项目可恢复到队尾。";
        planTab.ToolTip="查看全部计划，包括待出片、暂缓、回查和已完成的项目。选中一行查看素材与原因。";
    }
    void ShowOrderView(){
        orderTab.Content=$"上传顺序 {visibleQueueRows.Length}";
        parkedTab.Content=$"已移出 {visibleParkedRows.Length}";
        planTab.Content=$"完整计划 {visiblePlanRows.Length}";
        var selected=orderView??(visibleQueueRows.Length==0&&visiblePlanRows.Length>0?planTab:orderTab);
        foreach(var (button,pane) in new[]{(orderTab,orderPane),(parkedTab,parkedPane),(planTab,planPane)}){
            CreatorVisual.SetAction(button,selected==button);
            pane.Visibility=selected==button?Visibility.Visible:Visibility.Collapsed;
        }
        queueEditHint.Visibility=selected==planTab?Visibility.Collapsed:Visibility.Visible;
        ShowOrderDetails();
    }
    void ShowOrderDetails(){
        UpdateViewedChoice();
        RefreshPriorityControls();
        if(planPane.Visibility==Visibility.Visible){
            rowInfo.ToolTip=planRows.SelectedItem is PlanRow detail?$"{detail.Title}\n合集编号 {detail.Collection}":null;
            rowInfo.Text=planRows.SelectedItem is PlanRow row
                ?string.Join("\n",new[]{
                    ViewingLabel(row.Item,row.Collection)+"  ·  "+row.DisplayDetail,
                    row.Reason,
                    row.Show+(row.Episode>0?$"  ·  第 {row.Episode} 集":""),
                    row.Title.Length>0&&row.Title!=row.Collection&&row.Title!=row.Show?"稿件  "+row.Title:"",
                    row.Sequence is {} position?$"上传顺位  第 {position} 位":row.RemovedSequence!=null?"已移出，可在「已移出」恢复。":"",
                    row.PriorityReason,
                    row.Source.Length==0?"":"原片  "+row.Source,row.File.Length==0?"":"成片  "+row.File
                }.Where(value=>!string.IsNullOrWhiteSpace(value)))
                :"选中一项，查看原因、优先级、原片和成片。";
            return;
        }
        var grid=orderPane.Visibility==Visibility.Visible?uploadRows:parkedRows;
        rowInfo.ToolTip=grid.SelectedItem is QueueRow entry?$"合集编号 {entry.BangumiCollection}":null;
        rowInfo.Text=grid.SelectedItem is QueueRow item
            ?ViewingLabel(item.Item,item.BangumiCollection)+"  ·  "+item.Action+
                $"\n{item.Show}  ·  第 {item.Episode} 集"+
                (item.Item.Title.Length>0&&item.Item.Title!=item.Show?"\n稿件  "+item.Item.Title:"")+
                (grid==uploadRows&&workflowPick?.PriorityReasonsByIndex.GetValueOrDefault(item.Item.Index) is {Length:>0} why?"\n"+why:"")+
                (CutsAtSubmission(item.Item)?"\n原片  "+Leaf(item.Item.Fresh?.Local?.Raw.Path)+" · 领取后切分":
                    item.File.Length>0?"\n成片  "+item.File:""):"";
    }
}
