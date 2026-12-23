using Xuji.Core;

public static class RouteMirrorTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string show="WeekA40";
        void Test(bool ok,string text)=>check(ok,"选源镜像 · "+text);
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var root=Directory.CreateDirectory(Path.Combine(temp,"route-mirror-"+Guid.NewGuid().ToString("N"))).FullName;
        WeekLabAssets.Prepare(root,DateTimeOffset.UtcNow,default);
        var folder=Path.Combine(root,"drop");
        var tail=Path.Combine(root,"tail","tail.mp4");
        var manifest=Path.Combine(folder,"both.json");
        var single=Path.Combine(folder,"original-only.json");
        BatchManifest Sample(string source,string asset){
            var file=Path.Combine(folder,$"{show}-S01E03-{source}.mp4");
            File.Copy(Path.Combine(root,"input",asset+".mp4"),file);
            return BatchAuthor.Prepare(show,1,source,[file]).GetAwaiter().GetResult();
        }
        var original=Sample("FSDM","WeekA40");
        var alternate=Sample("AniCh","WeekB40");
        var first=original.Files.Single();
        var second=alternate.Files.Single();
        BatchManifest.SaveNew(manifest,new(show,1,[second,first]));
        BatchManifest.SaveNew(single,original);
        MirrorBatch Inspect(string path)=>db.PreviewBatch(show,1,[3],false,path,tail).GetAwaiter().GetResult();
        // Synthetic enclosure names are identifiers only, not endpoints to contact.
        void Attach(string source){
            var hit=db.SourceCandidates(show,1).Single(c=>c.Bound&&c.Source==source);
            var report=db.ImportSourceEpisodes(hit,$"""
                <rss version="2.0"><channel><title>星港</title>
                  <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/{source}/3.mp4"/></item>
                </channel></rss>
                """,true);
            if(report.Status!="ok"||report.Added!=1)throw new InvalidDataException("测试附件未登记："+report.Reason);
        }
        Attach("AniCh");
        s.Start();
        var mixed=s.Report();
        var choices=db.ExplainRoute(mixed,3);
        Test(mixed.Rows.Single(r=>r.Episode==3) is {Source:"FSDM",Attachment:"AniCh 备选",CanMirror:true}&&
            choices.Single(c=>c.Winner) is {Source:"FSDM",Mirror:false}&&
            choices.Single(c=>c.Mirror) is {Source:"AniCh",Winner:false},
            "原站仅观察时，分集解释将观察首选与可供授权的附件来源分开");
        var fallback=Inspect(manifest).Lines.Single();
        Test(fallback.Offer.Route.Source=="AniCh"&&fallback.Offer.Digest==second.Sha256&&fallback.Reason.Contains("仅观察"),
            "即使原站有本机文件，无附件也只预检已登记的备选副本");
        db.Stop();
        Attach("FSDM");
        s.Start();
        var previous=Inspect(manifest);
        Test(previous.Lines.Single().Offer is {Route.Source:"FSDM"} offer&&offer.Digest==first.Sha256&&
            s.Report().Rows.Single(r=>r.Episode==3).Attachment=="原站 FSDM"&&first.Sha256!=second.Sha256,
            "双源均有附件时优先原站，与清单倒序无关");
        db.Stop();
        var order=s.First("AniCh");
        var plan=db.PreviewRouteOrder(s.Report(),order,"");
        Test(plan.Proposed.Rows.Single(r=>r.Episode==3) is {Source:"AniCh",Attachment:"AniCh 备选",Changed:true}&&
            s.Report().Rows.Single(r=>r.Episode==3).Source=="FSDM","调整顺序预览同时显示首选和附件切换，未提前写入");
        db.ApplyRouteOrder(plan);
        s.Start();
        bool denied=false;
        try{db.QueueBatch(previous,false);}catch(InvalidOperationException){denied=true;}
        Test(denied&&db.MirrorJobs().Length==0&&db.BatchHistoryRows().Length==0,
            "停机改序再启动，禁止用旧批次确认交接原站样片");
        var updated=s.Report();
        var replacement=Inspect(manifest).Lines.Single().Offer;
        Test(db.ExplainRoute(updated,3).Single(c=>c.Mirror) is {Source:"AniCh",Winner:true}&&
            replacement.Route.Source=="AniCh"&&replacement.Digest==second.Sha256&&replacement.Route.BatchPolicy!=
            previous.Lines.Single().Offer.Route.BatchPolicy,"本季改序后解释、镜像预检、策略凭据与实际样片摘要一致");
        var missing=Inspect(single).Lines.Single();
        Test(missing.Offer.Digest==first.Sha256&&missing.Reason.Contains("无清单项"),
            "自动模式中首选附件缺少清单项，逐集注明改用原站的原因");
        db.Stop();
        db.ApplyRouteOrder(db.PreviewRouteOrder(s.Report(),order,"AniCh"));
        s.Start();
        denied=false;
        try{Inspect(single);}catch(InvalidOperationException ex)when(ex.Message.Contains("已固定来源")){denied=true;}
        Test(denied&&db.MirrorJobs().Length==0&&db.Intakes().Count==0,"固定备选后缺少对应样片不能跨源登记");
        var id=db.QueueBatch(Inspect(manifest),false);
        var saved=db.BatchHistoryRows().Single();
        Test(saved.Id==id&&!saved.Bind&&saved.Jobs.Single().Offer.Digest==second.Sha256&&db.CancelBatch(id)==1&&
            MediaEngine.Hash(Path.Combine(folder,first.Name))==first.Sha256&&
            MediaEngine.Hash(Path.Combine(folder,second.Name))==second.Sha256&&db.Submissions().Count==0,
            "重新核准后仅固定附件入队，撤销保留双份样片且不创建投稿");
        db.Stop();
    }
}
