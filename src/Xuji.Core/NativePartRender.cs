using System.Globalization;
using System.Security.Cryptography;

namespace Xuji.Core;

public sealed partial class MediaEngine {
    internal Task<MediaInfo> CheckPartAsync(string path,string source,string? tail,MediaInfo left,MediaInfo? right,
        double seconds,CancellationToken ct)=>VerifyMedia(path,source,tail,left with{Duration=seconds},right,false,ct,true);
}

internal static class NativePartRender {
    static string Number(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);

    // Fresh automatic uploads keep the historical short render as their identity,
    // but a saved series recipe must cut the verified original source. Resolve that
    // source through the same local-render receipt or intake proof used by the queue.
    internal static async Task<EpisodePart[]> RenderFreshAsync(string database,long uid,CreatorQueueItem item,
        EpisodeSplit split,IProgress<string>? progress,CancellationToken ct,Action guard,PreparedSeriesParts? prepared=null){
        split.Validate();
        if(uid<=0||item.Fresh is not {} proof||!proof.Matches(item)||proof.Database!=database||
           proof.Subject<=0||proof.ShowId.Length==0||!long.TryParse(item.Collection,out var collection)||collection<=0)
            throw new InvalidDataException("分 P 队列证明已变化，未开始出片。");
        if(prepared!=null&&(prepared.Request.Uid!=uid||prepared.Request.Collection!=collection||
            !ReferenceEquals(prepared.Request.Item,item)||prepared.Request.Recipe!=split||proof.Local?.HeldSplit!=null))
            throw new InvalidDataException("分 P 预制任务与原集、账号或名单不匹配。");
        string source,sourceDigest;
        if(proof.Local is {} local){
            if(local.Raw.Show!=proof.ShowId||local.Raw.Episode!=item.Episode||local.Season!=proof.Season||
               local.Subject!=proof.Subject||local.Collection!=collection||local.Output!=item.File)
                throw new InvalidDataException("分 P 本地原片与当前投稿集数不一致。");
            if(local.HeldSplit is {} held){
                if(held.Hold.Uid!=uid||held.Digest!=proof.Digest||!held.Matches(local)||
                   split!=held.Recipe||item.File!=local.Raw.Path)
                    throw new InvalidDataException("单集分 P 原片、账号或方案不匹配。");
                source=local.Raw.Path;sourceDigest=held.Digest;
            }else{
                var evidence=LocalEpisodeRender.Read(local.Raw.Path,local.Output)??
                    throw new InvalidDataException("缺少本地原片与成片绑定凭据，不能分 P。");
                if(evidence.OutputHash!=proof.Digest)
                    throw new InvalidDataException("分 P 成片指纹与队列证明不一致。");
                source=local.Raw.Path;sourceDigest=evidence.SourceHash;
            }
        }else{
            if(proof.Intake<=0)throw new InvalidDataException("自动收件分 P 缺少原片接收凭据。");
            using var db=new Store(database);
            using var raw=await db.VerifyDeskClip(proof.ShowId,proof.Season,item.Episode,proof.Intake,false,ct)
                .ConfigureAwait(false);
            source=raw.File;sourceDigest=raw.Sha256;
        }
        var review=new NativeReview(uid,collection,item.Episode,0,"",item.Title,0,false,
            NativeReview.ReplacedAction,"全流程分 P")
            {Input=new NativeRevisionInput(source,0,0,sourceDigest),Split=split};
        return await RenderAsync(database,review,source,sourceDigest,split,progress,ct,guard,prepared,proof.ShowId).ConfigureAwait(false);
    }

