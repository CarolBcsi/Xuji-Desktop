# src/Xuji.Core/RenderQueue.cs

- RenderJob · class · L3-L3 — public sealed record RenderJob(long Id,string Show,string Source,string Tail,string Output,string Ffmpeg,string Ffprobe,string SourceHash,string TailHash,string State,long Generation,string Evidence,string Error);
- Store · class · L4-L93 — public sealed partial class Store
- InitRenderQueue · method · L5-L5 — void InitRenderQueue()=>Exec("CREATE TABLE IF NOT EXISTS render_jobs(id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,source TEXT NOT NULL,tail TEXT NOT NULL,output TEXT NOT NULL COLLATE NOCASE UNIQUE,ffmpeg TEXT NOT NULL,ffprobe TEXT NOT NULL,source_hash TEXT NOT NULL,tail_hash TEXT NOT NULL,state TEXT NOT NULL,generation INTEGER NOT NULL,evidence TEXT NOT NULL DEFAULT '',error TEXT NOT NULL DEFAULT '');");
- RenderJobs · method · L6-L6 — public List<RenderJob> RenderJobs(){InitRenderQueue();var rows=new List<RenderJob>();using var c=Cmd("SELECT * FROM render_jobs ORDER BY id");using var r=c.ExecuteReader();while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetInt64(10),r.GetString(11),r.GetString(12)));return rows;}
- EnqueueRender · method · L7-L40 — public long EnqueueRender(string show,string source,string tail,string output,string ffmpeg,string ffprobe)
- RenderStillAllowed · method · L41-L41 — public bool RenderStillAllowed(RenderJob job)=>RenderProtection(job)==null&&Control().Generation==job.Generation&&CanRunScope("preparation",job.Show)&&AllowIntakeRender(job.Id,job.Show)&&RenderJobs().Any(x=>x.Id==job.Id&&x.State=="running"&&x.Error!="CANCEL_REQUESTED");
- FinishRender · method · L42-L44 — public void FinishRender(RenderJob job,RenderEvidence? evidence,string error){InitRenderQueue();Atomic(()=>{var current=RenderJobs().Single(x=>x.Id==job.Id);
- CancelRenderJob · method · L45-L45 — public void CancelRenderJob(long id){InitRenderQueue();Atomic(()=>{Exec("UPDATE render_jobs SET state=CASE WHEN state='queued' THEN 'cancelled' ELSE state END,error='CANCEL_REQUESTED' WHERE id=$0 AND state IN ('queued','running')",id);Event("RENDER_CANCEL_REQUEST",id.ToString());return true;});}
- CancelRenderJob · method · L46-L58 — public bool CancelRenderJob(long id,long expectedGeneration,string expectedState)
- CheckRenderOrigin · method · L60-L70 — internal async Task<string?> CheckRenderOrigin(RenderJob job,CancellationToken token)
- RetryRenderJob · method · L71-L71 — public void RetryRenderJob(long id)=>RetryRenderJobCore(id,null);
- RetryRenderJob · method · L72-L80 — public bool RetryRenderJob(long id,long expectedGeneration,string expectedState)
- RetryRenderJobCore · method · L81-L88 — void RetryRenderJobCore(long id,RenderJob? expected)
- EnsureMediaFixture · method · L89-L89 — public string EnsureMediaFixture(){const string id="__xuji_media_fixture__";return Atomic(()=>{var existing=Shows().SingleOrDefault(x=>x.Id==id);if(existing!=null&&existing.Site!="自制样片（仅离线）")throw new InvalidOperationException("夹具ID冲突");Exec("INSERT OR IGNORE INTO shows VALUES($0,'自制样片（仅离线）','自制样片',1,1,0,'{}','')",id);return id;});}
- IsDiagnosticRender · method · L90-L91 — internal bool IsDiagnosticRender(RenderJob job)=>job.Show=="__xuji_media_fixture__"&&
- RecoverInterruptedRenders · method · L92-L92 — public void RecoverInterruptedRenders(){InitRenderQueue();Atomic(()=>{Exec("UPDATE render_jobs SET state='needs_review',error='WORKER_INTERRUPTED' WHERE state='running'");return true;});}
- RenderQueueRunner · class · L94-L136 — public static class RenderQueueRunner
- RunOne · method · L95-L135 — public static async Task<bool> RunOne(string database,CancellationToken cancellation,long? expectedGeneration=null)
