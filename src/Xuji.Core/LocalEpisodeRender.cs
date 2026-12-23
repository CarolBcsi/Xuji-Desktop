using System.Text.Json;

namespace Xuji.Core;

// The scanner owns show/alias resolution. A receipt binds the exact two files
// that were selected, even if a show is later renamed or its folders change.
internal static class LocalEpisodeRender {
    const StringComparison IgnoreCase=StringComparison.OrdinalIgnoreCase;
    static readonly JsonSerializerOptions Json=new(){AllowDuplicateProperties=false};
    sealed record Stamp(string Path,long Bytes,long Written);
    sealed record Receipt(string Version,Stamp Source,Stamp Output,RenderEvidence Evidence);

    // Read once per automatic job. Manual CPU, Vulkan and Resolve routes are
    // never implicit permissions to run those renderers unattended.
    internal static RenderPreferences AutomaticPreferences(){
        if(!File.Exists(RuntimePaths.Database))return RenderPreferences.Default;
        using var settings=new Store(RuntimePaths.Database);
        return ForAutomatic(settings.GetRenderPreferences());
    }
    internal static RenderPreferences ForAutomatic(RenderPreferences saved)=>saved.Route==RenderRoute.Nvenc?saved:
        RenderPreferences.Default with{PreferCopy=saved.PreferCopy,Route=RenderRoute.Nvenc,Speed=saved.Speed};

    static Stamp Snapshot(string path){
        MediaEngine.RejectLinks(path);
        var file=new FileInfo(path);
        const FileAttributes blocked=FileAttributes.Directory|FileAttributes.Device|FileAttributes.Offline|
            FileAttributes.Temporary|FileAttributes.ReparsePoint|FileAttributes.Hidden|FileAttributes.System|(FileAttributes)0x440000;
        if(!file.Exists||file.Length<=0||(file.Attributes&blocked)!=0)
            throw new InvalidDataException("缺少可用的本机媒体文件。");
        return new(path,file.Length,file.LastWriteTimeUtc.Ticks);
    }

    static int Episode(string root,string file,bool original,out string title){
        int episode=LocalEpisodeIndex.Episode(file,out title);
        if(episode==0||!file.StartsWith(root+Path.DirectorySeparatorChar,IgnoreCase)||Path.GetFullPath(file)!=file||
            MediaLibraryPaths.Title(title)!=title||!original&&!file.EndsWith(".mp4",IgnoreCase))
            throw new InvalidDataException("请使用当前媒体目录中的《番名》第N集文件。");
        string folder=Path.GetDirectoryName(file)!;
        if(!(original&&folder.Equals(root,IgnoreCase))&&!folder.Equals(Path.Combine(root,title),IgnoreCase))
            throw new InvalidDataException("文件所在目录与番名不符。");
        MediaEngine.RejectLinks(file);
        return episode;
    }

    static (string Receipt,int Episode,string Title) Locate(MediaFolders folders,string source,string output){
        int number=Episode(folders.Download,source,true,out _);
        if(Episode(folders.Output,output,false,out var title)!=number)
            throw new InvalidDataException("原片和成片集号不一致。");
        string path=Path.Combine(folders.Output,".序集工作区","本地排片",title,$"E{number:D3}.json");
        MediaEngine.RejectLinks(path);
        return(path,number,title);
    }

    // Match other zero padding and MKV files before scheduling, and again at publication.
    internal static bool Occupied(string source,string output)=>
        Occupied(output,Locate(MediaLibraryPaths.Read(),source,output));
    static bool Occupied(string output,(string Receipt,int Episode,string Title) slot){
        if(Path.Exists(output)||Path.Exists(slot.Receipt))return true;
        var folder=Path.GetDirectoryName(output)!;
        return Directory.Exists(folder)&&Directory.EnumerateFiles(folder).Any(file=>
            LocalEpisodeIndex.Episode(file,out var name)==slot.Episode&&name.Equals(slot.Title,IgnoreCase));
    }

    static FileStream Claim(string path){
        try{return new(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);}
        catch(IOException e)when(Path.Exists(path)){throw new IOException("本集已在出片，请勿重复执行。",e);}
    }

