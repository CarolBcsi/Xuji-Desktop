using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class ManualTrackingWindow:Window {
    public string[] Added{get;private set;}=[];
    public ManualTrackingWindow(string initial){
        Title="手填番名 · 加入追踪";Width=490;Height=395;MinWidth=385;MinHeight=295;
        SourceUi.Dialog(this);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(18)};Content=panel;
        var hint=new TextBlock{Text="每行一部，建议写明季号。只开启追踪，下载和投稿保持关闭。可稍后关联 Bangumi 条目。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,12)};
        DockPanel.SetDock(hint,Dock.Top);panel.Children.Add(hint);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var save=new Button{Content="加入追踪",Padding=new Thickness(12,6,12,6),Margin=new Thickness(6,12,0,0)};
        SourceUi.Primary(save);hint.Foreground=SourceUi.Secondary;
        buttons.Children.Add(save);
        buttons.Children.Add(new Button{Content="取消",IsCancel=true,Padding=save.Padding,Margin=save.Margin});
        DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
        var names=new TextBox{Name="ManualTitles",Text=initial,AcceptsReturn=true,MaxLength=36400,
            Padding=new Thickness(8),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(names);
        Loaded+=(_,_)=>{names.Focus();names.SelectAll();};
        save.Click+=(_,_)=>{
            try{
                using var db=new Store(RuntimePaths.Database);
                Added=db.TrackManualTitles(names.Text);
                DialogResult=true;
            }catch(Exception e){hint.Text=e.Message;}
        };
    }
}
