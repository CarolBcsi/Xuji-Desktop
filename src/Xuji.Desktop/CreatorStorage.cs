using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed partial class CreatorWorkspace {
    Window? storageWindow;
    CancellationTokenSource? cacheLife;
    readonly SemaphoreSlim scanSoon=new(0,1);
    long cacheOwner;
    int publishedStamp;
    readonly TextBlock sweepText=CreatorVisual.Text("登录后将自动检查受管缓存。");
    static string SpaceSize(long bytes)=>bytes>=1073741824?$"{bytes/1073741824d:N2} GiB":$"{bytes/1048576d:N1} MiB";
    void WatchStorage(long uid){
        if(cacheOwner==uid&&cacheLife!=null&&!closed)return;
        cacheLife?.Cancel();
        cacheOwner=uid;
        if(uid<=0||closed||!RuntimePaths.IsInstalled)return;
        var life=cacheLife=new CancellationTokenSource();
        _=MaintainStorage(uid,life);
    }
    void AfterReview(long uid,IEnumerable<NativeReview> rows){
        if(closed||uid<=0||client?.Account?.Uid!=uid||!RuntimePaths.IsInstalled)return;
        WatchStorage(uid);
        var h=new HashCode();
        foreach(var row in rows.Where(x=>x.Passed&&x.Action==NativeReview.Public).OrderBy(x=>x.Aid))h.Add(row.Aid);
        var value=h.ToHashCode();
        if(value==publishedStamp)return;
        publishedStamp=value;
        if(scanSoon.CurrentCount==0)scanSoon.Release();
    }
    async Task MaintainStorage(long uid,CancellationTokenSource life){
        var token=life.Token;
        long overall=0;
        try{
            await Task.Delay(TimeSpan.FromSeconds(6),token);
            while(!closed&&cacheOwner==uid&&!token.IsCancellationRequested){
                scanSoon.Wait(0);
                bool more=false;
                try{
                    sweepText.Text="正在后台核对缓存，可继续使用工作台。";
                    var report=await Task.Run(()=>{
                        using var scope=MediaWorkScope.Enter(RuntimePaths.Database);
                        using var linked=MediaWorkScope.Link(token);
                        using var store=new Store(RuntimePaths.Database);
                        var ct=linked.Token;
                        var duplicates=store.SweepDuplicateCache(uid,true,ct,8);
                        var approved=store.SweepReviewCache(uid,true,ct,6);
                        var parts=store.SweepApprovedPartCache(uid,true,ct,120);
                        var cuts=store.SweepInterruptedCuts(uid,true,ct);
                        long bytes=duplicates.Bytes+approved.Bytes+parts.Bytes+cuts.Bytes;
                        string detail=$"已归档 {approved.Archived+parts.Archived} 份，回收重复副本 {duplicates.Files} 个、失效修订 {approved.Rejected} 个、已通过的冗余修订 {approved.Files-approved.Rejected} 个、分 P {parts.Files} 个、中断临时文件 {cuts.Files} 个，共 {SpaceSize(bytes)}。";
                        if(bytes>0||approved.Archived+parts.Archived>0)store.NoteCacheSweep(detail);
                        return (detail,bytes,more:duplicates.Files>=8||approved.Files+approved.Archived>=6||parts.Files+parts.Archived>=100||cuts.Files>=8);
                    },token);
                    token.ThrowIfCancellationRequested();
                    overall+=report.bytes;
                    more=report.more;
                    sweepText.Text=$"{DateTime.Now:HH:mm}  {report.detail} 本次运行共回收 {SpaceSize(overall)}。";
                }catch(Exception ex)when(ex is not OutOfMemoryException&&!token.IsCancellationRequested){
                    sweepText.Text="本轮未完成，将自动重试。"+ex.Message;
                    System.Diagnostics.Trace.TraceWarning("缓存清理延期 {0}",ex.Message);
                }
                await scanSoon.WaitAsync(more?TimeSpan.FromSeconds(4):TimeSpan.FromMinutes(15),token);
                if(!more)await Task.Delay(TimeSpan.FromSeconds(4),token);
            }
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            if(!closed&&!token.IsCancellationRequested)sweepText.Text="缓存检查已延期。"+ex.Message;
        }finally{
            if(cacheLife==life)cacheLife=null;
            life.Dispose();
        }
    }

    internal void OpenStorage(){
        if(closed)return;
        if(storageWindow!=null){
            if(storageWindow.WindowState==WindowState.Minimized)storageWindow.WindowState=WindowState.Normal;
            storageWindow.Activate();return;
        }
        var area=SystemParameters.WorkArea;
        var host=new Window{Title="空间管理",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(858,area.Width),Height=Math.Min(704,area.Height),MinWidth=Math.Min(352,area.Width),MinHeight=Math.Min(320,area.Height)};
        storageWindow=host;
        CreatorVisual.WindowStyle(host);
        var identity=client?.Account;
        long owner=identity?.Uid??0;
        var dashboard=new StorageDashboard();
        var refresh=HoldAction("RefreshStorage","刷新占用");
        var scan=HoldAction("SweepStorage","立即检查缓存");
        refresh.ToolTip="只读取下载和出片目录的文件信息，不会启动清理。";
        bool Current()=>!closed&&ReferenceEquals(storageWindow,host)&&ReferenceEquals(identity,client?.Account);
        bool CanSweep()=>Current()&&owner>0&&cacheOwner==owner&&RuntimePaths.IsInstalled;
        scan.IsEnabled=CanSweep();
        scan.ToolTip=scan.IsEnabled?"提前唤起自动清理，按下方规则核实后回收。":"请登录已安装的工作台后使用自动清理。";
        ToolTipService.SetShowOnDisabled(scan,true);
        scan.Click+=(_,_)=>{if(CanSweep()&&scanSoon.CurrentCount==0)scanSoon.Release();};
        var header=CreatorVisual.Heading("\uE7F1","空间管理",refresh);
        var policy=new StackPanel{Children={
            CreatorVisual.Text("每集优先保留最短的已通过版本，分 P 按整组保留。重复出片和明确失效的旧档自动回收。取消追踪后另行清理该剧受管文件。"),
            CreatorVisual.Text("在用文件、待核稿、待审阅副本、手动素材和独立备份会保留。目录用量包含仍有用途的文件。")}};
        var rules=new Expander{Name="StoragePolicy",Header="自动清理与保留规则",Content=policy,Margin=new(0,4,0,0)};
        var footer=new StackPanel{Children={new WrapPanel{Children={scan,
            CreatorVisual.Text("登录后每 15 分钟检查，审核通过后提前检查。")}},sweepText,rules}};
        var body=new StackPanel{Margin=new(15,12,15,12),Children={header,dashboard,CreatorVisual.Card(footer,10)}};
        host.Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body};
        CancellationTokenSource? reading=null;
        host.Closed+=(_,_)=>{
            reading?.Cancel();
            footer.Children.Remove(sweepText);
            if(ReferenceEquals(storageWindow,host))storageWindow=null;
        };
        async Task Measure(){
            if(!Current()||reading!=null)return;
            using var life=reading=new CancellationTokenSource();
            var ct=life.Token;
            refresh.IsEnabled=false;
            dashboard.Reset("正在统计下载和出片目录，可继续使用工作台。");
            try{
                var database=RuntimePaths.Database;
                var result=await Task.Run(()=>{
                    ct.ThrowIfCancellationRequested();
                    var paths=MediaLibraryPaths.Normalize(MediaLibraryPaths.ReadForEdit());
                    var summary=StorageSummary.Measure(database,owner,paths,ct);
                    var report=StorageDisplay.Build(summary,ct);
                    ct.ThrowIfCancellationRequested();
                    return (paths,report);
                },ct);
                if(!Current()||ct.IsCancellationRequested)return;
                // The dispatcher may have been busy changing the media folders
                // while the worker finished. Validate once it has yielded.
                bool same=await Task.Run(()=>database==RuntimePaths.Database&&
                    result.paths==MediaLibraryPaths.Normalize(MediaLibraryPaths.ReadForEdit()),ct);
                if(!Current()||ct.IsCancellationRequested)return;
                if(!same||database!=RuntimePaths.Database)
                    dashboard.Reset("统计期间目录设置已变化，请刷新占用。");
                else dashboard.Display(result.report);
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){}
            catch(Exception error)when(error is not OutOfMemoryException){
                if(Current()&&!ct.IsCancellationRequested)
                    dashboard.Reset("本次统计未完成。请核对下载与出片目录能否访问，稍后刷新。");
            }finally{
                reading=null;
                if(Current())refresh.IsEnabled=true;
            }
        }
        refresh.Click+=async(_,_)=>await Measure();
        host.Show();
        _=Measure();
    }
}