    // Queue refresh must not open or hash either video. Reuse checks the bytes separately.
    internal static RenderEvidence? Read(string source,string output)=>Read(source,output,out _);
    internal static RenderEvidence? Read(string source,string output,out string? issue)=>Read(source,output,out issue,false);
    // Historical evidence identifies what produced the original upload. It is
    // never used to approve a changed file for a fresh first submission.
    internal static RenderEvidence? BeforeSourceChange(string source,string output)=>Read(source,output,out _,true);
    static RenderEvidence? Read(string source,string output,out string? issue,bool historical){
        issue=null;
        try{
            var path=Locate(MediaLibraryPaths.Read(),source,output).Receipt;
            if(!File.Exists(path))return null;
            ShelfFiles.Manifest(Path.GetDirectoryName(path)!,Path.GetFileName(path));
            using var input=File.OpenRead(path);
            if(input.Length is <=0 or >16384)return null;
            var saved=JsonSerializer.Deserialize<Receipt>(input,Json);
            static bool Digest(string? s)=>s is {Length:64}&&s.All(char.IsAsciiHexDigit);
            if(saved is not {Version:Store.ShortRecipeVersion,Evidence:{} evidence}||
                evidence.Output!=output||evidence.Route!=RenderRoute.Nvenc||evidence.Timeline!=TimelineRecipe.Short||
                evidence.Recipe is not (NvencPipeline.Recipe or NvencPipeline.CopyRecipe)||
                evidence.Integrity!=MediaEngine.DecodeProof||
                evidence.Media is not {Duration:>0,Width:>0,Height:>0,Audio:true,VideoCodec:"h264",AudioCodec:"aac",PixelFormat:"yuv420p"}||
                !Digest(evidence.SourceHash)||!Digest(evidence.OutputHash)||!Digest(evidence.TailHash)||
                saved.Source is not {Bytes:>0,Written:>0}||saved.Source.Path!=source||
                !historical&&saved.Source!=Snapshot(source)||saved.Output!=Snapshot(output))return null;
            if(LocalProgrammeQuality.Resolution(evidence.Media.Width,evidence.Media.Height) is {} reason){
                issue="成片"+reason;
                return null;
            }
            return evidence;
        }catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or JsonException){return null;}
    }

    internal static async Task<RenderEvidence> PrepareAsync(string source,string output,string encoder,string configuredTail,
        IProgress<string>? progress,CancellationToken ct,Action guard,RunTailBuffer? reuseTail=null){
        using var scope=MediaWorkScope.Link(ct);
        ct=scope.Token;
        ct.ThrowIfCancellationRequested();
        var folders=MediaLibraryPaths.Read();
        var slot=Locate(folders,source,output);
        var receipt=slot.Receipt;
        string work=Path.GetDirectoryName(receipt)!;
        string destination=Path.GetDirectoryName(output)!;
        // Snapshot all new-render choices before the first asynchronous probe.
        // Existing verified media can be reused without any tail files present.
        bool reuse=Path.Exists(output);
        var preferences=reuse?RenderPreferences.Default:AutomaticPreferences();
        var recipe=reuse||!string.IsNullOrWhiteSpace(configuredTail)?null:
            AutoTailSettings.Capture(AutoTailKind.Quick,encoder,ct,progress,preferences);
        void Confirm(){
            ct.ThrowIfCancellationRequested();
            guard();
            ct.ThrowIfCancellationRequested();
            if(MediaLibraryPaths.Read()!=folders)throw new InvalidOperationException("媒体目录已变化，请重新排片。");
            MediaEngine.RejectLinks(receipt);
            MediaEngine.RejectLinks(output);
        }
        void Available(){
            Confirm();
            if(Occupied(output,slot))
                throw new IOException("已有同集成片或未配对凭据，已保留，请核实。");
        }
        Confirm();
        ShelfFiles.Folder(Path.GetDirectoryName(source)!);
        var before=Snapshot(source);
        using var original=File.OpenRead(source);
        progress?.Report("正在核实本集原片是否达到 1080p…");
        var programme=await LocalProgrammeQuality.RequireAsync(source,encoder,ct,refresh:true).ConfigureAwait(false);
        Confirm();
        MediaLibraryPaths.PrepareFolder(work);
        MediaLibraryPaths.PrepareFolder(destination);
        using var gate=Claim(receipt+".lock");
        if(Path.Exists(output)){
            var known=Read(source,output,out var issue);
            if(issue!=null)throw new LocalProgrammeException(issue);
            if(known==null)throw new IOException("已有成片缺少匹配凭据或文件已变化，未覆盖。");
            using var pin=File.OpenRead(output);
            await LocalProgrammeQuality.RequireAsync(output,encoder,ct,refresh:true).ConfigureAwait(false);
            progress?.Report("复核本地原片和成片指纹…");
            Confirm();
            if(await Task.Run(()=>MediaEngine.Hash(source),ct).ConfigureAwait(false)!=known.SourceHash)
                throw new InvalidDataException("原片内容已变化，未复用成片。");
            Confirm();
            if(await Task.Run(()=>MediaEngine.Hash(output),ct).ConfigureAwait(false)!=known.OutputHash)
                throw new InvalidDataException("成片内容已变化，未覆盖。");
            Confirm();
            if(Read(source,output)!=known)throw new IOException("核对期间本地排片凭据发生变化。");
            return known;
        }
        Available();
        if(reuse)throw new IOException("核对期间原有成片消失，请重新排片。");
        if(!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置本机 FFmpeg 和 ffprobe。");
        string probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        MediaEngine.RejectLinks(encoder);
        MediaEngine.RejectLinks(probe);
        progress?.Report("核验正片与快速版片尾…");
        var selected=await AutomaticTail.SelectAsync(configuredTail,[],encoder,ct,stagePerRender:true,progress:progress,frozen:recipe).ConfigureAwait(false);
        string tail=ShelfFiles.Sample(Path.GetDirectoryName(selected.Path)!,Path.GetFileName(selected.Path));
        if(tail.Equals(source,IgnoreCase))throw new InvalidDataException("正片不能同时作为片尾。");
        using var ending=File.OpenRead(tail);
        Confirm();
        string scratch=MediaLibraryPaths.PrepareFolder(Path.Combine(work,"run-"+Guid.NewGuid().ToString("N")));
        string staged=Path.Combine(scratch,"ready.mp4");
        string metadata=Path.Combine(scratch,"receipt.json");
        string? temporaryTail=null;
        try{
            // An explicitly selected tail can be in the common parent of both libraries.
            // The engine requires its output to be outside either input directory.
            if(staged.StartsWith(Path.GetDirectoryName(tail)!+Path.DirectorySeparatorChar,IgnoreCase)){
                var folder=MediaLibraryPaths.PrepareFolder(Path.Combine(scratch,"tail"));
                tail=ShelfFiles.Sample(folder,"tail.mp4");
                using var target=new FileStream(tail,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                temporaryTail=tail;
                await ending.CopyToAsync(target,ct).ConfigureAwait(false);
            }
            var engine=new MediaEngine(encoder,probe){RenderWorkspace=scratch,RenderProgress=progress,
                TailReuse=reuseTail==null?null:(reuseTail,Path.Combine(folders.Output,".序集工作区"))};
            double seconds=VideoCoverFrames.Duration(programme);
            progress?.Report(preferences.PreferCopy?"正在按设置优先流拷贝并验片，必要时使用 NVIDIA NVENC…":"正在用 NVIDIA NVENC 出片并全片验片…");
            Available();
            var evidence=await engine.RenderProgramme(source,tail,staged,ct,()=>{
                Available();return true;
            },preferences).ConfigureAwait(false);
            ProgrammeQuality.Require(evidence.Media.Width,evidence.Media.Height);
            if(evidence.SourceHash==evidence.TailHash||selected.Digest!=null&&selected.Digest!=evidence.TailHash)
                throw new InvalidDataException("正片与尾段相同或片尾指纹变化，未出片。");
            evidence=evidence with{Output=output};
            using var verified=File.Open(staged,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            var ready=Snapshot(staged) with{Path=output};
            using(var writer=new FileStream(metadata,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(writer,new Receipt(Store.ShortRecipeVersion,before,ready,evidence));
                writer.Flush(true);
            }
            progress?.Report("验片通过，正在保存本集成片和凭据…");
            Available();
            if(Snapshot(source)!=before)throw new IOException("出片期间原片发生变化。");
            ct.ThrowIfCancellationRequested();
            File.Move(staged,output,false);
            File.Move(metadata,receipt,false);
            using var db=new Store(RuntimePaths.Database);
            db.RecordCoverBoundary(new(output,evidence.OutputHash,evidence.Media),seconds);
            return evidence;
        }finally{
            // The engine keeps failed fast-copy intermediates for diagnosis.
            // Only remove this run's private files, never anything in the media directories.
            try{
                MediaEngine.RejectLinks(scratch);
                foreach(var file in Directory.EnumerateFiles(scratch)){
                    if(file!=staged&&file!=metadata&&!Path.GetFileName(file).StartsWith(".xuji-render-",StringComparison.Ordinal))continue;
                    MediaEngine.RejectLinks(file);
                    File.Delete(file);
                }
                if(temporaryTail!=null){
                    MediaEngine.RejectLinks(temporaryTail);
                    File.Delete(temporaryTail);
                    Directory.Delete(Path.GetDirectoryName(temporaryTail)!,false);
                }
                Directory.Delete(scratch,false);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                System.Diagnostics.Trace.TraceWarning("本集临时文件清理失败：{0}",e.Message);
            }
        }
    }
}
