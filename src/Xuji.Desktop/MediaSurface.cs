using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Xuji.Desktop;

internal static class MediaSurface {
    sealed class DecorativeGlyph:TextBlock {
        protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer()=>null;
    }
    static Brush Tone(byte red,byte green,byte blue){
        var brush=new SolidColorBrush(Color.FromRgb(red,green,blue));
        brush.Freeze();return brush;
    }
    internal static readonly Brush Primary=Tone(0x51,0x58,0xD6),Ink=Tone(0x19,0x25,0x3D),Muted=Tone(0x58,0x69,0x82),
        Edge=Tone(0xE2,0xE7,0xF0),Canvas=Tone(0xF5,0xF7,0xFB),Success=Tone(0x08,0x79,0x63),Danger=Tone(0xB3,0x36,0x45);
    internal static void Setup(Window window){
        window.FontFamily=new FontFamily("Microsoft YaHei UI");
        window.FontSize=14;window.Foreground=Ink;window.Background=Canvas;
        window.UseLayoutRounding=true;
        window.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
    }
    internal static Border Card(UIElement child,double padding=14)=>new(){
        Background=Brushes.White,BorderBrush=Edge,BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(11),Padding=new Thickness(padding),Child=child
    };
    internal static ScrollViewer Notice(TextBlock message,double maxHeight=66){
        message.TextWrapping=TextWrapping.Wrap;
        return new ScrollViewer{Content=message,MaxHeight=maxHeight,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
    internal static StackPanel Heading(string title,string glyph){
        var icon=new DecorativeGlyph{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=17,
            Foreground=Primary,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0)};
        return new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,5),Children={
            icon,new TextBlock{Text=title,FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=Ink}
        }};
    }
    internal static void Highlight(Button button){
        void Apply(){
            if(button.IsEnabled){button.Background=button.BorderBrush=Primary;button.Foreground=Brushes.White;}
            else{
                button.ClearValue(Control.ForegroundProperty);
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.BorderBrushProperty);
            }
        }
        Apply();button.IsEnabledChanged+=(_,_)=>Apply();
    }
    internal static Style Cell(string path,bool wrap=false){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(6,4,6,4)));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(path)));
        style.Setters.Add(wrap?new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap):
            new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        return style;
    }
    internal static Grid DataView(DataGrid table,TextBlock empty){
        table.EnableRowVirtualization=true;table.EnableColumnVirtualization=true;
        VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);
        empty.HorizontalAlignment=HorizontalAlignment.Center;empty.VerticalAlignment=VerticalAlignment.Center;
        empty.Margin=new Thickness(16,30,16,0);empty.TextAlignment=TextAlignment.Center;
        empty.Foreground=Muted;empty.IsHitTestVisible=false;
        return new Grid{Children={table,empty}};
    }
}
