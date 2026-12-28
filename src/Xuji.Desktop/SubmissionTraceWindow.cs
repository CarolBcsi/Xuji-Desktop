using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed class SubmissionTraceWindow:Window {
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    public SubmissionTraceWindow(SubmissionRow selected){
        CreatorVisual.WindowStyle(this);
        Title="查看提交轨迹 · 离线账本";Width=810;Height=530;
        MinWidth=540;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(16)};
        var header=new StackPanel();
        string subject=$"{selected.Show} · S{selected.Season} 第 {selected.Episode} 集";
        var titleRow=CreatorVisual.Text(subject,CreatorVisual.Ink,17,true);
        titleRow.TextWrapping=TextWrapping.NoWrap;titleRow.TextTrimming=TextTrimming.CharacterEllipsis;titleRow.ToolTip=subject;
        var refresh=new Button{Content="重新读取本机记录",Padding=new Thickness(11,6,11,6),Margin=new Thickness(8,0,0,0)};
        DockPanel.SetDock(refresh,Dock.Right);
        header.Children.Add(new DockPanel{Margin=new Thickness(0,0,0,6),Children={refresh,titleRow}});
        header.Children.Add(CreatorVisual.Text($"提交记录 {selected.Attempt}  ·  仅本机证据，不代表线上受理。"));
        status.Foreground=CreatorVisual.Muted;
        header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        foreach(var (title,key,width) in new[]{("上海时间","Time",170d),("阶段","Stage",112d),("含义","Explanation",0d)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5)));
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(key),ElementStyle=style,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        }
        panel.Children.Add(CreatorVisual.Table(grid,"没有找到这次提交的本机轨迹。"));Content=panel;
        void Read(){
            grid.ItemsSource=null;
            try{
                using var store=new Store(RuntimePaths.Database);
                var trace=store.SubmissionTrace(selected);
                grid.ItemsSource=trace.Steps;
                status.Text=(trace.Steps.Length==0?"缺少本机轨迹。":"")+trace.Next;
            }catch(Exception ex){status.Text="未能读取："+ex.Message;}
        }
        refresh.Click+=(_,_)=>Read();Read();
    }
}
