using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class LiveEpisodesPanel {
    readonly Button priority=new(){Name="LiveDownloadPriority",Content="优先下载此集",IsEnabled=false};
    readonly Button cancelPriority=new(){Name="LiveCancelPriority",Content="取消优先",Visibility=Visibility.Collapsed};
    readonly TextBlock priorityNote=new(){Name="LivePriorityStatus",FontSize=13,Foreground=MediaSurface.Muted,
        TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock priorityPending=new(){Name="LivePriorityPending",FontSize=13,
        TextTrimming=TextTrimming.CharacterEllipsis,Visibility=Visibility.Collapsed};
    readonly StackPanel prioritySummary=new(),priorityComparison=new(){Visibility=Visibility.Collapsed};
    readonly TextBlock originalPriority=new(){Name="LivePriorityBefore",Foreground=MediaSurface.Muted,
        TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock newPriority=new(){Name="LivePriorityAfter",FontWeight=FontWeights.SemiBold,
        TextTrimming=TextTrimming.CharacterEllipsis};
    readonly DispatcherTimer priorityPoll=new(){Interval=TimeSpan.FromSeconds(6)};
    readonly SemaphoreSlim priorityGate=new(1,1);
    Store? priorityReader;
    CancellationTokenSource? priorityRead;
    bool savingPriority,confirmReplacement;
    sealed record PrioritySelection(LiveEpisodeBook Book,LiveEpisodeShow? Show,LiveEpisodeLine? Row,WatchPriorityState State);
    PrioritySelection? prioritySelection;

    DockPanel PriorityFooter(TextBlock help){
        var foot=new DockPanel{Margin=new Thickness(0,6,0,0)};
        var commands=new WrapPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        foreach(var button in new[]{sourceDetails,priority,cancelPriority}){
            button.Margin=new Thickness(7,0,0,0);button.Padding=new Thickness(10,5,10,5);
            ToolTipService.SetShowOnDisabled(button,true);
            commands.Children.Add(button);
        }
        SourceUi.Primary(priority);
        SourceUi.AccentText(priorityPending);
        SourceUi.AccentText(newPriority);
        priority.Click+=(_,_)=>ChangePriority(false);
        // A single double-click must not agree to a replacement the user has
        // not yet seen. Normal mouse, keyboard and automation clicks still work.
        foreach(var button in new[]{priority,cancelPriority}){
            button.PreviewMouseLeftButtonDown+=(_,e)=>{if(e.ClickCount>1)e.Handled=true;};
            button.PreviewKeyDown+=(_,e)=>{
                if(e.IsRepeat&&e.Key is System.Windows.Input.Key.Return or System.Windows.Input.Key.Space)e.Handled=true;
            };
        }
        cancelPriority.Click+=(_,_)=>ChangePriority(true);
        priorityPoll.Tick+=(_,_)=>UpdatePriority(poll:true);
        help.Margin=new Thickness(0);
        prioritySummary.Children.Add(help);
        prioritySummary.Children.Add(priorityPending);
        prioritySummary.Children.Add(MediaSurface.Notice(priorityNote,65));
        priorityComparison.Children.Add(originalPriority);
        priorityComparison.Children.Add(newPriority);
        var text=new Grid{VerticalAlignment=VerticalAlignment.Center,Children={prioritySummary,priorityComparison}};
        DockPanel.SetDock(commands,Dock.Right);
        foot.Children.Add(commands);foot.Children.Add(text);
        void ArrangeActions(){
            if(foot.ActualWidth<=0)return;
            double actions=commands.Children.OfType<Button>().Where(b=>b.Visibility==Visibility.Visible)
                .Sum(b=>b.ActualWidth+b.Margin.Left+b.Margin.Right);
            bool narrow=foot.ActualWidth-actions<Math.Max(300,newPriority.FontSize*22);
            DockPanel.SetDock(commands,narrow?Dock.Bottom:Dock.Right);
            commands.HorizontalAlignment=narrow?HorizontalAlignment.Right:HorizontalAlignment.Center;
            commands.Margin=new Thickness(0,narrow?5:0,0,0);
        }
        foot.SizeChanged+=(_,_)=>ArrangeActions();
        commands.SizeChanged+=(_,_)=>ArrangeActions();
        foot.PreviewKeyDown+=(_,e)=>{
            if(!confirmReplacement||e.Key!=System.Windows.Input.Key.Escape)return;
            e.Handled=true;ChangePriority(true);
        };
        return foot;
    }

    static string PriorityLabel(string name,int season,int episode)=>$"《{name}》第 {season} 季第 {episode} 集";
    static string PriorityLabel(WatchDownloadPriority request)=>PriorityLabel(request.Title,request.Season,request.Episode);

    static string PriorityRestriction(LiveEpisodeShow? show,LiveEpisodeLine? row){
        if(show==null||row==null)return "请选择要优先下载的一集。";
        if(!show.Rows.Any(x=>ReferenceEquals(x,row))||show.Subject<=0||show.Season<=0)return "请先核实本番关联和季号。";
        if(row.HasRaw)return "已有原片，无需优先下载。";
        if(row.HasOutput)return "已有出片，无需优先下载。";
        if(row.Joined)return "本集已入合集。";
        if(row.Review&&!row.CollectionCheckOnly)return "本集待核对，请先处理进度提示。";
        if(!HasRouteContext(show,row))return "尚无已播或可用来源记录，请等待查集。";
        return "";
    }
    bool CurrentPriority(PrioritySelection view)=>IsVisible&&ReferenceEquals(book,view.Book)&&
        ReferenceEquals((shows.SelectedItem as Series)?.Show,view.Show)&&ReferenceEquals(grid.SelectedItem,view.Row);
    void ShowPriorityNote(string note){
        priorityNote.Text=note;priorityNote.ToolTip=note;
        priority.ToolTip=note;
        AutomationProperties.SetHelpText(priority,note);
    }
    void ComparePriority(bool visible){
        prioritySummary.Visibility=visible?Visibility.Collapsed:Visibility.Visible;
        priorityComparison.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(!visible){
            originalPriority.Text=newPriority.Text="";
            originalPriority.ToolTip=newPriority.ToolTip=null;
        }
    }
    static string ComparisonLine(string label,string title,int subject,int season,int episode,bool showId){
        var id=showId?$" · #{subject}":"";
        return $"{label}　第 {season} 季第 {episode} 集{id} · 《{title}》";
    }
    void ResetPriority(string note){
        prioritySelection=null;confirmReplacement=false;
        ComparePriority(false);
        priority.IsEnabled=cancelPriority.IsEnabled=false;
        priority.Content="优先下载此集";
        priorityPending.Visibility=cancelPriority.Visibility=Visibility.Collapsed;
        priorityPending.Text="";priorityPending.ToolTip=cancelPriority.ToolTip=null;
        ShowPriorityNote(note);
    }
    void PaintPriority(PrioritySelection view,string? message=null){
        prioritySelection=view;
        var state=view.State;
        var pending=state.Pending;
        bool other=pending!=null&&!state.Selected;
        priority.IsEnabled=state.Selected||state.CanRequest;
        priority.Content=state.Selected?"取消优先":confirmReplacement?"确认替换":other?"改为优先此集":"优先下载此集";
        cancelPriority.IsEnabled=other;
        cancelPriority.Visibility=other?Visibility.Visible:Visibility.Collapsed;
        cancelPriority.Content=confirmReplacement?"保留原项":"取消优先";
        ComparePriority(confirmReplacement);
        priorityPending.Visibility=pending!=null&&!confirmReplacement?Visibility.Visible:Visibility.Collapsed;
        if(pending!=null){
            string old=PriorityLabel(pending);
            priorityPending.Text=$"等待优先检查 · 第 {pending.Season} 季第 {pending.Episode} 集 · 《{pending.Title}》";
            priorityPending.ToolTip=$"{old} · Bangumi #{pending.Subject}";
            cancelPriority.ToolTip=(confirmReplacement?"保留":"取消优先检查")+old;
            if(confirmReplacement){
                var show=view.Show!;
                bool distinguish=pending.Subject!=show.Subject&&(pending.Title==show.Title||
                    pending.Title.Length>12||show.Title.Length>12);
                originalPriority.Text=ComparisonLine("原优先",pending.Title,pending.Subject,pending.Season,pending.Episode,distinguish);
                newPriority.Text=ComparisonLine("新优先",show.Title,show.Subject,show.Season,view.Row!.Episode,distinguish);
                originalPriority.ToolTip=originalPriority.Text;
                newPriority.ToolTip=newPriority.Text;
                ShowPriorityNote(originalPriority.Text+Environment.NewLine+newPriority.Text);
                return;
            }
        }
        var reason=message==null||message==state.Reason?state.Reason:message+" "+state.Reason;
        ShowPriorityNote(reason);
        if(state.Selected)priority.ToolTip="取消这次优先请求，不中断已经开始的下载。";
        if(pending!=null||state.RefreshAfter!=null)priorityPoll.Start();
    }
    void StopPriorityRead(){
        priorityPoll.Stop();
        var old=priorityRead;priorityRead=null;old?.Cancel();
    }
    void ClearPriority(){
        StopPriorityRead();ResetPriority("");
        // Dispose only after any outstanding synchronous SQLite read returns.
        // Closing or switching accounts never waits on the WPF dispatcher.
        _=Task.Run(async()=>{
            await priorityGate.WaitAsync().ConfigureAwait(false);
            try{priorityReader?.Dispose();priorityReader=null;}
            finally{priorityGate.Release();}
        });
    }
    async Task<WatchPriorityState> ReadPriority(LiveEpisodeShow? show,LiveEpisodeLine? row,string blocked,
        WatchPriorityState? previous,CancellationToken token){
        await priorityGate.WaitAsync(token).ConfigureAwait(false);
        try{
            token.ThrowIfCancellationRequested();
            var db=priorityReader??=new Store(RuntimePaths.Database);
            token.ThrowIfCancellationRequested();
            if(blocked!=""||previous!=null){
                var pending=db.GetWatchPriority();
                if(previous!=null&&pending==previous.Pending&&
                    !(previous.RefreshAfter is {} due&&due<=DateTimeOffset.UtcNow))return previous;
                if(blocked!="")return new(pending,false,show!=null&&row!=null&&
                    pending?.Matches(show.Key,show.Subject,show.Season,row.Episode)==true,blocked);
            }
            token.ThrowIfCancellationRequested();
            return db.CheckWatchPriority(show!.Key,show.Subject,show.Season,row!.Episode);
        }catch(OperationCanceledException){throw;}
        catch{
            priorityReader?.Dispose();priorityReader=null;
            token.ThrowIfCancellationRequested();throw;
        }finally{priorityGate.Release();}
    }
    async void UpdatePriority(bool poll=false,string? message=null){
        var previous=poll?prioritySelection?.State:null;
        StopPriorityRead();
        if(book==null||!IsVisible||savingPriority)return;
        var snapshot=book;
        var show=(shows.SelectedItem as Series)?.Show;
        var row=grid.SelectedItem as LiveEpisodeLine;
        string blocked=PriorityRestriction(show,row);
        if(!poll)ResetPriority(blocked!=""?blocked:"正在核对本集下载条件…");
        using var source=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var token=source.Token;priorityRead=source;
        try{
            if(!poll&&message==null)await Task.Delay(180,token);
            Task<WatchPriorityState> Read()=>Task.Run(()=>ReadPriority(show,row,blocked,previous,token),token).WaitAsync(token);
            WatchPriorityState state;
            try{state=await Read();}
            catch(Microsoft.Data.Sqlite.SqliteException ex)when(ex.SqliteErrorCode is 5 or 6){
                await Task.Delay(150,token);
                state=await Read();
            }
            var view=new PrioritySelection(snapshot,show,row,state);
            if(priorityRead!=source||token.IsCancellationRequested||!CurrentPriority(view))return;
            if(previous!=null&&ReferenceEquals(state,previous)){priorityPoll.Start();return;}
            PaintPriority(view,poll&&previous?.Pending!=state.Pending?"优先请求已变化。":message);
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            if(priorityRead!=source)return;
            ResetPriority("暂时无法核对本集，请刷新进度重试。");
        }finally{
            if(priorityRead==source)priorityRead=null;
        }
    }
    async void ChangePriority(bool secondary){
        if(savingPriority||prioritySelection is not {} view||!CurrentPriority(view))return;
        var state=view.State;
        var pending=state.Pending;
        if(secondary&&confirmReplacement){
            confirmReplacement=false;PaintPriority(view);return;
        }
        bool cancel=secondary||state.Selected;
        if(cancel?pending==null:!state.CanRequest||view.Show==null||view.Row==null)return;
        StopPriorityRead();
        if(!cancel&&pending!=null&&!confirmReplacement){
            confirmReplacement=true;PaintPriority(view);return;
        }
        savingPriority=true;
        ResetPriority(cancel?"正在取消优先请求…":"正在保存优先请求…");
        string result;
        try{
            result=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                if(cancel)return db.CancelWatchPriority(pending!)?"已取消优先。":"原请求已变化，请核对当前等待项。";
                var show=view.Show!;
                db.SetWatchPriority(show.Key,show.Subject,show.Season,view.Row!.Episode,pending?.Token);
                return "已保存。";
            });
        }catch(InvalidOperationException ex){result=ex.Message;}
        catch(Exception ex)when(ex is not OutOfMemoryException){result="优先设置未能确认，请核对当前等待项。";}
        finally{savingPriority=false;}
        UpdatePriority(message:CurrentPriority(view)?result:null);
    }
}
