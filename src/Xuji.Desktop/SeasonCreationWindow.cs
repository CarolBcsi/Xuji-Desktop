using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class SeasonCreationWindow:Window {
    internal static Func<int,CancellationToken,Task<byte[]>>? TestSeasonCover {get;set;}
    internal static Task<(string Show,long Collection)?> EnsureFirstSeasonAsync(NativeCreator client,string database,
        long uid,IReadOnlySet<string> allowedShowIds,Action guard,CancellationToken ct,bool ascending=false)=>
        client.EnsureFirstSeasonAsync(database,uid,allowedShowIds,guard,
            (db,show,user,token)=>db.FirstSeasonItem(show,user,token,ascending),async (subject,token)=>{
            if(RuntimePaths.TestDirectory!=null&&TestSeasonCover is {} local)return await local(subject,token);
            var raw=await BangumiCover.DownloadAsync(subject,token);
            return Prepare(raw).Bytes;
        },ct);
    readonly ComboBox shows=new(){DisplayMemberPath=nameof(SeasonCandidate.Label),Margin=new Thickness(0,10,0,10)};
    readonly Image preview=new(){Height=308};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)};
    readonly Button load=new(){Content="预览 Bangumi 封面与简介",Padding=new Thickness(12,6,12,6)};
    readonly Button create=new(){Content="创建并绑定合集…",Padding=new Thickness(12,6,12,6),IsEnabled=false,Margin=new Thickness(10,0,0,0)};
    readonly NativeCreator client;
    readonly string database;
    readonly long uid;
    readonly Action? guard;
    readonly CancellationTokenSource stop=new();
    byte[]? jpeg;
    string summary="";
    bool working,attempted;
    internal long? CreatedCollectionId{get;private set;}
    internal Exception? Failure{get;private set;}
    public SeasonCreationWindow(NativeCreator client,string database,string? selectedShowId=null,Action? guard=null){
        if(guard is not null&&selectedShowId is null)throw new ArgumentException("受控创建必须指定番剧。");
        CreatorVisual.WindowStyle(this);
        this.client=client;this.database=database;this.guard=guard;
        uid=client.Account!.Uid;
        Title="创建合集 · "+client.Account.Name;
        Width=660;Height=660;MinWidth=440;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        status.Foreground=CreatorVisual.Muted;preview.Visibility=Visibility.Collapsed;
        var heading=CreatorVisual.Heading("\uE710","新建番剧合集");
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,12,0,0),Children={load,create}};
        DockPanel.SetDock(heading,Dock.Top);DockPanel.SetDock(actions,Dock.Bottom);
        create.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(create,create.IsEnabled);
        Content=new DockPanel{Margin=new Thickness(18),Children={heading,actions,CreatorVisual.Card(new ScrollViewer{
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new StackPanel{Children={
                CreatorVisual.Text("选择已关联 Bangumi 且尚未绑定合集的番剧。创建前会重新核对账号、稿件和合集。"),
                shows,preview,status
            }}})}};
        using var db=new Store(database);
        var candidates=db.UnboundSeasons().OrderBy(x=>x.Title).ToArray();
        shows.SelectionChanged+=(_,_)=>{
            preview.Source=null;preview.Visibility=Visibility.Collapsed;jpeg=null;summary="";create.IsEnabled=false;
            status.Text="请预览并核对封面、标题及番季。不会自动发布视频。";
        };
        shows.ItemsSource=candidates;
        if(selectedShowId is not null&&candidates.All(x=>x.Show!=selectedShowId))
            throw new InvalidDataException("所选本地番剧已不在未绑定合集名单中，请重新读取。");
        if(candidates.Length>0)shows.SelectedIndex=selectedShowId is null?0:Array.FindIndex(candidates,x=>x.Show==selectedShowId);
        else{
            status.Text="没有可创建合集的番剧。请先在「我的追番」核实 Bangumi 关联与权限，再到「名称与合集绑定」检查已有合集。";
            shows.Visibility=load.Visibility=create.Visibility=Visibility.Collapsed;
            load.IsEnabled=false;
            actions.Children.Add(new Button{Content="关闭",IsCancel=true,Padding=new Thickness(18,6,18,6)});
            MinHeight=245;Height=275;
        }
        if(guard is not null)shows.IsEnabled=false;
        load.Click+=async(_,_)=>await Execute(false);
        create.Click+=async(_,_)=>await Execute(true);
        Closing+=(_,e)=>{if(working){e.Cancel=true;stop.Cancel();status.Text="正在停止，若已提交请先回查。";}};
        Closed+=(_,_)=>{preview.Source=null;jpeg=null;stop.Dispose();};
    }

    async Task Execute(bool write){
        if(working||attempted||shows.SelectedItem is not SeasonCandidate candidate)return;
        working=true;shows.IsEnabled=load.IsEnabled=create.IsEnabled=false;
        try{
            guard?.Invoke();
            if(!write){
                jpeg=null;preview.Source=null;preview.Visibility=Visibility.Collapsed;
                status.Text="读取 Bangumi 条目封面和简介…";
                var raw=RuntimePaths.TestDirectory is not null&&TestSeasonCover is {} localCover
                    ?await localCover(candidate.Subject,stop.Token)
                    :await BangumiCover.DownloadAsync(candidate.Subject,stop.Token);
                summary=await client.SeasonSummaryAsync(candidate.Subject,stop.Token);
                guard?.Invoke();
                var result=Prepare(raw);
                preview.Source=result.Preview;preview.Visibility=Visibility.Visible;
                using var db=new Store(database);
                db.GuardSeason(candidate);
                candidate.CheckDirectory(client.Directory??throw new InvalidDataException("请先完整同步账号。"));
                if(summary.Length==0){status.Text="尚未取得中文简介，暂缓创建。请稍后重试。";return;}
                jpeg=result.Bytes;
                var intro="合集简介（简中）\n"+summary;
                status.Text=$"{candidate.Title} · 1146 × 717 JPEG · 请确认所选番季、简介和封面使用权。\n{intro}"+
                    (db.MigrationExcluded(candidate.Show)?"\n仅创建空合集，保留原有视频上传排除，不开启投稿。":"");
                return;
            }
            if(jpeg==null||MessageBox.Show(this,$"账号 {client.Account?.Name} · UID {uid}\n新建《{candidate.Title}》并绑定至本地番剧？\n使用 Bangumi {candidate.Subject} 的预览图和已预览的简介。请确认使用权。","确认创建线上合集",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            guard?.Invoke();
            attempted=true;
            status.Text="正在复查账号全部稿件及合集，核对通过后上传封面、创建并回读…";
            var id=await client.CreateSeasonAsync(database,uid,candidate,jpeg,stop.Token,summary,guard);
            CreatedCollectionId=id;
            status.Text=$"已创建合集 {id}，已核对标题和封面并绑定本机番剧。关闭后请查看刷新结果。";
        }catch(Exception e){
            if(write&&attempted)Failure=e;
            status.Text=(e is InvalidDataException?e.Message:"本次操作未完成。")+(attempted?" 请先查看线上目录，不要重复创建。":" 请稍后重试。");
        }finally{
            working=false;
            shows.IsEnabled=!attempted&&guard is null;
            load.IsEnabled=!attempted;
            create.IsEnabled=!attempted&&jpeg!=null;
            if(stop.IsCancellationRequested)Close();
        }
    }

    internal static (BitmapSource Preview,byte[] Bytes) Prepare(byte[] raw){
        using var stream=new MemoryStream(raw);
        var src=new JpegBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnDemand).Frames[0];
        if(src.PixelWidth<80||src.PixelHeight<80||(long)src.PixelWidth*src.PixelHeight>32000000)
            throw new InvalidDataException("条目封面尺寸异常。");
        const int width=1146,height=717;
        double x=(double)width/src.PixelWidth,y=(double)height/src.PixelHeight;
        Rect Fit(double scale){
            double w=src.PixelWidth*scale,h=src.PixelHeight*scale;
            return new Rect((width-w)/2,(height-h)/2,w,h);
        }
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen()){
            dc.DrawImage(src,Fit(Math.Max(x,y)));
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(169,10,14,22)),null,new Rect(0,0,width,height));
            dc.DrawImage(src,Fit(Math.Min(x,y)));
        }
        var canvas=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        canvas.Render(visual);canvas.Freeze();
        var encoder=new JpegBitmapEncoder{QualityLevel=93};
        encoder.Frames.Add(BitmapFrame.Create(canvas));
        using var saved=new MemoryStream();encoder.Save(saved);
        return (canvas,saved.ToArray());
    }
}
