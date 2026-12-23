using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    sealed class HoldScope : IValueConverter {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>
            value is int ep&&ep>0?$"第 {ep} 集":"整部";
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    static Button HoldAction(string name,string title){
        var button=Button(title);
        button.Name=name;button.Padding=new(9,4,9,4);button.Margin=new(0,1,6,1);
        return button;
    }
    readonly Button reviewRecords=HoldAction("ShowReviewRecords","审核记录");
    readonly Button showHolds=HoldAction("ShowPostingHolds","停投与恢复");
    readonly Button checkHold=HoldAction("CheckPostingHold","核对原片");
    readonly Button resumeHold=HoldAction("ResumePostingHold","恢复本集");
    readonly Button confirmHold=HoldAction("ConfirmResumePostingHold","确认解除");
    readonly Button cancelHold=HoldAction("CancelResumePostingHold","取消");
    readonly EpisodeSplitEditor holdSplit=new("HoldSplit",true){Margin=new(0,2,0,2)};
    readonly TextBlock holdCounts=CreatorVisual.Text(""),holdMessage=CreatorVisual.Text("");
    readonly TextBox holdSearch=new(){Name="PostingHoldSearch",Padding=new(7,4,7,4),MaxLength=128,Margin=new(0,0,6,0)};
    readonly ComboBox holdFilter=new(){Name="PostingHoldFilter",ItemsSource=new[]{"全部范围","仅单集","仅整部"},
        SelectedIndex=0,Width=98,Margin=new(0,0,8,0),ToolTip="按停投范围筛选"};
    readonly DataGrid holdTable=new(){
        Name="PostingHoldRows",IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,AutoGenerateColumns=false,
        SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,RowHeight=34
    };
    PostingHold[] holdRows=[];
    long holdUid;
    PostingHold? pendingHold;
    bool holdBusy,holdsReady;
    string holdResult="";
    EpisodeSplit? pendingSplit;
    Action<bool>? switchHoldPage;
    bool openHoldsOnLoad;
    internal void OpenPostingHolds(){
        if(switchHoldPage==null)openHoldsOnLoad=true;
        else switchHoldPage(true);
    }

    FrameworkElement ReviewAndHolds(FrameworkElement records){
        var header=new DockPanel{Margin=new(0,0,0,5),Children={reviewRecords,showHolds,holdCounts}};
        var page=new DockPanel{Visibility=Visibility.Collapsed};
        var heading=new DockPanel{Margin=new(0,0,0,5)};
        heading.Children.Add(holdFilter);
        var commands=new WrapPanel{Children={checkHold,resumeHold,cancelHold,confirmHold}};
        DockPanel.SetDock(commands,Dock.Right);
        heading.Children.Add(commands);
        heading.Children.Add(CreatorVisual.Search(holdSearch,"搜索作品、合集编号、稿件 AID…"));
        checkHold.ToolTip="仅核对所选单集。普通停投可沿用核实过的原片，涉色情需先换片。不会解除停投、出片或投稿。";
        resumeHold.ToolTip="先核对范围，再确认解除。不会自动启动全流程。";
        foreach(var button in new[]{checkHold,resumeHold})ToolTipService.SetShowOnDisabled(button,true);
        CreatorVisual.SetAction(confirmHold,true);
        holdMessage.Name="PostingHoldMessage";
        holdMessage.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=holdMessage});
        var notice=CreatorVisual.Card(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=68,Content=holdMessage},7,CreatorVisual.Surface);
        notice.Margin=new(0,5,0,0);
        DockPanel.SetDock(heading,Dock.Top);DockPanel.SetDock(notice,Dock.Bottom);
        page.Children.Add(heading);page.Children.Add(notice);
        var splitBox=CreatorVisual.Card(new StackPanel{Children={
            new TextBlock{Text="恢复方式 · 可对单集或当前待投集设置分 P",FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,2)},
            holdSplit
        }},7,CreatorVisual.Surface);
        splitBox.Margin=new(0,0,0,5);
        DockPanel.SetDock(splitBox,Dock.Top);page.Children.Add(splitBox);
        foreach(var (title,field,width) in new[]{("范围","Episode",83),("作品","Title",-2),("停投原因","Reason",-3),
                ("合集编号","Collection",104),("稿件 AID","Aid",124)}){
            var binding=new Binding(field){Mode=BindingMode.OneWay,Converter=field=="Episode"?new HoldScope():null};
            var cell=new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            cell.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
            holdTable.Columns.Add(new DataGridTextColumn{Header=title,Binding=binding,ElementStyle=cell,
                Width=width>0?new DataGridLength(width):new DataGridLength(-width,DataGridLengthUnitType.Star)});
        }
        holdTable.SizeChanged+=(_,e)=>{
            holdTable.Columns[3].Visibility=e.NewSize.Width>=685?Visibility.Visible:Visibility.Collapsed;
            holdTable.Columns[4].Visibility=e.NewSize.Width>=880?Visibility.Visible:Visibility.Collapsed;
            if(e.HeightChanged&&e.NewSize.Height<e.PreviousSize.Height&&holdTable.SelectedItem is {} item)
                holdTable.ScrollIntoView(item);
        };
        page.Children.Add(CreatorVisual.Table(holdTable,"没有符合条件的停投记录"));
        var panes=new Grid{Children={records,page}};
        var root=new DockPanel{Margin=new(8),Children={header,panes}};
        DockPanel.SetDock(header,Dock.Top);
        void Show(bool holds){
            pendingHold=null;
            records.Visibility=holds?Visibility.Collapsed:Visibility.Visible;
            page.Visibility=holds?Visibility.Visible:Visibility.Collapsed;
            CreatorVisual.SetAction(reviewRecords,!holds);
            CreatorVisual.SetAction(showHolds,holds);
            UpdatePostingHoldControls();
        }
        reviewRecords.Click+=(_,_)=>Show(false);
        showHolds.Click+=(_,_)=>Show(true);
        holdSearch.TextChanged+=(_,_)=>FilterPostingHolds();
        holdFilter.SelectionChanged+=(_,_)=>FilterPostingHolds();
        holdSplit.Changed+=()=>UpdatePostingHoldControls();
        holdTable.SelectionChanged+=(_,_)=>{pendingHold=null;pendingSplit=null;holdResult="";holdSplit.Reset();UpdatePostingHoldControls();};
        checkHold.Click+=async(_,_)=>await RunPostingHold(false);
        resumeHold.Click+=(_,_)=>{
            if(HoldBlock().Length>0||holdTable.SelectedItem is not PostingHold item){UpdatePostingHoldControls();return;}
            if(!holdSplit.TryRead(out var split,out string error)){holdResult=error;UpdatePostingHoldControls();return;}
            pendingHold=item;pendingSplit=split;holdResult="";UpdatePostingHoldControls();cancelHold.Focus();
        };
        cancelHold.Click+=(_,_)=>{pendingHold=null;pendingSplit=null;UpdatePostingHoldControls();};
        confirmHold.Click+=async(_,_)=>await RunPostingHold(true,pendingSplit);
        page.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&pendingHold!=null){pendingHold=null;pendingSplit=null;UpdatePostingHoldControls();e.Handled=true;}
            else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){holdSearch.Focus();holdSearch.SelectAll();e.Handled=true;}
        };
        page.IsVisibleChanged+=(_,_)=>{pendingHold=null;pendingSplit=null;UpdatePostingHoldControls();};
        IdentityChanged+=_=>SetPostingHolds(0,[]);
        switchHoldPage=Show;
        holdsReady=true;Show(openHoldsOnLoad);
        return root;
    }

    void RefreshPostingHolds(Store db,long uid){
        if(client?.Account?.Uid!=uid||uid<=0){SetPostingHolds(0,[]);return;}
        try{SetPostingHolds(uid,db.PostingHolds(uid));}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            SetPostingHolds(0,[]);
            holdCounts.Text="停投记录读取失败，请重新同步。";
        }
    }
    void SetPostingHolds(long uid,PostingHold[] rows){
        bool changed=uid!=holdUid;
        holdUid=uid;holdRows=rows;
        if(changed){holdSearch.Clear();holdFilter.SelectedIndex=0;}
        showHolds.Content=rows.Length==0?"停投与恢复":$"停投与恢复  {rows.Length}";
        FilterPostingHolds();
    }
    void FilterPostingHolds(){
        pendingHold=null;pendingSplit=null;holdResult="";
        var words=CreatorVisual.Terms(holdSearch.Text);
        var visible=holdRows.Where(x=>(holdFilter.SelectedIndex switch{1=>x.Episode>0,2=>x.Episode==0,_=>true})&&
            words.All(w=>x.Title.Contains(w,StringComparison.OrdinalIgnoreCase)||x.Collection.ToString().Contains(w)||
                x.Aid>0&&x.Aid.ToString().Contains(w))).ToArray();
        holdTable.UnselectAll();holdTable.ItemsSource=visible;
        int episodes=holdRows.Count(x=>x.Episode>0);
        int replace=holdRows.Count(x=>x.Episode>0&&x.NeedsNewSource);
        holdCounts.Text=holdUid==0?"":$"单集 {episodes}  ·  整部 {holdRows.Length-episodes}"+
            (replace>0?$"  ·  涉色情需换片 {replace}":"")+(visible.Length==holdRows.Length?"":$"  ·  匹配 {visible.Length}");
        UpdatePostingHoldControls();
    }
    string HoldBlock(){
        if(closed||client?.Account is not {} owner)return "请先登录投稿账号并同步全部目录。";
        if(slot!=null||waitingForFlow||controlling||ParallelReviewRunning||flowOwner?.SourceHost!=null&&flowOwner.PreparingFlow)
            return "请先停止自动任务，并等待后台出片结束。";
        if(running!=null)return "当前任务结束后才可处理停投记录。";
        if(CreatorProfile.Paused)return "账号操作已暂停，请先核对账号状态。";
        if(owner.Uid!=holdUid||!HasCurrentDirectory||client.Directory is not {} snapshot||
            snapshot.Captured>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40))
            return "请点击“同步全部”，重新核对当前账号目录。";
        return "";
    }
    static string HoldName(PostingHold item)=>item.Episode==0?$"《{item.Title}》整部":$"《{item.Title}》第 {item.Episode} 集";
    void UpdatePostingHoldControls(){
        if(!holdsReady)return;
        var item=holdTable.SelectedItem as PostingHold;
        string block=HoldBlock();
        if(block.Length>0||!ReferenceEquals(item,pendingHold)){pendingHold=null;pendingSplit=null;}
        bool asking=pendingHold!=null;
        bool series=item is {Episode:0};
        bool splitValid=holdSplit.TryRead(out _,out string splitError);
        holdSplit.Visibility=item==null?Visibility.Collapsed:Visibility.Visible;
        holdSplit.IsEnabled=!holdBusy&&!asking&&item!=null;
        resumeHold.Content=series?"恢复整部":"恢复本集";
        confirmHold.Content=series?"确认恢复整部":"确认恢复本集";
        checkHold.Visibility=resumeHold.Visibility=asking?Visibility.Collapsed:Visibility.Visible;
        confirmHold.Visibility=cancelHold.Visibility=asking?Visibility.Visible:Visibility.Collapsed;
        checkHold.IsEnabled=!holdBusy&&block.Length==0&&item is {Episode:>0};
        resumeHold.IsEnabled=!holdBusy&&block.Length==0&&item!=null&&splitValid;
        confirmHold.IsEnabled=asking&&!holdBusy&&splitValid;
        holdTable.IsEnabled=holdFilter.IsEnabled=holdSearch.IsEnabled=!holdBusy;
        holdMessage.Foreground=holdResult.Length==0&&item is {Episode:>0,NeedsNewSource:true}?CreatorVisual.Danger:
            asking?CreatorVisual.Ink:CreatorVisual.Muted;
        if(holdBusy)return;
        holdMessage.Text=block.Length>0?block:holdResult.Length>0?holdResult:
            item!=null&&!splitValid?"分 P 设置无效："+splitError:
            item==null?"同一集连续退回 3 次停投。累计 3 个不同集停投，整部暂停上传，仍保留追踪和下载。请选择一集或整部恢复。":
            (asking?"确认恢复 ":"")+HoldName(item)+$" · 合集 {item.Collection}"+(item.Aid>0?$" · av{item.Aid}":"")+"\n"+
            (series?pendingSplit is {} wholeSplit?
                "只对当前可投且未成功投稿的集应用分 P，每集单独成稿；单集设置优先。已公开、在审或已入集稿件不重投，已有停投集保持停投。"+
                    EpisodeSplitEditor.Describe(wholeSplit,true):
                "仅恢复整部上传开关，已停投的单集保持停投。已公开、在审的稿件不重投。":
                (item.NeedsNewSource?"涉色情需先换片。":"可沿用已核实原片或换片。")+
                (asking&&pendingSplit is {} episodeSplit?EpisodeSplitEditor.Describe(episodeSplit):"")+
                (item.SeriesEnabled?"仅恢复本集。":"整部上传仍关闭，需单独恢复整部。"))+
            "不立即投稿，需重新启动全流程。";
    }
    async Task RunPostingHold(bool resume,EpisodeSplit? split=null){
        if(holdBusy||HoldBlock().Length>0||holdTable.SelectedItem is not PostingHold item||
            (resume?!ReferenceEquals(pendingHold,item):item.Episode<=0)||client?.Directory is not {} directory){
            UpdatePostingHoldControls();return;
        }
        if(resume&&!holdSplit.TryRead(out split,out string splitError)){
            holdResult=splitError;UpdatePostingHoldControls();return;
        }
        var owner=holdUid;
        pendingHold=null;holdBusy=true;
        holdMessage.Text=resume?"正在核对停投范围…":"正在后台核对原片与本机记录…";
        try{
            await Run(async ct=>{
                step=new(resume?"解除本机停投":"核对原片",0,item.Episode);
                var path=RuntimePaths.Database;
                string result;
                try{
                    result=await Task.Run(async ()=>{
                        using var work=new Store(path);
                        ct.ThrowIfCancellationRequested();
                        if(resume&&work.RenderJobs().Any(x=>x.State=="running"))
                            throw new InvalidDataException("请等待后台出片完成，再解除停投。");
                        return resume?await work.ResumePostingHoldAsync(owner,item,directory,ct,split):
                            await work.CheckPostingHoldAsync(owner,item,directory,ct);
                    },ct);
                }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){
                    holdResult=status.Text=ex.Message;return;
                }
                if(closed||client?.Account?.Uid!=owner||!ReferenceEquals(directory,client.Directory))return;
                if(resume){
                    using var db=new Store(path);
                    UpdateReviews(db,owner);
                    holdResult=status.Text=result.Contains("重新启动全流程")?result:result+" 请重新启动全流程。";
                    if(!ct.IsCancellationRequested)await queue.UseDirectory(directory,owner);
                }else holdResult=status.Text=result;
            });
        }finally{
            holdBusy=false;
            if(holdUid==owner&&holdResult.Length==0)holdResult=status.Text;
            UpdatePostingHoldControls();
        }
    }
}
