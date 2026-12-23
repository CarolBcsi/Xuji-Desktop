using System.Text.Json;
namespace Xuji.Core;
public sealed record RenderJob(long Id,string Show,string Source,string Tail,string Output,string Ffmpeg,string Ffprobe,string SourceHash,string TailHash,string State,long Generation,string Evidence,string Error);
public sealed partial class Store {
 void InitRenderQueue()=>Exec("CREATE TABLE IF NOT EXISTS render_jobs(id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,source TEXT NOT NULL,tail TEXT NOT NULL,output TEXT NOT NULL COLLATE NOCASE UNIQUE,ffmpeg TEXT NOT NULL,ffprobe TEXT NOT NULL,source_hash TEXT NOT NULL,tail_hash TEXT NOT NULL,state TEXT NOT NULL,generation INTEGER NOT NULL,evidence TEXT NOT NULL DEFAULT '',error TEXT NOT NULL DEFAULT '');");
 public List<RenderJob> RenderJobs(){InitRenderQueue();var rows=new List<RenderJob>();using var c=Cmd("SELECT * FROM render_jobs ORDER BY id");using var r=c.ExecuteReader();while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetInt64(10),r.GetString(11),r.GetString(12)));return rows;}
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
 public bool RenderStillAllowed(RenderJob job)=>RenderProtection(job)==null&&Control().Generation==job.Generation&&CanRunScope("preparation",job.Show)&&AllowIntakeRender(job.Id,job.Show)&&RenderJobs().Any(x=>x.Id==job.Id&&x.State=="running"&&x.Error!="CANCEL_REQUESTED");
 public void FinishRender(RenderJob job,RenderEvidence? evidence,string error){InitRenderQueue();Atomic(()=>{var current=RenderJobs().Single(x=>x.Id==job.Id);
  if(current is {State:"cancelled",Error:"审核剔除"})return false;
  var cancelled=current.Error=="CANCEL_REQUESTED";var valid=evidence!=null&&RenderStillAllowed(job);using var c=Cmd("UPDATE render_jobs SET state=$0,evidence=$1,error=$2 WHERE id=$3 AND state='running' AND generation=$4",valid?"completed":cancelled?"cancelled":"needs_review",evidence==null?"":JsonSerializer.Serialize(evidence),error,job.Id,job.Generation);if(c.ExecuteNonQuery()!=1)throw new InvalidOperationException("渲染任务代次冲突");if(valid)RecordRenderCompletion(job with{State="completed",Evidence=JsonSerializer.Serialize(evidence)});Event(valid?"RENDER_COMPLETED":"RENDER_REVIEW",job.Id+" "+error);return true;});}
 public void CancelRenderJob(long id){InitRenderQueue();Atomic(()=>{Exec("UPDATE render_jobs SET state=CASE WHEN state='queued' THEN 'cancelled' ELSE state END,error='CANCEL_REQUESTED' WHERE id=$0 AND state IN ('queued','running')",id);Event("RENDER_CANCEL_REQUEST",id.ToString());return true;});}
 public bool CancelRenderJob(long id,long expectedGeneration,string expectedState){
  ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
  ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
  if(expectedState is not ("queued" or "running"))throw new ArgumentException("仅 queued 或 running 渲染任务可以取消。",nameof(expectedState));
  InitRenderQueue();
  return Atomic(()=>{
   var current=RenderJobs().SingleOrDefault(x=>x.Id==id);
   if(current==null||current.Generation!=expectedGeneration||current.State!=expectedState)return false;
   using var update=Cmd("UPDATE render_jobs SET state=CASE WHEN state='queued' THEN 'cancelled' ELSE state END,error='CANCEL_REQUESTED' WHERE id=$0 AND generation=$1 AND state=$2",id,expectedGeneration,expectedState);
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
 public void RetryRenderJob(long id)=>RetryRenderJobCore(id,null);
 public bool RetryRenderJob(long id,long expectedGeneration,string expectedState){
  ArgumentOutOfRangeException.ThrowIfNegativeOrZero(id);
  ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
  if(expectedState is not ("needs_review" or "cancelled"))throw new ArgumentException("仅 needs_review 或 cancelled 渲染任务可以重试。",nameof(expectedState));
  var current=RenderJobs().SingleOrDefault(x=>x.Id==id);
  if(current==null||current.Generation!=expectedGeneration||current.State!=expectedState)return false;
  RetryRenderJobCore(id,current);
  return true;
 }
 void RetryRenderJobCore(long id,RenderJob? expected){
  var snapshot=expected??RenderJobs().Single(x=>x.Id==id);
  if(RenderExcluded(snapshot))throw new InvalidOperationException("审核已剔除");
  if(snapshot.State is not ("needs_review" or "cancelled"))throw new InvalidOperationException("仅待核实或已取消任务可以重试");
  MediaEngine.CheckSourceIdentity(snapshot.Source).GetAwaiter().GetResult();
  CheckRenderOrigin(snapshot,default).GetAwaiter().GetResult();
  Atomic(()=>{var job=RenderJobs().Single(x=>x.Id==id);
  if(RenderProtection(job) is {} why)throw new InvalidOperationException(why);if(job!=snapshot)throw new InvalidOperationException("渲染任务已变化，请重新核实。");if(job.State is not ("needs_review" or "cancelled"))throw new InvalidOperationException("仅待核实或已取消任务可以重试");MediaEngine.ValidateOutput(job.Source,job.Tail,job.Output);if(MediaEngine.Hash(job.Source)!=job.SourceHash||MediaEngine.Hash(job.Tail)!=job.TailHash)throw new InvalidOperationException("输入已变更，不能沿用旧任务");Exec("UPDATE render_jobs SET state='queued',error='' WHERE id=$0",id);Event("RENDER_RETRY",id.ToString());return true;});}
 public string EnsureMediaFixture(){const string id="__xuji_media_fixture__";return Atomic(()=>{var existing=Shows().SingleOrDefault(x=>x.Id==id);if(existing!=null&&existing.Site!="自制样片（仅离线）")throw new InvalidOperationException("夹具ID冲突");Exec("INSERT OR IGNORE INTO shows VALUES($0,'自制样片（仅离线）','自制样片',1,1,0,'{}','')",id);return id;});}
 internal bool IsDiagnosticRender(RenderJob job)=>job.Show=="__xuji_media_fixture__"&&
    Shows().Any(x=>x.Id==job.Show&&x.Site=="自制样片（仅离线）"&&!x.Upload);
 public void RecoverInterruptedRenders(){InitRenderQueue();Atomic(()=>{Exec("UPDATE render_jobs SET state='needs_review',error='WORKER_INTERRUPTED' WHERE state='running'");return true;});}
}
public static class RenderQueueRunner {
 public static async Task<bool> RunOne(string database,CancellationToken cancellation,long? expectedGeneration=null){
  using var scope=MediaWorkScope.Enter(database);
  cancellation.ThrowIfCancellationRequested();
  RenderJob? job;using(var store=new Store(database))job=store.ClaimRender(expectedGeneration:expectedGeneration);if(job==null)return false;
  using var local=MediaWorkScope.Link(cancellation);using var stopWatch=new CancellationTokenSource();
  bool Allowed(){using var store=new Store(database);return store.RenderStillAllowed(job);}
  var watcher=Task.Run(async()=>{try{while(true){await Task.Delay(200,stopWatch.Token);if(!Allowed()){local.Cancel();return;}}}catch(OperationCanceledException){}},CancellationToken.None);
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

