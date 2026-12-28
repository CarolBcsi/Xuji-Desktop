using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class DeskStyleWindow:Window {
    internal DeskOptions Result{get;private set;}
    readonly ComboBox density=new(){Name="DeskSpacing",ItemsSource=new[]{"跟随窗口","紧凑","宽松"},MinWidth=128};
    readonly ComboBox startup=new(){Name="DeskStartup",MinWidth=165};
    readonly CheckBox opaque=Choice("纯色背景","DeskOpaque"),focus=Choice("精简导航","DeskFocus"),
        receipt=Choice("回执进度","DeskReceipts"),news=Choice("最近动态","DeskNews"),
        shortcuts=Choice("常用操作","DeskActions"),stats=Choice("追番统计","DeskStats");
    readonly ListBox pins=new(){Name="DeskPins",MaxHeight=113,MinHeight=40,BorderThickness=new Thickness(0),
        Background=Brushes.Transparent,DisplayMemberPath="Name"};
    readonly List<RadioButton> choices=[];
    readonly List<Border> swatches=[];
    sealed record Pin(string Key,string Name);
    static CheckBox Choice(string text,string name)=>new(){Content=text,Name=name,Margin=new Thickness(0,5,20,6),VerticalContentAlignment=VerticalAlignment.Center};
    static TextBlock Text(string content,bool title=false)=>new(){Text=content,TextWrapping=TextWrapping.Wrap,
        FontSize=title?15:13,FontWeight=title?FontWeights.SemiBold:FontWeights.Normal,
        Foreground=DeskPalette.Paint(title?"#1E2E4B":"#53647E"),Margin=new Thickness(0,0,0,6)};
    internal DeskStyleWindow(DeskOptions value,(string Key,string Label)[] pages,string[] currentPins){
        Result=value;Title="外观与布局";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=632;Height=689;MinWidth=440;MinHeight=420;ShowInTaskbar=false;
        FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=14;
        Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        Background=DeskPalette.Paint("#F3F6FC");
        if(!value.Opaque)SourceInitialized+=(_,_)=>{if(WindowMaterials.Apply(this,true) is {} tint)Background=tint;};
        var root=new DockPanel{Margin=new Thickness(18,16,18,14),MaxWidth=860};Content=root;
        var buttons=new DockPanel{Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(buttons,Dock.Bottom);root.Children.Add(buttons);
        var accept=new Button{Name="SaveDeskLayout",IsDefault=true,Content="保存布局",Padding=new Thickness(18,6,18,6),
            Foreground=Brushes.White,Margin=new Thickness(8,2,0,2)};
        var cancel=new Button{Content="取消",IsCancel=true};
        var reset=new Button{Name="ResetDeskLayout",Content="恢复默认",HorizontalAlignment=HorizontalAlignment.Left};
        foreach(var item in new[]{accept,cancel}){DockPanel.SetDock(item,Dock.Right);buttons.Children.Add(item);}
        buttons.Children.Add(reset);
        var body=new StackPanel();
        root.Children.Add(new ScrollViewer{Content=body,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        void Section(string title,params UIElement[] fields){
            var block=new StackPanel();
            block.Children.Add(Text(title,true));
            foreach(var field in fields)block.Children.Add(field);
            body.Children.Add(new Border{Background=Brushes.White,BorderBrush=DeskPalette.Paint("#DFE5F2"),
                BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(16,12,16,10),
                Margin=new Thickness(0,0,4,10),Child=block});
        }
        var palette=new WrapPanel();
        foreach(var style in DeskPalette.All){
            var circle=new Border{Width=19,Height=19,CornerRadius=new CornerRadius(10),Background=DeskPalette.Paint(style.Accent),Margin=new Thickness(0,0,5,0)};
            var chip=new Border{CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),BorderBrush=DeskPalette.Paint("#D8DFEE"),
                Padding=new Thickness(7,6,7,6),Child=new StackPanel{Orientation=Orientation.Horizontal,Children={circle,
                    new TextBlock{Text=style.Name,FontSize=13,VerticalAlignment=VerticalAlignment.Center}}}};
            var b=new RadioButton{Content=chip,Name="DeskColor"+choices.Count,GroupName="Accent",Cursor=System.Windows.Input.Cursors.Hand,
                Margin=new Thickness(0,1,7,6),Template=(ControlTemplate)Resources["Workspace.ColorChoice"]};
            AutomationProperties.SetName(b,style.Name);
            choices.Add(b);swatches.Add(chip);palette.Children.Add(b);
            b.Checked+=(_,_)=>{
                for(int i=0;i<choices.Count;i++){
                    swatches[i].Background=choices[i].IsChecked==true?DeskPalette.Paint(style.Surface):Brushes.White;
                    swatches[i].BorderBrush=DeskPalette.Paint(choices[i].IsChecked==true?style.Accent:"#DFE5F2");
                }
                accept.Background=accept.BorderBrush=DeskPalette.Paint(style.Accent);
            };
        }
        opaque.ToolTip="关闭主窗口的系统半透明背景，在远程桌面或低功耗设备上使用纯色。";
        focus.ToolTip="只显示固定页和日常入口。仍可用 Ctrl+K 搜索全部页面。";
        Section("工作台配色",palette,new WrapPanel{Children={opaque,focus}},
            Text("精简模式保留日常页和已固定页。Ctrl+K 仍可搜索全部功能。"));
        startup.ItemsSource=pages.Select(p=>p.Label).ToArray();
        AutomationProperties.SetName(startup,"普通启动时打开");AutomationProperties.SetName(density,"布局密度");
        var layout=new WrapPanel();
        foreach(var pair in new[]{("布局密度",density),("普通启动时打开",startup)}){
            var box=new StackPanel{Margin=new Thickness(0,0,15,4)};
            box.Children.Add(Text(pair.Item1));box.Children.Add(pair.Item2);layout.Children.Add(box);
        }
        Section("显示和启动",layout,Text("小窗口自动收紧间距。专用快捷方式仍打开指定页面。"));
        Section("概览显示内容",new WrapPanel{Children={stats,receipt,shortcuts,news}});
        var empty=Text("在页面标题旁点星标，或按 Ctrl+D 固定，最多 6 个。");
        var change=new WrapPanel();var pinRow=new DockPanel();DockPanel.SetDock(change,Dock.Bottom);
        Button up=new(){Name="MovePinUp",Content="上移"},down=new(){Name="MovePinDown",Content="下移"},unpin=new(){Name="Unpin",Content="取消固定"};
        foreach(var action in new[]{up,down,unpin})change.Children.Add(action);
        pinRow.Children.Add(change);pinRow.Children.Add(pins);
        void State(){
            empty.Visibility=pins.Items.Count>0?Visibility.Collapsed:Visibility.Visible;
            pinRow.Visibility=pins.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
            up.IsEnabled=pins.SelectedIndex>0;down.IsEnabled=pins.SelectedIndex>=0&&pins.SelectedIndex+1<pins.Items.Count;
            unpin.IsEnabled=pins.SelectedIndex>=0;
        }
        void Move(int direction){
            int i=pins.SelectedIndex;
            if(i<0||i+direction<0||i+direction>=pins.Items.Count)return;
            var row=pins.Items[i];pins.Items.RemoveAt(i);
            if(direction!=0)pins.Items.Insert(i+direction,row);
            pins.SelectedIndex=Math.Min(i+direction,pins.Items.Count-1);
            if(pins.SelectedItem is {} selected)pins.ScrollIntoView(selected);
            State();
        }
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);unpin.Click+=(_,_)=>Move(0);
        pins.SelectionChanged+=(_,_)=>State();
        Section("已固定页面   ·   Ctrl+1 至 Ctrl+6",pinRow,empty);
        void Load(DeskOptions x){
            choices[x.Accent].IsChecked=true;density.SelectedIndex=x.Spacing;
            startup.SelectedIndex=Math.Max(0,Array.FindIndex(pages,p=>p.Key==x.Startup));
            opaque.IsChecked=x.Opaque;focus.IsChecked=x.Focus;
            stats.IsChecked=x.ShowStats;news.IsChecked=x.ShowNews;receipt.IsChecked=x.ShowStatus;shortcuts.IsChecked=x.ShowShortcuts;
            pins.Items.Clear();
            foreach(var (key,name) in x.Pins.Zip(currentPins))pins.Items.Add(new Pin(key,name));
            pins.SelectedIndex=pins.Items.Count>0?0:-1;State();
        }
        reset.Click+=(_,_)=>Load(new());
        accept.Click+=(_,_)=>{
            Result=new(choices.FindIndex(x=>x.IsChecked==true),density.SelectedIndex,opaque.IsChecked==true,focus.IsChecked==true,
                pages[startup.SelectedIndex].Key,string.Join('|',pins.Items.Cast<Pin>().Select(p=>p.Key)),
                receipt.IsChecked==true,news.IsChecked==true,shortcuts.IsChecked==true,stats.IsChecked==true);
            DialogResult=true;
        };
        Load(value);
    }
}
