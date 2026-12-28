using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ScanHistoryWindow:Window {
    readonly TextBox site=new(){Width=145,MaxLength=64,ToolTip="精确快照来源编号，留空查询全部"};
    readonly ComboBox lane=new(){Width=112,ItemsSource=new[]{"全部通道","全站主线","当日快线"},SelectedIndex=0};
    readonly Button refresh=new(){Content="查询最新"},older=new(){Content="更早一页",IsEnabled=false};
    readonly DataGrid grid=new(){AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        HeadersVisibility=DataGridHeadersVisibility.Column,CanUserSortColumns=false};
    readonly TextBlock detail=Line(""),status=Line("");
    static TextBlock Line(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    long cursor=long.MaxValue;
    bool busy;

    public ScanHistoryWindow(){
        Title="扫描轮次 · 离线观测记录";
        Width=Math.Min(1070,SystemParameters.WorkArea.Width);Height=Math.Min(660,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(660,Width);MinHeight=Math.Min(440,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(14)};
        var head=new StackPanel();
        head.Children.Add(Line("可信数 / 本轮唯一番季数。失败包括详情、冲突和其他无效证据，未检查与跳过单列。仅同站同通道完整快照才比较变化。"));
        head.Children.Add(Line("时间为北京时间。历史统计不授权收件；过期、冲突、暂停等请回发现页复核。本站外的更新情况不能由本页判断。"));
        var buttons=new WrapPanel();
        foreach(var item in new FrameworkElement[]{Line("快照来源编号"),site,lane,refresh,older}){
            item.Margin=new Thickness(4);buttons.Children.Add(item);
        }
        var more=new Button{Content="全部列",Margin=new Thickness(4),ToolTip="显示周表、各类失败和时效等全部字段"};
        buttons.Children.Add(more);
        head.Children.Add(buttons);
        head.Children.Add(status);
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        DockPanel.SetDock(detail,Dock.Bottom);root.Children.Add(detail);
        void Column(string name,string property,int width)=>grid.Columns.Add(new DataGridTextColumn{
            Header=name,Binding=new Binding(property),Width=width
        });
        Column("记录时间","Time",124);Column("站点","Site",90);Column("通道","Channel",78);
        Column("可信","Ratio",75);Column("判断","Outcome",166);Column("周表","Coverage",100);
        Column("失败","Failed",52);Column("熔断/暂停","Skipped",75);Column("未检查","Unchecked",66);
        Column("详情失败","DetailFailed",76);Column("冲突","Conflicts",48);Column("时效","Freshness",96);
        int[] priority=[5,7,9,10,8,2,11];
        int[] widths=[129,85,71,60,137,77,53,84,70,78,56,90];
        bool expanded=false;
        var label=new Style(typeof(TextBlock));
        label.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        label.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,2,4,2)));
        label.Setters.Add(new Setter(ToolTipProperty,new Binding("Text"){RelativeSource=RelativeSource.Self}));
        foreach(var column in grid.Columns.Cast<DataGridTextColumn>())column.ElementStyle=label;
        int oldCount=-1;
        void Fit(){
            if(grid.ActualWidth<100)return;
            double available=grid.ActualWidth-SystemParameters.VerticalScrollBarWidth-5;
            int sum=widths.Sum(),count=0;
            more.Visibility=sum>available?Visibility.Visible:Visibility.Collapsed;
            more.Content=expanded?"常用列":"全部列";
            while(!expanded&&sum>available&&count<priority.Length)sum-=widths[priority[count++]];
            if(count==oldCount)return;
            oldCount=count;
            for(int i=0;i<widths.Length;i++){
                var c=grid.Columns[i];
                c.Visibility=priority.AsSpan(0,count).Contains(i)?Visibility.Collapsed:Visibility.Visible;
                c.MinWidth=widths[i];c.Width=new DataGridLength(widths[i],DataGridLengthUnitType.Star);
            }
        }
        grid.SizeChanged+=(_,e)=>{if(e.WidthChanged)Fit();};
        more.Click+=(_,_)=>{expanded=!expanded;Fit();};
        grid.SelectionChanged+=(_,_)=>detail.Text=grid.SelectedItem is ScanRound r?
            $"#{r.Id} · 采集：{r.SourceTime} · 查询时效：{r.Freshness}\n{r.Detail}":"";
        root.Children.Add(grid);Content=root;
        void Reset(){cursor=long.MaxValue;older.IsEnabled=false;grid.ItemsSource=null;status.Text="条件已变，请查询最新。";}
        site.TextChanged+=(_,_)=>Reset();
        lane.SelectionChanged+=(_,_)=>Reset();
        Loaded+=async (_,_)=>await LoadPage(long.MaxValue);
        refresh.Click+=async (_,_)=>await LoadPage(long.MaxValue);
        older.Click+=async (_,_)=>await LoadPage(cursor);
    }
    async Task LoadPage(long before){
        if(busy)return;
        busy=true;site.IsEnabled=lane.IsEnabled=refresh.IsEnabled=older.IsEnabled=false;
        var key=site.Text.Trim();
        string channel=lane.SelectedIndex switch{1=>"main",2=>"today",_=>""};
        status.Text="正在读取本机轮次…";grid.ItemsSource=null;
        try{
            var rows=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return db.ScanHistory(DateTimeOffset.UtcNow,key,channel,before);
            });
            grid.ItemsSource=rows;
            cursor=rows.Count==100?rows[^1].Id:long.MaxValue;
            older.IsEnabled=rows.Count==100;
            status.Text=rows.Count==0?"无对应记录，不代表没有更新。":$"按记录顺序倒序 · 本页 {rows.Count} 轮 · 选择一行查看完整原因";
            if(rows.Count>0)grid.SelectedIndex=0;
        }catch(ArgumentException e){status.Text=e.Message;}
        catch(Exception){status.Text="读取失败，请检查资料库并重试。";}
        finally{busy=false;site.IsEnabled=lane.IsEnabled=refresh.IsEnabled=true;}
    }
}
