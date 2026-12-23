using System.Windows;
using Xuji.Core;
namespace Xuji.Desktop;
public partial class MainWindow {
    void OpenShortBatch(object sender,RoutedEventArgs e){
        try{new ShortBatchWindow{Owner=this}.ShowDialog();Refresh();}
        catch(Exception ex){Status.Text="短版出片："+ex.Message;}
    }
    DispatchSettings Selection()=>new((WorkMode)ModeChoice.SelectedIndex,(PriorityMode)PriorityChoice.SelectedIndex);
    void LoadDispatch(){
        try{
            using var s=new Store(RuntimePaths.Database);
            var setting=s.Dispatch();
            ModeChoice.SelectedIndex=(int)setting.Mode;
            PriorityChoice.SelectedIndex=(int)setting.Priority;
            AppliedMode.Text="已保存："+setting.Label+" · "+setting.PriorityLabel;
        }catch(Exception ex){DispatchSummary.Text=ex.Message;}
    }
    void ViewDispatch(object sender,RoutedEventArgs e){
        try{
            var chosen=Selection();
            using var s=new Store(RuntimePaths.Database);
            var list=s.PreviewDispatch(chosen);
            DispatchRows.ItemsSource=list;
            var current=s.Dispatch();
            AppliedMode.Text="已保存："+current.Label+" · "+current.PriorityLabel;
            RepairSummary.Text="补档核对："+s.RepairStatus()+"。自动回常规需正常自动运行且额度明确可用。";
            DispatchSummary.Text=$"只读预览 · {chosen.Label} · {chosen.PriorityLabel} · {list.Count} 条待办。{chosen.Effects}。未切换当前模式。";
        }catch(Exception ex){DispatchSummary.Text=ex.Message;}
    }
    void SaveDispatch(object sender,RoutedEventArgs e){
        try{
            using var s=new Store(RuntimePaths.Database);
            var chosen=Selection();
            s.SetDispatch(chosen);
            if(StudioHost.Content is CreatorWorkspace pane)pane.ApplySavedPriority(chosen.Priority);
            LoadDispatch();Refresh();
            DispatchRows.ItemsSource=null;RepairSummary.Text="";
            DispatchSummary.Text="已保存，仍为停止。"+chosen.Effects;
        }catch(Exception ex){DispatchSummary.Text=ex.Message;}
    }
    async void RunDispatch(object sender,RoutedEventArgs e){
        try{
            using(var s=new Store(RuntimePaths.Database)){
                if(s.Dispatch()!=Selection()){
                    DispatchSummary.Text="当前选择尚未保存，请先停止并保存模式。";return;
                }
            }
            await StartDesktop("run-queue");
            ViewDispatch(sender,e);
        }catch(Exception ex){DispatchSummary.Text=ex.Message;}
    }
}
