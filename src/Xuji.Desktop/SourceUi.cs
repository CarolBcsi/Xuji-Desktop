using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Xuji.Desktop;

// Shared by the embedded source board and its stand-alone editors. Retain
// native controls for focus, high contrast, narrator and automation clients.
internal static class SourceUi {
    // Keep the original row for selection, cancellation, sorting and receipts.
    // The caller supplies a snapshot from its existing refresh, never a query
    // triggered by generating a cell.
    internal sealed class Display<T>(Func<T,string> label):IValueConverter {
        public object Convert(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>
            value is T item?label(item):"—";
        public object ConvertBack(object value,Type targetType,object parameter,System.Globalization.CultureInfo culture)=>
            Binding.DoNothing;
    }
    internal static Style ReadableCell(){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(5,3,5,3)));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(nameof(TextBlock.Text)){
            RelativeSource=RelativeSource.Self}));
        return style;
    }
    internal static TextBlock WorkHeading(Window owner){
        var heading=new TextBlock{FontSize=17,FontWeight=FontWeights.SemiBold,
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(3,0,3,4)};
        heading.SetBinding(TextBlock.TextProperty,new Binding(nameof(Window.Title)){Source=owner});
        heading.SetBinding(FrameworkElement.ToolTipProperty,new Binding(nameof(Window.Title)){Source=owner});
        return heading;
    }
    internal static DataTemplate Option<T>(Func<T,string> caption){
        var text=new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        text.SetBinding(TextBlock.TextProperty,new Binding{Mode=BindingMode.OneWay,Converter=new Display<T>(caption)});
        text.SetBinding(FrameworkElement.ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self});
        return new DataTemplate{VisualTree=text};
    }
    static Brush Paint(byte r,byte g,byte b){
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;
    }
    internal static readonly Brush Ink=Paint(25,37,61),Secondary=Paint(88,105,130),
        Accent=Paint(81,88,214),Edge=Paint(226,231,240),Canvas=Paint(245,247,251),
        Good=Paint(8,121,99),Danger=Paint(179,54,69),Soft=Paint(239,240,253);
    static bool HasAccent=>Application.Current?.TryFindResource("Workspace.Teal") is Brush;
    internal static void AccentText(TextBlock text){
        if(HasAccent)text.SetResourceReference(TextBlock.ForegroundProperty,"Workspace.Teal");
        else text.Foreground=Accent;
    }
    internal static void Primary(Button button){
        void Sync(){
            if(button.IsEnabled&&HasAccent){
                button.SetResourceReference(Control.BackgroundProperty,"Workspace.Teal");
                button.SetResourceReference(Control.BorderBrushProperty,"Workspace.Teal");
            }else{
                button.Background=button.IsEnabled?Accent:Soft;
                button.BorderBrush=button.IsEnabled?Accent:Edge;
            }
            button.Foreground=button.IsEnabled?Brushes.White:Secondary;
        }
        button.IsEnabledChanged+=(_,_)=>Sync();Sync();
        button.FontWeight=FontWeights.SemiBold;
    }
    static readonly Lazy<ControlTemplate> SwitchStyle=new(()=>{
        var target=new FrameworkElementFactory(typeof(Border),"Target");
        target.SetValue(FrameworkElement.WidthProperty,43d);
        target.SetValue(FrameworkElement.HeightProperty,32d);
        target.SetValue(Border.BackgroundProperty,Brushes.Transparent);
        target.SetValue(Border.CornerRadiusProperty,new CornerRadius(7));
        target.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        var track=new FrameworkElementFactory(typeof(Border),"Track");
        track.SetValue(FrameworkElement.WidthProperty,34d);
        track.SetValue(FrameworkElement.HeightProperty,19d);
        track.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
        track.SetValue(Border.BackgroundProperty,Paint(225,230,240));
        var thumb=new FrameworkElementFactory(typeof(Border),"Thumb");
        thumb.SetValue(FrameworkElement.WidthProperty,13d);
        thumb.SetValue(FrameworkElement.HeightProperty,13d);
        thumb.SetValue(FrameworkElement.MarginProperty,new Thickness(3,0,3,0));
        thumb.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Left);
        thumb.SetValue(Border.CornerRadiusProperty,new CornerRadius(7));
        thumb.SetValue(Border.BackgroundProperty,Secondary);
        track.AppendChild(thumb);target.AppendChild(track);
        var template=new ControlTemplate(typeof(CheckBox)){VisualTree=target};
        var active=new Trigger{Property=CheckBox.IsCheckedProperty,Value=true};
        active.Setters.Add(new Setter(Border.BackgroundProperty,HasAccent?new DynamicResourceExtension("Workspace.Teal"):Accent,"Track"));
        active.Setters.Add(new Setter(Border.BackgroundProperty,Brushes.White,"Thumb"));
        active.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right,"Thumb"));
        template.Triggers.Add(active);
        var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,0.45,"Target"));
        template.Triggers.Add(disabled);
        foreach(var property in new[]{UIElement.IsKeyboardFocusedProperty,UIElement.IsMouseOverProperty}){
            var trigger=new Trigger{Property=property,Value=true};
            trigger.Setters.Add(new Setter(Border.BorderBrushProperty,Accent,"Target"));
            template.Triggers.Add(trigger);
        }
        return template;
    });
    internal static void Toggle(FrameworkElementFactory box){
        if(!SystemParameters.HighContrast)box.SetValue(Control.TemplateProperty,SwitchStyle.Value);
    }
    internal static TextBlock Icon(string glyph,int size=16){
        var mark=new TextBlock{Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=Accent,
            FontSize=size,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,9,0),IsHitTestVisible=false};
        AccentText(mark);
        AutomationProperties.SetName(mark,string.Empty);
        return mark;
    }
    internal static FrameworkElement Heading(string glyph,string title,UIElement? badge=null){
        var row=new DockPanel{LastChildFill=true,Margin=new Thickness(0,0,0,6)};
        if(badge!=null){
            DockPanel.SetDock(badge,Dock.Right);
            row.Children.Add(badge);
            if(badge is FrameworkElement info)
                row.SizeChanged+=(_,e)=>info.MaxWidth=Math.Max(0,e.NewSize.Width-150);
        }
        row.Children.Add(Icon(glyph,17));
        row.Children.Add(new TextBlock{Text=title,ToolTip=title,Foreground=Ink,FontSize=17,FontWeight=FontWeights.SemiBold,
            TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center});
        return row;
    }
    internal static Border Card(UIElement child,bool padded=true)=>new(){
        Child=child,Background=Brushes.White,BorderBrush=Edge,BorderThickness=new Thickness(1),
        CornerRadius=new CornerRadius(11),Padding=padded?new Thickness(14,11,14,11):new Thickness(4),
        Margin=padded?new Thickness(0,0,0,8):new Thickness(0),SnapsToDevicePixels=true
    };
    internal static FrameworkElement Search(TextBox box,string prompt){
        var root=new Grid{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,8,3)};
        root.SetBinding(FrameworkElement.WidthProperty,new Binding(nameof(box.Width)){Source=box});
        box.Padding=new Thickness(30,5,6,5);
        box.MinHeight=32;box.VerticalContentAlignment=VerticalAlignment.Center;
        AutomationProperties.SetName(box,prompt);
        var glyph=Icon("\uE721",14);glyph.HorizontalAlignment=HorizontalAlignment.Left;
        glyph.Foreground=Secondary;glyph.Margin=new Thickness(10,0,0,0);
        var helper=new TextBlock{Text=prompt,FontSize=13,Margin=new Thickness(32,0,5,0),Foreground=Secondary,
            IsHitTestVisible=false,TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        void Sync()=>helper.Visibility=box.Text.Length==0&&!box.IsKeyboardFocusWithin?Visibility.Visible:Visibility.Collapsed;
        box.TextChanged+=(_,_)=>Sync();box.IsKeyboardFocusWithinChanged+=(_,_)=>Sync();Sync();
        root.Children.Add(box);root.Children.Add(glyph);root.Children.Add(helper);
        return root;
    }
    internal static FrameworkElement List(DataGrid table,string empty){
        table.Background=Brushes.White;table.BorderThickness=new Thickness(0);
        table.Foreground=Ink;table.FontSize=13;
        table.RowHeight=36;table.ColumnHeaderHeight=36;
        table.HorizontalGridLinesBrush=Edge;table.GridLinesVisibility=DataGridGridLinesVisibility.Horizontal;
        table.EnableRowVirtualization=true;table.EnableColumnVirtualization=true;
        VirtualizingPanel.SetVirtualizationMode(table,VirtualizationMode.Recycling);
        foreach(var column in table.Columns.OfType<DataGridTextColumn>()){
            if(column.ReadLocalValue(DataGridBoundColumn.ElementStyleProperty)!=DependencyProperty.UnsetValue)continue;
            var text=new Style(typeof(TextBlock));
            text.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(7,0,5,0)));
            text.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
            text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            text.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Text"){RelativeSource=RelativeSource.Self}));
            column.ElementStyle=text;
        }
        var hint=new TextBlock{Text=empty,Name=table.Name+"Empty",TextAlignment=TextAlignment.Center,Foreground=Secondary,
            FontSize=13,Margin=new Thickness(12,28,12,0),VerticalAlignment=VerticalAlignment.Center,
            TextWrapping=TextWrapping.Wrap,IsHitTestVisible=false};
        var hidden=new Style(typeof(TextBlock));
        var hasRows=new DataTrigger{Binding=new Binding("HasItems"){Source=table},Value=true};
        hasRows.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
        hidden.Triggers.Add(hasRows);hint.Style=hidden;
        return Card(new Grid{Children={table,hint}},false);
    }
    internal static Expander More(string title,params UIElement[] groups){
        var content=new StackPanel{Margin=new Thickness(0,4,0,0)};
        foreach(var group in groups)content.Children.Add(group);
        return new Expander{Header=title,Content=content,Foreground=Ink,Margin=new Thickness(2,5,2,1)};
    }
    internal static void Dialog(Window owner){
        owner.FontFamily=new FontFamily("Microsoft YaHei UI");owner.FontSize=13;
        owner.Background=Canvas;owner.Foreground=Ink;owner.UseLayoutRounding=true;
    }
}
