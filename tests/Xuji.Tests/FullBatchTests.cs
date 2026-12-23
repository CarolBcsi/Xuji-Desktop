using Xuji.Core;

public static class FullBatchTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        void Test(bool success,string name)=>check(success,"整部镜像 · "+name);
        static bool Refused(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        const string show="Full36",site="FSDM";
        var root=Directory.CreateDirectory(Path.Combine(temp,"full-batch-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"store")).FullName,"offline.db");
        var folder=Directory.CreateDirectory(Path.Combine(root,"fixture")).FullName;
        var manifest=Path.Combine(folder,"整部核对.json");
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=deadline.Token;
        async Task<string> Clip(string name,string color){
            var file=Path.Combine(folder,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i","sine=frequency=490:sample_rate=48000","-t","1","-c:v","libx264",
                "-pix_fmt","yuv420p","-c:a","aac",file],ct);
            return file;
        }
        var a=await Clip(show+"-S01E03","red");
        var b=await Clip(show+"-S01E07","green");
        var c=await Clip(show+"-S01E08","yellow");
        var tail=await Clip("尾段","blue");
        BatchManifest.SaveNew(manifest,await BatchAuthor.Prepare(show,1,site,[c,b,a],ct));
        var hashes=new[]{a,b,c,tail,manifest}.ToDictionary(f=>f,MediaEngine.Hash);
        var detail=new SiteDetail(show,"雾城",1,"日本",2,"ok",[1,2,3,4,5,7,8],[1],[2],[4],[5]);
        var now=DateTimeOffset.UtcNow;
        var target=new EpisodeTarget(site,show,1);
        long batchId,generation;
        using(var db=new Store(path)){
            void Scan(int minute,SiteDetail source)=>db.RecordScan(new(site,"main",now.AddMinutes(minute),[1,2,3,4,5,6,7],[source]),now);
            Scan(-5,detail);
            db.ConfirmDiscovery(site,show,1,now);
            db.ConfigureEncoder(ffmpeg);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
            db.ImportSourcePage(site,show,1,"""[{"title":"雾城","link":"https://fixture.invalid/season/36"}]""");
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var report=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),"""
                <rss version="2.0"><channel><title>雾城</title>
                  <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/3.mp4"/></item>
                  <item><title>第7话</title><enclosure type="video/mp4" url="https://fixture.invalid/7.mp4"/></item>
                  <item><title>第8话</title><enclosure type="video/mp4" url="https://fixture.invalid/8.mp4"/></item>
                </channel></rss>
                """,true);
            if(report.Status!="ok"||report.Added!=3||!db.StartOffline(db.Control().Generation,false))
                throw new InvalidOperationException("整部镜像样例未就绪。");
            generation=db.Control().Generation;
            Task<MirrorBatch> Full()=>db.PreviewBatch(show,1,[],true,manifest,tail,ct);
            async Task<bool> Denied(int[] episodes){
                try{await db.PreviewBatch(show,1,episodes,true,manifest,tail,ct);return false;}
                catch(InvalidOperationException){return true;}
            }
            Test(await Denied([])&&!db.FullCompletion(show)&&db.MirrorJobs().Length==0,"三开不等于整部授权，普通缺集不会自动加入");
            db.SetFullCompletion(show,true);
            var plan=db.ReadEpisodeWork(target).FullPlan;
            Test(plan.Count==8&&plan[1]=="本地复用"&&plan[2]=="已有成片"&&plan[4]=="先核实稿件"&&
                 plan[5]=="先核实稿件"&&plan[6]=="缺少来源","从首集至可信最新分列复用、成片、公开、审核及无源");
            var stale=await Full();
            Test(stale.Pick is {IsFull:true}&&stale.Lines.Select(x=>x.Offer.Gap.Episode).SequenceEqual([3,7,8])&&await Denied([3]),
                 "仅预选可信缺集，整部与手动指定不能混用");
            Test(Refused(()=>db.QueueBatch(stale,true))&&Refused(()=>db.QueueMirror(stale.Lines[0].Offer,false))&&
                 db.MirrorJobs().Length==0&&db.BatchHistoryRows().Length==0,"整部不得绑定模拟投稿或拆单绕过范围确认");
            Scan(-4,detail with{Status="failed",Episodes=[1,2,99]});
            Test(await Denied([])&&Refused(()=>db.QueueBatch(stale,false))&&db.FullCompletion(show),"站点详情失败不扩大补全范围，不按旧快照接件");
            Scan(-3,detail);
            Test(Refused(()=>db.QueueBatch(stale,false)),"恢复后可信快照时间变化，旧预检不可入队");
            var before=await Full();
            db.SetFullCompletion(show,false);
            db.SetFullCompletion(show,true);
            Test(Refused(()=>db.QueueBatch(before,false))&&db.MirrorJobs().Length==0,"移除再加入须重做预检，不能复用旧授权");
            var unoccupied=await Full();
            var manual=db.QueueBatch(await db.PreviewBatch(show,1,[8],false,manifest,tail,ct),false);
            Test(Refused(()=>db.QueueBatch(unoccupied,false))&&db.MirrorJobs().Single().Offer.Gap.Episode==8,
                 "预检后最后一集被手动预约时整批不写入");
            var rest=await Full();
            Test(rest.Lines.Select(x=>x.Offer.Gap.Episode).SequenceEqual([3,7])&&db.ReadEpisodeWork(target).FullPlan[8]=="已安排",
                 "重新预选绕开已预约的手动批次");
            var staged=db.QueueBatch(rest,false);
            using(var other=new Store(path))other.SetFullCompletion(show,false);
            var history=db.BatchHistoryRows();
            Test(history.Single(x=>x.Id==staged).Jobs.All(j=>j.State=="已失效")&&
                 history.Single(x=>x.Id==manual).Jobs.Single().State=="等待"&&db.CancelBatch(manual)==1,
                 "另一连接移除整部只撤整部未交接任务，不影响手动选集");
            db.SetFullCompletion(show,true);
            var final=await Full();
            batchId=db.QueueBatch(final,false);
            Test(Refused(()=>db.QueueBatch(final,false))&&db.BatchHistoryRows().Single(x=>x.Id==batchId).Jobs.Length==3&&
                 db.MirrorJobs().Count(j=>j.State=="等待")==3,"整批唯一预约，二次提交不产生额外任务");
        }
        using var reopened=new Store(path);
        BatchHistory Current()=>reopened.BatchHistoryRows().Single(x=>x.Id==batchId);
        Test(Current() is {Full:true,Bind:false}&&await reopened.ProcessMirror(ct,generation),"重开隔离库后可领取已核准整部任务");
        var accepted=Current().Jobs.Single(x=>x.State=="已交接");
        var intake=reopened.Intakes().Single();
        Test(accepted.IntakeId==intake.Id&&!intake.Bind&&intake.Source!=accepted.Offer.File&&
             MediaEngine.Hash(intake.Source)==hashes[accepted.Offer.File]&&Current().Jobs.Count(j=>j.State=="等待")==2,
             "仅交接一集，真实落盘副本与预检指纹一致，仍有两集等待");
        reopened.SetFullCompletion(show,false);
        Test(Current().Jobs.Single(j=>j.Id==accepted.Id)==accepted&&Current().Jobs.Count(j=>j.State=="已失效")==2&&
             reopened.CancelBatch(batchId)==0&&!await reopened.ProcessMirror(ct,generation)&&reopened.Intakes().Single()==intake,
             "交接后移除整部保留既有接收及凭据，未交接集不再执行");
        reopened.SetFullCompletion(show,true);
        var remaining=await reopened.PreviewBatch(show,1,[],true,manifest,tail,ct);
        Test(remaining.Lines.Length==2&&remaining.Lines.All(x=>x.Offer.Gap.Episode!=intake.Episode)&&
             !await reopened.ProcessMirror(ct,generation)&&reopened.Submissions().Count==0&&hashes.All(x=>MediaEngine.Hash(x.Key)==x.Value),
             "重新加入只列未接收集，旧任务不复活，零投稿，原有三份样片、片尾及清单均未改变");
        reopened.Stop();
    }
}
