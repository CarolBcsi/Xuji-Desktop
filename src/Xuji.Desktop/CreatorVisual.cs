using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Xuji.Desktop;

// Shared presentation for the creator workspace. Every brush and icon font is
// reused across views, including the frequently refreshed workflow controls.
internal static class CreatorVisual {
    static SolidColorBrush Paint(byte r,byte g,byte b){
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;
    }
    internal static readonly Brush Ink=Paint(0x19,0x25,0x3D),Muted=Paint(0x58,0x69,0x82),
        Edge=Paint(0xE2,0xE7,0xF0),Surface=Paint(0xF5,0xF7,0xFB),Accent=Paint(0x51,0x58,0xD6),
        AccentSurface=Paint(0xEE,0xEF,0xFF),Success=Paint(0x08,0x79,0x63),Danger=Paint(0xB3,0x36,0x45),
        SuccessSurface=Paint(0xE7,0xF7,0xF2),DangerSurface=Paint(0xFF,0xF0,0xF3);
    static readonly FontFamily Icons=new("Segoe MDL2 Assets"),Typeface=new("Microsoft YaHei UI");
    internal static void WindowStyle(Window host){
        // The desktop already owns this dictionary. Isolated controls and
        // tests without App.xaml need a local fallback.
        if(Application.Current?.TryFindResource("Workspace.Surface") is not Style)
            host.Resources.MergedDictionaries.Add(new ResourceDictionary{
                Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        host.FontFamily=Typeface;host.FontSize=14;
        host.Foreground=Ink;host.Background=Surface;host.UseLayoutRounding=true;
    }
    internal static TextBlock Icon(string glyph,Brush? color=null,int size=16){
        var icon=new TextBlock{Text=glyph,FontFamily=Icons,FontSize=size,
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
            IsHitTestVisible=false,Focusable=false};
        if(color==null)icon.SetResourceReference(TextBlock.ForegroundProperty,"Workspace.Teal");
        else icon.Foreground=color;
        return icon;
    }
    internal static TextBlock Text(string value,Brush? brush=null,double size=13,bool strong=false)=>new(){
        Text=value,Foreground=brush??Muted,FontSize=size,TextWrapping=TextWrapping.Wrap,
        FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center
    };
    internal static Border Card(UIElement child,double padding=14,Brush? surface=null)=>new(){
        CornerRadius=new CornerRadius(11),BorderBrush=Edge,BorderThickness=new Thickness(1),
        Background=surface??Brushes.White,Padding=new Thickness(padding),Child=child
    };
    internal static DockPanel Heading(string glyph,string title,FrameworkElement? action=null){
        var panel=new DockPanel{Margin=new Thickness(0,0,0,10)};
        var icon=Icon(glyph);
        icon.Margin=new Thickness(0,0,8,0);
        panel.Children.Add(icon);
        if(action!=null){DockPanel.SetDock(action,Dock.Right);panel.Children.Add(action);}
        panel.Children.Add(Text(title,Ink,17,true));
        return panel;
    }
    internal static void SetAction(Button action,bool available,bool dangerous=false){
        if(available&&!dangerous){
            if(!DependencyPropertyHelper.GetValueSource(action,Control.BackgroundProperty).IsExpression){
                action.SetResourceReference(Control.BackgroundProperty,"Workspace.Teal");
                action.SetResourceReference(Control.BorderBrushProperty,"Workspace.Teal");
            }
            action.Foreground=Brushes.White;
            return;
        }
        var color=available?(dangerous?Danger:Accent):Surface;
        action.Background=color;action.BorderBrush=available?color:Edge;
        action.Foreground=available?Brushes.White:Muted;
    }
    internal static string[] Terms(string value)=>value.Split((char[]?)null,
        StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    // Keep a field and its label on the same line in narrow forms. This also
    // gives password and numbered input controls an accessible label.
    internal static WrapPanel FieldLine(Thickness margin,params object[] parts){
        var row=new WrapPanel();
        for(int i=0;i<parts.Length;i++){
            FrameworkElement item;
            if(parts[i] is string caption&&i+1<parts.Length&&parts[i+1] is TextBox or PasswordBox or ComboBox){
                var label=Text(caption,Ink,14);
                label.Margin=new Thickness(0,0,8,0);
                var field=(Control)parts[++i];
                field.VerticalAlignment=VerticalAlignment.Center;
                System.Windows.Automation.AutomationProperties.SetLabeledBy(field,label);
                item=new DockPanel{Children={label,field}};
            }else item=parts[i] as FrameworkElement??Text((string)parts[i],Ink,14);
            item.VerticalAlignment=VerticalAlignment.Center;item.Margin=margin;
            row.Children.Add(item);
        }
        return row;
    }
    internal static Grid Search(TextBox input,string hint){
        System.Windows.Automation.AutomationProperties.SetName(input,hint.TrimEnd('…'));
        var caption=Text(hint);
        caption.IsHitTestVisible=false;
        caption.Margin=new Thickness(input.Margin.Left+input.Padding.Left+4,0,8,0);
        caption.TextTrimming=TextTrimming.CharacterEllipsis;caption.TextWrapping=TextWrapping.NoWrap;
        void Placeholder()=>caption.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        input.TextChanged+=(_,_)=>Placeholder();
        input.PreviewKeyDown+=(_,e)=>{
            if(e.Key==System.Windows.Input.Key.Escape&&input.Text.Length>0){input.Clear();e.Handled=true;}
        };
        Placeholder();
        return new Grid{Children={input,caption}};
    }
    internal static void HideEmpty(FrameworkElement target,DependencyProperty source){
        var style=new Style(target.GetType());
        var hidden=new Trigger{Property=source,Value=""};
        hidden.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        style.Triggers.Add(hidden);
        target.Style=style;
    }
    internal static Grid Table(DataGrid grid,string empty){
        grid.GridLinesVisibility=DataGridGridLinesVisibility.Horizontal;
        grid.HorizontalGridLinesBrush=Edge;grid.VerticalGridLinesBrush=Brushes.Transparent;
        grid.HeadersVisibility=DataGridHeadersVisibility.Column;
        grid.BorderThickness=new Thickness(1);grid.BorderBrush=Edge;grid.Background=Brushes.White;
        grid.Foreground=Ink;grid.EnableColumnVirtualization=grid.EnableRowVirtualization=true;
        grid.ClearValue(DataGrid.AlternatingRowBackgroundProperty);
        VirtualizingPanel.SetVirtualizationMode(grid,VirtualizationMode.Recycling);
        var note=Text(empty);note.TextAlignment=TextAlignment.Center;
        note.Margin=new Thickness(12,30,12,0);note.IsHitTestVisible=false;
        var style=new Style(typeof(TextBlock));
        var hidden=new DataTrigger{Binding=new Binding(nameof(ItemsControl.HasItems)){Source=grid},Value=true};
        hidden.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        style.Triggers.Add(hidden);
        note.Style=style;
        return new Grid{Children={grid,note}};
    }
}
