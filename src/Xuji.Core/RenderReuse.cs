using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;

public sealed partial class Store {
    // Recipe semantics, not application release number. Bump on a change in
    // timeline construction or encoder options that invalidates prior outputs.
    public const string ShortRecipeVersion="short-avc-aac/v1";

    void InitRenderProtection()=>Exec("""
        CREATE TABLE IF NOT EXISTS render_locks(
            job INTEGER PRIMARY KEY REFERENCES render_jobs(id),created TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS render_completion(
            job INTEGER PRIMARY KEY REFERENCES render_jobs(id),version TEXT NOT NULL,stamp TEXT NOT NULL);
        """);

    public bool RenderLocked(long id){
        if(!MigrationTable("render_locks"))return false;
        using var q=Cmd("SELECT 1 FROM render_locks WHERE job=$0",id);
        return q.ExecuteScalar()!=null;
    }
    public void SetRenderLock(RenderJob snapshot,bool locked)=>Atomic(()=>{
        if(!RenderJobs().Contains(snapshot))throw new InvalidOperationException("任务状态已变化，请关闭详情并重新选择。");
        if(RenderLocked(snapshot.Id)==locked)return false;
        InitRenderProtection();
        if(locked){
            Exec("INSERT INTO render_locks VALUES($0,$1)",snapshot.Id,DateTimeOffset.UtcNow.ToString("O"));
            // A quick unlock must not undo a cancellation seen by the Worker.
            Exec("UPDATE render_jobs SET error='CANCEL_REQUESTED' WHERE id=$0 AND state='running'",snapshot.Id);
        }else Exec("DELETE FROM render_locks WHERE job=$0",snapshot.Id);
        Event(locked?"RENDER_LOCK":"RENDER_UNLOCK",snapshot.Id.ToString());
        return true;
    });
    internal string? RenderProtection(RenderJob job){
        if(RenderExcluded(job))return "审核剔除";
        if(TimelineHold(job) is {} hold)return hold;
        if(RenderLocked(job.Id))return "人工锁定";
        if(MigrationTable("sample_delivery")){
            using var q=Cmd("SELECT 1 FROM sample_delivery WHERE render_id=$0",job.Id);
            if(q.ExecuteScalar()!=null)return "已有交付记录，不再渲染";
        }
        if(MigrationTable("render_completion")){
            using var q=Cmd("SELECT 1 FROM render_completion WHERE job=$0",job.Id);
            if(q.ExecuteScalar()!=null)return "已有完成凭据，须人工核实";
        }
        return null;
    }
    string CompletionStamp(RenderJob job){
        var prefs=PreferencesForRender(job.Id);
        var origin=Intakes().Where(x=>x.RenderId==job.Id).Select(x=>new{x.Id,x.Site,x.Show,x.Season,x.Episode,x.Source,x.Tail,x.Local,x.Output,x.Encoder,x.Digest,x.TailHash}).ToArray();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            ShortRecipeVersion=prefs.Timeline.Version(),job.Id,job.Show,job.Source,job.Tail,job.Output,job.Ffmpeg,job.Ffprobe,
            job.SourceHash,job.TailHash,job.Evidence,prefs,origin,batch=ShortBatchItem(job.Id)
        })));
    }
    void RecordRenderCompletion(RenderJob job){
        InitRenderProtection();
        Exec("INSERT INTO render_completion VALUES($0,$1,$2)",job.Id,PreferencesForRender(job.Id).Timeline.Version(),CompletionStamp(job));
    }
    void MatchRecipe(RenderJob job){
        var frozen=PreferencesForRender(job.Id);
        if(TimelineHold(job) is {} hold)throw new InvalidOperationException(hold);
        if(frozen!=(GetRenderPreferences() with{Timeline=frozen.Timeline}))throw new InvalidOperationException("新任务配方与已出片配方不同，请另选输出。");
        using(var q=Cmd("SELECT 1 FROM render_job_preferences WHERE job_id=$0",job.Id))
            if(q.ExecuteScalar()==null)throw new InvalidOperationException("旧任务没有冻结配方，不复用。");
        if(MigrationTable("render_completion")){
            using var q=Cmd("SELECT stamp FROM render_completion WHERE job=$0 AND version=$1",job.Id,frozen.Timeline.Version());
            if(q.ExecuteScalar() is string stamp&&stamp==CompletionStamp(job))return;
        }
        throw new InvalidOperationException("缺少同版本完成凭据，或来源、配方、成片记录发生变化，不能复用。");
    }
    // Keep all three files pinned through the final database comparison. Never
    // hash large media while holding a SQLite write lock.
    public async Task VerifyRenderReuse(RenderJob job,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var proof=EvidenceFor(job);
        MatchRecipe(job);
        var prefs=PreferencesForRender(job.Id);
        if(proof.Route!=prefs.Route||proof.Timeline!=prefs.Timeline||proof.Factor!=prefs.Factor||proof.Media is not {VideoCodec:"h264",AudioCodec:"aac",PixelFormat:"yuv420p"}||
            !(prefs.Route==RenderRoute.Nvenc&&(proof.Recipe==NvencPipeline.Recipe||
                prefs.PreferCopy&&proof.Recipe==NvencPipeline.CopyRecipe)||
              prefs.Route!=RenderRoute.Nvenc&&proof.Recipe=="标准化软编"||
              prefs.Route==RenderRoute.Resolve&&proof.Recipe=="Resolve 适配器出片"||
              prefs.Route==RenderRoute.Vulkan&&proof.Recipe=="Vulkan 解码 · x264 软编"||
              prefs.Route==RenderRoute.Standard&&prefs.PreferCopy&&proof.Recipe is "快速拼接（正片流拷贝）" or "快速校验未通过，回退标准化软编"))
            throw new InvalidOperationException("成片规格与冻结配方不一致。");
        IntakePath(job.Source);IntakePath(job.Tail);IntakePath(job.Output);
        await MediaEngine.CheckSourceIdentity(job.Source,token).ConfigureAwait(false);
        var workspace=await CheckRenderOrigin(job,token).ConfigureAwait(false);
        using var source=File.OpenRead(job.Source);
        using var tail=File.OpenRead(job.Tail);
        using var output=OpenDelivery(job);
        MediaInfo? programme=null;
        if(workspace!=null||!IsDiagnosticRender(job)){
            ProgrammeQuality.Require(proof.Media.Width,proof.Media.Height);
            var probe=Path.Combine(Path.GetDirectoryName(job.Ffmpeg)!,"ffprobe.exe");
            programme=await new MediaEngine(job.Ffmpeg,probe).Probe(job.Source,token).ConfigureAwait(false);
            ProgrammeQuality.Require(programme.Width,programme.Height);
            await ProgrammeQuality.RequireFileAsync(job.Output,job.Ffmpeg,token).ConfigureAwait(false);
        }
        async Task Match(FileStream stream,string expected,string name){
            if(stream.Length==0||Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false))!=expected)
                throw new InvalidOperationException(name+"指纹与完成时不同，不能复用。");
        }
        await Match(source,job.SourceHash,"源文件").ConfigureAwait(false);
        if(programme!=null)await ProgrammeAdGuard.RequirePinned(source,job.Ffmpeg,programme,job.SourceHash,token).ConfigureAwait(false);
        await Match(tail,job.TailHash,"尾段").ConfigureAwait(false);
        await Match(output,proof.OutputHash,"成片").ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        ReadHome(()=>{
            if(!RenderJobs().Contains(job))throw new InvalidOperationException("核对期间任务已变化。");
            MatchRecipe(job);
        });
    }
}
