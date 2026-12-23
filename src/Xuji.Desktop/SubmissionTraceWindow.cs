using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;
public sealed class SubmissionTraceWindow:Window {
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    public SubmissionTraceWindow(SubmissionRow selected){
        Title="查看提交轨迹 · 离线账本";Width=810;Height=530;
        MinWidth=540;MinHeight=380;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new DockPanel{Margin=new Thickness(16)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{FontSize=18,FontWeight=FontWeights.SemiBold,
            Text=$"{selected.Show} · S{selected.Season} 第 {selected.Episode} 集",TextWrapping=TextWrapping.Wrap});
        header.Children.Add(new TextBlock{Text="提交记录："+selected.Attempt+"  ·  仅本机证据，不代表线上受理。",TextWrapping=TextWrapping.Wrap});
        var refresh=new Button{Content="重新读取本机记录",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(11,6,11,6),Margin=new Thickness(0,8,0,0)};
        header.Children.Add(refresh);header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        foreach(var (title,key,width) in new[]{("上海时间","Time",170d),("阶段","Stage",112d),("含义","Explanation",0d)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5)));
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(key),ElementStyle=style,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        }
        panel.Children.Add(grid);Content=panel;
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