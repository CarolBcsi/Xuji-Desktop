using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class VideoCoverPanel:UserControl {
    readonly TextBlock label=CreatorVisual.Text("",CreatorVisual.Muted);
    readonly WrapPanel choices=new();
    readonly Button again=new(){Content="换一批",Margin=new Thickness(6,3,0,3),Padding=new Thickness(10,4,10,4)};
    CancellationTokenSource? pending;
    Task sampling=Task.CompletedTask;
    string path="",proof="";
    string? rawPath;
    byte[]? selected;
    bool manualSelection,applyingPreference;
    PostingCoverMode preferred;
    VideoCoverFrame[] available=[];
    internal void Prefer(PostingCoverMode mode){
        preferred=mode;
        // Keep the latest default for the next sample batch. A user choice
        // belongs to this file and digest until Reset or an explicit resample.
        if(manualSelection||available.Length==0)return;
        var next=PostingPreferences.SelectFrame(available,preferred);
        var index=Array.IndexOf(available,next);
        if(index>=0&&index<choices.Children.Count&&choices.Children[index] is RadioButton choice){
            applyingPreference=true;
            try{choice.IsChecked=true;}finally{applyingPreference=false;}
        }
    }
    bool deferred;
    readonly List<Image> thumbnails=new();
    internal delegate Task<(VideoCoverFrame[]? Frames,bool Verified)> FrameSampler(
        string file,string digest,string? source,CancellationToken ct);
    readonly FrameSampler sample;
    public VideoCoverPanel():this(SampleLocal){}
    internal VideoCoverPanel(FrameSampler sample){
        this.sample=sample;
        var head=new DockPanel{Margin=new Thickness(0,4,0,5)};
        DockPanel.SetDock(again,Dock.Right);
        head.Children.Add(again);head.Children.Add(label);
        Content=new StackPanel{Children={head,choices}};
        again.Click+=(_,_)=>LoadVideo(path,proof,rawPath);
        choices.SizeChanged+=(_,_)=>Resize();
        IsVisibleChanged+=(_,_)=>{if(IsVisible)StartSampling();};
        Reset();
    }
    void Resize(){
        double width=choices.ActualWidth;
        if(width<=0)return;
        var cell=Math.Max(1,Math.Floor(width/(width>=362?3:2)));
        choices.ItemWidth=cell;
        foreach(var thumb in thumbnails)thumb.Height=Math.Max(34,(cell-16)*9/16);
    }
    public void Reset(){
        pending?.Cancel();pending=null;
        deferred=false;sampling=Task.CompletedTask;
        path=proof="";rawPath=null;selected=null;available=[];manualSelection=false;
        foreach(var thumb in thumbnails)thumb.Source=null;
        thumbnails.Clear();choices.Children.Clear();
        Visibility=Visibility.Collapsed;
    }
    public byte[]? Selected(string file,string digest)=>path==file&&proof==digest?selected:null;
    public async Task<byte[]?> SelectedAsync(string file,string digest,CancellationToken ct){
        if(path!=file||proof!=digest)return null;
        StartSampling();
        await sampling.WaitAsync(ct);
        return Selected(file,digest);
    }
    public void LoadVideo(string file,string digest,string? source=null){
        Reset();
        path=file;proof=digest;rawPath=source;
        deferred=true;
        Visibility=Visibility.Visible;
        if(IsVisible)StartSampling();
    }
    // A hidden workbench may have ranked a video. Run FFmpeg only when its
    // preview is shown or an authorized submission actually needs the cover.
    void StartSampling(){
        if(!deferred||path.Length==0)return;
        deferred=false;
        sampling=SampleAsync(path,proof,rawPath);
    }
    static Image Thumbnail(byte[] jpeg){
        var thumb=new Image{Height=70,Stretch=Stretch.UniformToFill,ClipToBounds=true};
        thumb.IsVisibleChanged+=(_,_)=>{
            if(!thumb.IsVisible){thumb.Source=null;return;}
            try{
                using var stream=new MemoryStream(jpeg,false);
                var image=new BitmapImage();
                image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                image.StreamSource=stream;image.DecodePixelWidth=240;image.EndInit();image.Freeze();
                thumb.Source=image;
            }catch(Exception e)when(e is IOException or FileFormatException or NotSupportedException or ArgumentException){
                thumb.ToolTip="缩略图读取失败，可重新抽帧。";
            }
        };
        return thumb;
    }
    static Task<(VideoCoverFrame[]? Frames,bool Verified)> SampleLocal(string file,string digest,string? source,CancellationToken ct)=>
        Task.Run<(VideoCoverFrame[]?,bool)>(async()=>{
            string? encoder;
            double? seconds;
            using(var db=new Store(RuntimePaths.Database)){
                encoder=db.ConfiguredEncoder();
                if(encoder==null)return (null,false);
                seconds=await db.CoverProgrammeAsync(encoder,file,digest,ct,source).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            var frames=await VideoCoverFrames.SampleAsync(encoder,file,ct,seconds).ConfigureAwait(false);
            return (frames,seconds.HasValue);
        },ct);
    async Task SampleAsync(string file,string digest,string? source){
        label.Text="视频封面 · 正在从本地成片抽帧…";
        again.IsEnabled=false;
        using var operation=new CancellationTokenSource();
        pending=operation;
        try{
            var (frames,verified)=await sample(file,digest,source,operation.Token);
            if(operation.IsCancellationRequested)return;
            if(frames==null){label.Text="请在环境与路径配置 FFmpeg 后重试。";return;}
            var range=verified?"正片范围已核":"正片边界待核，请确认画面";
            foreach(var frame in frames){
                var thumb=Thumbnail(frame.Jpeg);thumbnails.Add(thumb);
                var time=TimeSpan.FromSeconds(frame.Seconds).ToString(@"hh\:mm\:ss");
                var option=new RadioButton{Margin=new Thickness(0,0,5,5),VerticalContentAlignment=VerticalAlignment.Center,
                    ToolTip="选作视频封面 · "+time,Content=new StackPanel{Children={
                        thumb,new TextBlock{Text=time,FontSize=12,Margin=new Thickness(0,3,0,0),HorizontalAlignment=HorizontalAlignment.Center}}}};
                option.SetResourceReference(StyleProperty,"Creator.Cover");
                System.Windows.Automation.AutomationProperties.SetName(option,"视频封面 "+time);
                void Choose(bool manual){
                    if(option.IsChecked!=true||!ReferenceEquals(option.Parent,choices))return;
                    manualSelection=manual;
                    selected=frame.Jpeg;
                    label.Text="视频封面 · "+(manual?"手选 ":"自动选择 ")+time+" · "+range;
                }
                // Checked includes keyboard navigation. Clicking the already
                // checked recommendation only raises Click, and still pins it.
                option.Checked+=(_,_)=>Choose(!applyingPreference);
                option.Click+=(_,_)=>{if(!manualSelection)Choose(true);};
                choices.Children.Add(option);
            }
            available=frames;
            Prefer(preferred);
            Resize();
        }catch{
            if(operation.IsCancellationRequested)return;
            selected=null;available=[];thumbnails.Clear();choices.Children.Clear();
            label.Text="视频抽帧失败，请核对成片与 FFmpeg 配置后重试。";
        }finally{
            if(pending==operation){pending=null;again.IsEnabled=true;}
        }
    }
}
