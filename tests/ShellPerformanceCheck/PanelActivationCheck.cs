using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void PanelActivationCheck(MainWindow w,Store store){
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var pages=(TabControl)w.FindName("Pages");
        void Drain(Window window){
            window.UpdateLayout();
            window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        }
        object Select(string name){
            var tab=pages.Items.OfType<TabItem>().Single(t=>Equals(t.Header,name));
            pages.SelectedItem=tab;
            Drain(w);
            return tab.Content;
        }
        var control=store.Control();
        foreach(var title in new[]{"批量收件","下载等待","目录监测"}){
            var page=Select(title);
            var timer=(DispatcherTimer)page.GetType().GetField("timer",access)!.GetValue(page)!;
            Check(timer.IsEnabled,title+" 在前台刷新");
            w.WindowState=WindowState.Minimized;
            Drain(w);
            Check(!timer.IsEnabled,title+" 在最小化时停表");
            w.WindowState=WindowState.Normal;
            Drain(w);
            Check(timer.IsEnabled,title+" 恢复后重新刷新");
            Select("运行记录");
            Check(!timer.IsEnabled,title+" 切页后停表");
        }

        // Count actual owner state notifications on a reused view. No account,
        // worker or replacement cleanup is configured in this isolated app.
        var probe=new Border();
        var calls=new List<bool>();
        var clock=new DispatcherTimer{Interval=TimeSpan.FromHours(1)};
        PanelActivation.Poll(probe,clock,calls.Add);
        var studio=new CreatorWorkspace();
        var host=new Window{Width=600,Height=400,Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        try{
            var cleanup=(DockPanel)typeof(CreatorWorkspace).GetMethod("BuildReplacementCleanup",access)!.Invoke(studio,null)!;
            var summary=(TextBlock)((StackPanel)cleanup.Children[0]).Children[1];
            host.Content=new Grid{Children={cleanup,probe}};
            host.Show();Drain(host);
            Check(calls.SequenceEqual(new[]{true})&&summary.Text.Contains("登录后"),"首次加载仅刷新一次，旧稿清理保持未登录");
            for(int i=0;i<3;i++){
                probe.Visibility=Visibility.Collapsed;
                Check(!clock.IsEnabled,"隐藏停止显示刷新");
                probe.Visibility=Visibility.Visible;
                Drain(host);
            }
            host.WindowState=WindowState.Minimized;Drain(host);
            Check(!clock.IsEnabled&&calls.SequenceEqual(new[]{true,true,true,true}),"重复显示没有叠加订阅");
            summary.Text="待刷新";
            host.WindowState=WindowState.Normal;Drain(host);
            Check(clock.IsEnabled&&calls.SequenceEqual(new[]{true,true,true,true,false})&&summary.Text.Contains("登录后"),
                "恢复只进行一次增量刷新，旧稿清理重新核对状态");
        }finally{host.Close();studio.EndSession();}
        Check(!clock.IsEnabled&&store.Control()==control,"关窗停表，队列授权及代次保持原值");
    }
}
