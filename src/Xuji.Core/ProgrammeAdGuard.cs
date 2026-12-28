using System.Security.Cryptography;

namespace Xuji.Core;

internal static class ProgrammeAdGuard
{
    internal delegate Task<ProgrammeAdReport> Scanner(string file, string encoder, MediaInfo info,
        CancellationToken ct, string? digest, IProgress<string>? progress);
    static readonly AsyncLocal<Scanner?> LocalScanner = new();
    // Only a completed scan of the same bytes can override a line or file
    // label. Never let a test reader publish evidence into another flow.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> ScreenCaptions=new(StringComparer.OrdinalIgnoreCase);
    internal static string? ScreenCaption(string? digest)=>digest is {Length:64}&&
        ScreenCaptions.TryGetValue(digest,out var caption)?caption:null;
    internal static bool NoSubtitles(string? caption)=>caption is "非中文" or "无字幕" or "無字幕" or "无字" or "無字" or "生肉" or "无中文字幕" or "無中文字幕";
    internal static string SubtitleProblem(string? caption)=>caption=="非中文"?"实片对白字幕为非中文":"实片无中文字幕";
    static readonly SemaphoreSlim[] Locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    // Offline checks can provide a deterministic reader within their async flow.
    // Injected evidence is never shared with the production cache or another flow.
    internal static IDisposable WithScanner(Scanner scanner)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        var old = LocalScanner.Value;
        LocalScanner.Value = scanner;
        return new Restore(old);
    }
    sealed class Restore(Scanner? old) : IDisposable
    {
        public void Dispose() => LocalScanner.Value = old;
    }

    static InvalidDataException Block(ProgrammeAdReport report)
    {
        var prefix = report.State switch
        {
            ProgrammeAdState.Detected => "原片含广告",
            ProgrammeAdState.Suspected => "原片疑似含广告",
            _ => "原片广告查验未完成"
        };
        var ex = new InvalidDataException($"{prefix}，本集暂缓。{report.Reason}");
        ex.Data["AdReport"] = report;
        return ex;
    }

    static InvalidDataException Unknown(string message) =>
        Block(new(ProgrammeAdState.Unknown, message, 0, [], TimeSpan.Zero));

    internal static async Task<ProgrammeAdReport> RequireClean(string file, string encoder, MediaInfo info,
        string digest, CancellationToken ct, IProgress<string>? progress = null)
    {
        using var lifecycle = MediaWorkScope.Link(ct);
        ct = lifecycle.Token;
        ct.ThrowIfCancellationRequested();
        try
        {
            MediaEngine.RejectLinks(file);
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(source, ct).ConfigureAwait(false));
            if (!actual.Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw Unknown("原片指纹已变化，旧的查验结果不能沿用");
            return await RequirePinned(source, encoder, info, actual, ct, progress).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            throw Unknown("原片不可读，稍后重新确认");
        }
    }

    // Existing upload/render paths already hash the entire stream. They call this
    // while retaining that same read-only handle until their operation is done.
    internal static async Task<ProgrammeAdReport> RequirePinned(FileStream source, string encoder, MediaInfo info,
        string digest, CancellationToken ct, IProgress<string>? progress = null)
    {
        using var lifecycle = MediaWorkScope.Link(ct);
        ct = lifecycle.Token;
        ct.ThrowIfCancellationRequested();
        if (!source.CanRead || source.CanWrite || source.Length <= 0 || source.Position != source.Length ||
            digest is not { Length: 64 } || !digest.All(char.IsAsciiHexDigit) ||
            !double.IsFinite(info.Duration) || info.Duration <= 0 || info.Width <= 0 || info.Height <= 0)
            throw Unknown("缺少完整的原片指纹或画面信息");
        digest = digest.ToUpperInvariant();
        var cache = ProgrammeAdCache.For(digest, source.Length, info);
        var injected = LocalScanner.Value;
        // Never wait for a different, uncached episode if this one is already ready.
        ProgrammeAdReport? result = injected == null ? cache.Get(info) : null;
        if (result == null)
        {
            var gate = Locks[Convert.ToByte(digest[..2], 16) % Locks.Length];
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var lease = injected == null ? await cache.Lease(ct).ConfigureAwait(false) : null;
                ct.ThrowIfCancellationRequested();
                result = injected == null ? cache.Get(info) : null;
                if (result == null)
                {
                    Scanner scan = injected ?? ProgrammeAd.ScanAsync;
                    result = await scan(source.Name, encoder, info, ct, digest, progress).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (injected == null) cache.Put(result);
                }
            }
            finally { gate.Release(); }
        }
        ct.ThrowIfCancellationRequested();
        if (result.State != ProgrammeAdState.NoEvidence) throw Block(result);
        if (result.Samples <= 0 || result.Hits.Length > 0 ||
            result.Samples * (double)ProgrammeAd.Step < info.Duration - .6)
            throw Unknown("未完成覆盖整段原片的分时采样");
        if(result.CreditObstructionAt!=null){
            var obstruction=new InvalidDataException("片中署名持续大面积遮挡，跳过当前候选，未屏蔽线路。");
            obstruction.Data["AdReport"]=result;
            throw obstruction;
        }
        if(injected==null&&(result.Caption is "简中" or "繁中" or "简繁"||NoSubtitles(result.Caption))){
            if(ScreenCaptions.Count>=8192)ScreenCaptions.Clear();
            ScreenCaptions[digest]=result.Caption;
        }
        if(NoSubtitles(result.Caption)){
            // Keep the clean ad verdict and the independent subtitle rejection
            // together. This rejects one file, never the provider or series.
            var error=new InvalidDataException(SubtitleProblem(result.Caption)+"，跳过本片源。");
            error.Data["AdReport"]=result;
            throw error;
        }
        return result;
    }
}
