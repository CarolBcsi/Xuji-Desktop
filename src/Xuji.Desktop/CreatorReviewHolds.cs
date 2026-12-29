using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    static Button HoldAction(string name,string title){
        var button=Button(title);
        button.Name=name;button.Padding=new(9,4,9,4);button.Margin=new(0,1,6,1);
        return button;
    }
    readonly Button reviewRecords=HoldAction("ShowReviewRecords","审核记录");
    readonly Button showHolds=HoldAction("ShowPostingHolds","停投与恢复");
    readonly Button showFinalHolds=HoldAction("ShowFinalHolds","最终停投");
    readonly Button seriesSettings=HoldAction("ManageSeriesSplit","分 P 名单…");
    readonly Button stopForHolds=HoldAction("StopForHoldChanges","停后调整…");
    readonly Button checkHold=HoldAction("CheckPostingHold","核对原片");
    readonly Button mosaicHold=HoldAction("MosaicPostingHold","一键打码");
    readonly Button chooseSingleHold=HoldAction("ChooseSinglePostingHold","只投指定集");
    readonly Button resumeHold=HoldAction("ResumePostingHold","恢复本集");
    readonly Button releaseFinalHold=HoldAction("ReleaseFinalHold","解除最终停投");
    readonly Button confirmHold=HoldAction("ConfirmResumePostingHold","确认解除");
    readonly Button cancelHold=HoldAction("CancelResumePostingHold","取消");
    readonly EpisodeSplitEditor holdSplit=new("HoldSplit",true){Margin=new(0,2,0,2)};
    readonly TextBlock holdCounts=CreatorVisual.Text(""),holdMessage=CreatorVisual.Text("");
    readonly TextBox holdSearch=new(){Name="PostingHoldSearch",Padding=new(7,4,7,4),MaxLength=128,Margin=new(0,0,6,0)};
    readonly ComboBox holdFilter=new(){Name="PostingHoldFilter",ItemsSource=new[]{"全部范围","仅单集","仅整部","换素材","最终停投"},
        SelectedIndex=0,Width=98,Margin=new(0,0,8,0),ToolTip="按停投范围筛选"};
    readonly DataGrid holdTable=new(){
        Name="PostingHoldRows",IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,AutoGenerateColumns=false,
        SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,RowHeight=34
    };
    PostingHold[] holdRows=[];
    long holdUid;
    PostingHold? pendingHold;
    sealed record HoldInspection(PostingHold Item,CreatorDirectory Directory,string Source,string Version);
    HoldInspection? inspectedHold;
    HoldInspection? MatchingInspection(PostingHold item)=>inspectedHold is {} proof&&
        ReferenceEquals(item,proof.Item)&&ReferenceEquals(client?.ObservedDirectory,proof.Directory)?proof:null;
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
        showFinalHolds.Visibility=holdRows.Any(x=>x.FinalStop)?Visibility.Visible:Visibility.Collapsed;
        var header=new WrapPanel{Margin=new(0,0,0,5),Children={reviewRecords,showHolds,showFinalHolds,reviewShortcut,seriesSettings,stopForHolds,holdCounts}};
        var page=new DockPanel{Visibility=Visibility.Collapsed};
        var heading=new DockPanel{Margin=new(0,0,0,5)};
        heading.Children.Add(holdFilter);
        var commands=new WrapPanel{Children={mosaicHold,checkHold,chooseSingleHold,resumeHold,releaseFinalHold,cancelHold,confirmHold}};
        DockPanel.SetDock(commands,Dock.Right);
        heading.Children.Add(commands);
        heading.Children.Add(CreatorVisual.Search(holdSearch,"搜索作品、合集编号、稿件 AID…"));
        checkHold.ToolTip="仅核对所选单集。普通停投可沿用已核实原片。已移除稿件可另行确认替换原片。不会启动投稿。";
        resumeHold.ToolTip="先核对范围，再确认解除。不会自动启动全流程。";
        releaseFinalHold.ToolTip="二次确认后仅解除整部最终停投。追踪、下载和投稿仍关闭，单集停投保留。";
        chooseSingleHold.ToolTip="选择一集本地原片或已退回的单集。"+EpisodeSplitEditor.TrialRule+"其他集仍停投。";
        foreach(var button in new[]{mosaicHold,checkHold,chooseSingleHold,resumeHold,releaseFinalHold})ToolTipService.SetShowOnDisabled(button,true);
        CreatorVisual.SetAction(confirmHold,true);
        holdMessage.Name="PostingHoldMessage";
        holdMessage.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=holdMessage});
        var notice=CreatorVisual.Card(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=68,Content=holdMessage},7,CreatorVisual.Surface);
        notice.Margin=new(0,5,0,0);
        DockPanel.SetDock(heading,Dock.Top);DockPanel.SetDock(notice,Dock.Bottom);
        page.Children.Add(heading);page.Children.Add(notice);
        var mosaicPanel=MosaicPanel();
        DockPanel.SetDock(mosaicPanel,Dock.Top);
        page.Children.Add(mosaicPanel);
        var splitTitle=new TextBlock{Text="恢复方式 · 整部方案适用于当前可投集及未来新集",
            FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,2)};
        var splitBox=CreatorVisual.Card(new StackPanel{Children={splitTitle,holdSplit}},7,CreatorVisual.Surface);
        splitBox.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=holdSplit});
        page.SizeChanged+=(_,args)=>{
            bool compact=args.NewSize.Height<310;
            splitTitle.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            // Custom clip plus per-P overrides can take two rows. Keep the
            // selected episode and the complete confirmation accessible.
            splitBox.Padding=notice.Padding=compact?new(5,3,5,3):new(7);
            splitBox.Margin=compact?new(0,0,0,2):new(0,0,0,5);
            notice.Margin=compact?new(0,2,0,0):new(0,5,0,0);
        };
        splitBox.Margin=new(0,0,0,5);
        DockPanel.SetDock(splitBox,Dock.Top);page.Children.Add(splitBox);
        CreatorLabels.CopyDetails<PostingHold>(holdTable,"复制所选停投记录与编号",item=>
            $"{HoldName(item)} · {item.Reason}\n合集 {item.Collection}"+
            (item.Aid>0?$" · av{item.Aid} · {item.Receipt?.Bvid} · {item.AffectedVersion} · {item.ReviewResult}":""));
        foreach(var (title,field,width) in new[]{("范围","Episode",83),("作品","Title",-2),("当前情况","Reason",-3),
                ("合集编号","Collection",104),("稿件 AID","Aid",124)}){
            var binding=field=="Title"?CreatorLabels.Display<PostingHold>(HoldTitle):
                field=="Reason"?CreatorLabels.Display<PostingHold>(item=>item.RequiresManualCheck?
                    $"{item.ReviewResult} · {item.AffectedVersion} · 须换素材":item.Reason):
                field=="Aid"?CreatorLabels.Display<PostingHold>(item=>item.Aid>0?item.Aid.ToString():""):
                field=="Episode"?CreatorLabels.Display<PostingHold>(item=>item.FinalStop?"最终停投":item.Episode>0?$"第 {item.Episode} 集":"整部"):
                new Binding(field){Mode=BindingMode.OneWay};
            var cell=new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            cell.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
            holdTable.Columns.Add(new DataGridTextColumn{Header=title,Binding=binding,ElementStyle=cell,SortMemberPath=field,
                Width=width>0?new DataGridLength(width):new DataGridLength(-width,DataGridLengthUnitType.Star)});
        }
        CreatorTableLayout.Fit<PostingHold>(holdTable,[(83,0),(-3,0),(-4,0),(110,970),(145,1170)],
            (i,r)=>i==3?r.Collection>0:r.Aid>0);
        holdTable.SizeChanged+=(_,e)=>{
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
        showHolds.Click+=(_,_)=>{if(holdFilter.SelectedIndex==4)holdFilter.SelectedIndex=0;Show(true);};
        showFinalHolds.Click+=(_,_)=>{
            holdSearch.Clear();holdFilter.SelectedIndex=4;Show(true);
            if(holdTable.Items.Count==1)holdTable.SelectedIndex=0;
        };
        releaseFinalHold.Click+=async(_,_)=>{
            try{
                holdResult=status.Text=await ReleaseSelectedFinalHold(prompt=>
                    MessageBox.Show(Window.GetWindow(this),prompt,"解除最终停投",MessageBoxButton.OKCancel,
                        MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK);
            }catch(Exception ex)when(ex is not OutOfMemoryException){holdResult=status.Text=ex.Message;}
            UpdatePostingHoldControls();
        };
        seriesSettings.ToolTip="查看当前账号分 P 名单，加入、修改或移出正常上传的作品。";
        seriesSettings.Click+=(_,_)=>{
            try{
                var dialog=new SeriesSplitWindow(this,(holdTable.SelectedItem as PostingHold)?.ShowId){Owner=Window.GetWindow(this)};
                dialog.ShowDialog();
            }catch(Exception ex)when(ex is not OutOfMemoryException){Show(true);holdMessage.Text=ex.Message;}
        };
        stopForHolds.Click+=(_,_)=>{
            Show(true);
            try{
                using var db=new Store(RuntimePaths.Database);
                var context=SeriesContext();
                if(ContinuousRunning&&PrepareSeriesChange(db,context,"停止全流程后可调整恢复和分 P 设置。",
                    message=>ConfirmSeriesChange(Window.GetWindow(this),message),false)){
                    holdResult="全流程已停止。请核对作品和恢复方式，确认后才会更改。";
                    UpdatePostingHoldControls();
                }
            }catch(Exception ex)when(ex is not OutOfMemoryException){holdMessage.Text=ex.Message;}
        };
        holdSearch.TextChanged+=(_,_)=>FilterPostingHolds();
        holdFilter.SelectionChanged+=(_,_)=>FilterPostingHolds();
        holdSplit.Changed+=()=>UpdatePostingHoldControls();
        holdTable.SelectionChanged+=(_,_)=>{
            pendingHold=null;pendingSplit=null;inspectedHold=null;holdResult="";holdSplit.Reset();
            if(holdTable.SelectedItem is PostingHold {RequiresManualCheck:true,Policy:{} policy}){
                var recipe=policy.Recipe with{NoTail=true,Tail=AutoTailKind.Quick,TailFile=null,PartTails=null};
                try{holdSplit.LoadRecipe(recipe);}
                catch(InvalidDataException ex){
                    holdTable.UnselectAll();holdResult="本集分 P 方案无法核实，请刷新名单。"+ex.Message;
                }
            }
            if(holdTable.SelectedItem is PostingHold {Episode:0,FinalStop:false} series){
                try{
                    using var db=new Store(RuntimePaths.Database);
                    var prior=series.Series!=null&&holdUid>0&&client?.Account?.Uid==holdUid?
                        db.LastSeriesSplit(holdUid,series.ShowId,series.Subject,series.Collection):null;
                    holdSplit.LoadRecipe(prior??EpisodeSplit.DefaultSeries);
                }catch(Exception ex)when(ex is not OutOfMemoryException){
                    holdTable.UnselectAll();holdResult="整部设置无法核实，请刷新名单。"+ex.Message;
                }
            }
            UpdatePostingHoldControls();
        };
        checkHold.Click+=async(_,_)=>await RunPostingHold(false);
        chooseSingleHold.Click+=async(_,_)=>await ChooseSinglePostingHold(panes,page);
        resumeHold.Click+=(_,_)=>{
            if(HoldBlock().Length>0||holdTable.SelectedItem is not PostingHold {FinalStop:false} item){UpdatePostingHoldControls();return;}
            if(item.CheckBlock.Length>0||item.RequiresManualCheck&&MatchingInspection(item)==null){
                holdResult="请先使用“一键打码”或手动换片，再核对本集原片。";UpdatePostingHoldControls();return;
            }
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
        IdentityChanged+=_=>{reviewWorks=WorkNames.Empty;SetPostingHolds(0,[]);};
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
        int final=rows.Count(item=>item.FinalStop);
        showFinalHolds.Visibility=final==0?Visibility.Collapsed:Visibility.Visible;
        showFinalHolds.Content=$"最终停投  {final}";
        if(final==0&&holdFilter.SelectedIndex==4)holdFilter.SelectedIndex=0;
        var retained=!changed&&mosaicStop!=null?holdTable.SelectedItem as PostingHold:null;
        FilterPostingHolds();
        if(retained!=null&&holdTable.Items.Contains(retained))holdTable.SelectedItem=retained;
        SyncMosaicPreviews();
        ScheduleMosaic();
    }
    void FilterPostingHolds(){
        pendingHold=null;pendingSplit=null;inspectedHold=null;holdResult="";
        var words=CreatorVisual.Terms(holdSearch.Text);
        var visible=holdRows.Where(x=>(holdFilter.SelectedIndex switch{1=>x.Episode>0,2=>x.Episode==0,3=>x.RequiresManualCheck,4=>x.FinalStop,_=>true})&&
            words.All(w=>x.Title.Contains(w,StringComparison.OrdinalIgnoreCase)||HoldTitle(x).Contains(w,StringComparison.OrdinalIgnoreCase)||
                x.Reason.Contains(w)||x.FinalStop&&"最终停投".Contains(w)||
                x.ReviewResult.Contains(w)||x.AffectedVersion.Contains(w)||x.Receipt?.Bvid.Contains(w,StringComparison.OrdinalIgnoreCase)==true||
                x.Collection.ToString().Contains(w)||
                x.Aid>0&&x.Aid.ToString().Contains(w))).ToArray();
        holdTable.UnselectAll();holdTable.ItemsSource=visible;
        int episodes=holdRows.Count(x=>x.Episode>0);
        int replace=holdRows.Count(x=>x.Episode>0&&x.NeedsNewSource);
        holdCounts.Text=holdUid==0?"":$"单集 {episodes}  ·  整部 {holdRows.Length-episodes}"+
            (replace>0?$"  ·  换源 {replace}":"")+(visible.Length==holdRows.Length?"":$"  ·  匹配 {visible.Length}");
        UpdatePostingHoldControls();
    }
    string HoldBlock(bool requireDisplayed=true){
        if(closed||client?.Account is not {} owner)return "请先登录投稿账号并同步全部目录。";
        if(slot!=null||waitingForFlow||startRequested||controlling||ParallelReviewRunning||flowOwner?.SourceHost!=null&&flowOwner.PreparingFlow)
            return "请先停止自动任务，并等待后台出片结束。";
        if(running!=null)return "当前任务结束后才可处理停投记录。";
        if(CreatorProfile.Paused)return "账号操作已暂停，请先核对账号状态。";
        if(requireDisplayed&&(owner.Uid!=holdUid||!HasCurrentDirectory)||client.ObservedDirectory is not {} snapshot||
            snapshot.Captured>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40))
            return "请点击“同步全部”，重新核对当前账号目录。";
        return "";
    }
    string HoldTitle(PostingHold item)=>CreatorLabels.Work(reviewWorks,item.Collection.ToString(),item.ShowId,
        item.Title==item.ShowId?"":item.Title);
    string HoldName(PostingHold item)=>item.FinalStop?$"《{HoldTitle(item)}》最终停投":
        item.Episode==0?$"《{HoldTitle(item)}》整部":$"《{HoldTitle(item)}》第 {item.Episode} 集";
    void UpdatePostingHoldControls(){
        if(!holdsReady)return;
        seriesSettings.IsEnabled=!holdBusy&&pendingHold==null;
        stopForHolds.Visibility=ContinuousRunning?Visibility.Visible:Visibility.Collapsed;
        stopForHolds.IsEnabled=!holdBusy;
        var item=holdTable.SelectedItem as PostingHold;
        string block=HoldBlock();
        bool final=item?.FinalStop==true;
        releaseFinalHold.Visibility=final?Visibility.Visible:Visibility.Collapsed;
        releaseFinalHold.IsEnabled=final&&!holdBusy&&block.Length==0;
        bool needsInspection=item is {RequiresManualCheck:true}&&MatchingInspection(item)==null;
        if(block.Length==0&&item is {CheckBlock.Length:>0})block=item.CheckBlock;
        if(item is {RemovedOriginal:true,SeriesEnabled:false,CheckBlock:""})
            block="原稿已移除，整部投稿仍关闭。请在“我的追番”开启投稿并补齐本集原片，再回来核对换源。";
        if(block.Length>0||!ReferenceEquals(item,pendingHold)){pendingHold=null;pendingSplit=null;}
        bool asking=pendingHold!=null;
        bool series=item is {Episode:0};
        bool splitValid=holdSplit.TryRead(out var preview,out string splitError);
        var selectedSplit=asking?pendingSplit:preview;
        holdSplit.Visibility=item==null||final?Visibility.Collapsed:Visibility.Visible;
        holdSplit.IsEnabled=!holdBusy&&!asking&&item!=null&&!final;
        resumeHold.Content=series?"恢复整部":item?.NeedsNewSource==true?"换源恢复":"恢复本集";
        confirmHold.Content=series?"确认恢复整部":item?.NeedsNewSource==true?"确认换源恢复":"确认恢复本集";
        checkHold.Visibility=asking||series?Visibility.Collapsed:Visibility.Visible;
        UpdateMosaicControls(item,asking);
        chooseSingleHold.Visibility=series&&!asking&&!final?Visibility.Visible:Visibility.Collapsed;
        chooseSingleHold.IsEnabled=!holdBusy&&block.Length==0&&item is {Episode:0,Series:not null,FinalStop:false};
        resumeHold.Visibility=asking||final?Visibility.Collapsed:Visibility.Visible;
        confirmHold.Visibility=cancelHold.Visibility=asking?Visibility.Visible:Visibility.Collapsed;
        checkHold.IsEnabled=!holdBusy&&block.Length==0&&item is {Episode:>0};
        resumeHold.IsEnabled=!holdBusy&&block.Length==0&&item!=null&&!final&&splitValid&&!needsInspection;
        confirmHold.IsEnabled=asking&&!holdBusy&&splitValid&&!needsInspection;
        holdTable.IsEnabled=holdFilter.IsEnabled=holdSearch.IsEnabled=!holdBusy;
        showFinalHolds.IsEnabled=!holdBusy;
        holdMessage.Foreground=holdResult.Length==0&&(final||item is {Episode:>0,NeedsNewSource:true})?CreatorVisual.Danger:
            asking?CreatorVisual.Ink:CreatorVisual.Muted;
        if(holdBusy)return;
        if(item is {FinalStop:true}){
            var unavailable=HoldBlock();
            holdMessage.Text=$"{HoldName(item)} · 合集 {item.Collection} · {item.Reason}\n"+
                (unavailable.Length>0?unavailable:holdResult.Length>0?holdResult:FinalReleaseNotice);
            return;
        }
        bool mayRejoin=ContinuousRunning&&!VerificationPending&&!CreatorProfile.Paused&&
            item is {RequiresManualCheck:true,SeriesEnabled:true,CheckBlock:""}&&
            slot!.HasCollection(item.Collection);
        holdMessage.Text=mayRejoin?"后台检查整集，其他稿件照常上传。确认副本后从普通基础版恢复，已指定分 P 的集按当前设置处理。":
            block.Length>0?(mosaicHold.IsVisible&&mosaicHold.IsEnabled?"打码和预览可独立进行。替换或恢复前，"+block:block):
            holdResult.Length>0?holdResult:
            item!=null&&!splitValid?"分 P 设置无效："+splitError:
            item==null?"选择单集或整部查看原因。普通修订用尽后，符合条件的集改用分 P。3 个不同集用尽分 P 档位仍未通过，整部最终停投，关闭追踪、下载和投稿。曾公开的集不计入。":
            (asking?"确认恢复 ":"")+HoldName(item)+$" · 合集 {item.Collection}"+(item.Aid>0?$" · av{item.Aid}":"")+"\n"+
            (series?selectedSplit is {} wholeSplit?
                "符合条件的未成功集及未来新集按分 P 投稿，每集单独成稿，单集设置优先。已公开、在审、已入集、需换源及手动停投的集不重投。"+
                    EpisodeSplitEditor.Describe(wholeSplit,true)+EpisodeSplitEditor.SeriesRule:
                "普通模式仅开启整部上传，单集保持停投，已公开、在审的稿件不重投。只投一集请点“只投指定集”。":
                (item.RemovedOriginal?"原稿已移除。核对替换原片后单独记录新文件指纹，保留旧回执。":
                    item.RequiresManualCheck?$"{item.Receipt?.Bvid} · {item.AffectedVersion} · {item.ReviewResult}。"+
                        (needsInspection?"涉色情需先换片。可用“一键打码”预览并确认替换，或自行换片后点击“核对原片”。":"仅使用刚核对的新原片。"):
                    "可沿用已核实原片或换片。")+
                (selectedSplit is {} episodeSplit?EpisodeSplitEditor.Describe(episodeSplit)+EpisodeSplitEditor.TrialRule:"")+
                (item.SeriesEnabled?"仅恢复本集。":selectedSplit!=null&&!item.RemovedOriginal?"整部上传仍关闭，仅本集按分 P 投稿，其余集继续停投。":"整部上传仍关闭，需单独恢复整部。"))+
            "不立即投稿，需重新启动全流程。";
    }
    const string FinalReleaseNotice="仅解除整部最终停投。追踪、下载和投稿仍关闭。保留单集停投和审核限制，不恢复已清理的素材，不授权重投。";
    internal async Task<string> ReleaseSelectedFinalHold(Func<string,bool> confirm){
        if(HoldBlock() is {Length:>0} unavailable)throw new InvalidOperationException(unavailable);
        if(holdTable.SelectedItem is not PostingHold {FinalStop:true} item)
            throw new InvalidOperationException("请在最终停投名单中选择一部作品。");
        var context=SeriesContext();
        using var db=new Store(RuntimePaths.Database);
        CheckSeriesChange(db,context);
        var proof=db.InspectFinalHold(context.Uid,item,context.Directory);
        var prompt=$"{context.AccountLabel}\n{HoldName(item)} · 合集 {item.Collection} · Bangumi {item.Subject}\n"+
            $"{item.Reason}\n\n{FinalReleaseNotice}\n若要继续追番，请之后在“我的追番”单独开启所需开关。\n\n确认解除最终停投？";
        if(!confirm(prompt))return "已取消，最终停投和三个开关保持不变。";
        CheckSeriesChange(db,context);
        if(!ReferenceEquals(holdTable.SelectedItem,item)||HoldBlock().Length!=0)
            throw new InvalidOperationException("所选记录、账号或目录已变化，请重新核对最终停投。");
        return await ApplySeriesChange(context,(work,_,recheck)=>
            Task.FromResult(work.ReleaseFinalHold(context.Uid,proof,context.Directory,recheck)));
    }

    async Task RunPostingHold(bool resume,EpisodeSplit? split=null){
        if(holdBusy||HoldBlock().Length>0||holdTable.SelectedItem is not PostingHold {FinalStop:false} item||
            (resume?!ReferenceEquals(pendingHold,item):item.Episode<=0)||client?.ObservedDirectory is not {} directory){
            UpdatePostingHoldControls();return;
        }
        if(resume&&(!holdSplit.TryRead(out var displayed,out string splitError)||displayed!=split)){
            pendingHold=null;pendingSplit=null;
            holdResult=splitError.Length>0?splitError:"方案已变化，请重新核对后确认。";UpdatePostingHoldControls();return;
        }
        var owner=holdUid;
        if(client.Account is not {} identity||identity.Uid!=owner)return;
        var context=new SeriesUiContext(identity,directory);
        var proof=resume?MatchingInspection(item):null;
        inspectedHold=null;
        if(resume&&item.RequiresManualCheck&&proof==null){
            pendingHold=null;pendingSplit=null;holdResult="请选择本集并重新核对替换后的原片。";
            UpdatePostingHoldControls();return;
        }
        pendingHold=null;holdBusy=true;
        holdMessage.Text=resume?"正在核对停投范围…":"正在后台核对原片与本机记录…";
        try{
            await Run(async ct=>{
                step=new(resume?"解除本机停投":"核对原片",0,item.Episode);
                var path=RuntimePaths.Database;
                string result;
                HoldInspection? inspected=null;
                try{
                    result=await Task.Run(async ()=>{
                        using var work=new Store(path);
                        ct.ThrowIfCancellationRequested();
                        if(resume&&work.RenderJobs().Any(x=>x.State=="running"))
                            throw new InvalidDataException("请等待后台出片完成，再解除停投。");
                        string Version()=>PostingHoldVersion(work,owner,work.PostingHolds(owner),
                            DirectoryVersion(owner,directory),AutoTailSettings.Read().Version);
                        var expected=resume?proof?.Version:Version();
                        void Check(){
                            RecheckSeriesUi(work,context,ct);
                            if(expected!=null&&Version()!=expected)
                                throw new InvalidDataException("停投记录、整部授权或目录已变化，请重新核对原片。");
                        }
                        Check();
                        if(!resume){
                            var source=await work.InspectPostingHoldAsync(owner,item,directory,ct).ConfigureAwait(false);
                            Check();
                            inspected=new(item,directory,source.Version,expected!);
                            return source.Message;
                        }
                        return await work.ResumeVerifiedHoldAsync(owner,item,directory,ct,split,proof?.Source,Check);
                    },ct);
                }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){
                    holdResult=status.Text=ex.Message;return;
                }
                if(closed||client?.Account?.Uid!=owner||!ReferenceEquals(directory,client.ObservedDirectory))return;
                if(resume){
                    NotifyPostingModes();
                    using var db=new Store(path);
                    UpdateReviews(db,owner);
                    InvalidateMembershipAudit();
                    holdResult=status.Text=result.Contains("重新启动全流程")?result:result+" 请重新启动全流程。";
                    if(!ct.IsCancellationRequested)await queue.UseDirectory(directory,owner);
                }else if(ReferenceEquals(holdTable.SelectedItem,item)){
                    inspectedHold=inspected;
                    holdResult=status.Text=result;
                }
            });
        }finally{
            holdBusy=false;
            if(holdUid==owner&&holdResult.Length==0)holdResult=status.Text;
            UpdatePostingHoldControls();
        }
    }
}
