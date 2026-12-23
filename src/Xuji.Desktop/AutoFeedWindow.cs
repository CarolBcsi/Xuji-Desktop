using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class AutoFeedWindow : Window {
    readonly string show;
    readonly int season;
    readonly TextBlock episode=Note("AutoFeedEpisode"),source=Note("AutoFeedSource"),status=Note("AutoFeedStatus");
    readonly TextBox tail=new(){Name="AutoFeedTail",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(5),Padding=new Thickness(6),IsUndoEnabled=false};
    readonly Button refresh=ActionButton("Refresh","重新选集"),pick=ActionButton("Pick","指定片尾…"),
        start=ActionButton("Start","下载这一集并交给出片队列"),cancel=ActionButton("Cancel","取消下载");
    readonly ProgressBar bar=new(){Height=5,Margin=new Thickness(5),Visibility=Visibility.Hidden};
    readonly CheckBox consent=new(){Name="AutoFeedConsent",Margin=new Thickness(5,12,5,8),
        Content=Note("","我有权从上面的站点下载并处理这一集，并已核对片尾素材。授权只适用于本次任务。")};
    AutoFeedRoute? choice;
    CancellationTokenSource? work;
    bool loading;

    static TextBlock Note(string id,string value="")=>new(){Name=id,Text=value,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(5),VerticalAlignment=VerticalAlignment.Center};
    static Button ActionButton(string id,string value)=>new(){Name="AutoFeed"+id,Content=value,
        Padding=new Thickness(12,6,12,6),Margin=new Thickness(5)};

    public AutoFeedWindow(string show,int season){
        this.show=show;this.season=season;
        Title="按来源顺序自动接收 · 第 "+season+" 季";Width=665;Height=545;MinWidth=470;MinHeight=390;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{episode,source,status,tail,refresh,pick,start,cancel,consent})
            RegisterName(el.Name,el);
        episode.FontSize=19;episode.FontWeight=FontWeights.SemiBold;
        var heading=new DockPanel();
        DockPanel.SetDock(refresh,Dock.Right);heading.Children.Add(refresh);heading.Children.Add(episode);
        var path=new DockPanel();
        DockPanel.SetDock(pick,Dock.Right);path.Children.Add(pick);path.Children.Add(tail);
        var panel=new StackPanel{Margin=new Thickness(20),Children={
            heading,source,
            Note("","先启动准备接收，开启该番追踪和下载。按来源顺序接收可信缺集的正片 MP4，字幕未标注不会拦截。另设版本限定时暂停此通道。"),
            Note("","拼接片尾 · 优先沿用本季唯一使用过的片尾"),path,
            Note("","这里会实际联网下载，已校验的附件可复用。来源或集号变化时停止，不会自动换站、上传或投稿。"),
            consent,new WrapPanel{Children={start,cancel}},bar,status
        }};
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Loaded+=async (_,_)=>await Preview();
        refresh.Click+=async (_,_)=>await Preview();
        pick.Click+=(_,_)=>PickTail();
        consent.Checked+=(_,_)=>UpdateControls();
        consent.Unchecked+=(_,_)=>UpdateControls();
        start.Click+=async (_,_)=>await Prepare();
        cancel.Click+=(_,_)=>Cancel();
        Closing+=(_,e)=>{if(work!=null){e.Cancel=true;Cancel();}};
        UpdateControls();
    }

    void UpdateControls(){
        refresh.IsEnabled=pick.IsEnabled=!loading&&work==null;
        consent.IsEnabled=refresh.IsEnabled&&choice!=null&&tail.Text.Length>0;
        start.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        cancel.IsEnabled=work is {IsCancellationRequested:false};
        bar.IsIndeterminate=loading||work!=null;
        bar.Visibility=bar.IsIndeterminate?Visibility.Visible:Visibility.Hidden;
    }
    static string LocalTail(string path){
        var file=ShelfFiles.Sample(Path.GetDirectoryName(path)??"",Path.GetFileName(path));
        if(!File.Exists(file)||new FileInfo(file).Length==0)throw new InvalidDataException("请指定有效的本机 MP4 片尾。");
        return file;
    }
    void PickTail(){
        if(work!=null||loading)return;
        consent.IsChecked=false;
        var dialog=new OpenFileDialog{Title="指定本机片尾",Filter="MP4 视频|*.mp4",AddToRecent=false,
            CheckFileExists=true,Multiselect=false,DereferenceLinks=false};
        try{
            if(dialog.ShowDialog(this)!=true)return;
            tail.Text=LocalTail(dialog.FileName);
            if(choice!=null)status.Text="已更新片尾，请核对来源与授权。";
        }catch(Exception){tail.Clear();status.Text="无法读取片尾，请使用本机独立目录内的普通 MP4 文件。";}
        finally{UpdateControls();}
    }
    async Task Preview(){
        if(work!=null||loading)return;
        loading=true;choice=null;consent.IsChecked=false;UpdateControls();
        episode.Text=$"{show} · 第 {season} 季";source.Text="正在按优先级匹配缺集…";status.Text="";
        bool suggest=tail.Text.Length==0;
        try{
            var result=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var route=db.NextFeedRoute(show,season);
                string file="";
                if(suggest){
                    var prior=db.Intakes().Where(x=>x.Show==show&&x.Season==season)
                        .Select(x=>x.Tail).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
                    if(prior.Length==1){
                        try{file=LocalTail(prior[0]);}
                        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){}
                    }
                }
                return (route,file);
            });
            choice=result.route;
            var item=choice.Route;
            episode.Text=$"{item.Title} · 第 {item.Season} 季 第 {item.Episode} 集";
            source.Text=$"来源：{item.Provider}  ·  字幕：{choice.Language}  ·  下载站点：{choice.Host}";
            if(suggest)tail.Text=result.file;
            status.Text=tail.Text==""?"请先指定片尾，正片已按规则选定。":"已自动选集，尚未开始下载。";
        }catch(Exception ex){
            source.Text="暂时没有可接收的任务";
            status.Text=ex is InvalidOperationException or InvalidDataException?ex.Message:"未能读取本机来源记录，请刷新后重试。";
        }finally{loading=false;UpdateControls();}
    }
    void Cancel(){
        if(work is not {IsCancellationRequested:false} current)return;
        status.Text="正在取消，等待接收结果。已入队的任务不会撤销。";
        current.Cancel();UpdateControls();
    }
    async Task Prepare(){
        if(work!=null||loading||choice is not {} item||consent.IsChecked!=true||tail.Text=="")return;
        string file=tail.Text;
        using var cts=new CancellationTokenSource();
        work=cts;choice=null;consent.IsChecked=false;UpdateControls();
        status.Text="正在复核来源、授权范围和缺集证据…";
        var progress=new Progress<long>(bytes=>{
            if(work==cts&&!cts.IsCancellationRequested)status.Text=$"接收进度：{bytes/1048576d:N1} MiB · {item.Host}";
        });
        try{
            long id=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.PrepareAutoFeedAsync(item,LocalTail(file),true,cts.Token,progress);
            },cts.Token);
            status.Text=$"第 {item.Route.Episode} 集已交给接收队列 #{id}。可在主窗查看出片进度，尚未投稿。";
        }catch(OperationCanceledException)when(cts.IsCancellationRequested){
            status.Text="已取消本次接收。请核对队列，再重新选集。";
        }catch(Exception ex){
            status.Text=ex is InvalidOperationException or InvalidDataException?ex.Message:
                "接收未完成。请检查网络、可用空间及片尾，再核对队列并重新选集。";
        }finally{work=null;UpdateControls();}
    }
}
