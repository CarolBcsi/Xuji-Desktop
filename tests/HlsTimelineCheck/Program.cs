using Xuji.Core;
using System.Net;
using System.Text;
using System.Globalization;

// Real, previously received TS packets via a local handler. Never request a site or replace an existing file.
if(args is not [var ffmpeg,var archive,var label,var countText,var secondsText])return 2;
var count=int.Parse(countText,CultureInfo.InvariantCulture);
var seconds=double.Parse(secondsText,CultureInfo.InvariantCulture);
var source=Directory.GetFiles(archive,"source.mp4",SearchOption.AllDirectories).Single();
var folder=Path.GetDirectoryName(source)!;
var files=Directory.GetFiles(folder,"??????.bin").Order(StringComparer.Ordinal).ToArray();
if(files.Length!=count||files.Where((p,i)=>Path.GetFileName(p)!=$"{i:D6}.bin").Any())throw new InvalidDataException("不是完整的同集分片目录");
RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji 线路复核 '").FullName;
Console.WriteLine("本机隔离目录 "+RuntimePaths.TestDirectory);
var probe=Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe");
var engine=new MediaEngine(ffmpeg,probe);
var before=await engine.Probe(source);
Console.WriteLine($"{label} 历史封装 {before.Duration:F6} 秒 · 已有分片 {files.Length} 份");
var manifest=new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:12\n");
// Only the packets and the total runtime were archived. Derive the per-cut lengths
// independently using ffprobe. Some 4 s target playlists have 0.4 s to 7.88 s cuts.
var starts=new double[count];
await Parallel.ForEachAsync(Enumerable.Range(0,count),new ParallelOptions{MaxDegreeOfParallelism=2},async(i,ct)=>{
    var text=await MediaEngine.Run(probe,["-v","error","-protocol_whitelist","file","-select_streams","v:0","-show_entries",
        "stream=start_time","-of","csv=p=0",files[i]],ct);
    starts[i]=double.Parse(text.Split('\n')[0].Trim(),CultureInfo.InvariantCulture);
});
for(int i=0;i<count;i++){
    var span=(i+1<count?starts[i+1]:starts[0]+seconds)-starts[i];
    if(span<=0||span>12)throw new InvalidDataException("分片时间轴不连续");
    manifest.Append(CultureInfo.InvariantCulture,$"#EXTINF:{span:F8},\n{i:D6}.ts\n");
}
Console.WriteLine("测试清单的每片时长取自 ffprobe 视频起始戳，按样本总时长收尾，未访问原站。");
manifest.Append("#EXT-X-ENDLIST\n");
using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(4));
var handler=new Replay(files);
var uri=new Uri("https://offline.example.org/parts/v.m3u8");
var output=await HlsDownload.DownloadCore(uri,manifest.ToString(),handler,RuntimePaths.TestDirectory,ffmpeg,new Reporter(),limit.Token);
Console.WriteLine("原片 "+output);
var info=await engine.Probe(output);
if(info.Width!=before.Width||info.Height!=before.Height||!info.Audio||Math.Abs(info.Duration-seconds)>0.30||handler.Requests!=count)
    throw new InvalidDataException($"{label} 拼接时长或分片数不符，期望 {seconds:F3} 秒，实际 {info.Duration:F3} 秒");
var again=new Replay(files);
var cached=await HlsDownload.DownloadCore(uri,manifest.ToString(),again,RuntimePaths.TestDirectory,ffmpeg,null,limit.Token);
if(again.Requests!=0||cached!=output)throw new InvalidDataException("已完成的本机完整片不应重新接收");
Console.WriteLine($"PASS {label} {count} 片 · {info.Width}×{info.Height} · {info.Duration:F6} 秒 · 重开复核 0 次分片请求");
return 0;

sealed class Reporter:IProgress<string>{
    public void Report(string x){if(x.Contains("封装")||x.Contains("清单")||x.Contains("时间"))Console.WriteLine(x);}
}
sealed class Replay(string[] parts):HttpMessageHandler {
    public int Requests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        if(req.Method!=HttpMethod.Get||req.RequestUri?.Host!="offline.example.org"||
           !int.TryParse(Path.GetFileNameWithoutExtension(req.RequestUri.AbsolutePath),out int i)||i<0||i>=parts.Length||
           req.RequestUri.AbsolutePath!=$"/parts/{i:D6}.ts")throw new InvalidOperationException("仅允许读本机样本");
        Interlocked.Increment(ref Requests);
        return new(HttpStatusCode.OK){RequestMessage=req,Content=new ByteArrayContent(await File.ReadAllBytesAsync(parts[i],ct))};
    }
}
