using System.IO;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed record DesktopShutdownObservation(bool Completed,string State,int ProcessId,
    DateTimeOffset StartedAt,string InstanceId,DateTimeOffset ObservedAt);

public partial class MainWindow {
    sealed record LifecycleAfterReply(Func<Task> Invoke);
    static readonly ConditionalWeakTable<CreatorReply,LifecycleAfterReply> lifecycleAfterReplies=new();
    sealed record LifecycleControl(string Intent,long Generation);
    sealed record LifecycleCancellation(bool Present,bool CancellationRequested);
    sealed record LifecycleCreator(bool WorkspaceOpen,bool LoggedIn,bool Armed,bool Busy,bool Ready,bool StartRequested,bool? Active);
    sealed record LifecycleSource(bool WorkspaceOpen,bool DownloadsRunning,bool? Active);
    sealed record LifecycleWorker(bool? Running);
    sealed record LifecycleWork(LifecycleWorker Worker,LifecycleCreator Creator,LifecycleSource Source,
        LifecycleCancellation Scan,LifecycleCancellation Render,LifecycleCancellation Discovery,
        LifecycleCancellation Recovery);
    sealed record LifecycleShell(bool Starting,bool Stopping,bool Exiting,bool Visible,bool TrayActive,
        bool RecoveryEnabled,int OwnedWorkspaces);
    sealed record LifecyclePending(string OperationId,DateTimeOffset ExpiresAt);
    sealed record LifecycleSnapshot(string Source,bool Current,DateTimeOffset ObservedAt,
        CreatorProcessIdentity Identity,string Revision,LifecycleControl Control,LifecycleShell Shell,
        LifecycleWork Work,LifecyclePending? PendingShutdown);

    CreatorWorkspace? lifecycleCreator;
    SourceWorkspace? lifecycleSource;
    long lifecycleContext;
    LifecyclePending? lifecyclePending;

