using System.Diagnostics;

namespace Xuji.Core;

internal static partial class ProgrammeAd
{
    static Process Start(string ffmpeg, string file, int expected, bool hardware)
    {
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        // Sample over the whole timeline at a cadence shorter than half a 7 s
        // insert. Keep reference frames (not only I-frames) and all image edges.
        // NVDEC drops unsampled frames on-device before any host copy. Reserve
        // only two additional surfaces and leave NVENC free for current renders.
        string[] decode = hardware
            ? [..NvencPipeline.Device, "-threads:v", "1", "-hwaccel", "cuda", "-hwaccel_device", "gpu",
                "-hwaccel_output_format", "cuda", "-extra_hw_frames", "3"]
            : ["-threads:v", "2", "-filter_threads", "1", "-skip_frame", "noref", "-hwaccel", "none"];
        var filters = $"setpts=PTS-STARTPTS,fps=1/{Step}:start_time=0:round=up:eof_action=pass," +
            (hardware ? "hwdownload,format=nv12," : "") +
            $"scale={Width}:{Height}:force_original_aspect_ratio=decrease:flags=fast_bilinear," +
            $"pad={Width}:{Height}:(ow-iw)/2:(oh-ih)/2,format=gray";
        string[] args = ["-nostdin", "-v", "error", "-xerror", ..decode, "-protocol_whitelist", "file",
            "-i", file, "-map", "0:v:0", "-an", "-sn", "-dn", "-vf", filters,
            "-frames:v", (expected + 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-fps_mode", "passthrough", "-threads:v", "1", "-c:v", "rawvideo", "-f", "rawvideo", "pipe:1"];
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException();
    }

    static void Terminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    static async Task<bool> ReadFrame(Stream stream, byte[] target, CancellationToken stop)
    {
        var read = await stream.ReadAtLeastAsync(target, target.Length, false, stop).ConfigureAwait(false);
        if (read != 0 && read != target.Length) throw new EndOfStreamException();
        return read != 0;
    }

    internal static ProgrammeAdReport Summarize(IReadOnlyList<Feature> frames, TimeSpan elapsed)
    {
        if (frames.Count == 0) return new(ProgrammeAdState.Unknown, "未取得有效画面", 0, [], elapsed);
        var confirmed = new List<ProgrammeAdHit>();
        var suspected = new List<ProgrammeAdHit>();
        var state = ProgrammeAdState.NoEvidence;
        for (int i = 0; i < frames.Count;)
        {
            var first = frames[i];
            if (first.Level == Confidence.None) { i++; continue; }
            int end = i + 1;
            var peak = first;
            int proof = first.Level == Confidence.Clear ? i : -1;
            while (end < frames.Count && frames[end].Level != Confidence.None && frames[end].Zone == first.Zone)
            {
                if (frames[end].Level > peak.Level) peak = frames[end];
                if (proof < 0)
                {
                    if (frames[end].Level == Confidence.Clear) proof = end;
                    else if (frames[end].Level == Confidence.Likely && frames[end - 1].Level == Confidence.Likely)
                        proof = end - 1;
                }
                end++;
            }
            // A short burst with clean samples on both sides is evidence of an
            // interval with an ad, not proof that a particular file was spliced.
            bool burst = i > 0 && end < frames.Count && end - i is >= 2 and <= 5 &&
                frames[i - 1].Level == Confidence.None && frames[end].Level == Confidence.None;
            bool certain = proof >= 0;
            var kind = burst ? "片中短时推广" : end - i >= 3 ? "持续画面推广" : "画面推广";
            if (certain) state = ProgrammeAdState.Detected;
            else if (state != ProgrammeAdState.Detected) state = ProgrammeAdState.Suspected;
            if (certain && confirmed.Count < 16)
                confirmed.Add(new(proof * Step, kind, frames[proof].Reason));
            else if (!certain && suspected.Count < 16)
                suspected.Add(new(i * Step, "疑似" + kind, peak.Reason));
            i = end;
        }
        var reason = state switch
        {
            ProgrammeAdState.Detected => "检测到明确的画面推广组合",
            ProgrammeAdState.Suspected => "画面出现可疑推广线索，尚不能确认",
            _ => "全片分时采样未发现明确广告线索"
        };
        // The first hit is used for the blacklist and inspection log. A weak
        // earlier overlay must never be reported as the confirmed timestamp.
        // A credit is never a gambling hit. Flag only persistent, large text
        // over the central picture outside opening and ending titles.
        double? obstruction=null;
        int margin=(int)Math.Ceiling(Math.Max(120d/Step,frames.Count*.1));
        for(int i=margin;i+2<frames.Count-margin&&state==ProgrammeAdState.NoEvidence;i++){
            if(frames[i].LargeCredit&&frames[i+1].LargeCredit&&frames[i+2].LargeCredit&&
                frames[i].Zone==frames[i+1].Zone&&frames[i].Zone==frames[i+2].Zone){
                obstruction=i*Step;break;
            }
        }
        return new(state, reason, frames.Count, confirmed.Concat(suspected).Take(16).ToArray(), elapsed){
            CreditObstructionAt=obstruction
        };
    }
}
