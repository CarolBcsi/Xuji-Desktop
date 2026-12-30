using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

[assembly:System.Runtime.CompilerServices.InternalsVisibleTo("Xuji.MosaicCheck")]
namespace Xuji.Core;

internal sealed partial class NativeAutoSlot {
    internal bool CoversMosaic(Store db,long user,PostingHold item){
        if(!Continuous||!Active(db,user,DateTimeOffset.UtcNow)||Volatile.Read(ref scopeInvalidated)!=0||
           !item.RequiresManualCheck||!item.SeriesEnabled||item.CheckBlock!=""||
           item.Review is not {PendingEdit:null} review||review.Uid!=user||
           item.Receipt is not {} receipt||receipt.Uid!=user||receipt.Aid!=review.Aid||
           !TryOwner(item.ShowId,out var bound)||bound.Subject!=item.Subject||
           bound.Collection!=item.Collection.ToString(CultureInfo.InvariantCulture)||
           review.SeriesRound is {} round&&(round.Show!=item.ShowId||round.Subject!=item.Subject)||
           IsClaiming(item.Collection,item.Episode)||db.FinalSeriesBlocked(user,item.ShowId,item.Subject,item.Collection)||
           db.ActiveSeriesSplit(user,item.ShowId,item.Subject,item.Collection)!=item.Policy)return false;
        return !db.Pauses().Any(p=>p.Paused&&(p.Scope is "upload" or "preparation"||p.Scope=="show"&&p.Key==item.ShowId));
    }
}

public sealed partial class Store {
    internal (string File,string Ffmpeg) MosaicInput(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,MosaicRemoval? deletion=null){
        if(!item.RequiresManualCheck||item.Episode<=0||item.Review is not {Action:NativeReview.SexualHold} review)
            throw new InvalidDataException("仅适用于需要手动核对新素材的单集退回。");
        RequirePostingHold(uid,item,directory,deletion);
        var anchor=ResolveChangedSource(review,false,ct,out _);
        string encoder=ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg 与 ffprobe。");
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidDataException("请检查视频工具目录。");
        return (anchor.File,encoder);
    }
    // A local approval never starts a workflow or sends a platform request.
    internal Task ResumeMosaicInFlow(long uid,PostingHold item,CreatorDirectory directory,
        NativeAutoSlot grant,AnimeMosaicResult copy,Action<string> saved,Action current,CancellationToken token)=>
        ApplyReviewedMosaicAsync(uid,item,directory,grant,copy,MosaicPlan(uid,item,directory),saved,current,token);

