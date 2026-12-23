using System.IO;
using System.Text.Json;
using System.Windows;
using Xuji.Core;
namespace Xuji.Desktop;
public partial class MainWindow {
    CollectionSnapshot? baseline,readback;
    long? sampleId;
    long previewGeneration;
    void RefreshOrderWork(Store s,long? select=null){
        var previous=select??(OrderHistory.SelectedItem as PendingOrder)?.Id;
        var rows=s.PendingOrders();
        OrderHistory.ItemsSource=rows;
        OrderHistory.SelectedItem=rows.FirstOrDefault(x=>x.Id==previous)??rows.FirstOrDefault();
    }
    void ShowOrderWork(object sender,RoutedEventArgs e){
        try{
            using var s=new Store(RuntimePaths.Database);
            RefreshOrderWork(s);
            var row=OrderHistory.SelectedItem as PendingOrder;
            CollectionSummary.Text=row?.Display??"暂无确认的模拟排序任务";
            ApplySampleButton.IsEnabled=false;
            sampleId=null;baseline=null;readback=null;CollectionRows.ItemsSource=null;
            if(row is {Status:"回读一致"}){
                baseline=s.OrderPreview(row);sampleId=row.RenderId;
                readback=s.SampleSnapshot(row.RenderId);
                CollectionRows.ItemsSource=CollectionReview.Analyze(readback,DateTimeOffset.UtcNow).Rows;
                if(!CollectionReview.Confirm(baseline,readback,DateTimeOffset.UtcNow))
                    CollectionSummary.Text=$"#{row.Id} 历史回读一致，但当前状态已变化或证据过期，请重新核对";
            }
        }catch(Exception ex){CollectionSummary.Text=ex.Message;}
    }
    void CancelOrderWork(object sender,RoutedEventArgs e){
        if(OrderHistory.SelectedItem is not PendingOrder row||row.Status is not ("待处理" or "等待页面")){
            CollectionSummary.Text="请选择仍在等待的排序任务";return;
        }
        try{
            using var s=new Store(RuntimePaths.Database);
            CollectionSummary.Text=s.CancelSampleOrder(row.Id)?"已取消等待，未改成员":"任务已变化，请核对回读记录";
            RefreshOrderWork(s);
        }catch(Exception ex){CollectionSummary.Text=ex.Message;}
    }
    void ApproveSample(object sender,RoutedEventArgs e)=>ShowSeason(true);
    void PreviewSample(object sender,RoutedEventArgs e)=>ShowSeason(false);
    void ShowSeason(bool approve){
        if(DeliveryRows.SelectedItem is not Delivery d){Status.Text="请先选择已回读的模拟投稿";return;}
        if(approve&&MessageBox.Show($"模拟审核通过：{d.Show} S{d.Season} E{d.Episode}，AID {d.Aid}？","仅本机模拟",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        sampleId=null;ApplySampleButton.IsEnabled=false;
        try{
            using var s=new Store(RuntimePaths.Database);
            if(approve)s.PublishSample(d.RenderId);
            previewGeneration=s.Control().Generation;
            var snapshot=s.SampleSnapshot(d.RenderId);
            RefreshOrderWork(s);
            var plan=CollectionReview.Analyze(snapshot,DateTimeOffset.UtcNow);
            baseline=snapshot;readback=null;sampleId=d.RenderId;
            ApplySampleButton.IsEnabled=plan.Verified&&plan.Order.Length>0&&!plan.Order.SequenceEqual(snapshot.Members);
            CollectionRows.ItemsSource=plan.Rows;
            CollectionSummary.Text=$"本机模拟 · {snapshot.Show} S{snapshot.Season} · 公开 {plan.Order.Length} · 在审 {snapshot.Archives.Count(x=>x.State=="review")} · {plan.Reason}";
            CollectionTab.IsSelected=true;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    void ApplySample(object sender,RoutedEventArgs e){
        if(sampleId is not long id||baseline==null)return;
        if(MessageBox.Show($"仅模拟库：按预览顺序提交后台排序任务，页面忙时会延后复核。确认保存 {baseline.Show} 第 {baseline.Season} 季的全部公开稿？","确认模拟排序",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        ApplySampleButton.IsEnabled=false;
        try{
            using var s=new Store(RuntimePaths.Database);
            var task=s.QueueSampleOrder(id,baseline,previewGeneration);
            RefreshOrderWork(s,task);
            CollectionSummary.Text=$"已排队 #{task}，尚未回读。请刷新排序任务核实结果。";
        }catch(Exception ex){CollectionSummary.Text=ex.Message+" 请从「本地渲染任务」重新预览。";}
    }
    CollectionSnapshot? LoadSnapshot(){
        var dialog=new Microsoft.Win32.OpenFileDialog{Filter="离线合集快照|*.json"};
        if(dialog.ShowDialog(this)!=true)return null;
        using var stream=File.OpenRead(dialog.FileName);
        return JsonSerializer.Deserialize<CollectionSnapshot>(stream,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})
            ??throw new InvalidDataException("快照为空");
    }
    void OpenCollection(object sender,RoutedEventArgs e){
        sampleId=null;ApplySampleButton.IsEnabled=false;baseline=null;readback=null;CollectionRows.ItemsSource=null;CollectionSummary.Text="未载入快照";
        try{
            var snap=LoadSnapshot();if(snap==null)return;
            var plan=CollectionReview.Analyze(snap,DateTimeOffset.UtcNow);
            if(plan.Verified)baseline=snap;
            CollectionRows.ItemsSource=plan.Rows;
            CollectionSummary.Text=$"{snap.Show} S{snap.Season} · 合集 {snap.Collection} · {snap.Captured:g} · {plan.Reason}";
        }catch(Exception ex){CollectionSummary.Text="读取失败："+ex.Message;}
    }
    void CheckCollection(object sender,RoutedEventArgs e){
        if(sampleId!=null){CollectionSummary.Text="外部快照请先使用载入离线快照；模拟库保存时自动回读。";return;}
        readback=null;
        if(baseline==null){CollectionSummary.Text="请先载入完整快照";return;}
        try{
            var newer=LoadSnapshot();
            if(newer==null){CollectionSummary.Text="已取消第二次核对";return;}
            readback=newer;
            CollectionSummary.Text=CollectionReview.Confirm(baseline,newer,DateTimeOffset.UtcNow)
                ?"两份离线快照核对一致，表格保留原始预览":"未通过：核实快照时间、身份、完整性及顺序。未执行任何修改";
        }catch(Exception ex){CollectionSummary.Text="核对失败："+ex.Message;}
    }
    void ExportCollection(object sender,RoutedEventArgs e){
        if(baseline==null){CollectionSummary.Text="无有效预览";return;}
        try{
            var now=DateTimeOffset.UtcNow;
            var folder=Directory.CreateDirectory(Path.Combine(RuntimePaths.Data,"reports"));
            var path=Path.Combine(folder.FullName,"collection-"+Guid.NewGuid().ToString("N")+".json");
            var report=new{baseline.Show,baseline.Season,baseline.Collection,baseline.Captured,CheckedAt=now,
                ReadbackAt=readback?.Captured,Confirmed=readback!=null&&CollectionReview.Confirm(baseline,readback,now),
                Preview=CollectionReview.Analyze(baseline,now)};
            using var output=new FileStream(path,FileMode.CreateNew);
            JsonSerializer.Serialize(output,report,new JsonSerializerOptions{WriteIndented=true});
            CollectionSummary.Text="离线核对结果（含稿件ID）："+path;
        }catch(Exception ex){CollectionSummary.Text="导出失败："+ex.Message;}
    }
}
