using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ContinuityPanel : UserControl {
    readonly TextBlock heading=new(){TextWrapping=TextWrapping.Wrap,FontSize=18};
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    readonly ListBox rows=new(){MinHeight=100};
    readonly Button confirm=new(){Content="确认本页已读并移至下一页",Padding=new Thickness(12,5,12,5),IsEnabled=false};
    ContinuityPage? page;
    readonly Button history=new(){Content="交接历史",Padding=new Thickness(12,5,12,5),Margin=new Thickness(8,0,0,0)};
    readonly Button older=new(){Content="更早记录",Padding=new Thickness(12,5,12,5),Visibility=Visibility.Collapsed};
    long before=long.MaxValue;
    bool viewingHistory;
    public ContinuityPanel(){
        var root=new DockPanel{Margin=new Thickness(14)};
        var top=new StackPanel();
        DockPanel.SetDock(top,Dock.Top);
        root.Children.Add(top);
        top.Children.Add(heading);top.Children.Add(summary);
        var refresh=new Button{Content="刷新证据",Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,10,0)};
        var controls=new WrapPanel();
        controls.Children.Add(refresh);controls.Children.Add(confirm);
        controls.Children.Add(history);controls.Children.Add(older);
        history.Click+=(_,_)=>{viewingHistory=!viewingHistory;before=long.MaxValue;Read(false);};
        older.Click+=(_,_)=>Read(false);
        top.Children.Add(controls);top.Children.Add(status);
        ScrollViewer.SetHorizontalScrollBarVisibility(rows,ScrollBarVisibility.Disabled);
        rows.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        root.Children.Add(rows);
        Content=root;
        PanelActivation.WhenShown(this,()=>{before=long.MaxValue;Read(false);});
        refresh.Click+=(_,_)=>{before=long.MaxValue;Read(false);};
        confirm.Click+=(_,_)=>Read(true);
    }
    static TextBlock Line(string value)=>new(){
        Text=value,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,4,2,4)
    };
    static string Fingerprint(string code)=>code==""?"无记录":Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)))[..16];
    static string Format(long? t)=>t is long ms?DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"暂无";
    void Read(bool move){
        confirm.IsEnabled=older.IsEnabled=false;
        rows.ItemsSource=null;summary.Text=heading.Text="";
        history.Content=viewingHistory?"返回待交接":"交接历史";
        older.Visibility=viewingHistory?Visibility.Visible:Visibility.Collapsed;
        try{
            using var store=new Store(RuntimePaths.Database);
            if(viewingHistory){
                page=null;
                var list=store.HandoffHistory(before,51);
                heading.Text="已确认的交接点   ·   仅离线记录";
                status.Text="确认时的全库摘要可能包含后续页，已读范围以事件和样本编号为准。";
                rows.ItemsSource=list.Take(50).Select(x=>$"交接 #{x.Id} · {Format(x.At)} · 修订 {x.Revision} · 事件 ({x.FromEvent}, {x.ThroughEvent}] · 样本 ({x.FromSample}, {x.ThroughSample}]\n{x.Summary}\n页指纹 {x.Digest}").Select(Line).ToArray();
                if(list.Count==0)status.Text="暂无交接历史，先在待交接页核对新增事件和样本。";
                if(list.Count>50){older.IsEnabled=true;before=list[49].Id;}
                return;
            }
            if(move&&page!=null)store.ConfirmContinuityPage(page);
            var report=store.Continuity(DateTimeOffset.UtcNow);
            var duration=TimeSpan.FromMilliseconds(report.CleanMilliseconds);
            var latest=report.Latest;
            heading.Text=$"本机离线队列连续运行 {(long)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}   ·   不含账号运行时长";
            var code=latest?.Code??"";
            summary.Text=$"样本 {report.Count} 条 · 最近 {Format(latest?.At)} · 离线受理累计 {latest?.Receipts??0} · 独立约每 45 秒采集，间隔超过 150 秒重计\n"+
            $"最近本机任务成功记录　{report.LastBusiness}\n最后正常样本 {Format(report.LastSuccess)} · 首错 {Format(report.FirstError)} · 恢复 {Format(report.Recovered)}\n"+
                $"代码变化 {Format(report.LastCodeChange)} · 构建摘要 {Fingerprint(code)} · 重置原因：{report.Reset}\n"+
                $"未决：{(latest==null?"无样本":report.Unresolved==""?"未检出":report.Unresolved)} · 下一步：{report.Next}";
            page=store.ContinuityHandoff();
            rows.ItemsSource=page.Events.Select(x=>$"事件 #{x.Id} · {x.At} · {x.Kind} · {x.Detail}")
                .Concat(page.Samples.Select(x=>$"样本 #{x.Id} · {Format(x.At)} · 至事件 #{x.Through} · 代次 {x.Generation} · {(x.Fault==""&&x.Unresolved==""?"无异常标记":x.Fault+" "+x.Unresolved)} · 受理 {x.Receipts} · 构建摘要 {Fingerprint(x.Code)}")).Select(Line).ToArray();
            status.Text=$"{(page.Gap?"证据缺口，禁止拼接 · ":"")}事件 #{page.After} +{page.Events.Count} · 样本 #{page.SampleAfter} +{page.Samples.Count} · {(page.More?"还有下一页":"当前末页")} · 确认仅推进交接点，不删除原始日志。";
            confirm.IsEnabled=page.Events.Count+page.Samples.Count>0;
        }catch(Exception ex){status.Text="读取失败："+ex.Message;}
    }
}
