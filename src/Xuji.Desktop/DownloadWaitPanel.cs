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

    public DownloadWaitPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{reload,status,table})RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(14)};
        var top=new StackPanel();
        var bar=new DockPanel();DockPanel.SetDock(reload,Dock.Right);bar.Children.Add(reload);bar.Children.Add(status);
        top.Children.Add(bar);
        top.Children.Add(new TextBlock{Text="按首次等待时间排列。只读本机缺集和素材接收记录，刷新不会启动下载或重置时钟。重试时间表示最早重试时点，不保证届时执行。",
            Margin=new Thickness(0,7,0,0),TextWrapping=TextWrapping.Wrap});
        top.Children.Add(reasons);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        foreach(var (label,key,width) in new[]{("番名","Title",155),("季集","Part",104),("等待时长","Duration",120),("当前状态","State",122),
            ("原因","Reason",175),("重试时间","Retry",165),("失败次数","Failures",90),("首次等待","First",166),
            ("分类","Kind",70),("来源","Site",90),("番剧 ID","Show",100)})
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(key),Width=width});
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
            var report=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return db.DownloadWaitStatus(DateTimeOffset.UtcNow);
            });
            var previous=table.SelectedItem as DownloadWaitRow;
            table.ItemsSource=report.Rows;
            if(previous!=null)table.SelectedItem=report.Rows.FirstOrDefault(x=>x.Site==previous.Site&&x.Show==previous.Show&&
                x.Season==previous.Season&&x.Episode==previous.Episode);
            status.Text=$"有效等待 {report.Rows.Length} 集  ·  需人工核对 {report.Rows.Count(x=>x.State=="待人工核对")} 集  ·  {DateTime.Now:HH:mm:ss} 更新";
            reasons.Text=report.Excluded.Count==0?"每 15 秒更新本页；未知、未授权、过期及本地已齐的集数不计入。":
                "本次未计入："+string.Join("；",report.Excluded.Select(p=>$"{p.Key} {p.Value} 集"));
            empty.Text=report.Rows.Length==0?"暂无符合条件的等待记录。请在「快照缺集对照」核对来源和权限。":"";
        }catch(Exception ex){
            table.ItemsSource=null;status.Text="本机等待记录暂不可用";reasons.Text=ex.Message;empty.Text="请稍后刷新";
        }finally{busy=false;reload.IsEnabled=true;}
    }
}
