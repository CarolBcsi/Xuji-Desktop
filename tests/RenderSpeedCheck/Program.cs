using System.Diagnostics;
using System.Text.Json;
using Xuji.Core;

static void Check(bool condition,string message){
    if(!condition)throw new InvalidOperationException(message);
    Console.WriteLine("PASS "+message);
}
const string film="24000/1001";
const string rounded="1044510000/43564771";
Check(MediaEngine.CopyClockMatches(rounded,film,90000,34817,1452.159033),"全片仅差一个时间基刻度以内，可按标称帧率适配片尾");
Check(MediaEngine.CopyClockMatches("24/1","24/1",24000,0,double.NaN),"无帧数时保留原有严格相等策略");
Check(!MediaEngine.CopyClockMatches(rounded,film,90000,34816,1452.159033),"差一帧不放行");
Check(!MediaEngine.CopyClockMatches(rounded,film,90000,0,1452.159033),"未给出总帧数不按近似帧率放行");
Check(!MediaEngine.CopyClockMatches(rounded,film,90000,34817,1452.1593),"时长偏移过大不放行");
Check(!MediaEngine.CopyClockMatches("24/1",film,90000,34817,1452.159033),"24 与 23.976 不混同");
Check(!MediaEngine.CopyClockMatches("0/0","0/0",90000,100,1),"无效帧率不放行");
foreach(var speed in Enum.GetValues<RenderSpeed>()){
    var preset=speed switch{RenderSpeed.Fast=>"p3",RenderSpeed.Quality=>"p5",_=>"p4"};
    var options=NvencPipeline.Encode(25,speed);
    Check(options.Contains(preset)&&options[Array.IndexOf(options,"-cq")+1]=="25",speed.Label()+" 保留 CQ");
}
if(args.Length==0)return;
if(args is ["--chapters",var encoder,var scratch]){
    await ChapterCheck.Run(encoder,scratch,Check);
    return;
}
if(args[0]=="--cache"&&args.Length<=2){
    await SessionCheck.Run(args.Length==2?Path.GetFullPath(args[1]):null,Check);
    return;
}
if(args.Length is <4 or >6)throw new ArgumentException("ffmpeg 原片 片尾 独立空输出目录 [Balanced|Fast|Quality] [encode|reuse]");
var dir=Path.GetFullPath(args[3]);
if(Directory.Exists(dir)&&Directory.EnumerateFileSystemEntries(dir).Any())throw new IOException("测试目录必须为空");
var ffmpeg=Path.GetFullPath(args[0]);
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(dir,"test-db")).FullName;
var settings=RenderPreferences.Default with{
    Speed=args.Length>=5?Enum.Parse<RenderSpeed>(args[4]):RenderSpeed.Balanced,PreferCopy=args.Length<6||args[5]=="reuse"
};
using(var db=new Store(RuntimePaths.Database))db.SetRenderPreferences(settings);
var read=LocalEpisodeRender.AutomaticPreferences();
Check(read==settings,"自动化读取持久设置");
using var session=new RunTailBuffer();
bool repeated=args.Length==6&&args[5]=="reuse";
string? baseline=null;
for(int pass=0;pass<(repeated?2:1);pass++){
var watch=Stopwatch.StartNew();
var engine=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")){
    TailReuse=repeated?(session,dir):null,RenderProgress=new Meter(watch)};
var output=Path.Combine(dir,pass==0?"render.mp4":"repeat.mp4");
using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(15));
var evidence=await engine.RenderProgramme(args[1],args[2],output,cts.Token,settings:read);
watch.Stop();
var s=evidence.Media;
Console.WriteLine(JsonSerializer.Serialize(new{seconds=watch.Elapsed.TotalSeconds,bytes=new FileInfo(output).Length,s.Width,s.Height,
    s.Duration,s.VideoLength,s.AudioLength,s.VideoCodec,s.AudioCodec,s.FrameRate,evidence.RouteDetail,evidence.Integrity,evidence.Recipe},
    new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
Check(evidence.Integrity==MediaEngine.DecodeProof&&s.Audio&&ProgrammeQuality.MeetsMinimum(s.Width,s.Height),"整片音视频解码通过，画幅至少 1080p");
Check(evidence.RouteDetail.Contains(read.Speed.Label()),"回执记录本任务速度");
if(!read.PreferCopy)Check(evidence.Recipe==NvencPipeline.Recipe,"强制重编码不走拷贝");
if(read.PreferCopy&&(await engine.Probe(args[1])).CanCopy)Check(evidence.Recipe==NvencPipeline.CopyRecipe,"可拷贝原片按原始码流拼接");
if(repeated){
    Check(evidence.RouteDetail.Contains("复用本轮片尾")==(pass==1),"仅后续同配方任务复用编码结果");
    if(pass==0)baseline=evidence.OutputHash;
    else Check(evidence.OutputHash==baseline,"复用与首次出片逐字节相同");
}
}
session.Dispose();
Check(!Directory.EnumerateFiles(dir,".xuji-tail-*.tmp").Any(),"本次结束不保留临时片尾");
sealed class Meter(Stopwatch elapsed) : IProgress<string> {
    public void Report(string message)=>Console.WriteLine($"{elapsed.Elapsed.TotalSeconds:F2}s  {message}");
}
