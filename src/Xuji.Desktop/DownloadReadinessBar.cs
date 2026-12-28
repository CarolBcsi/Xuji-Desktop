using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

// One passive snapshot on demand. Background progress notifications share a
// cooldown, and a filter/selection change never scans the database.
sealed class DownloadReadinessBar:DockPanel {
    readonly TextBlock summary=new(){Text="正在核对下载条件…",TextWrapping=TextWrapping.Wrap,FontSize=13};
    readonly TextBlock next=new(){TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=SourceUi.Secondary};
    readonly Func<(bool Tail,bool Receiving,bool Watching)> state;
    CancellationTokenSource? pending;
    long last=long.MinValue;
    readonly Func<bool> integrated;
    public DownloadReadinessBar(Func<(bool Tail,bool Receiving,bool Watching)> state,Func<bool> integrated){
        this.state=state;
        this.integrated=integrated;
        Margin=new Thickness(0,0,0,6);
        var check=new Button{Content="核对下载条件",Name="CheckDownloadReadiness",Margin=new Thickness(5,1,3,1),
            Padding=new Thickness(8,3,8,3),VerticalAlignment=VerticalAlignment.Center,
            ToolTip="只读当前资料库，不联网、不运行媒体工具、不修改开关。"};
        SetDock(check,Dock.Right);Children.Add(check);
        Children.Add(new StackPanel{Children={summary,next}});
        check.Click+=(_,_)=>Refresh(true);
        Loaded+=(_,_)=>Refresh();
        Unloaded+=(_,_)=>pending?.Cancel();
    }
    public async void Refresh(bool force=false){
        if(!IsLoaded||!IsVisible||!force&&Environment.TickCount64<last+30000)return;
        last=Environment.TickCount64;
        pending?.Cancel();
        using var owner=new CancellationTokenSource();
        pending=owner;
        try{
            var data=await Task.Run(()=>{
                owner.Token.ThrowIfCancellationRequested();
                using var db=new Store(RuntimePaths.Database);
                return db.DownloadSummary(owner.Token);
            },owner.Token);
            if(owner.IsCancellationRequested)return;
            var live=state();
            var phase=!data.Running?"队列已停止":data.Paused?"准备已暂停":!data.PrepareMode?"主队列运行中":"准备队列运行中";
            summary.Foreground=data.Running&&!data.Paused?SourceUi.Good:SourceUi.Ink;
            summary.Text=$"{phase}　下载已关联 {data.Bound}/{data.Downloads}"+
                (data.Unbound>0?$" · 跳过未关联 {data.Unbound} 部":"")+$" · 媒体工具{(data.Encoder?"已配置":"待配置")}";
            summary.ToolTip=$"番薯精确匹配 {data.ExactPrimary} 部，可查番薯 {data.DirectSources} 部。订阅有效 {data.VerifiedFeeds} / 已授权 {data.GrantedFeeds}。\n实际下载还会核对来源、线路、分集和画质。";
            next.Text=integrated()?"按已播分集补缺。仅下载保留原片，开启投稿后自动出片。":
                live.Receiving?data.Next(live.Tail,true,live.Watching):
                data.Tracked==0?"请从「Bangumi 名单」添加要追踪的作品。":
                data.Downloads==0?"为已追踪的番剧勾选下载。":
                data.Bound==0?"请到「Bangumi 名单」核对关联，或展开下方选项关联唯一匹配项。":
                !data.Encoder?"请到「环境与路径」选择同一目录中的 FFmpeg 和 ffprobe。":
                data.Paused?"准备已暂停，点击「恢复准备」继续。":
                live.Watching?"独立查集只更新分集。请先停止独立查集，再启动全流程。":
                "右上角可启动全流程。仅接收附件请在「本地队列设置」选择「仅准备」。";
        }catch(OperationCanceledException)when(owner.IsCancellationRequested){}
        catch(Exception){
            if(owner.IsCancellationRequested)return;
            summary.Text="下载条件暂时无法核对，请刷新后重试。";
            summary.ToolTip=null;next.Text="未修改追踪、下载、投稿开关。";
        }finally{if(pending==owner)pending=null;}
    }
}
