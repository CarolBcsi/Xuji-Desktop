using System.IO.Pipes;
using Xuji.Core;
// Only the explicitly scoped lab Worker follows its owner's lifetime.
// Ordinary --db and --resume background operation is independent of the UI.
bool lab=args is ["--week-lab",_];
if(lab){
    if(!Console.IsInputRedirected||!Path.IsPathFullyQualified(args[1]))return;
    var full=Path.GetFullPath(args[1]);
    var relative=Path.GetRelativePath(Path.GetTempPath(),full).Split(Path.DirectorySeparatorChar);
    if(relative is not [var name,"queue","offline.db"]||!name.StartsWith("xuji-week-lab-",StringComparison.Ordinal)||
       !Guid.TryParseExact(name["xuji-week-lab-".Length..],"N",out _)||!File.Exists(full))return;
    ShelfFiles.Folder(Path.GetDirectoryName(full)!);
    if(File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint))return;
    args=["--db",full];
}
var launch=WorkerLaunch.Parse(args);if(launch==null)return;var path=launch.Database;
using var mutex=new Mutex(true,"Local\\"+RuntimePaths.Pipe(path),out var acquired);
if(!acquired)return;
using(var startup=new Store(path)){if(Store.InstalledVersion is {} version)startup.ActivateRelease(version);if(!launch.Authorize(startup))return;startup.RecoverMirrors(startup.Control().Generation);startup.RecoverIntakes();startup.RecoverInterruptedRenders();startup.RecoverInterruptedTransfers();startup.BackfillSeasonAudits();}
using var cancel=new CancellationTokenSource();
if(lab){
    // EOF covers a terminated parent even if its finally block never ran.
    _=Task.Run(async ()=>{
        try{
            using var input=Console.OpenStandardInput();
            _=await input.ReadAsync(new byte[1],cancel.Token);
        }catch(OperationCanceledException){return;}
        catch(IOException){}
        if(cancel.IsCancellationRequested)return;
        try{using var db=new Store(path);db.Stop();}
        finally{MediaWorkScope.Interrupt(path);cancel.Cancel();}
    });
}
var server=Task.Run(async()=>{
 while(!cancel.IsCancellationRequested){
  using var pipe=new NamedPipeServerStream(RuntimePaths.Pipe(path),PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
  try{await pipe.WaitForConnectionAsync(cancel.Token);using var reader=new StreamReader(pipe,leaveOpen:true);using var writer=new StreamWriter(pipe,leaveOpen:true){AutoFlush=true};
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);timeout.CancelAfter(TimeSpan.FromSeconds(5));
   var command=await reader.ReadLineAsync(timeout.Token);using var store=new Store(path);
   string result;bool exit=false;
   var parts=command?.Split(':');
   if(parts is [("drill" or "run-queue"),var stamp]&&long.TryParse(stamp,out var expected))
    result=store.StartOffline(expected,parts[0]=="drill")?"离线后台队列已启动":"开始请求已失效，请核对停机代次";
   else if(parts is ["shutdown",var stop]&&long.TryParse(stop,out var stopped)){
    exit=store.Control()==("stopped",stopped);
    result=exit?"后台正在退出":"停止请求已失效，请核对当前状态";
   }
   else switch(command){case "stop":store.Stop();result="已持久化停止";break;case "run-queue":case "drill":result="开始请求缺少代次，请使用相同版本桌面端";break;case "shutdown":store.Stop();exit=true;result="后台已停止";break;default:result="后台在线 / "+store.Control().Intent;break;}
   try{await writer.WriteLineAsync(result);}
   finally{if(exit){MediaWorkScope.Interrupt(path);cancel.Cancel();}}
  }catch(OperationCanceledException){}catch(IOException){}
 }
});
// Keep recovery and submission serialized per account; rendering and read-only
// audits use their own connections, so FFmpeg and long streams do not block them.
// Every Worker restart and every new start generation begins with the gate closed.
long clearedGeneration=-1;
async Task SubmissionTick(Store store,long generation,CancellationToken token){
  bool Active()=>!token.IsCancellationRequested&&store.Control()==("simulation",generation);
  var pending=store.RecoveryCandidates(DateTimeOffset.UtcNow).FirstOrDefault();
  if(pending!=null){
   var flow=new OfflineSubmissionFlow(store,new DurableOfflinePlatform(path+".simulated-platform.db"));
   try{
    var result=await flow.Execute(pending.Account,pending.Show,pending.Season,pending.Episode,pending.Version,generation,token);
    if(result.State!="accepted")store.DeferRecovery(pending.Attempt,DateTimeOffset.UtcNow,"NO_EXACT_RECEIPT",generation);
   }catch(InvalidOperationException){store.DeferRecovery(pending.Attempt,DateTimeOffset.UtcNow,"PRECONDITION_OR_LEASE_BLOCKED",generation);}
    catch(Exception e)when(e is IOException or FormatException or InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or TimeoutException){store.DeferRecovery(pending.Attempt,DateTimeOffset.UtcNow,"PLATFORM_READ_FAILED",generation);}
    catch(OperationCanceledException) when(!token.IsCancellationRequested){store.DeferRecovery(pending.Attempt,DateTimeOffset.UtcNow,"STOP_OR_PERMISSION_CHANGED",generation);}
  }
  if(pending!=null)return;
  if(Volatile.Read(ref clearedGeneration)!=generation){
   if(store.PendingReceipts().Any(x=>x.Accepted&&(x.NextCheck==null||x.NextCheck<=DateTimeOffset.UtcNow))){
    await store.ProcessDelivery(new DurableOfflinePlatform(path+".simulated-platform.db"),token,generation);
    return;
   }
   if(!Active())return;
   Volatile.Write(ref clearedGeneration,generation);
  }
  if(Active()&&store.Dispatch().Upload)store.CheckSampleQuota(generation);
  if(Active())store.BindReadyIntakes(generation);
  await store.ProcessDelivery(new DurableOfflinePlatform(path+".simulated-platform.db"),token,generation);
}
Task AuditTick(Store store,long generation,CancellationToken token){
 bool Active()=>!token.IsCancellationRequested&&store.Control()==("simulation",generation);
 if(Active())store.ProcessSampleOrder(DateTimeOffset.UtcNow,generation);
 if(Active())store.ProcessNextSeasonRepair(DateTimeOffset.UtcNow,generation);
 if(Active())store.AuditNextSeason(DateTimeOffset.UtcNow,generation);
 if(Active())store.Tick(generation);
 return Task.CompletedTask;
}
async Task Loop(Func<Store,long,CancellationToken,Task> tick,bool recovery=false,int delay=800){
 using var poll=new Store.WorkerPoll(path);
 try{
  while(!cancel.IsCancellationRequested){
   try{
    using var scope=MediaWorkScope.Enter(path);
    using var work=MediaWorkScope.Link(cancel.Token);
    var store=poll.Next(out var state);
    if(state.Intent=="simulation"&&(recovery||Volatile.Read(ref clearedGeneration)==state.Generation)&&!work.IsCancellationRequested){
     try{await tick(store,state.Generation,work.Token);}
     catch(OperationCanceledException)when(work.IsCancellationRequested||store.Control()!=state){poll.Reset();}
    }
   }catch(Microsoft.Data.Sqlite.SqliteException e)when(e.SqliteErrorCode is 5 or 6){
    // Busy writer: retry this consumer without stopping the others.
    poll.Reset();
   }
   await Task.Delay(delay,cancel.Token);
  }
 }catch(OperationCanceledException) when(cancel.IsCancellationRequested){}
 finally{cancel.Cancel();}
}
bool recoverMirror=false;
async Task MirrorTick(Store store,long generation,CancellationToken token){
 try{
    if(recoverMirror){store.RecoverMirrors(generation);recoverMirror=false;}
    await store.ProcessMirror(token,generation);
 }catch(Microsoft.Data.Sqlite.SqliteException e)when(e.SqliteErrorCode is 5 or 6){
    // Single consumer. A failed claim cleanup must not strand a transfer until reboot.
    recoverMirror=true;throw;
 }
}
async Task InboxTick(Store store,long generation,CancellationToken token){
 for(int i=0;i<8&&!token.IsCancellationRequested;i++)
    if(!await store.PollInbox(token,generation))break;
}
// Cancellation of tracking is a separate local command and does not need
// a live posting grant. Its retries must never take down the Worker.
async Task TrackingCleanupLoop(){
 while(!cancel.IsCancellationRequested){
  try{await Store.ProcessTrackingCleanupAsync(path,cancel.Token);}
  catch(OperationCanceledException)when(cancel.IsCancellationRequested){return;}
  catch(Exception e)when(e is not OutOfMemoryException){
   System.Diagnostics.Trace.TraceWarning("追踪清理待复查 · "+e.GetType().Name);
  }
  try{await Task.Delay(TimeSpan.FromSeconds(15),cancel.Token);}
  catch(OperationCanceledException)when(cancel.IsCancellationRequested){return;}
 }
}
await Task.WhenAll(server,Task.Run(TrackingCleanupLoop),
 Task.Run(()=>WorkerHealth.Pulse(path,cancel.Token)),
 Task.Run(()=>ContinuitySampler.Run(path,cancel.Token)),
 Task.Run(()=>Loop((s,g,t)=>{s.PollCatalog(t,g);return Task.CompletedTask;})),
 Task.Run(()=>Loop((s,g,t)=>{s.RecycleChunks(DateTimeOffset.UtcNow,t,g);return Task.CompletedTask;},delay:10000)),
 Task.Run(()=>Loop((s,g,t)=>{s.PollShelf(DateTimeOffset.UtcNow,g,t);return Task.CompletedTask;},delay:4000)),
 Task.Run(()=>Loop(InboxTick)),Task.Run(()=>Loop(SubmissionTick,recovery:true)),Task.Run(()=>Loop(AuditTick)),
 Task.Run(()=>Loop(MirrorTick,delay:1200)),
 Task.Run(()=>Loop((s,g,t)=>s.ProcessIntake(t,g))),
 Task.Run(()=>Loop((s,g,t)=>s.RunNextRenderAsync(t,g))));
