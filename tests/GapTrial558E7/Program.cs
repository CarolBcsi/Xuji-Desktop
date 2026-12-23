using System.Text.Json;
using Xuji.Core;
const string root=@"E:\Snow Output",file="《恐怖收集者》第7集.mp4";
const string exe=@"D:\FFmpegFreeUI\FFmpeg\ffmpeg.exe";
var folder=Path.Combine(root,"序集桌面版","tests","GapTrial558","local","E7");
var source=Path.Combine(root,"下载","恐怖收集者",file);
var output=Path.Combine(folder,file);
var tail=Path.Combine(root,"快速上传.mp4");
var staged=Path.Combine(folder,"input","tail.mp4");
foreach(var path in new[]{source,folder,output,tail,staged,exe})MediaEngine.RejectLinks(path);
RuntimePaths.TestDirectory=folder;
Environment.SetEnvironmentVariable("TEMP",folder);
Environment.SetEnvironmentVariable("TMP",folder);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(20));
var ct=timeout.Token;
var engine=new MediaEngine(exe,Path.Combine(Path.GetDirectoryName(exe)!,"ffprobe.exe"));
using var pin=File.OpenRead(source);
using var ending=File.OpenRead(tail);
var input=await engine.Probe(source,ct);
var last=await engine.Probe(tail,ct);
if(pin.Length!=307199176||ending.Length!=142147032||Math.Abs(input.Duration-1503.146667)>.1||last.Duration is <544 or >546||!input.Audio||input.Width!=1920||input.Height!=1080)throw new InvalidDataException();
void Save(string name,byte[] data){
 var path=Path.Combine(folder,name);
 MediaEngine.RejectLinks(path);
 using var file=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
 file.Write(data);
 file.Flush(true);
}
RenderEvidence evidence;
if(args is ["--covers"]){
 evidence=JsonSerializer.Deserialize<RenderEvidence>(File.ReadAllBytes(Path.Combine(folder,"evidence.json")))!;
 if(new FileInfo(output).Length!=975241405)throw new InvalidDataException();
}else{
if(File.Exists(output))throw new InvalidDataException();
Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
Save("input/tail.mp4",File.ReadAllBytes(tail));
using var hold=File.OpenRead(staged);
Console.WriteLine($"E7 {DateTimeOffset.Now:O} {input.Duration} + {last.Duration}");
evidence=await engine.Render(source,staged,output,ct,settings:RenderPreferences.Default with{Route=RenderRoute.Nvenc,PreferCopy=false});
Save("evidence.json",JsonSerializer.SerializeToUtf8Bytes(evidence));
}
var info=await engine.Probe(output,ct);
if(evidence.Route!=RenderRoute.Nvenc||evidence.Output!=output||!info.Audio||info.Width!=1920||info.Height!=1080||Math.Abs(info.Duration-input.Duration-last.Duration)>1)throw new InvalidDataException();
Console.WriteLine($"{DateTimeOffset.Now:O} PASS {evidence.RouteDetail} {info.Duration} {new FileInfo(output).Length}");
var scratch=Path.Combine(root,"临时验收-E7",Guid.NewGuid().ToString("N"));
MediaEngine.RejectLinks(scratch);
Directory.CreateDirectory(scratch);
var copy=ShelfFiles.Sample(scratch,file);
using var pinned=File.OpenRead(output);
File.Copy(output,copy,false);
VideoCoverFrame[] frames;
try{
 frames=await VideoCoverFrames.SampleAsync(exe,copy,ct,programmeSeconds:VideoCoverFrames.Duration(input));
}finally{
 File.Delete(copy);
 Directory.Delete(scratch);
}
if(frames.Length!=6||frames.Any(f=>f.Seconds>=VideoCoverFrames.Duration(input)))throw new InvalidDataException();
for(int i=0;i<frames.Length;i++){
 Save($"E7-{i+1}.jpg",frames[i].Jpeg);
 Console.WriteLine($"E7-{i+1} {frames[i].Seconds}");
}
Save("cover-times.json",JsonSerializer.SerializeToUtf8Bytes(frames.Select(f=>f.Seconds)));
