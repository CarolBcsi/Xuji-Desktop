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
    Button? orderView;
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
            bool done=r.State==CreatorQueueWorkflowStates.Completed;
            return planScope.SelectedIndex switch{
                1=>!done,
                2=>r.State==CreatorQueueWorkflowStates.WaitingDownload||r.DisplayState is "等待原片" or "待补查来源" or "补档待下载" or "下载待复查" or "来源暂停",
                3=>r.State is CreatorQueueWorkflowStates.Rendering or CreatorQueueWorkflowStates.WaitingRender||r.DisplayState is "待出片" or "出片中",
                4=>r.State is CreatorQueueWorkflowStates.AwaitingReceipt or CreatorQueueWorkflowStates.Ready or CreatorQueueWorkflowStates.Transmitting or CreatorQueueWorkflowStates.Editing||r.Sequence!=null||r.DisplayState=="已有回执",
                5=>r.State==CreatorQueueWorkflowStates.Membership||r.Stage is "已公开待入集" or "合集待核",
                6=>!done&&(r.State==CreatorQueueWorkflowStates.Blocked||r.Review||r.DisplayState.Contains("停投")),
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
        CreatorQueueWorkflowStates.Editing=>"编辑中",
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
        orderPane.Children.Add(new WrapPanel{Children={moveUp,moveDown,removeFromQueue}});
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
        foreach(var view in new UIElement[]{links,orderPane,parkedPane,planPane,rowInfo,queueEditHint})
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
        if(planPane.Visibility==Visibility.Visible){
            rowInfo.ToolTip=planRows.SelectedItem is PlanRow detail?$"{detail.Title}\n合集编号 {detail.Collection}":null;
            rowInfo.Text=planRows.SelectedItem is PlanRow row
                ?string.Join("\n",new[]{
                    row.Show+(row.Episode>0?$"  ·  第 {row.Episode} 集":"")+"  ·  "+row.DisplayDetail,
                    !row.Title.Contains(row.Show,StringComparison.Ordinal)&&row.Title.Length>0&&row.Title!=row.Collection?"稿件  "+row.Title:"",
                    row.Sequence is {} position?$"上传顺位  第 {position} 位":row.RemovedSequence!=null?"已移出，可在「已移出」恢复。":"",
                    row.Reason,row.PriorityReason,
                    row.Source.Length==0?"":"原片  "+row.Source,row.File.Length==0?"":"成片  "+row.File
                }.Where(value=>!string.IsNullOrWhiteSpace(value)))
                :"选中一项，查看原因、优先级、原片和成片。";
            return;
        }
        var grid=orderPane.Visibility==Visibility.Visible?uploadRows:parkedRows;
        rowInfo.ToolTip=grid.SelectedItem is QueueRow entry?$"合集编号 {entry.BangumiCollection}":null;
        rowInfo.Text=grid.SelectedItem is QueueRow item
            ?$"{item.Show}  ·  第 {item.Episode} 集  ·  {item.Action}"+(item.File.Length>0?"\n成片  "+item.File:""):"";
    }
}
