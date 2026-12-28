using System.Text.Json.Nodes;
using Xuji.Core;

static class GpuHandoff {
    static void Check(bool valid,string message){
        if(!valid)throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static async Task<string> Clip(string root,string tool,string name,int tone,CancellationToken ct){
        var dir=Directory.CreateDirectory(Path.Combine(root,"fixtures")).FullName;
        var file=Path.Combine(dir,name+".mp4");
        await MediaEngine.Run(tool,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24",
            "-f","lavfi","-i",$"sine=frequency={tone}:sample_rate=48000","-t","4",
            ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",file],ct);
        return file;
    }
    internal static async Task<byte[]> Sample(string root,string tool,CancellationToken ct)=>
        File.ReadAllBytes(await Clip(root,tool,"main",430,ct));
    internal static async Task Verify(string root,string tool,Store db,string show,string source,string output,
        Func<string,Task<string>> tick,Func<string,string?,string?> sql,CancellationToken ct){
        var tail=await Clip(root,tool,"tail",650,ct);
        var result=await LocalEpisodeRender.PrepareAsync(source,output,tool,tail,null,ct,ct.ThrowIfCancellationRequested);
        var receipt=Path.Combine(MediaLibraryPaths.Read().Output,".序集工作区","本地排片","星港假期","E002.json");
        var original=File.ReadAllText(receipt);
        string Saved()=>sql("SELECT receipt FROM watch_play",null)!;
        var prior=Saved();
        Check(result.SourceHash==JsonNode.Parse(prior)!["Digest"]!.GetValue<string>()&&
            result.Media is {Width:1920,Height:1080}&&LocalEpisodeRender.Read(source,output)!=null,"真实 GPU 成片和接收原片一致");
        Check(LocalEpisodeRender.OriginalWriteTime(source,output,result.SourceHash,new FileInfo(source).Length)==File.GetLastWriteTimeUtc(source)&&
            LocalEpisodeRender.OriginalWriteTime(source,output,result.OutputHash,new FileInfo(source).Length)==null&&
            LocalEpisodeRender.OriginalWriteTime(source,output,result.SourceHash,new FileInfo(source).Length+1)==null,
            "历史排片凭据只为完全相同的原片指纹和大小提供恢复时间");
        db.SetPermission(show,"upload",true);
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,
            [new(1,"BV1234567801","第1话『星港假期』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港假期』【简中字幕】",0,"")],
            [new(72,"全12集【星港假期】【简中字幕】周三更新",0,2,[1,3],true)],1);
        NativeQueuePlan Queue()=>NativeLibraryQueue.Build(db,directory,99,ct);
        Check(Queue().Snapshot.Queue.Items is [{Episode:2,Fresh.Caption:"简中"}],"本地成片仍由正式排片队列识别");
        async Task Unchanged(string note){
            var report=await tick(tail);
            Check(report.Contains(note)&&!report.Contains("网络、媒体或文件不可用")&&Saved()==prior&&
                sql("SELECT count(*) FROM watch_retry",null)=="0"&&db.Intakes().Count==0&&db.RenderJobs().Count==0&&
                !db.Events().Any(x=>x.Kind=="WATCH_DOWNLOAD_PAUSE"),note+" · "+report);
        }
        await Unchanged("已有本地成片");
        await Unchanged("已有本地成片");
        Check(Queue().Snapshot.Queue.Items.Single().Fresh!.Verify(ct),"跳过旧收件不影响本地队列的凭据复核");
        db.UpsertLibraryShow(show,"星港假期","星港假期",[],"");
        await Unchanged("合集绑定");
        db.UpsertLibraryShow(show,"星港假期","星港假期",[],"72");
        foreach(var file in new[]{source,output}){
            var stamp=File.GetLastWriteTimeUtc(file);
            File.SetLastWriteTimeUtc(file,stamp.AddMinutes(-5));
            await Unchanged("凭据");
            Check(Queue().Snapshot.Queue.Items.Length==0,"原片或成片时间戳变化，拒绝冒认旧成片");
            File.SetLastWriteTimeUtc(file,stamp);
        }
        var stale=JsonNode.Parse(original)!;
        stale["Evidence"]!["SourceHash"]=result.OutputHash;
        File.WriteAllText(receipt,stale.ToJsonString());
        await Unchanged("凭据");
        Check(Queue().Snapshot.Queue.Items.Length==0,"原片指纹不符仍由正式队列拦截");
        stale=JsonNode.Parse(original)!;
        stale["Evidence"]!["Media"]!["Width"]=1280;
        stale["Evidence"]!["Media"]!["Height"]=720;
        File.WriteAllText(receipt,stale.ToJsonString());
        await Unchanged("1080p");
        File.WriteAllText(receipt,original);
        File.Move(receipt,Path.Combine(root,"render.json"));
        await Unchanged("凭据");
        File.Move(output,Path.Combine(root,"test-output.mp4"));
        sql("""
            CREATE TABLE IF NOT EXISTS bangumi_episode_meta(subject INTEGER PRIMARY KEY,total INTEGER,checked INTEGER NOT NULL);
            INSERT OR REPLACE INTO bangumi_episode_meta VALUES(123456,1,unixepoch())
            """,null);
        await tick(tail);
        Check(db.Intakes().Count==0&&db.RenderJobs().Count==0&&Saved()==prior&&
            sql("SELECT count(*) FROM watch_retry",null)=="0","已有接收记录也不能把超总集数原片自动交给出片");
        sql("DELETE FROM bangumi_episode_meta WHERE subject=123456",null);
        var missing=await tick(Path.Combine(root,"fixtures","missing-tail.mp4"));
        Check(missing.Contains("本地交接")&&!missing.Contains("网络、媒体或文件不可用")&&
            db.Events().Any(x=>x.Kind=="WATCH_HANDOFF_PAUSE")&&!db.Events().Any(x=>x.Kind=="WATCH_DOWNLOAD_PAUSE")&&
            db.OnlineWatchHolds().Length==0&&db.Intakes().Count==0,"缺片尾明确归为本地交接错误 · "+missing);
        sql("DELETE FROM watch_retry",null);
        var added=await tick(tail);
        Check(db.Intakes() is [{Episode:2,State:"queued"}]&&db.Events().Count(x=>x.Kind=="WATCH_HANDOFF")==1,
            "无成片时仍能接力到收件队列 · "+added);
    }
}
