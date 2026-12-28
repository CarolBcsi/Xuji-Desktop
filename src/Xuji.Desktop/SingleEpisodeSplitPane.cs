using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

// This view never owns the series-wide resume button. A returned episode
// keeps the exact selected receipt, even when the same title appears twice.
internal sealed record SingleEpisodeChoice(int Episode,PostingHold? Returned){
    public string Label=>$"第 {Episode} 集  ·  "+(Returned==null?"本地原片，尚未投稿":
        Returned.NeedsNewSource?"旧稿退回，需换原片":"旧稿退回，核对原片");
}
internal sealed record SingleEpisodeRequest(SingleEpisodeChoice Choice,EpisodeSplit Split,string Version);

internal sealed class SingleEpisodeSplitPane:Border {
    readonly ComboBox episodes=new(){Name="SingleHoldEpisode",MinWidth=215,MaxWidth=310,
        DisplayMemberPath=nameof(SingleEpisodeChoice.Label),MaxDropDownHeight=265,Margin=new(0,0,12,0)};
    readonly EpisodeSplitEditor recipe=new("SingleHoldSplit",false){Margin=new(0,8,0,6)};
    readonly TextBlock note=CreatorVisual.Text("");
    readonly Button back=ActionButton("SingleHoldBack","返回停投名单");
    readonly Button change=ActionButton("SingleHoldChange","返回调整");
    readonly Button check=ActionButton("SingleHoldCheck","核对本集");
    readonly Button save=ActionButton("SingleHoldSave","确认仅投本集");
    readonly TaskCompletionSource<SingleEpisodeRequest?> completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Func<SingleEpisodeChoice,CancellationToken,Task<(string Message,string Version)>> inspect;
    readonly CancellationTokenSource stop=new();
    SingleEpisodeRequest? preview;
    bool busy;

    static Button ActionButton(string name,string text)=>new(){Name=name,Content=text,Padding=new(12,4,12,4),Margin=new(0,0,7,0)};

    internal static SingleEpisodeChoice[] Options(PostingHold series,PostingHold[] rows,int[] fresh){
        if(series is not {Episode:0,Aid:0,Series:not null})return [];
        var held=rows.Where(x=>x.Collection==series.Collection&&x.Episode>0).ToLookup(x=>x.Episode);
        var returned=held.Where(g=>g.Count()==1).Select(g=>g.First()).Where(x=>
            x.ShowId==series.ShowId&&x.Subject==series.Subject&&!x.SeriesEnabled&&!x.RemovedOriginal&&
            x.Aid>0&&x.Review is {PendingEdit:null} review&&review.Uid==series.Series.Uid&&
            review.Aid==x.Aid&&review.Collection==series.Collection&&review.Episode==x.Episode&&
            review.Action is NativeReview.Stop or NativeReview.SexualHold&&!NativeReview.SubmissionForbidden(review.Reason));
        return fresh.Where(n=>n is >0 and <=99999&&!held.Contains(n)).Distinct().Select(n=>new SingleEpisodeChoice(n,null))
            .Concat(returned.Select(r=>new SingleEpisodeChoice(r.Episode,r))).OrderBy(x=>x.Episode).ToArray();
    }

