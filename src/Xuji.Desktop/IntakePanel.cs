using System.IO;
using System.Windows;
using Xuji.Core;
namespace Xuji.Desktop;
public partial class MainWindow {
    bool bindingSample;
    void RefreshIntake(Store store){
        var selected=(IntakeRows.SelectedItem as IntakeJob)?.Id;
        var list=store.Intakes();
        if(IntakeRows.ItemsSource is IEnumerable<IntakeJob> prior&&prior.SequenceEqual(list))return;
        var names=list.Count>0?WorkNames.Read(store):WorkNames.Empty;
        var title=(System.Windows.Controls.DataGridTextColumn)IntakeRows.Columns[1];
        title.Header="番名";
        title.Binding=new System.Windows.Data.Binding("Show"){Mode=System.Windows.Data.BindingMode.OneWay,
            Converter=new SourceUi.Display<string>(id=>names.ForShow(id))};
        IntakeRows.ItemsSource=list;
        if(selected!=null)IntakeRows.SelectedItem=list.FirstOrDefault(x=>x.Id==selected);
    }
    void RecheckArrivalClick(object sender,RoutedEventArgs e){
        if(IntakeRows.SelectedItem is not IntakeJob job){IntakeSummary.Text="请先选择一个接收任务。";return;}
        try{
            using var store=new Store(RuntimePaths.Database);
            var reason=store.IntakeReason(job.Id);
            if(MessageBox.Show(this,$"任务 #{job.Id} · {job.Show} S{job.Season} E{job.Episode}\n{reason}\n重新核实该集的最新本机档案？通过后，运行中的队列可继续原任务。","复核收件",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            store.RecheckArrival(job.Id);
            IntakeSummary.Text="已核对当前档案；没有新增任务或变更权限。失败任务仍需单独重试。";
        }catch(Exception ex){IntakeSummary.Text="未更新凭证："+ex.Message;}
    }
    void RetryIntakeClick(object sender,RoutedEventArgs e){
        try{
            if(IntakeRows.SelectedItem is not IntakeJob job)throw new InvalidOperationException("请选择需要重试的接收任务");
            using var store=new Store(RuntimePaths.Database);store.RetryIntake(job.Id);RefreshIntake(store);
            IntakeSummary.Text="原断点及首次等待已保留。未改变全局运行状态。";
        }catch(Exception ex){IntakeSummary.Text=ex.Message;}
    }
    async void QueueIntake(object sender,RoutedEventArgs e){
        if(bindingSample)return;
        if(DiscoveryGrid.SelectedItem is not DiscoveryRow row||!int.TryParse(IntakeEpisode.Text,out var episode)||episode<1){
            DiscoverySummary.Text="请选择已核准条目并填写正整数集号";return;
        }
        bindingSample=true;
        try{
            DiscoveryEpisode gap;long generation;ArrivalTicket ticket;
            using(var s=new Store(RuntimePaths.Database)){
                if(s.ConfiguredEncoder()==null)throw new InvalidOperationException("请在环境与路径指定 FFmpeg");
                generation=s.Control().Generation;
                gap=s.DiscoveryQueue(DateTimeOffset.UtcNow).SingleOrDefault(x=>x.Id==row.Id&&x.Site==row.Site&&x.Season==row.Season&&x.Episode==episode)
                    ??throw new InvalidOperationException("请确认已启动离线队列、追踪下载权限、缺集证据和已有任务");
                ticket=s.CheckArrival(gap);
            }
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="选择自制测试正片（仅离线复制，原件只读）",Filter="本机测试视频|*.mp4"};
            if(dialog.ShowDialog(this)!=true)return;
            var source=dialog.FileName;
            dialog.Title="选择测试尾段";dialog.FileName="";
            if(dialog.ShowDialog(this)!=true)return;
            var tail=dialog.FileName;var bind=IntakeBind.IsChecked==true;
            if(MessageBox.Show(this,$"离线接收 {row.Title} S{row.Season} E{episode}\n正片：{source}\n尾段：{tail}\n保留原文件，另存到新端并自动出片。"+(bind?"三开后将自动模拟投稿。":"不会自动绑定模拟投稿。"),"确认样片与集号",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            DiscoverySummary.Text="正在核对文件指纹…";
            var id=await Task.Run(()=>{
                using var queue=new Store(RuntimePaths.Database);
                return queue.AddIntake(gap,source,tail,bind,generation,ticket);
            });
            IntakeSummary.Text="已排队 #"+id+" · 只处理本机样片。";
            IntakeBind.IsChecked=false;RefreshDiscovery(sender,e);Refresh();IntakeTab.IsSelected=true;
            DiscoverySummary.Text="已提交离线接收任务 #"+id;
        }catch(Exception ex){DiscoverySummary.Text="未排队："+ex.Message;}
        finally{bindingSample=false;}
    }
}