    // Called by the shell router before it requires a creator workspace. Info
    // reads never construct a workspace, resume login, migrate SQLite or launch work.
    internal async Task<CreatorReply?> HandleMcpLifecycleControlAsync(CreatorControlRequest request){
        if(request.Operation is not ("get_desktop_info" or "stop_all_work" or "shutdown_desktop"))return null;
        if(!Dispatcher.CheckAccess())return new(false,"invalid_context","生命周期操作须由主窗口调度。" );
        try{
            if(request.Operation=="get_desktop_info"){
                LifecycleArguments(request.Arguments);
                return new(true,"ok","已读取当前已加载桌面的本机状态。",Snapshot:ReadDesktopLifecycle());
            }
            LifecycleArguments(request.Arguments,"expected_instance_id","expected_revision");
            string instance=LifecycleString(request.Arguments,"expected_instance_id",32);
            string revision=LifecycleString(request.Arguments,"expected_revision",64);
            if(!instance.All(c=>char.IsAsciiDigit(c)||c is >= 'a' and <= 'f')||
                !revision.All(c=>char.IsAsciiDigit(c)||c is >= 'A' and <= 'F'))
                throw new ArgumentException("实例和版本必须来自最近一次 get_desktop_info。");
            var before=ReadDesktopLifecycle();
            if(instance!=before.Identity.InstanceId||!string.Equals(revision,before.Revision,StringComparison.Ordinal))
                return new(false,"stale","桌面实例、账号上下文或运行状态已变化，请重新读取。",Snapshot:LifecycleResult(before,false,false,false));
            if(starting||stopping||exiting||lifecyclePending is not null)
                return new(false,"blocked","主窗口正在切换状态，请等待并重新读取。",Snapshot:LifecycleResult(before,false,false,false));

            if(request.Operation=="stop_all_work"){
                // Native StopDesktop owns the durable stop, generation fence,
                // workspace cancellation and generation-qualified worker shutdown.
                await StopDesktop(false);
                var final=ReadDesktopLifecycle();
                bool persisted=final.Control.Intent=="stopped"&&final.Control.Generation>before.Control.Generation;
                bool boundary=persisted&&!final.Shell.Starting&&!final.Shell.Stopping&&!final.Shell.Exiting&&
                    !final.Shell.RecoveryEnabled&&final.Work.Worker.Running==false&&
                    !final.Work.Creator.WorkspaceOpen&&!final.Work.Source.DownloadsRunning&&final.Shell.OwnedWorkspaces==0&&
                    LifecycleCancelled(final.Work.Scan)&&LifecycleCancelled(final.Work.Render)&&
                    LifecycleCancelled(final.Work.Discovery)&&LifecycleCancelled(final.Work.Recovery);
                // Source/creator operations expose cancellation but no aggregate
                // drain task. Never claim that their last I/O or receipt finished.
                bool drained=boundary&&!before.Work.Creator.WorkspaceOpen&&!before.Work.Source.WorkspaceOpen&&
                    before.Shell.OwnedWorkspaces==0&&!final.Work.Scan.Present&&!final.Work.Render.Present&&
                    !final.Work.Discovery.Present&&!final.Work.Recovery.Present;
                return new(persisted,drained?"completed":"needs_recheck",
                    drained?"原生停止已持久化；本次观察的本机任务和后台均已停止。":
                    persisted?"原生停止已持久化；仍需核对后台退出或在途任务与回执，未确认全部结束。":
                    "原生停止结果未通过持久化回读，请先核对状态。",
                    Snapshot:LifecycleResult(final,true,drained,boundary));
            }

            var pending=new LifecyclePending(Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow.AddSeconds(15));
            lifecyclePending=pending;
            var accepted=ReadDesktopLifecycle();
            bool consumed=false;
            var reply=new CreatorReply(true,"accepted","已接受退出请求；回复刷出后将再次校验状态并调用原生停止退出。尚未确认进程退出。",
                Snapshot:new{
                    accepted=true,completed=false,stopBoundaryComplete=false,desktop=accepted,
                    operationId=pending.OperationId,
                    processObservation=new{processId=accepted.Identity.ProcessId,startedAt=accepted.Identity.StartedAt,
                        instanceId=accepted.Identity.InstanceId,timeoutMilliseconds=8000,pollMilliseconds=100,
                        state="awaiting_post_reply_exit"}
                });
            // The command server must await the exact reply's hook on the owner
            // Dispatcher only after BOTH WriteAsync and FlushAsync succeed.
            lifecycleAfterReplies.Add(reply,new(async ()=>{
                    if(consumed)return;
                    consumed=true;
                    try{
                        if(lifecyclePending!=pending||DateTimeOffset.UtcNow>pending.ExpiresAt)return;
                        var current=ReadDesktopLifecycle();
                        if(current.Identity.InstanceId!=instance||current.Revision!=accepted.Revision||
                            starting||stopping||exiting)return;
                        lifecyclePending=null;
                        await StopDesktop(true);
                    }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException){
                        Status.Text="退出请求的状态已无法核准，未继续退出；请重新读取桌面状态。";
                    }finally{if(lifecyclePending==pending)lifecyclePending=null;}
                }));
            return reply;
        }catch(ArgumentException ex){return new(false,"invalid",ex.Message);}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException){
            return new(false,"needs_recheck","本机生命周期状态无法确认，请重新读取；未自动重试。" );
        }
    }

    static object LifecycleResult(LifecycleSnapshot desktop,bool accepted,bool completed,bool boundary)=>new{
        accepted,completed,stopBoundaryComplete=boundary,desktop,
        observationScope="native_local_stop_boundary",
        inFlightWorkCompleted=completed,
        remoteReceiptFinality="not_observed"
    };
    static bool LifecycleCancelled(LifecycleCancellation value)=>!value.Present||value.CancellationRequested;
    static LifecycleCancellation LifecycleToken(CancellationTokenSource? value)=>new(value is not null,value?.IsCancellationRequested==true);

    LifecycleSnapshot ReadDesktopLifecycle(){
        if(lifecyclePending is {} expired&&DateTimeOffset.UtcNow>expired.ExpiresAt)lifecyclePending=null;
        var creator=StudioHost.Content as CreatorWorkspace;
        var source=SourceHost.Content as SourceWorkspace;
        if(!ReferenceEquals(creator,lifecycleCreator)){
            if(lifecycleCreator is not null)lifecycleCreator.IdentityChanged-=LifecycleIdentityChanged;
            lifecycleCreator=creator;
            if(creator is not null)creator.IdentityChanged+=LifecycleIdentityChanged;
            lifecycleContext++;
        }
        if(!ReferenceEquals(source,lifecycleSource)){lifecycleSource=source;lifecycleContext++;}
        var creatorStatus=creator?.HandleCommand("status");
        var runtime=creatorStatus?.Workflow;
        var preparation=source?.WorkflowStages??[];
        LifecycleControl control;
        using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=RuntimePaths.Database,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=1
        }.ToString())){
            connection.Open();
            using var command=connection.CreateCommand();
            command.CommandText="SELECT intent,generation FROM control WHERE id=1";
            using var row=command.ExecuteReader();
            if(!row.Read())throw new InvalidDataException("Missing desktop control.");
            control=new(row.GetString(0),row.GetInt64(1));
        }
        bool? worker;
        try{
            worker=Mutex.TryOpenExisting("Local\\"+RuntimePaths.Pipe(RuntimePaths.Database),out var mutex);
            mutex?.Dispose();
        }catch(UnauthorizedAccessException){worker=null;}
        var children=OwnedWindows.Cast<Window>().Where(window=>window is CreatorLiveWindow or MultiSourceWindow).ToArray();
        var shell=new LifecycleShell(starting,stopping,exiting,IsVisible,TrayActive,recoveryTimer.IsEnabled,children.Length);
        var work=new LifecycleWork(new(worker),new(creator is not null,runtime?.Gate.LoggedIn==true,
            runtime?.Gate.Armed==true,creatorStatus?.Busy==true,creatorStatus?.Ready==true,runtime?.StartRequest?.Requested==true,
            creator is null?false:runtime!.Stages.Any(stage=>stage.Active==true)?true:null),
            new(source is not null,source?.DownloadsRunning==true,
                source is null?false:preparation.Any(stage=>stage.Active==true)?true:null),
            LifecycleToken(scanCancel),LifecycleToken(renderCancel),LifecycleToken(discoveryStop),LifecycleToken(recoveryCheck));
        // Only local, bounded values enter the revision. No account IDs, paths,
        // credentials or timestamps are exposed or made into remote authority.
        var version=JsonSerializer.SerializeToUtf8Bytes(new{
            instance=CreatorProcessIdentity.Current.InstanceId,control,shell,work,lifecycleContext,
            pending=lifecyclePending?.OperationId,
            creatorStages=runtime?.Stages.Select(stage=>new{stage.Stage,stage.State,stage.Enabled,stage.Active}),
            creatorGate=runtime?.Gate.State,creatorStart=runtime?.StartRequest?.State,
            preparation=preparation.Select(stage=>new{stage.Stage,stage.State,stage.Enabled,stage.Active}),
            childContexts=children.Select(RuntimeHelpers.GetHashCode).ToArray()
        });
        string revision=Convert.ToHexString(SHA256.HashData(version));
        return new("live_desktop_and_local_control",true,DateTimeOffset.UtcNow,CreatorProcessIdentity.Current,
            revision,control,shell,work,lifecyclePending);
    }
    void LifecycleIdentityChanged(NativeIdentity? _)=>lifecycleContext++;
    static void LifecycleArguments(JsonElement arguments,params string[] expected){
        if(arguments.ValueKind!=JsonValueKind.Object)throw new ArgumentException("arguments 必须为对象。");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in arguments.EnumerateObject())
            if(!names.Add(property.Name)||!expected.Contains(property.Name,StringComparer.Ordinal))
                throw new ArgumentException("存在未知或重复参数。");
        if(names.Count!=expected.Length)throw new ArgumentException("缺少生命周期预期参数。");
    }
    static string LifecycleString(JsonElement arguments,string name,int length){
        if(!arguments.TryGetProperty(name,out var property)||property.ValueKind!=JsonValueKind.String||
            property.GetString() is not {} value||value.Length!=length)
            throw new ArgumentException(name+" 格式无效。");
        return value;
    }

    internal static async Task RunDesktopLifecycleAfterReplyAsync(CreatorReply reply){
        if(!lifecycleAfterReplies.TryGetValue(reply,out var action))return;
        lifecycleAfterReplies.Remove(reply);
        await action.Invoke();
    }

    // Called by the separate MCP process only after an accepted reply. The
    // identity must come from that reply; a pipe disconnect is not evidence.
    internal static async Task<DesktopShutdownObservation> ObserveDesktopShutdownAsync(
        CreatorProcessIdentity identity,CancellationToken token=default){
        DesktopShutdownObservation Result(bool completed,string state)=>new(completed,state,identity.ProcessId,
            identity.StartedAt,identity.InstanceId,DateTimeOffset.UtcNow);
        if(identity.ProcessId<=0||identity.StartedAt==default||identity.InstanceId is not {Length:32}||
            !identity.InstanceId.All(c=>char.IsAsciiDigit(c)||c is >= 'a' and <= 'f'))
            return Result(false,"invalid_identity");
        if(token.IsCancellationRequested)return Result(false,"cancelled");
        Process process;
        try{process=Process.GetProcessById(identity.ProcessId);}
        catch(ArgumentException){return Result(true,"exited");}
        using(process){
            try{
                if(process.StartTime.ToUniversalTime()!=identity.StartedAt.UtcDateTime)
                    return Result(false,"identity_mismatch");
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                try{await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);}
                catch(OperationCanceledException){return Result(false,token.IsCancellationRequested?"cancelled":"timeout");}
                return Result(process.HasExited,process.HasExited?"exited":"unconfirmed");
            }catch(Exception ex)when(ex is Win32Exception or InvalidOperationException or NotSupportedException){
                return Result(false,"unavailable");
            }
        }
    }
}
