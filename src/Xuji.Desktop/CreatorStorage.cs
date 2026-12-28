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

    static long MeasureFolder(string path,CancellationToken token,string? skip=null){
        if(!Directory.Exists(path))return 0;
        MediaEngine.RejectLinks(path);
        long total=0;
        var options=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach(var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*",options)){
            token.ThrowIfCancellationRequested();
            if(string.Equals(info.FullName,skip,StringComparison.OrdinalIgnoreCase))continue;
            try{total+=info is FileInfo file?file.Length:MeasureFolder(info.FullName,token);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){}
        }
        return total;
    }
    static (long Ordinary,long Revisions,long Approved) OutputSizes(string output,string work,CancellationToken token){
        if(!Directory.Exists(output))return default;
        MediaEngine.RejectLinks(output);
        long regular=0,staged=0,saved=0;
        var opts=new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint};
        foreach(var show in new DirectoryInfo(output).EnumerateFileSystemInfos("*",opts)){
            token.ThrowIfCancellationRequested();
            if(show.FullName.Equals(work,StringComparison.OrdinalIgnoreCase))continue;
            try{
                if(show is FileInfo rootFile){regular+=rootFile.Length;continue;}
                MediaEngine.RejectLinks(show.FullName);
                foreach(var entry in ((DirectoryInfo)show).EnumerateFileSystemInfos("*",opts)){
                    token.ThrowIfCancellationRequested();
                    if(entry is FileInfo file){regular+=file.Length;continue;}
                    long size=MeasureFolder(entry.FullName,token);
                    if(entry.Name=="投稿修订")staged+=size;
                    else if(entry.Name=="已通过")saved+=size;
                    else regular+=size;
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){}
        }
        return (regular,staged,saved);
    }
    internal void OpenStorage(){
        if(closed)return;
        if(storageWindow!=null){storageWindow.Activate();return;}
        var host=new Window{Title="空间管理",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(720,SystemParameters.WorkArea.Width),Height=Math.Min(570,SystemParameters.WorkArea.Height),MinWidth=440,MinHeight=320};
        storageWindow=host;
        CreatorVisual.WindowStyle(host);
        var list=new StackPanel();
        var refresh=HoldAction("RefreshStorage","刷新占用");
        var scan=HoldAction("SweepStorage","立即检查缓存");
        var body=new StackPanel{Margin=new(18),Children={
            CreatorVisual.Text("空间管理",CreatorVisual.Ink,21,true),
            CreatorVisual.Text("登录后自动运行。每 15 分钟查漏，审核通过后提前检查。"),
            sweepText,new WrapPanel{Margin=new(0,8,0,8),Children={refresh,scan}},list,
            CreatorVisual.Text("每集优先保留最短的已通过版本，分 P 按整组保留。重复出片和明确失效的旧档自动回收。取消追踪后另行清理该剧受管文件。"),
            CreatorVisual.Text("在用文件、待核稿、待审阅副本、手动素材和独立备份会保留。目录用量包含仍有用途的文件。")}};
        var life=new CancellationTokenSource();
        host.Closed+=(_,_)=>{life.Cancel();body.Children.Clear();storageWindow=null;};
        var ct=life.Token;
        async Task Measure(){
            refresh.IsEnabled=false;
            list.Children.Clear();
            list.Children.Add(CreatorVisual.Text("正在统计本机文件…"));
            try{
                var owner=client?.Account?.Uid??0;
                var totals=await Task.Run(()=>{
                    var paths=MediaLibraryPaths.ReadForEdit();
                    var root=MediaLibraryPaths.MediaWorkRoot;
                    var lines=new List<(string Name,string Size)>();
                    void Add(string title,string folder,string? exclude=null)=>lines.Add((title,SpaceSize(MeasureFolder(folder,ct,exclude))));
                    Add("下载原片",paths.Download);
                    var sizes=OutputSizes(paths.Output,root,ct);
                    lines.Add(("普通出片",SpaceSize(sizes.Ordinary)));
                    lines.Add(("正式修订与整组分 P",SpaceSize(sizes.Revisions)));
                    lines.Add(("已通过的修订成片",SpaceSize(sizes.Approved)));
                    if(Directory.Exists(root)){
                        MediaEngine.RejectLinks(root);
                        foreach(var folder in Directory.EnumerateDirectories(root,"*",new EnumerationOptions{IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint}).Order())Add(Path.GetFileName(folder),folder);
                    }
                    if(owner>0&&RuntimePaths.IsInstalled){
                        using var store=new Store(RuntimePaths.Database);
                        var same=store.SweepDuplicateCache(owner,false,ct,int.MaxValue);
                        var approved=store.SweepReviewCache(owner,false,ct,int.MaxValue);
                        var parts=store.SweepApprovedPartCache(owner,false,ct,int.MaxValue);
                        var cuts=store.SweepInterruptedCuts(owner,false,ct,int.MaxValue);
                        lines.Add(("待逐份核实的可回收量",SpaceSize(same.Bytes+approved.Bytes+parts.Bytes+cuts.Bytes)));
                        string last=store.LatestCacheSweep();
                        if(last.Length>0)lines.Add((last,""));
                    }
                    return lines;
                },ct);
                if(ct.IsCancellationRequested)return;
                list.Children.Clear();
                foreach(var row in totals){
                    if(row.Size.Length==0){list.Children.Add(CreatorVisual.Text(row.Name));continue;}
                    var value=CreatorVisual.Text(row.Size,CreatorVisual.Accent,14,true);
                    DockPanel.SetDock(value,Dock.Right);
                    list.Children.Add(new DockPanel{Margin=new(0,3,0,3),Children={value,CreatorVisual.Text(row.Name,CreatorVisual.Ink,14)}});
                }
            }catch(Exception e)when(e is not OutOfMemoryException){
                list.Children.Clear();list.Children.Add(CreatorVisual.Text("本次统计未完成。"+e.Message));
            }finally{refresh.IsEnabled=true;}
        }
        refresh.Click+=async(_,_)=>await Measure();
        scan.Click+=(_,_)=>{if(scanSoon.CurrentCount==0)scanSoon.Release();};
        scan.IsEnabled=cacheOwner>0&&RuntimePaths.IsInstalled;
        host.Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=body};
        host.Show();
        _=Measure();
    }
}
