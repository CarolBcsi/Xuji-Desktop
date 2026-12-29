using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    sealed record PrioritySession(PriorityTarget Opening,CreatorDirectory Directory,NativeAutoSlot? Grant,
        UploadPriorityOrder Order,QueueRow[] Rows,bool Plan);
    sealed record ManagedPriority(int Position,UploadPriorityTarget Target,string Title,string State,string Detail,bool CanPromote){
        public int Episode=>Target.Episode;
        public string ScopeLabel=>Episode==0?Target.ReadyOnly?"仅可投":"整部":$"第 {Episode} 集";
        public string Caption=>Title+"\n"+State;
        public string Label=>ScopeLabel+" · "+Title;
        public string Description=>Label+" · 合集 "+Target.Collection+"\n"+Detail;
    }
    PrioritySession? prioritySession;
    Popup? priorityPopup;
    DataGrid priorityList=null!;
    TextBlock priorityNow=null!,priorityDetail=null!,priorityHeading=null!;
    Button priorityRemoveSeries=null!,priorityRemoveEpisode=null!,priorityClear=null!,priorityFirst=null!,priorityBack=null!;
    Button priorityRelease=null!;
    ScrollViewer priorityDetailScroll=null!;

    void BuildPriorityManager(){
        priorityRemoveSeries=PriorityButton("RemoveUploadSeriesPriority","取消整部");
        priorityRemoveEpisode=PriorityButton("RemoveUploadEpisodePriority","取消这集");
        priorityClear=PriorityButton("ClearUploadPriority","清空优先");
        priorityFirst=PriorityButton("MoveUploadPriorityFirst","移到首位");
        priorityRelease=PriorityButton("ChangeUploadPriorityRelease","仅优先可投");
        priorityBack=PriorityButton("BackFromUploadPriority","关闭");
        priorityHeading=CreatorVisual.Text("",CreatorVisual.Ink,15,true);
        var heading=new DockPanel();
        DockPanel.SetDock(priorityBack,Dock.Right);
        heading.Children.Add(priorityBack);heading.Children.Add(priorityHeading);
        priorityNow=CreatorVisual.Text("",CreatorVisual.Ink,13,true);
        priorityNow.Margin=new(0,3,0,7);
        priorityDetail=CreatorVisual.Text("");
        priorityDetail.Margin=new(0,6,0,6);
        foreach(var line in new[]{priorityNow,priorityDetail}){
            line.TextTrimming=TextTrimming.CharacterEllipsis;
            line.LineHeight=19;
            line.TextWrapping=TextWrapping.Wrap;
            if(line==priorityNow)line.MaxHeight=38;
            AutomationProperties.SetLiveSetting(line,AutomationLiveSetting.Polite);
        }
        priorityList=new DataGrid{Name="UploadPriorityList",AutoGenerateColumns=false,IsReadOnly=true,
            CanUserAddRows=false,CanUserDeleteRows=false,CanUserReorderColumns=false,CanUserResizeColumns=false,
            CanUserResizeRows=false,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,
            SelectionUnit=DataGridSelectionUnit.FullRow,HeadersVisibility=DataGridHeadersVisibility.Column,
            RowHeight=46,MinHeight=96,MaxHeight=268,FontSize=13,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        AutomationProperties.SetName(priorityList,"当前账号的全部优先项，按优先顺序排列");
        OrderColumn(priorityList,"顺位",nameof(ManagedPriority.Position),48);
        OrderColumn(priorityList,"范围",nameof(ManagedPriority.ScopeLabel),82);
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(ManagedPriority.Description))));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(5,0,3,0)));
        style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        priorityList.Columns.Add(new DataGridTextColumn{Header="作品与状态",ElementStyle=style,
            Binding=new Binding(nameof(ManagedPriority.Caption)),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        priorityList.SelectionChanged+=(_,_)=>RefreshManagedSelection();
        var actions=new WrapPanel();
        foreach(var button in new[]{priorityFirst,priorityRelease,priorityRemoveEpisode,priorityRemoveSeries,priorityClear}){
            ToolTipService.SetShowOnDisabled(button,true);
            actions.Children.Add(button);
            button.Click+=async(_,_)=>await ApplyManagedPriority(button);
        }
        var content=new StackPanel();
        priorityDetailScroll=new ScrollViewer{MaxHeight=88,Content=priorityDetail,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        AutomationProperties.SetName(priorityDetailScroll,"优先项目进度、暂缓原因和下一步");
        foreach(var child in new UIElement[]{heading,priorityNow,priorityList,priorityDetailScroll,actions,CreatorVisual.Text(PriorityRule,null,12)})
            content.Children.Add(child);
        KeyboardNavigation.SetTabNavigation(content,KeyboardNavigationMode.Cycle);
        priorityPopup=new Popup{PlacementTarget=priorityBar,Placement=PlacementMode.Bottom,StaysOpen=false,
            AllowsTransparency=true,VerticalOffset=3,Child=CreatorVisual.Card(content,10)};
        priorityPopup.Closed+=(_,_)=>{if(!priorityPopup.IsOpen)ClosePriorityManager();};
        void Back(){ClosePriorityManager();priorityCancel.Focus();}
        priorityBack.Click+=(_,_)=>Back();
        content.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){Back();e.Handled=true;}};
    }

    bool CurrentPrioritySession()=>prioritySession is {} s&&!closed&&uid==s.Opening.Owner&&
        ReferenceEquals(directory,s.Directory)&&ReferenceEquals(Scope,s.Grant)&&ReferenceEquals(uploadOrder,s.Order)&&
        ReferenceEquals(visibleQueueRows,s.Rows)&&s.Opening==SelectedPriorityTarget()&&
        s.Plan==(planPane.Visibility==Visibility.Visible)&&parkedPane.Visibility!=Visibility.Visible;

    void ClosePriorityManager(){
        if(priorityPopup==null||prioritySession==null)return;
        prioritySession=null;
        priorityList.ItemsSource=null;
        priorityHeading.Text=priorityNow.Text="";
        priorityNow.ToolTip=null;
        RefreshManagedSelection();
        priorityPopup.IsOpen=false;
    }

    void OpenPriorityManager(){
        if(!priorityCancel.IsEnabled||changingUploadPriority||RankingFailed||!uploadOrder.Any||
            directory==null||QueueEditBlock().Length!=0)return;
        if(priorityPopup==null)BuildPriorityManager();
        var opening=SelectedPriorityTarget();
        var session=new PrioritySession(opening,directory,Scope,uploadOrder,visibleQueueRows,planPane.Visibility==Visibility.Visible);
        prioritySession=session;
        var turn=session.Grant?.PriorityTurn;
        int active=turn is {Active:true}&&turn.Order.Targets.SequenceEqual(session.Order.Targets)&&
            session.Grant!.ValidAt(DateTimeOffset.UtcNow)?turn.First:-1;
        var rows=ManageablePriorities(session,active);
        priorityHeading.Text=$"管理优先 · {rows.Length} 项";
        bool current=active>=0&&active<rows.Length;
        priorityNow.Text=current?"本轮优先  "+rows[active].Label:"名单首位  "+rows[0].Label;
        priorityNow.ToolTip=priorityNow.Text;
        priorityList.ItemsSource=rows;
        priorityList.SelectedItem=rows.FirstOrDefault(x=>x.Target.Collection==opening.Collection&&x.Episode==opening.Episode)??
            rows.FirstOrDefault(x=>x.Target.Collection==opening.Collection&&x.Episode==0)??rows[current?active:0];
        RefreshManagedSelection();
        var card=(Border)priorityPopup!.Child;
        card.Width=Math.Clamp(priorityBar.ActualWidth,296,448);
        // Use extra vertical space for grouped episode reasons. Both panes
        // can scroll independently while the actions remain reachable.
        double availableHeight=SystemParameters.WorkArea.Height*.70;
        priorityDetailScroll.MaxHeight=Math.Clamp(availableHeight-336,88,156);
        priorityList.MaxHeight=Math.Clamp(availableHeight-192-priorityDetailScroll.MaxHeight,96,268);
        if(!priorityCancel.IsVisible||PresentationSource.FromVisual(priorityCancel)==null)return;
        priorityPopup.IsOpen=true;
        priorityList.CurrentCell=new DataGridCellInfo(priorityList.SelectedItem,priorityList.Columns[0]);
        priorityList.ScrollIntoView(priorityList.SelectedItem);
        priorityList.Focus();
    }

    ManagedPriority[] ManageablePriorities(PrioritySession session,int active){
        // A saved entry can outlive every row for its collection. Start from
        // the account's list, and use the current queue only for availability.
        var queue=session.Rows.Where(x=>session.Order.Contains(x.Item.Collection,0)).ToLookup(x=>x.Item.Collection);
        var episodes=session.Rows.Where(x=>session.Order.Contains(x.Item.Collection,x.Item.Episode))
            .ToLookup(x=>(x.Item.Collection,x.Item.Episode));
        var seasons=session.Directory.Seasons.Where(x=>x.State==0).ToLookup(x=>x.Id);
        var owners=session.Grant?.Approved;
        var splits=session.Grant?.ApprovedSingleSplits.Select(x=>(x.Show,x.Subject,x.Collection,x.Episode)).ToHashSet();
        bool authorized=session.Grant==null||session.Grant.Continuous&&session.Grant.ValidAt(DateTimeOffset.UtcNow);
        return session.Order.Targets.Select((target,index)=>{
            var name=PriorityName(target);
            if(name==target.Collection||name=="未匹配番名"||string.IsNullOrWhiteSpace(name))name="合集 "+target.Collection;
            ManagedPriority Row(string state,string detail,bool promote=false)=>new(index+1,target,name,state,detail,promote);
            bool whole=target.Episode==0;
            var report=target.WholeSeries?session.Order.Report(target.Collection):null;
            if(!long.TryParse(target.Collection,out var id)||seasons[id].Count()!=1||!authorized||
                owners!=null&&!owners.Contains((target.Show,target.Subject,target.Collection))&&
                    (whole||splits?.Contains((target.Show,target.Subject,target.Collection,target.Episode))!=true)){
                string reason=report is {Hold.Length:>0}?report.Hold:"暂未就绪";
                return Row(reason,(report?.Detail??"")+" 请核对合集、投稿开关和本轮授权。仍可单独取消。");
            }
            var candidates=whole?queue[target.Collection]:episodes[(target.Collection,target.Episode)];
            var available=candidates.FirstOrDefault(x=>!IsCurrentTask(x.Item));
            if(!whole&&(session.Grant?.IsClaiming(id,target.Episode)==true||available==null&&candidates.Any()))
                return Row("已在处理","任务已领取，取消优先也不会中断它。");
            if(target.WholeSeries){
                string status=report?.Summary??"已播集和合集待核";
                return Row((index==active?"本轮优先 · ":"")+status,
                    report?.Detail??"已播集和合集待核。请同步账号目录，到「我的追番」核对排期。整部优先已保留。",true);
            }
            if(available==null&&index==active)
                return Row("本轮优先 · 待就绪","本轮已优先，尚无可领取的集。准备或复核期间仍可单独取消。",whole);
            if(available==null)
                return whole?Row("暂未就绪","本部暂无可排单集，保留顺位等待后续可投集。",true):
                    Row("暂未就绪","这集暂不在上传顺序里，回到队列后可置顶。仍可单独取消。");
            if(seriesQueue.Waiting(available.Item))
                return Row("等待分 P","分 P 准备完成后再核对投稿资格。",true);
            if(index==active)return Row("本轮优先","按当前轮次处理，已领取的任务保持不变。",true);
            return Row("已排入顺序","领取前仍会核对投稿资格。",true);
        }).ToArray();
    }

    void RefreshManagedSelection(){
        var row=prioritySession==null?null:priorityList.SelectedItem as ManagedPriority;
        priorityDetail.Text=row==null?"":row.ScopeLabel+" · 合集 "+row.Target.Collection+"\n"+row.Detail;
        priorityDetailScroll.ScrollToTop();
        priorityDetail.ToolTip=row?.Description is {Length:<=240} description?description:null;
        void Action(Button button,bool visible,bool enabled,string help){
            button.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            button.IsEnabled=visible&&enabled;
            button.ToolTip=visible?help:null;
            AutomationProperties.SetName(button,visible?button.Content+" "+(button==priorityClear?"当前账号的全部优先":row?.Label):"");
            AutomationProperties.SetHelpText(button,visible?help:"");
        }
        Action(priorityFirst,prioritySession!=null,row is {Position:>1,CanPromote:true},row?.Position==1?"已在首位。":
            row is {CanPromote:true}?"将所选项移到首位，保留其他项的相对顺序。":row?.Detail??"请选择优先项。");
        Action(priorityRemoveSeries,row?.Episode==0,true,"仅取消所选整部优先，保留单集优先。");
        priorityRelease.Content=row?.Target.ReadyOnly==true?"等整部完成":"仅优先可投";
        Action(priorityRelease,row?.Episode==0,true,row?.Target.ReadyOnly==true?
            "等本部已播集全部公开入集并核序后再接续其他作品。":
            "保留本部优先顺序，缺片、审核中和停投项不再阻挡其他作品。不会解除停投，可随时改回。");
        Action(priorityRemoveEpisode,row?.Episode>0,true,"仅取消所选单集优先，保留整部优先。");
        Action(priorityClear,prioritySession!=null,true,"清空当前账号的全部优先，保留原手动顺序。");
    }

    async Task ApplyManagedPriority(Button action){
        if(changingUploadPriority||action.Visibility!=Visibility.Visible||!action.IsEnabled)return;
        if(prioritySession is not {} session||!CurrentPrioritySession()||RankingFailed||QueueEditBlock().Length!=0){
            ClosePriorityManager();return;
        }
        bool mode=action==priorityRelease;
        bool clear=action!=priorityFirst&&!mode;
        bool all=action==priorityClear;
        var row=priorityList.SelectedItem as ManagedPriority;
        if(!all&&(row==null||row.Position<1||row.Position>session.Order.Targets.Count||
            !ReferenceEquals(session.Order.Targets[row.Position-1],row.Target)||
            clear&&(row.Episode==0)!=(action==priorityRemoveSeries)||
            mode&&row.Episode!=0||action==priorityFirst&&
            (row.Position==1||!row.CanPromote||!ManageablePriorities(session,-1)[row.Position-1].CanPromote))){
            ClosePriorityManager();return;
        }
        await SavePriorityChange(all?"":row!.Target.Collection,all?0:row!.Episode,clear,action.IsKeyboardFocusWithin,
            mode?!row!.Target.ReadyOnly:null);
    }
}
