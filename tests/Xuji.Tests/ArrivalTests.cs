using Microsoft.Data.Sqlite;
using Xuji.Core;

static class ArrivalTests {
    sealed class OfflineTransport(string fixture):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            if(request.Method!=HttpMethod.Get||request.RequestUri?.AbsoluteUri!="https://media.example.org/episode11.mp4"||
               request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))
                throw new InvalidOperationException("unexpected offline fixture request");
            var body=new ByteArrayContent(File.ReadAllBytes(fixture));
            body.Headers.ContentType=new("video/mp4");
            var result=new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=body};
            result.Headers.ETag=new("\"local-fixture\"");
            return Task.FromResult(result);
        }
    }
    public static async Task Run(string temp,string ffmpeg,string main,string tail,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"arrival-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(home,"audit.db");
        using var db=new Store(file);
        const string show="Arrival33",uid="812";
        var now=DateTimeOffset.UtcNow.AddMinutes(-4);
        var detail=new SiteDetail(show,"初雪",2,"日本",2,"ok",Enumerable.Range(1,12).ToArray(),[1],[2],[3],[4]);
        db.RecordScan(new("AniCh","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("AniCh",show,2,now);db.ConfigureEncoder(ffmpeg);
        void Enable(){foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);}
        db.SetSourceDownload("AniCh",true);
        db.SetRenderPreferences(new(){Route=RenderRoute.Standard});
        Enable();db.StartDrill();
        void Sql(string sql){
            using var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file}.ToString());c.Open();
            using var cmd=c.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        static bool Blocked(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
        void Test(bool ok,string label)=>check(ok,"03-19 "+label);
        var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(x=>x.Episode);
        Test(gaps.Keys.Order().SequenceEqual(Enumerable.Range(5,8)),"exclude local/rendered/public/review before accepting");
        var five=gaps[5];
        var plain=db.CheckArrival(five);
        Test(plain.Account==""&&plain.Batch=="","offline preparation with no bound account is not posting approval");
        var stamp=now;
        CaptureSession Round(string id=uid,bool start=true){
            stamp=stamp.AddSeconds(2);
            var session=start?db.BeginCapture(id,1):db.CurrentCapture(id)!;
            session=db.SaveCapturePage(session,new(id,stamp,1,1,2,[
                new(105,"BV0000000105",show,2,5,"59","public"),new(106,"BV0000000106",show,2,6,"59","review")]));
            return db.SaveCaptureCollection(session,new(id,stamp,"59",show,2,1,[105]));
        }
        var round=Round();
        Test(Blocked(()=>db.AddIntake(five,main,tail,false,ticket:plain))&&db.Intakes().Count==0,"new archive blocks stale manual handoff");
        Test(Blocked(()=>db.AddIntake(gaps[6],main,tail,false)),"standalone intake cannot bypass review state");
        var drop=Directory.CreateDirectory(Path.Combine(home,"drop")).FullName;
        long[] Watch(params int[] episodes)=>db.WatchInbox(episodes.Select(n=>gaps[n]).ToArray(),drop,tail,false,db.Control().Generation);
        Test(Blocked(()=>Watch(7,5))&&db.Inbox().Count==0,"mixed batch rejected as one transaction");
        var watch=Watch(7).Single();
        Test(Blocked(()=>db.AddIntake(gaps[7],main,tail,false)),"manual intake cannot bypass existing watch");
        var stale=db.CheckArrival(gaps[8]);
        round=db.SaveCaptureCollection(round,new(uid,stamp,"59",show,2,0,[]),true);
        Test(Blocked(()=>db.AddIntake(gaps[8],main,tail,false,ticket:stale))&&db.Intakes().Count==0,"changed membership revision invalidates selection");
        await db.PollInbox(default);
        Test(db.Inbox().Single(x=>x.Id==watch).Status=="待核实","implicit account watch pauses before file appears");
        var assigned=db.AddIntake(gaps[8],main,tail,false);
        db.BeginCapture(uid,1);
        Test(!await db.ProcessIntake(default)&&db.IntakeReason(assigned).Contains("档案"),"pending intake cannot consume previous round");
        Test(Blocked(()=>db.RecheckArrival(assigned))&&Blocked(()=>db.AddIntake(gaps[9],main,tail,false)),"incomplete latest archive blocks recheck and standalone intake");
        round=Round(uid,false);
        using(var reopened=new Store(file)){
            Test(!await reopened.ProcessIntake(default)&&reopened.Intakes().Single().State=="queued","restart cannot auto-refresh confirmed receipt");
            reopened.RecheckArrival(assigned);
        }
        Test(await db.ProcessIntake(default)&&db.Intakes().Single().State=="ready","fresh explicit check resumes one job");
        var ready=db.Intakes().Single();
        var kept=MediaEngine.Hash(ready.Local);
        var prior=db.Shows().Single();
        db.PauseMaterials(show);
        Test(!await RenderQueueRunner.RunOne(file,default)&&MediaEngine.Hash(ready.Local)==kept,"paused show cannot render, received file protected");
        Test(Blocked(()=>db.PauseMaterials(show,prior)),"stale dialog cannot apply after permission change");
        Enable();db.PauseMaterials(show);Enable();
        Test(db.Intakes().Count==1&&!db.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==8),"repeated permission toggles create no duplicate");
        Sql("CREATE TABLE migration_history(idx INTEGER PRIMARY KEY,show_id TEXT,episode TEXT,render TEXT,upload TEXT,state TEXT); INSERT INTO migration_history VALUES(1,'Arrival33','8.0','done','submitted','待核实'),(2,'Arrival33','9','done','submitted','待核实')");
        Test(!await RenderQueueRunner.RunOne(file,default)&&db.IntakeReason(assigned).Contains("旧回执"),"late legacy receipt pauses rendering before work starts");
        Test(!db.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==9)&&Blocked(()=>db.AddIntake(gaps[9],main,tail,false)),"re-enabled entries exclude unresolved historical episodes");
        Sql("UPDATE migration_history SET state='仅留档' WHERE idx=1");
        Test(await RenderQueueRunner.RunOne(file,default)&&db.RenderJobs().Single().State=="completed","unrelated old receipt does not block a cleared episode");
        var pending=db.BeginOfflineSubmission("test-local",show,2,10,"fixture",db.Control().Generation);
        db.MarkSubmissionUnknown(pending.Attempt);
        db.PauseMaterials(show);Enable();
        Test(Blocked(()=>db.AddIntake(gaps[10],main,tail,false))&&!db.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==10),"unresolved submission remains blocked across permission reset");
        var xml="<rss version='2.0'><channel><title>演练 第二季</title><item><title>演练 S2E11 [简中]</title><enclosure type='video/mp4' url='https://media.example.org/episode11.mp4'/></item></channel></rss>";
        var feed=db.ImportFeedSnapshot("AniCh",show,2,xml,true);
        int requests=0;
        Task<FeedDownloadResult> Receive(FeedDownloadRequest r,CancellationToken token){
            requests++;db.BeginCapture(uid,1);
            throw new OperationCanceledException();
        }
        Test(feed.Entries.Length==1,"isolated RSS fixture identifies a unique episode");
        Sql("INSERT INTO migration_history VALUES(3,'Arrival33','11','done','submitted','待核实')");
        Test(await db.PrepareFeedEpisode(feed,gaps[11],tail,true,Receive)==null&&requests==0,"feed checks old receipts before invoking transport");
        Sql("UPDATE migration_history SET state='仅留档' WHERE idx=3");
        var waiting=Watch(11).Single();
        Test(await db.PrepareFeedEpisode(feed,gaps[11],tail,true,Receive)==null&&requests==0,"feed cannot race an existing local watch");
        db.CancelInbox(waiting);
        var tools=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        int completedTransfers=0;
        async Task<FeedDownloadResult> ReplaceAfterTransfer(FeedDownloadRequest r,CancellationToken token){
            var verified=await db.DownloadFeedCore(r,new OfflineTransport(main),tools.Probe,token);
            completedTransfers++;db.BeginCapture(uid,1);return verified;
        }
        var held=await db.PrepareFeedEpisode(feed,gaps[11],tail,true,ReplaceAfterTransfer);
        Test(held==null&&completedTransfers==1&&!db.Intakes().Any(x=>x.Episode==11),"archive turnover between verified transfer and intake prevents handoff");
        Round(uid,false);
        db.PauseMaterials(show);Enable();
        var admitted=await db.PrepareFeedEpisode(feed,gaps[11],tail,true,ReplaceAfterTransfer);
        Test(admitted>0&&completedTransfers==1&&db.Intakes().Single(x=>x.Episode==11).Bind==false,"re-enable reuses verified attachment exactly once without transfer or posting");
        Test(await db.PrepareFeedEpisode(feed,gaps[11],tail,true,ReplaceAfterTransfer)==null&&completedTransfers==1,"repeat prepare sees accepted material");
        Test((await db.AuditMaterials(show)).Lines.Any(x=>x.Added&&x.Episode==11&&x.Path.Contains("feed-downloads")),"verified feed receipt identifies new attachment");
        var pick=db.CheckArrival(gaps[12]);
        Round("813");
        Test(Blocked(()=>db.AddIntake(gaps[12],main,tail,false,ticket:pick)),"ambiguous account mapping requires an explicit account");
        var sheet=db.ReadEpisodeWork(new("AniCh",show,2,uid));
        var target=db.PrepareEpisodePick(sheet.Stamp,[12]);
        Test(db.WatchInbox([gaps[12]],drop,tail,false,db.Control().Generation,target).Length==1,"explicit account handoff remains available for two owners");
        var audit=await db.AuditMaterials(show);
        Test(audit.Lines.Any(x=>x.Added&&x.Episode==8)&&audit.Lines.Any(x=>x.Manual)&&MediaEngine.Hash(ready.Local)==kept,"restriction and re-enable retain evidence for manual reconciliation");
        db.Stop();
    }
}