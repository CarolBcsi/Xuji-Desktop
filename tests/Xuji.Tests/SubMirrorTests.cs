using Xuji.Core;

public static class SubMirrorTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string show="WeekA40";
        void Test(bool ok,string label)=>check(ok,"分集镜像 · "+label);
        static bool Refused(Action action){
            try{action();return false;}
            catch(InvalidOperationException){return true;}
        }
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var root=Directory.CreateDirectory(Path.Combine(temp,"sub-mirror-"+Guid.NewGuid().ToString("N"))).FullName;
        WeekLabAssets.Prepare(root,DateTimeOffset.UtcNow,default);
        var file=Path.Combine(root,"drop","WeekA40-S01E03-FSDM.mp4");
        var tail=Path.Combine(root,"tail","tail.mp4");
        var manifest=Path.Combine(root,"drop","episode.json");
        File.Copy(Path.Combine(root,"input",show+".mp4"),file);
        var sample=BatchAuthor.Prepare(show,1,"FSDM",[file]).GetAwaiter().GetResult();
        BatchManifest.SaveNew(manifest,sample);
        var digest=sample.Files.Single().Sha256;
        var ending=MediaEngine.Hash(tail);
        var listHash=MediaEngine.Hash(manifest);
        var hit=db.SourceCandidates(show,1).Single(c=>c.Bound&&c.Source=="FSDM");
        var feed=db.ImportSourceEpisodes(hit,"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/FSDM/3.mp4"/></item>
            </channel></rss>
            """,true);
        if(feed.Status!="ok"||feed.Added!=1)throw new InvalidDataException("演练附件未登记："+feed.Reason);
        void Set(string mode){
            db.Stop();
            db.ApplySubscription(db.PreviewSubscription(db.ReadSubscription(show,1),mode,"3"));
            s.Start();
        }
        SourceRoute Route()=>db.SourceRoutes(show,1).Single(r=>r.Episode==3);
        MirrorOffer Single()=>db.PreviewMirror(Route(),file,tail).GetAwaiter().GetResult();
        MirrorBatch Batch()=>db.PreviewBatch(show,1,[3],false,manifest,tail).GetAwaiter().GetResult();
        s.Start();
        var route=Route();
        var initial=Single();
        var batch=Batch();
        Test(route is {Source:"FSDM",Attachment:true}&&initial.Digest==digest&&
            batch.Lines.Single().Offer.Digest==digest&&s.Report().Rows.Single(r=>r.Episode==3).CanMirror,
            "订阅全季时单集和批量预检均核对原站第三集与合成片摘要");
        Set("跳过");
        var excluded=s.Report();
        Test(Route()==route&&excluded.Rows.Single(r=>r.Episode==3) is {HasAttachment:true,CanReceive:false,CanMirror:false}&&
            db.ExplainRoute(excluded,3).Single(c=>c.Mirror).Source=="FSDM",
            "跳过第三集保留原附件观察及优选解释，但收件与镜像资格同时撤回");
        Test(Refused(()=>Single())&&Refused(()=>Batch()),
            "有本机文件、尾段和有效清单仍不可为未订阅集生成单集或批量预检");
        Test(Refused(()=>db.QueueMirror(initial,false))&&Refused(()=>db.QueueBatch(batch,false)),
            "取消该集订阅后原单集和整批确认均不能使用");
        var generation=db.Control().Generation;
        var replay=initial with{Generation=generation,Ticket=initial.Ticket with{Generation=generation}};
        Test(Refused(()=>db.QueueMirror(replay,false))&&db.MirrorJobs().Length==0&&db.BatchHistoryRows().Length==0,
            "替换旧预检代次也不能绕过当前订阅范围，不遗留任务或批次");
        Set("只追");
        Test(Refused(()=>db.QueueMirror(initial,false))&&Refused(()=>db.QueueBatch(batch,false))&&
            s.Report().Filter("可镜像").Single().Episode==3&&Single().Digest==digest,
            "只追第三集后恢复预检资格，不能复用原先确认");
        var id=db.QueueBatch(Batch(),false);
        var saved=db.BatchHistoryRows().Single();
        Test(saved.Id==id&&saved.Jobs.Single().Offer.Digest==digest&&!saved.Bind&&db.CancelBatch(id)==1,
            "重新预检后只登记订阅范围内的一集，可在后台交接前撤销");
        db.Stop();
        Test(MediaEngine.Hash(file)==digest&&MediaEngine.Hash(tail)==ending&&MediaEngine.Hash(manifest)==listHash&&
            db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "切换订阅及撤销后合成正片、尾段和清单不变，未触发接收、剪辑或投稿");
    }
}
