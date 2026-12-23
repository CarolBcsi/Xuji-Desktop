using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

string ff=Path.GetFullPath(args[0]),sample=Path.GetFullPath(args[1]),tail=Path.GetFullPath(args[2]);
var root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(args[3]),Guid.NewGuid().ToString("N"))).FullName;
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"Data")).FullName;
Console.WriteLine(root);
using var db=new Store(RuntimePaths.Database);
int n=0;
void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine($"PASS {++n} {label}");
}
async Task Stop(Func<Task> call,string label){
    try{await call();}
    catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or IOException){
        Check(true,label+" · "+ex.Message);return;
    }
    throw new Exception("not rejected: "+label);
}
const string show="Harbor41";
db.UpsertLibraryShow(show,"星港","星港本地",[],"");
db.SetPermission(show,"tracking",true);
db.SetPermission(show,"download",true);
db.SaveBangumiCalendar([new(41001,"Star Harbor","星港",5,2026)]);
db.BindBangumi(show,41001);
db.ImportSourcePage("FSDM",show,1,"""[{"title":"星港","link":"https://example.invalid/detail/41"}]""");
db.BindSource(db.SourceCandidates(show,1).Single(),true);
var hit=db.SourceCandidates(show,1).Single();
var file=Path.Combine(root,"map.json");
File.WriteAllText(file,"""
    {"source":"FSDM","work":"https://example.invalid/detail/41","title":"星港","season":1,
     "lines":[{"name":"简中","episodes":[1,2,3,4,5]}]}
    """);
