using Xuji.Core;
using System.Data;
using System.Windows;

namespace Xuji.Desktop;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    DesktopInstance? session;
    internal bool LocalStart {get;private set;}
    internal bool OpenCreator {get;private set;}
    protected override void OnExit(ExitEventArgs e){session?.Dispose();base.OnExit(e);}
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e){
        (MainWindow as Xuji.Desktop.MainWindow)?.AllowSessionExit();base.OnSessionEnding(e);
    }
    protected override void OnStartup(StartupEventArgs e){
        if(e.Args is ["--mcp"]){
            // The stdio host proxies allow-listed actions through the current-user
            // desktop pipe. Native account gates and confirmations remain in the
            // desktop; this host does not start a second desktop or Worker.
            Shutdown(Task.Run(CreatorMcpServer.Run).GetAwaiter().GetResult());
            return;
        }
        if(e.Args.FirstOrDefault()=="--creator-command"){
            // Client mode never starts a second desktop or opens the business DB.
            Shutdown(CreatorCommandServer.ClientMain(e.Args));
            return;
        }
        LocalStart=e.Args is ["--local"];
        if(LocalStart||e.Args is [] or ["--sources"] or ["--watch"] or ["--creator"] or ["--queue"] or ["--anich"]){
            try{RuntimePaths.InitializeStudio();}
            catch(Exception ex){MessageBox.Show("未启动队列。"+ex.Message,"序集");Shutdown(1);return;}
        }
        if(e.Args is ["--queue"] or ["--sources"] or ["--watch"]){
            base.OnStartup(e);
            MainWindow=e.Args[0]!="--queue"?new MultiSourceWindow(e.Args[0]=="--watch",e.Args[0]=="--sources"):new Window{
                Title="序集 · 自动排片",Width=615,Height=610,MinWidth=410,MinHeight=330,
                Content=new System.Windows.Controls.ScrollViewer{
                    VerticalScrollBarVisibility=System.Windows.Controls.ScrollBarVisibility.Auto,
                    Content=new AutoQueuePanel{Margin=new Thickness(16)}
                }
            };
            MainWindow.Show();return;
        }
        if(e.Args is ["--anich"]){
            // Direct account window for an isolated online feature; no worker or queue is started.
            base.OnStartup(e);
            MainWindow=new AniChWindow();
            MainWindow.Show();
            return;
        }
        if(e.Args is ["--cut"] or ["--cut",_] or ["--titles"] or ["--inventory"] or ["--inventory",_]){
            base.OnStartup(e);
            string option=e.Args.Length==2?e.Args[1]:"";
            MainWindow=e.Args[0] switch{
                "--titles"=>new CreatorTitleWindow(),
                "--inventory"=>new CreatorInventoryWindow(option),
                _=>new CreatorCutWindow("",option)
            };
            MainWindow.Show();
            return;
        }
        // The publication workspace shares the same desktop, worker and Stop command.
        OpenCreator=e.Args is ["--creator"];
        while(true){
            session=new DesktopInstance(RuntimePaths.Database,()=>{
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>(MainWindow as Xuji.Desktop.MainWindow)?.RestoreDesktop()));
            });
            if(session.IsPrimary)break;
            bool other=session.DifferentBuild;
            session.Dispose();session=null;
            if(!other){Shutdown();return;}
            var answer=MessageBox.Show("另一版本的序集仍在使用资料库，新版尚未启动。\n\n请在旧窗口左下角或托盘菜单点「退出并停止后台」。点 × 只会收起到托盘。\n\n旧版退出后点「确定」重试，或点「取消」保留旧版。",
                "序集 "+DesktopInstance.VersionLabel+" · 等待旧版退出",MessageBoxButton.OKCancel,MessageBoxImage.Information);
            if(answer!=MessageBoxResult.OK){Shutdown();return;}
        }
        {
            try{
                using var db=new Store(RuntimePaths.Database);
                if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
            }catch(Exception ex){
                MessageBox.Show($"序集 {DesktopInstance.VersionLabel} 未启动队列。\n资料库位置：{RuntimePaths.Database}\n{ex.Message}\n请保留原库、WAL 和 .write-hold 标记，核对打开的版本和资料目录。","序集",MessageBoxButton.OK,MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
        }
        EventManager.RegisterClassHandler(typeof(FlowStartWindow),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            if(sender is FlowStartWindow prompt&&prompt.Content is System.Windows.Controls.Panel body&&
               WindowMaterials.Apply(prompt,true) is {} tint)body.Background=tint;
        }));
        // Do not rely on Application.StartupUri here.  In a published single
        // folder build WPF can fail to resolve the relative XAML resource and
        // throw from Application.set_StartupUri before the window is created.
        // Constructing the window directly uses the compiled type and keeps
        // startup independent of the publish resource probing path.
        base.OnStartup(e);
        MainWindow=new MainWindow();
        MainWindow.Show();
    }
}

