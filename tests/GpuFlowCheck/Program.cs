using System.Text.Json;
using Xuji.Core;

bool repeated=args is [_,_,"--repeat"];
if(args.Length!=2&&!repeated)throw new ArgumentException("请提供 ffmpeg.exe 和包含 506 秒画面参数变化的 MX 正片。");
var ffmpeg=args[0];var real=args[1];
var root=RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-GpuFlow-").FullName;
Console.WriteLine(root);
var media=Directory.CreateDirectory(Path.Combine(root,"media")).FullName;
var folder=Directory.CreateDirectory(Path.Combine(root,"cuts")).FullName;
var dest=Directory.CreateDirectory(Path.Combine(root,"render")).FullName;
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
var ct=timeout.Token;
var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
var engine=new MediaEngine(ffmpeg,probe);
void Check(bool ok,string name){
    if(!ok)throw new InvalidDataException(name);
    Console.WriteLine("PASS "+name);
}
using var db=new Store(RuntimePaths.Database);
Check(db.GetRenderPreferences().Route==RenderRoute.Nvenc,"新库默认 NVIDIA NVENC");
async Task<string> Tail(string name,int length,int hz,string size="640x480"){
    var file=Path.Combine(media,name);
    await NvencPipeline.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"testsrc2=size={size}:rate=30",
        "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t",length.ToString(),
        ..NvencPipeline.Encode(21),"-c:a","aac","-b:a","160k",file],ct);
    return file;
}
var shortTail=await Tail("快速上传.mp4",3,550);
var extended=await Tail("审核.mp4",5,650);
var longest=await Tail("新长审核.mp4",7,750,"1280x720");
var realInfo=await engine.Probe(real,ct);
Check(realInfo.Duration>514&&realInfo.Width==1920&&realInfo.Height==1080,"真实 MX 1080p 片段 499 到 514 秒");
var review=new NativeReview(1,1,1,1,"BV1234567890","第1话",0,false,"待回查","");
if(repeated){
    for(int i=1;i<=12;i++){
        var progress=new Reporter();
        var tail=i%2==0?extended:longest;
        var expected=i%2==0?20:22;
        var output=Path.Combine(folder,$"repeated-{i}.mp4");
        var run=await CreatorCut.Render(new(real,tail,output,499,514,20),ffmpeg,ct,progress);
        Check(progress.Gpu&&Math.Abs(run.Media.VideoLength-expected)<.1&&Math.Abs(run.Media.AudioLength-expected)<.1,
            $"重复精剪 {i} · CUDA 缩放{(i%2==0?"和补边":"")} · {run.Media.VideoLength:F3}/{run.Media.AudioLength:F3} 秒");
        File.Delete(output);
    }
    return;
}
string? fastSource=null;
foreach(var row in new NativeReview?[]{null,review.Observe(0,"通过").Observe(-2,"退回"),review.Observe(-2,"退回"),
    (review with {Attempt=1}).Observe(-2,"退回"),review.Observe(0,"稿件流量受影响 · 稿件中发现问题。")}){
    var tail=row==null?"":Path.Combine(media,row.Tail);
    var expected=15+(tail==""?0:(await engine.Probe(tail,ct)).Duration);
    var output=Path.Combine(folder,(row?.Restricted==true?"限流":row?.Action??"精剪")+".mp4");
    var progress=new Reporter();
    var clip=await CreatorCut.Render(new(real,tail,output,499,514,25){AutoQuality=true},ffmpeg,ct,progress);
    var info=clip.Media;
    Check(progress.Gpu&&Math.Abs(info.VideoLength-expected)<.1&&Math.Abs(info.AudioLength-expected)<.1&&
        Math.Abs(info.VideoLength-info.AudioLength)<.10&&info.Width==1920&&info.Height==1080&&
        info.VideoCodec=="h264"&&info.AudioCodec=="aac"&&info.PixelFormat=="yuv420p"&&MediaEngine.Hash(output)==clip.Sha256,
        $"{row?.Summary??"精剪"} GPU · 视频 {info.VideoLength:F3} 音频 {info.AudioLength:F3} 目标 {expected:F3} 秒");
    if(row==null)fastSource=clip.Output;
}
var direct=await engine.Render(fastSource!,shortTail,Path.Combine(dest,"copy.mp4"),ct);
Console.WriteLine("COPY "+direct.RouteDetail);
Check(direct.Route==RenderRoute.Nvenc&&direct.RouteDetail.Contains("NVENC")&&direct.Recipe==NvencPipeline.CopyRecipe,
    "兼容片源保留正片，只有片尾需要 NVENC 编码");
await engine.Inspect(fastSource!,shortTail,direct.Output,ct,true);
Check(true,"NVDEC 全片解码和正片、片尾画面、音轨抽检");
var reencode=await engine.Render(fastSource!,longest,Path.Combine(dest,"force-nvenc.mp4"),ct,
    settings:RenderPreferences.Default with{PreferCopy=false});
Check(reencode.Route==RenderRoute.Nvenc&&reencode.Recipe==NvencPipeline.Recipe&&
    new[]{24,25,26}.Any(cq=>reencode.RouteDetail.EndsWith($"CQ {cq}")),
    "强制整体 NVENC + 720p 片尾 CUDA 缩放");
await engine.Inspect(fastSource!,longest,reencode.Output,ct,true);
Check(true,"整片硬编完整性和抽检");
try{
    await NvencPipeline.Run(ffmpeg,["-nostdin","-v","error","-init_hw_device","cuda=none:999","-t","1","-i",fastSource!,
        ..NvencPipeline.Encode(21),"-f","null","-"],ct);
    throw new Exception("不可用设备被错误接受");
}catch(GpuRenderException e){Check(e.Message.Contains("未切换到 CPU"),"无效显卡设备明确报错，无静默软件重编");}
var cancelled=Path.Combine(dest,"cancel.mp4");
using var cancel=new CancellationTokenSource();
cancel.Cancel();
try{
    await CreatorCut.Render(new(real,"",cancelled,499,514,20),ffmpeg,cancel.Token);
    throw new Exception("取消被忽略");
}catch(OperationCanceledException){Check(!File.Exists(cancelled),"取消不发布成片");}
Console.WriteLine(JsonSerializer.Serialize(new { direct.RouteDetail, direct.Integrity, reencode.Recipe,root }));
sealed class Reporter:IProgress<string>{
    internal bool Gpu;
    public void Report(string text){if(text.Contains("NVIDIA NVENC"))Gpu=true;}
}
