using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class MirrorCrashTests {
    enum Crash { Prefix, BrokenPrefix, StaleTag, CompletePart, BadComplete, Orphan, Published, CorruptFinal }
    static string Key(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        const string show="Crash35",url="https://fixture.invalid/3.mp4";
        using var limit=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=limit.Token;
        var root=Directory.CreateDirectory(Path.Combine(temp,"mirror-crash-"+Guid.NewGuid().ToString("N"))).FullName;
        var fixtures=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var original=Path.Combine(fixtures,"夜航 第3集.mp4");
        var tail=Path.Combine(fixtures,"尾段.mp4");
        async Task Clip(string path,string picture,string rate)=>await MediaEngine.Run(ffmpeg,[
            "-nostdin","-v","error","-n","-f","lavfi","-i",picture,
            "-f","lavfi","-i","sine=frequency=800:sample_rate=48000","-t","1",
            "-c:v","libx264","-preset","ultrafast","-crf",rate,"-pix_fmt","yuv420p","-c:a","aac",path],ct);
        await Clip(original,"testsrc2=s=1920x1080:r=30","10");
        await Clip(tail,"color=c=blue:s=1920x1080:r=24","22");
        var bytes=File.ReadAllBytes(original);
        var hash=MediaEngine.Hash(original);
        var tailHash=MediaEngine.Hash(tail);
        int split=Math.Min(256*1024+17,bytes.Length-1);
        foreach(var scenario in Enum.GetValues<Crash>()){
            var data=Directory.CreateDirectory(Path.Combine(root,scenario.ToString())).FullName;
            var path=Path.Combine(data,"isolated.db");
            MirrorOffer offer;
            long id;
            using(var store=new Store(path)){
                var now=DateTimeOffset.UtcNow.AddMinutes(-1);
                var detail=new SiteDetail(show,"夜航",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
                store.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
                store.ConfirmDiscovery("FSDM",show,1,now);
                store.ConfigureEncoder(ffmpeg);
                store.SetPermission(show,"tracking",true);
                store.SetPermission(show,"download",true);
                store.ImportSourcePage("AniCh",show,1,"""[{"title":"夜航","link":"https://fixture.invalid/detail/35"}]""");
                store.BindSource(store.SourceCandidates(show,1).Single(),true);
                store.ImportSourceEpisodes(store.SourceCandidates(show,1).Single(),$"""
                    <rss version="2.0"><channel><title>夜航</title>
                    <item><title>第3话</title><enclosure type="video/mp4" url="{url}"/></item>
                    </channel></rss>
                    """,true);
                if(!store.StartOffline(store.Control().Generation,false))throw new InvalidOperationException("隔离库未启动。");
                offer=await store.PreviewMirror(store.SourceRoutes(show,1).Single(),original,tail,ct);
                id=store.QueueMirror(offer,false);
            }
            // Reproduce a dead worker's last committed claim, not a cancellation or graceful stop.
            var receipt="mirror-"+Key(new{offer.Route,offer.Digest,offer.Bytes});
            var attachment=Key(new{AbsoluteUri=url,Sha256=offer.Digest,Length=offer.Bytes})[..32];
            var folder=Directory.CreateDirectory(Path.Combine(data,"feed-downloads",receipt)).FullName;
            var final=Path.Combine(folder,"source.mp4");
            var part=Path.Combine(folder,attachment+".part");
            var marker=Path.Combine(folder,attachment+"."+split+".resume");
            bool published=scenario is Crash.Published or Crash.CorruptFinal or Crash.Orphan;
            bool shortPart=scenario is Crash.Prefix or Crash.BrokenPrefix or Crash.StaleTag;
            var artifact=published?final:part;
            var content=bytes[..(shortPart?split:bytes.Length)];
            if(scenario is Crash.BrokenPrefix or Crash.BadComplete or Crash.CorruptFinal)content[^1]^=1;
            File.WriteAllBytes(artifact,content);
            string prefixHash=MediaEngine.Hash(artifact);
            if(scenario==Crash.StaleTag)
                File.WriteAllText(marker,JsonSerializer.Serialize(new{Tag="\"stale\"",Total=offer.Bytes,Prefix=prefixHash}));
            using(var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadWrite}.ToString())){
                con.Open();
                using var cmd=con.CreateCommand();
                cmd.CommandText="UPDATE mirror_queue SET state='传输中',owner='interrupted',received=$length WHERE id=$id";
                cmd.Parameters.AddWithValue("$id",id);
                cmd.Parameters.AddWithValue("$length",content.Length);
                if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("未构造中断现场。");
                if(scenario is Crash.Published or Crash.CorruptFinal){
                    cmd.CommandText="""
                        CREATE TABLE IF NOT EXISTS feed_receipt(episode_key TEXT PRIMARY KEY,request_key TEXT NOT NULL,digest TEXT NOT NULL,bytes INTEGER NOT NULL);
                        INSERT INTO feed_receipt VALUES($episode,$request,$sha,$length);
                        """;
                    cmd.Parameters.AddWithValue("$episode",receipt);
                    cmd.Parameters.AddWithValue("$request",attachment);
                    cmd.Parameters.AddWithValue("$sha",hash);
                    cmd.ExecuteNonQuery();
                }
            }
            using var resumed=new Store(path);
            resumed.RecoverMirrors(offer.Generation);
            if(resumed.MirrorJobs().Single().State!="等待"||!await resumed.ProcessMirror(ct,offer.Generation))
                throw new InvalidOperationException($"未接管遗留任务：{scenario}");
            var row=resumed.MirrorJobs().Single();
            bool quiet=!await resumed.ProcessMirror(ct,offer.Generation);
            if(scenario is Crash.Prefix or Crash.CompletePart or Crash.Published){
                var offset=shortPart?split:bytes.Length;
                bool proof=true;
                if(shortPart){
                    using var checkpoint=JsonDocument.Parse(File.ReadAllBytes(marker));
                    var json=checkpoint.RootElement;
                    proof=json.GetProperty("Prefix").GetString()==prefixHash&&json.GetProperty("Total").GetInt64()==offer.Bytes&&
                        json.GetProperty("Tag").GetString()=="\""+hash+"\"";
                }
                check(quiet&&proof&&row.State=="已交接"&&row.Id==id&&row.Received==offer.Bytes&&row.Resumed==offset&&
                    resumed.Intakes().Single() is {} intake&&intake.Id==row.IntakeId&&intake.Digest==hash&&intake.Source==final&&
                    MediaEngine.Hash(final)==hash&&!File.Exists(part),
                    $"镜像中断 {scenario}：{(shortPart?"重建强 ETag 并按 206 续传":"完整件复验复用")} {offset} 字节，只交接一次");
            }else{
                check(quiet&&row.State=="待复核"&&row.Id==id&&row.IntakeId==0&&resumed.Intakes().Count==0&&
                    File.Exists(artifact)&&MediaEngine.Hash(artifact)==prefixHash&&!File.Exists(published?part:final)&&
                    File.Exists(marker)==(scenario==Crash.StaleTag),
                    $"镜像中断 {scenario}：拒绝错前缀、旧标记、篡改件或无凭据目标，不覆盖不交接");
            }
        }
        check(MediaEngine.Hash(original)==hash&&MediaEngine.Hash(tail)==tailHash,"镜像中断全组不改动两份合成输入");
    }
}
