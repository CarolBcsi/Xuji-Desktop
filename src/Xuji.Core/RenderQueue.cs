using System.Text.Json;
using System.Security.Cryptography;
namespace Xuji.Core;
public sealed record RenderJob(long Id,string Show,string Source,string Tail,string Output,string Ffmpeg,string Ffprobe,string SourceHash,string TailHash,string State,long Generation,string Evidence,string Error);
public sealed partial class Store {
 // A single serial Worker consumer owns this connection. No readers, transactions,
 // authorization result or accepted claim are retained between polling ticks.
 // Ordinary opens, publication, finalization and recovery still perform the full
 // store check. Reopen this idle reader periodically even on an unchanged file.
 public sealed class WorkerPoll : IDisposable {
  readonly string path;
  readonly Func<long> clock;
  Store? current;
  long checkedAt,schema;
  (long Size,DateTime Created,DateTime Written) stamp;
  (string Intent,long Generation) control;
  public WorkerPoll(string path):this(path,()=>Environment.TickCount64){}
  internal WorkerPoll(string path,Func<long> clock){
   this.path=Path.GetFullPath(path);
   this.clock=clock;
  }
  (long,DateTime,DateTime) Stamp(){
   MediaEngine.RejectLinks(path);
   var info=new FileInfo(path);
   if(!info.Exists||info.Length<100)throw new InvalidDataException("工作库已移走或截断，已停止此项操作。");
   return (info.Length,info.CreationTimeUtc,info.LastWriteTimeUtc);
  }
  static long Schema(Store store)=>(long)Raw(store.db,"PRAGMA main.schema_version")!;
  public Store Next(out (string Intent,long Generation) state){
   try{
    if(current!=null){
     // Keep the immediate storage and control gates even when the full page
     // walk isn't due. WAL writes from other connections stay visible.
     WriteSpace(path);
     var now=clock();
     if(now>=checkedAt&&now-checkedAt<20_000&&Stamp()==stamp&&
        SQLitePCL.raw.sqlite3_get_autocommit(current.db.Handle!)!=0&&Schema(current)==schema){
      ValidateControl(current.db);
      state=current.Control();
      if(state==control)return current;
     }
     Reset();
    }
    current=new Store(path);
    checkedAt=clock();
    stamp=Stamp();
    schema=Schema(current);
    state=control=current.Control();
    return current;
   }catch{Reset();throw;}
  }
  public void Reset(){var previous=current;current=null;previous?.Dispose();}
  public void Dispose()=>Reset();
 }
 // Claim on this consumer's already validated connection. The render watcher
 // and the final commit deliberately open their own connections.
 public Task<bool> RunNextRenderAsync(CancellationToken token,long generation)=>
  RenderQueueRunner.RunCore(db.DataSource,this,token,generation);
 void InitRenderQueue()=>Exec("CREATE TABLE IF NOT EXISTS render_jobs(id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,source TEXT NOT NULL,tail TEXT NOT NULL,output TEXT NOT NULL COLLATE NOCASE UNIQUE,ffmpeg TEXT NOT NULL,ffprobe TEXT NOT NULL,source_hash TEXT NOT NULL,tail_hash TEXT NOT NULL,state TEXT NOT NULL,generation INTEGER NOT NULL,evidence TEXT NOT NULL DEFAULT '',error TEXT NOT NULL DEFAULT '');CREATE INDEX IF NOT EXISTS render_worker_state ON render_jobs(generation,state,id);");
 public List<RenderJob> RenderJobs()=>ReadRenderJobs(null);
 List<RenderJob> ReadRenderJobs(long? id){
  InitRenderQueue();
  var rows=new List<RenderJob>();
  using var c=id is {} one?Cmd("SELECT * FROM render_jobs WHERE id=$0",one):Cmd("SELECT * FROM render_jobs ORDER BY id");
  using var r=c.ExecuteReader();
  while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),
   r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetInt64(10),r.GetString(11),r.GetString(12)));
  return rows;
 }
 public long EnqueueRender(string show,string source,string tail,string output,string ffmpeg,string ffprobe){
  if(IsReviewBlocked(show))throw new InvalidOperationException("审核已剔除");
  source=Path.GetFullPath(source);tail=Path.GetFullPath(tail);output=Path.GetFullPath(output);ffmpeg=Path.GetFullPath(ffmpeg);ffprobe=Path.GetFullPath(ffprobe);
  if(!File.Exists(ffmpeg)||!File.Exists(ffprobe))throw new FileNotFoundException("媒体工具缺失");
  MediaEngine.CheckSourceIdentity(source).GetAwaiter().GetResult();
  RenderJob? Find()=>RenderJobs().SingleOrDefault(x=>string.Equals(x.Output,output,StringComparison.OrdinalIgnoreCase));
  void CheckIdentity(RenderJob x){
   if(RenderExcluded(x))throw new InvalidOperationException("审核已剔除");
   if(PreferencesForRender(x.Id).Timeline!=TimelineRecipe.Short)throw new InvalidOperationException("专用时间线不能作为普通短版任务复用。");
   if(x.Show!=show||x.Source!=source||x.Tail!=tail||x.Ffmpeg!=ffmpeg||x.Ffprobe!=ffprobe)
    throw new InvalidOperationException("输出任务冲突");
  }
  if(Find() is {State:"completed"} completed){
   CheckIdentity(completed);
   if(!Dispatch().Render)throw new InvalidOperationException("仅投库存不允许新增渲染");
   Task.Run(()=>InspectRender(completed,ffmpeg)).GetAwaiter().GetResult();
   return completed.Id;
  }
  var a=MediaEngine.Hash(source);var b=MediaEngine.Hash(tail);
  return Atomic(()=>{
   if(!Dispatch().Render)throw new InvalidOperationException("仅投库存不允许新增渲染");
   if(IsReviewBlocked(show))throw new InvalidOperationException("审核已剔除");
   if(!Shows().Any(x=>x.Id==show))throw new ArgumentException("番ID不存在");
   if(Find() is {} existing){
    CheckIdentity(existing);
    if(existing.State is not ("queued" or "running")||existing.SourceHash!=a||existing.TailHash!=b)
     throw new InvalidOperationException("原任务状态或指纹变化，请刷新后核实。");
    return existing.Id;
   }
   if(MigrationTable("intake_library")&&Intakes().Any(i=>string.Equals(i.Output,output,StringComparison.OrdinalIgnoreCase)))
    throw new InvalidOperationException("该成片路径已由接收任务预留。");
   MediaEngine.ValidateOutput(source,tail,output);Exec("INSERT INTO render_jobs(show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation) VALUES($0,$1,$2,$3,$4,$5,$6,$7,'queued',0)",show,source,tail,output,ffmpeg,ffprobe,a,b);using var c=Cmd("SELECT last_insert_rowid()");var id=(long)c.ExecuteScalar()!;FreezeRenderPreferences(id,GetRenderPreferences());Event("RENDER_QUEUED",id.ToString());return id;
  });
 }
 public bool RenderStillAllowed(RenderJob job)=>RenderProtection(job)==null&&Control().Generation==job.Generation&&CanRunScope("preparation",job.Show)&&AllowIntakeRender(job.Id,job.Show)&&ReadRenderJobs(job.Id).Any(x=>x.Generation==job.Generation&&x.State=="running"&&x.Error!="CANCEL_REQUESTED");
 public void FinishRender(RenderJob job,RenderEvidence? evidence,string error){InitRenderQueue();Atomic(()=>{var current=RenderJobs().Single(x=>x.Id==job.Id);
  if(current is {State:"cancelled",Error:"审核剔除"})return false;
  var cancelled=current.Error=="CANCEL_REQUESTED";var valid=evidence!=null&&RenderStillAllowed(job);using var c=Cmd("UPDATE render_jobs SET state=$0,evidence=$1,error=$2 WHERE id=$3 AND state='running' AND generation=$4",valid?"completed":cancelled?"cancelled":"needs_review",evidence==null?"":JsonSerializer.Serialize(evidence),error,job.Id,job.Generation);if(c.ExecuteNonQuery()!=1)throw new InvalidOperationException("渲染任务代次冲突");if(valid)RecordRenderCompletion(job with{State="completed",Evidence=JsonSerializer.Serialize(evidence)});Event(valid?"RENDER_COMPLETED":"RENDER_REVIEW",job.Id+" "+error);return true;});}
 public void CancelRenderJob(long id){
  if(ReadRenderJobs(id).SingleOrDefault() is {State:"queued" or "running"} job)
   CancelRenderJob(id,job.Generation,job.State);
 }
 public bool CancelRenderJob(long id,long expectedGeneration,string expectedState){
  ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
  ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
  if(expectedState is not ("queued" or "running"))throw new ArgumentException("仅 queued 或 running 渲染任务可以取消。",nameof(expectedState));
  InitRenderQueue();
  return Atomic(()=>{
   using var update=Cmd("UPDATE render_jobs SET state=CASE WHEN state='queued' THEN 'cancelled' ELSE state END,error='CANCEL_REQUESTED' WHERE id=$0 AND generation=$1 AND state=$2 AND error<>'CANCEL_REQUESTED'",id,expectedGeneration,expectedState);
   if(update.ExecuteNonQuery()!=1)return false;
   Event("RENDER_CANCEL_REQUEST",id.ToString());return true;
  });
 }
 // A managed copy is named source.mp4 and cannot identify a conflict at the original intake folder.
 internal async Task<string?> CheckRenderOrigin(RenderJob job,CancellationToken token){
  var rows=Intakes().Where(x=>x.RenderId==job.Id||string.Equals(x.Output,job.Output,StringComparison.OrdinalIgnoreCase)).ToArray();
  if(rows.Length==0)return null;
  if(rows.Length!=1||rows[0].State!="ready"||rows[0].RenderId!=job.Id||rows[0].Local!=job.Source||
     rows[0].Show!=job.Show||rows[0].Digest!=job.SourceHash||rows[0].Output!=job.Output)
      throw new InvalidOperationException("渲染接收来源不唯一或已变化。");
  if(IntakeRoot(rows[0]) is not {} root)throw new InvalidDataException("接收与出片目录不符，停止渲染。");
  IntakePath(rows[0].Source);
  await MediaEngine.CheckSourceIdentity(rows[0].Source,token).ConfigureAwait(false);
  return Path.Combine(root,"render");
 }
 public void RetryRenderJob(long id)=>RetryRenderJobCore(ReadRenderJobs(id).Single(),default);
 public bool RetryRenderJob(long id,long expectedGeneration,string expectedState)=>
  RetryRenderJob(id,expectedGeneration,expectedState,default);
 public bool RetryRenderJob(long id,long expectedGeneration,string expectedState,CancellationToken token){
  token.ThrowIfCancellationRequested();
  ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
  ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
  if(expectedState is not ("needs_review" or "cancelled"))throw new ArgumentException("仅 needs_review 或 cancelled 渲染任务可以重试。",nameof(expectedState));
  var current=ReadRenderJobs(id).SingleOrDefault();
  if(current==null||current.Generation!=expectedGeneration||current.State!=expectedState)return false;
  RetryRenderJobCore(current,token);
  return true;
 }
 void RetryRenderJobCore(RenderJob snapshot,CancellationToken cancellation){
  using var scope=MediaWorkScope.Enter(db.DataSource);
  using var linked=MediaWorkScope.Link(cancellation);
  var token=linked.Token;
  token.ThrowIfCancellationRequested();
  var generation=Control().Generation;
  if(snapshot.State is not ("needs_review" or "cancelled"))throw new InvalidOperationException("仅待核实或已取消任务可以重试");
  if(RenderProtection(snapshot) is {} reason)throw new InvalidOperationException(reason);
  MediaEngine.ValidateOutput(snapshot.Source,snapshot.Tail,snapshot.Output);
  // Keep both inputs immutable until the short write transaction commits. Hashing
  // large media under BEGIN IMMEDIATE used to block all unrelated worker writes.
  using var source=File.OpenRead(snapshot.Source);
  using var tail=File.OpenRead(snapshot.Tail);
  MediaEngine.CheckSourceIdentity(snapshot.Source,token).GetAwaiter().GetResult();
  CheckRenderOrigin(snapshot,token).GetAwaiter().GetResult();
  string Digest(Stream stream)=>Convert.ToHexString(SHA256.HashDataAsync(stream,token).GetAwaiter().GetResult());
  if(Digest(source)!=snapshot.SourceHash||Digest(tail)!=snapshot.TailHash)
   throw new InvalidOperationException("输入已变更，不能沿用旧任务");
  token.ThrowIfCancellationRequested();
  Atomic(()=>{
   token.ThrowIfCancellationRequested();
   if(Control().Generation!=generation||ReadRenderJobs(snapshot.Id).SingleOrDefault()!=snapshot)
    throw new InvalidOperationException("渲染任务已变化，请重新核实。");
   if(RenderProtection(snapshot) is {} why)throw new InvalidOperationException(why);
   MediaEngine.ValidateOutput(snapshot.Source,snapshot.Tail,snapshot.Output);
   token.ThrowIfCancellationRequested();
   Exec("UPDATE render_jobs SET state='queued',error='' WHERE id=$0",snapshot.Id);
   Event("RENDER_RETRY",snapshot.Id.ToString());
   return true;
  });
 }
 public string EnsureMediaFixture(){const string id="__xuji_media_fixture__";return Atomic(()=>{var existing=Shows().SingleOrDefault(x=>x.Id==id);if(existing!=null&&existing.Site!="自制样片（仅离线）")throw new InvalidOperationException("夹具ID冲突");Exec("INSERT OR IGNORE INTO shows VALUES($0,'自制样片（仅离线）','自制样片',1,1,0,'{}','')",id);return id;});}
 internal bool IsDiagnosticRender(RenderJob job)=>job.Show=="__xuji_media_fixture__"&&
    Shows().Any(x=>x.Id==job.Show&&x.Site=="自制样片（仅离线）"&&!x.Upload);
 public void RecoverInterruptedRenders(){InitRenderQueue();Atomic(()=>{
  Exec("UPDATE render_jobs SET state='cancelled',error='CANCELLED' WHERE state='running' AND error='CANCEL_REQUESTED'");
  Exec("UPDATE render_jobs SET state='needs_review',error='WORKER_INTERRUPTED' WHERE state='running'");
  return true;});}
}
public static class RenderQueueRunner {
 public static Task<bool> RunOne(string database,CancellationToken cancellation,long? expectedGeneration=null)=>
  RunCore(database,null,cancellation,expectedGeneration);
 internal static async Task<bool> RunCore(string database,Store? consumer,CancellationToken cancellation,long? expectedGeneration){
  using var scope=MediaWorkScope.Enter(database);
  cancellation.ThrowIfCancellationRequested();
  RenderJob? job;
  async Task<RenderJob?> Next(Store store)=>store.ClaimRender(expectedGeneration:expectedGeneration)??
      await store.TryClaimLegacyChapterAsync(expectedGeneration,cancellation).ConfigureAwait(false);
  if(consumer!=null)job=await Next(consumer);
  else {using var claim=new Store(database);job=await Next(claim);}
  if(job==null)return false;
  using var local=MediaWorkScope.Link(cancellation);using var stopWatch=new CancellationTokenSource();
  var watcher=Task.Run(async()=>{
   using var poll=new Store.WorkerPoll(database);
   try{
    while(true){
     await Task.Delay(200,stopWatch.Token);
     var watch=poll.Next(out var state);
     if(state!=("simulation",job.Generation)||!watch.RenderStillAllowed(job)){local.Cancel();return;}
    }
   }catch(OperationCanceledException)when(stopWatch.IsCancellationRequested){}
   catch{local.Cancel();throw;}
  },CancellationToken.None);
  try{
   local.Token.ThrowIfCancellationRequested();
   string? workspace;
   using(var proof=new Store(database))workspace=await proof.CheckRenderOrigin(job,local.Token);
   using var source=File.OpenRead(job.Source);
   using var tail=File.OpenRead(job.Tail);
   async Task<string> PinnedHash(Stream stream)=>Convert.ToHexString(
       await System.Security.Cryptography.SHA256.HashDataAsync(stream,local.Token));
   if(await PinnedHash(source)!=job.SourceHash||await PinnedHash(tail)!=job.TailHash)
       throw new IOException("SOURCE_FINGERPRINT_CHANGED");
   RenderPreferences settings;
   bool diagnostic;
   using(var current=new Store(database)){
    settings=current.PreferencesForRender(job.Id);
    diagnostic=workspace==null&&current.IsDiagnosticRender(job);
   }
   bool Publish(){
    using var proof=new Store(database);
    if(proof.CheckRenderOrigin(job,local.Token).GetAwaiter().GetResult()!=workspace)return false;
    return proof.RenderStillAllowed(job)&&proof.PreferencesForRender(job.Id)==settings&&(!diagnostic||proof.IsDiagnosticRender(job));
   }
   IResolveRenderAdapter? bridge=null;
   if(settings.Route==RenderRoute.Resolve){
    using var permit=new Store(database);
    bridge=permit.TakeResolveBridge(job);
   }
   var engine=new MediaEngine(job.Ffmpeg,job.Ffprobe){ResolveAdapter=bridge,RenderWorkspace=workspace};
   var result=diagnostic?await engine.Render(job.Source,job.Tail,job.Output,local.Token,Publish,settings):
       await engine.RenderProgramme(job.Source,job.Tail,job.Output,local.Token,Publish,settings);
   using var store=new Store(database);store.FinishRender(job,result,"");
  }catch(Exception e) when(e is IOException or InvalidDataException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception or FormatException or KeyNotFoundException or JsonException or UnauthorizedAccessException){using var store=new Store(database);store.FinishRender(job,null,e is AmbiguousSourceException or MediaIntegrityException or GpuRenderException or InvalidDataException?e.Message:e is OperationCanceledException?"CANCELLED_OR_STOPPED":e.GetType().Name);}
  finally{stopWatch.Cancel();await watcher;}
  return true;
 }
}

