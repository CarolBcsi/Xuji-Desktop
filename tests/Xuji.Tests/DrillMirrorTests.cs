using Xuji.Core;

public static class DrillMirrorTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"多源半批恢复 · "+label);
        const string show="Mirror37";
        var root=Directory.CreateDirectory(Path.Combine(temp,"drill-mirror-"+Guid.NewGuid().ToString("N"))).FullName;
        string Dir(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        var path=Path.Combine(Dir("store"),"offline.db");
        var folder=Dir("sources");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        async Task<string> Clip(string name,string color){
            var file=Path.Combine(folder,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=320x240:r=24",
                "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1","-c:v","libx264",
                "-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        var a=await Clip(show+"-S01E03-FSDM","yellow");
        var b=await Clip(show+"-S01E05-FSDM","green");
        var c=await Clip(show+"-S01E07-AniCh","red");
        var tail=await Clip("片尾","blue");
        var manifest=Path.Combine(folder,"三集.json");
        var primary=await BatchAuthor.Prepare(show,1,"FSDM",[a,b],ct);
        var secondary=await BatchAuthor.Prepare(show,1,"AniCh",[c],ct);
        BatchManifest.SaveNew(manifest,new(show,1,[..secondary.Files,..primary.Files]));
        var sums=new[]{a,b,c,tail,manifest}.ToDictionary(x=>x,MediaEngine.Hash);
        using var db=new Store(path);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"云影",1,"日本",2,"ok",[1,2,3,4,5,6,7],[1,2,4,6],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.ImportSourcePage("FSDM",show,1,"""[{"title":"云影","link":"https://fixture.invalid/watch/37"}]""");
        db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":37,"title":"云影"}]}""");
        foreach(var candidate in db.SourceCandidates(show,1))db.BindSource(candidate,true);
        foreach(var hit in db.SourceCandidates(show,1)){
            var report=db.ImportSourceEpisodes(hit,$"""
                <rss version="2.0"><channel><title>云影</title>
                  <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/3.mp4"/></item>
                  <item><title>第5话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/5.mp4"/></item>
                  <item><title>第7话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/7.mp4"/></item>
                </channel></rss>
                """,true);
            if(report.Status!="ok"||report.Added!=3)throw new InvalidDataException("三集镜像夹具不完整。");
        }
        if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("未能启动隔离队列。");
        var control=db.Control();
        var plan=await db.PreviewBatch(show,1,[3,5,7],false,manifest,tail,ct);
        var batch=db.QueueBatch(plan,false);
        Test(await db.ProcessMirror(ct,control.Generation)&&db.Intakes().Single().Episode==7,
            "备源补上新增集，原站两处缺口仍排队");
        // An actual sharing violation, without altering the retry clock or editing queue rows.
        using(var held=File.Open(tail,FileMode.Open,FileAccess.Read,FileShare.None)){
            if(!await db.ProcessMirror(ct,control.Generation))throw new InvalidOperationException("未领取第二集任务。");
        }
        var jobs=db.BatchHistoryRows().Single().Jobs;
        var handoff=jobs.Single(x=>x.State=="已交接");
        var waiting=jobs.Single(x=>x.State=="等待");
        var pending=jobs.Single(x=>x.State=="退避");
        var intake=db.Intakes().Single();
        Test(handoff.Offer.Route.Source=="AniCh"&&handoff.IntakeId==intake.Id&&handoff.Offer.Digest==sums[c]&&
            waiting.Offer.Route.Source=="FSDM"&&pending.Offer.Route.Source=="FSDM"&&pending.Failures==1&&pending.Retry!=null,
            "同一批保留备源交接凭据、原站共享冲突退避期限及未领取任务");
        var snap=OfflineBackup.Create(path,Dir("snapshots"));
        var preview=RestoreDrill.Inspect(snap.Directory,ct);
        var rows=preview.Inventory.Where(r=>r.Kind=="离线镜像").ToArray();
        Test(preview.NeedsReview&&rows.Length==3&&rows.All(r=>r.Count==1&&r.Review==(r.State!="已交接"))&&
            jobs.All(j=>rows.Any(r=>r.State==j.State)),"预检区分三种状态，只要求复核两项在途镜像");
        var result=await RestoreDrill.Run(preview,Dir("history"),ct);
        Test(result.NeedsReview&&await RestoreDrill.Verify(result.Directory,ct)==result,
            "试开和脱离源复核均保留未决标志");
        foreach(var (leaf,folderName) in new[]{(result.Baseline,"基线"),(result.Trial,"试开")}){
            var review=RestoreInventory.Read(leaf,ct).Where(x=>x.Kind=="离线镜像").ToArray();
            Test(review.Length==2&&review.Any(x=>x.State=="已失效"&&x.Count==2&&x.Review)&&
                review.Any(x=>x.State=="已交接"&&x.Count==1&&!x.Review),folderName+"按停机新代次标出两项失效，不重置已交接集");
            // Only disposable copies may be opened through Store, never the sealed proof pair.
            var branch=Dir(folderName);
            foreach(var file in OfflineBackup.Verify(leaf).Files)
                File.Copy(Path.Combine(leaf,file.Name),Path.Combine(branch,file.Name),false);
            using var copy=new Store(Path.Combine(branch,"offline.db"));
            var generation=copy.Control().Generation;
            var prior=copy.BatchHistoryRows().Single();
            Test(prior.Id==batch&&prior.Jobs.Single(j=>j.Id==handoff.Id)==handoff&&
                prior.Jobs.Single(j=>j.Id==pending.Id) is {State:"已失效",Failures:1,Retry:null}&&
                prior.Jobs.Single(j=>j.Id==waiting.Id).State=="已失效"&&
                prior.Jobs.All(j=>jobs.Single(old=>old.Id==j.Id).Offer==j.Offer),folderName+"保留逐集选源与指纹、失败计数及交接号");
            Test(copy.Control().Intent=="stopped"&&generation>control.Generation&&
                !copy.RetryMirror(pending.Id,control.Generation)&&!copy.RetryMirror(pending.Id,generation)&&
                !await copy.ProcessMirror(ct,control.Generation)&&!await copy.ProcessMirror(ct,generation)&&
                copy.Intakes().Single()==intake&&copy.Submissions().Count==0,
                folderName+"旧回调和当前代次均不能领取、强制重试或重复交接");
        }
        Test(await RestoreDrill.Verify(result.Directory,ct)==result&&db.Control()==control&&
            db.BatchHistoryRows().Single().Jobs.SequenceEqual(jobs)&&db.Intakes().Single()==intake&&
            sums.All(x=>MediaEngine.Hash(x.Key)==x.Value)&&MediaEngine.Hash(intake.Source)==sums[c],
            "源库运行代次、退避期限、已交接文件及所有原始夹具不变");
        db.Stop();
    }
}
