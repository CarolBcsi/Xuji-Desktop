using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class SeasonRepairPanel : UserControl {
    readonly ComboBox scenario=new(){Width=285,HorizontalAlignment=HorizontalAlignment.Left};
    readonly Button apply=new(){Content="锁内复查并写入模拟库",Padding=new Thickness(12,6,12,6),IsEnabled=false};
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)};
    readonly Button queue=new(){Name="QueueRepair",Content="确认加入修复队列",IsEnabled=false};
    readonly Button retry=new(){Name="RetryRepair",Content="重新核实并继续",IsEnabled=false};
    readonly TextBlock progress=new(){Name="RepairProgress",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,10)};
    readonly Image cover=new(){Width=192,Height=108,HorizontalAlignment=HorizontalAlignment.Left};
    SeasonRepairInput? pending;
    public SeasonRepairPanel(){
        var panel=new StackPanel{Margin=new Thickness(16)};
        panel.Children.Add(new TextBlock{Text="梦幻之境 · 合集修复演练",FontSize=19});
        panel.Children.Add(new TextBlock{Text="使用合成帧及模拟公开稿 1–4，旧稿 1–3 优先回填。不会访问平台、修改番库或创建投稿任务。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,12)});
        scenario.ItemsSource=new[]{"旧集离线，重建并回填","匹配唯一替代合集","目录缺页","额度不足","旧 ID 未核实","旧稿第 2 集不再公开","首次新建"};
        scenario.SelectedIndex=0;
        panel.Children.Add(scenario);
        var row=new WrapPanel{Margin=new Thickness(0,12,0,0)};
        var preview=new Button{Content="预检",Padding=new Thickness(12,6,12,6),Margin=new Thickness(0,0,12,0)};
        var reload=new Button{Content="刷新修复进度"};
        row.Children.Add(preview);row.Children.Add(queue);row.Children.Add(reload);row.Children.Add(retry);
        panel.Children.Add(row);
        panel.Children.Add(summary);
        panel.Children.Add(new TextBlock{Text="后台队列 · 每步重新读取独立模拟平台",FontWeight=FontWeights.Bold});
        panel.Children.Add(progress);
        panel.Children.Add(new TextBlock{Text="在「本地队列设置」启动离线队列。先回填旧稿再补最新集，最终复核后才算通过。",TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new Separator{Margin=new Thickness(0,16,0,12)});
        panel.Children.Add(new TextBlock{Text="单次封面与文案演练 · 不影响后台队列，不作为回读验收",TextWrapping=TextWrapping.Wrap});
        apply.HorizontalAlignment=HorizontalAlignment.Left;apply.Margin=new Thickness(0,8,0,8);
        panel.Children.Add(apply);panel.Children.Add(cover);
        reload.Click+=(_,_)=>RefreshTask();
        queue.Click+=(_,_)=>ConfirmQueue(false);
        retry.Click+=(_,_)=>ConfirmQueue(true);
        Loaded+=(_,_)=>RefreshTask();
        scenario.SelectionChanged+=(_,_)=>{apply.IsEnabled=queue.IsEnabled=retry.IsEnabled=false;pending=null;cover.Source=null;summary.Text="";RefreshTask();};
        preview.Click+=(_,_)=>{
            pending=Fixture();
            var result=SeasonRepair.Evaluate(pending,DateTimeOffset.UtcNow);
            apply.IsEnabled=result.Allowed;
            RefreshTask();
            cover.Source=null;
            summary.Text=result.Reason+"  "+result.Title+(result.Allowed?"\n公开稿 AID 顺序："+string.Join(" → ",result.PublicOrder):"");
        };
        apply.Click+=(_,_)=>{
            if(pending==null)return;
            try{
                using var store=new Store(RuntimePaths.Database);
                var result=store.ApplySeasonRepair(pending,Fixture);
                summary.Text=(result.Changed?"模拟回读一致":"已经处理，无需重复修改")+" · "+result.Id+" · "+result.Title+"\n公开稿 AID 顺序："+string.Join(" → ",result.Members);
                if(result.Cover.Length>0){
                    using var stream=new MemoryStream(result.Cover);
                    var bitmap=new BitmapImage();
                    bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();
                    cover.Source=bitmap;
                }
            }catch(Exception ex){summary.Text=ex.Message;}
            finally{apply.IsEnabled=false;}
        };
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
    SeasonRepairTask? active;
    void RefreshTask(){
        queue.IsEnabled=retry.IsEnabled=false;
        try{
            using var store=new Store(RuntimePaths.Database);
            var account="sample-dream-"+scenario.SelectedIndex;
            active=store.SeasonRepairs().SingleOrDefault(x=>x.Account==account);
            var running=store.Control().Intent=="simulation";
            progress.Text=active==null?"当前场景暂无任务，先预检。":
                (running?"队列已启动":"队列已停止")+" · "+active.Label;
            if(active!=null&&pending==null&&summary.Text.StartsWith("已登记 #",StringComparison.Ordinal)){
                summary.Text=active.State switch{
                    "回读一致"=>$"已登记 #{active.Id}，最终回读一致。",
                    "待核实"=>$"已登记 #{active.Id}，需要人工核实后再继续。",
                    _=>$"已登记 #{active.Id}，当前{active.State}。点“刷新修复进度”查看后台结果。"
                };
            }
            bool ok=pending!=null&&SeasonRepair.Evaluate(pending,DateTimeOffset.UtcNow).Allowed;
            queue.IsEnabled=active==null&&ok;
            retry.IsEnabled=active?.State=="待核实"&&ok;
            if(active?.State=="待核实"&&!ok)progress.Text+="。请重新预检后再继续。";
        }catch(Exception){progress.Text="无法读取模拟任务，请核对本地数据库。";}
    }
    void ConfirmQueue(bool resume){
        if(pending==null||resume&&active==null)return;
        try{
            using var store=new Store(RuntimePaths.Database);
            var id=resume?store.RetrySeasonRepair(active!,pending,Fixture):store.QueueSeasonRepair(pending,Fixture);
            summary.Text=$"已登记 #{id}";
        }catch(Exception ex){summary.Text="未确认入队："+ex.Message;}
        finally{apply.IsEnabled=false;pending=null;RefreshTask();}
    }
    SeasonRepairInput Fixture(){
        var x=SeasonRepair.DreamFixture(DateTimeOffset.UtcNow);
        var snap=x.Snapshot with{Account="sample-dream-"+scenario.SelectedIndex};
        x=x with{Snapshot=snap};
        return scenario.SelectedIndex switch{
            1=>x with{Total=1,Directory=[new("9501","梦境","dream",1,"存量合集")],Snapshot=snap with{Collection="9501"}},
            2=>x with{PageCount=2},
            3=>x with{QuotaHold=true},
            4=>x with{OfflineVerified=false},
            5=>x with{Snapshot=snap with{Archives=snap.Archives.Select(a=>a.Episode==2?a with{State="locked"}:a).ToArray()}},
            6=>x with{OldId="",OfflineVerified=false},
            _=>x
        };
    }
}
