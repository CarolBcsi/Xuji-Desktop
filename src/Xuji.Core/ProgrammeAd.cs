using System.Diagnostics;

namespace Xuji.Core;

public enum ProgrammeAdState { Unknown, NoEvidence, Suspected, Detected }
public sealed record ProgrammeAdHit(double Seconds, string Kind, string Reason);
public sealed record ProgrammeAdReport(ProgrammeAdState State, string Reason, int Samples,
    ProgrammeAdHit[] Hits, TimeSpan Elapsed, bool Cached = false)
{
    public string Caption { get; init; } = "未知";
    // Reports can contain both confirmed and suspected intervals. Neither a
    // weak interval nor a timestamp beyond the sampled range can ban a line.
    internal ProgrammeAdHit? ConfirmedHit => State==ProgrammeAdState.Detected&&Samples>0
        ? Hits?.FirstOrDefault(h=>h!=null&&double.IsFinite(h.Seconds)&&h.Seconds>=0&&
            h.Seconds<Samples*(double)ProgrammeAd.Step&&!string.IsNullOrWhiteSpace(h.Kind)&&
            !h.Kind.StartsWith("疑似",StringComparison.Ordinal)&&!string.IsNullOrWhiteSpace(h.Reason))
        : null;
}

internal static partial class ProgrammeAd
{
    internal const int Width = 960, Height = 540, Step = 3;
    const int Bytes = Width * Height;
    // One decoder and one local recognizer at a time, independently of rendering.
    static readonly SemaphoreSlim Gate = new(1);
    readonly record struct Key(string Path, string Digest, long Size, long Modified, double Seconds);
    static readonly Dictionary<Key, ProgrammeAdReport> Cache = [];

    internal static Task<ProgrammeAdReport> ScanAsync(string file, string ffmpeg, MediaInfo media,
        CancellationToken ct, string? digest = null, IProgress<string>? progress = null) =>
        ScanCoreAsync(file, ffmpeg, media, ct, digest, progress, Native);

    static IProgrammeAdOcr Native() => OperatingSystem.IsWindows()
        ? new ProgrammeAdOcr(Bytes) : throw new NotSupportedException();