    // Audio padding and a final frame spanning a boundary must not create an
    // empty P. Conversely a single frame starting on the boundary belongs to the next P.
    internal static async Task<int> CountAsync(string encoder,string source,double duration,int[] starts,CancellationToken ct){
        int count=starts.Length;
        if(count<2||duration-starts[^1]>1)return count;
        // Some ffprobe builds return exit 0 but emit a partial packet list
        // after -read_intervals. Decode the last two seconds with the same
        // time base as trim instead. Only frame timestamps leave FFmpeg.
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(30));
        var frames=await MediaEngine.Run(encoder,["-nostdin","-v","error","-xerror","-copyts","-start_at_zero",
            "-ss",Number(Math.Max(0,duration-2)),"-protocol_whitelist","file","-i",source,"-map","0:v:0",
            "-vf","settb=AVTB,crop=2:2:0:0","-fps_mode","passthrough","-enc_time_base:v","1:1000000",
            "-c:v","rawvideo","-threads:v","1","-f","framecrc","-"],budget.Token).ConfigureAwait(false);
        long last=-1;
        bool clock=false;
        foreach(var line in frames.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
            if(line.StartsWith('#')){
                if(line.StartsWith("#tb ",StringComparison.Ordinal))clock=line=="#tb 0: 1/1000000";
                continue;
            }
            var fields=line.Split(',',StringSplitOptions.TrimEntries);
            if(!clock||fields.Length<6||fields[0]!="0"||
               !long.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out var pts)||pts<last)
                throw new InvalidDataException("正片末段视频时间戳异常。");
            last=pts;
        }
        if(last<0||last>=(duration+.1)*1_000_000)throw new InvalidDataException("无法确定正片末帧的时间位置。");
        return last<(long)starts[^1]*1_000_000?count-1:count;
    }

    // Seek to a small preroll for efficiency but keep the *original* timestamps.
    // trim uses the same absolute half-open bounds for adjacent pieces. Do not
    // apply an fps filter or keyframe stream copy, both can lose boundary frames.
    static string[] Arguments(string source,string? tail,string output,MediaInfo left,MediaInfo? right,
        int start,int end,bool last,int cq,RenderSpeed speed,bool resident){
        int width=left.Width&~1,height=left.Height&~1;
        string videoEnd=last?"":":end_pts="+((long)end*1_000_000).ToString(CultureInfo.InvariantCulture);
        string audioEnd=last?"":":end="+Number(end);
        const string audio="asetpts=PTS-STARTPTS,aresample=48000,aformat=channel_layouts=stereo";
        string graph="[0:v:0]settb=AVTB,trim=start_pts="+((long)start*1_000_000).ToString(CultureInfo.InvariantCulture)+
            videoEnd+",setpts=PTS-STARTPTS,"+NvencPipeline.Fit(left,width,height,resident)+"[v0];"+
            "[0:a:0]atrim=start="+Number(start)+audioEnd+","+audio+"[a0]";
        string[] extra=[];
        if(tail!=null&&right!=null){
            graph+=";[1:v:0]settb=AVTB,setpts=PTS-STARTPTS,"+NvencPipeline.Fit(right,width,height,resident)+"[v1];"+
                "[1:a:0]"+audio+"[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
            extra=[..NvencPipeline.Decode(right,resident),"-f",tail.EndsWith(".mkv",StringComparison.OrdinalIgnoreCase)?"matroska":"mov","-i",tail];
        }
        string[] seek=start==0?[]:["-ss",Number(Math.Max(0,start-2))];
        return ["-nostdin","-v","error","-xerror","-n","-copyts","-start_at_zero",..NvencPipeline.Device,
            ..NvencPipeline.Decode(left,resident),..seek,"-f",source.EndsWith(".mkv",StringComparison.OrdinalIgnoreCase)?"matroska":"mov","-i",source,
            ..extra,"-filter_complex",graph,"-map",right==null?"[v0]":"[v]","-map",right==null?"[a0]":"[a]",
            "-map_metadata","-1","-map_chapters","-1",
            ..NvencPipeline.Encode(cq,speed),"-fps_mode:v","passthrough","-enc_time_base:v","1:90000",
            "-video_track_timescale","90000","-c:a","aac","-b:a","192k","-movflags","+faststart",output];
    }

    internal static async Task<EpisodePart[]> RenderAsync(string database,NativeReview row,string source,
        string sourceDigest,EpisodeSplit split,IProgress<string>? progress,CancellationToken ct,Action guard,
        PreparedSeriesParts? prepared=null,string? expectedShow=null){
        split.Validate();
        if(row.Uid<=0||row.Aid<0||row.Episode<=0||sourceDigest is not {Length:64}||!sourceDigest.All(char.IsAsciiHexDigit)||
           row.Aid==0&&(row.Bvid!=""||row.Input?.File!=source||row.Input.Digest!=sourceDigest))
            throw new InvalidDataException("分 P 缺少账号、原稿、集号或原片摘要。");
        using var scope=MediaWorkScope.Enter(database);
        using var linked=MediaWorkScope.Link(ct);
        ct=linked.Token;
        ct.ThrowIfCancellationRequested();
        guard();
        using var db=new Store(database);
        var encoder=db.ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidDataException("请先配置 FFmpeg 和 ffprobe。");
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        var engine=new MediaEngine(encoder,probe);
        var settings=LocalEpisodeRender.ForAutomatic(db.GetRenderPreferences());
        var folder=NativeReviewMedia.OutputFolder(row.Uid);
        var location=db.PartDestination(row.Uid,row.Collection,row.Episode,
            prepared==null&&row.SeriesRound==null&&!row.SeriesChoice&&expectedShow==null);
        if((expectedShow??row.SeriesRound?.Show) is {} expectedOwner&&expectedOwner!=location.Show)
            throw new InvalidDataException("分 P 原片和合集绑定的番剧不一致，未写入。");
        void Check(){
            ct.ThrowIfCancellationRequested();
            guard();
            if(NativeReviewMedia.OutputFolder(row.Uid)!=folder||db.ConfiguredEncoder()!=encoder)
                throw new InvalidOperationException("分 P 期间出片目录或编码器已改变，本次未保存。");
            ct.ThrowIfCancellationRequested();
        }
        source=NativeReviewMedia.SourceFile(source);
        using var raw=File.OpenRead(source);
        progress?.Report("正在核对分 P 原片、摘要和音视频轨道…");
        if(await Store.RevisionSourceDigestAsync(raw,ct).ConfigureAwait(false)!=sourceDigest)
            throw new InvalidDataException("分 P 原片摘要已变化，请重新核实。");
        var left=await engine.Probe(source,ct).ConfigureAwait(false);
        ProgrammeQuality.Require(left.Width,left.Height);
        if(!left.Audio||left.Duration<=0||!double.IsFinite(left.Duration)||left.Duration>int.MaxValue-7200)
            throw new InvalidDataException("正片音轨或时长异常，未分 P。");
        await ProgrammeAdGuard.RequirePinned(raw,encoder,left,sourceDigest,ct,progress).ConfigureAwait(false);
        Check();
        int[] starts=split.Boundaries(left.Duration);
        int count=await CountAsync(encoder,source,left.Duration,starts,ct).ConfigureAwait(false);
        Check();
        var choices=Enumerable.Range(1,count).Select(split.TailFor).ToArray();
        var kinds=choices.Where(x=>!x.NoTail&&x.TailFile==null).Select(x=>x.Tail).Distinct().ToArray();
        string? version=kinds.Length==0?null:AutoTailSettings.Read().Version;
        var frozen=kinds.ToDictionary(kind=>kind,kind=>AutoTailSettings.Capture(kind,encoder,ct,progress,settings));
        var presets=new Dictionary<AutoTailKind,(string File,string? Hash)>();
        var checkedFiles=new Dictionary<string,(MediaInfo Info,string Hash)>(StringComparer.OrdinalIgnoreCase);
        var endings=new (string? File,MediaInfo? Info)[count];
        string directory=Path.Combine(folder,$"{row.Aid}-分P-{Guid.NewGuid():N}");
        if(Path.Exists(directory))throw new IOException("分 P 输出位置已存在，未覆盖。");
        var files=new List<string>();
        var pins=new List<FileStream>();
        var results=new List<EpisodePart>();
        bool complete=false,created=false;
        try{
            // Resolve and lock the entire plan before rendering P1. A missing
            // override must never silently use the default or a previous P.
            foreach(var choice in choices){
                ct.ThrowIfCancellationRequested();
                if(choice.NoTail)continue;
                string? file=choice.TailFile,expected=null;
                if(file==null){
                    if(!presets.TryGetValue(choice.Tail,out var preset)){
                        var resolve=frozen[choice.Tail];
                        if(choice.Tail==AutoTailKind.Quick)
                            preset=await AutomaticTail.SelectAsync("",[],encoder,ct,true,progress,resolve).ConfigureAwait(false);
                        else if(await resolve().ConfigureAwait(false) is {} configured)preset=configured;
                        else preset=(AutoTailSettings.ReviewTail(AutoTailSettings.DefaultName(choice.Tail)),null);
                        presets.Add(choice.Tail,preset);
                    }
                    (file,expected)=preset;
                }
                if(string.IsNullOrWhiteSpace(file)||!Path.IsPathFullyQualified(file)||!File.Exists(file)||
                   source.Equals(file,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"第 {choice.Number} P 片尾不可用或与原片相同，请核对拼接素材。");
                file=NativeReviewMedia.SourceFile(file);
                if(!checkedFiles.TryGetValue(file,out var saved)){
                    Check();
                    var pin=File.OpenRead(file);
                    pins.Add(pin);
                    string fingerprint=await Store.RevisionSourceDigestAsync(pin,ct).ConfigureAwait(false);
                    var info=await engine.Probe(file,ct).ConfigureAwait(false);
                    if(!info.Audio||!double.IsFinite(info.Duration)||info.Duration<=0)
                        throw new InvalidDataException($"第 {choice.Number} P 片尾缺少音轨或时长异常。");
                    saved=(info,fingerprint);
                    checkedFiles.Add(file,saved);
                }
                if(expected!=null&&saved.Hash!=expected||saved.Hash==sourceDigest)
                    throw new InvalidDataException($"第 {choice.Number} P 片尾已变化或重复使用了原片。");
                endings[choice.Number-1]=(file,saved.Info);
            }
            if(version!=null&&AutoTailSettings.Read().Version!=version)
                throw new InvalidOperationException("分 P 片尾配置已变化，未开始出片。");
            Check();
            if(prepared!=null&&await prepared.TryContinueAsync(db,engine,source,sourceDigest,left,starts,endings,
                checkedFiles.ToDictionary(x=>x.Key,x=>x.Value.Hash),version,encoder,settings,progress,ct,Check).ConfigureAwait(false)){
                Check();
                complete=true;
                return prepared.Parts;
            }
            MediaLibraryPaths.PrepareFolder(directory);
            created=true;
            prepared?.CheckSpace(directory,raw.Length,endings.Select(e=>e.File));
            for(int i=0;i<count;i++){
                Check();
                prepared?.CheckReserve(directory);
                var (tail,right)=endings[i];
                int cq=RenderRoutes.SelectCq(settings.Factor,left,right);
                bool resident=NvencPipeline.CanStayOnGpu(left,left.Width&~1,left.Height&~1)&&
                    (right==null||NvencPipeline.CanStayOnGpu(right,left.Width&~1,left.Height&~1));
                bool last=i==count-1;
                int start=starts[i],end=last?0:starts[i+1];
                double length=last?left.Duration-start:end-start;
                string file=ShelfFiles.Sample(directory,$"P{i+1:D3}.mp4");
                MediaEngine.ValidateOutput(source,source,file);
                files.Add(file);
                string label=$"P{i+1}/{count}";
                string ending=tail==null?"不拼接":"片尾 "+Path.GetFileName(tail);
                progress?.Report($"{label} · 原片 {Number(start)}–{Number(start+length)} 秒 · {ending} · NVENC CQ {cq}");
                var meter=EncodeProgress.Create(progress,label+" · NVENC",length+(right?.Duration??0));
                await NvencPipeline.RenderAsync(encoder,file,r=>Arguments(source,tail,file,left,right,start,end,last,
                    cq,settings.Speed,r),resident,ct,meter,progress).ConfigureAwait(false);
                Check();
                MediaEngine.RejectLinks(file);
                var pin=File.OpenRead(file);
                pins.Add(pin);
                progress?.Report($"{label} · 正在全片核验音视频和分段时长…");
                var encoded=await engine.CheckPartAsync(file,source,tail,left,right,length,ct).ConfigureAwait(false);
                string hash=Convert.ToHexString(await SHA256.HashDataAsync(pin,ct).ConfigureAwait(false));
                results.Add(new(i+1,$"第 {i+1} 部分",file,hash,start,length){EncodedSeconds=encoded.Duration});
            }
            Check();
            // Release only the outputs for the directory rename. Keep the
            // input and every selected tail pinned until final handoff.
            int keep=pins.Count-results.Count;
            for(int i=keep;i<pins.Count;i++)pins[i].Dispose();
            pins.RemoveRange(keep,results.Count);
            // Hand off this run only once. Never delete under a stale temporary
            // name if the directory has already been published or replaced.
            created=false;
            progress?.Report("正在归档整组分 P，核对正式成片及上传路径…");
            var parts=await db.PublishParts(location,directory,results.ToArray(),source,sourceDigest,split,Check,ct)
                .ConfigureAwait(false);
            prepared?.Capture(Path.GetDirectoryName(parts[0].File)!,parts,source,sourceDigest,checkedFiles.ToDictionary(x=>x.Key,x=>x.Value.Hash),
                version,encoder,settings);
            complete=true;
            return parts;
        }finally{
            foreach(var pin in pins)pin.Dispose();
            if(created&&!complete){
                // Never recurse or remove anything outside this run's exact filenames.
                foreach(var file in files){
                    try{MediaEngine.RejectLinks(file);File.Delete(file);}
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
                }
                try{MediaEngine.RejectLinks(directory);Directory.Delete(directory,false);}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                    progress?.Report("未完成的分 P 文件仍被占用，请稍后核对 "+directory);
                }
            }
        }
    }
}
