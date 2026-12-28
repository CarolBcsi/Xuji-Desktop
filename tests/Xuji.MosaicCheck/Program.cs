using System.Diagnostics;
using System.Security.Cryptography;
using Xuji.Core;
using Xuji.Mosaic;

if(args is ["--gpu-policy-check"]){
    // No model load, media decode, GPU dispatch, or user data in this test.
    GpuPolicyChecks.Run();
    return;
}
if(args is ["--gpu-probe",var probe,var models]){
    GpuPolicyChecks.Probe(probe,models);
    return;
}
if(args is ["--gpu-codec",var tool,var sample,var samplePreview]){
    var movie=new MosaicVideo(tool,sample,samplePreview,640,360,"24/1",2);
    var codecReport=movie.ProcessVideo(_=>[(160,220,40,40,.95f)],_=>{});
    if(codecReport.Frames!=48||codecReport.MaskedFrames!=48||!File.Exists(samplePreview))throw new Exception("preview failed");
    Console.WriteLine("PASS 48 frames CUDA decode, synthetic masks, NVENC preview");
    return;
}
if(args is not [var encoder,var scratch]||!Path.IsPathFullyQualified(scratch)||
   Path.GetPathRoot(scratch)!.Equals(@"C:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Supply absolute FFmpeg path and a non-system temporary directory.");
var folder=Path.Combine(scratch,"mosaic-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
RuntimePaths.TestDirectory=folder;
var input=Path.Combine(folder,"示例 01.mp4");
void Check(bool ok,string label){
    if(!ok)throw new Exception("FAIL "+label);
    Console.WriteLine("PASS "+label);
}
async Task Reject(Func<Task> action,string label){
    try{await action();}catch(InvalidDataException){Check(true,label);return;}
    throw new Exception("Expected rejection "+label);
}
byte[] FF(params string[] options){
    var info=new ProcessStartInfo(encoder){CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true};
    foreach(string arg in new[]{"-v","error","-nostdin","-threads","2"})info.ArgumentList.Add(arg);
    if(options is ["-i",_,..]&&!options.Contains("0:a:0"))
        foreach(var arg in MosaicGpu.Decode)info.ArgumentList.Add(arg);
    foreach(string arg in options)info.ArgumentList.Add(arg);
    using var p=Process.Start(info)!;
    using var copy=new MemoryStream();
    p.StandardOutput.BaseStream.CopyTo(copy);
    p.WaitForExit();
    if(p.ExitCode!=0)throw new InvalidDataException("FFmpeg error");
    return copy.ToArray();
}
string Hash(string path){
    using var f=File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(f));
}
var raw=new float[8400*7];
for(int i=0;i<4;i++){
    raw[i]=i<2?102+i:200*i;
    raw[8400+i]=200;
    raw[16800+i]=raw[25200+i]=50;
    raw[(4+i%3)*8400+i]=.7f;
}
Check(AnimeDetector.Decode(raw).Count==3,"three classes and duplicate overlap");
raw[4*8400]=float.NaN;
await Reject(()=>Task.FromResult(AnimeDetector.Decode(raw)),"invalid scores");
await StickerChecks.Run(encoder,folder,Check,Reject,FF);
PrecisionChecks.Run(encoder,folder,Check,FF);
CrossChecks.Run(Check);
CrossDetectorChecks.Run(Check);
HighResolutionChecks.Run(Check);
IndependentChecks.Run(Check);
OffsetChecks.Run(Check);
if(Environment.GetEnvironmentVariable("XUJI_TEST_DETAIL_MODEL") is {} xlFile){
    using var actual=new HighResolutionDetector(xlFile,true);
    Check(actual.Detect(new byte[1280*1280*3]).Count==0,"XL real inference on blank frame via "+actual.Device);
}
TraceChecks.Run(folder,Check);
TraceChecks.Replay(folder,encoder,FF,Check);
FF("-f","lavfi","-i","testsrc2=size=1920x1080:rate=24000/1001","-f","lavfi","-i","anullsrc=r=48000:cl=stereo",
    "-t","20","-c:v","h264_nvenc","-preset","p4","-c:a","aac","-n",input);
string original=Hash(input);
var timer=Stopwatch.StartNew();
var empty=await AnimeMosaic.RunAsync(input,encoder,folder,new Progress<string>(),default);
Check(empty.Regions==0&&empty.File==""&&Hash(input)==original,$"real detector, no copy on negative {timer.Elapsed.TotalSeconds:F2}s");
var dualEmpty=await AnimeMosaic.RunAsync(input,encoder,folder,new Progress<string>(),default,
    new Xuji.Core.MosaicOptions("马赛克 · 双模型 · 减少误遮",null,false,true));
Check(dualEmpty.Regions==0&&dualEmpty.File==""&&Hash(input)==original&&dualEmpty.Summary.Contains("动漫与人脸复核"),
    "local helper with both base detectors and two review models, no changes on a negative clip");
using(var cts=new CancellationTokenSource()){
    try{
        await AnimeMosaic.RunAsync(input,encoder,folder,new Progress<string>(s=>{if(s.Contains("已处理"))cts.Cancel();}),cts.Token);
        throw new Exception("Did not cancel");
    }catch(OperationCanceledException){Check(Hash(input)==original,"cancel subprocess without changing source");}
}
var job=Path.Combine(MediaLibraryPaths.MediaWorkRoot,"单集打码",Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(job);
string video=Path.Combine(job,"打码预览.mp4");
int count=0;
timer.Restart();
var report=new MosaicVideo(encoder,input,video,1920,1080,"24000/1001",20.02)
    .ProcessVideo(_=>count++ is >=100 and <=299?[(100,180,280,220,.9f)]:[],_=>{});
Check(report.Frames==480&&report.Regions==200&&report.MaskedFrames==208,$"synthetic masks and temporal padding {timer.Elapsed.TotalSeconds:F2}s");
var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
var before=await engine.Probe(input);
var after=await engine.Probe(video);
Check(before.AudioLength==after.AudioLength&&before.VideoLength==after.VideoLength&&before.Width==after.Width&&
    before.Height==after.Height&&before.Channels==after.Channels&&before.AudioRate==after.AudioRate,"duration, geometry and audio");
byte[] Sample(string file,int frame,int x)=>FF("-i",file,"-vf",$"select=eq(n\\,{frame}),crop=324:324:{x}:216,format=gray",
    "-an","-frames:v","1","-f","rawvideo","pipe:1");
double Difference(int frame,int x){
    var a=Sample(input,frame,x);var b=Sample(video,frame,x);
    if(a.Length!=324*324||b.Length!=a.Length)throw new Exception("Frame read failed");
    return a.Zip(b,(l,r)=>Math.Abs(l-r)).Average();
}
var inside=Difference(142,324);var outside=Difference(142,1512);var previous=Difference(42,324);
Check(inside>1&&inside>3*outside&&inside>3*previous,$"visible local change {inside:F3}, outside {outside:F3}, unrelated {previous:F3}");
var result=new AnimeMosaicResult(input,original,video,Hash(video),report.Regions,report.Summary);
var tracePath=Path.Combine(job,"区域记录.csv");
await File.WriteAllTextAsync(tracePath,"proof only");
var precisionStyle=new Xuji.Core.MosaicOptions("马赛克 · 双模型 · 减少误遮",null,false,true);
var preview=result with{Style=precisionStyle.Style,TraceHash=Hash(tracePath)};
var oldTrace=preview with{TraceHash=null,File=preview.File+".comparison"};
Check(AnimeMosaic.ComparisonTrace(preview,oldTrace,Hash(tracePath))==oldTrace&&
    AnimeMosaic.ComparisonTrace(preview,oldTrace with{SourceHash="foreign"},Hash(tracePath))==null&&
    AnimeMosaic.ComparisonTrace(preview,oldTrace with{TraceHash=new string('0',64)},Hash(tracePath))==null&&
    AnimeMosaic.ComparisonTrace(preview,preview,Hash(tracePath))==null,
    "only compare a distinct preview of the same original with the requested digest");
using(var data=await AnimeMosaic.PinTrace(preview,precisionStyle,input,original,default))
    Check(data!=null&&data.Name==tracePath,"scan cache pinned to original, preview and trace");
Check(await AnimeMosaic.PinTrace(preview,precisionStyle,input,"different",default)==null&&
    await AnimeMosaic.PinTrace(preview,precisionStyle with{Tiled=true},input,original,default)==null&&
    await AnimeMosaic.PinTrace(preview with{ResultHash="changed"},precisionStyle,input,original,default)==null&&
    await AnimeMosaic.PinTrace(preview with{TraceHash=null},precisionStyle,input,original,default)==null,
    "changed source, model, preview or missing fingerprint triggers rescan");
await File.AppendAllTextAsync(tracePath,"changed");
Check(await AnimeMosaic.PinTrace(preview,precisionStyle,input,original,default)==null,"changed scan record triggers rescan");
await Reject(()=>AnimeMosaic.ApplyAsync(result with{SourceHash="changed"},default),"changed original");
await Reject(()=>AnimeMosaic.ApplyAsync(result with{ResultHash="changed"},default),"changed preview");
await Reject(()=>AnimeMosaic.ApplyAsync(result with{Regions=0},default),"zero hits");
var backup=await AnimeMosaic.ApplyAsync(result,default);
Check(Hash(input)==result.ResultHash&&Hash(backup)==original&&Hash(video)==result.ResultHash,"replaced source, verified separate backup");
await Reject(()=>AnimeMosaic.ApplyAsync(result,default),"stale confirmation");
Check(!Directory.GetFiles(folder,"*.tmp",SearchOption.AllDirectories).Any()&&
      !Directory.GetFiles(folder,"处理中.mp4",SearchOption.AllDirectories).Any(),"no partial videos");
Console.WriteLine("PASS all mosaic checks");