var stamp=Store.PackDigest(db.PreviewPack(hit,file,"简中",0));
db.ApplyPack(hit,file,"简中",0,stamp);
db.ConfigureEncoder(ff);
db.SetSourceDownload("AniCh",true);
db.SetSourceDownload("FSDM",true);
SourceRoute Route(int ep)=>db.SourceRoutes(show,1).Single(r=>r.Episode==ep);
Check(db.ManualFolders()==null,"无设置的隔离工程维持兼容");
var paths=new MediaFolders(Path.Combine(root,"下载"),Path.Combine(root,"出片"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),paths);
int requests=0;
HttpMessageHandler Never()=>throw new Exception("unexpected transfer");
HttpMessageHandler Fake()=>new Reply(sample,()=>requests++);
var uri=new Uri("https://media.example.org/episode.mp4");
var media=new PlayMedia(uri,"GET");
string Dest(string folder,int ep)=>Path.Combine(folder,"星港本地",$"《星港本地》第{ep}集.mp4");
var path=await db.SavePlayCoreAsync(Route(1),media,"",null,default,Fake);
Check(path==Dest(paths.Download,1)&&File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(sample)),"播放保存本地名、集号和内容");
Check(await db.SavePlayCoreAsync(Route(1),media,paths.Download,null,default,Never)==path&&requests==1,"匹配凭据不重复接收");
var custom=Directory.CreateDirectory(Path.Combine(root,"手选")).FullName;
var other=await db.SavePlayCoreAsync(Route(1),media,custom,null,default,Fake);
Check(Path.GetDirectoryName(other)==custom&&File.Exists(other),"单独另存有效");
File.WriteAllText(Dest(paths.Download,2),"已有");
await Stop(()=>db.SavePlayCoreAsync(Route(2),media,"",null,default,Never),"未知凭据不覆盖");
Check(File.ReadAllText(Dest(paths.Download,2))=="已有","保留既有内容");
db.Intakes();
using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
    sql.Open();using var q=sql.CreateCommand();
    q.CommandText="""
        INSERT INTO local_intake(site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen)
            VALUES('FSDM','Harbor41',1,99,'',$tail,'','',$encoder,'',$hash,0,0,'ready',0)
        """;
    q.Parameters.AddWithValue("$tail",tail);q.Parameters.AddWithValue("$encoder",ff);
    q.Parameters.AddWithValue("$hash",Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tail))));
    q.ExecuteNonQuery();
}
var result=await db.ReceivePlayCoreAsync(Route(1),media,null,default,Never);
Check(File.Exists(result)&&result==Dest(paths.Output,1)&&File.Exists(path)&&requests==2,"原片复用出片且分别归档");
Check(PublicVodShelf.LocalEpisodes(show,41001,1).SequenceEqual([1]),"新凭据防重");
await Stop(()=>db.ReceivePlayCoreAsync(Route(1),media,null,default,Never),"已有成品禁止覆盖");
var legacy=Directory.CreateDirectory(PublicVodShelf.Root(show,41001,1)).FullName;
File.Copy(sample,Path.Combine(legacy,"E003.mp4"));
File.WriteAllText(Path.Combine(legacy,"E003.json"),JsonSerializer.Serialize(new PublicVodShelf.VodReceipt(null,"FSDM",show,41001,1,3,"星港",new FileInfo(sample).Length,"legacy")));
Check(PublicVodShelf.LocalEpisodes(show,41001,1).SequenceEqual([1,3]),"同时识别旧回执和新成品");
await Stop(()=>db.ReceivePlayCoreAsync(Route(3),media,null,default,Never),"不认领旧文件、不重复处理");
var line=new AniChLine("简中",Convert.ToBase64String(Encoding.UTF8.GetBytes(uri.AbsoluteUri)).Insert(3,"x"),"模拟子源",4){WorkTitle="星港",LineIndex=2};
var original=await AniChLineCheck.SaveCheckedAsync(line,"",default,Fake,workId:41);
Check(original==Dest(paths.Download,4),"AniCh 按唯一匹配本地番名保存");
var final=await db.ReceiveAniChCoreAsync(41,"星港",4,line,null,default,Never);
Check(final==Dest(paths.Output,4)&&File.Exists(final)&&File.Exists(original),"AniCh 从专属原片凭据出片");
await Stop(()=>AniChLineCheck.SaveCheckedAsync(line with{LineIndex=3},"",default,Never,workId:41),"改线不冒用旧凭据");
var moved=new MediaFolders(Path.Combine(root,"变更下载"),Path.Combine(root,"变更成品"));
await Stop(()=>db.SavePlayCoreAsync(Route(5),media,"",null,default,()=>new Reply(sample,()=>{
    MediaLibraryPaths.Save(db,paths,moved);
})),"传输中更改目录时不发布到任一库");
Check(!File.Exists(Dest(paths.Download,5))&&!File.Exists(Dest(moved.Download,5)),"目录变动时保留原归档状态");
MediaLibraryPaths.Save(db,moved,paths);
File.Copy(sample,Path.ChangeExtension(Dest(paths.Download,5),".mkv"));
await Stop(()=>db.SavePlayCoreAsync(Route(5),media,"",null,default,Never),"同名 MKV 正片防重");
File.Copy(sample,Path.ChangeExtension(Dest(paths.Output,5),".mkv"));
await Stop(()=>db.ReceivePlayCoreAsync(Route(5),media,null,default,Never),"同名 MKV 成片防重");
using(var changed=File.Open(path,FileMode.Open,FileAccess.Write))changed.WriteByte(0xff);
await Stop(()=>db.SavePlayCoreAsync(Route(1),media,"",null,default,Never),"已归档原片内容变化，拒绝复用");
db.SetPermission(show,"download",false);
await Stop(()=>db.SavePlayCoreAsync(Route(1),media,"",null,default,Never),"撤权后不能复用");
Check(!Directory.EnumerateFiles(RuntimePaths.Data,"*.mp4",SearchOption.AllDirectories).Any()&&
    Directory.Exists(Path.Combine(paths.Download,".序集工作区"))&&Directory.Exists(Path.Combine(paths.Output,".序集工作区")),
    "接收缓存及出片工作目录均与程序数据分离");
Check(!Directory.EnumerateFiles(paths.Output,"*.mp4",SearchOption.AllDirectories).Except([result,final]).Any(),"无残余临时视频");

sealed class Reply(string sample,Action received):HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.RequestUri?.Host!="media.example.org")throw new Exception("unexpected network");
        received();
        var response=new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=new StreamContent(File.OpenRead(sample))};
        response.Content.Headers.ContentType=new("video/mp4");response.Content.Headers.ContentLength=new FileInfo(sample).Length;
        return Task.FromResult(response);
    }
}
