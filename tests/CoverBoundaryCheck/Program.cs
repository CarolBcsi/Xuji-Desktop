using Xuji.Core;
using System.Text.Json;

var root=Directory.CreateTempSubdirectory("Xuji-CoverBoundary-").FullName;
RuntimePaths.TestDirectory=root;
Console.WriteLine(root);
string ffmpeg=Path.GetFullPath(args.Single());
string probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct=timeout.Token;
void Check(bool ok,string label){
    if(!ok)throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
}
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
async Task<string> Clip(string name,bool ending){
    var file=Path.Combine(Folder("input"),name+".mp4");
    var image=ending?"color=red:size=640x360:rate=24":"testsrc2=size=1920x1080:rate=24,drawbox=0:0:100:100:blue:fill";
    await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-filter_threads","1",
        "-f","lavfi","-i",image,"-f","lavfi","-i","sine=frequency=440:sample_rate=48000",
        "-t",ending?"6":"2","-c:v","h264_nvenc","-preset","p2","-pix_fmt","yuv420p",
        "-c:a","aac","-threads:a","1",file],ct);
    return file;
}
async Task CheckFrames(string file,double? seconds,string label,Random? random=null){
    var frames=random==null?await VideoCoverFrames.SampleAsync(ffmpeg,file,ct,programmeSeconds:seconds)
        :await VideoCoverFrames.SampleCoreAsync(ffmpeg,file,ct,seconds,random);
    var points=string.Join(", ",frames.OrderBy(f=>f.Seconds).Select(f=>f.Seconds.ToString("F6")));
    Check(frames.Length==6,label+" · 正片应有六张，实际 "+frames.Length+" 张，取样点 "+points);
    Check(frames.All(f=>f.HardwareDecoded),label+" · 六张均通过 NVDEC 解码");
    Check(frames.All(f=>f.Seconds>0&&f.Seconds<seconds),label+" · 六张取样点均在正片时长内");
    for(int j=1;j<frames.Length;j++)
        if(frames.Take(j).Any(other=>frames[j].Jpeg.AsSpan().SequenceEqual(other.Jpeg)))
            throw new InvalidDataException(label+" · JPEG 内容重复");
    Check(frames.Select(f=>f.Seconds).Distinct().Count()==6,label+" · 六张 JPEG 和取样点各不相同");
    if(random is AdjacentSamples)
        Check(frames.Any(f=>Math.Abs(f.Seconds-.35425)<1e-6),label+" · 第二段只在本段中点补抽");
    int i=0;
    foreach(var frame in frames){
        var path=Path.Combine(Folder(label),$"{++i}.jpg");
        await File.WriteAllBytesAsync(path,frame.Jpeg,ct);
        var pixel=Path.ChangeExtension(path,"rgb");
        await MediaEngine.Run(ffmpeg,["-nostdin","-n","-v","error","-filter_threads","1","-threads:v","1",
            "-i",path,"-frames:v","1","-vf","crop=32:32:20:20,scale=1:1","-pix_fmt","rgb24","-threads:v","1","-f","rawvideo",pixel],ct);
        var rgb=File.ReadAllBytes(pixel);
        if(rgb.Length!=3||rgb[2]<180||rgb[0]>60)throw new InvalidDataException("抽帧进入红色片尾");
    }
    Check(i==6,label+" · 六张原图均含正片蓝色标记");
}
var source=await Clip("source",false);
var tail=await Clip("tail",true);
using var db=new Store(RuntimePaths.Database);
db.UpsertLibraryShow("demo","测试番","测试番",[],"");
foreach(string permission in new[]{"tracking","download","upload"})db.SetPermission("demo",permission,true);
db.SetRenderPreferences(new(false,24){Route=RenderRoute.Nvenc});
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
string output=Path.Combine(Folder("output"),"short.mp4");
db.EnqueueRender("demo",source,tail,output,ffmpeg,probe);
db.StartDrill();
if(!await RenderQueueRunner.RunOne(RuntimePaths.Database,ct,db.Control().Generation))
    throw new Exception(string.Join(" · ",db.PreviewDispatch(db.Dispatch()).Select(r=>r.Reason)));
db.Stop();
var job=db.RenderJobs().Single();
Check(job.State=="completed","GPU 短片拼接 "+job.Error);
var evidence=JsonSerializer.Deserialize<RenderEvidence>(job.Evidence)!;
double? span=await db.CoverProgrammeAsync(ffmpeg,output,evidence.OutputHash,ct);
Check(span is >1.98 and <2.03&&evidence.Media.Duration>7.98,"按成片凭据匹配 2 秒原件和 6 秒片尾");
await CheckFrames(output,span,"普通出片");
var revision=await VideoCoverFrames.RenderRevisionAsync(new(source,tail,Path.Combine(Folder("review"),"repair.mp4"),.5,1.8,24),ffmpeg,ct);
using var reopen=new Store(RuntimePaths.Database);
var edited=await reopen.CoverProgrammeAsync(ffmpeg,revision.Output,revision.Sha256,ct);
Check(edited==1.3&&revision.Media.Duration>7.2,"修订剪辑只保留正片 1.3 秒");
await CheckFrames(revision.Output,edited,"修订加长");
await CheckFrames(revision.Output,edited,"修订相邻取样",new AdjacentSamples());
Check(await reopen.CoverProgrammeAsync(ffmpeg,revision.Output,evidence.OutputHash,ct)==null,"不采信摘要不匹配的边界");
var old=await VideoCoverFrames.SampleAsync(ffmpeg,output,ct);
Check(old.Length>0,"旧成片仍保留普通候选");
var still=await VideoCoverFrames.SampleAsync(ffmpeg,tail,ct,programmeSeconds:6);
Check(still is [{HardwareDecoded:true}],"纯色静画仍去重，保留一张硬解候选");
foreach(double invalid in new[]{double.NaN,-1d,0d,double.PositiveInfinity}){
    try{await VideoCoverFrames.SampleAsync(ffmpeg,output,ct,invalid);throw new Exception("时长异常仍可抽帧");}
    catch(InvalidDataException){}
}
Check(true,"无效边界拒绝");
File.Move(source,Path.Combine(Folder("moved"),"source.mp4"));
Check(await reopen.CoverProgrammeAsync(ffmpeg,output,evidence.OutputHash,ct)==null,"缺少来源时不得声称已核实");
Check(await reopen.CoverProgrammeAsync(ffmpeg,revision.Output,revision.Sha256,ct)==1.3,"修订原片移走后仍可凭出片时记录核实");

// For a 1.3 s programme these first two seeks both decode frame 7 at 24 fps.
sealed class AdjacentSamples:Random {
    int slot;
    public override double NextDouble()=>slot++ switch{0=>.999,1=>.001,_=>.5};
}