    internal static async Task<ProgrammeAdReport> ScanCoreAsync(string file, string ffmpeg, MediaInfo media,
        CancellationToken ct, string? digest, IProgress<string>? progress, Func<IProgrammeAdOcr> create,
        TimeSpan? limit = null)
    {
        using var lifecycle = MediaWorkScope.Link(ct);
        ct = lifecycle.Token;
        ct.ThrowIfCancellationRequested();
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // WinRT object lifetimes and RoInitialize/RoUninitialize must remain on
            // this thread. Do not run decoding, recognition or pipe waits on the UI.
            return await Task.Factory.StartNew(() => Scan(file, ffmpeg, media, ct, digest,
                progress, create, limit), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    // Distinguish actual decoder starvation from expensive OCR or unrelated GPU
    // activity. A restart is permitted only at the beginning of a long clip.
    internal static bool RestartOnCpu(int expected,int count,long elapsedMs,long decodeWaitMs,int cores)=>
        cores>=4&&expected>=200&&count>=7&&count*10<expected&&
        elapsedMs is >=6000 and <=15000&&decodeWaitMs>elapsedMs/2&&
        count*Step*1000L<7*elapsedMs;

    static ProgrammeAdReport Scan(string file, string ffmpeg, MediaInfo media, CancellationToken ct,
        string? digest, IProgress<string>? progress, Func<IProgrammeAdOcr> create, TimeSpan? limit)
    {
        var timer = Stopwatch.StartNew();
        var readings = new List<Feature>();
        ProgrammeAdReport Unknown(string why) => new(ProgrammeAdState.Unknown, why,
            readings.Count, [], timer.Elapsed);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (!double.IsFinite(media.Duration) || media.Duration is <= 0 or > 21600 ||
            media.Width <= 0 || media.Height <= 0) return Unknown("缺少有效的画面尺寸或时长");
        deadline.CancelAfter(limit ?? TimeSpan.FromSeconds(Math.Clamp(25 + media.Duration / 7, 30, 600)));
        var stop = deadline.Token;
        string phase = "原片读取";
        try
        {
            var source = new FileInfo(file);
            if (!source.Exists || source.Length == 0) return Unknown("原片不存在或为空");
            MediaEngine.RejectLinks(source.FullName);
            using var guard = File.Open(source.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool cacheable = digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit) && create == Native;
            var key = new Key(source.FullName, cacheable ? digest!.ToUpperInvariant() : "",
                source.Length, source.LastWriteTimeUtc.Ticks, media.Duration);
            if (cacheable && Cache.TryGetValue(key, out var cached))
                return cached with { Hits = cached.Hits.ToArray(), Cached = true, Elapsed = timer.Elapsed };
            phase = "中文 OCR 初始化";
            using var ocr = create();
            stop.ThrowIfCancellationRequested();
            phase = "画面抽取";
            int expected = (int)Math.Ceiling(media.Duration / Step);
            var captions = new Captions();
            var hardware = media.Duration >= 120 && media.Width >= 1280 && media.PixelFormat == "yuv420p" &&
                media.VideoCodec is "h264" or "hevc" or "av1" or "vp9";
            bool Decode(bool gpu)
            {
                var route = gpu ? "显卡解码" : "本机解码";
                using var proc = Start(ffmpeg, source.FullName, expected, gpu);
                using var cancel = stop.Register(() => Terminate(proc));
                var errors = proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
                try
                {
                    var frames = proc.StandardOutput.BaseStream;
                    var current = new byte[Bytes];
                    var next = new byte[Bytes];
                    var previous = Array.Empty<ProgrammeAdLine>();
                    bool same = false;
                    long nextReport = 0;
                    var pending = ReadFrame(frames, current, stop);
                    if (!pending.GetAwaiter().GetResult()) return false;
                    long firstFrame=timer.ElapsedMilliseconds,waited=0;
                    while (true)
                    {
                        stop.ThrowIfCancellationRequested();
                        if (readings.Count > expected) return false;
                        // Overlap the next decode with this OCR invocation. Keep only two
                        // grayscale frames and reuse recognition for identical pictures.
                        pending = ReadFrame(frames, next, stop);
                        phase = "画面文字识别";
                        var lines = same ? previous : ocr.Read(current, Width, Height, stop);
                        var feature = same ? readings[^1] : Measure(lines);
                        if (feature.Level == Confidence.None) captions.Read(readings.Count * Step, lines);
                        readings.Add(feature);
                        previous = lines;
                        if (progress != null && timer.ElapsedMilliseconds >= nextReport)
                        {
                            progress.Report($"画面广告与字幕 · {route} · 已查 {readings.Count}/{expected} 个时间点");
                            nextReport = timer.ElapsedMilliseconds + 5000;
                        }
                        phase = "画面抽取";
                        var before=timer.ElapsedMilliseconds;
                        if (!pending.GetAwaiter().GetResult()) break;
                        waited+=timer.ElapsedMilliseconds-before;
                        if (gpu && RestartOnCpu(expected,readings.Count,timer.ElapsedMilliseconds-firstFrame,waited,Environment.ProcessorCount))
                        {
                            progress?.Report("显卡取帧持续偏慢，切换两线程解码并从头检测");
                            return false;
                        }
                        same = current.AsSpan().SequenceEqual(next);
                        (current, next) = (next, current);
                    }
                    proc.WaitForExit();
                    errors.GetAwaiter().GetResult();
                    stop.ThrowIfCancellationRequested();
                    if (proc.ExitCode != 0 || readings.Count < 1 || media.Duration - readings.Count * Step > .6)
                        return false;
                    return true;
                }
                finally
                {
                    Terminate(proc);
                    proc.WaitForExit(3000);
                }
            }
            if (!Decode(hardware))
            {
                stop.ThrowIfCancellationRequested();
                if (!hardware) return Unknown("原片未能完整解码，未完成全片采样");
                readings.Clear();
                captions = new Captions();
                if (!Decode(false)) return Unknown("原片未能完整解码，未完成全片采样");
            }
            source.Refresh();
            if (!source.Exists || key.Size != source.Length || key.Modified != source.LastWriteTimeUtc.Ticks)
                return Unknown("识别期间原片已变化，需要重新检查");
            var language = new ProgrammeSubtitleEvidence();
            captions.Emit(language.Observe);
            var result = Summarize(readings, timer.Elapsed) with { Caption = language.Language };
            stop.ThrowIfCancellationRequested();
            if (cacheable)
            {
                if (Cache.Count >= 128) Cache.Remove(Cache.Keys.First());
                Cache[key] = result with { Hits = result.Hits.ToArray() };
            }
            return result;
        }
        catch (Exception) when (ct.IsCancellationRequested) { ct.ThrowIfCancellationRequested(); throw; }
        catch (Exception ex) when (ex is TimeoutException || stop.IsCancellationRequested)
        { return Unknown(phase + "超时，未完成全片采样"); }
        catch (NotSupportedException) { return Unknown("本机未提供可用的 Windows 中文 OCR"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { return Unknown(phase + "失败，未完成全片采样"); }
    }
}
