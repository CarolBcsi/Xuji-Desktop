using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Do not expose the full manifest or media identifiers on a paged reply.
    internal static object? PartProgressSummary(NativePartProgressRead? report)=>report==null?null:new{
        source="local_merge_journal",total=report.Total,merged=report.MergedCount,mergePending=report.PendingCount,
        noRecord=report.Total-report.MergedCount-report.PendingCount,checkpoint=report.Checkpoint,
        checkpointExpires=report.Expires,preuploadRecheckAt=report.RecheckAt
    };
    internal static string CheckpointLabel(NativePartProgressRead progress,DateTimeOffset now){
        if(progress.Checkpoint=="pending"&&progress.Expires is {} until)
            return until<=now?"断点已过期":$"断点待核 · 保留至 {until.ToLocalTime():MM-dd HH:mm}";
        return progress.Checkpoint switch{
            "none"=>"","expired"=>"断点已过期",_=>"尚未核实能否接续"
        };
    }
    internal static string PartLabel(NativePartProgressRead progress,DateTimeOffset now){
        string label=$"分 P 明细　已合并 {progress.MergedCount}/{progress.Total} P";
        if(progress.PendingCount>0)label+=$" · {progress.PendingCount} P 合并待核";
        var checkpoint=CheckpointLabel(progress,now);
        if(checkpoint.Length>0)label+=" · "+checkpoint;
        return label;
    }
    internal static string LocalPartLine(NativePartProgressRow row){
        string label=row.State switch{
            "merged"=>"已合并"+(row.Merged is {} at?$"　{at.ToLocalTime():MM-dd HH:mm:ss}":""),
            "mergePending"=>"合并待核"+(row.Started is {} start?$"　{start.ToLocalTime():MM-dd HH:mm:ss} 已请求合并":""),
            _=>"暂无合并记录"
        };
        return $"P{row.Number}　{label}";
    }
    sealed record PartLine(NativePartProgressRow Value){
        public override string ToString()=>LocalPartLine(Value);
    }

    readonly Expander partExpander=new(){Name="ReceiptPartDetails",Visibility=Visibility.Collapsed,Margin=new(0,2,0,1)};
    readonly TextBlock partTitle=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
    readonly ListBox partLines=new(){Name="ReceiptPartLines",MaxHeight=93,MinHeight=35,FontSize=13,
        BorderThickness=new(1),BorderBrush=CreatorVisual.Edge,Margin=new(1,2,0,0)};
    CancellationTokenSource? partRequest;
    readonly SemaphoreSlim partReadSlot=new(1,1);
    DispatcherTimer? partExpiry;
    NativePartProgressRead? shownParts;
    NativePost? selectedPartPost;
    NativeIdentity? selectedPartOwner;
    string? selectedPartDatabase;
    long selectedPartGeneration=-1;
    FrameworkElement BuildPartDetails(){
        var refresh=Button("刷新记录");
        refresh.Padding=new(8,2,8,2);
        refresh.Margin=new(6,0,0,0);
        refresh.ToolTip="重新读取这一条本机回执，不请求投稿或重试。";
        refresh.Click+=(_,_)=>ReadSelectedParts(true);
        var hint=CreatorVisual.Text("合并仅表示文件传输进度。整稿结果看上方回执。");
        var strip=new DockPanel();
        DockPanel.SetDock(refresh,Dock.Right);
        strip.Children.Add(refresh);strip.Children.Add(hint);
        partExpander.Header=partTitle;
        partExpander.Content=new StackPanel{Margin=new(16,2,0,0),Children={strip,partLines}};
        partExpander.Expanded+=(_,_)=>{UpdatePartTitle();BindPartLines();};
        partExpander.Collapsed+=(_,_)=>partLines.ItemsSource=null;
        VirtualizingPanel.SetIsVirtualizing(partLines,true);
        VirtualizingPanel.SetVirtualizationMode(partLines,VirtualizationMode.Recycling);
        AutomationProperties.SetName(partLines,"分段合并时间和状态");
        journal.IsVisibleChanged+=(_,_)=>ReadSelectedParts();
        IdentityChanged+=owner=>{if(!ReferenceEquals(owner,selectedPartOwner))ForgetParts();};
        return partExpander;
    }
    void StopPartExpiry(){
        if(partExpiry==null)return;
        partExpiry.Stop();
        partExpiry.Tick-=ExpirePartTitle;
        partExpiry=null;
    }
    void ExpirePartTitle(object? sender,EventArgs args){
        if(!ReferenceEquals(sender,partExpiry))return;
        if(closed||!journal.IsVisible||!ReferenceEquals(client?.Account,selectedPartOwner)||
           selectedPartDatabase!=RuntimePaths.Database||journal.SelectedItem is not NativeReceiptView current||
           current.LocalReceipt!=selectedPartPost){
            ForgetParts();
            return;
        }
        // No database read, including when the dispatcher wakes after sleep.
        UpdatePartTitle();
    }
    void UpdatePartTitle(){
        StopPartExpiry();
        var now=DateTimeOffset.UtcNow;
        partTitle.Text=shownParts is {} data?PartLabel(data,now):"";
        AutomationProperties.SetName(partExpander,partTitle.Text);
        if(shownParts is not {Checkpoint:"pending",Expires:{} until}||until<=now)return;
        partExpiry=new DispatcherTimer(DispatcherPriority.Background,Dispatcher){
            Interval=TimeSpan.FromMilliseconds(Math.Ceiling((until-now).TotalMilliseconds))};
        partExpiry.Tick+=ExpirePartTitle;
        partExpiry.Start();
    }
    void BindPartLines(){
        if(shownParts is not {} data||!partExpander.IsExpanded)return;
        partLines.ItemsSource=data.Parts.Select(p=>new PartLine(p)).ToArray();
    }
    void CancelPartRead(){
        var previous=partRequest;
        partRequest=null;
        previous?.Cancel();
    }
    void ForgetParts(){
        CancelPartRead();
        selectedPartPost=null;selectedPartGeneration=-1;selectedPartOwner=null;selectedPartDatabase=null;
        shownParts=null;partLines.ItemsSource=null;
        partExpander.IsExpanded=false;partExpander.Visibility=Visibility.Collapsed;
        UpdatePartTitle();
    }
    void ShowPartDetails(NativePartProgressRead data){
        shownParts=data;
        UpdatePartTitle();
        partExpander.Visibility=Visibility.Visible;
        BindPartLines();
    }
    async void ReadSelectedParts(bool refresh=false){
        if(closed||journalUpdating||!journal.IsVisible||journal.SelectedItem is not NativeReceiptView{LocalReceipt:{} post}||
           journalOwner is not {} owner||!ReferenceEquals(owner,client?.Account)||owner.Uid!=journalUid||
           post.Uid!=journalUid||post.Episode<=0||post.Collection<=0){
            ForgetParts();
            return;
        }
        string path=RuntimePaths.Database;
        bool same=selectedPartPost==post&&ReferenceEquals(selectedPartOwner,owner)&&selectedPartDatabase==path;
        if(!refresh&&same&&selectedPartGeneration==journalGeneration)return;
        if(!same)ForgetParts();
        else CancelPartRead();
        using var ticket=partRequest=new CancellationTokenSource();
        var generation=selectedPartGeneration=journalGeneration;
        selectedPartPost=post;selectedPartOwner=owner;selectedPartDatabase=path;
        bool Current()=>!ticket.IsCancellationRequested&&ReferenceEquals(ticket,partRequest)&&!closed&&journal.IsVisible&&
            journalGeneration==generation&&ReferenceEquals(client?.Account,owner)&&ReferenceEquals(journalOwner,owner)&&
            owner.Uid==journalUid&&path==RuntimePaths.Database&&
            journal.SelectedItem is NativeReceiptView current&&current.LocalReceipt==post;
        try{
            // Coalesce navigation and cancel superseded waiters. A slow disk
            // cannot accumulate concurrent connections for consecutive keys.
            if(!refresh)await Task.Delay(120,ticket.Token);
            await partReadSlot.WaitAsync(ticket.Token);
            NativePartProgressRead? data;
            try{
                if(!Current())return;
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ticket.Token);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                data=await Task.Run(()=>Store.PreviewPartProgress(path,post,limit.Token),limit.Token);
                limit.Token.ThrowIfCancellationRequested();
            }finally{partReadSlot.Release();}
            if(!Current())return;
            if(data==null){ForgetParts();return;}
            ShowPartDetails(data);
        }catch(OperationCanceledException)when(ticket.IsCancellationRequested){}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            if(Current()){
                ForgetParts();
                journalDetail.Text+=" · 本机分 P 记录暂不可读";
            }
        }finally{
            if(ReferenceEquals(partRequest,ticket)){
                if(!Current())ForgetParts();
                else partRequest=null;
            }
        }
    }
}
