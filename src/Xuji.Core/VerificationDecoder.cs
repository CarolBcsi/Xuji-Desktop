namespace Xuji.Core;

// Inspect only the initial sustained throughput of the actual strict decode.
// GPU utilization alone is not evidence of slow NVDEC. An initial device setup
// delay, a single slow packet or late contention must not restart a long check.
internal sealed class VerificationDecoder(double total)
{
    double start = -1, priorTime, priorMedia;
    int samples;
    bool closed;
    internal static bool Eligible(MediaInfo info, double duration, int processors) =>
        double.IsFinite(duration) && duration is >= 600 and <= 21600 && processors >= 4 &&
        info is { VideoCodec: "h264", PixelFormat: "yuv420p", Width: > 0 and <= 1920, Height: > 0 and <= 1080 };

    internal bool Observe(double wall, double media)
    {
        if (closed) return false;
        if (!double.IsFinite(wall) || !double.IsFinite(media) || wall is < 0 or > 12 ||
            media < 0 || media >= total * .10)
        {
            closed = true;
            return false;
        }
        if (start < 0)
        {
            start = priorTime = wall;
            priorMedia = media;
            closed = wall > 4;
            return false;
        }
        var elapsed = wall - priorTime;
        var advanced = media - priorMedia;
        if (elapsed is < 1 or > 3.75 || advanced <= 0 || advanced >= 6 * elapsed)
        {
            closed = true;
            return false;
        }
        priorTime = wall;
        priorMedia = media;
        if (++samples < 3 || wall - start < 5.5) return false;
        closed = true;
        return true;
    }

    internal delegate Task<string> Decode(bool gpu, bool resident, CancellationToken ct,
        Action<double,double>? observe);

    internal static async Task<string> Run(bool gpu, MediaInfo info, double expected,
        int processors, CancellationToken ct, IProgress<string>? progress, Decode decode)
    {
        ct.ThrowIfCancellationRequested();
        if (!gpu) return await decode(false, false, ct, null).ConfigureAwait(false);
        if (Eligible(info, expected, processors))
        {
            using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var initial = new VerificationDecoder(expected);
            void Observe(double elapsed, double media)
            {
                if (initial.Observe(elapsed, media)) first.Cancel();
            }
            try { return await decode(true, true, first.Token, Observe).ConfigureAwait(false); }
            catch (OperationCanceledException) when (first.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report("显卡全片核验持续较慢，改用两个 CPU 线程从头核验视频和音频…");
                ct.ThrowIfCancellationRequested();
                // No frames or progress from the incomplete GPU pass are accepted.
                return await decode(false, false, ct, null).ConfigureAwait(false);
            }
            catch (IOException ex) when (NvencPipeline.RetryTransfer(ex)) { }
        }
        else
        {
            try { return await decode(true, true, ct, null).ConfigureAwait(false); }
            catch (IOException ex) when (NvencPipeline.RetryTransfer(ex)) { }
        }
        ct.ThrowIfCancellationRequested();
        progress?.Report("正在用兼容模式重新核验整片…");
        return await decode(true, false, ct, null).ConfigureAwait(false);
    }
}
