using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public static partial class AutoTailSettings {
    const string CacheFolder="自动拼接素材";
    sealed record Proof(string Recipe,long Size,string Hash);
    readonly record struct EncodingProfile(RenderSpeed Speed,int? Cq);
    static string Seconds(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);

    // Existing intake jobs carry their exact file and digest. Never overwrite an
    // old recipe when a different order or a different set of files is saved.
    internal static bool IsComposed(string file){
        if(string.IsNullOrEmpty(file)||!Path.IsPathFullyQualified(file))return false;
        var dir=new FileInfo(file).Directory;
        return ValidDigest(dir?.Name)&&dir?.Parent?.Name==CacheFolder&&dir.Parent.Parent?.Name==".序集工作区";
    }
    internal static bool AllowedSize(FileStream file)=>file.Length is >0 and <=1073741824||
        file.Length is >1073741824 and <=17179869184&&IsComposed(file.Name);
    internal static async Task<CutRequest> ResolveRevisionAsync(CutRequest request,string encoder,
        CancellationToken ct,IProgress<string>? progress){
        if(request.Revision is not {} row||request.Tail!=row.Tail||string.IsNullOrEmpty(row.Tail))return request;
        var kind=KindForReview(row.Tail);
        var profile=new EncodingProfile(request.Speed,request.AutoQuality?null:request.Crf);
        var selected=await ComposeAsync(kind,encoder,ct,progress,Load().Groups[(int)kind],profile).ConfigureAwait(false)
            ??throw new InvalidOperationException("片尾配置已变化，请重新开始本次出片。");
        return request with{Tail=selected.Path,TailDigest=selected.Digest};
    }
    internal delegate Task<(string Path,string Digest)?> Frozen();
    internal static Frozen Capture(AutoTailKind kind,string? encoder,CancellationToken ct,IProgress<string>? progress=null,
        RenderPreferences? preferences=null){
        ct.ThrowIfCancellationRequested();
        var parts=Load().Groups[(int)kind];
        var settings=preferences??(parts.Length>1?LocalEpisodeRender.AutomaticPreferences():RenderPreferences.Default);
        var profile=new EncodingProfile(settings.Speed,settings.Factor==RenderPreferences.Default.Factor?null:
            RenderRoutes.NvencCq(settings.Factor));
        return ()=>ComposeAsync(kind,encoder,ct,progress,parts,profile);
    }
    internal static Task<(string Path,string Digest)?> ComposeAsync(AutoTailKind kind,string? encoder,
        CancellationToken ct,IProgress<string>? progress=null)=>Capture(kind,encoder,ct,progress)();
    static async Task<(string Path,string Digest)?> ComposeAsync(AutoTailKind kind,string? encoder,
        CancellationToken ct,IProgress<string>? progress,Part[] parts,EncodingProfile profile){
        ct.ThrowIfCancellationRequested();
        if(parts.Length==0)return null;
        var engine=Tools(encoder);
        var root=Path.Combine(MediaLibraryPaths.MediaWorkRoot,CacheFolder);
        var name=DefaultName(kind);
        string Key(string mode)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "xuji-tail-v2\n"+mode+"\n"+name+"\n"+string.Join("\n",parts.Select(p=>p.Hash)))));
        var pins=new Dictionary<string,FileStream>(StringComparer.OrdinalIgnoreCase);
        var media=new Dictionary<string,MediaInfo>(StringComparer.OrdinalIgnoreCase);
        try{
            // Snapshot and pin each distinct input only once. Keep the full
            // ordered list, including deliberate repetitions, for concatenation.
            for(int i=0;i<parts.Length;i++){
                ct.ThrowIfCancellationRequested();
                var part=parts[i];
                if(pins.ContainsKey(part.Path))continue;
                progress?.Report($"核对{Label(kind)}第 {i+1}/{parts.Length} 段 · {Path.GetFileName(part.Path)}");
                try{
                    Match(part);
                    var pin=OpenRead(part.Path);pins.Add(part.Path,pin);
                    if(pin.Length!=part.Bytes||await Digest(pin,ct).ConfigureAwait(false)!=part.Hash)
                        throw new InvalidDataException("内容指纹不符，请重新选择素材并保存。");
                }catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException){
                    throw new InvalidDataException(Problem(kind,i,part.Path,e),e);
                }
            }
            MediaLibraryPaths.PrepareFolder(root);
            // A direct copy does not depend on the encoder. Only the normalized
            // variants need distinct cache identities for different NVENC choices.
            string directKey=Key("copy"),gpuKey=Key($"nvenc-{profile.Speed}-{profile.Cq??0}");
            bool copy=parts.Length==1||Directory.Exists(Path.Combine(root,directKey));
            if(!copy&&!Directory.Exists(Path.Combine(root,gpuKey))){
                foreach(string file in pins.Keys)media.Add(file,await Inspect(engine,file,ct).ConfigureAwait(false));
                var first=media[parts[0].Path];
                copy=media.Values.All(x=>x.CanCopy&&x.DisplayOk&&x.StandardTracks&&x.Width==first.Width&&
                    x.Height==first.Height&&x.FrameRate==first.FrameRate&&x.TimeScale==first.TimeScale&&
                    x.Channels==first.Channels&&x.AudioRate==first.AudioRate);
            }
            var key=copy?directKey:gpuKey;
            var folder=Path.Combine(root,key);
            string result=Path.Combine(folder,name);
            async Task<(string,string)> Existing(){
                var audit=Path.Combine(folder,"proof.json");
                MediaEngine.RejectLinks(audit);
                if(!File.Exists(audit)||new FileInfo(audit).Length is <=0 or >2048)
                    throw new InvalidDataException($"{Label(kind)}拼接凭据缺失，请核对出片盘。");
                Proof? proof;
                try{proof=JsonSerializer.Deserialize<Proof>(File.ReadAllBytes(audit),Json);}
                catch(JsonException e){throw new InvalidDataException($"{Label(kind)}拼接凭据损坏。",e);}
                if(proof==null||proof.Recipe!=key||!ValidDigest(proof.Hash)||CheckPath(result).Length!=proof.Size)
                    throw new InvalidDataException($"{Label(kind)}拼接缓存与凭据不符，未使用该文件。");
                using var pin=OpenRead(result);
                if(await Digest(pin,ct).ConfigureAwait(false)!=proof.Hash)
                    throw new InvalidDataException($"{Label(kind)}拼接缓存内容已变化，未使用该文件。");
                progress?.Report($"复用已核验的{Label(kind)}片尾 · {parts.Length} 段");
                return(result,proof.Hash);
            }
            if(Directory.Exists(folder))return await Existing().ConfigureAwait(false);
            // Independent desktops and workers may ask for the same recipe.
            // A process exit releases the lock. Publish the file and proof together.
            string gate=Path.Combine(root,key+".lock");
            using var claim=await Claim(gate,ct).ConfigureAwait(false);
            if(Directory.Exists(folder))return await Existing().ConfigureAwait(false);
            string scratch=MediaLibraryPaths.PrepareFolder(Path.Combine(root,"build-"+Guid.NewGuid().ToString("N")));
            var temporary=Path.Combine(scratch,name);
            var created=new List<string>();
            try{
                if(parts.Length==1){
                    progress?.Report($"准备{Label(kind)}单段片尾…");
                    var original=pins[parts[0].Path];original.Position=0;
                    using var writer=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                    await original.CopyToAsync(writer,ct).ConfigureAwait(false);
                    writer.Flush(true);
                }else{
                    if(media.Count==0)throw new IOException("拼接缓存位置发生变化，请重新运行。");
                    await Join(encoder!,engine,parts,media,scratch,temporary,created,ct,progress,copy,profile).ConfigureAwait(false);
                }
                using var output=new FileStream(temporary,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,131072,true);
                var hash=await Digest(output,ct).ConfigureAwait(false);
                if(parts.Length==1&&hash!=parts[0].Hash)throw new InvalidDataException("片尾复制后的内容指纹不符。");
                string stamp=Path.Combine(scratch,"proof.json");
                using(var proof=new FileStream(stamp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    JsonSerializer.Serialize(proof,new Proof(key,output.Length,hash),Json);
                    proof.Flush(true);
                }
                foreach(string file in created)File.Delete(file);
                ct.ThrowIfCancellationRequested();
                MediaEngine.RejectLinks(scratch);
                if(!string.Equals(root,Path.Combine(MediaLibraryPaths.MediaWorkRoot,CacheFolder),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("出片盘在片尾拼接期间已更改，请重新运行。");
                // Windows requires every child handle to be closed before a
                // directory rename, even if the child shares FILE_SHARE_DELETE.
                output.Dispose();
                Directory.Move(scratch,folder);
                return(result,hash);
            }finally{
                // Only the current private build directory. Published caches may
                // still be pinned by a queued render and are never removed here.
                if(Directory.Exists(scratch)){
                    try{
                        MediaEngine.RejectLinks(scratch);
                        foreach(var file in created.Append(temporary).Append(Path.Combine(scratch,"proof.json")))File.Delete(file);
                        Directory.Delete(scratch,false);
                    }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
                        System.Diagnostics.Trace.TraceWarning("自动拼接临时文件清理失败：{0}",ex.Message);
                    }
                }
            }
        }finally{foreach(var file in pins.Values)file.Dispose();}
    }
    static async Task<FileStream> Claim(string gate,CancellationToken ct){
        for(;;){
            ct.ThrowIfCancellationRequested();
            MediaEngine.RejectLinks(gate);
            try{return new FileStream(gate,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
            catch(IOException e)when((e.HResult&65535) is 32 or 33){await Task.Delay(300,ct).ConfigureAwait(false);}
        }
    }
    static async Task Join(string encoder,MediaEngine engine,Part[] parts,Dictionary<string,MediaInfo> media,
        string scratch,string destination,List<string> created,CancellationToken ct,IProgress<string>? progress,
        bool copy,EncodingProfile profile){
        var inputs=parts.Select(p=>p.Path).ToArray();
        var durations=parts.Select(p=>VideoCoverFrames.Duration(media[p.Path])).ToArray();
        if(!copy){
            // One decoder at a time avoids exhausting the GPU with dozens of
            // simultaneous inputs. Repeated paths share a normalized segment.
            var prepared=new Dictionary<string,(string File,double Seconds)>(StringComparer.OrdinalIgnoreCase);
            int width=1920,height=1080;
            for(int i=0;i<parts.Length;i++){
                ct.ThrowIfCancellationRequested();
                var input=inputs[i];
                if(!prepared.TryGetValue(input,out var item)){
                    var info=media[input];
                    if(!info.DisplayOk)throw new InvalidDataException($"第 {i+1} 段有旋转或非标准像素比例，请先调整素材。");
                    string path=Path.Combine(scratch,$"part-{i}.mp4");
                    created.Add(path);
                    int cq=profile.Cq??RenderRoutes.AutomaticCq(info,null);
                    progress?.Report($"NVIDIA NVENC · {profile.Speed.Label()} · CQ {cq} · 统一第 {i+1}/{parts.Length} 段画幅和音轨…");
                    await NvencPipeline.Run(encoder,["-nostdin","-v","error","-xerror","-n",..NvencPipeline.Device,
                        ..NvencPipeline.Decode(info),"-f","mov","-i",input,"-map","0:v:0","-map","0:a:0",
                        "-vf",NvencPipeline.Fit(info,width,height)+",fps=30,setpts=PTS-STARTPTS",
                        "-af",NvencPipeline.Sound+",apad","-t",Seconds(durations[i]),"-map_metadata","-1","-map_chapters","-1",
                        ..NvencPipeline.Encode(cq,profile.Speed),"-c:a","aac","-b:a","192k",path],ct).ConfigureAwait(false);
                    var check=await Inspect(engine,path,ct).ConfigureAwait(false);
                    if(Math.Abs(VideoCoverFrames.Duration(check)-durations[i])>.12)
                        throw new InvalidDataException($"第 {i+1} 段统一格式后时长异常，已停止。");
                    item=(path,VideoCoverFrames.Duration(check));
                    prepared.Add(input,item);
                }
                inputs[i]=item.File;durations[i]=item.Seconds;
            }
        }
        progress?.Report($"按已保存顺序拼接 {inputs.Length} 段素材…");
        string manifest=Path.Combine(scratch,"parts.ffconcat");
        created.Add(manifest);
        var lines=new StringBuilder("ffconcat version 1.0\n");
        for(int i=0;i<inputs.Length;i++){
            // Local canonical paths only. ffconcat requires single quotes to be
            // closed and escaped separately. No shell interpolation is involved.
            string file=inputs[i].Replace('\\','/').Replace("'","'\\''",StringComparison.Ordinal);
            lines.Append("file 'file:").Append(file).Append("'\nduration ").Append(Seconds(durations[i])).Append('\n');
        }
        await File.WriteAllTextAsync(manifest,lines.ToString(),new UTF8Encoding(false),ct).ConfigureAwait(false);
        double expected=durations.Sum();
        await MediaEngine.Run(encoder,["-nostdin","-n","-v","error","-xerror","-protocol_whitelist","file",
            "-f","concat","-safe","0","-i",manifest,"-map","0:v:0","-map","0:a:0","-map_metadata","-1",
            "-map_chapters","-1","-c:v","copy","-c:a","aac","-b:a","192k","-af",
            "aresample=48000:async=1:min_hard_comp=0.02:first_pts=0,apad","-t",Seconds(expected),
            "-movflags","+faststart",destination],ct).ConfigureAwait(false);
        var result=await Inspect(engine,destination,ct).ConfigureAwait(false);
        bool Valid(double value)=>double.IsFinite(value)&&Math.Abs(value-expected)<=.25;
        if(!result.StandardTracks||!result.DisplayOk||result.VideoCodec!="h264"||result.AudioCodec!="aac"||
            !Valid(result.VideoLength)||!Valid(result.AudioLength)||!Valid(result.Duration))
            throw new InvalidDataException("多段片尾拼接后的轨道或总时长不符，未使用此片尾。");
    }
}
