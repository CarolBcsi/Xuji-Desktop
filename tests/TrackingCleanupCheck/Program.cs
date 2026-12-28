using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(!OperatingSystem.IsWindows()||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请在 E 盘隔离临时目录执行。");
var root=Directory.CreateTempSubdirectory("Xuji-Tracking-").FullName;
MediaEngine.RejectLinks(root);
RuntimePaths.TestDirectory=root;
using var db=new Store(RuntimePaths.Database);
const string show="Ab92",title="星港";
db.UpsertLibraryShow(show,title,title,[],"72");
db.UpsertLibraryShow("ab92","月港","月港",[],"73");
db.SaveBangumiCalendar([new(100,title,title,3,2026),new(101,"月港","月港",3,2026)]);
db.BindBangumi(show,100);db.BindBangumi("ab92",101);
foreach(string id in new[]{show,"ab92"})foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(id,key,true);
var paths=new MediaFolders(Path.Combine(root,"in"),Path.Combine(root,"out"));
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),paths);
using var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
sql.Open();
void Run(string cmd,params object[] args){
    using var q=sql.CreateCommand();
    q.CommandText=cmd;
    for(int i=0;i<args.Length;i++)q.Parameters.AddWithValue("$"+i,args[i]);
    q.ExecuteNonQuery();
}
Run("""
    CREATE TABLE watch_play(show TEXT,season INTEGER,episode INTEGER,receipt TEXT,intake INTEGER,PRIMARY KEY(show,season,episode));
    CREATE TABLE native_posts(uid INTEGER,season INTEGER,ep INTEGER,title TEXT,digest TEXT,aid INTEGER,bvid TEXT,stage TEXT,updated TEXT);
    INSERT INTO native_posts VALUES(1,72,4,'待核','',0,'','提交待核','2026-12-28T00:00:00Z');
    INSERT INTO native_posts VALUES(1,72,5,'传输','',0,'','传输中','2026-12-28T00:00:00Z');
    INSERT INTO native_posts VALUES(1,72,6,'复核','',0,'','未提交，待复核','2026-12-28T00:00:00Z');
    CREATE TABLE native_public_series_edit(season INTEGER,ep INTEGER,confirmed INTEGER,record TEXT);
    INSERT INTO native_public_series_edit VALUES(72,7,0,'{}');
    CREATE TABLE native_part_manifest(uid INTEGER,season INTEGER,head INTEGER,digest TEXT,episodes TEXT,parts TEXT);
    INSERT INTO native_part_manifest VALUES(1,72,5,'','[5,11]','[]');
    """);
int checks=0;
void Check(bool success,string test){
    if(!success){
        foreach(var ev in db.Events().Where(e=>e.Kind.Contains("TRACKING")))Console.WriteLine(ev.Detail);
        throw new Exception(test);
    }
    Console.WriteLine($"PASS {++checks} {test}");
}
string Write(string file,int fill){
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    File.WriteAllBytes(file,Enumerable.Repeat((byte)fill,16384).ToArray());
    return file;
}
string Raw(int ep)=>MediaLibraryPaths.EpisodePath(paths.Download,title,ep);
void Receive(string id,int ep,string file,int subject){
    const string site="隔离站";
    var record=new{
        Gap=new DiscoveryEpisode(site,id,1,ep,"日历接力",DateTimeOffset.UtcNow.AddDays(-1)),Subject=subject,
        Route=new SourceRoute(id,1,ep,site,site,title,"v1",1,false),
        Source=file,Digest=MediaEngine.Hash(file),Size=new FileInfo(file).Length,Line="测试线路"
    };
    Run("INSERT INTO watch_play VALUES($0,1,$1,$2,NULL)",id,ep,JsonSerializer.Serialize(record));
}
for(int ep=1;ep<=9;ep++)Receive(show,ep,Write(Raw(ep),ep),100);
Receive(show,11,Write(Raw(11),11),100);
Receive(show,12,Write(Raw(12),12),100);
Run("INSERT INTO native_public_series_edit VALUES(73,2,0,$0)",JsonSerializer.Serialize(new{Input=new{File=Raw(12)}}));
var output=Write(MediaLibraryPaths.EpisodePath(paths.Output,title,1),51);
object Stamp(string file)=>new{Path=file,Bytes=new FileInfo(file).Length,Written=File.GetLastWriteTimeUtc(file).Ticks};
var receipt=Path.Combine(paths.Output,".序集工作区","本地排片",title,"E001.json");
Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
var evidence=new RenderEvidence(output,MediaEngine.Hash(Raw(1)),new string('A',64),MediaEngine.Hash(output),
    new MediaInfo(60,1920,1080,true,"yuv420p"){VideoCodec="h264",AudioCodec="aac"}){
        Recipe=NvencPipeline.Recipe,Route=RenderRoute.Nvenc,Integrity=MediaEngine.DecodeProof};
File.WriteAllText(receipt,JsonSerializer.Serialize(new{Version=Store.ShortRecipeVersion,Source=Stamp(Raw(1)),Output=Stamp(output),Evidence=evidence}));
var manual=Write(Raw(10),10);
var backup=Write(Raw(10)+".backup",10);
Write(Raw(3),202);
Receive("ab92",1,Raw(8),101);
var other=Write(MediaLibraryPaths.EpisodePath(paths.Download,"月港",2),17);
Receive("ab92",2,other,101);
File.WriteAllText(Raw(9)+".download.json","{}");
Task Drain()=>Store.ProcessTrackingCleanupAsync(RuntimePaths.Database,CancellationToken.None);
void Tracking(bool enabled)=>db.SetPermission(show,"tracking",enabled);
db.SetPermission(show,"download",false);
await Drain();
Check(File.Exists(Raw(1)),"关闭下载不清理");
Tracking(false);Tracking(true);
await Drain();
Check(File.Exists(Raw(1)),"重新追踪取消尚未开始的任务");
db.StartDrill();
var generation=db.Control();
Tracking(false);
using(var pin=File.OpenRead(Raw(2)))await Drain();
Check(db.Control()==generation&&db.Shows().Single(x=>x.Id=="ab92").Upload,"同代次其他番保持运行");
Check(!File.Exists(Raw(1))&&!File.Exists(output)&&!File.Exists(receipt),"下载已关再取消追踪也清理自动原片与有凭据成片");
Check(File.Exists(Raw(2))&&db.Events().Any(e=>e.Kind=="TRACKING_CLEANUP"&&e.Detail.Contains("复核")),"在用文件持久延期");
Check(File.Exists(Raw(3)),"内容变动保留");
Check(Enumerable.Range(4,4).All(ep=>File.Exists(Raw(ep))),"待核、在传、待复核和分 P 编辑均保留");
Check(File.Exists(Raw(11))&&File.Exists(Raw(12)),"合并投稿的后续集及其他稿件引用的原片均保留");
Check(File.Exists(other)&&File.Exists(Raw(8)),"大小写不同的作品及跨剧共享引用均受保护");
Check(File.Exists(manual)&&File.Exists(backup)&&File.Exists(Raw(9)),"无凭据、备份及手工接收保护");
Run("UPDATE tracking_cleanup SET due=0");
await Drain();
Check(!File.Exists(Raw(2)),"解除占用后新连接按持久任务继续清理");
Check(db.NativePosts(1).Length==3,"原始平台回执未删除");
Tracking(true);
Run("UPDATE tracking_cleanup SET due=0");
await Drain();
Check(Enumerable.Range(3,7).All(ep=>File.Exists(Raw(ep))),"撤销后原有延期不再执行");
Console.WriteLine($"通过 {checks} 项 · {root}");
