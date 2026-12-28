using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal const string LegacyChapterFailure="验片未通过：需要 MP4、单路 8 位 H.264 视频与单路 AAC 音频。";
    // Only a Worker with no ordinary claim runs this check. No ffprobe or
    // hashing under the dispatcher write transaction, or during UI previews.
    sealed class ChapterCandidates(string database,long generation,long[] ids){
        internal readonly string Database=database;
        internal readonly long Generation=generation;
        internal readonly long[] Ids=ids;
        internal readonly System.Collections.Concurrent.ConcurrentDictionary<long,byte> Checked=new();
        internal long NextCheck;
    }
    // This version cannot emit the old error. Cache even the empty result
    // across WorkerPoll connection resets. Every claim still reads the row.
    static ChapterCandidates? chapterCandidates;
    internal async Task<RenderJob?> TryClaimLegacyChapterAsync(long? expectedGeneration,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var control=Control();
        if(control.Intent!="simulation"||expectedGeneration!=null&&control.Generation!=expectedGeneration||
           !MainLibrary)return null;
        var candidates=Volatile.Read(ref chapterCandidates);
        if(candidates==null||candidates.Generation!=control.Generation||candidates.Database!=db.DataSource){
            var ids=new List<long>();
            if(MigrationTable("render_jobs")&&MigrationTable("local_intake")){
                using var q=Cmd("""
                    SELECT id FROM render_jobs WHERE state='needs_review' AND evidence='' AND error=$0
                    AND generation>0 AND generation<$1 ORDER BY id
                    """,LegacyChapterFailure,control.Generation);
                using var rows=q.ExecuteReader();
                while(rows.Read())ids.Add(rows.GetInt64(0));
            }
            Volatile.Write(ref chapterCandidates,candidates=new(db.DataSource,control.Generation,ids.ToArray()));
        }
        if(candidates.Ids.Length==candidates.Checked.Count||
           Environment.TickCount64<Volatile.Read(ref candidates.NextCheck)||Dispatch().Mode!=WorkMode.Prepare)return null;
        using(var running=Cmd("SELECT 1 FROM render_jobs WHERE state='running' LIMIT 1"))
            if(running.ExecuteScalar()!=null)return null;
        bool Used(long id){
            if(!MigrationTable("legacy_chapter_retry"))return false;
            using var q=Cmd("SELECT 1 FROM legacy_chapter_retry WHERE job=$0",id);
            return q.ExecuteScalar()!=null;
        }
        foreach(long id in candidates.Ids){
            ct.ThrowIfCancellationRequested();
            if(candidates.Checked.ContainsKey(id))continue;
            try{
                if(ReadRenderJobs(id).SingleOrDefault() is not {State:"needs_review",Error:LegacyChapterFailure,
                    Evidence:"",Generation:>0} job||job.Generation>=control.Generation||Used(id)){
                    candidates.Checked.TryAdd(id,0);
                    continue;
                }
                IntakeJob? Allowed(){
                    if(Control()!=control||Dispatch().Mode!=WorkMode.Prepare||RenderProtection(job)!=null||
                       !CanRunScope("preparation",job.Show)||!AllowIntakeRender(job.Id,job.Show)||
                       ConfiguredEncoder()!=job.Ffmpeg||!EnvironmentCheck.Pair(job.Ffmpeg)||
                       job.Ffprobe!=Path.Combine(Path.GetDirectoryName(job.Ffmpeg)!,"ffprobe.exe")||
                       !File.Exists(job.Source)||!File.Exists(job.Tail)||Path.Exists(job.Output))return null;
                    var links=Intakes();
                    if(links.Where(i=>i.RenderId==id||string.Equals(i.Output,job.Output,StringComparison.OrdinalIgnoreCase))
                       .ToArray() is not [{State:"ready",Bind:false,Size:>0} link]||
                       link.RenderId!=id||link.Show!=job.Show||link.Local!=job.Source||link.Output!=job.Output||
                       link.Tail!=job.Tail||link.Encoder!=job.Ffmpeg||link.Digest!=job.SourceHash||
                       link.TailHash!=job.TailHash||IntakeRoot(link)==null||ReadArrival(link.Id)==null||
                       links.Any(i=>i.Id!=link.Id&&i.Show==link.Show&&i.Season==link.Season&&i.Episode==link.Episode))
                        return null;
                    return link;
                }
                if(Allowed() is not {} intake)continue;
                // At most one expensive diagnosis per job per run, even on
                // damaged input or a probe timeout. A pause before this point
                // does not consume the diagnosis.
                if(!candidates.Checked.TryAdd(id,0))continue;
                MediaEngine.ValidateOutput(job.Source,job.Tail,job.Output);
                MediaEngine.RejectLinks(job.Ffprobe);
                using var source=File.OpenRead(job.Source);
                using var tail=File.OpenRead(job.Tail);
                if(source.Length!=intake.Size||!PartIsLocal(source)||
                   await CheckRenderOrigin(job,ct).ConfigureAwait(false)==null)continue;
                await MediaEngine.CheckSourceIdentity(job.Source,ct).ConfigureAwait(false);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var chapters=JsonDocument.Parse(await MediaEngine.Run(job.Ffprobe,[
                    "-v","error","-protocol_whitelist","file","-show_chapters","-show_entries","chapter=id",
                    "-of","json",job.Source],timeout.Token).ConfigureAwait(false));
                if(!chapters.RootElement.TryGetProperty("chapters",out var list)||list.ValueKind!=JsonValueKind.Array||
                   list.GetArrayLength()==0||!list.EnumerateArray().All(c=>c.TryGetProperty("id",out var value)&&
                    value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out _)))continue;
                if(Convert.ToHexString(await SHA256.HashDataAsync(source,ct).ConfigureAwait(false))!=job.SourceHash||
                   Convert.ToHexString(await SHA256.HashDataAsync(tail,ct).ConfigureAwait(false))!=job.TailHash)continue;
                return Atomic<RenderJob?>(()=>{
                    ct.ThrowIfCancellationRequested();
                    if(ReadRenderJobs(id).SingleOrDefault()!=job||Allowed()!=intake||Used(id)||
                       RenderBlock(Dispatch(),DateTimeOffset.UtcNow)!=null||
                       RenderPlan(Dispatch(),DateTimeOffset.UtcNow).Any(p=>p.Reason=="可领取")){
                        candidates.Checked.TryRemove(id,out _);
                        return null;
                    }
                    MediaEngine.ValidateOutput(job.Source,job.Tail,job.Output);
                    ct.ThrowIfCancellationRequested();
                    Exec("CREATE TABLE IF NOT EXISTS legacy_chapter_retry(job INTEGER PRIMARY KEY,generation INTEGER NOT NULL)");
                    Exec("INSERT INTO legacy_chapter_retry(job,generation) VALUES($0,$1)",id,control.Generation);
                    Exec("UPDATE render_jobs SET state='running',generation=$0,error='' WHERE id=$1",control.Generation,id);
                    Event("RENDER_CHAPTER_RETRY",$"{id} · 本机接收 S{intake.Season} E{intake.Episode} · 原片含章节，旧版验片失败重试一次");
                    Event("RENDER_CLAIMED",$"{id} 本机接收 S{intake.Season} E{intake.Episode} 章节兼容");
                    return job with{State="running",Generation=control.Generation,Error=""};
                });
            }catch(Exception e)when(!ct.IsCancellationRequested&&e is IOException or UnauthorizedAccessException or
                InvalidDataException or ArgumentException or InvalidOperationException or JsonException or
                System.ComponentModel.Win32Exception or OperationCanceledException or TimeoutException){
                // Unverified input remains untouched and cannot stop other shows.
            }
        }
        // Permission changes, manual locks and existing outputs can be
        // temporary. Revisit them slowly, not at the Worker's 800 ms tick.
        Volatile.Write(ref candidates.NextCheck,Environment.TickCount64+60_000);
        return null;
    }
}
