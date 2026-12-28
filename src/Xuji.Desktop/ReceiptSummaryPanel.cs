using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ReceiptSummaryPanel : UserControl {
    static Brush Ink=>MediaSurface.Ink;
    static Brush Accent=>MediaSurface.Primary;
    readonly Button local=new(){Content="本机模拟"};
    readonly Button history=new(){Content="选择历史副本"};
    readonly Button fromCapture=new(){Content="用本轮统计",IsEnabled=false};
    bool useCapture;
    readonly Button manifest=new(){Content="核对手工清单",IsEnabled=false};
    readonly Button refresh=new(){Content="刷新统计"};
    readonly TextBox account=new(){Width=120,MaxLength=64,VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Foreground=MediaSurface.Muted,Margin=new Thickness(2,6,2,6)};
    readonly ComboBox day=new(){MinWidth=132,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock empty=new(){TextWrapping=TextWrapping.Wrap};
    readonly DataGrid grid=new(){Name="DailySummaryGrid",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,MinHeight=86,HeadersVisibility=DataGridHeadersVisibility.Column};
    static readonly string[] labels=["全部","受理","在审","公开","入集","顺序正确","异常或待核"];
    readonly Button[] metrics=labels.Select(_=>new Button{Margin=new Thickness(2),Padding=new Thickness(2,6,2,6)}).ToArray();
    string? file,clearance;
    ReceiptOverview? current;
    bool reading;
    int filter;

    public ReceiptSummaryPanel(){
        var root=new DockPanel{Margin=new Thickness(12)};Content=root;
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        top.Children.Add(new TextBlock{Text="模拟与历史回执",Foreground=Ink,FontSize=18,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=MediaSurface.Muted,
            Text="按上海受理日统计刷新时的状态。各阶段可重叠，日期无效的记录列入待核日。当前账号的投稿请到 B 站投稿与回查查看。"});
        var tools=new WrapPanel();
        foreach(var c in new Control[]{local,history,new Label{Content="核对标识"},account,manifest,fromCapture,refresh}){
            c.Padding=new Thickness(8,4,8,4);c.Margin=new Thickness(0,6,5,2);tools.Children.Add(c);
        }
        account.ToolTip="与脱敏清单一致的公开 UID 或本机别名，不要填写登录凭据";
        manifest.ToolTip="历史回执核对页提供 JSON 格式示例。清单过期后，重新选择最新文件。";
        top.Children.Add(tools);
        var dates=new DockPanel();
        var caption=new Label{Content="上海日期"};dates.Children.Add(caption);
        day.Margin=new Thickness(0,2,8,2);dates.Children.Add(day);dates.Children.Add(status);
        top.Children.Add(dates);
        var cards=new UniformGrid{Columns=metrics.Length};
        for(int i=0;i<metrics.Length;i++){
            var index=i;metrics[i].Click+=(_,_)=>{filter=index;Draw();};
            cards.Children.Add(metrics[i]);
        }
        top.Children.Add(cards);
        top.Children.Add(new TextBlock{Text="点数字筛选明细。模拟巡检或手工清单超过 40 分钟须重查，旧回执无法证明已公开。",Foreground=MediaSurface.Muted,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,6,2,6)});
        root.Children.Add(MediaSurface.DataView(grid,empty));
        void Column(string header,string property,int width)=>grid.Columns.Add(new DataGridTextColumn{
            Binding=new Binding(property),Header=header,Width=width,ElementStyle=MediaSurface.Cell(property)});
        Column("受理日","Day",104);Column("回执","AcceptedText",72);Column("稿件","State",86);
        Column("合集位置","Position",108);Column("异常与下一步","Note",270);
        Column("番 ID","Show",96);Column("季","Season",46);Column("集","Episode",46);
        Column("AID","Aid",144);Column("BVID","Bvid",136);

        grid.FrozenColumnCount=1;
        PanelActivation.WhenShown(this,async ()=>await Read());
        local.Click+=async (_,_)=>{file=clearance=null;useCapture=false;await Read();};
        history.Click+=async (_,_)=>{
            var pick=new OpenFileDialog{Filter="旧流水线业务副本|pipeline_state.json",CheckFileExists=true};
            if(pick.ShowDialog()!=true)return;
            file=pick.FileName;clearance=null;useCapture=false;await Read();
        };
        manifest.Click+=async (_,_)=>{
            var pick=new OpenFileDialog{Filter="脱敏稿件清单|*.json",CheckFileExists=true};
            if(pick.ShowDialog()!=true)return;
            clearance=pick.FileName;useCapture=false;await Read();
        };
        fromCapture.Click+=async (_,_)=>{useCapture=true;clearance=null;await Read();};
        refresh.Click+=async (_,_)=>await Read();
        account.TextChanged+=(_,_)=>{
            if(clearance==null&&!useCapture)return;
            useCapture=false;
            clearance=null;current=null;Draw();status.Text="标识已变更，请重新选择手工清单。";
        };
        day.SelectionChanged+=(_,_)=>Draw();
    }
    void Draw(){
        var rows=current?.Rows??[];
        if(day.SelectedItem is string selected&&selected!="全部日期")rows=rows.Where(x=>x.Day==selected).ToArray();
        var totals=ReceiptSummary.Tally("",rows);
        int[] values=[rows.Length,totals.Accepted,totals.Reviewing,totals.Published,totals.Joined,totals.Sorted,totals.Issues];
        for(int i=0;i<metrics.Length;i++){
            var active=i==filter;
            metrics[i].Content=labels[i]+"\n"+(current==null?"—":values[i].ToString("N0"));
            metrics[i].Background=active?Accent:Brushes.White;
            metrics[i].Foreground=active?Brushes.White:Ink;
            metrics[i].FontWeight=active?FontWeights.Bold:FontWeights.Normal;
        }
        grid.ItemsSource=rows.Where(x=>filter switch{
            1=>x.Accepted,2=>x.Reviewing,3=>x.Published,4=>x.Joined,5=>x.Sorted,6=>x.Issue,_=>true
        }).ToArray();
        empty.Visibility=grid.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
        empty.Text=current==null?(reading?"正在读取本机记录…":"暂无可显示的统计"):
            current.Rows.Length==0?"暂无回执，可选择历史副本查看。":"当前日期或筛选条件没有匹配的回执。";
    }
    async Task Read(){
        if(reading)return;
        reading=true;
        var prior=day.SelectedItem as string;
        local.IsEnabled=history.IsEnabled=account.IsEnabled=manifest.IsEnabled=fromCapture.IsEnabled=refresh.IsEnabled=day.IsEnabled=false;
        var captured=useCapture;var source=file;var proof=clearance;var expected=account.Text.Trim();
        var database=RuntimePaths.Database;
        current=null;Draw();status.Text="正在读取本机证据…";
        try{
            var summary=await Task.Run(()=>{
                if(source==null){
                    if(!File.Exists(database))throw new InvalidDataException("本机尚无离线库。");
                    using var store=new Store(database);
                    return store.SummarizeReceipts(DateTimeOffset.UtcNow);
                }
                if(!Path.GetFileName(source).Equals("pipeline_state.json",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 pipeline_state.json 离线业务副本。");
                var old=ArchiveReconcile.ReadLegacy(source);
                if(captured){
                    using var session=new Store(database);
                    return ReceiptSummary.FromHistory(old,session.CompareCaptured(old,expected)) with{Source="历史副本与本机分页"};
                }
                var report=proof==null?null:ArchiveReconcile.Compare(old,proof,expected,DateTimeOffset.UtcNow);
                return ReceiptSummary.FromHistory(old,report);
            });
            current=summary;filter=0;
            var days=new[]{"全部日期"}.Concat(summary.Days.Select(x=>x.Day)).ToArray();
            day.ItemsSource=days;day.SelectedIndex=Math.Max(0,Array.IndexOf(days,prior));
            var asOf=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
            status.Text=$"{summary.Source} · 已合并重复 {summary.Duplicates} 条 · 上海 {asOf:MM-dd HH:mm:ss} 刷新";
            if(summary.Rows.Any(x=>x.State=="待刷新"))status.Text+=" · 存在过期或不完整证据";
            Draw();
        }catch(InvalidDataException ex){status.Text=ex.Message;}
        catch(InvalidOperationException ex){status.Text=ex.Message;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or NotSupportedException){
            status.Text="无法完整读取离线证据，请检查文件或稍后刷新。";
        }finally{
            reading=false;local.IsEnabled=history.IsEnabled=refresh.IsEnabled=day.IsEnabled=true;
            account.IsEnabled=manifest.IsEnabled=fromCapture.IsEnabled=source!=null;
            if(current==null){day.ItemsSource=null;Draw();}
        }
    }
}