    internal SingleEpisodeSplitPane(string title,SingleEpisodeChoice[] options,
        Func<SingleEpisodeChoice,CancellationToken,Task<(string Message,string Version)>> inspect){
        this.inspect=inspect;
        Name="SingleEpisodeSplitPane";
        Background=CreatorVisual.Surface;
        CornerRadius=new(9);
        Padding=new(12,8,12,8);
        var root=new DockPanel();
        var heading=CreatorVisual.Text("只投指定集  ·  "+title,CreatorVisual.Ink,16,true);
        heading.TextWrapping=TextWrapping.NoWrap;
        heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.ToolTip=heading.Text;
        DockPanel.SetDock(heading,Dock.Top);
        root.Children.Add(heading);
        var actions=new WrapPanel{Margin=new(0,7,0,0),Children={back,change,check,save}};
        DockPanel.SetDock(actions,Dock.Bottom);
        root.Children.Add(actions);
        var selection=new WrapPanel{Margin=new(0,8,0,0),Children={
            CreatorVisual.Text("指定单集  ",CreatorVisual.Ink,13,true),episodes,
            CreatorVisual.Text("仅本集试投一次，其他集仍停投",CreatorVisual.Ink,13,true)
        }};
        AutomationProperties.SetName(episodes,"选择本地未投稿或已退回的单集");
        note.Name="SingleHoldNote";
        var details=new StackPanel{Children={selection,recipe,note}};
        root.Children.Add(new ScrollViewer{Content=details,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Child=root;
        episodes.ItemsSource=options;episodes.SelectedIndex=-1;
        episodes.SelectionChanged+=(_,_)=>Update();
        recipe.Changed+=Update;
        back.Click+=(_,_)=>Cancel();
        change.Click+=(_,_)=>{preview=null;Update();episodes.Focus();};
        check.Click+=async(_,_)=>await Verify();
        save.Click+=(_,_)=>{
            if(!busy&&preview!=null&&!stop.IsCancellationRequested&&ReferenceEquals(episodes.SelectedItem,preview.Choice)&&
               recipe.TryRead(out var current,out _)&&current==preview.Split)completion.TrySetResult(preview);
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape||episodes.IsDropDownOpen)return;
            if(preview!=null){preview=null;Update();}else Cancel();
            e.Handled=true;
        };
        Unloaded+=(_,_)=>Cancel();
        IsVisibleChanged+=(_,args)=>{if(args.NewValue is false)Cancel();};
        CreatorVisual.SetAction(check,true);
        CreatorVisual.SetAction(save,true);
        Update();
    }
    void Cancel(){
        if(completion.Task.IsCompleted)return;
        stop.Cancel();
        if(!busy)completion.TrySetResult(null);
    }
    internal async Task<SingleEpisodeRequest?> Choose(CancellationToken ct){
        using var registration=ct.Register(()=>Dispatcher.InvokeAsync(Cancel));
        try{return await completion.Task;}
        finally{stop.Dispose();}
    }
    void Update(){
        bool asking=preview!=null;
        bool valid=recipe.TryRead(out var plan,out var issue)&&plan!=null;
        var choice=episodes.SelectedItem as SingleEpisodeChoice;
        check.Visibility=asking?Visibility.Collapsed:Visibility.Visible;
        change.Visibility=save.Visibility=asking?Visibility.Visible:Visibility.Collapsed;
        recipe.IsEnabled=episodes.IsEnabled=!asking&&!busy&&episodes.Items.Count>0;
        check.IsEnabled=!busy&&valid&&choice!=null;
        save.IsEnabled=asking&&!busy;
        note.Foreground=valid?CreatorVisual.Muted:CreatorVisual.Danger;
        note.Text=busy?"正在核对本地原片和账号目录…":
            episodes.Items.Count==0?"没有可选择的本地单集。请确认原片、集号及目录，已公开或在审的稿件不会重投。":
            !valid?issue:choice==null?"请选择一集。每段原片可设置分、秒、浮动范围及独立片尾。":
            $"第 {choice.Episode} 集 · "+EpisodeSplitEditor.Describe(plan!)+EpisodeSplitEditor.TrialRule+
            (choice.Returned?.NeedsNewSource==true?" 须先替换本集原片。":"");
    }
    async Task Verify(){
        if(busy||preview!=null||episodes.SelectedItem is not SingleEpisodeChoice choice||
           !recipe.TryRead(out var split,out _)||split==null)return;
        busy=true;Update();
        string outcome;
        try{
            var proof=await inspect(choice,stop.Token);
            if(proof.Version.Length==0)throw new InvalidDataException("未核实原片，请重新核对。");
            preview=new(choice,split,proof.Version);
            save.Content=$"确认仅投第 {choice.Episode} 集";
            outcome=proof.Message+" 确认后仅保存本集方案，重新启动全流程后生效。";
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            outcome=ex is InvalidDataException or InvalidOperationException?ex.Message:"未完成原片核对，请检查本地原片或重新同步。";
        }finally{
            busy=false;
            if(stop.IsCancellationRequested)completion.TrySetResult(null);
        }
        if(stop.IsCancellationRequested)return;
        Update();
        if(preview==null)note.Foreground=CreatorVisual.Danger;
        note.Text=preview==null?outcome:note.Text+" "+outcome;
        if(preview!=null)change.Focus();
    }
}

public sealed partial class CreatorWorkspace {
    async Task ChooseSinglePostingHold(Grid panes,FrameworkElement page){
        if(holdBusy||pendingHold!=null||HoldBlock().Length>0||
           holdTable.SelectedItem is not PostingHold {Episode:0,Aid:0,Series:not null} series||
           client is not {Account:{} owner,ObservedDirectory:{} directory} active||owner.Uid!=holdUid)return;
        var uid=owner.Uid;
        var label=HoldTitle(series);
        string response="";
        string path=RuntimePaths.Database;
        holdBusy=true;
        holdMessage.Text="正在核对已退回的稿件和可选择的本地单集…";
        try{
            await Run(async ct=>{
                step=new("核对单集分 P 范围",0,0);
                bool Current()=>!closed&&ReferenceEquals(client,active)&&ReferenceEquals(active.Account,owner)&&
                    ReferenceEquals(active.ObservedDirectory,directory)&&!CreatorProfile.Paused&&
                    DateTimeOffset.UtcNow-directory.Captured<=TimeSpan.FromMinutes(40)&&directory.Captured<=DateTimeOffset.UtcNow;
                string Version(Store work)=>PostingHoldVersion(work,uid,work.PostingHolds(uid),null,AutoTailSettings.Read().Version);
                void Recheck(Store work,string? version=null){
                    ct.ThrowIfCancellationRequested();
                    if(!Current()||work.Control().Intent!="stopped"||work.RenderJobs().Any(x=>x.State=="running")||
                       version!=null&&Version(work)!=version)
                        throw new InvalidDataException("账号、目录、停投名单或出片设置有变化，请重新核对本集。");
                }
                try{
                    var (options,version)=await Task.Run(()=>{
                        using var work=new Store(path);
                        Recheck(work);
                        string key=Version(work);
                        var rows=work.PostingHolds(uid);
                        if(!rows.Contains(series))throw new InvalidDataException("整部停投状态已变化，请重新选择。");
                        var fresh=work.FreshSingleSplitEpisodes(uid,series,directory,ct);
                        Recheck(work,key);
                        return (SingleEpisodeSplitPane.Options(series,rows,fresh),key);
                    },ct);
                    if(!Current()||!page.IsVisible||!ReferenceEquals(holdTable.SelectedItem,series))return;
                    Task<(string Message,string Version)> Inspect(SingleEpisodeChoice choice,CancellationToken token)=>
                        Task.Run(async ()=>{
                            using var work=new Store(path);
                            Recheck(work,version);
                            if(choice.Returned is {} returned){
                                var result=await work.InspectPostingHoldAsync(uid,returned,directory,token).ConfigureAwait(false);
                                Recheck(work,version);
                                return (result.Message,result.Version);
                            }
                            var digest=await work.FreshSingleSplitDigestAsync(uid,series,choice.Episode,directory,token).ConfigureAwait(false);
                            Recheck(work,version);
                            return ("原片和未投稿状态已核实。",digest);
                        },token);
                    var picker=new SingleEpisodeSplitPane(label,options,Inspect);
                    reviewRecords.IsEnabled=showHolds.IsEnabled=false;
                    bar.IsIndeterminate=false;
                    status.Text="请选择一集设置分 P。其他集仍停投。";
                    page.Visibility=Visibility.Collapsed;
                    panes.Children.Add(picker);
                    SingleEpisodeRequest? selection;
                    try{selection=await picker.Choose(ct);}
                    finally{
                        panes.Children.Remove(picker);
                        page.Visibility=Visibility.Visible;
                        reviewRecords.IsEnabled=showHolds.IsEnabled=true;
                    }
                    if(selection==null||!Current()||!options.Contains(selection.Choice)){
                        response=status.Text="未保存分 P，停投范围未变。";
                        return;
                    }
                    int episode=selection.Choice.Episode;
                    bar.IsIndeterminate=true;
                    step=new("只恢复指定单集分 P",0,episode);
                    status.Text=holdMessage.Text=$"正在核验第 {episode} 集并保存分 P 方案…";
                    var message=await Task.Run(async ()=>{
                        using var work=new Store(path);
                        void Validate()=>Recheck(work,version);
                        Validate();
                        return selection.Choice.Returned is {} returned?
                            await work.ResumeVerifiedHoldAsync(uid,returned,directory,ct,selection.Split,selection.Version,Validate).ConfigureAwait(false):
                            await work.ResumeFreshSingleSplitAsync(uid,series,episode,directory,selection.Split,ct,Validate,selection.Version).ConfigureAwait(false);
                    },ct);
                    if(!Current())return;
                    using var db=new Store(path);
                    UpdateReviews(db,uid);
                    InvalidateMembershipAudit();
                    response=status.Text=message;
                    if(!ct.IsCancellationRequested)await queue.UseDirectory(directory,uid);
                }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException){
                    response=status.Text=ex.Message;
                }
            });
        }finally{
            holdBusy=false;
            if(!closed&&uid==holdUid)holdResult=response.Length>0?response:status.Text;
            UpdatePostingHoldControls();
        }
    }
}
