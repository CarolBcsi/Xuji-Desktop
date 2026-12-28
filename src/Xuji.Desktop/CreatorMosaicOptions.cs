using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed partial class CreatorWorkspace {
    // Persist the rendered sticker, not a dependency on a removable or network path.
    sealed record LocalStyle(int Mode,int Detector,byte[]? Custom);
    static string StyleFile=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码","遮挡设置.json");
    LocalStyle? currentStyle;
    LocalStyle ReadStyle(){
        if(currentStyle!=null)return currentStyle;
        string file=StyleFile;
        MediaEngine.RejectLinks(file);
        if(!File.Exists(file))return currentStyle=new(0,1,null);
        if(new FileInfo(file).Length<400000&&JsonSerializer.Deserialize<LocalStyle>(File.ReadAllBytes(file)) is
           {Mode:>=0 and <=2,Detector:>=0 and <=2} saved&&(saved.Mode!=2||saved.Custom?.Length==256*256*4))return currentStyle=saved;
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
    MosaicOptions ActiveMosaicOptions(){
        var style=ReadStyle();
        return new(Styles[style.Mode]+" · "+Detectors[style.Detector],
            style.Mode switch{1=>ComposeSticker(null),2=>style.Custom,_=>null},style.Detector==2,style.Detector>0);
    }

    FrameworkElement MosaicOptionsPanel(){
        LocalStyle initial;
        try{initial=ReadStyle();}catch(Exception ex)when(ex is not OutOfMemoryException){initial=new(0,1,null);reviewNotice.Text=ex.Message;}
        var custom=initial.Custom;
        var style=new ComboBox{ItemsSource=Styles,SelectedIndex=initial.Mode,MinWidth=114,Margin=new(4,2,8,2)};
        var model=new ComboBox{ItemsSource=Detectors,SelectedIndex=initial.Detector,MinWidth=162,Margin=new(4,2,8,2)};
        var choose=HoldAction("ChooseSticker","选贴纸…");
        var sample=new Image{Width=36,Height=36,Margin=new(0,0,6,0)};
        var hint=CreatorVisual.Text("设置用于新任务。已有副本可逐集重做，分块放大较慢。");
        void Preview(){
            var data=style.SelectedIndex switch{1=>ComposeSticker(null),2=>custom,_=>null};
            sample.Source=data==null?null:BitmapSource.Create(256,256,96,96,PixelFormats.Bgra32,null,data,1024);
            sample.Visibility=data==null?Visibility.Collapsed:Visibility.Visible;
        }
        void Save(){
            try{
                if(style.SelectedIndex==2&&custom==null){hint.Text="请先选择 PNG 贴纸。";return;}
                var next=new LocalStyle(style.SelectedIndex,model.SelectedIndex,custom);
                Preview();
                var file=StyleFile;
                MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(file)!);
                MediaEngine.RejectLinks(file);
                string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(next));File.Move(temp,file,true);}
                finally{if(File.Exists(temp))File.Delete(temp);}
                currentStyle=next;
                hint.Text="已保存。已有副本保持原样，可逐集重做。"+(model.SelectedIndex==2?"分块放大耗时较长。":"");
            }catch(Exception ex)when(ex is not OutOfMemoryException){hint.Text="未保存。"+ex.Message;}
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
        return new StackPanel{Margin=new(0,10,0,0),Children={new WrapPanel{Children={
            CreatorVisual.Text("检测"),model,CreatorVisual.Text("遮挡"),style,sample,choose}},hint}};
    }
}
