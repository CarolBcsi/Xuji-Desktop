using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

const string root=@"E:\Snow Output",show="恐怖收集者",name="《恐怖收集者》第11集.mp4";
const string tailSha="4B4BC8A70218EC406C717357BD8A26E5844FDADFED75E7ABED2A10E48A6305AA";
const string ffmpeg=@"D:\FFmpegFreeUI\FFmpeg\ffmpeg.exe";
var folder=Path.Combine(root,"序集桌面版","tests","GapTrial558","local");
var raw=Path.Combine(root,"下载",show,name);
var destination=Path.Combine(root,"出片",show,name);
var tail=Path.Combine(root,"快速上传.mp4");
var staged=Path.Combine(folder,"tail.mp4");
var manifest=Path.Combine(folder,"evidence.json");
foreach(var path in new[]{raw,tail,folder,destination,manifest,staged,ffmpeg})MediaEngine.RejectLinks(path);
Directory.CreateDirectory(folder);
RuntimePaths.TestDirectory=folder;
Environment.SetEnvironmentVariable("TEMP",folder);
Environment.SetEnvironmentVariable("TMP",folder);
using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(45));
var ct=deadline.Token;
static void Need(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
async Task Save(string file,byte[] bytes){
    MediaEngine.RejectLinks(file);
    using var output=File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    await output.WriteAsync(bytes,ct);
    output.Flush(true);
}
var engine=new MediaEngine(ffmpeg,Path.ChangeExtension(Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe"),"exe"));
using var source=File.OpenRead(raw);
using var original=File.OpenRead(tail);
Need(original.Length==142147032&&Convert.ToHexString(await SHA256.HashDataAsync(original,ct))==tailSha,"片尾身份不符");
Need(source.Length==255033760,"原片长度不符");
var digest=Convert.ToHexString(await SHA256.HashDataAsync(source,ct));
var input=await engine.Probe(raw,ct);
var end=await engine.Probe(tail,ct);
Need(input.Width==1920&&input.Height==1080&&input.Audio&&Math.Abs(input.Duration-1503.146667)<.1&&end.Duration is >544 and <546,"原片或片尾信息变化");
var settings=RenderPreferences.Default with{Route=RenderRoute.Nvenc,PreferCopy=false};
RenderEvidence evidence;
if(args is ["--render"]){
    Need(!File.Exists(destination)&&!File.Exists(manifest),"成片或验收凭据已存在，禁止覆盖");
    if(!File.Exists(staged)){
        original.Position=0;
        using var copy=File.Open(staged,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        await original.CopyToAsync(copy,ct);
        copy.Flush(true);
    }
    using var pin=File.OpenRead(staged);
    Need(Convert.ToHexString(await SHA256.HashDataAsync(pin,ct))==tailSha,"隔离片尾不符");
    Console.WriteLine($"{DateTimeOffset.Now:O} NVENC 正片 {input.Duration:F3} 秒，片尾 {end.Duration:F3} 秒。原片 SHA-256 {digest}");
    evidence=await engine.Render(raw,staged,destination,ct,settings:settings);
    Need(evidence.Route==RenderRoute.Nvenc&&evidence.Output==destination&&evidence.SourceHash==digest&&evidence.TailHash==tailSha,"成片证据不符");
    await Save(manifest,JsonSerializer.SerializeToUtf8Bytes(evidence));
}else if(args is ["--verify"] or ["--handoff",_]){
    evidence=JsonSerializer.Deserialize<RenderEvidence>(File.ReadAllBytes(manifest))!;
}else throw new InvalidOperationException("仅支持 --render、--verify 或 --handoff 目录快照");
using var result=File.OpenRead(destination);
var sha=Convert.ToHexString(await SHA256.HashDataAsync(result,ct));
var info=await engine.Probe(destination,ct);
Need(evidence.SourceHash==digest&&evidence.OutputHash==sha&&evidence.TailHash==tailSha&&evidence.Route==RenderRoute.Nvenc&&
    evidence.Output==destination&&info.Audio&&info.Width==1920&&info.Height==1080&&Math.Abs(info.Duration-input.Duration-end.Duration)<1,"成片复核不符");
Console.WriteLine($"{DateTimeOffset.Now:O} PASS {evidence.RouteDetail} {result.Length} 字节 {info.Duration:F3} 秒 {sha}");
if(args is ["--render"]){
    var frames=await VideoCoverFrames.SampleAsync(ffmpeg,destination,ct,programmeSeconds:VideoCoverFrames.Duration(input));
    Need(frames.Length>0&&frames.All(f=>f.Seconds<VideoCoverFrames.Duration(input)),"候选封面异常");
    for(int i=0;i<frames.Length;i++){
        await Save(Path.Combine(folder,$"E11-{i+1}.jpg"),frames[i].Jpeg);
        Console.WriteLine($"PASS E11-{i+1}.jpg 取自正片 {frames[i].Seconds:F3} 秒");
    }
    await Save(Path.Combine(folder,"cover-times.json"),JsonSerializer.SerializeToUtf8Bytes(frames.Select(f=>f.Seconds)));
}
if(args is ["--handoff",var inventory]){
    const string collection="9426626";
    const int subject=613256,episode=11;
    var path=Path.GetFullPath(inventory);
    MediaEngine.RejectLinks(path);
    Need(Path.GetFileName(path)=="snapshot.json"&&Path.GetFileName(Path.GetDirectoryName(path)!).StartsWith("Xuji-AccountRead-")&&
         new FileInfo(path).Length is >0 and <16000000,"仅接受工作台只读目录快照");
    using var snapshot=JsonDocument.Parse(File.ReadAllBytes(path),new JsonDocumentOptions{AllowDuplicateProperties=false});
    var data=snapshot.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    Need(data.Pages==Math.Max(1,(data.Videos.Length+49)/50)&&data.Seasons.All(g=>g.Complete&&g.Members.Length==g.Count),"账号目录不完整");
    var group=data.Seasons.Single(g=>g.Id.ToString()==collection);
    Need(group.State==0&&group.Title.Contains("【恐怖收集者】")&&group.Members.Length>0,"目标合集异常");
    var members=group.Members.Select(id=>data.Videos.Single(v=>v.Aid==id)).ToArray();
    Need(members.All(v=>v.Title.Contains(show)&&v.State==0),"标题或公开状态不符");
    int[] numbers=members.Select(v=>{
        var labels=NativeOrder.Labels.Matches(v.Title);
        if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out int n))throw new InvalidDataException("请核实成员集号");
        return n;
    }).Order().ToArray();
    Need(numbers.SequenceEqual([1,2,3,4,8,9,10]),"合集已变化，必须重新核对");
    var all=CreatorAutoSnapshot.Load(Path.Combine(root,"序集桌面版","artifacts","Creator-0.55.7")).Titles;
    var catalog=new CreatorTitleCatalog(all.Plans.Where(p=>p.Collection==collection).ToArray(),
        all.History.Where(p=>p.Collection==collection).ToArray());
    Need(catalog.Plans.Length==1&&catalog.Plans.Single().Show==show&&catalog.History.All(t=>t.Show==show)&&
        catalog.History.Select(x=>x.Episode).Order().SequenceEqual(Enumerable.Range(1,10)),"原合集模板或集号变化");
    var title=CreatorTitles.Suggest(collection,show,episode,all.Plans,all.History);
    Need(!title.Duplicate&&title.Title=="第11话『恐怖收集者』【简中字幕】","旧计划冲突或重复");
    var item=new CreatorQueueItem(0,collection,show,episode,title.Title,destination,"done","pending",false,false,false,false,null,false,numbers);
    // Hypothetical identity-only preflight. The exported row remains disabled.
    var check=CreatorDirectoryPlan.Evaluate(data,item with{Enabled=true},aliases:[show,"恐怖コレクター"]);
    Need(check.Action=="已匹配",check.Message);
    var points=JsonSerializer.Deserialize<double[]>(File.ReadAllBytes(Path.Combine(folder,"cover-times.json")))!;
    Need(points.Length==6&&points.All(t=>t>0&&t<VideoCoverFrames.Duration(input)),"封面数量或位置不符");
    var covers=points.Select((sec,i)=>{
        string file=Path.Combine(folder,$"E11-{i+1}.jpg");
        MediaEngine.RejectLinks(file);
        byte[] bytes=File.ReadAllBytes(file);
        Need(bytes.Length is >1024 and <2000000&&bytes[0]==255&&bytes[1]==216,"封面异常");
        return new{File=file,Seconds=sec,Sha256=Convert.ToHexString(SHA256.HashData(bytes))};
    }).ToArray();
    var handoff=new{
        Subject=subject,Season=1,Item=item,Titles=catalog,TitleBasis=title.Basis,Target=group.Title,DirectoryCaptured=data.Captured,
        Episodes=numbers,DirectoryAction=check.Action,UploadAuthorized=false,RequireCaptionReview=true,
        RawFile=raw,RawBytes=source.Length,RawSeconds=input.Duration,TailSeconds=end.Duration,Bytes=result.Length,
        Sha256=sha,Render=evidence,QualityCq=RenderRoutes.NvencCq(evidence.Factor),Covers=covers
    };
    var bytes=JsonSerializer.SerializeToUtf8Bytes(handoff,new JsonSerializerOptions{WriteIndented=true,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)});
    var handoffPath=Path.Combine(folder,"handoff.json");
    MediaEngine.RejectLinks(handoffPath);
    if(File.Exists(handoffPath))Need(File.ReadAllBytes(handoffPath).SequenceEqual(bytes),"交接内容有变化，拒绝覆盖");
    else await Save(handoffPath,bytes);
    Console.WriteLine($"PASS {title.Title} 目录核对 {check.Action} · {group.Id} · {covers.Length} 张封面 · 未授权上传");
}
