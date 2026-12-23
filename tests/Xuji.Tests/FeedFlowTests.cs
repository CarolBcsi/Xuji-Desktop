using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xuji.Core;

public static class FeedFlowTests {
    sealed class LocalEpisode(string source):HttpMessageHandler {
        public int Gets {get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(message.Method!=HttpMethod.Get||message.RequestUri?.AbsoluteUri!="https://media.example.org/episode03.mp4"||
                message.Headers.Authorization!=null||message.Headers.Contains("Cookie"))
                throw new InvalidOperationException("unexpected fixture request");
            Gets++;
            var response=new HttpResponseMessage(HttpStatusCode.OK){Content=new StreamContent(File.OpenRead(source))};
            response.Content.Headers.ContentType=new MediaTypeHeaderValue("video/mp4");
            response.Content.Headers.ContentLength=new FileInfo(source).Length;
            response.Headers.ETag=new EntityTagHeaderValue("\"fixture-1\"");
            return Task.FromResult(response);
        }
    }
    // Probe only the pre-transfer gates. The handler cancels before any network or media I/O.
    public static async Task CheckSourceGate(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"rss-gate-"+Guid.NewGuid().ToString("N"))).FullName;
        string Stub(string name){
            var path=Path.Combine(root,name);
            File.WriteAllText(path,"synthetic");
            return path;
        }
        var encoder=Stub("ffmpeg.exe");Stub("ffprobe.exe");
        var tail=Stub("tail.mp4");
        foreach(var source in new[]{"local","fixture","AniCh"}){
            using var db=new Store(Path.Combine(root,source+".db"));
            var now=DateTimeOffset.UtcNow.AddMinutes(-1);
            const string show="gate03";
            SiteDetail row=new(show,"离线样片",2,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
            db.RecordScan(new(source,"main",now,[1,2,3,4,5,6,7],[row]),now);
            db.ConfirmDiscovery(source,show,2,now);
            db.ConfigureEncoder(encoder);
            db.SetPermission(show,"tracking",true);db.SetPermission(show,"download",true);
            db.StartDrill();
            const string xml="<rss version='2.0'><channel><title>离线演练 第二季</title><item><title>离线演练 S2E03 [简中]</title><enclosure type='video/mp4' url='https://media.example.org/episode03.mp4'/></item></channel></rss>";
            var report=db.ImportFeedSnapshot(source,show,2,xml,true);
            var gap=db.DiscoveryQueue(DateTimeOffset.UtcNow).Single();
            int requests=0;
            Task<FeedDownloadResult> Receive(FeedDownloadRequest r,CancellationToken token){
                requests++;
                throw new OperationCanceledException();
            }
            check(report.Entries.Length==1&&!db.SourceDownloadAllowed(source)&&
                await db.PrepareFeedEpisode(report,gap,tail,true,Receive)==null&&requests==0,
                $"RSS {source} 无来源授权时在请求前拒绝");
            db.Stop();
            if(source!="AniCh")continue;
            db.SetSourceDownload(source,true);
            check(db.SourceDownloadAllowed(source)&&!db.AllowedMediaHost(source,new Uri(report.Entries.Single().Mp4)),
                "RSS 测试源授权不会放开演练域名的联网下载");
            db.StartDrill();
            bool cancelled=false;
            try{await db.PrepareFeedEpisode(report,gap,tail,true,Receive);}catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&requests==1&&db.Intakes().Count==0,"RSS 已授权简中正片到达传输入口，取消不接收");
            db.Stop();
            db.SetSourceDownload(source,false);
            db.StartDrill();
            check(await db.PrepareFeedEpisode(report,gap,tail,true,Receive)==null&&requests==1,
                "RSS 来源授权撤销后旧报告不可触发传输");
            db.Stop();
        }
    }
    public static async Task Run(string temp,string ffmpeg,string ffprobe,string sourceVideo,string tailVideo,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"rss-flow-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(root,"offline.db");
        const string show="fixture03";
        const string xml="""
            <rss version="2.0"><channel><title>离线演练 第二季</title>
              <item><title>离线演练 S2E03 [简中]</title>
                <enclosure type="video/mp4" url="https://media.example.org/episode03.mp4"/>
              </item>
            </channel></rss>
            """;
        var rss=Path.Combine(root,"sample.rss");
        await File.WriteAllTextAsync(rss,xml);
        var sourceHash=MediaEngine.Hash(sourceVideo);
        var tailHash=MediaEngine.Hash(tailVideo);
        var tools=new MediaEngine(ffmpeg,ffprobe);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=deadline.Token;
        using var store=new Store(database);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        SiteDetail row=new(show,"离线样片",2,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
        store.RecordScan(new("AniCh","main",now,[1,2,3,4,5,6,7],[row]),now);
        store.ConfirmDiscovery("AniCh",show,2,now);
        store.ConfigureEncoder(ffmpeg);
        store.SetSourceDownload("AniCh",true);
        store.SetRenderPreferences(new(){Route=RenderRoute.Standard});
        store.SetPermission(show,"tracking",true);store.SetPermission(show,"download",true);
        store.StartDrill();
        var report=store.ImportFeedSnapshot("AniCh",show,2,await File.ReadAllTextAsync(rss,ct),true,ct);
        check(report.Status=="ok"&&report.Added==1&&store.ImportFeedSnapshot("AniCh",show,2,xml,true,ct).Added==0,
            "feed flow local RSS import is idempotent");
        var entry=store.FeedObservations().Single();
        check(entry.Show==show&&entry.Season==2&&entry.Episode==3,"feed flow persisted season and episode identity");
        var handler=new LocalEpisode(sourceVideo);
        var gap=store.DiscoveryQueue(DateTimeOffset.UtcNow).Single();
        FeedDownloadResult? saved=null;
        async Task<FeedDownloadResult> Receive(FeedDownloadRequest request,CancellationToken token){
            saved=await store.DownloadFeedCore(request,handler,tools.Probe,token);
            store.Stop(); // simulate shutdown after rename but before queue handoff
            return saved;
        }
        check(await store.PrepareFeedEpisode(report,gap,tailVideo,false,Receive,ct)==null&&
            await store.PrepareFeedEpisode(report with{Status="partial"},gap,tailVideo,true,Receive,ct)==null&&handler.Gets==0,
            "feed flow needs complete evidence and explicit authorization");
        check(await store.PrepareFeedEpisode(report,gap,tailVideo,true,Receive,ct)==null&&store.Intakes().Count==0,
            "feed flow shutdown after download stops queue handoff");
        var result=saved??throw new Exception("missing download");
        store.StartDrill();
        var endpoint=new Uri("https://media.example.org/feed.xml");
        Task<FeedReport> Read(CancellationToken t)=>Task.FromResult(store.ImportFeedSnapshot("AniCh",show,2,xml,true,t));
        var intake=await store.RefreshAndPrepare("AniCh",show,2,endpoint,tailVideo,true,ct,Read,Receive);
        check(intake.Count==1&&intake[0]>0&&!store.Intakes().Single().Bind&&await store.PrepareFeedEpisode(report,gap,tailVideo,true,Receive,ct)==null&&handler.Gets==1,
            "feed flow reuses verified source after stop without duplicate, does not authorize posting");
        check(handler.Gets==1&&result.Bytes==new FileInfo(sourceVideo).Length&&MediaEngine.Hash(result.Path)==sourceHash&&
            result.Media.Audio&&result.Media.Duration>0,"feed flow in-memory transport streamed MP4 verified by real ffprobe");
        check(await store.ProcessIntake(ct),"feed flow accepted input is independently verified by intake");
        var accepted=store.Intakes().Single();
        var output=accepted.Output;
        var id=accepted.RenderId;
        check(await RenderQueueRunner.RunOne(database,ct)&&store.RenderJobs().Single().State=="completed","feed flow real FFmpeg queue completed");
        var proof=JsonSerializer.Deserialize<RenderEvidence>(store.RenderJobs().Single().Evidence)!;
        var final=await tools.Probe(output,ct);
        var tail=await tools.Probe(tailVideo,ct);
        check(proof.OutputHash==MediaEngine.Hash(output)&&proof.SourceHash==sourceHash&&proof.TailHash==tailHash&&
            Math.Abs(final.Duration-result.Media.Duration-tail.Duration)<0.6&&final.Audio,"feed flow duration, audio and render fingerprints match");
        store.BindDelivery(id,entry.Season,entry.Episode);
        var platform=new MemoryPlatform();
        await store.ProcessDelivery(platform,ct);
        check(platform.SubmitCalls==0&&store.Deliveries().Single().State=="等待授权","feed flow download permission never grants submission");
        store.SetPermission(show,"upload",true);
        await store.ProcessDelivery(platform,ct);
        var receipt=store.Submissions().Single();
        var seen=(await platform.Find(receipt.Account,receipt.Attempt,ct)).Single();
        check(receipt.State=="accepted"&&receipt.Show==show&&receipt.Season==2&&receipt.Episode==3&&receipt.Version==proof.OutputHash&&
            seen.Code==0&&seen.Aid==receipt.Aid&&seen.Bvid==receipt.Bvid&&store.Deliveries().Single().State=="回读一致",
            "feed flow MemoryPlatform receipt verified for exact rendered episode");
        await store.ProcessDelivery(platform,ct);
        check(platform.SubmitCalls==1&&store.Transfers().Single().State=="已传完"&&MediaEngine.Hash(sourceVideo)==sourceHash&&
            MediaEngine.Hash(tailVideo)==tailHash&&MediaEngine.Hash(result.Path)==sourceHash,"feed flow no duplicate submission and all source bytes preserved");
        store.Stop();
    }
}
