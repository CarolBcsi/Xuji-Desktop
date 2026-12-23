using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class ResumePanel:UserControl {
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,FontSize=15,FontWeight=FontWeights.SemiBold};
    readonly TextBlock since=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    readonly Button reload=new(){Content="刷新接续",Padding=new Thickness(10,5,10,5)};
    readonly Button save=new(){Content="记录接续点",IsEnabled=false,Margin=new Thickness(6,0,6,0),Padding=new Thickness(10,5,10,5)};
    readonly CheckBox changed=new(){Content="只看变化",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
    readonly TextBox query=new(){Width=145,ToolTip="按任务编号、番名或模拟稿号查找",Padding=new Thickness(5)};
    readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    internal ResumeView? View {get;private set;}
    internal string WorkerPath {get;set;}=Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");
    internal bool Busy{get;private set;}
    public ResumePanel(){
        var root=new DockPanel{Margin=new Thickness(14)};
        var info=new StackPanel();
        info.Children.Add(status);info.Children.Add(since);
        var actions=new WrapPanel();
        foreach(var item in new FrameworkElement[]{reload,save,new TextBlock{Text="查找 ",VerticalAlignment=VerticalAlignment.Center},query,changed})actions.Children.Add(item);
        info.Children.Add(actions);info.Children.Add(summary);
        DockPanel.SetDock(info,Dock.Top);root.Children.Add(info);
        var hint=new TextBlock{Text="这里只核对本机收件、渲染和模拟投稿。关闭窗口会收起到托盘。退出后如需继续真实投稿，请在 B 站工作台重新确认全流程。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(hint,Dock.Bottom);root.Children.Add(hint);
        void Add(string title,string name,int width){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,4,5,4)));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(name)));
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(name),
                Width=new DataGridLength(width,DataGridLengthUnitType.Star),MinWidth=name=="Id"?98:Math.Min(width,64),ElementStyle=style});
        }
        Add("对照","Change",75);Add("环节","Kind",86);Add("任务 / 尝试","Id",123);
        Add("番集","Label",124);Add("接续点","Before",100);Add("当前","Now",175);
        root.Children.Add(grid);Content=root;
        PanelActivation.WhenShown(this,async ()=>await Load(false));
        reload.Click+=async (_,_)=>await Load(false);
        save.Click+=async (_,_)=>{
            if(View is not {CanRecord:true}||Busy)return;
            if(View.Revision!=0&&MessageBox.Show(Window.GetWindow(this),"以后台当前进度替换上一个接续点？不会修改任何任务。","更新接续点",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            await Load(true);
        };
        query.TextChanged+=(_,_)=>Filter();changed.Checked+=(_,_)=>Filter();changed.Unchecked+=(_,_)=>Filter();
    }
    public async Task Load(bool record){
        if(Busy)return;
        Busy=true;reload.IsEnabled=save.IsEnabled=false;
        var old=View;View=null;grid.ItemsSource=null;
        status.Text="正在核对本机后台与任务…";since.Text=summary.Text="";
        try{
            var file=RuntimePaths.Database;var worker=WorkerPath;
            using var work=MediaWorkScope.Link();
            var token=work.Token;
            var view=await Task.Run(()=>{
                using var store=new Store(file);
                token.ThrowIfCancellationRequested();
                if(record)store.RecordDesktopResume(worker,old??throw new InvalidOperationException("请先刷新。"));
                return store.DesktopResume(worker);
            },token);
            token.ThrowIfCancellationRequested();
            View=view;
            status.Text=$"代次 {view.Generation} · {view.Status}";
            since.Text=view.Revision==0?"先在队列运行且后台在线时记录进度，重开后可核对变化。":
                $"接续点 #{view.Revision} · {view.Since}  /  {(view.SameWorker?"同一后台进程":"未确认同一进程")} · 后续事件 {view.Events}";
            Filter();
        }catch(OperationCanceledException){status.Text="已停止，请刷新核对。";}
        catch(Exception ex){status.Text="接续未确认："+ex.Message;}
        finally{Busy=false;reload.IsEnabled=true;save.IsEnabled=View?.CanRecord==true;}
    }
    void Filter(){
        if(View is not {} view)return;
        var text=query.Text.Trim();
        var selected=view.Rows.Where(x=>(changed.IsChecked!=true||x.Change is "新增" or "已变化" or "需复核")&&
            (text==""||$"{x.Kind} {x.Label} {x.Id} {x.Now} {x.Before}".Contains(text,StringComparison.OrdinalIgnoreCase))).ToArray();
        grid.ItemsSource=selected;
        summary.Text=$"显示 {selected.Length}/{view.Rows.Length} 条环节记录 · 需复核 {view.Warnings} · 记录时以最新进度为准";
    }
}
