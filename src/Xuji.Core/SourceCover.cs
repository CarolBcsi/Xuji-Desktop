using System.Globalization;
using System.Security.Cryptography;

namespace Xuji.Core;

public sealed partial class Store {
    sealed record CoverOrigin(RenderJob Job,IntakeJob Intake,string Proof,string OutputHash,string Encoder,string Probe);

    static void CoverLocalPath(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':')||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("候选封面只使用本机固定磁盘上的素材与工具。");
        var parts=new Stack<string>();
        for(string? p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))parts.Push(p);
        foreach(var part in parts)
            if((File.GetAttributes(part)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("封面路径不能包含链接或重解析点。");
    }

    CoverOrigin ReadCoverOrigin(long renderId,int season,int episode){
        var job=RenderJobs().SingleOrDefault(x=>x.Id==renderId);
        if(job==null||job.State!="completed")throw new InvalidOperationException("仅能从已完成出片的接收任务提取封面。");
        var linked=Intakes().Where(x=>x.RenderId==renderId||string.Equals(x.Output,job.Output,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(linked.Length!=1)throw new InvalidOperationException("缺少唯一的本机接收记录，请核实来源。");
        var item=linked[0];
        if(item.State!="ready"||item.Show!=job.Show||item.RenderId!=renderId||item.Season!=season||item.Episode!=episode||
            item.Local!=job.Source||item.Output!=job.Output||item.Digest!=job.SourceHash||item.Size<=0)
            throw new InvalidOperationException("接收记录与目标番季、集号或源文件不一致。");
        using(var q=Cmd("SELECT 1 FROM discovery WHERE site=$0 AND id=$1 AND season=$2 AND bound=1",item.Site,item.Show,season))
            if(q.ExecuteScalar()==null||!Shows().Any(s=>s.Id==job.Show)||IsShowRemoved(job.Show))
                throw new InvalidOperationException("未找到该站点核准的对应番剧和季度。");

        // Only the accepted local copy is opened. Never fall back to the upstream source or the tail.
        if(IntakeRoot(item)==null)
            throw new InvalidDataException("来源不在本机接收任务的独立目录中。");
        CoverLocalPath(item.Local);CoverLocalPath(item.Output);
        var encoder=ConfiguredEncoder();
        if(encoder==null||!string.Equals(encoder,job.Ffmpeg,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请先指定与本次出片一致的 FFmpeg 和 ffprobe。");
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        CoverLocalPath(encoder);CoverLocalPath(probe);
        if(!EnvironmentCheck.Pair(encoder)||!string.Equals(job.Ffprobe,probe,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("媒体工具与出片记录不一致。");
        var hash=EvidenceFor(job).OutputHash;
        return new(job,item,DeliveryProof(job,season,episode,hash),hash,encoder,probe);
    }

    public async Task<(string Path,SeasonRepairMedia Media)> PrepareSeasonCover(long renderId,int season,int episode,CancellationToken token=default){
        var generation=Control();
        var path=await CreateSourceCover(renderId,season,episode,token);
        token.ThrowIfCancellationRequested();
        CoverLocalPath(path);
        await using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length is <=0 or >10485760)throw new InvalidDataException("候选封面大小异常。");
        var bytes=new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes,token);
        var hash=Convert.ToHexString(SHA256.HashData(bytes));
        var origin=ReadCoverOrigin(renderId,season,episode);
        using var query=Cmd("SELECT sha256 FROM source_cover_candidate WHERE render_id=$0 AND proof=$1",renderId,origin.Proof);
        if(query.ExecuteScalar() as string!=hash||generation!=Control())throw new InvalidOperationException("候选封面证据变更。");
        var media=new SeasonRepairMedia(origin.Job.Show,season,episode,1280,720,bytes,hash){
            VerifiedJpeg=(origin.Job.Show,season,episode,hash)};
        if(!media.Valid)throw new InvalidDataException("候选封面验证失败。");
        token.ThrowIfCancellationRequested();
        return (path,media);
    }
    public async Task<string> CreateSourceCover(long renderId,int season,int episode,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        if(renderId<=0||season is <1 or >9999||episode is <1 or >99999)
            throw new ArgumentException("请先选择成片并填写正确的季号和集号。");
        var home=Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!;
        CoverLocalPath(home);
        InitDiscovery();InitDeliveries();
        Exec("""
            CREATE TABLE IF NOT EXISTS source_cover_candidate(
                render_id INTEGER PRIMARY KEY,proof TEXT NOT NULL,sha256 TEXT NOT NULL);
            """);
        var before=Control();
        var origin=ReadCoverOrigin(renderId,season,episode);
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(Control()!=before||ReadCoverOrigin(renderId,season,episode)!=origin)
                throw new InvalidOperationException("任务、素材绑定或运行代次已改变，请重新核实。");
        }

        await using var source=new FileStream(origin.Job.Source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        await using var result=OpenDelivery(origin.Job);
        if(source.Length!=origin.Intake.Size||Convert.ToHexString(await SHA256.HashDataAsync(source,token))!=origin.Job.SourceHash)
            throw new InvalidDataException("已接收的正片发生变化，请重新核实。");
        if(result.Length==0||Convert.ToHexString(await SHA256.HashDataAsync(result,token))!=origin.OutputHash)
            throw new InvalidDataException("成片与完成证据不符，已停止提取。");
        Guard();

        var directory=Path.Combine(home,"source-cover-candidates");
        Directory.CreateDirectory(directory);CoverLocalPath(directory);
        var destination=Path.Combine(directory,$"render-{renderId}-{origin.Proof}.jpg");
        string? recorded=null;
        using(var cmd=Cmd("SELECT proof,sha256 FROM source_cover_candidate WHERE render_id=$0",renderId))
        using(var reader=cmd.ExecuteReader())if(reader.Read()){
            if(reader.GetString(0)!=origin.Proof)throw new InvalidOperationException("历史封面来源与当前任务不一致。");
            recorded=reader.GetString(1);
        }
        if(recorded!=null){
            if(await PostCover.Verify(destination,origin.Encoder,token)!=recorded)
                throw new InvalidDataException("已生成的候选封面发生变化，不会覆盖。");
            Guard();
            return destination;
        }
        if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("候选封面已存在但没有匹配记录，不会覆盖。");
        var stage=Path.Combine(directory,Guid.NewGuid().ToString("N")+".partial.jpg");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try{
            var media=await new MediaEngine(origin.Encoder,origin.Probe).Probe(origin.Job.Source,timeout.Token);
            if(!media.Audio||media.Width<2||media.Height<2||media.Duration<=0||!double.IsFinite(media.Duration))
                throw new InvalidDataException("接收正片缺少有效视频、音频或时长。");
            Guard();
            var second=Math.Min(10,media.Duration/2).ToString("0.######",CultureInfo.InvariantCulture);
            await MediaEngine.Run(origin.Encoder,["-nostdin","-v","error","-n","-protocol_whitelist","file",
                "-f","mov","-ss",second,"-i",origin.Job.Source,"-map","0:V:0","-map_metadata","-1",
                "-an","-sn","-dn","-frames:v","1","-vf",
                "scale=1280:720:force_original_aspect_ratio=decrease,pad=1280:720:(ow-iw)/2:(oh-ih)/2:black,setsar=1",
                "-c:v","mjpeg","-q:v","3","-threads","1","-update","1",stage],timeout.Token);
            var digest=await PostCover.Verify(stage,origin.Encoder,timeout.Token);
            Atomic(()=>{
                Guard();
                timeout.Token.ThrowIfCancellationRequested();
                CoverLocalPath(directory);
                Exec("INSERT INTO source_cover_candidate VALUES($0,$1,$2)",renderId,origin.Proof,digest);
                Event("SOURCE_COVER",$"任务 {renderId} · S{season} E{episode} · 本机正片单帧候选 {digest[..12]}");
                File.Move(stage,destination,false);
                return true;
            });
            return destination;
        }catch(OperationCanceledException)when(!token.IsCancellationRequested){
            throw new IOException("正片探测或封面提取超时。");
        }finally{
            if(File.Exists(stage))File.Delete(stage);
        }
    }
}
