using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xuji.Core;

var ff=Path.GetFullPath(args[0]);
var folder=Path.GetDirectoryName(Directory.GetFiles(args[1],"000000.bin",SearchOption.AllDirectories).Single())!;
var root=Path.GetFullPath(args[2]);
if(Directory.Exists(root))throw new InvalidDataException("需要新隔离目录");
RuntimePaths.TestDirectory=Directory.CreateDirectory(root).FullName;
string FileAt(int i)=>Path.Combine(folder,$"{i:D6}.bin");
var files=Directory.GetFiles(folder,"??????.bin").Order().ToArray();
if(files.Length!=710)throw new Exception("require 710");
var playlist=new StringBuilder("#EXTM3U\n#EXT-X-TARGETDURATION:2\n");
var audit=new HlsDownload.TsBoundary();
long bytes=0;
int packets=0;
for(int i=0;i<710;i++){
    var b=File.ReadAllBytes(FileAt(i));
    if(Convert.ToHexString(SHA256.HashData(b))!=File.ReadAllText(Path.ChangeExtension(FileAt(i),".sha256")))throw new Exception("hash");
    var marker=audit.Inspect(b,i);
    if(marker.Length>0)Console.WriteLine($"边界 {i} · {marker.Length/188} 个无负载包");
    for(int k=0;k<marker.Length;k+=188)
        if(marker[k]!=71||(marker[k+3]&48)!=32||marker[k+4]!=183||marker[k+5]!=128)throw new Exception("unsafe marker");
    packets+=marker.Length/188;
    bytes+=b.Length;
    playlist.Append($"#EXTINF:2.000000,\n{i:D6}.ts\n");
}
if(packets!=21)throw new Exception("unexpected reset count");
Console.WriteLine($"PASS 710 份原始摘要，{bytes} 字节");
playlist.Append("#EXT-X-ENDLIST\n");
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
var uri=new Uri("https://offline.example.org/v.m3u8");
var handler=new Parts(files);
var path=await HlsDownload.DownloadCore(uri,playlist.ToString(),handler,root,ff,new Log(),timeout.Token);
Console.WriteLine(path);
var engine=new MediaEngine(ff,Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe"));
var info=await engine.Probe(path);
if(handler.Count!=710||info.Width!=1920||info.Height!=1080||!info.Audio||Math.Abs(info.Duration-1420)>.30)throw new Exception("media");
Console.WriteLine($"PASS {info.Width}×{info.Height} + audio · {info.Duration:F6} 秒 · {new FileInfo(path).Length} 字节");
var again=new Parts(files);
if(await HlsDownload.DownloadCore(uri,playlist.ToString(),again,root,ff,null,timeout.Token)!=path||again.Count!=0)
    throw new Exception("cache");
Console.WriteLine("PASS 已核验成品重开未重复请求");
void Reject(string name,Action<byte[],byte[]> mutate){
    var left=File.ReadAllBytes(FileAt(9));var right=File.ReadAllBytes(FileAt(10));
    mutate(left,right);
    var state=new HlsDownload.TsBoundary();
    try{state.Inspect(left,9);state.Inspect(right,10);}
    catch(InvalidDataException){Console.WriteLine("PASS 拒绝 "+name);return;}
    throw new Exception("expected failure: "+name);
}
Reject("同步字损坏",(_,b)=>b[188*14]=0);
Reject("内部计数丢包",(_,b)=>b[188*22+3]^=1);
Reject("传输错误标识",(_,b)=>b[188*22+1]|=128);
Reject("非独立视频单元",(_,b)=>b[188*3+1]&=191);
Reject("DTS 跳变",(_,b)=>b[188*3+12+14+2]^=2);
Reject("首包适配字段越界",(_,b)=>b[188*3+4]=255);
Reject("上片末帧截断",(b,_)=>{
    for(int i=b.Length-188;i>=0;i-=188)
        if((b[i+1]&31)==1&&b[i+2]==0){b[i+3]&=223;return;}
});

sealed class Log:IProgress<string>{
    public void Report(string s){if(!s.StartsWith("接收 "))Console.WriteLine(s);}
}
sealed class Parts(string[] files):HttpMessageHandler {
    public int Count;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        if(req.RequestUri?.Host!="offline.example.org"||req.Method!=HttpMethod.Get||
           !int.TryParse(Path.GetFileNameWithoutExtension(req.RequestUri.AbsolutePath),out int i)||req.RequestUri.AbsolutePath!=$"/{i:D6}.ts")
            throw new InvalidDataException("离线试验只允许分片");
        Interlocked.Increment(ref Count);
        return new(HttpStatusCode.OK){RequestMessage=req,Content=new ByteArrayContent(await File.ReadAllBytesAsync(files[i],ct))};
    }
}
