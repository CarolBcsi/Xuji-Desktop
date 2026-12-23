using Xuji.Core;

public static class EditionMirrorTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        const string show="WeekA40",source="FSDM";
        void Test(bool ok,string name)=>check(ok,"版本镜像 · "+name);
        static bool Denied(Action action){
            try{action();return false;}
            catch(InvalidOperationException){return true;}
        }
        using var box=new RouteSandbox(root,examples,ffmpeg);
        var db=box.Db;
        var media=Directory.CreateDirectory(Path.Combine(root,"edition-mirror-"+Guid.NewGuid().ToString("N"))).FullName;
        WeekLabAssets.Prepare(media,DateTimeOffset.UtcNow,default);
        var file=Path.Combine(media,"drop","WeekA40-S01E03-FSDM.mp4");
        File.Copy(Path.Combine(media,"input",show+".mp4"),file);
        var tail=Path.Combine(media,"tail","tail.mp4");
        var manifest=Path.Combine(media,"drop","edition.json");
        var sample=BatchAuthor.Prepare(show,1,source,[file]).GetAwaiter().GetResult();
        BatchManifest.SaveNew(manifest,sample);
        var digest=sample.Files.Single().Sha256;
        var ending=MediaEngine.Hash(tail);
        var listHash=MediaEngine.Hash(manifest);
        var hit=db.SourceCandidates(show,1).Single(c=>c.Bound&&c.Source==source);
        var feed=db.ImportSourceEpisodes(hit,"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/FSDM/3.mp4"/></item>
            </channel></rss>
            """,true);
        if(feed.Status!="ok"||feed.Added!=1)throw new InvalidDataException("演练附件未登记："+feed.Reason);

        void Set(string mode){
            db.Stop();
            db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),mode,false));
            box.Start();
        }
        SourceRoute Winner()=>db.SourceRoutes(show,1).Single(r=>r.Episode==3);
        MirrorOffer Single(SourceRoute route)=>db.PreviewMirror(route,file,tail).GetAwaiter().GetResult();
        MirrorBatch Batch()=>db.PreviewBatch(show,1,[3],false,manifest,tail).GetAwaiter().GetResult();
        EditionRow Attachment()=>db.ReadEdition(show,1).Rows.Single(r=>r.Episode==3&&r.Source==source);
        bool Empty()=>db.MirrorJobs().Length==0&&db.BatchHistoryRows().Length==0;
        box.Start();
        var original=Winner();
        var initial=Single(original);
        var batch=Batch();
        Test(Attachment() is {Language:"未知",Eligible:true,Winner:true,Attachment:true}&&
            initial.Digest==digest&&batch.Lines.Single().Offer.Digest==digest&&Empty(),
            "无字幕标记的原站附件在不限模式可单项和批量预检，尚未登记");
        Set("简中优先");
        var fallback=Winner();
        Test(fallback.Source==source&&fallback.Revision==original.Revision&&fallback!=original&&
            Single(fallback).Digest==digest&&Batch().Lines.Single().Offer.Route.Source==source,
            "简中优先允许无标记附件回落，沿用同一映射却重新确认版本凭据");
        Test(Denied(()=>Single(original))&&Denied(()=>db.QueueMirror(initial,false))&&
            Denied(()=>db.QueueBatch(batch,false))&&Empty(),
            "来源相同也不复用改选前的单项线路、确认及批量预检");
        var offer=Single(fallback);
        var approved=Batch();
        Set("仅简中");
        bool visited=false;
        var skip=db.RefreshAndPrepare(source,show,1,new Uri("https://fixture.invalid/feed.xml"),tail,true,default,
            _=>{visited=true;return Task.FromResult(feed);},
            (_,_)=>throw new InvalidOperationException("不应传输")).GetAwaiter().GetResult();
        Test(!visited&&skip.Count==0,"启用版本规则时旧直收入口不能自行跳过选源验证");
        var report=box.Report();
        Test(Attachment() is {Language:"未知",Attachment:true,Eligible:false,Winner:false}&&
            report.Rows.Single(r=>r.Episode==3) is {HasAttachment:false,CanReceive:false,CanMirror:false}&&
            !db.ExplainRoute(report,3).Any(c=>c.Mirror),
            "严格模式保留未标明字幕的原附件依据，不再提供镜像或收件入口");
        Test(Denied(()=>Single(fallback))&&Denied(()=>Batch())&&Empty(),
            "清单、正片和尾段齐全时严格模式仍拒绝旧线路单项及重新发起的批量预检");
        Test(Denied(()=>db.QueueMirror(offer,true))&&Denied(()=>db.QueueBatch(approved,true))&&Empty(),
            "原番仍有模拟投稿权限也不能替代严格模式的附件选择条件");
        Set("不限");
        var fresh=Single(Winner());
        var next=Batch();
        Test(fresh.Route.Source==original.Source&&fresh.Route.Revision==original.Revision&&
            fresh.Route!=original&&fresh.Digest==digest&&next.Stamp!=batch.Stamp&&
            Denied(()=>Single(original))&&Denied(()=>db.QueueBatch(batch,false)),
            "恢复不限后原附件可重新选择，旧线路与旧批次仍失效");
        Test(Denied(()=>db.QueueMirror(fresh with{Route=original},false))&&Empty(),
            "新代次的单项预检替换为旧线路也不能通过登记");
        var id=db.QueueBatch(next,false);
        var saved=db.BatchHistoryRows().Single();
        Test(saved.Id==id&&!saved.Bind&&saved.Jobs.Single().Offer.Route==next.Lines.Single().Offer.Route&&
            db.CancelBatch(id)==1,"仅新确认可登记单集批次，持久化当前版本且交接前可撤销");
        db.Stop();
        db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),"仅简中",false));
        string Rss(string tag)=>$"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第7话 [{tag}]</title><enclosure type="video/mp4" url="https://fixture.invalid/FSDM/7.mp4"/></item>
              <item><title>第8话 [CHT]</title><enclosure type="video/mp4" url="https://fixture.invalid/FSDM/8.mp4"/></item>
            </channel></rss>
            """;
        var imported=db.ImportSourceEpisodes(hit,Rss("CHS"),true);
        var eligible=db.SourceOptions(show,1).Where(x=>x.Source==source).ToArray();
        Test(imported.Status=="ok"&&eligible is [{Episode:7,Attachment:true,Line:""}]&&
            db.ReadEdition(show,1).Rows.Single(r=>r.Source==source&&r.Episode==8) is {Language:"繁中",Eligible:false},
            "同一订阅逐集识别附件标题，简中第七集保留、繁中第八集排除，不把标题写成线路");
        var conflict=db.ImportSourceEpisodes(hit,Rss("CHT"),true);
        Test(conflict.Status=="partial"&&!db.SourceOptions(show,1).Any(x=>x.Source==source)&&
            db.FeedObservations().Single(x=>x.Show==show&&x.Source==source&&x.Episode==7).Title.Contains("CHS"),
            "同集同地址改为繁中仍按附件冲突处理，保留首见记录且不沿用旧简中授权");
        Test(MediaEngine.Hash(file)==digest&&MediaEngine.Hash(tail)==ending&&MediaEngine.Hash(manifest)==listHash&&
            db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "版本往返及撤回未修改投递件、尾段和清单，未触发处理或投稿");
    }
}
