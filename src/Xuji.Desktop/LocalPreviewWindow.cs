using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Xuji.Desktop;

public sealed class LocalPreviewWindow : Window {
    readonly MediaElement player=new(){Name="PreviewVideo",LoadedBehavior=MediaState.Manual,
        UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform};
    readonly Button play=new(){Name="PreviewPlay",Content="播放",IsEnabled=false,MinWidth=76,Margin=new Thickness(0,0,8,0)};
    readonly Button stop=new(){Name="PreviewStop",Content="停止",IsEnabled=false,MinWidth=76};
    readonly Slider seek=new(){Name="PreviewSeek",IsMoveToPointEnabled=true,IsEnabled=false,
        Minimum=0,Maximum=0,SmallChange=5,LargeChange=30,Margin=new Thickness(0,8,0,8),ToolTip="拖动进度，或用方向键前后移动 5 秒"};
    readonly TextBlock status=new(){Name="PreviewStatus",Text="仅在本机播放，不下载、不加入队列。",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock time=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(300)};
    readonly CheckBox consent=new(){Name="PreviewConsent",Content="我已获准预览此本机样片，确认不是旧系统或原始媒体",Margin=new Thickness(0,8,0,8)};
    FileStream? held;
    bool playing,updating,finished;

    public LocalPreviewWindow(string path){
        if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||path[0] is '\\' or '/'||
           path.AsSpan(2).Contains(':')||path.Any(char.IsControl)||Path.GetFullPath(path)!=path||
           !Path.GetExtension(path).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
           new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("请选择本机的完整 MP4 文件路径。");
        Title="本机样片预览 · "+Path.GetFileName(path);
        Width=880;Height=620;MinWidth=510;MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var element in new FrameworkElement[]{player,play,stop,seek,status,consent})
            RegisterName(element.Name,element);
        var root=new DockPanel{Margin=new Thickness(14)};
        var close=new Button{Content="关闭",MinWidth=76,IsCancel=true};
        close.Click+=(_,_)=>Close();
        var bar=new DockPanel();
        DockPanel.SetDock(close,Dock.Right);
        bar.Children.Add(close);bar.Children.Add(play);bar.Children.Add(stop);bar.Children.Add(time);
        var info=new TextBlock{Text=path,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=path,Margin=new Thickness(0,8,0,4)};
        var footer=new StackPanel{Children={info,MediaSurface.Notice(status,52),consent,seek,bar}};
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);root.Children.Add(new Border{Background=Brushes.Black,Child=player});
        Content=root;
        consent.Checked+=(_,_)=>play.IsEnabled=true;
        consent.Unchecked+=(_,_)=>{Release();status.Text="已取消授权，已关闭本机媒体。";};
        play.Click+=(_,_)=>{
            if(consent.IsChecked!=true)return;
            try{
                if(held==null){
                    held=OpenSample(path);
                    status.Text="正在打开本机样片…";play.IsEnabled=false;stop.IsEnabled=true;
                    player.Source=new Uri(path,UriKind.Absolute);
                    player.Play();
                }else if(playing){
                    player.Pause();Paused("已暂停");
                }else{
                    if(finished)player.Position=TimeSpan.Zero;
                    player.Play();Started();
                }
            }catch(Exception ex){Release();status.Text="无法预览："+ex.Message;}
        };
        stop.Click+=(_,_)=>{Release();status.Text="已停止播放，文件已释放。";};
        player.MediaOpened+=(_,_)=>{
            if(held==null)return;
            if(!player.HasVideo){Release();status.Text="未找到可播放的视频轨。";return;}
            if(player.NaturalDuration.HasTimeSpan)seek.Maximum=player.NaturalDuration.TimeSpan.TotalSeconds;
            seek.IsEnabled=seek.Maximum>0;play.IsEnabled=true;
            Started();
        };
        player.MediaEnded+=(_,_)=>{
            if(held==null)return;
            finished=true;Paused("播放结束");play.Content="重播";Display(seek.Maximum);
        };
        player.MediaFailed+=(_,_)=>{
            if(held==null)return;
            Release();status.Text="播放失败，请检查 MP4 文件是否完整，以及 Windows 是否支持其视频编码。";
        };
        timer.Tick+=(_,_)=>{
            if(playing&&!seek.IsMouseCaptureWithin)Display(player.Position.TotalSeconds);
        };
        seek.ValueChanged+=(_,_)=>{
            if(updating||!seek.IsEnabled||held==null)return;
            player.Position=TimeSpan.FromSeconds(seek.Value);
            if(finished){finished=false;Paused("已定位");}
            Display(seek.Value);
        };
        Closed+=(_,_)=>Release();
    }

    static FileStream OpenSample(string path){
        var chain=new Stack<string>();
        for(string? p=path;!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))chain.Push(p);
        foreach(var p in chain){
            var attr=File.GetAttributes(p);
            if((attr&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                throw new InvalidDataException("不读取链接、重解析点或未驻留本机的文件。");
            if(attr.HasFlag(FileAttributes.Directory)&&
               (Directory.Exists(Path.Combine(p,"重构交接"))||Directory.Exists(Path.Combine(p,"02-追番监控"))))
                throw new InvalidDataException("不预览旧系统目录中的文件，请选择独立样片。");
        }
        var stream=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try{
            Span<byte> header=stackalloc byte[12];
            stream.ReadExactly(header);
            if(!header[4..8].SequenceEqual("ftyp"u8))throw new InvalidDataException("文件缺少 MP4 类型标识。");
            return stream;
        }catch{stream.Dispose();throw;}
    }
    void Started(){
        finished=false;playing=true;play.Content="暂停";status.Text="正在播放 · 本机样片";timer.Start();
    }
    void Paused(string text){
        playing=false;timer.Stop();play.Content="播放";status.Text=text;
    }
    static string Clock(double seconds){
        var t=TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
    void Display(double seconds){
        updating=true;
        try{seek.Value=seconds;}finally{updating=false;}
        time.Text=Clock(seconds)+" / "+(seek.Maximum>0?Clock(seek.Maximum):"未知时长");
    }
    void Release(){
        timer.Stop();playing=finished=false;
        var file=held;held=null;
        try{player.Close();player.Source=null;}
        finally{file?.Dispose();}
        seek.IsEnabled=stop.IsEnabled=false;seek.Maximum=0;time.Text="";
        play.Content="播放";play.IsEnabled=consent.IsChecked==true;
    }
}
