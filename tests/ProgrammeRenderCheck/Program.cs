using System.Text.Json;
using Xuji.Core;

var folder=Directory.CreateTempSubdirectory("Xuji-ProgrammeRender-").FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(folder,"database")).FullName;
Console.WriteLine(folder);
var ffmpeg=Path.GetFullPath(args.Single());
var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
var engine=new MediaEngine(ffmpeg,probe);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var ct=timeout.Token;
string Out(string name)=>Path.Combine(folder,"output",name+".mp4");
Directory.CreateDirectory(Path.Combine(folder,"output"));
static void Check(bool ok,string label){
    if(!ok)throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
}
async Task<string> Clip(string size){
    var input=Directory.CreateDirectory(Path.Combine(folder,"input")).FullName;
    string file=Path.Combine(input,size+".mp4");
    await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-filter_threads","1",
        "-f","lavfi","-i",$"testsrc2=size={size}:rate=24",
        "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1",
        "-c:v","h264_nvenc","-preset","p2","-pix_fmt","yuv420p","-c:a","aac","-threads:a","1",file],ct);
    return file;
}
async Task Refused(Func<Task> run,string dimensions,string output,string label){
    try{await run();throw new Exception("未拒绝 "+label);}
    catch(InvalidDataException e)when(e.Message.Contains("1080p")&&e.Message.Contains(dimensions)){
        Check(!File.Exists(output),label+"，未生成成片");
    }
}
var tail=await Clip("640x360");
var low=await Clip("1280x720");
var narrow=await Clip("1918x1080");
var shortVideo=await Clip("1920x1078");
var full=await Clip("1920x1080");
var settings=RenderPreferences.Default with{PreferCopy=false};
Check(ProgrammeQuality.MeetsMinimum(3840,2160)&&ProgrammeQuality.MeetsMinimum(1920,1080)&&
    !ProgrammeQuality.MeetsMinimum(1919,1080)&&!ProgrammeQuality.MeetsMinimum(1920,1079),"宽和高分别满足最低值，允许更高清晰度");
var output=Out("low");
await Refused(()=>engine.RenderProgramme(low,tail,output,ct,settings:RenderPreferences.Default),"1280×720",output,"快速拼接拒绝低清原片");
await Refused(()=>CreatorCut.Render(new(narrow,"",output,0,null,22),ffmpeg,ct),"1918×1080",output,"无尾段精剪拒绝宽度不足");
await Refused(()=>VideoCoverFrames.RenderRevisionAsync(new(shortVideo,tail,output,0,null,22),ffmpeg,ct),
    "1920×1078",output,"带尾段修订拒绝高度不足");
var independent=Path.Combine(folder,"independent");
var selected=(tail,MediaEngine.Hash(tail));
await Refused(()=>PublicVodRender.RenderAsync(low,independent,ffmpeg,ct,selected),"1280×720",
    Path.Combine(independent,Path.GetFileName(low)),"独立出片拒绝低清原片");
var direct=await PublicVodRender.RenderAsync(full,independent,ffmpeg,ct,selected);
Check(await engine.Probe(direct,ct) is {Width:1920,Height:1080,Duration:>1.9},"独立出片保留原生 1080p，允许低清尾段");
var edit=await CreatorCut.Render(new(full,"",Out("edit"),0,.75,22),ffmpeg,ct);
Check(edit is {SourceWidth:1920,SourceHeight:1080,Media.Width:1920,Media.Height:1080}&&edit.Source==full,
    "精剪凭据保留实测原片路径与原片、成片尺寸");

using var db=new Store(RuntimePaths.Database);
db.UpsertLibraryShow("demo","真实流程模拟","模拟番",[],"");
foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("demo",key,true);
db.SetRenderPreferences(settings);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
async Task<RenderJob> Run(string show,string file,string target){
    var id=db.EnqueueRender(show,file,tail,target,ffmpeg,probe);
    db.StartDrill();
    if(!await RenderQueueRunner.RunOne(RuntimePaths.Database,ct,db.Control().Generation))
        throw new InvalidOperationException("未领取测试任务");
    db.Stop();
    return db.RenderJobs().Single(x=>x.Id==id);
}
var blocked=await Run("demo",low,output);
Check(blocked.State=="needs_review"&&blocked.Error.Contains("1280×720")&&blocked.Error.Contains("1080p")&&
    !File.Exists(output)&&blocked.Evidence=="","Worker 拒绝 720p 且保留实测值");
var good=await Run("demo",full,Out("worker"));
Check(good.State=="completed"&&JsonSerializer.Deserialize<RenderEvidence>(good.Evidence) is
    {Route:RenderRoute.Nvenc,Media.Width:1920,Media.Height:1080},"Worker 硬编 1080p 正片与 360p 片尾");
await db.VerifyRenderReuse(good,ct);
Check(true,"原片与成片双端合格允许复用");
var sample=await Run(db.EnsureMediaFixture(),low,Out("sample"));
Check(sample.State=="completed"&&(await engine.Probe(sample.Output,ct)).Height==720,
    "仅离线的诊断样片按原尺寸保留");

// A legacy record with a plausible 1080p label must not mask a lower-resolution file.
async Task CheckLegacy(string source,string saved,string label){
    var path=Out(label);
    var id=db.EnqueueRender("demo",source,tail,path,ffmpeg,probe);
    db.StartDrill();
    var job=db.ClaimRender()??throw new InvalidOperationException("领取历史任务失败");
    File.Copy(saved,path);
    var evidence=JsonSerializer.Deserialize<RenderEvidence>(good.Evidence)! with{
        SourceHash=job.SourceHash,Output=path,OutputHash=MediaEngine.Hash(path)};
    db.FinishRender(job,evidence,"");
    db.Stop();
    var legacy=db.RenderJobs().Single(x=>x.Id==id);
    try{await db.VerifyRenderReuse(legacy,ct);throw new Exception("复用了旧低清媒体");}
    catch(InvalidDataException e)when(e.Message.Contains("1280×720")){
        Check(File.Exists(path)&&MediaEngine.Hash(path)==evidence.OutputHash,label+"拦截复用且保留原件");
    }
}
await CheckLegacy(low,good.Output,"低清原片");
await CheckLegacy(full,sample.Output,"低清成片");
