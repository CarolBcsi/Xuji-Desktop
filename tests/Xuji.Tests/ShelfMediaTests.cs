using System.Text.Json;
using Xuji.Core;

public static class ShelfMediaTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"shelf-media-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"db")).FullName,"offline.db");
        root=Directory.CreateDirectory(Path.Combine(root,"media")).FullName;
        var source=Path.Combine(root,"星港 第3集.mp4");
        var tail=Path.Combine(root,"蓝色片尾.mp4");
        const string show="Shelf41";
        void Test(bool ok,string label)=>check(ok,"多源收件 · "+label);
        static bool Refused(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        async Task Generate(string file,string color,int frequency)=>await MediaEngine.Run(ffmpeg,
            ["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
             "-f","lavfi","-i",$"sine=frequency={frequency}:sample_rate=48000","-t","1",
             "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file]);
        await Generate(source,"red",450);
        await Generate(tail,"blue",650);
        var digest=MediaEngine.Hash(source);
        var tailDigest=MediaEngine.Hash(tail);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=deadline.Token;
        long generation;
        SourceRoute route;
        using(var db=new Store(path)){
            var now=DateTimeOffset.UtcNow.AddMinutes(-1);
            var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
            db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
            db.ConfirmDiscovery("FSDM",show,1,now);
            db.ConfigureEncoder(ffmpeg);
            db.SetPermission(show,"tracking",true);
            // Independent catalog evidence concerns E3 only. Neither RSS entry is a download request.
            db.ImportSourcePage("AniCh",show,1,"""[{"title":"星港","link":"https://fixture.invalid/show/41"}]""");
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var report=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),"""
                <rss version="2.0"><channel><title>星港</title>
                  <item><title>第2话</title><enclosure url="https://fixture.invalid/2.mp4"/></item>
                  <item><title>第3话</title><enclosure url="https://fixture.invalid/3.mp4"/></item>
                </channel></rss>
                """,true);
            var routes=db.SourceRoutes(show,1);
            route=routes.Single(x=>x.Episode==3);
            Test(report.Status=="ok"&&route.Source=="AniCh"&&routes.Length==2&&db.Intakes().Count==0,
                "独立目录与备选源分集分开，观察不触发收件");
            Test(Refused(()=>db.QueueSourceSample(route,source,tail)),"停止时不能接收本机样片");
            db.StartDrill();
            generation=db.Control().Generation;
            Test(Refused(()=>db.QueueSourceSample(route,source,tail)),"追踪和附件授权不能代替下载权限");
            db.SetPermission(show,"download",true);
            Test(Refused(()=>db.QueueSourceSample(routes.Single(x=>x.Episode==2),source,tail))&&
                Refused(()=>db.QueueSourceSample(route with{Revision="expired"},source,tail))&&db.Intakes().Count==0,
                "已有集和过期来源证据不能入队");
            var id=db.QueueSourceSample(route,source,tail);
            var job=db.Intakes().Single();
            Test(job.Id==id&&job.Show==show&&job.Episode==3&&job.Season==1&&job.Site=="FSDM"&&!job.Bind&&
                db.Events().Single(x=>x.Kind=="SOURCE_SAMPLE").Detail.Contains("AniCh"),
                "按可信缺集接受备选源人工配对，保留来源且不绑定投稿");
            Test(Refused(()=>db.QueueSourceSample(route,source,tail))&&db.Intakes().Count==1,
                "重复点击不能生成第二份同集任务");
            db.Stop();
            Test(!await db.ProcessIntake(ct,generation)&&!File.Exists(job.Local),"停机后旧任务不复制");
        }
        using var fresh=new Store(path);
        fresh.StartDrill();
        Test(!await fresh.ProcessIntake(ct,generation)&&fresh.SourceRoutes(show,1).Contains(route)&&
            Refused(()=>fresh.QueueSourceSample(route,source,tail)),"重开保留路线与去重记录，旧代次不能领取");
        Test(await fresh.ProcessIntake(ct,fresh.Control().Generation)&&fresh.Intakes().Single().State=="ready",
            "新代次实际复制并校验音视频");
        var accepted=fresh.Intakes().Single();
        Test(MediaEngine.Hash(accepted.Local)==digest&&await RenderQueueRunner.RunOne(path,ct)&&
            fresh.RenderJobs().Single().State=="completed","真实 FFmpeg 合并本机样片和片尾");
        var proof=JsonSerializer.Deserialize<RenderEvidence>(fresh.RenderJobs().Single().Evidence)!;
        var media=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        var output=await media.Probe(accepted.Output,ct);
        Test(output.Audio&&Math.Abs(output.Duration-2)<0.4&&proof.OutputHash==MediaEngine.Hash(accepted.Output)&&
            proof.SourceHash==digest&&proof.TailHash==tailDigest,"成片时长、音轨及三份指纹一致");
        Test(fresh.Deliveries().Count==0&&fresh.Submissions().Count==0&&MediaEngine.Hash(source)==digest&&
            MediaEngine.Hash(tail)==tailDigest,"收件出片不创建投稿、不改动两份合成原片");
        fresh.Stop();
    }
}
