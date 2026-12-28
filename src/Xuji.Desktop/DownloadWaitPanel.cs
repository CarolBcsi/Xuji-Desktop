using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class DownloadWaitPanel : UserControl {
    readonly Button reload=new(){Name="RefreshDownloadWait",Content="刷新等待",Padding=new Thickness(12,5,12,5)};
    readonly TextBlock status=new(){Name="DownloadWaitStatus",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
        FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(Color.FromRgb(8,127,115))};
    readonly TextBlock reasons=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,7,0,10)};
    readonly TextBlock empty=new(){TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Center,
        VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(20,40,20,0),IsHitTestVisible=false};
    readonly DataGrid table=new(){Name="DownloadWaitRows",AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        FrozenColumnCount=0,Background=Brushes.White,MinHeight=92};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    bool busy;
    WorkNames names=WorkNames.Empty;

    public DownloadWaitPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{reload,status,table})RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(14)};
        var top=new StackPanel();
        var bar=new DockPanel();DockPanel.SetDock(reload,Dock.Right);bar.Children.Add(reload);bar.Children.Add(status);
        top.Children.Add(bar);
        const string guide="按首次等待时间排序。刷新不触发下载。选中分集查看等待原因和最早重试时间。";
        var detail=new TextBlock{Name="DownloadWaitDetail",Text=guide,Margin=new Thickness(0,7,0,0),
            TextWrapping=TextWrapping.Wrap,MaxHeight=66,TextTrimming=TextTrimming.CharacterEllipsis};
        top.Children.Add(detail);
        table.SelectionChanged+=(_,_)=>{
            if(table.SelectedItem is not DownloadWaitRow row){detail.Text=guide;detail.ToolTip=null;return;}
            string title=WorkNames.IsName(row.Title,row.Show)?row.Title:names.ForShow(row.Show);
            detail.Text=$"{title}  {row.Part}  ·  已等待 {row.Duration}"+
                (row.RetryAt!=null?$"  ·  最早重试 {row.Retry}":"")+
                (WorkNames.HasText(row.Reason)?$"\n{row.Reason}":"");
            detail.ToolTip=detail.Text+$"\n来源 {SourceWorkspace.Friendly(row.Site)}  ·  番库编号 {row.Show}";
        };
        top.Children.Add(reasons);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        foreach(var (label,key,width) in new[]{("番名","Title",155),("季集","Part",104),("等待时长","Duration",120),("当前状态","State",122),
            ("原因","Reason",175),("重试时间","Retry",165),("失败次数","Failures",90),("首次等待","First",166),
            ("分类","Kind",70),("来源","Site",124)}){
            var binding=new Binding(key){Mode=BindingMode.OneWay};
            if(key=="Title")binding=new Binding{Mode=BindingMode.OneWay,Converter=new SourceUi.Display<DownloadWaitRow>(
                row=>WorkNames.IsName(row.Title,row.Show)?row.Title:names.ForShow(row.Show))};
            if(key=="Site")binding.Converter=new SourceUi.Display<string>(SourceWorkspace.Friendly);
            var style=SourceUi.ReadableCell();
            if(key is "Title" or "Reason"){
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                style.Setters.Add(new Setter(MaxHeightProperty,44d));
            }
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=binding,Width=width,ElementStyle=style});
        }
        table.RowStyle=new Style(typeof(DataGridRow),TryFindResource(typeof(DataGridRow)) as Style){
            Setters={new Setter(ToolTipProperty,new Binding("Show"){StringFormat="番库编号 {0}"})}};
        table.FrozenColumnCount=2;
        var body=new Grid();body.Children.Add(table);body.Children.Add(empty);root.Children.Add(body);Content=root;
        reload.Click+=async (_,_)=>await RefreshData();
        timer.Tick+=async (_,_)=>await RefreshData();
        IsVisibleChanged+=async (_,_)=>{
            if(IsVisible){timer.Start();await RefreshData();}else timer.Stop();
        };
        Unloaded+=(_,_)=>timer.Stop();
    }

    async Task RefreshData(){
        if(busy)return;
        busy=true;reload.IsEnabled=false;
        try{
            var snapshot=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var report=db.DownloadWaitStatus(DateTimeOffset.UtcNow);
                return (report,names:report.Rows.Any(x=>!WorkNames.IsName(x.Title,x.Show))?WorkNames.Read(db):WorkNames.Empty);
            });
            Display(snapshot.report,snapshot.names);
        }catch(Exception ex){
            table.ItemsSource=null;status.Text="本机等待记录暂不可用";reasons.Text=ex.Message;empty.Text="请稍后刷新";
        }finally{busy=false;reload.IsEnabled=true;}
    }
    internal void Display(DownloadWaitReport report,WorkNames titles){
        names=titles;
        var previous=table.SelectedItem as DownloadWaitRow;
        table.ItemsSource=report.Rows;
        if(previous!=null)table.SelectedItem=report.Rows.FirstOrDefault(x=>x.Site==previous.Site&&x.Show==previous.Show&&
            x.Season==previous.Season&&x.Episode==previous.Episode);
        status.Text=$"有效等待 {report.Rows.Length} 集  ·  需核对 {report.Rows.Count(x=>x.State=="待人工核对")} 集  ·  {DateTime.Now:HH:mm:ss} 更新";
        reasons.Text=report.Excluded.Count==0?"每 15 秒更新本页，未授权、过期及本地已齐的集数不计入。":
            "本次未计入："+string.Join("；",report.Excluded.Select(p=>$"{p.Key} {p.Value} 集"));
        empty.Text=report.Rows.Length==0?"暂无符合条件的等待记录。请在「快照缺集对照」核对来源和权限。":"";
    }
}
