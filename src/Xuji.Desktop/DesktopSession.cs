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
        lastRecovery="";VersionText.ToolTip=null;
        (StudioHost?.Content as CreatorWorkspace)?.ObserveWorkerRender(null);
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
            bool observe=PreparingFlow&&StudioHost.Content is CreatorWorkspace;
            WorkerRenderActivity? render=null;
            var result=await Task.Run(()=>{
                var file=RuntimePaths.Database;
                if(gate.IsCancellationRequested||!System.IO.File.Exists(file)||System.IO.File.Exists(file+".write-hold"))
                    return new RecoveryDecision("storage","存储状态待核，已暂停恢复");
                using var store=new Store(file);
                var control=store.Control();
                if(control.Intent!="simulation")return new RecoveryDecision("stopped","已停止");
                var target=System.IO.Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");
                // Passive OS link state only. No probes, gateway or interface changes.
                var status=store.SuperviseWorker(target,System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(),gate.Token);
                if(observe&&status.State=="running"&&!gate.IsCancellationRequested){
                    try{
                        var snapshot=store.ReadWorkerRenderActivity(control.Generation);
                        if(store.Control()==control)render=snapshot;
                    }catch(Microsoft.Data.Sqlite.SqliteException){ /* a busy observation never stops supervision */ }
                }
                return status;
            },gate.Token);
            if(gate.IsCancellationRequested||exiting||stopping)return;
            if(result.State=="stopped"){SuspendWorkerChecks();return;}
            if(StudioHost.Content is CreatorWorkspace pane&&(!PreparingFlow||render!=null||result.State!="running"))
                pane.ObserveWorkerRender(PreparingFlow?render:null);
            if(result.State is "storage" or "limit" or "build")recoveryTimer.Stop();
            var message=result.Message+(result.DelaySeconds>0?$" · {result.DelaySeconds} 秒后复核":"");
            // Keep the status text's own full-text binding intact. A periodic
            // recovery check can finish while another operation has the footer.
            VersionText.ToolTip=message;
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
        if(exiting){base.OnClosing(e);return;}
        // Closing the desktop is a real shutdown. A hidden tray shell used to
        // leave the previous Worker attached to the shared database.
        e.Cancel=true;
        _=StopDesktop(true);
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
            timer.Stop();ReleaseDisplay();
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
                var database=RuntimePaths.Database;
                string reply="";
                if(HasWorker(database)){
                    var result=await WorkerRequest(database,"shutdown:"+stopped);
                    reply=result.Reply;
                    if(reply=="后台正在退出"){
                        for(int i=0;i<60&&HasWorker(database);i++)await Task.Delay(50);
                        if(HasWorker(database))ForceStopRecordedWorker(database,stopped,result.Owner);
                    }
                }
                Status.Text=!HasWorker(database)?"已持久化停止，后台已退出。":reply=="后台正在退出"?"停止已保存；后台仍在退出，请稍后核对。":reply;
            }
            catch(Exception e) when(e is OperationCanceledException or System.IO.IOException or TimeoutException){
                Status.Text="已持久化停止；未收到后台确认。";
            }
            if(quit){
                // Stop is already durable. Without a Worker the code above
                // can run entirely inside OnClosing, where WPF rejects a
                // second Close. Finish on the dispatcher after cancellation.
                await Dispatcher.InvokeAsync(()=>{
                    if(exiting)return;
                    exiting=true;
                    Close();
                });
            }
            else {Refresh();if(ActiveKey=="后台接续")await ResumeBoard.Load(false);}
        }catch(Exception e){RestoreDesktop();Status.Text="停止失败，请核查："+e.Message;}
        finally{
            stopping=false;
            // A visible, stopped desk still follows manual login, receipts and
            // directory changes. This timer never restarts the queue or worker.
            if(!exiting&&IsVisible)timer.Start();
        }
    }
    // A stop advances the database generation by one. An earlier beat, a
    // recycled PID, or a different pipe owner cannot authorize termination.
    internal static bool StoppedWorkerMatches(WorkerBeat? beat,long stopped,WorkerIdentity server,WorkerIdentity? live)=>
        beat!=null&&stopped>0&&beat.Generation==stopped-1&&SameWorker(beat.Owner,server)&&SameWorker(server,live);
    static void ForceStopRecordedWorker(string database,long stopped,WorkerIdentity server){
        try{
            if(database!=RuntimePaths.Database||RuntimePaths.TestDirectory!=null)return;
            using var store=new Store(database);
            if(store.Control()!=("stopped",stopped)||store.ReadWorkerBeat() is not {} beat||
                !StoppedWorkerMatches(beat,stopped,server,WorkerIdentity.Find(server.Pid))||
                beat.Fingerprint!=WorkerHealth.FingerprintOf(server.Executable))return;
            using var process=System.Diagnostics.Process.GetProcessById(server.Pid);
            // Keep the OS process handle open from the last identity check
            // through Kill; do not resolve the numeric PID a second time.
            _=process.SafeHandle;
            if(process.HasExited||!StoppedWorkerMatches(beat,stopped,server,new(process.Id,
                process.StartTime.ToUniversalTime().Ticks,process.MainModule?.FileName??""))||
                store.Control()!=("stopped",stopped)||store.ReadWorkerBeat()!=beat)return;
            process.Kill();process.WaitForExit(5000);
        }catch(Exception){}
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
            var owner=await EnsureWorker(Current);
            if(owner==null||!Current())return;
            Status.Text=(await WorkerRequest(RuntimePaths.Database,command+":"+expected,owner)).Reply;
            if(stopping||exiting)return;
            using(var state=new Store(RuntimePaths.Database))if(state.Control().Intent!="simulation")return;
            ResumeWorkerChecks();timer.Start();
            Refresh();
        }catch(Exception e){if(!exiting&&!stopping)Status.Text=e.Message;}
        finally{starting=false;}
    }
}
