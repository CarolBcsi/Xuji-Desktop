using System.Security.Cryptography;
using Xuji.Core;

internal static partial class Program
{
    static async Task<ProgrammeAdReport> Rejected(Func<Task> run)
    {
        try { await run(); }
        catch (InvalidDataException ex) when (ex.Data["AdReport"] is ProgrammeAdReport report)
        { return report; }
        throw new InvalidOperationException("ad gate did not reject invalid material");
    }

    static async Task VerifyGate(string dir, (string File, MediaInfo Info) clean, (string File, MediaInfo Info) ad)
    {
        string hash = MediaEngine.Hash(clean.File), other = MediaEngine.Hash(ad.File);
        var alias = Path.Combine(dir, "alias.mp4");
        File.Copy(clean.File, alias);
        Task<ProgrammeAdReport> Clean(string file) =>
            ProgrammeAdGuard.RequireClean(file, FFmpeg, clean.Info, hash, default);
        var both = await Task.WhenAll(Clean(clean.File), Clean(alias));
        Require(both.Count(r => !r.Cached) == 1 && both.All(r => r.State == ProgrammeAdState.NoEvidence),
            "同一原片来自并行任务时只解码一次");
        using (var db = Store.OpenProgrammeCache(dir))
        {
            using var query = db.CreateCommand();
            query.CommandText = "SELECT count(*) FROM programme_ad_cache";
            Require((long)query.ExecuteScalar()! == 1, "跨任务复用真实摘要的 SQLite 记录");
            query.CommandText = "UPDATE programme_ad_cache SET checksum='corrupt'";
            query.ExecuteNonQuery();
        }
        string second = Path.Combine(dir, "second.mp4");
        File.Copy(clean.File, second);
        var repaired = await Clean(second);
        Require(!repaired.Cached && (await Clean(alias)).Cached, "旧记录校验失败只重查一次，然后复用");
        File.Copy(ad.File, alias, true);
        var changed = await Rejected(() => Clean(alias));
        Require(changed.State == ProgrammeAdState.Unknown && changed.Reason.Contains("指纹"),
            "调用方仍传旧 SHA 时核对实物而不复用干净记录");
        var rejected = await Rejected(() => ProgrammeAdGuard.RequireClean(alias, FFmpeg, ad.Info, other, default));
        var repeat = await Rejected(() => ProgrammeAdGuard.RequireClean(alias, FFmpeg, ad.Info, other, default));
        Require(rejected.State == ProgrammeAdState.Detected && repeat.Cached && repeat.Hits.SequenceEqual(rejected.Hits),
            "确定广告拦截这一项，重启或改名后保留时间点");
        foreach (var state in new[] { ProgrammeAdState.Suspected, ProgrammeAdState.Unknown })
        {
            using var hook = ProgrammeAdGuard.WithScanner((_, _, _, _, _, _) =>
                Task.FromResult(new ProgrammeAdReport(state, "离线注入", 0, [], TimeSpan.Zero)));
            Require((await Rejected(() => Clean(clean.File))).State == state, "不能把" + state + "当成未命中");
        }
        Require((await Clean(clean.File)).Cached, "测试注入隔离于原本的报告");
        var prev = ProgrammeAdCache.For(new string('D',64),12345,clean.Info);
        var v1 = prev with { Fingerprint = prev.Previous };
        v1.Put(repaired);
        Require(prev.Get(clean.Info) == null,"旧版未判断外文字幕，不能用旧阴性报告放行");
        v1.Put(repaired with { State=ProgrammeAdState.Detected, Hits=[new(0,"疑似","旧记录")] });
        Require(prev.Get(clean.Info) == null, "旧版阳性报告不能直接用于新版黑名单时间");
        prev.Put(repaired with { State=ProgrammeAdState.Detected, Hits=[new(0,"疑似推广","弱线索")] });
        Require(prev.Get(clean.Info) == null, "校验和正确但没有任何确证时间的阳性缓存仍须重查");
        prev.Put(repaired with { Samples=1 });
        Require(prev.Get(clean.Info) == null, "未覆盖整段的阴性结果不得复用");
        prev.Put(repaired with { Caption="非中文" });
        Require(prev.Get(clean.Info) is {Caption:"非中文",Cached:true},"外文证据可复用，不能按线路中文标签改写");
        prev.Put(repaired with { Caption="繁中" });
        Require(prev.Get(clean.Info) is { Caption:"繁中", Cached:true } &&
            ProgrammeAdCache.For(new string('D',64),12346,clean.Info).Get(clean.Info) == null,
            "同指纹和大小可复用实片字幕，更换文件长度不能沿用");

        string root = Directory.CreateDirectory(Path.Combine(dir, "input")).FullName;
        var raw = Path.Combine(root, "sample-original.mp4");
        var end = Path.Combine(root, "sample-tail.mp4");
        var target = Path.Combine(dir, "out", "output.mp4");
        await MediaEngine.Run(FFmpeg, ["-v","error","-f","lavfi","-i","color=c=green:size=1920x1080:r=5:d=2",
            "-f","lavfi","-i","anullsrc=r=44100:cl=stereo","-t","2","-c:v","libx264","-preset","ultrafast",
            "-pix_fmt","yuv420p","-threads","2","-c:a","aac",raw]);
        File.Copy(raw,end);
        var scanned = new List<string>();
        using var block = ProgrammeAdGuard.WithScanner((file, _, _, _, _, _) =>
        {
            scanned.Add(file);
            return Task.FromResult(new ProgrammeAdReport(ProgrammeAdState.Detected, "离线注入", 1,
                [new(0, "测试", "测试")], TimeSpan.Zero));
        });
        var engine = new MediaEngine(FFmpeg, FFprobe);
        var early = await Rejected(() => engine.RenderProgramme(raw, end, target));
        Require(early.State == ProgrammeAdState.Detected && scanned.SequenceEqual([raw]) && !File.Exists(target),
            "出片前同一把原片锁完成检查，未扫描尾段、未产生文件");
    }
}
