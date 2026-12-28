using Xuji.Core;
using System.Data;
using System.Windows;

namespace Xuji.Desktop;

using System.Diagnostics;
using System.IO;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    DesktopInstance? session;
    internal bool OwnsDesktop=>session?.IsPrimary==true;
    internal bool LocalStart {get;private set;}
    internal bool OpenCreator {get;private set;}
    // Only installed sibling builds for the current user session participate.
    // Never kill a process based on its name, or stop a newer build on downgrade.
    static void StopOlderBuilds(){
        if(!Version.TryParse(Store.InstalledVersion,out var here))return;
        var folder=new DirectoryInfo(AppContext.BaseDirectory);
        if(folder.Parent is not {} packages||!folder.Name.Equals("Creator-"+Store.InstalledVersion,StringComparison.OrdinalIgnoreCase))return;
        using var current=Process.GetCurrentProcess();
        var older=new List<Process>();
        try{
            foreach(var name in new[]{"Xuji.Desktop","Xuji.Worker"}){
                foreach(var process in Process.GetProcessesByName(name)){
                    bool keep=false;
                    try{
                        if(process.Id==Environment.ProcessId||process.SessionId!=current.SessionId||process.HasExited)continue;
                        if(process.MainModule?.FileName is not {} file)continue;
                        var root=new FileInfo(file).Directory;
                        if(name=="Xuji.Worker"){
                            if(root==null||!string.Equals(root.Name,"worker",StringComparison.OrdinalIgnoreCase))continue;
                            root=root.Parent;
                        }
                        if(root?.Parent==null||!string.Equals(root.Parent.FullName,packages.FullName,StringComparison.OrdinalIgnoreCase)||
                           string.Equals(root.FullName,folder.FullName,StringComparison.OrdinalIgnoreCase)||
                           !root.Name.StartsWith("Creator-",StringComparison.OrdinalIgnoreCase)||
                           !Version.TryParse(root.Name[8..],out var other))continue;
                        if(other>=here)throw new InvalidDataException("同版或更新的工作台正在运行，请使用当前版本。");
                        older.Add(process);keep=true;
                    }catch(InvalidOperationException)when(process.HasExited){}
                    finally{if(!keep)process.Dispose();}
                }
            }
            if(older.Count==0)return;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            System.Text.Json.JsonElement Request(string operation,object parameters){
                var command=CreatorControlProtocol.Encode(operation,System.Text.Json.JsonSerializer.SerializeToElement(parameters));
                string line=CreatorCommandClient.SendRaw(command,timeout.Token).GetAwaiter().GetResult();
                using var reply=System.Text.Json.JsonDocument.Parse(line);
                if(!reply.RootElement.GetProperty("ok").GetBoolean())throw new InvalidDataException("旧版没有确认退出。");
                return reply.RootElement.GetProperty("snapshot").Clone();
            }
            var info=Request("get_desktop_info",new{});
            var identity=info.GetProperty("identity");
            if(!older.Any(p=>p.Id==identity.GetProperty("processId").GetInt32()&&p.ProcessName=="Xuji.Desktop"&&!p.HasExited))
                throw new InvalidDataException("旧版进程与工作台实例不一致。");
            if(info.GetProperty("work").GetProperty("creator").GetProperty("busy").GetBoolean())
                throw new InvalidDataException("旧工作台正在处理任务，保留在途回执。");
            Request("shutdown_desktop",new{expected_instance_id=identity.GetProperty("instanceId").GetString(),
                expected_revision=info.GetProperty("revision").GetString()});
            var limit=Stopwatch.StartNew();
            foreach(var process in older)
                if(!process.WaitForExit((int)Math.Max(0,15000-limit.ElapsedMilliseconds)))
                    throw new InvalidDataException("旧版工作台、后台或 MCP 尚未退出。");
        }finally{foreach(var process in older)process.Dispose();}
    }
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
        if(!LocalStart && (e.Args is [] or ["--creator"] or ["--queue"])){
            try{StopOlderBuilds();}
            catch(Exception ex){
                MessageBox.Show("尚未切换版本，为防止两个版本同时运行，本次没有启动。\\n"+ex.Message,"序集");
                Shutdown(1);return;
            }
        }
        if(e.Args is ["--queue"] or ["--sources"] or ["--watch"]){
            base.OnStartup(e);
            MainWindow=e.Args[0]!="--queue"?new MultiSourceWindow(e.Args[0]=="--watch",e.Args[0]=="--sources"):
                AutoQueuePanel.StandaloneWindow();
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
            var answer=MessageBox.Show("另一版本的序集仍在使用资料库，新版尚未启动。\n\n请在旧窗口左下角或托盘菜单点「退出并停止后台」。如旧版已最小化，请从任务栏或托盘恢复后退出。\n\n旧版退出后点「确定」重试，或点「取消」保留旧版。",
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

