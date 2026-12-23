using Xuji.Core;

public static class SubFlowTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>check(ok,"分集收件 · "+label);
        static bool Refused(Action attempt,string reason=""){
            try{attempt();return false;}
            catch(InvalidOperationException e){return e.Message.Contains(reason,StringComparison.Ordinal);}
        }
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        var root=Directory.CreateDirectory(Path.Combine(temp,"sub-flow-"+Guid.NewGuid().ToString("N"))).FullName;
        WeekLabAssets.Prepare(root,DateTimeOffset.UtcNow,default);
        var clip=Path.Combine(root,"input",a+".mp4");
        File.Copy(Path.Combine(root,"tail","tail.mp4"),s.Tail,true);
        var fingerprint=MediaEngine.Hash(clip);
        // Keep a second gap in the same season. A season-wide Eligible>0 check
        // alone must not let the excluded episode through.
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[
            new(a,"星港",1,"日本",3,"ok",[1,2,3,4,5],[1,4,5],[],[],[]),
            new(b,"云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[])]),now);
        WeekReceiving Week(){
            var week=db.ReadWeek(1);
            return db.ReadWeekReceiving(week,week.Rows);
        }
        void Change(string mode,string expression){
            db.Stop();
            db.ApplySubscription(db.PreviewSubscription(db.ReadSubscription(a,1),mode,expression));
            s.Start();
        }
        s.Start();
        var original=db.DiscoveryQueue(DateTimeOffset.UtcNow);
        var second=original.Single(x=>x.Id==a&&x.Episode==2);
        var third=original.Single(x=>x.Id==a&&x.Episode==3);
        var other=original.Single(x=>x.Id==b&&x.Episode==3);
        var ticket=db.CheckArrival(third);
        var target=new EpisodeTarget("FSDM",a,1);
        var oldWork=db.ReadEpisodeWork(target);
        var oldDesk=db.ReadDesk(a,1);
        var oldBoard=Week();
        var oldPlan=db.PreviewWeekEnrollment(oldBoard,oldBoard.Filter("可投递",""),s.Folder,s.Tail);
        Test(oldWork.Candidates.SequenceEqual([2,3])&&oldDesk.Filter("可投递").Length==2&&
            oldBoard.Filter("可投递","").Length==3,"同季两个缺口与另一番同号缺集均可预检，未登记");
        Change("跳过","3");
        long generation=db.Control().Generation;
        var status=db.Discoveries(DateTimeOffset.UtcNow).Single(x=>x.Id==a);
        var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow);
        Test(status is {Status:"可信",Gaps:"2,3",Eligible:1}&&gaps.Count==2&&gaps.Contains(second)&&gaps.Contains(other),
            "跳过第三集保留缺集事实，只减少本季一个接收名额，另一番第三集可用");
        Test(Refused(()=>db.CheckArrival(third),"订阅")&&db.CheckArrival(other).Gap==other&&db.CheckArrival(second).Gap==second,
            "到件核验逐集拒绝范围外目标，不阻断同季第二集及另一番同号集");
        var work=db.ReadEpisodeWork(target);
        Test(work.Candidates.SequenceEqual([2])&&Refused(()=>db.PrepareEpisodePick(work.Stamp,[2,3]))&&
            db.PrepareEpisodePick(work.Stamp,[2]).Episodes.SequenceEqual([2]),"逐集进度不能混选未订阅集，范围内仍可准备");
        var waits=db.DownloadWaitStatus(DateTimeOffset.UtcNow);
        Test(waits.Excluded.GetValueOrDefault("未订阅")==1&&waits.Rows.Length==2&&
            waits.Rows.Any(r=>r.Show==a&&r.Episode==2)&&waits.Rows.Any(r=>r.Show==b&&r.Episode==3),
            "等待统计单列未订阅，不冒充待接收、退避或审核剔除");
        var desk=db.ReadDesk(a,1);
        var excluded=desk.Filter("未订阅").Single();
        Test(excluded is {Episode:3,Subscribed:false,CanReceive:false,CanMirror:false,Route.Source:"FSDM"}&&
            excluded.Next.Contains("未订阅")&&desk.Filter("订阅范围").Length==4&&desk.Filter("可投递").Single().Episode==2&&
            Refused(()=>db.DeskSelection(desk,[3],false))&&Refused(()=>db.DeskSelection(oldDesk,[3],false)),
            "工作台保留原站观察和原因，新旧清单均不能投递第三集");
        var board=Week();
        var denied=board.Rows.Single(x=>x.Show==a&&x.Episode==3);
        var eligible=board.Filter("可投递","");
        Test(!denied.Eligible&&!denied.CanBind&&denied.Reason.Contains("未订阅")&&eligible.Length==2&&
            eligible.Single(x=>x.Show==a).Episode==2&&eligible.Single(x=>x.Show==b) is {Episode:3,CanBind:false},
            "整周收件保留跳过原因，未订阅集不开放模拟绑定");
        Test(Refused(()=>db.EnrollWeek(oldPlan,[]))&&
            Refused(()=>db.PreviewWeekEnrollment(board,[denied with{Eligible=true}],s.Folder,s.Tail)),
            "旧周批次与伪造可投递标记均不能越过分集范围");
        var route=db.SourceRoutes(a,1).Single(x=>x.Episode==3);
        Test(Refused(()=>db.WatchSourceInbox([route],s.Folder,s.Tail,false,generation))&&
            Refused(()=>db.QueueSourceSample(route,clip,s.Tail)),"来源仍可观察，但单集等待和手选样片入口均不可收件");
        Test(Refused(()=>db.WatchInbox([second,third],s.Folder,s.Tail,false,generation),"订阅")&&db.Inbox().Count==0,
            "直接收件混入跳过集，先写入的允许集一并回滚");
        Test(Refused(()=>db.AddIntake(third,clip,s.Tail,false,generation,ticket with{Generation=generation}),"订阅")&&
            db.Intakes().Count==0&&db.WeekIntakeHistory().Length==0&&db.RenderJobs().Count==0&&
            db.Submissions().Count==0&&MediaEngine.Hash(clip)==fingerprint,
            "伪造当前代次到件凭据仍须在写入事务内复核，未创建任务或改动合成片");
        Change("全季","");
        var restored=Week();
        Test(db.DiscoveryQueue(DateTimeOffset.UtcNow).Contains(third)&&db.ReadEpisodeWork(target).Candidates.SequenceEqual([2,3])&&
            db.DownloadWaitStatus(DateTimeOffset.UtcNow).Rows.Length==3&&restored.Filter("可投递","").Length==3&&
            Refused(()=>db.PrepareEpisodePick(oldWork.Stamp,[3]))&&db.Inbox().Count==0,
            "恢复全季沿用首次发现时间，重新开放三集但不自动登记或复用旧选择");
        var id=db.WatchSourceInbox([route],s.Folder,s.Tail,false,db.Control().Generation).Single();
        Test(db.Inbox().Single().Gap==third&&db.CancelInbox(id)&&db.Intakes().Count==0,
            "恢复后重新核对才可登记第三集，撤销不生成接收任务");
        db.Stop();
    }
}
