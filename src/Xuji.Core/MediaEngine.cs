using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;
public sealed record MediaInfo(double Duration,int Width,int Height,bool Audio,string PixelFormat){
 public string FrameRate {get;init;}="";
 internal string NominalFrameRate {get;init;}="";
 public string VideoCodec {get;init;}="";
 internal int VideoBitRate {get;init;}
 public string AudioCodec {get;init;}="";
 internal string AudioLayout {get;init;}="";
 internal string AudioProfile {get;init;}="";
 public int Channels {get;init;}
 public string AudioRate {get;init;}="";
 internal double VideoLength {get;init;}
 internal double AudioLength {get;init;}
 internal bool DisplayOk {get;init;}
 internal bool StandardTracks {get;init;}
 internal string TrackIssue {get;init;}="";
 internal bool CanCopy {get;init;}
 internal int TimeScale {get;init;}
}
public sealed record RenderEvidence(string Output,string SourceHash,string TailHash,string OutputHash,MediaInfo Media){
 public string Recipe {get;init;}="标准化软编";
 public int Factor {get;init;}=26;
 [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
 public TimelineRecipe Timeline {get;init;}
 public RenderRoute Route {get;init;}
 public string Integrity {get;init;}="";
 public string RouteDetail {get;init;}="";
}
internal sealed class AmbiguousSourceException(Exception inner)
    : InvalidOperationException("同一番季集版本存在内容冲突，请先到素材盘点核对来源。",inner) {}
public sealed partial class MediaEngine(string ffmpeg,string ffprobe) {
 internal string? RenderWorkspace {get;init;}
 internal (RunTailBuffer Buffer,string Root)? TailReuse {get;init;}
 internal FileStream? ScheduledTail {get;init;}
 internal IProgress<string>? RenderProgress {get;init;}
 internal IResolveRenderAdapter? ResolveAdapter {get;init;}
 internal Func<string[],CancellationToken,Task>? VulkanExecutor {get;init;}
 internal static async Task CheckSourceIdentity(string source,CancellationToken token=default){
  try{await Inventory.EnsureUnambiguous(source,token).ConfigureAwait(false);}
  catch(InvalidOperationException e){throw new AmbiguousSourceException(e);}
 }
 public static Task<string> Run(string executable,IEnumerable<string> args,CancellationToken cancel=default)=>
     RunProcess(executable,args,cancel,null);
 internal static async Task<string> RunProcess(string executable,IEnumerable<string> args,CancellationToken cancel,EncodeProgress? meter,
     TimeSpan? idleLimit=null){
  cancel.ThrowIfCancellationRequested();
  using var fence=MediaWorkScope.Link(cancel);cancel=fence.Token;
  cancel.ThrowIfCancellationRequested();
  var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
   // ffprobe JSON is UTF-8 even if a windowless Worker inherited a legacy Windows code page.
   StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
  if(meter!=null)foreach(var option in new[]{"-nostats","-stats_period","2","-progress","pipe:1"})start.ArgumentList.Add(option);
  foreach(var arg in args)start.ArgumentList.Add(arg);
  cancel.ThrowIfCancellationRequested();
  using var process=Process.Start(start)??throw new IOException("无法启动媒体工具");
  using var idle=CancellationTokenSource.CreateLinkedTokenSource(cancel);
  using var watchStop=new CancellationTokenSource();
  bool stalled=false;
  async Task WatchProgress(){
   if(meter==null)return;
   var limit=idleLimit??TimeSpan.FromMinutes(2);
   try{
    while(true){
     await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(limit.TotalMilliseconds/4,10,5000)),watchStop.Token);
     if(Environment.TickCount64-meter.LastAdvance<limit.TotalMilliseconds)continue;
     stalled=true;idle.Cancel();return;
    }
   }catch(OperationCanceledException)when(watchStop.IsCancellationRequested){}
  }
  var watchdog=WatchProgress();
  var stdout=meter==null?process.StandardOutput.ReadToEndAsync():meter.ReadAsync(process.StandardOutput);
  var stderr=process.StandardError.ReadToEndAsync();
  try{await process.WaitForExitAsync(idle.Token);}
  catch(OperationCanceledException){
   try{if(!process.HasExited)process.Kill(true);}
   catch(InvalidOperationException)when(process.HasExited){ /* exited before cancellation won */ }
   await process.WaitForExitAsync();await Task.WhenAll(stdout,stderr);
   cancel.ThrowIfCancellationRequested();
   if(stalled)throw new TimeoutException("媒体处理持续无进度，已停止本次处理，原片保留。");
   throw;
  }
  finally{watchStop.Cancel();await watchdog;}
  var error=await stderr;var output=await stdout;cancel.ThrowIfCancellationRequested();if(process.ExitCode!=0)throw new IOException($"媒体工具退出 {process.ExitCode}: {error}");return output;
 }
 // A CFR stream muxed at e.g. 90 kHz can end between two ticks. ffprobe
 // reports the average as frames / rounded duration, not as the nominal rate.
 // Only tolerate the error of one clock tick over the WHOLE stream.
 internal static bool CopyClockMatches(string average,string nominal,int scale,long frames,double duration){
  static double Rate(string value){
   var pair=value.Split('/');
   return pair.Length==2&&int.TryParse(pair[0],NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&
       int.TryParse(pair[1],NumberStyles.None,CultureInfo.InvariantCulture,out int d)&&d>0?n/(double)d:0;
  }
  if(scale is <=0 or >1000000)return false;
  var target=Rate(nominal);
  if(target is <10 or >120)return false;
  if(average==nominal)return true;
  var measured=Rate(average);
  if(measured is <10 or >120||frames<=0||!double.IsFinite(duration)||duration<=0||scale<target*2)return false;
  var tick=1d/scale;
  return Math.Abs(frames/target-frames/measured)<=tick+1e-9&&
      Math.Abs(frames/target-duration)<=tick+1e-6&&Math.Abs(frames/measured-duration)<=tick+1e-6;
 }
 public async Task<MediaInfo> Probe(string file,CancellationToken cancel=default){
  using var budget=CancellationTokenSource.CreateLinkedTokenSource(cancel);
  budget.CancelAfter(TimeSpan.FromSeconds(20));
  cancel=budget.Token;
  using var json=JsonDocument.Parse(await Run(ffprobe,["-v","error","-protocol_whitelist","file","-show_format","-show_streams","-of","json",file],cancel));
  if(!json.RootElement.TryGetProperty("streams",out var tracks)||tracks.ValueKind!=JsonValueKind.Array)
   throw new InvalidDataException("缺少轨道信息");
  var streams=tracks.EnumerateArray().ToArray();
  var video=streams.FirstOrDefault(x=>Field(x,"codec_type")=="video");
  if(video.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("缺少视频轨道");
  var audio=streams.FirstOrDefault(x=>Field(x,"codec_type")=="audio");
  static string Field(JsonElement x,string key)=>x.ValueKind==JsonValueKind.Object&&x.TryGetProperty(key,out var field)?field.ToString():"";
  static int Positive(string v)=>int.TryParse(v,out var n)&&n>0?n:0;
  if(!json.RootElement.TryGetProperty("format",out var fileFormat)||
      !double.TryParse(Field(fileFormat,"duration"),NumberStyles.Float,CultureInfo.InvariantCulture,out var duration)||
      !double.IsFinite(duration)||duration<=0)throw new InvalidDataException("媒体时长无效");
  var w=Positive(Field(video,"width"));var h=Positive(Field(video,"height"));
  var fps=Field(video,"avg_frame_rate");var nominal=Field(video,"r_frame_rate");
  var clock=Field(video,"time_base").Split('/');
  var scale=clock is ["1",var divisor]?Positive(divisor):0;
  var rate=Field(audio,"sample_rate");var channels=Positive(Field(audio,"channels"));
  var codec=Field(video,"codec_name");var sound=Field(audio,"codec_name");var format=Field(video,"pix_fmt");
  var copy=codec=="h264"&&format=="yuv420p"&&sound=="aac"&&streams.Length==2&&
      Field(video,"index")=="0"&&Field(audio,"index")=="1"&&Field(audio,"profile")=="LC"&&
      w%2==0&&h%2==0&&channels is 1 or 2&&rate is "44100" or "48000"&&
      CopyClockMatches(fps,nominal,scale,Positive(Field(video,"nb_frames")),Number(Field(video,"duration")))&&
      Field(video,"sample_aspect_ratio") is "1:1" or "N/A"&& !video.TryGetProperty("side_data_list",out _);
  var trackIssue=streams.Length!=2?$"应仅有一路视频和一路音频，实际 {streams.Length} 条轨道。":
      !Field(json.RootElement.GetProperty("format"),"format_name").Split(',').Contains("mp4")?"容器不是 MP4。":
      !(Math.Abs(Number(Field(video,"start_time")))<=.10&&Math.Abs(Number(Field(audio,"start_time")))<=.10)?
          "音视频起点缺失或偏移超过 0.1 秒。":"";
  return new(duration,w,h,audio.ValueKind==JsonValueKind.Object,format){
      VideoLength=Number(Field(video,"duration")),AudioLength=Number(Field(audio,"duration")),
      VideoBitRate=Positive(Field(video,"bit_rate")),
      StandardTracks=trackIssue.Length==0,TrackIssue=trackIssue,
      DisplayOk=Field(video,"sample_aspect_ratio") is "1:1" or "N/A" or ""&&
          !(video.TryGetProperty("side_data_list",out var sides)&&sides.EnumerateArray().Any(item=>item.TryGetProperty("rotation",out var r)&&r.ToString()!="0")),
      VideoCodec=codec,AudioCodec=sound,FrameRate=fps,NominalFrameRate=nominal,TimeScale=scale,CanCopy=copy,AudioRate=rate,Channels=channels,
      AudioLayout=Field(audio,"channel_layout"),AudioProfile=Field(audio,"profile")};
 }
 public static string Hash(string file){using var stream=File.OpenRead(file);return Convert.ToHexString(SHA256.HashData(stream));}
 internal static void RejectLinks(string path){for(var p=Path.GetFullPath(path);!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("路径包含链接或重解析点，需人工核实");}}
 public static void ValidateOutput(string source,string tail,string output)=>CheckOutput(source,tail,output,false);
 static void CheckOutput(string source,string tail,string output,bool localTail){
  foreach(var p in new[]{source,tail,output}){
   var full=Path.GetFullPath(p);
   if(full.StartsWith(@"\\")||full.AsSpan(2).Contains(':')||
      full.Split(Path.DirectorySeparatorChar).Any(segment=>segment.EndsWith('.')||segment.EndsWith(' ')||
          System.Text.RegularExpressions.Regex.IsMatch(segment,@"^[^ .]{1,6}~[0-9]+(\.[^.]{1,3})?$")))
       throw new IOException("路径疑似别名或非本地文件，请选择完整本地路径。");
   RejectLinks(p);
  }
  var target=Path.GetFullPath(output);if(File.Exists(target)||Directory.Exists(target))throw new IOException("输出已存在，禁止覆盖");
  foreach(var input in new[]{source,tail}){
   if(!File.Exists(input))throw new FileNotFoundException("缺少输入",input);
   var directory=Path.GetDirectoryName(Path.GetFullPath(input))!;
   if(!Path.EndsInDirectorySeparator(directory))directory+=Path.DirectorySeparatorChar;
   if(target.StartsWith(directory,StringComparison.OrdinalIgnoreCase)&&
      (!localTail||input==source))throw new IOException("输出不能位于源目录或其子目录");
  }
 }
 // The generic renderer also serves small diagnostic clips. Programme jobs validate
 // both ends under the same file handles used for rendering and publication.
 public Task<RenderEvidence> Render(string source,string tail,string output,CancellationToken cancel=default,
        Func<bool>? allowPublish=null,RenderPreferences? settings=null)=>
     RenderCore(source,tail,output,cancel,allowPublish,settings,false);
 internal Task<RenderEvidence> RenderProgramme(string source,string tail,string output,CancellationToken cancel=default,
        Func<bool>? allowPublish=null,RenderPreferences? settings=null)=>
     RenderCore(source,tail,output,cancel,allowPublish,settings,true);
 async Task<RenderEvidence> RenderCore(string source,string tail,string output,CancellationToken cancel,
        Func<bool>? allowPublish,RenderPreferences? settings,bool programme){
  using var fence=MediaWorkScope.Link(cancel);cancel=fence.Token;
  cancel.ThrowIfCancellationRequested();
  settings??=RenderPreferences.Default;
  if(!Enum.IsDefined(settings.Speed))throw new InvalidDataException("未知显卡速度档位。");
  if(!Enum.IsDefined(settings.Route))throw new InvalidDataException("未知媒体处理方式。");
  settings.Timeline.CheckName(output);
  if(settings.Timeline!=TimelineRecipe.Short&&new[]{source,tail}.Any(x=>
       Path.GetFileName(output).Equals(Path.GetFileName(x),StringComparison.OrdinalIgnoreCase)))
      throw new IOException("独立配方不能与输入文件同名。");
  if(settings.Factor is <1 or >51)throw new ArgumentOutOfRangeException(nameof(settings));
  source=Path.GetFullPath(source);tail=Path.GetFullPath(tail);output=Path.GetFullPath(output);
  void CheckTarget()=>CheckOutput(source,tail,output,programme&&
      LocalEpisodeRender.PinnedTailAllowed(ScheduledTail,tail,RenderWorkspace,output));
  CheckTarget();cancel.ThrowIfCancellationRequested();
  await CheckSourceIdentity(source,cancel);
  // Keep immutable handles from probing through final publication.
  using var holdSource=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read);
  using var holdTail=File.Open(tail,FileMode.Open,FileAccess.Read,FileShare.Read);
  var left=await Probe(source,cancel);
  if(programme)ProgrammeQuality.Require(left.Width,left.Height);
  var right=await Probe(tail,cancel);
  if(!left.Audio||!right.Audio)throw new MediaIntegrityException("输入缺少音轨，需明确选择补静音配方。");
  string factor=settings.Factor.ToString(CultureInfo.InvariantCulture);
  var a=Convert.ToHexString(await SHA256.HashDataAsync(holdSource,cancel));
  if(programme)await ProgrammeAdGuard.RequirePinned(holdSource,ffmpeg,left,a,cancel,RenderProgress).ConfigureAwait(false);
  var b=Convert.ToHexString(await SHA256.HashDataAsync(holdTail,cancel));
  var folder=RenderWorkspace??Path.GetDirectoryName(output)!;
  RejectLinks(folder);
  Directory.CreateDirectory(folder);
  RejectLinks(folder);
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  RejectLinks(output);
  var stem=Path.Combine(folder,".xuji-render-"+Guid.NewGuid().ToString("N"));
  var width=left.Width-left.Width%2;var height=left.Height-left.Height%2;
  if(width<2||height<2)throw new InvalidDataException("源文件画幅异常");
  string Fit()=>$"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1";
  var gpu=settings.Route==RenderRoute.Nvenc;
  var cq=RenderRoutes.SelectCq(settings.Factor,left,right);
  var tailCq=RenderRoutes.SelectCq(settings.Factor,right);
  var recipe=gpu?NvencPipeline.Recipe:"标准化软编";
  var gpuDetail=$"NVIDIA NVDEC 硬解 · H.264 NVENC {settings.Speed.Label()} · CQ {cq}";
  // Hold the exact verified bytes through hashing and the final publication decision.
  FileStream? verified=null;
  async Task<MediaInfo> Verify(string path,bool samples=false){
   verified?.Dispose();
   RejectLinks(path);
   verified=File.OpenRead(path);
   return await VerifyMedia(path,source,tail,left,right,samples,cancel,gpu);
  }
  try{
  var temporary=stem+".mp4";
  MediaInfo? info=null;
  // Mapping only video and audio does not disable the MP4 muxer's
  // automatic chapter/timecode tracks. Apply this to every output route.
  string[] cleanTracks=["-map_metadata","-1","-map_chapters","-1","-write_tmcd","0"];
  string[] EncodeArgs(string file,bool vulkan,bool resident=false){
   var decode=vulkan?"hwdownload,format=nv12,":"";
   // Some HLS encoders begin with unspecified colour metadata and switch to
   // BT.709 mid-episode. Rebuilding this graph resets both STARTPTS and concat,
   // dropping elapsed time. Keep the graph and align packet gaps to the clock.
   const string sound=NvencPipeline.Sound;
   if(gpu){
    string Video(int n,MediaInfo input)=>$"[{n}:v:0]{NvencPipeline.Fit(input,width,height,resident)},fps=24000/1001,setpts=PTS-STARTPTS[v{n}]";
    var graph=$"{Video(0,left)};{Video(1,right)};[0:a:0]{sound}[a0];[1:a:0]{sound}[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
    return ["-nostdin","-v","error","-n",..NvencPipeline.Device,..NvencPipeline.Decode(left,resident),"-i",source,
       ..NvencPipeline.Decode(right,resident),"-i",tail,"-filter_complex",graph,"-map","[v]","-map","[a]",
       ..cleanTracks,..NvencPipeline.Encode(cq,settings.Speed),"-c:a","aac","-b:a","192k","-movflags","+faststart",file];
   }
   var filter=$"[0:v:0]{decode}scale={width}:{height},setsar=1,fps=24000/1001,setpts=PTS-STARTPTS[v0];[1:v:0]{Fit()},fps=24000/1001,setpts=PTS-STARTPTS[v1];[0:a:0]{sound}[a0];[1:a:0]{sound}[a1];[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
   string[] hw=vulkan?["-hwaccel","vulkan","-hwaccel_output_format","vulkan"]:["-hwaccel","none"];
   return ["-nostdin","-v","error","-n","-filter_complex_threads","2",..hw,"-threads:v","2","-reinit_filter:v","0","-protocol_whitelist","file","-i",source,
       "-threads:v","2","-reinit_filter:v","0","-protocol_whitelist","file","-i",tail,"-filter_complex",filter,"-map","[v]","-map","[a]",
       ..cleanTracks,"-c:v","libx264","-threads:v","2","-crf",factor,"-preset","fast","-pix_fmt","yuv420p","-c:a","aac","-movflags","+faststart",file];
  }
  Task GpuEncode(string path,Func<bool,string[]> args,bool resident,string label,double seconds)=>
      NvencPipeline.RenderAsync(ffmpeg,path,args,resident,cancel,EncodeProgress.Create(RenderProgress,label,seconds),RenderProgress);
  var detail=gpu?gpuDetail:"FFmpeg 软解 · x264";
  if(!gpu&&!RenderRoutes.StandardHeight(left.Height)){
   detail=$"非标高度 {left.Height}，直接使用 FFmpeg 软解 · x264";
  }else if(settings.Route is RenderRoute.Resolve or RenderRoute.Vulkan){
   cancel.ThrowIfCancellationRequested();
   var viaResolve=settings.Route==RenderRoute.Resolve;
   var alternate=stem+(viaResolve?".resolve.mp4":".vulkan.mp4");
   if(viaResolve&&ResolveAdapter==null)detail="Resolve 未连接，改用 FFmpeg 软解 · x264";
   else try{
    if(viaResolve){
     var request=new ResolveRenderRequest(source,tail,alternate,a,b,left,right,settings);
     await ResolveAdapter!.RenderAsync(request,cancel);
    }else{
     var args=EncodeArgs(alternate,true);
     if(VulkanExecutor!=null)await VulkanExecutor(args,cancel);
     else await Run(ffmpeg,args,cancel);
    }
    cancel.ThrowIfCancellationRequested();
    var candidate=await Verify(alternate,true);
    info=candidate;
    temporary=alternate;
    recipe=viaResolve?"Resolve 适配器出片":"Vulkan 解码 · x264 软编";
    detail=viaResolve?"Resolve 返回文件已复验":"FFmpeg Vulkan 硬解 · x264";
   }catch(Exception e) when(e is IOException or InvalidOperationException or InvalidDataException or
        UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception or
        JsonException or FormatException or KeyNotFoundException or NotSupportedException or
        System.Security.Cryptography.CryptographicException or System.Security.SecurityException){
    cancel.ThrowIfCancellationRequested();
    detail=(viaResolve?"Resolve 适配器":"Vulkan 硬解")+$"失败（{(e is MediaIntegrityException?e.Message:e.GetType().Name)}），回退 FFmpeg 软解 · x264";
   }
  }else if(settings.PreferCopy&&left.CanCopy&&Path.GetExtension(source).Equals(".mp4",StringComparison.OrdinalIgnoreCase)){
   var adapted=stem+".tail.mp4";
   var manifest=stem+".ffconcat";
   var fast=stem+".copy.mp4";
   var reuse=gpu?TailReuse:null;
   using var cached=reuse is {} session?await session.Buffer.AcquireAsync(b,ffmpeg,left,settings.Speed,tailCq,session.Root,cancel):null;
   bool reused=false;
   try{
    reused=cached?.TryReuse(adapted)==true;
    RenderProgress?.Report(reused?"正片保留原码流，已复用本轮核验过的相同片尾。":"正片保留原码流，正在适配片尾…");
    if(gpu&&!reused)await GpuEncode(adapted,resident=>["-nostdin","-v","error","-n",..NvencPipeline.Device,
         ..NvencPipeline.Decode(right,resident),"-i",tail,"-map","0:v:0","-map","0:a:0",
         "-vf",NvencPipeline.Fit(right,width,height,resident)+",fps="+left.NominalFrameRate,
         ..NvencPipeline.Encode(tailCq,settings.Speed),"-video_track_timescale",left.TimeScale.ToString(CultureInfo.InvariantCulture),
         ..cleanTracks,
         "-c:a","aac","-b:a","192k","-ar",left.AudioRate,"-ac",left.Channels.ToString(CultureInfo.InvariantCulture),adapted],
         NvencPipeline.CanStayOnGpu(right,width,height),$"NVENC 片尾 · {settings.Speed.Label()} · CQ {tailCq}",right.Duration);
    else if(!gpu)await Run(ffmpeg,["-nostdin","-v","error","-n","-filter_threads","2","-threads:v","2","-protocol_whitelist","file","-i",tail,
         "-map","0:v:0","-map","0:a:0","-vf",Fit()+",fps="+left.NominalFrameRate,
         "-c:v","libx264","-threads:v","2","-pix_fmt","yuv420p","-crf",factor,"-preset","fast","-video_track_timescale",left.TimeScale.ToString(CultureInfo.InvariantCulture),
         ..cleanTracks,"-c:a","aac","-ar",left.AudioRate,"-ac",left.Channels.ToString(CultureInfo.InvariantCulture),adapted],cancel);
    if(!reused)cached?.PinNew(adapted);
    static string Item(string file){
        if(file.IndexOfAny(['\n','\r'])>=0)throw new InvalidDataException("路径含换行");
        return "file 'file:"+file.Replace('\\','/').Replace("'","'\\''")+"'\n";
    }
    await using(var writer=new FileStream(manifest,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
        await writer.WriteAsync(System.Text.Encoding.UTF8.GetBytes("ffconcat version 1.0\n"+Item(source)+Item(adapted)),cancel);
    }
    RenderProgress?.Report("正在拼接正片与片尾，整理视频索引…");
    await Run(ffmpeg,["-nostdin","-v","error","-n","-protocol_whitelist","file","-f","concat","-safe","0",
         "-i",manifest,"-map","0:v:0","-map","0:a:0",..cleanTracks,"-c","copy","-movflags","+faststart",fast],cancel);
    if(reused)cached!.ReleaseInput();
    RenderProgress?.Report("拼接已完成，正在检查整片画面、音轨和时长…");
    var candidate=await Verify(fast);
    if(candidate.Channels!=left.Channels||candidate.AudioRate!=left.AudioRate)throw new InvalidDataException("快速拼接音轨不符");
    info=candidate;temporary=fast;recipe=NvencPipeline.CopyRecipe;detail=gpu?$"正片流拷贝，尾段 NVIDIA NVDEC 硬解 · H.264 NVENC {settings.Speed.Label()} · CQ {tailCq}":"FFmpeg 正片流拷贝，仅重编尾段";
    if(reused)detail+=" · 复用本轮片尾";
    else cached?.Remember();
   }catch(Exception e) when(e is not GpuRenderException&&e is IOException or InvalidDataException or JsonException or FormatException){
    cancel.ThrowIfCancellationRequested();
    if(reused)cached?.Forget();
    if(gpu){detail="快速拼接未通过校验，整片改用 "+gpuDetail;RenderProgress?.Report(detail);}
    else{recipe="快速校验未通过，回退标准化软编";detail="快速模式校验失败，回退 FFmpeg 软解 · x264";}
   }
   if(info!=null){
    // Only our own transient intermediates. Failure remnants stay for diagnosis.
    cached?.ReleaseInput();
    File.Delete(manifest);File.Delete(adapted);
   }
  }
  if(info==null){
   cancel.ThrowIfCancellationRequested();
   if(gpu)await GpuEncode(temporary,resident=>EncodeArgs(temporary,false,resident),
       NvencPipeline.CanStayOnGpu(left,width,height)&&NvencPipeline.CanStayOnGpu(right,width,height),
       $"NVENC 出片 CQ {cq} · {settings.Speed.Label()}",left.Duration+right.Duration);
   else await Run(ffmpeg,EncodeArgs(temporary,false),cancel);
   RenderProgress?.Report("编码已完成，正在全片解码检查画面、音轨和时长…");
   info=await Verify(temporary);
  }
  if(programme)ProgrammeQuality.Require(info.Width,info.Height);
  CheckTarget();
  var digest=Convert.ToHexString(await SHA256.HashDataAsync(verified!,cancel));
  cancel.ThrowIfCancellationRequested();
  if(allowPublish!=null&&!allowPublish())throw new OperationCanceledException("发布前任务已停止");
  await CheckSourceIdentity(source,cancel);
  cancel.ThrowIfCancellationRequested();
  CheckTarget();
  cancel.ThrowIfCancellationRequested();
  verified!.Dispose();
  File.Move(temporary,output,false);
  return new(output,a,b,digest,info){Recipe=recipe,Factor=settings.Factor,Timeline=settings.Timeline,Route=settings.Route,RouteDetail=detail,
      Integrity=temporary==stem+".mp4"||temporary==stem+".copy.mp4"?DecodeProof:SampleProof};
  }finally{verified?.Dispose();}
 }
}
