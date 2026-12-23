using System.Text.Json;
using System.Security.Cryptography;
namespace Xuji.Core;

public sealed record Delivery(long RenderId,string Show,int Season,int Episode,string Hash,string State,string Attempt,long Aid);
public sealed partial class Store {
 const string SampleAccount="xuji-offline-media";
 void InitDeliveries()=>Exec("""
 CREATE TABLE IF NOT EXISTS sample_delivery(
 render_id INTEGER PRIMARY KEY, show_id TEXT NOT NULL, season INTEGER NOT NULL,
 episode INTEGER NOT NULL, digest TEXT NOT NULL UNIQUE, result TEXT NOT NULL DEFAULT '',
 UNIQUE(show_id,season,episode));
 CREATE TABLE IF NOT EXISTS sample_delivery_proof(render_id INTEGER PRIMARY KEY,fingerprint TEXT NOT NULL)
 """);

 static readonly JsonSerializerOptions EvidenceJson=new(){AllowDuplicateProperties=false};
 static RenderEvidence EvidenceRecord(RenderJob job){
  static bool Sha(string? hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
  if(job.State!="completed"||string.IsNullOrWhiteSpace(job.Show))throw new InvalidOperationException("仅可绑定已完成的渲染");
  RenderEvidence? e;
  try{e=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence,EvidenceJson);}
  catch(JsonException ex){throw new InvalidOperationException("成片证据格式无效",ex);}
  if(e==null||e.Output!=job.Output||e.SourceHash!=job.SourceHash||e.TailHash!=job.TailHash||
     !Sha(e.SourceHash)||!Sha(e.TailHash)||!Sha(e.OutputHash)||
     e.Media is not {Duration:>0,Width:>0,Height:>0,Audio:true}||!double.IsFinite(e.Media.Duration)||
     string.IsNullOrWhiteSpace(e.Media.PixelFormat))throw new InvalidOperationException("成片证据不符");
  return e;
 }
 static RenderEvidence EvidenceFor(RenderJob job){
  var e=EvidenceRecord(job);
  foreach(var path in new[]{job.Output,job.Source,job.Tail})
   if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||Path.GetFullPath(path)!=path||
      path.AsSpan(2).Contains(':'))throw new InvalidOperationException("媒体路径无效");
  if(new DriveInfo(Path.GetPathRoot(job.Output)!).DriveType is not (DriveType.Fixed or DriveType.Removable)||
     new[]{job.Source,job.Tail}.Any(x=>job.Output.StartsWith(Path.GetDirectoryName(x)!+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
   throw new InvalidOperationException("成片路径与输入范围冲突");
  MediaEngine.RejectLinks(job.Output);
  return e;
 }
 string DeliveryProof(RenderJob job,int season,int episode,string digest){
  if(season<1||episode<1||EvidenceFor(job).OutputHash!=digest)throw new InvalidOperationException("成片版本或季集不符");
  if(ShortBatchItem(job.Id) is {} batch&&(batch.Season!=season||batch.Episode!=episode))
   throw new InvalidOperationException("短版批次季集不符，不能绑定。");
  var intake=Intakes().SingleOrDefault(x=>x.RenderId==job.Id||string.Equals(x.Output,job.Output,StringComparison.OrdinalIgnoreCase));
  if(intake!=null&&(intake.State!="ready"||intake.RenderId!=job.Id||intake.Show!=job.Show||intake.Season!=season||
     intake.Episode!=episode||intake.Local!=job.Source||intake.Tail!=job.Tail||intake.Output!=job.Output||
     intake.Digest!=job.SourceHash||intake.TailHash!=job.TailHash||intake.Encoder!=job.Ffmpeg))
   throw new InvalidOperationException("接收来源、季集或成片证据不符");
  // Pin the provenance of new bindings. Historical rows have no fingerprint;
  // for those rows we still check evidence, linked intake and actual bytes.
  var bytes=JsonSerializer.SerializeToUtf8Bytes(new{job.Id,job.Show,job.Source,job.Tail,job.Output,job.SourceHash,job.TailHash,
    season,episode,digest,Intake= intake?.Id,intakeSite=intake?.Site,origin=intake?.Source});
  var fingerprint=Convert.ToHexString(SHA256.HashData(bytes));
  using var prior=Cmd("SELECT fingerprint FROM sample_delivery_proof WHERE render_id=$0",job.Id);
  if(prior.ExecuteScalar() is string saved&&saved!=fingerprint)throw new InvalidOperationException("绑定后来源或季集已变化");
  return fingerprint;
 }
 static FileStream OpenDelivery(RenderJob job)=>new(job.Output,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
 public void BindDelivery(long id,int season,int episode,long? expectedGeneration=null,CancellationToken token=default){
  token.ThrowIfCancellationRequested();
  if(expectedGeneration is {} expected&&Control()!=("simulation",expected))throw new OperationCanceledException();
  if(season<1||episode<1)throw new ArgumentException("季、集必须为正整数");
  InitDeliveries();
  try{
   var job=RenderJobs().Single(x=>x.Id==id);
   var digest=EvidenceFor(job).OutputHash;
   // Hash outside the write transaction. Retain the read handle through commit.
   using var file=OpenDelivery(job);
   if(file.Length==0||Convert.ToHexString(SHA256.HashData(file))!=digest)throw new InvalidOperationException("成片内容与证据不符");
   Atomic(()=>{
    token.ThrowIfCancellationRequested();
    if(expectedGeneration is {} g&&Control()!=("simulation",g))throw new OperationCanceledException();
    if(RenderJobs().Single(x=>x.Id==id)!=job)throw new InvalidOperationException("校验期间任务已变化");
    var proof=DeliveryProof(job,season,episode,digest);
    if(!AllowIntakeSubmission(id))throw new InvalidOperationException("接收任务季集或证据不符");
    if(IsReviewBlocked(job.Show,season,episode))throw new InvalidOperationException("审核已剔除");
    var existing=Deliveries().FirstOrDefault(x=>x.RenderId==id||x.Hash==digest||
        (x.Show==job.Show&&x.Season==season&&x.Episode==episode));
    if(existing!=null){
     if(existing.RenderId==id&&existing.Show==job.Show&&existing.Season==season&&existing.Episode==episode&&existing.Hash==digest)return false;
     throw new InvalidOperationException("成片、任务或该季集已有其他绑定");
    }
    Exec("INSERT INTO sample_delivery(render_id,show_id,season,episode,digest) VALUES($0,$1,$2,$3,$4)",id,job.Show,season,episode,digest);
    Exec("INSERT INTO sample_delivery_proof VALUES($0,$1)",id,proof);
    Event("SAMPLE_BOUND",$"{id} S{season}E{episode}");
    return true;
   });
  }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
   throw new InvalidOperationException("成片不可读或路径无效，请核对后再绑定",ex);
  }
 }
 public List<Delivery> Deliveries()=>DeliveryProjection(false);
 // History and desk reads must not inspect intake paths, tail files or storage.
 List<Delivery> DeliveryProjection(bool historyOnly){
  InitDeliveries();
  var result=new List<Delivery>();
  using(var cmd=Cmd("SELECT render_id,show_id,season,episode,digest,result FROM sample_delivery ORDER BY render_id"))
  using(var r=cmd.ExecuteReader())while(r.Read())result.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetString(4),r.GetString(5),"",0));
  if(result.Count==0)return result;
  var submissions=Submissions().Where(x=>x.Account==SampleAccount).ToDictionary(x=>(x.Show,x.Season,x.Episode,x.Version));
  if(historyOnly)return result.Select(d=>{
   submissions.TryGetValue((d.Show,d.Season,d.Episode,d.Hash),out var row);
   var state=d.State!=""?d.State:row?.State switch{
     "accepted"=>"待回读","intent"=>"已记意图","unknown"=>"待查证","retry_ready"=>"可重试",
     "rejected"=>"已拒绝","throttled"=>"额度限制",null=>"已绑定",_=>"待核实"};
   return d with{State=state,Attempt=row?.Attempt??"",Aid=row?.Aid??0};
  }).ToList();
  var held=QuotaFor(SampleAccount)!=null;
  var rechecks=PendingReadbacks();
  var now=DateTimeOffset.UtcNow;
  var staged=IsTransferOnly()?Transfers().Where(t=>t.State=="已传完").Select(t=>t.RenderId).ToHashSet():null;
  var shows=Shows().ToDictionary(x=>x.Id);
  var ambiguous=Intakes().Where(x=>x.RenderId>0).GroupBy(x=>x.RenderId).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
  return result.Select(d=>{
   submissions.TryGetValue((d.Show,d.Season,d.Episode,d.Hash),out var row);
   var state=d.State;
   if(state==""){
    if(row!=null&&row.State is not ("accepted" or "retry_ready"))state=row.State;
    else if(row?.State=="accepted")state=rechecks.GetValueOrDefault(row.Attempt)?.NextCheck>now?"回读退避":"待回读";
    else if(IsReviewBlocked(d.Show,d.Season,d.Episode))state="审核剔除";
    else if(!shows.TryGetValue(d.Show,out var p)||!new Permissions(p.Tracking,p.Download,p.Upload).CanUpload)state="等待授权";
    else if(!CanRunScope("upload",d.Show))state="已暂停";
    else if(ambiguous.Contains(d.RenderId)||!AllowIntakeSubmission(d.RenderId))state="缺集证据待复核";
    else if(staged?.Contains(d.RenderId)==true)state="已传完待提交";
    else state=held?"额度待校验":row==null?"待模拟提交":"限额后重试";
   }
   return d with{State=state,Attempt=row?.Attempt??"",Aid=row?.Aid??0};
  }).ToList();
 }
 public async Task ProcessDelivery(IOfflinePlatform platform,CancellationToken token,long? expectedGeneration=null){
  var (intent,generation)=Control();
  if(intent!="simulation"||expectedGeneration!=null&&generation!=expectedGeneration)return;
  token.ThrowIfCancellationRequested();
  NormalizePriority(generation);
  var (plan,review)=NextAccountWork(Dispatch());
  if(plan==null)return;
  if(plan.Stage is "模拟修订" or "修订回读"){await ExecuteRevision(plan,generation,token);return;}
  if(review!=null){await CheckReviewReceipt(plan,review,generation,platform,token);return;}
  var d=Deliveries().FirstOrDefault(x=>x.RenderId==plan.TaskId&&x.State==plan.Reason);
  if(d==null)return;
  void Finish(string result)=>Atomic(()=>{
   if(Control()!=("simulation",generation))return false;
   Exec("UPDATE sample_delivery SET result=$0 WHERE render_id=$1 AND result=''",result,d.RenderId);

   Event("SAMPLE_RESULT",d.RenderId+" "+result);return true;
  });
  try{
   SubmissionRow row;
   if(d.State=="待回读"){
    // Do not reopen files or initiate a new submission for an accepted receipt.
    row=Submissions().Single(x=>x.Account==SampleAccount&&x.Attempt==d.Attempt&&x.Aid==d.Aid&&
      x.Show==d.Show&&x.Season==d.Season&&x.Episode==d.Episode&&x.Version==d.Hash&&x.State=="accepted");
   }else{
    var job=RenderJobs().SingleOrDefault(x=>x.Id==d.RenderId)??throw new InvalidDataException("交付任务缺失");
    void ValidateBinding(){
     if(!Deliveries().Contains(d))throw new OperationCanceledException();
     if(job.Show!=d.Show||!RenderJobs().Contains(job))throw new InvalidDataException("交付任务已变化");
     try{DeliveryProof(job,d.Season,d.Episode,d.Hash);}
     catch(InvalidOperationException e){throw new InvalidDataException("交付证据不符",e);}
    }
    ValidateBinding();
    using var input=OpenDelivery(job);
    if(input.Length==0||Convert.ToHexString(await SHA256.HashDataAsync(input,token))!=d.Hash){
     InitTransfers();
     Exec("INSERT OR REPLACE INTO sample_transfer VALUES($0,$1,0,$2,0,0,$3)",d.RenderId,"校验失败",input.Length,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
     Finish("成片证据不符");return;
    }
    input.Position=0;
    ValidateBinding();
    if(!await TransferSample(d,input,generation,token)){Finish("成片证据不符");return;}
    if(IsTransferOnly()||!AllowIntakeSubmission(d.RenderId))return;
    ValidateBinding();
    row=await new SubmissionCoordinator(this,platform).Execute(SampleAccount,d.Show,d.Season,d.Episode,d.Hash,generation,token);
   }
   if(row.State!="accepted"||Control()!=("simulation",generation))return;
   await ReadBackOnly(platform,d,row,generation,token);
  }catch(InvalidOperationException) when(Control().Generation!=generation||!CanRunScope("upload",d.Show)||IsTransferOnly()||QuotaFor(SampleAccount)!=null){}
   catch(OperationCanceledException) when(!token.IsCancellationRequested){}
   catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException){
    if(!Submissions().Any(x=>x.Account==SampleAccount&&x.Show==d.Show&&x.Season==d.Season&&x.Episode==d.Episode&&
        x.Version==d.Hash&&x.State is "intent" or "unknown" or "accepted"))Finish("需核实："+e.GetType().Name);
   }
 }
}
