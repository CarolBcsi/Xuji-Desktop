#if STUDIO
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    sealed record PreviewRecord(int Subject,int Episode,string Digest,string Title,string Caption,string Description,
        double Seconds,double RawSeconds,string Cover,byte[] Jpeg);
    static string PreviewFile(string folder,int episode)=>Path.Combine(folder,$"preview-E{episode}.json");
    static async Task Preview(string folder,string path,int subject,long uid,string ffmpeg,CreatorDirectory previous,CancellationToken ct){
        using var db=new Store(path);
        Require(db.Control().Intent=="stopped"&&db.NativePosts(uid).Length==0,"已有投稿或队列在运行");
        var show=db.Shows().Single();
        var target=db.UnboundSeasons().Single();
        Require(target.Subject==subject&&target.Show==show.Id,"番季不符");
        target.CheckDirectory(previous);
        var verified=await JapanSeason.VerifyAsync(subject,ct);
        Require(verified.IsJapan&&verified.Title==show.Site,"产地或标题不符");
        var candidates=new[]{db.FirstSeasonItem(show.Id,uid,ct),db.FirstSeasonItem(show.Id,uid,ct,true)};
        Require(candidates[0]?.Episode==2&&candidates[1]?.Episode==1,"请先接收两集并完成出片");
        var info=await BangumiSynopsis.SeasonAsync(subject,ct);
        Require(info.Length>0,"未核实合集简介");
        var poster=SeasonCreationWindow.Prepare(await BangumiCover.DownloadAsync(subject,ct)).Bytes;
        await File.WriteAllBytesAsync(Path.Combine(folder,"season.jpg"),poster,ct);
        Log($"合集 {target.Title} · Bangumi 简介 {info.Length} 字 · 封面 {poster.Length} 字节");
        var engine=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        foreach(var row in candidates){
            var item=row!;
            Require(item.Fresh is {} match&&match.Subject==subject&&match.Verify(ct)&&
                NativeCreator.FirstSeasonTarget(previous,target,item)==null,"原片或成片凭据未通过");
            var job=db.Intakes().Single(j=>j.Episode==item.Episode);
            var probe=await engine.Probe(job.Local,ct);
            var render=JsonSerializer.Deserialize<RenderEvidence>(db.RenderJobs().Single(x=>x.Id==job.RenderId).Evidence)!;
            Require(render.Route==RenderRoute.Nvenc&&render.Media.Duration>=probe.Duration&&
                render.Output==item.File&&probe.Audio,"显卡成片或时长不符");
            var description=await BangumiSynopsis.EpisodeAsync(subject,item.Episode,ct);
            var frames=await VideoCoverFrames.SampleAsync(ffmpeg,item.File,ct,programmeSeconds:probe.Duration);
            for(int i=0;i<frames.Length;i++){
                Require(frames[i].Seconds<probe.Duration,"误取片尾");
                await File.WriteAllBytesAsync(Path.Combine(folder,$"E{item.Episode}-{i+1}.jpg"),frames[i].Jpeg,ct);
            }
            var chosen=frames[0];
            var review=new PreviewRecord(subject,item.Episode,item.Fresh!.Digest,item.Title,item.Fresh.Caption,description,
                chosen.Seconds,probe.Duration,"E"+item.Episode+"-1.jpg",chosen.Jpeg);
            await File.WriteAllTextAsync(PreviewFile(folder,item.Episode),JsonSerializer.Serialize(review),ct);
            Log($"{item.Title} · {new FileInfo(item.File).Length} 字节 · 原件 {probe.Duration:F3}s · 成片 {render.Media.Duration:F3}s · 简介 {description.Length} 字 · {frames.Length} 张正片候选 · 首选 {chosen.Seconds:F1}s");
        }
        Log("PASS 未调用账号提交，当前仅本地预览。");
    }
}
#endif
