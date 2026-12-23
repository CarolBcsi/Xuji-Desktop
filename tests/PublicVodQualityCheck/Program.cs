using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请指定 E 盘隔离测试目录。");
string root=Directory.CreateTempSubdirectory("Xuji-PublicVod-").FullName;
string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
RuntimePaths.TestDirectory=Folder("资料");
Console.WriteLine(root);
string encoder=Path.GetFullPath(args.Single());
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(encoder);
using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(2));
var ct=limit.Token;
int count=0;
void Check(bool ok,string text){
    if(!ok)throw new Exception(text);
    Console.WriteLine("PASS "+text);
    count++;
}
async Task Reject(Func<Task> action,string text){
    try{await action();throw new Exception("低清误通过 "+text);}
    catch(InvalidDataException e)when(e.Message.Contains("1080p")){Check(true,text+" · "+e.Message);}
}
async Task<string> Sample(string size){
    var path=Path.Combine(Folder("输入"),size+".mp4");
    await MediaEngine.Run(encoder,["-v","error","-nostdin","-n","-f","lavfi","-i",$"testsrc2=size={size}:rate=24",
        "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","2",..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
    return path;
}
async Task<byte[]> Segment(string path){
    string target=Path.ChangeExtension(path,"ts");
    await MediaEngine.Run(encoder,["-v","error","-nostdin","-n","-i",path,"-c","copy","-f","mpegts",target],ct);
    return File.ReadAllBytes(target);
}
string low=await Sample("1918x1080"),shortFrame=await Sample("1920x1078"),full=await Sample("1920x1080");
var narrowTs=await Segment(low);
var shortTs=await Segment(shortFrame);
var fullTs=await Segment(full);
const string show="Harbor41",title="星港";
var item=new PublicVodTarget(show,100,105,title,2,2,"chs");
var manifest=new Uri("https://akua.girigirilove.com/fixture/index.m3u8");
int parts=0;
string cache=Folder("接收");
Task<string> Download(byte[] segment,bool split=false,CancellationToken? token=null){
    string playlist="#EXTM3U\n#EXT-X-TARGETDURATION:2\n"+
        (split?"#EXTINF:1,\na.ts\n#EXTINF:1,\nb.ts\n":"#EXTINF:2,\na.ts\n")+"#EXT-X-ENDLIST\n";
    Task<byte[]> Read(Uri url,CancellationToken cancellation){
        cancellation.ThrowIfCancellationRequested();
        if(url==manifest)return Task.FromResult(Encoding.UTF8.GetBytes(playlist));
        parts++;
        if(url==new Uri(manifest,"a.ts"))return Task.FromResult(split?segment[..(188*3)]:segment);
        if(split&&url==new Uri(manifest,"b.ts"))return Task.FromResult(segment[(188*3)..]);
        throw new Exception("未知离线请求");
    }
    return PublicVodDownload.DownloadCore(item,cache,encoder,null,token??ct,ct.ThrowIfCancellationRequested,manifest,null,Read);
}
bool Clean()=>!Directory.EnumerateFiles(cache,"*",SearchOption.AllDirectories).Any(p=>Path.GetFileName(p)!="receive.lock");
await Reject(()=>Download(narrowTs),"独立点播首段实测宽度不足");
Check(parts==1&&Clean(),"首段低清未登记成片或保留无用分片");
await Reject(()=>Download(shortTs,true),"首段不能独立解码仍在封装后拒绝高度不足");
Check(parts==3&&Clean(),"低清封装无成片和可用凭据");
var file=await Download(fullTs);
Check(parts==4&&File.Exists(file)&&File.Exists(Path.ChangeExtension(file,"sha256")),"1080p 点播原片封装和登记");
Check(await Download(fullTs)==file&&parts==4,"高清缓存复用不重复取分片");
File.Copy(low,file,true);
File.WriteAllText(Path.ChangeExtension(file,"sha256"),MediaEngine.Hash(file));
await Reject(()=>Download(fullTs),"旧点播缓存摘要相符仍须实际达到 1080p");
Check(parts==4&&MediaEngine.Hash(file)==MediaEngine.Hash(low),"未覆盖旧低清原件");
try{await Download(fullTs,token:new CancellationToken(true));throw new Exception("忽略取消");}
catch(OperationCanceledException){Check(parts==4,"取消无接收");}
var paths=new MediaFolders(Folder("下载"),Folder("出片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),paths);
var plan=new PublicVodShelf.Plan(paths,show,100,1,2,title,item);
Task<string> Acquire(string path)=>plan.Acquire(_=>Task.FromResult(path),ct.ThrowIfCancellationRequested,ct,encoder);
await Reject(()=>Acquire(low),"手动接收归档前实际核对原片");
Check(!File.Exists(plan.Raw)&&!File.Exists(Path.Combine(plan.Cache,"original.json")),"低清原片不登记为可用");
var incoming=Path.Combine(Folder("输入"),"standby.mp4");
File.Copy(full,incoming);
Check(await Acquire(incoming)==plan.Raw&&File.Exists(plan.Raw),"手动 1080p 原片进入受管目录");
string proof=Path.Combine(plan.Cache,"original.json");
var prior=JsonNode.Parse(File.ReadAllText(proof))!;
File.Copy(shortFrame,plan.Raw!,true);
prior["Bytes"]=new FileInfo(plan.Raw!).Length;
prior["Digest"]=MediaEngine.Hash(plan.Raw!);
File.WriteAllText(proof,prior.ToJsonString());
await Reject(()=>plan.Acquire(_=>throw new Exception("意外下载"),ct.ThrowIfCancellationRequested,ct,encoder),
    "手动接收旧 original.json 与低清原片完全一致时也不复用");
plan.PrepareOutput();
File.Copy(full,plan.Output);
File.WriteAllText(plan.Receipt,JsonSerializer.Serialize(new PublicVodShelf.VodReceipt(null,"FSDM",show,100,1,2,title,
    new FileInfo(plan.Output).Length,MediaEngine.Hash(plan.Output)){LocalName=title}));
Check(PublicVodShelf.LocalEpisodes(show,100,1,ct).Length==0,"追踪盘点排除低清原片与高清成片组合");
File.Copy(full,plan.Raw!,true);
Check(PublicVodShelf.LocalEpisodes(show,100,1,ct).SequenceEqual([2]),"原片更新后重新实测，双端 1080p 才计入");
var old=Directory.CreateDirectory(PublicVodShelf.Root(show,100,1)).FullName;
string legacy=Path.Combine(old,"E003.mp4");
File.Copy(low,legacy);
File.WriteAllText(Path.Combine(old,"E003.json"),JsonSerializer.Serialize(new PublicVodShelf.VodReceipt(null,"FSDM",show,100,1,3,title,
    new FileInfo(legacy).Length,MediaEngine.Hash(legacy))));
Check(PublicVodShelf.LocalEpisodes(show,100,1,ct).SequenceEqual([2])&&LocalProgrammeQuality.KnownLow(legacy),
    "盘点不把旧低清成片计为完成");
var context=SynchronizationContext.Current;
try{
    SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
    Check(PublicVodShelf.LocalEpisodes(show,100,1,ct).SequenceEqual([2]),"UI 同步刷新只读已缓存的尺寸结果");
}finally{SynchronizationContext.SetSynchronizationContext(context);}
Console.WriteLine("通过 "+count+" 项公开点播与手动接收检查");
