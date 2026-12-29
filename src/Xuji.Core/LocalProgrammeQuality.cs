using System.Collections.Concurrent;
using System.Text.Json;

namespace Xuji.Core;

// A per-file failure can defer one candidate. Account, permission, tool and
// cancellation failures must still reach the caller and stop the operation.
internal sealed class LocalProgrammeException(string message,Exception? cause=null):IOException(message,cause);

internal static class LocalProgrammeQuality {
    // A failed read is not a media property. Use elapsed time so a wall-clock
    // correction cannot keep an unchanged, now readable file on hold.
    sealed class RetryWindow(TimeProvider clock){
        readonly long started=clock.GetTimestamp();
        internal bool Active {
            get{
                long now=clock.GetTimestamp();
                return now>=started&&clock.GetElapsedTime(started,now)<TimeSpan.FromMinutes(2);
            }
        }
    }
    // Reference identity lets a concurrent successful probe replace even an
    // identical stamp without a late invalidation removing the new result.
    sealed class Seen(long bytes,DateTime written,int width,int height,MediaInfo? media,string? error,RetryWindow? retry=null){
        internal readonly long Bytes=bytes;
        internal readonly DateTime Written=written;
        internal readonly int Width=width,Height=height;
        internal readonly MediaInfo? Media=media;
        internal readonly string? Error=error;
        internal readonly RetryWindow? Retry=retry;
    }
    static readonly ConcurrentDictionary<string,Seen> Cache=new(StringComparer.OrdinalIgnoreCase);
    static Seen? Cached(string path){
        while(Cache.TryGetValue(path,out var seen)){
            if(seen.Retry is not {Active:false})return seen;
            if(Cache.TryRemove(new KeyValuePair<string,Seen>(path,seen)))break;
        }
        return null;
    }
    static Seen? Lookup(string path){
        if(Cached(path) is not {} seen)return null;
        var file=new FileInfo(path);
        try{
            // Exists also returns false for inaccessible paths. Read the stamp
            // directly so temporary I/O failures keep the original entry.
            if(file.Length==seen.Bytes&&file.LastWriteTimeUtc==seen.Written)return seen;
        }catch(FileNotFoundException){
            if(!Directory.Exists(file.DirectoryName))return null;
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            return null;
        }
        Cache.TryRemove(new KeyValuePair<string,Seen>(path,seen));
        return null;
    }
    internal static bool TryGet(string file,out int width,out int height){
        var seen=Lookup(Path.GetFullPath(file));
        width=seen?.Width??0;height=seen?.Height??0;
        return width>0&&height>0;
    }
    internal static bool KnownLow(string file)=>TryGet(file,out var w,out var h)&&!ProgrammeQuality.MeetsMinimum(w,h);
    internal static string? Issue(string file)=>Lookup(Path.GetFullPath(file))?.Error;
    internal static string? Issue(LocalEpisodeFile file)=>
        Cached(file.Path) is {} seen&&seen.Bytes==file.Bytes&&seen.Written==file.LastWriteUtc?seen.Error:null;
    internal static string? Resolution(int width,int height)=>ProgrammeQuality.MeetsMinimum(width,height)?null:
        $"画幅 {width}×{height} 低于 1080p（1920×1080），待补高清原片";

    // This is a queue hint, not authority to render or upload the file.
    internal static void Remember(string file,int width,int height){
        var info=new FileInfo(file);
        if(info.Exists&&width>0&&height>0)
            Cache[info.FullName]=new(info.Length,info.LastWriteTimeUtc,width,height,null,Resolution(width,height));
    }

    internal static async Task<MediaInfo> ProbeAsync(string file,string encoder,CancellationToken ct,bool refresh=false,
        TimeProvider? clock=null){
        ct.ThrowIfCancellationRequested();
        var path=Path.GetFullPath(file);
        var seen=Lookup(path);
        if(!refresh&&seen!=null){
            if(seen.Media!=null)return seen.Media;
            if(seen.Error!=null&&seen.Width==0)throw new LocalProgrammeException(seen.Error);
        }
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置本机 FFmpeg 和 ffprobe。");
        string probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        MediaEngine.RejectLinks(encoder);MediaEngine.RejectLinks(probe);
        var stamp=new FileInfo(path);
        if(!stamp.Exists)throw new LocalProgrammeException("原片已移走，待补");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        MediaInfo media;
        try{
            MediaEngine.RejectLinks(path);
            using var pin=File.OpenRead(path);
            // VerifyLocal can be called synchronously on the dispatcher thread.
            // Start the external process away from that synchronization context.
            media=await Task.Run(()=>new MediaEngine(encoder,probe).Probe(path,timeout.Token),timeout.Token)
                .ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(media.Width<=0||media.Height<=0||!media.Audio)
                throw new InvalidDataException("缺少画面或音轨。");
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException||
                                  ex is OperationCanceledException&&timeout.IsCancellationRequested){
            ct.ThrowIfCancellationRequested();
            bool temporary=ex is not InvalidDataException;
            string reason=temporary?"暂时无法读取音视频信息，2 分钟后可自动复查":"音视频轨道、时长或分辨率无效，待补";
            // Keep a confirmed rejection, e.g. a measured low resolution, if
            // a forced refresh could not read the file. A late failure must
            // not overwrite a newer successful inspection for the same path.
            if(!temporary||seen is not {Error:not null,Retry:null}){
                var failure=new Seen(stamp.Length,stamp.LastWriteTimeUtc,0,0,null,reason,
                    temporary?new RetryWindow(clock??TimeProvider.System):null);
                if(seen==null)Cache.TryAdd(path,failure);
                else Cache.TryUpdate(path,failure,seen);
            }
            throw new LocalProgrammeException(reason,ex);
        }
        var current=new FileInfo(path);
        if(!current.Exists||current.Length!=stamp.Length||current.LastWriteTimeUtc!=stamp.LastWriteTimeUtc)
            throw new LocalProgrammeException("核验期间文件已变化，请重新排片");
        Cache[path]=new(stamp.Length,stamp.LastWriteTimeUtc,media.Width,media.Height,media,Resolution(media.Width,media.Height));
        return media;
    }

    internal static async Task<MediaInfo> RequireAsync(string file,string encoder,CancellationToken ct,bool refresh=false){
        var media=await ProbeAsync(file,encoder,ct,refresh).ConfigureAwait(false);
        try{ProgrammeQuality.Require(media.Width,media.Height);}
        catch(InvalidDataException ex){throw new LocalProgrammeException(ex.Message,ex);}
        return media;
    }
}
