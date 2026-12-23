using System.ComponentModel;
using System.Windows;
using Xuji.Core;
using Forms=System.Windows.Forms;
[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.UiTests")]
namespace Xuji.Desktop;

internal sealed class DesktopInstance:IDisposable {
    readonly EventWaitHandle activate;
    readonly EventWaitHandle? build;
    readonly RegisteredWaitHandle? registration;
    public bool IsPrimary {get;}
    public bool DifferentBuild {get;}
    internal static string VersionLabel=>typeof(DesktopInstance).Assembly.GetName().Version?.ToString(3)??"本地构建";
    public DesktopInstance(string database,Action restore){
        var instance="Local\\"+RuntimePaths.Pipe(database)+"-desktop";
        var fingerprint=instance+"-"+typeof(DesktopInstance).Module.ModuleVersionId.ToString("N");
        activate=new EventWaitHandle(false,EventResetMode.AutoReset,instance,out var created);
        IsPrimary=created;
        if(created){
            build=new EventWaitHandle(false,EventResetMode.ManualReset,fingerprint);
            registration=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>restore(),null,Timeout.Infinite,false);
        }else if(EventWaitHandle.TryOpenExisting(fingerprint,out var same)){
            using(same)activate.Set();
        }else DifferentBuild=true;
    }
    public void Dispose(){registration?.Unregister(null);build?.Dispose();activate.Dispose();}
}
public partial class MainWindow {
    // Separate from the refresh timer: reducing the UI to its tray icon
    // must not stop supervision. A persisted stop disables this timer too.
    readonly System.Windows.Threading.DispatcherTimer recoveryTimer=new(){Interval=TimeSpan.FromSeconds(2)};
    CancellationTokenSource? recoveryCheck;
    string lastRecovery="";
    void InitializeWorkerRecovery(bool resume){
        recoveryTimer.Tick+=(_,_)=>CheckWorkerRecovery();
        if(resume)Loaded+=(_,_)=>ResumeWorkerChecks();
    }
    void SuspendWorkerChecks(){
        recoveryTimer.Stop();recoveryCheck?.Cancel();
        lastRecovery="";Status.ToolTip=null;
    }
    void ResumeWorkerChecks(){
        if(stopping||exiting)return;
        try{
            using var store=new Store(RuntimePaths.Database);
            if(store.Control().Intent=="simulation")recoveryTimer.Start();
        }catch(Exception ex){Status.Text="后台状态无法核对，未启用恢复："+ex.Message;}
    }
    async void CheckWorkerRecovery(){
        if(starting||stopping||exiting||recoveryCheck!=null)return;
        using var gate=MediaWorkScope.Link();
        recoveryCheck=gate;
        try{
            var result=await Task.Run(()=>{
                var file=RuntimePaths.Database;
                if(gate.IsCancellationRequested||!System.IO.File.Exists(file)||System.IO.File.Exists(file+".write-hold"))
                    return new RecoveryDecision("storage","存储状态待核，已暂停恢复");
                using var store=new Store(file);
                if(store.Control().Intent!="simulation")return new RecoveryDecision("stopped","已停止");
                var target=System.IO.Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");
                // Passive OS link state only. No probes, gateway or interface changes.
                return store.SuperviseWorker(target,System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(),gate.Token);
            },gate.Token);
            if(gate.IsCancellationRequested||exiting||stopping)return;
            if(result.State=="stopped"){SuspendWorkerChecks();return;}
            if(result.State is "storage" or "limit" or "build")recoveryTimer.Stop();
            var message=result.Message+(result.DelaySeconds>0?$" · {result.DelaySeconds} 秒后复核":"");
            Status.ToolTip=message;
            if(result.State!=lastRecovery&&(result.State is not ("grace" or "unknown" or "waiting" or "running")||
                result.State=="running"&&lastRecovery is "launch" or "waiting" or "stale" or "busy" or "offline"))Status.Text=message;
            lastRecovery=result.State;
        }catch(OperationCanceledException)when(gate.IsCancellationRequested){}
        catch(Exception ex){
            if(!gate.IsCancellationRequested&&!exiting){
                if(ex is System.IO.IOException)recoveryTimer.Stop();
                Status.Text="后台恢复检查失败，未强制重启："+ex.Message;
            }
        }finally{recoveryCheck=null;}
    }
    Forms.NotifyIcon? tray;
    bool exiting,stopping,starting;
    internal bool TrayActive=>tray?.Visible==true;
    internal void RestoreDesktop(){
        if(exiting)return;
        if(!IsVisible)Show();
        if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;
        if(tray!=null)tray.Visible=false;
        Refresh();timer.Start();
        if(ShowActivated)Activate();
    }
    internal void AllowSessionExit()=>exiting=true;
    protected override void OnClosing(CancelEventArgs e){
        base.OnClosing(e);
        if(exiting||e.Cancel)return;
        e.Cancel=true;
        try{
            if(tray==null){
                var menu=new Forms.ContextMenuStrip();
                menu.Items.Add("打开序集",null,(_,_)=>RestoreDesktop());
                menu.Items.Add("核对后台接续",null,(_,_)=>{RestoreDesktop();NavigatePage("后台接续");});
                menu.Items.Add("全部停止",null,async (_,_)=>{RestoreDesktop();await StopDesktop(false);});
                menu.Items.Add("退出并停止后台",null,async (_,_)=>await StopDesktop(true));
                tray=new Forms.NotifyIcon{Text="序集 "+DesktopInstance.VersionLabel+"（双击恢复）",Icon=System.Drawing.SystemIcons.Application,ContextMenuStrip=menu};
                tray.DoubleClick+=(_,_)=>RestoreDesktop();
            }
            tray.Visible=true;
            timer.Stop();Hide();
            // Drop unreachable view models after a large browsing session.
            // No forced blocking collection or operating-system working set trim.
            if(GC.GetTotalMemory(false)>28L*1024*1024)
                GC.Collect(GC.MaxGeneration,GCCollectionMode.Optimized,blocking:false,compacting:false);
        }catch(Exception ex){Status.Text="无法收起到托盘："+ex.Message;RestoreDesktop();}
    }
    protected override void OnClosed(EventArgs e){
        exiting=true;SuspendWorkerChecks();
        if(tray!=null){
            tray.Visible=false;
            tray.ContextMenuStrip?.Dispose();tray.Dispose();tray=null;
        }
        base.OnClosed(e);
    }
    async Task StopDesktop(bool quit){
        if(stopping||exiting)return;
        stopping=true;SuspendWorkerChecks();
        try{
            timer.Stop();
            using(var db=new Store(RuntimePaths.Database))db.Stop();
            CloseCreator();
            if(!quit&&ActiveKey=="B站投稿与扫码登录")NavigatePage("工作台");
            foreach(var child in OwnedWindows.Cast<Window>().Where(w=>w is CreatorLiveWindow or MultiSourceWindow).ToArray())
                child.Close();
            long stopped;
            using(var s=new Store(RuntimePaths.Database)){stopped=s.Control().Generation;}
            scanCancel?.Cancel();renderCancel?.Cancel();discoveryStop?.Cancel();
            Status.Text="已持久化停止，等待后台退出…";
            try{
                bool Running(){
                    if(!Mutex.TryOpenExisting("Local\\"+RuntimePaths.Pipe(RuntimePaths.Database),out var mutex))return false;
                    mutex.Dispose();return true;
                }
                var reply=Running()?await RuntimePaths.Send(RuntimePaths.Database,"shutdown:"+stopped):"";
                for(int i=0;i<60&&Running()&&reply=="后台正在退出";i++)await Task.Delay(50);
                Status.Text=!Running()?"已持久化停止，后台已退出。":reply=="后台正在退出"?"停止已保存；后台仍在退出，请稍后核对。":reply;
            }
            catch(Exception e) when(e is OperationCanceledException or System.IO.IOException or TimeoutException){
                Status.Text="已持久化停止；未收到后台确认。";
            }
            if(quit){exiting=true;Close();}
            else {Refresh();if(ActiveKey=="后台接续")await ResumeBoard.Load(false);}
        }catch(Exception e){RestoreDesktop();Status.Text="停止失败，请核查："+e.Message;}
        finally{
            stopping=false;
            // A visible, stopped desk still follows manual login, receipts and
            // directory changes. This timer never restarts the queue or worker.
            if(!exiting&&IsVisible)timer.Start();
        }
    }
    async Task StartDesktop(string command){
        if(starting||stopping||exiting)return;
        starting=true;
        try{
            long expected;
            using(var s=new Store(RuntimePaths.Database)){
                if(command=="drill"&&s.Dispatch().Mode!=WorkMode.Auto){Status.Text="离线演练须在正常自动模式启动。请到「本地队列设置」核对模式。";return;}
                expected=s.Control().Generation;
            }
            bool Current(){
                if(stopping||exiting)return false;
                using var s=new Store(RuntimePaths.Database);
                return s.Control().Generation==expected;
            }
            await EnsureWorker(Current);
            if(!Current())return;
            Status.Text=await RuntimePaths.Send(RuntimePaths.Database,command+":"+expected);
            if(stopping||exiting)return;
            using(var state=new Store(RuntimePaths.Database))if(state.Control().Intent!="simulation")return;
            ResumeWorkerChecks();timer.Start();
            Refresh();
        }catch(Exception e){if(!exiting&&!stopping)Status.Text=e.Message;}
        finally{starting=false;}
    }
}
