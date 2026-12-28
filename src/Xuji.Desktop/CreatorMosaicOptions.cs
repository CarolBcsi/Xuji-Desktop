using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed partial class CreatorWorkspace {
    // Persist the rendered sticker, not a dependency on a removable or network path.
    sealed record LocalStyle(int Mode,int Detector,byte[]? Custom){
        // Existing settings only contain Mode, Detector and Custom.
        public bool Precision {get;init;}=true;
        public MosaicReviewMode ReviewMode {get;init;}=MosaicReviewMode.Balanced;
    }
    bool MosaicSettingsReady {get;set;}=true;
    static string StyleFile=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码","遮挡设置.json");
    LocalStyle? currentStyle;
    LocalStyle ReadStyle(){
        if(currentStyle!=null)return currentStyle;
        string file=StyleFile;
        MediaEngine.RejectLinks(file);
        if(!File.Exists(file))return currentStyle=new(0,1,null);
        if(new FileInfo(file).Length<400000&&JsonSerializer.Deserialize<LocalStyle>(File.ReadAllBytes(file)) is
           {Mode:>=0 and <=2,Detector:>=0 and <=2} saved&&Enum.IsDefined(saved.ReviewMode)&&
           (saved.Mode!=2||saved.Custom?.Length==256*256*4))return currentStyle=saved;
        throw new InvalidDataException("遮挡设置不完整，请重新选择。");
    }

    static byte[] ComposeSticker(string? file){
        var visual=new DrawingVisual();
        using(var draw=visual.RenderOpen()){
            draw.DrawEllipse(file==null?Brushes.Gold:Brushes.White,null,new(128,128),127,127);
            if(file==null){
                draw.DrawEllipse(CreatorVisual.Ink,null,new(84,99),11,18);
                draw.DrawEllipse(CreatorVisual.Ink,null,new(172,99),11,18);
                var curve=new PathGeometry(new[]{new PathFigure(new(70,151),new PathSegment[]{
                    new QuadraticBezierSegment(new(128,231),new(186,151),true)},false)});
                draw.DrawGeometry(null,new(CreatorVisual.Ink,13){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},curve);
            }else{
                MediaEngine.RejectLinks(file);
                using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length is <=24 or >8388608)throw new InvalidDataException("请选择不超过 8 MB 的 PNG 图片。");
                Span<byte> header=stackalloc byte[24];input.ReadExactly(header);
                if(!header[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
                   System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[16..]) is 0 or >4096||
                   System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header[20..]) is 0 or >4096)
                    throw new InvalidDataException("仅支持宽高各不超过 4096 像素的 PNG 图片。");
                input.Position=0;
                var image=new PngBitmapDecoder(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad).Frames[0];
                var scale=220d/Math.Max(image.PixelWidth,image.PixelHeight);
                double w=scale*image.PixelWidth,h=scale*image.PixelHeight;
                draw.DrawImage(image,new Rect(128-w/2,128-h/2,w,h));
            }
        }
        var surface=new RenderTargetBitmap(256,256,96,96,PixelFormats.Pbgra32);
        surface.Render(visual);
        var bytes=new byte[256*256*4];
        new FormatConvertedBitmap(surface,PixelFormats.Bgra32,null,0).CopyPixels(bytes,1024,0);
        return bytes;
    }
    static readonly string[] Styles=["马赛克","笑脸贴纸","自选 PNG"];
    static readonly string[] Detectors=["动漫检测","双模型","双模型 + 分块放大"];
    static readonly string[] ReviewModes=["均衡（推荐）","轻量","深度"];
    MosaicOptions ActiveMosaicOptions(){
        var style=ReadStyle();
        return new(Styles[style.Mode]+" · "+Detectors[style.Detector]+(style.Precision?" · 减少误遮":" · 常规遮挡"),
            style.Mode switch{1=>ComposeSticker(null),2=>style.Custom,_=>null},style.Detector==2,style.Detector>0,style.Precision)
            {ReviewMode=style.ReviewMode};
    }

    static void IdentifyMosaic(FrameworkElement element,string id,string label){
        AutomationProperties.SetAutomationId(element,id);
        AutomationProperties.SetName(element,label);
    }

    internal static string MosaicDetectionPlan(int detector,bool precision,bool detail,bool independent,
        MosaicReviewMode mode=MosaicReviewMode.Balanced){
        if(detector==0)return "1 个动漫检测模型";
        if(!precision)return "2 个基础检测模型";
        const string basis="2 个基础检测模型 + 动漫、人脸复核";
        if(!detail)return basis+"，共 4 个模型";
        if(!independent||mode==MosaicReviewMode.Light)
            return basis+"，分歧处按需高清复核，最多 5 个模型。"+(mode==MosaicReviewMode.Light?"轻量模式不做独立抽查。":"未安装独立抽查模型。");
        return basis+"，分歧处按需高清复核。16:9 横片另做独立抽查，最多 6 个模型。"+
            (mode==MosaicReviewMode.Full?"深度复核检查全部候选帧，显卡负载较高。":"均衡复核先查采样点和短时空档，两套模型位置相符再查邻帧。");
    }

    FrameworkElement MosaicOptionsPanel(){
        LocalStyle initial;
        try{initial=ReadStyle();MosaicSettingsReady=true;}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            initial=new(0,1,null);reviewNotice.Text=ex.Message;MosaicSettingsReady=false;
        }
        var custom=initial.Custom;
        var style=new ComboBox{Name="MosaicStyle",ItemsSource=Styles,SelectedIndex=initial.Mode,MinWidth=114,Margin=new(4,2,8,2)};
        var model=new ComboBox{Name="MosaicDetector",ItemsSource=Detectors,SelectedIndex=initial.Detector,MinWidth=162,Margin=new(4,2,8,2)};
        var profile=new ComboBox{Name="MosaicReviewMode",ItemsSource=ReviewModes,SelectedIndex=(int)initial.ReviewMode,
            MinWidth=136,Margin=new(4,2,8,2),ToolTip="双模型开启减少误遮后可选。轻量关闭独立抽查，均衡按需核查，深度检查全部候选帧。"};
        IdentifyMosaic(profile,profile.Name,"复核强度");
        var precision=new CheckBox{Name="MosaicPrecision",Content="减少误遮",IsChecked=initial.Precision,
            VerticalAlignment=VerticalAlignment.Center,Margin=new(0,3,14,3),
            ToolTip="更谨慎地决定哪些区域要遮挡，可能漏掉一些目标。新任务和重做时生效。"};
        var choose=HoldAction("ChooseSticker","选贴纸…");
        IdentifyMosaic(style,style.Name,"遮挡方式");
        IdentifyMosaic(model,model.Name,"检测方式");
        IdentifyMosaic(precision,precision.Name,"减少误遮");
        IdentifyMosaic(choose,choose.Name,"选择 PNG 贴纸");
        var sample=new Image{Width=36,Height=36,Margin=new(0,0,6,0)};
        var hint=CreatorVisual.Text("重做使用当前已保存的设置。请审阅新副本，原片不会自动替换。");
        hint.Name="MosaicSettingsStatus";
        var modelCount=CreatorVisual.Text("");
        modelCount.TextWrapping=TextWrapping.Wrap;
        modelCount.Name="MosaicModelPlan";
        AutomationProperties.SetAutomationId(modelCount,modelCount.Name);
        void Preview(){
            profile.IsEnabled=model.SelectedIndex>0&&precision.IsChecked==true;
            modelCount.Text="下次重做 · 仅显卡推理 · "+MosaicDetectionPlan(model.SelectedIndex,precision.IsChecked==true,
                AnimeMosaic.HighResolutionFile!=null,AnimeMosaic.IndependentFile!=null,(MosaicReviewMode)profile.SelectedIndex);
            var data=style.SelectedIndex switch{1=>ComposeSticker(null),2=>custom,_=>null};
            sample.Source=data==null?null:BitmapSource.Create(256,256,96,96,PixelFormats.Bgra32,null,data,1024);
            sample.Visibility=data==null?Visibility.Collapsed:Visibility.Visible;
        }
        void Save(){
            bool ready=false;
            try{
                if(style.SelectedIndex<0||model.SelectedIndex<0){hint.Text="请先选择检测与遮挡方式。";return;}
                if(style.SelectedIndex==2&&custom==null){Preview();hint.Text="请先选择 PNG 贴纸。";return;}
                if(profile.SelectedIndex<0){hint.Text="请选择复核强度。";return;}
                var next=new LocalStyle(style.SelectedIndex,model.SelectedIndex,custom){Precision=precision.IsChecked==true,
                    ReviewMode=(MosaicReviewMode)profile.SelectedIndex};
                Preview();
                var file=StyleFile;
                MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(file)!);
                MediaEngine.RejectLinks(file);
                string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(next));File.Move(temp,file,true);}
                finally{if(File.Exists(temp))File.Delete(temp);}
                currentStyle=next;
                ready=true;
                hint.Text="已保存。新任务和重做使用本次设置。请审阅副本，不会自动替换原片。"+
                    (model.SelectedIndex==2?"分块放大耗时较长。":"");
            }catch(Exception ex)when(ex is not OutOfMemoryException){hint.Text="未保存。"+ex.Message;}
            finally{
                if(MosaicSettingsReady!=ready){MosaicSettingsReady=ready;RefreshMosaicList();}
                else RefreshMosaicRedoControls();
            }
        }
        Preview();
        choose.Click+=(_,_)=>{
            try{
                var dialog=new OpenFileDialog{Filter="PNG 贴纸|*.png",Title="选择贴纸，透明区域由不透明底色保护"};
                if(dialog.ShowDialog(reviewWindow)!=true)return;
                custom=ComposeSticker(dialog.FileName);
                if(style.SelectedIndex==2)Save();else style.SelectedIndex=2;
            }catch(Exception ex)when(ex is not OutOfMemoryException){hint.Text=ex.Message;}
        };
        style.SelectionChanged+=(_,_)=>Save();
        model.SelectionChanged+=(_,_)=>Save();
        profile.SelectionChanged+=(_,_)=>Save();
        precision.Checked+=(_,_)=>Save();
        precision.Unchecked+=(_,_)=>Save();
        return new StackPanel{Margin=new(0,10,0,0),Children={
            new WrapPanel{Children={
                new WrapPanel{Children={CreatorVisual.Text("检测"),model}},
                new WrapPanel{Children={CreatorVisual.Text("遮挡"),style,sample,choose}},precision,
                new WrapPanel{Children={CreatorVisual.Text("复核强度"),profile}}}},
            modelCount,CreatorVisual.Text("检测可能误判或漏遮，请核对整集。"),hint}};
    }
}
