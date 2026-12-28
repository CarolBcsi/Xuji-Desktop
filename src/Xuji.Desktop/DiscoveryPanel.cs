using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;
public partial class MainWindow {
    readonly LocalCatalog catalog=new();
    CancellationTokenSource? discoveryStop;
    void RefreshDiscovery(object sender,RoutedEventArgs e){
        try{using var store=new Store(RuntimePaths.Database);
            var rows=store.Discoveries(DateTimeOffset.UtcNow);
            var names=rows.Any(x=>x.Bound&&!WorkNames.IsName(x.Title,x.Id))?WorkNames.Read(store):WorkNames.Empty;
            ((DataGridTextColumn)DiscoveryGrid.Columns[0]).Binding=new System.Windows.Data.Binding{
                Mode=System.Windows.Data.BindingMode.OneWay,Converter=new SourceUi.Display<DiscoveryRow>(
                    x=>WorkNames.IsName(x.Title,x.Id)?x.Title:x.Bound?names.ForShow(x.Id):"番名待核")};
            DiscoveryGrid.ItemsSource=rows;
            DiscoveryTotals.Text=$"记录 {rows.Count}  ·  已核准 {rows.Count(x=>x.Bound)}  ·  可准备 {rows.Sum(x=>x.Eligible)} 集。各处进度为集数 / 最高集；失效时保留上次可信值。";
        }catch(Exception ex){DiscoverySummary.Text=ex.Message;}
    }
    void DemoDiscovery(object sender,RoutedEventArgs e){
        if(discoveryStop!=null)return;
        var now=DateTimeOffset.UtcNow;
        SiteDetail demo=new("DemoDaylight","演示 · 白昼",2,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[1],[1],[2]);
        var data=new SiteScan("Sample","main",now,[1,2,3,4,5,6,7],[demo,
            demo with{Id="DemoReview",Title="演示 · 月光",Region=""},
            demo with{Id="DemoError",Title="演示 · 未知",Status="failed",Episodes=[]}]);
        try{using var store=new Store(RuntimePaths.Database);
            DiscoverySummary.Text=store.RecordScan(data,now).Summary;
            RefreshDiscovery(sender,e);
        }catch(Exception ex){DiscoverySummary.Text=ex.Message;}
    }
    void StopDiscovery(object sender,RoutedEventArgs e)=>discoveryStop?.Cancel();
    async void ReadCatalog(object sender,RoutedEventArgs e){
        if(discoveryStop!=null)return;
        var choose=new Microsoft.Win32.OpenFolderDialog{Title="选择含 catalog.json 的离线目录，不访问站点"};
        if(!choose.ShowDialog(this).GetValueOrDefault())return;
        var dir=choose.FolderName;
        var today=(sender as Button)?.Tag as string=="today";
        using var stop=MediaWorkScope.Link();discoveryStop=stop;
        DiscoverySummary.Text="正在读取离线目录和详情…";
        try{
            var report=await Task.Run(()=>{
                var scan=catalog.Load(dir,today,stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                using var store=new Store(RuntimePaths.Database);
                return store.RecordScan(scan,DateTimeOffset.UtcNow,stop.Token);
            });
            DiscoverySummary.Text=report.Summary;
            RefreshDiscovery(sender,e);
        }catch(OperationCanceledException){DiscoverySummary.Text="已取消本轮读取。";}
         catch(Exception ex){DiscoverySummary.Text="未写入本轮结果："+ex.Message;}
        finally{discoveryStop=null;}
    }
    void ConfirmDiscovered(object sender,RoutedEventArgs e){
        if(discoveryStop!=null)return;
        if(DiscoveryGrid.SelectedItem is not DiscoveryRow d||d.Status!="待核准"){
            DiscoverySummary.Text="请选择一条待核准的日本地区记录。";return;
        }
        if(MessageBox.Show(this,$"绑定 {d.Site} / {d.Id} / 第 {d.Season} 季：{d.Title}？新条目三项权限均关闭；同 ID 已有条目保留原授权。","确认加入追番库",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{
            using var store=new Store(RuntimePaths.Database);
            store.ConfirmDiscovery(d.Site,d.Id,d.Season,DateTimeOffset.UtcNow,d);
            DiscoverySummary.Text="已核准，未改变开关。";RefreshDiscovery(sender,e);Refresh();
        }catch(Exception ex){DiscoverySummary.Text="未核准："+ex.Message;}
    }
}
