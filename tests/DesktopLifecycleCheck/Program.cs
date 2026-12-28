using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

internal static class Program {
    static int checks;
    static void Check(bool value,string label){
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++checks} {label}");
    }
    static CreatorControlRequest Request(string operation,object arguments)=>
        new(operation,JsonSerializer.SerializeToElement(arguments));
    static CreatorControlRequest Raw(string operation,string arguments){
        using var document=JsonDocument.Parse(arguments);
        return new(operation,document.RootElement.Clone());
    }
    static JsonElement Snapshot(CreatorReply reply)=>JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
    static async Task<CreatorReply> Call(MainWindow window,string operation,object arguments)=>
        await window.HandleMcpLifecycleControlAsync(Request(operation,arguments))??throw new InvalidOperationException("Missing lifecycle handler.");
    static object Guard(JsonElement snapshot)=>new{
        expected_instance_id=snapshot.GetProperty("identity").GetProperty("instanceId").GetString(),
        expected_revision=snapshot.GetProperty("revision").GetString()
    };

    [STAThread] static int Main(string[] args){
        var temp=Path.GetFullPath(Path.GetTempPath());
        if(!temp.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Tests require E-drive TEMP/TMP.");
        RuntimePaths.TestDirectory=args is ["--shutdown-child",var childRoot]
            ?childRoot:Directory.CreateTempSubdirectory("xuji-lifecycle-").FullName;
        Directory.CreateDirectory(RuntimePaths.TestDirectory);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        if(args is ["--shutdown-child",_])return RunShutdownChild(app);
        app.Startup+=async (_,_)=>{
            MainWindow? window=null;
            try{
                using(var db=new Store(RuntimePaths.Database)){}
                window=new MainWindow();
                await Verify(window,args is ["--stop-only"]);
                Console.WriteLine($"TOTAL {checks} checks passed");
                window.AllowSessionExit();window.Close();app.Shutdown(0);
            }catch(Exception ex){
                Console.Error.WriteLine(ex);
                if(window is not null){window.AllowSessionExit();window.Close();}
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static int RunShutdownChild(Application app){
        CreatorCommandServer? server=null;
        app.Startup+=(_,_)=>{
            try{
                using(var db=new Store(RuntimePaths.Database)){}
                var window=new MainWindow();
                app.MainWindow=window;
                server=new CreatorCommandServer(app.Dispatcher,async command=>{
                    // This is the real shell route, without showing/loading the
                    // window (which would enable account restore and supervision).
                    return await window.HandleCreatorCommandAsync(command);
                });
                window.Closed+=(_,_)=>{server.Dispose();app.Shutdown(0);};
                Console.WriteLine("READY");
            }catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        try{return app.Run();}finally{server?.Dispose();}
    }

    static async Task Verify(MainWindow window,bool stopOnly){
        var reply=await Call(window,"get_desktop_info",new{});
        Check(reply.Ok&&reply.State=="ok","cold desktop info succeeds without a creator workspace");
        var first=Snapshot(reply);
        var identity=first.GetProperty("identity");
        Check(identity.GetProperty("processId").GetInt32()==Environment.ProcessId,"info identifies the loaded desktop process");
        Check(identity.GetProperty("instanceId").GetString()==CreatorProcessIdentity.Current.InstanceId,"info uses the current loaded instance identity");
        Check(identity.GetProperty("appVersion").GetString()==CreatorProcessIdentity.Current.AppVersion,"info uses loaded application version");
        using(var process=Process.GetCurrentProcess())
            Check(identity.GetProperty("startedAt").GetDateTimeOffset().UtcDateTime==process.StartTime.ToUniversalTime(),"info reports the exact process start time");
        Check(first.GetProperty("revision").GetString() is {Length:64},"info issues a bounded lifecycle revision");
        Check(!first.GetProperty("work").GetProperty("creator").GetProperty("workspaceOpen").GetBoolean(),"cold info leaves creator workspace unopened");
        Check(!first.GetProperty("work").GetProperty("worker").GetProperty("running").GetBoolean(),"cold info does not launch a worker");
        Check(!reply.Line().Contains(RuntimePaths.TestDirectory!,StringComparison.OrdinalIgnoreCase)&&
            !reply.Line().Contains("cookie",StringComparison.OrdinalIgnoreCase),"info omits local paths and credentials");
        long eventCount;
        (string Intent,long Generation) before;
        using(var db=new Store(RuntimePaths.Database)){eventCount=db.Events().Count;before=db.Control();}
        var second=Snapshot(await Call(window,"get_desktop_info",new{}));
        using(var db=new Store(RuntimePaths.Database))
            Check(before==db.Control()&&eventCount==db.Events().Count,"repeated info does not mutate control or events");
        Check(first.GetProperty("revision").GetString()==second.GetProperty("revision").GetString(),"observation timestamps do not invalidate lifecycle revision");
        var unsupported=await window.HandleMcpLifecycleControlAsync(Request("list_sources",new{}));
        Check(unsupported is null,"unrelated native operations remain available to their own handlers");

        foreach(var invalid in new[]{"{\"extra\":true}","[]","{\"extra\":1,\"extra\":2}"}){
            var invalidReply=await window.HandleMcpLifecycleControlAsync(Raw("get_desktop_info",invalid));
            Check(invalidReply is {Ok:false,State:"invalid"},"info rejects nonempty, nonobject or duplicate arguments");
        }
        string instance=identity.GetProperty("instanceId").GetString()!;
        string revision=first.GetProperty("revision").GetString()!;
        foreach(var invalid in new[]{
            "{}",
            JsonSerializer.Serialize(new{expected_instance_id=instance,expected_revision=revision,extra=true}),
            JsonSerializer.Serialize(new{expected_instance_id=instance,expected_revision=4}),
            "{\"expected_instance_id\":\""+instance+"\",\"expected_revision\":\""+revision+"\",\"expected_revision\":\""+revision+"\"}",
            JsonSerializer.Serialize(new{expected_instance_id="bad",expected_revision=revision}),
            JsonSerializer.Serialize(new{expected_instance_id=instance,expected_revision=revision.ToLowerInvariant()})
        }){
            var invalidReply=await window.HandleMcpLifecycleControlAsync(Raw("stop_all_work",invalid));
            Check(invalidReply is {Ok:false,State:"invalid"},"stop validates the exact typed guard before writing");
        }
        var stale=await Call(window,"stop_all_work",new{expected_instance_id=Guid.NewGuid().ToString("N"),expected_revision=revision});
        Check(!stale.Ok&&stale.State=="stale","stop rejects another desktop instance");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==before,"invalid or stale stop leaves persisted control unchanged");

        using var workScope=MediaWorkScope.Enter(RuntimePaths.Database);
        using var linked=MediaWorkScope.Link();
        var stopped=await Call(window,"stop_all_work",Guard(second));
        Check(stopped.Ok&&stopped.State=="completed","native stop succeeds with final readback when no tasks remain");
        var stopSnapshot=Snapshot(stopped);
        Check(stopSnapshot.GetProperty("accepted").GetBoolean()&&stopSnapshot.GetProperty("completed").GetBoolean(),"stop separates accepted and completed flags");
        Check(linked.IsCancellationRequested,"stop uses the native media epoch interruption");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==("stopped",before.Generation+1),"stop persists stopped intent and advances generation exactly once");
        var replay=await Call(window,"stop_all_work",Guard(second));
        Check(!replay.Ok&&replay.State=="stale","old revision cannot repeat a stop");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==("stopped",before.Generation+1),"rejected replay cannot advance generation");

        await ShutdownGuardChecks(window);
        await StorageReadFailureCheck(window);
        if(!stopOnly)await ReplyHookChecks(window);
        // An identity mismatch can restore the shell, which loads its own
        // command server. Run these checks after the isolated reply server.
        await UntrustedWorkerChecks(window);
        if(stopOnly)return;
        await ShutdownObservationChecks();
        await ShutdownProcessCheck();
    }

    static async Task UntrustedWorkerChecks(MainWindow window){
        // A mutex and a pipe in this test process are deliberately NOT the
        // bound Worker executable. FlowDesktopCheck covers the positive case.
        using(var mutex=new Mutex(false,"Local\\"+RuntimePaths.Pipe(RuntimePaths.Database)))
        using(var server=new NamedPipeServerStream(RuntimePaths.Pipe(RuntimePaths.Database),PipeDirection.InOut,1,
                  PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly))
        using(var cancel=new CancellationTokenSource()){
            var connection=server.WaitForConnectionAsync(cancel.Token);
            var info=Snapshot(await Call(window,"get_desktop_info",new{}));
            long generation=info.GetProperty("control").GetProperty("generation").GetInt64();
            Check(info.GetProperty("work").GetProperty("worker").GetProperty("running").GetBoolean(),"info observes isolated worker mutex");
            var result=await Call(window,"stop_all_work",Guard(info));
            cancel.Cancel();
            try{await connection.WaitAsync(TimeSpan.FromSeconds(2));}
            catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
            Check(connection.IsCanceled&&!server.IsConnected,"stop rejects an unbound pipe before connecting or sending shutdown");
            var snapshot=Snapshot(result);
            Check(result.Ok&&result.State=="needs_recheck"&&!snapshot.GetProperty("completed").GetBoolean()&&
                !snapshot.GetProperty("stopBoundaryComplete").GetBoolean()&&
                snapshot.GetProperty("desktop").GetProperty("work").GetProperty("worker").GetProperty("running").GetBoolean(),
                "a matching pipe name cannot establish Worker identity or prove shutdown");
            using var db=new Store(RuntimePaths.Database);
            Check(db.Control()==("stopped",generation+1),"unbound Worker rejection still persists one native stop");
        }
        using(var mutex=new Mutex(false,"Local\\"+RuntimePaths.Pipe(RuntimePaths.Database))){
            var info=Snapshot(await Call(window,"get_desktop_info",new{}));
            var timer=Stopwatch.StartNew();
            var result=await Call(window,"stop_all_work",Guard(info));
            Check(result.State=="needs_recheck"&&!Snapshot(result).GetProperty("completed").GetBoolean(),"persisted stop does not claim completion for an unresponsive worker");
            Check(timer.Elapsed<TimeSpan.FromSeconds(8),"unresponsive worker observation is bounded");
            using var db=new Store(RuntimePaths.Database);
            Check(db.Control().Intent=="stopped","unresponsive worker still leaves the native durable stop persisted");
        }
        using(var reopened=new Store(RuntimePaths.Database))
            Check(reopened.Control().Intent=="stopped","new store connection reads the durable stopped state");

        var final=Snapshot(await Call(window,"get_desktop_info",new{}));
        Check(!final.GetProperty("work").GetProperty("worker").GetProperty("running").GetBoolean(),
            "later observation sees the isolated mutex release");
    }

    static async Task StorageReadFailureCheck(MainWindow window){
        string original=RuntimePaths.TestDirectory!;
        string missing=Directory.CreateTempSubdirectory("xuji-lifecycle-missing-").FullName;
        try{
            RuntimePaths.TestDirectory=missing;
            var reply=await Call(window,"get_desktop_info",new{});
            Check(!reply.Ok&&reply.State=="needs_recheck","missing persisted control cannot be reported as current lifecycle state");
            Check(!File.Exists(RuntimePaths.Database),"lifecycle info never creates a missing database");
        }finally{RuntimePaths.TestDirectory=original;}
    }

    static async Task ShutdownGuardChecks(MainWindow window){
        bool closed=false;
        window.Closed+=(_,_)=>closed=true;
        var info=Snapshot(await Call(window,"get_desktop_info",new{}));
        (string Intent,long Generation) before;
        using(var db=new Store(RuntimePaths.Database))before=db.Control();
        var result=await Call(window,"shutdown_desktop",Guard(info));
        Check(result.Ok&&result.State=="accepted","shutdown creates an explicit post-reply request");
        var accepted=Snapshot(result);
        Check(accepted.GetProperty("accepted").GetBoolean()&&!accepted.GetProperty("completed").GetBoolean(),"shutdown acceptance does not claim process completion");
        Check(accepted.GetProperty("processObservation").GetProperty("timeoutMilliseconds").GetInt32() is >0 and <=10000,"shutdown includes a bounded final process observation contract");
        Check(!closed&&!result.Line().Contains("afterReply",StringComparison.OrdinalIgnoreCase),"pre-reply shutdown neither closes the window nor serializes its hook");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==before,"acceptance alone cannot stop work before successful reply transport");
        var pending=accepted.GetProperty("desktop");
        var blocked=await Call(window,"stop_all_work",Guard(pending));
        Check(!blocked.Ok&&blocked.State=="blocked","pending shutdown excludes a competing lifecycle write");
        using(var db=new Store(RuntimePaths.Database))db.Stop();
        await MainWindow.RunDesktopLifecycleAfterReplyAsync(result);
        Check(!closed,"post-reply shutdown rejects a changed persistent generation");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==("stopped",before.Generation+1),"stale shutdown does not invoke native stop or advance generation");
        await MainWindow.RunDesktopLifecycleAfterReplyAsync(result);
        using(var db=new Store(RuntimePaths.Database))Check(!closed&&db.Control().Generation==before.Generation+1,"post-reply action is one-shot even after a stale refusal");
        Check(Snapshot(await Call(window,"get_desktop_info",new{})).GetProperty("pendingShutdown").ValueKind==JsonValueKind.Null,"stale shutdown releases its pending request");

        info=Snapshot(await Call(window,"get_desktop_info",new{}));
        result=await Call(window,"shutdown_desktop",Guard(info));
        window.ShowCreator();
        await MainWindow.RunDesktopLifecycleAfterReplyAsync(result);
        Check(!closed,"post-reply shutdown rejects a newly opened creator context");
        info=Snapshot(await Call(window,"get_desktop_info",new{}));
        Check(info.GetProperty("work").GetProperty("creator").GetProperty("workspaceOpen").GetBoolean(),"context rejection preserves the newly opened workspace");
        var stopped=await Call(window,"stop_all_work",Guard(info));
        Check(stopped.State=="needs_recheck"&&Snapshot(stopped).GetProperty("stopBoundaryComplete").GetBoolean()&&
            !Snapshot(stopped).GetProperty("completed").GetBoolean(),"workspace cancellation is distinguished from drained in-flight work");
        Check(!Snapshot(stopped).GetProperty("desktop").GetProperty("work").GetProperty("creator").GetProperty("workspaceOpen").GetBoolean(),"stop calls the native workspace close path");

        info=Snapshot(await Call(window,"get_desktop_info",new{}));
        result=await Call(window,"shutdown_desktop",Guard(info));
        using(var db=new Store(RuntimePaths.Database))before=db.Control();
        var expiresAt=Snapshot(result).GetProperty("desktop").GetProperty("pendingShutdown").GetProperty("expiresAt").GetDateTimeOffset();
        var remaining=expiresAt-DateTimeOffset.UtcNow+TimeSpan.FromMilliseconds(150);
        if(remaining>TimeSpan.Zero)await Task.Delay(remaining);
        await MainWindow.RunDesktopLifecycleAfterReplyAsync(result);
        Check(!closed,"expired post-reply request cannot close the desktop");
        using(var db=new Store(RuntimePaths.Database))Check(db.Control()==before,"expired shutdown cannot invoke native durable stop");
        Check(Snapshot(await Call(window,"get_desktop_info",new{})).GetProperty("pendingShutdown").ValueKind==JsonValueKind.Null,"expired shutdown releases its pending request");
    }

    static async Task ReplyHookChecks(MainWindow window){
        var invoked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests=0;
        CreatorReply? abandoned=null;
        long expectedGeneration=0;
        using(var db=new Store(RuntimePaths.Database))expectedGeneration=db.Control().Generation;
        using(var server=new CreatorCommandServer(window.Dispatcher,async _=>{
            int current=++requests;
            if(current is 2 or 4)return await Call(window,"get_desktop_info",new{});
            var info=Snapshot(await Call(window,"get_desktop_info",new{}));
            var result=await Call(window,"shutdown_desktop",Guard(info));
            if(current==1){abandoned=result;invoked.TrySetResult();await release.Task;}
            else if(current==3){using var db=new Store(RuntimePaths.Database);db.Stop();}
            return result;
        })){
            using(var disconnected=new NamedPipeClientStream(".",RuntimePaths.Pipe(RuntimePaths.Database)+"-creator-v1",PipeDirection.InOut,PipeOptions.Asynchronous)){
                await disconnected.ConnectAsync().WaitAsync(TimeSpan.FromSeconds(4));
                await disconnected.WriteAsync("status\n"u8.ToArray());
                await disconnected.FlushAsync();
                await invoked.Task.WaitAsync(TimeSpan.FromSeconds(4));
            }
            release.TrySetResult();
            string response=await SendPipe(RuntimePaths.Database,"status");
            using var json=JsonDocument.Parse(response);
            Check(json.RootElement.GetProperty("ok").GetBoolean(),"pipe returns a complete JSON reply before post-reply effects");
            Check(json.RootElement.GetProperty("snapshot").GetProperty("pendingShutdown").ValueKind==JsonValueKind.Object,
                "disconnected reply transport never invokes its post-reply action");
            using(var db=new Store(RuntimePaths.Database)){
                Check(db.Control().Generation==expectedGeneration,"failed transport preserves native stop generation");
                db.Stop();expectedGeneration++;
            }
            await MainWindow.RunDesktopLifecycleAfterReplyAsync(abandoned!);
            using var accepted=JsonDocument.Parse(await SendPipe(RuntimePaths.Database,"status"));
            Check(accepted.RootElement.GetProperty("state").GetString()=="accepted","successful transport returns explicit shutdown acceptance");
            using var final=JsonDocument.Parse(await SendPipe(RuntimePaths.Database,"status"));
            Check(final.RootElement.GetProperty("snapshot").GetProperty("pendingShutdown").ValueKind==JsonValueKind.Null,
                "successful post-reply action runs on the owning UI dispatcher and clears a stale request");
            using var finalDb=new Store(RuntimePaths.Database);
            Check(finalDb.Control().Generation==expectedGeneration+1,"stale post-reply transport action does not invoke native stop");
        }
    }

    static async Task<string> SendPipe(string database,string command){
        using var pipe=new NamedPipeClientStream(".",RuntimePaths.Pipe(database)+"-creator-v1",PipeDirection.InOut,PipeOptions.Asynchronous);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(timeout.Token);
        using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
        using var reader=new StreamReader(pipe,leaveOpen:true);
        await writer.WriteLineAsync(command.AsMemory(),timeout.Token);
        return await reader.ReadLineAsync(timeout.Token)??throw new InvalidDataException("Missing pipe reply.");
    }

    static async Task ShutdownProcessCheck(){
        string childRoot=Directory.CreateTempSubdirectory("xuji-lifecycle-child-").FullName;
        string database=Path.Combine(childRoot,"offline.db");
        var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true};
        if(string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),"dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--shutdown-child");start.ArgumentList.Add(childRoot);
        using var child=Process.Start(start)??throw new InvalidOperationException("Could not start isolated desktop fixture.");
        try{
            string? ready=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Check(ready=="READY","isolated child constructs the real native desktop without showing or restoring login");
            string infoCommand=CreatorControlProtocol.Encode("get_desktop_info",JsonSerializer.SerializeToElement(new{}));
            using var infoReply=JsonDocument.Parse(await SendPipe(database,infoCommand));
            Check(infoReply.RootElement.GetProperty("ok").GetBoolean(),"real shell dispatch accepts lifecycle info without a creator workspace");
            var snapshot=infoReply.RootElement.GetProperty("snapshot");
            Check(snapshot.GetProperty("identity").GetProperty("processId").GetInt32()==child.Id,"cold pipe info targets the isolated desktop child");
            var identity=snapshot.GetProperty("identity").Deserialize<CreatorProcessIdentity>(JsonSerializerOptions.Web)!;
            string shutdown=CreatorControlProtocol.Encode("shutdown_desktop",JsonSerializer.SerializeToElement(Guard(snapshot)));
            using var reply=JsonDocument.Parse(await SendPipe(database,shutdown));
            Check(reply.RootElement.GetProperty("ok").GetBoolean()&&reply.RootElement.GetProperty("state").GetString()=="accepted", "native shutdown reply arrives complete before pipe disposal");
            var accepted=reply.RootElement.GetProperty("snapshot");
            Check(accepted.GetProperty("accepted").GetBoolean()&&!accepted.GetProperty("completed").GetBoolean(),"transport reply explicitly leaves final process completion unconfirmed");
            var observation=await MainWindow.ObserveDesktopShutdownAsync(identity);
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(observation.Completed&&observation.State=="exited"&&child.ExitCode==0,"bounded final observation sees the exact isolated desktop process exit");
            using var reopened=new Store(database);
            Check(reopened.Control()==("stopped",1),"shutdown child persists native stop before exit");
        }finally{
            // This process was created solely by the fixture. The user's desktop
            // instance and database are never discovered, controlled or stopped.
            if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}
            string error=await child.StandardError.ReadToEndAsync();
            if(error.Length>0)Console.Error.WriteLine(error);
        }
    }

    static async Task ShutdownObservationChecks(){
        var current=CreatorProcessIdentity.Current;
        var invalid=await MainWindow.ObserveDesktopShutdownAsync(current with{ProcessId=-1});
        Check(!invalid.Completed&&invalid.State=="invalid_identity","invalid process identity cannot establish shutdown completion");
        var missingInstance=await MainWindow.ObserveDesktopShutdownAsync(current with{InstanceId=null!});
        Check(!missingInstance.Completed&&missingInstance.State=="invalid_identity","missing process instance remains an explicit unconfirmed observation");
        var mismatch=await MainWindow.ObserveDesktopShutdownAsync(current with{StartedAt=current.StartedAt.AddSeconds(-1)});
        Check(!mismatch.Completed&&mismatch.State=="identity_mismatch","reused or mismatched process identity remains unconfirmed");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        var cancelled=await MainWindow.ObserveDesktopShutdownAsync(current,cancel.Token);
        Check(!cancelled.Completed&&cancelled.State=="cancelled","cancelled process observation does not report completion");
        var watch=Stopwatch.StartNew();
        var timeout=await MainWindow.ObserveDesktopShutdownAsync(current);
        Check(!timeout.Completed&&timeout.State=="timeout"&&watch.Elapsed<TimeSpan.FromSeconds(11),"live process observation times out without killing or claiming exit");
    }

}