    internal async Task ApplyReviewedMosaicAsync(long uid,PostingHold item,CreatorDirectory directory,
        NativeAutoSlot? grant,AnimeMosaicResult copy,MosaicPostingPlan expected,Action<string> saved,
        Action current,CancellationToken token){
        void Check(){
            token.ThrowIfCancellationRequested();
            current();
            var now=DateTimeOffset.UtcNow;
            if(directory.Captured>now||now-directory.Captured>TimeSpan.FromMinutes(40)||
               grant!=null&&!grant.CoversMosaic(this,uid,item)||MosaicPlan(uid,item,directory,expected.Deletion)!=expected)
                throw new InvalidDataException("目录、授权或本集投稿方式已变化，请重新审阅。");
        }
        Check();
        var media=MosaicInput(uid,item,directory,token,expected.Deletion);
        if(media.File!=copy.Source)throw new InvalidDataException("单集原片位置已变化。");
        var anchor=ResolveChangedSource(item.Review!,false,token,out var earlier);
        if(anchor.File!=copy.Source||earlier.Contains(copy.ResultHash)||
           item.Review?.Reviewed is {} prior&&!string.Equals(copy.SourceHash,prior.Hash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前审阅版本与本集原片不一致，不能换回旧原片。");
        void CheckFile(){
            Check();
            if(MosaicInput(uid,item,directory,token,expected.Deletion)!=media)
                throw new InvalidDataException("单集原片或视频工具已变化。");
        }
        var backup=await AnimeMosaic.ApplyCurrentAsync(item,copy,token,CheckFile).ConfigureAwait(false);
        saved(backup);
        using var pin=File.OpenRead(media.File);
        if(Convert.ToHexString(await SHA256.HashDataAsync(pin,token).ConfigureAwait(false))!=copy.ResultHash)
            throw new InvalidDataException("换源后文件校验不一致。");
        CheckFile();
        var proof=await InspectPostingHoldAsync(uid,item,directory,token,expected.Deletion).ConfigureAwait(false);
        if(!proof.Changed)throw new InvalidDataException("原片未变化。");
        var reviewed=new ReviewedSource(item.Receipt!,item.ShowId,item.Subject,expected.Season,
            expected.State,item.Review!.Reason,copy.Source,copy.SourceHash,copy.ResultHash,backup,
            proof.Version,expected.Cids,expected.Selection?.Token,expected.Recipe){
                Deletion=expected.Deletion,Earlier=string.Join(",",earlier.Order(StringComparer.OrdinalIgnoreCase)),
                GenerationLog=item.Review.Reviewed?.AppendGeneration()??""};
        await ResumeVerifiedHoldAsync(uid,item,directory,token,expected.Recipe,proof.Version,Check,reviewed)
            .ConfigureAwait(false);
    }
    internal static void CheckMosaicFile(FileStream stream){
        if(!SingleLocalMedia(stream))throw new InvalidDataException("请使用本机独立文件，不能使用链接或云占位文件。");
    }
}

internal sealed record AnimeMosaicResult(string Source,string SourceHash,string File,string ResultHash,int Regions,string Summary){
    public string Style {get;init;}="马赛克 · 动漫检测";
    public string? TraceHash {get;init;}
    public string? DetectorNote {get;init;}
    public int? HintRows {get;init;}
}
internal enum MosaicReviewMode { Balanced,Light,Full }
internal sealed record MosaicOptions(string Style,byte[]? Sticker,bool Tiled,bool Secondary,bool Precision=true){
    internal MosaicReviewMode ReviewMode {get;init;}=MosaicReviewMode.Balanced;
    internal bool UseIndependent=>Secondary&&Precision&&ReviewMode!=MosaicReviewMode.Light;
    internal string? ExpectedTraceHash {get;init;}
}

internal static class AnimeMosaic {
    internal static string? HighResolutionFile=>LocalReviewFile("nsfw-anime-xl-x1280.onnx");
    internal static string? IndependentFile=>LocalReviewFile("nevermore-v2-1024x576.onnx");
    static string? LocalReviewFile(string name){
        var app=new DirectoryInfo(AppContext.BaseDirectory);
        var file=Path.Combine(app.FullName,"tools","mosaic",name);
        if(File.Exists(file))return file;
        if(!app.Name.StartsWith("Creator-",StringComparison.OrdinalIgnoreCase)||
           app.Parent is not {Name:"artifacts"} parent)return null;
        file=Path.Combine(parent.FullName,"tools","mosaic","review",name);
        return File.Exists(file)?file:null;
    }
    static readonly SemaphoreSlim Slot=new(1,1);
    sealed record Report(int Regions,int Frames,int MaskedFrames,string Summary){
        public string? DetectorNote {get;init;}
        public int? HintRows {get;init;}
    }
    static string Root=>Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码");
    static FileStream Pin(string path,bool allowRename=false){
        MediaEngine.RejectLinks(path);
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,allowRename?FileShare.Read|FileShare.Delete:FileShare.Read,
            131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
        try{Store.CheckMosaicFile(stream);return stream;}
        catch{stream.Dispose();throw;}
    }
    static async Task<string> Hash(FileStream file,CancellationToken token){
        file.Position=0;
        return Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false));
    }
    static void CheckMedia(MediaInfo m){
        if(!m.StandardTracks||!m.DisplayOk||!m.Audio||m.VideoLength<=0||m.AudioLength<=0||m.Width%2!=0||m.Height%2!=0||
           !double.IsFinite(m.VideoLength)||!double.IsFinite(m.AudioLength))
            throw new InvalidDataException("需使用单视频、单音轨、无旋转且时长可靠的 MP4。");
    }
    static string IndexPath(PostingHold item){
        if(!item.RequiresManualCheck||item.Review is not {} review||item.Receipt is not {} receipt||
           review.Uid!=receipt.Uid||item.Aid!=review.Aid||item.Aid!=receipt.Aid)
            throw new InvalidDataException("缺少对应的单集停投记录。");
        // Preserve verified v1 series previews. Ordinary previews previously
        // had no source-bound index; do not adopt such files retroactively.
        var identity=review.SeriesRound!=null&&review.Reviewed==null?
            JsonSerializer.SerializeToUtf8Bytes(new{
                Version=1,review.Uid,item.ShowId,item.Subject,item.Collection,item.Episode,item.Aid,
                review.Bvid,review.Reason,receipt.Sha256,review.SeriesRound.Cids}):
            JsonSerializer.SerializeToUtf8Bytes(new{
                Version=2,item.ShowId,item.Subject,item.Collection,item.Episode,item.Aid,receipt,review});
        var key=Convert.ToHexString(SHA256.HashData(identity));
        var cache=Path.Combine(Root,"记录",key+".json");
        MediaEngine.RejectLinks(cache);
        return cache;
    }
    // Listing a saved preview never grants permission to replace the source.
    // Playback pins and checks the preview. Approval validates both files again.
    internal static AnimeMosaicResult? SavedPreview(PostingHold item,bool earlier=false){
        var index=IndexPath(item)+(earlier?".previous":"");
        MediaEngine.RejectLinks(index);
        if(!File.Exists(index)||new FileInfo(index).Length is <=0 or >=16384)return null;
        var copy=JsonSerializer.Deserialize<AnimeMosaicResult>(File.ReadAllBytes(index));
        if(copy is not {Regions:>0,File.Length:>0,SourceHash.Length:64,ResultHash.Length:64,Summary:not null}||
           !Store.ValidRevisionDigest(copy.SourceHash)||!Store.ValidRevisionDigest(copy.ResultHash)||
           string.IsNullOrWhiteSpace(copy.Source)||!Path.IsPathFullyQualified(copy.Source)||
           copy.SourceHash.Equals(copy.ResultHash,StringComparison.OrdinalIgnoreCase)||
           item.Review?.SeriesRound is {} round&&copy.Source!=round.Source||
           item.Review?.Reviewed is {} approved&&(copy.Source!=approved.File||copy.SourceHash!=approved.Hash)||
           !PreviewPath(copy.File))return null;
        MediaEngine.RejectLinks(copy.File);
        return File.Exists(copy.File)?copy:null;
    }
    internal static async Task<AnimeMosaicResult> PrepareAsync(string source,string ffmpeg,PostingHold item,
        bool redo,IProgress<string> progress,CancellationToken token,MosaicOptions? options=null){
        var cache=IndexPath(item);
        MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(cache)!);
        if(!redo&&File.Exists(cache)&&new FileInfo(cache).Length is >0 and <16384){
            try{
                var saved=JsonSerializer.Deserialize<AnimeMosaicResult>(await File.ReadAllBytesAsync(cache,token).ConfigureAwait(false));
                if(saved!=null&&saved.Source==source&&saved.Regions>=0){
                    using var original=Pin(source);
                    if(await Hash(original,token).ConfigureAwait(false)==saved.SourceHash){
                        if(saved.Regions==0&&saved.File=="")return saved;
                        if(saved.Regions>0&&PreviewPath(saved.File)&&File.Exists(saved.File)){
                            using var preview=Pin(saved.File);
                            if(await Hash(preview,token).ConfigureAwait(false)==saved.ResultHash)return saved;
                        }
                    }
                }
            }catch(JsonException){/* An interrupted preview index can be rebuilt from the original. */}
        }
        var previous=redo?SavedPreview(item):null;
        var basis=previous;
        // A human-verified base trace may belong to the comparison copy.
        // It is never a substitute for the latest preview in the commit
        // check. PinTrace still validates source, style, file and CSV hashes.
        if(previous?.TraceHash!=null&&options?.ExpectedTraceHash is {Length:64} requested&&
           !requested.Equals(previous.TraceHash,StringComparison.OrdinalIgnoreCase)){
            var earlier=SavedPreview(item,true);
            basis=ComparisonTrace(previous,earlier,requested);
        }
        var copy=await RunAsync(source,ffmpeg,Path.GetDirectoryName(source)!,progress,token,options,basis).ConfigureAwait(false);
        if(redo&&copy.Regions<=0&&previous!=null)return copy;
        var temp=cache+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(copy),token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(previous!=null&&previous.File!=copy.File&&copy.Regions>0&&previous.SourceHash==copy.SourceHash){
                // Preserve the last known preview for comparison. Replacing
                // both indices together is the commit point for a redo.
                var older=SavedPreview(item,true);
                MediaEngine.RejectLinks(cache+".previous");
                if(SavedPreview(item)!=previous)throw new InvalidDataException("审阅版本已变化，已保留上次副本。");
                token.ThrowIfCancellationRequested();
                File.Replace(temp,cache,cache+".previous");
                if(older==null||older.SourceHash!=copy.SourceHash||older.File==previous.File||older.File==copy.File)return copy;
                try{
                    using var old=Pin(older.File,true);
                    if((await Hash(old,token).ConfigureAwait(false))==older.ResultHash){
                        TryDelete(older.File);
                        if(!File.Exists(older.File))TryDelete(Path.Combine(Path.GetDirectoryName(older.File)!,"区域记录.csv"));
                    }
                }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException){}
            }else File.Move(temp,cache,true);
        }finally{TryDelete(temp);}
        return copy;
    }
    static bool PreviewPath(string file)=>Path.GetDirectoryName(file) is {} dir&&Path.GetDirectoryName(dir)==Root&&
        Guid.TryParseExact(Path.GetFileName(dir),"N",out _)&&Path.GetFileName(file)=="打码预览.mp4";
    // A trace is a cache of model output, never a posting or approval
    // decision. Pin all three files and verify the model selection.
    internal static AnimeMosaicResult? ComparisonTrace(AnimeMosaicResult latest,AnimeMosaicResult? older,string expected)=>
        expected.Length==64&&expected.All(char.IsAsciiHexDigit)&&older!=null&&older.Source==latest.Source&&
        older.SourceHash==latest.SourceHash&&older.File!=latest.File&&
        (older.TraceHash==null||expected.Equals(older.TraceHash,StringComparison.OrdinalIgnoreCase))?older:null;

    internal static async Task<FileStream?> PinTrace(AnimeMosaicResult? prior,MosaicOptions? settings,
        string source,string digest,CancellationToken ct){
        if(prior==null||settings is not {Precision:true}||settings.Tiled&&!settings.Secondary||
            prior.Source!=source||prior.SourceHash!=digest||
            prior.Regions<=0||!PreviewPath(prior.File))return null;
        string detector=settings.Tiled?"双模型 + 分块放大":settings.Secondary?"双模型":"动漫检测";
        if(prior.Style?.EndsWith(" · "+detector+" · 减少误遮",StringComparison.Ordinal)!=true)return null;
        var expected=prior.TraceHash??settings.ExpectedTraceHash;
        if(expected is not {Length:64})return null;
        FileStream? trace=null;
        try{
            using var video=Pin(prior.File);
            if(await Hash(video,ct).ConfigureAwait(false)!=prior.ResultHash)return null;
            trace=Pin(Path.Combine(Path.GetDirectoryName(prior.File)!,"区域记录.csv"));
            if(trace.Length is <=0 or >16*1024*1024||
                !string.Equals(await Hash(trace,ct).ConfigureAwait(false),expected,StringComparison.OrdinalIgnoreCase))return null;
            var ready=trace;
            trace=null;
            return ready;
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){return null;}
        finally{trace?.Dispose();}
    }
    internal static async Task<AnimeMosaicResult> RunAsync(string source,string ffmpeg,string outputDirectory,
        IProgress<string> progress,CancellationToken token,MosaicOptions? options=null,AnimeMosaicResult? previous=null){
        if(!Path.IsPathFullyQualified(source)||Path.GetDirectoryName(source)!=outputDirectory||
           !Path.GetExtension(source).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
           !Path.IsPathFullyQualified(ffmpeg)||Path.GetPathRoot(source)?.Equals(@"C:\",StringComparison.OrdinalIgnoreCase)!=false)
            throw new InvalidDataException("请核对本集原片及视频工具目录。");
        await Slot.WaitAsync(token).ConfigureAwait(false);
        string? partial=null,sticker=null;
        try{
            progress.Report("正在检查原片和本地模型…");
            var helper=Path.Combine(AppContext.BaseDirectory,"tools","mosaic","Xuji.Mosaic.exe");
            string probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
            foreach(string path in new[]{helper,Path.ChangeExtension(helper,"dll"),Path.Combine(Path.GetDirectoryName(helper)!,"model.onnx"),ffmpeg,probe}){
                MediaEngine.RejectLinks(path);
                if(!File.Exists(path))throw new InvalidDataException("缺少本地打码组件或视频工具，请检查安装。");
            }
            using var original=Pin(source);
            var engine=new MediaEngine(ffmpeg,probe);
            var before=await engine.Probe(source,token).ConfigureAwait(false);
            CheckMedia(before);
            var digest=await Hash(original,token).ConfigureAwait(false);
            using var trace=await PinTrace(previous,options,source,digest,token).ConfigureAwait(false);
            string folder=MediaLibraryPaths.PrepareFolder(Path.Combine(Root,Guid.NewGuid().ToString("N")));
            partial=Path.Combine(folder,"处理中.mp4");
            string result=Path.Combine(folder,"打码预览.mp4");
            var info=new ProcessStartInfo(helper){CreateNoWindow=true,UseShellExecute=false,WorkingDirectory=folder,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            foreach(var arg in new[]{ffmpeg,source,partial,before.Width.ToString(CultureInfo.InvariantCulture),
                before.Height.ToString(CultureInfo.InvariantCulture),before.NominalFrameRate,before.VideoLength.ToString("R",CultureInfo.InvariantCulture)})
                info.ArgumentList.Add(arg);
            if(options?.Precision==true)info.ArgumentList.Add("--precision");
            if(trace!=null){
                info.ArgumentList.Add("--review-trace");info.ArgumentList.Add(trace.Name);
                if(previous?.TraceHash is {Length:64} savedHash){
                    info.ArgumentList.Add("--saved-digest");info.ArgumentList.Add(savedHash);
                }
            }
            if(options?.Tiled==true)info.ArgumentList.Add("--enhanced");
            if(options?.Secondary==true){
                var model=Path.Combine(Path.GetDirectoryName(helper)!,"640m.onnx");
                MediaEngine.RejectLinks(model);
                if(!File.Exists(model))throw new InvalidDataException("缺少第二检测模型，请检查工具目录或选择动漫检测。");
                info.ArgumentList.Add("--secondary");info.ArgumentList.Add(model);
                if(options.Precision&&HighResolutionFile is {} detail){
                    MediaEngine.RejectLinks(detail);
                    info.ArgumentList.Add("--detail");info.ArgumentList.Add(detail);
                    if(options.UseIndependent&&IndependentFile is {} independent){
                        MediaEngine.RejectLinks(independent);
                        info.ArgumentList.Add("--independent");info.ArgumentList.Add(independent);
                        if(options.ReviewMode==MosaicReviewMode.Full)info.ArgumentList.Add("--full-review");
                    }
                }
            }
            if(options?.Sticker is {} pixels){
                if(pixels.Length!=256*256*4)throw new InvalidDataException("贴纸尺寸无效。");
                sticker=Path.Combine(folder,"贴纸.bgra");
                MediaEngine.RejectLinks(sticker);
                await File.WriteAllBytesAsync(sticker,pixels,token).ConfigureAwait(false);
                info.ArgumentList.Add("--sticker");info.ArgumentList.Add(sticker);
            }
            if(MosaicGpuSafety.Blocked)throw new InvalidDataException(MosaicGpuSafety.Notice);
            using var protection=MosaicGpuSafety.Begin();
            using var process=Process.Start(info)??throw new InvalidDataException("无法启动本地打码。");
            void Stop(){
                try{if(!process.HasExited)process.Kill(true);}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception){}
            }
            using var cancel=token.Register(Stop);
            Report? report=null;
            try{
                try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(System.ComponentModel.Win32Exception){}
                var errors=process.StandardError.ReadToEndAsync();
                while(await process.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) is {} line){
                    if(line.StartsWith("RESULT ",StringComparison.Ordinal))report=JsonSerializer.Deserialize<Report>(line[7..]);
                    else progress.Report(line);
                }
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                string error=(await errors.ConfigureAwait(false)).Trim();
                if(process.ExitCode is 0 or 1)protection.Completed();
                if(process.ExitCode==78)throw new InvalidDataException(error[Math.Max(0,error.Length-240)..]+" "+MosaicGpuSafety.Notice);
                if(process.ExitCode!=0||report==null||report.Frames<=0||report.Regions<0||report.MaskedFrames<0||
                    report.MaskedFrames>report.Frames||(report.MaskedFrames==0)!=(report.Regions==0))
                    throw new InvalidDataException("未能完成打码。"+error[Math.Max(0,error.Length-300)..]);
            }finally{
                Stop();
                if(!process.HasExited)process.WaitForExit(5000);
                if(token.IsCancellationRequested&&process.HasExited&&process.ExitCode!=78)protection.Completed();
            }
            token.ThrowIfCancellationRequested();
            if(report.Regions==0)return new(source,digest,"","",0,report.Summary){DetectorNote=report.DetectorNote};
            progress.Report("正在核对画面尺寸、时长和音轨…");
            string resultHash;
            using(var pin=Pin(partial)){
                var after=await engine.Probe(partial,token).ConfigureAwait(false);
                CheckMedia(after);
                if(after.Width!=before.Width||after.Height!=before.Height||Math.Abs(after.VideoLength-before.VideoLength)>.11||
                   Math.Abs(after.AudioLength-before.AudioLength)>.05||after.AudioCodec!=before.AudioCodec||
                   after.AudioRate!=before.AudioRate||after.Channels!=before.Channels||after.VideoCodec!="h264")
                    throw new InvalidDataException("副本音视频核对失败，已保留原片。");
                resultHash=await Hash(pin,token).ConfigureAwait(false);
                if(resultHash==digest)throw new InvalidDataException("副本没有变化。");
            }
            token.ThrowIfCancellationRequested();
            string? traceHash=null;
            string candidate=Path.Combine(folder,"区域记录.csv");
            if(options?.Precision==true&&File.Exists(candidate)){
                using var data=Pin(candidate);
                if(data.Length is >0 and <=16*1024*1024)traceHash=await Hash(data,token).ConfigureAwait(false);
            }
            File.Move(partial,result,false);
            partial=null;
            return new(source,digest,result,resultHash,report.Regions,report.Summary){Style=options?.Style??"马赛克 · 动漫检测",
                TraceHash=traceHash,DetectorNote=report.DetectorNote,HintRows=report.HintRows};
        }finally{
            Slot.Release();
            if(partial!=null){
                TryDelete(partial);
                TryDelete(Path.Combine(Path.GetDirectoryName(partial)!,"区域记录.csv"));
            }
            if(sticker!=null)TryDelete(sticker);
        }
    }

    static void TryDelete(string path){
        try{MediaEngine.RejectLinks(path);File.Delete(path);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
    }
    static async Task Copy(FileStream source,string target,string expected,CancellationToken token){
        MediaEngine.RejectLinks(target);
        source.Position=0;
        using(var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true)){
            await source.CopyToAsync(file,token).ConfigureAwait(false);
            file.Flush(true);
        }
        using var read=Pin(target);
        if(await Hash(read,token).ConfigureAwait(false)!=expected)throw new IOException("写入验证失败，未替换原片。");
    }

    // An older preview can have perfectly valid hashes. Pin the current index
    // for this receipt only, denying writes and atomic replacement while we
    // back up and copy. Recheck after the caller's authorization callback.
    internal static async Task<string> ApplyCurrentAsync(PostingHold item,AnimeMosaicResult result,
        CancellationToken token,Action beforeReplace){
        token.ThrowIfCancellationRequested();
        var path=IndexPath(item);
        if(!File.Exists(path))throw new InvalidDataException("本集审阅记录已失效，请重新核对。");
        using var index=Pin(path);
        void CheckPreview(){
            if(SavedPreview(item)!=result)
                throw new InvalidDataException("本集待审副本已更新，未换片。请重新审阅最新副本。");
        }
        CheckPreview();
        return await ApplyAsync(result,token,()=>{
            beforeReplace();
            CheckPreview();
        }).ConfigureAwait(false);
    }

    // The backup lives outside the indexed media folders. Stage the replacement on
    // the source volume so a different output drive never forces a copy-over.
    internal static async Task<string> ApplyAsync(AnimeMosaicResult result,CancellationToken token,Action? beforeReplace=null){
        var dir=Path.GetDirectoryName(result.File);
        if(result.Regions<=0||result.SourceHash==result.ResultHash||dir==null||!PreviewPath(result.File)||
           !Path.IsPathFullyQualified(result.Source)||!Path.GetExtension(result.Source).Equals(".mp4",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("当前副本不属于这次处理。");
        string backup=Path.Combine(dir,"原片备份-"+Guid.NewGuid().ToString("N")+".mp4");
        string temp=Path.Combine(Path.GetDirectoryName(result.Source)!,".xuji-"+Guid.NewGuid().ToString("N")+".tmp");
        using var copy=Pin(result.File);
        using(var original=Pin(result.Source)){
            if(await Hash(original,token).ConfigureAwait(false)!=result.SourceHash||
               await Hash(copy,token).ConfigureAwait(false)!=result.ResultHash)
                throw new InvalidDataException("原片或副本已改变，未替换，请重新核对。");
            await Copy(original,backup,result.SourceHash,token).ConfigureAwait(false);
        }
        try{
            await Copy(copy,temp,result.ResultHash,token).ConfigureAwait(false);
            using var pin=Pin(result.Source,true);
            using var saved=Pin(backup);
            if(await Hash(pin,token).ConfigureAwait(false)!=result.SourceHash)
                throw new InvalidDataException("备份期间原片已改变，未替换。");
            beforeReplace?.Invoke();
            token.ThrowIfCancellationRequested();
            File.Replace(temp,result.Source,null);
            return backup;
        }finally{TryDelete(temp);}
    }
}
