using Xuji.Core;

public static class SubFullTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        using var box=new RouteSandbox(temp,fixture,ffmpeg);
        var db=box.Db;
        const string show="WeekA40",site="FSDM";
        var target=new EpisodeTarget(site,show,1);
        void Test(bool ok,string text)=>check(ok,"分集补全 · "+text);
        static bool Refused(Action act){
            try{act();return false;}catch(InvalidOperationException){return true;}
        }
        void Subscribe(string mode,string expression)=>
            db.ApplySubscription(db.PreviewSubscription(db.ReadSubscription(show,1),mode,expression));
        int[] Open()=>db.DiscoveryQueue(DateTimeOffset.UtcNow).Where(g=>g.Id==show).Select(g=>g.Episode).Order().ToArray();
        DiscoveryRow Catalog()=>db.Discoveries(DateTimeOffset.UtcNow).Single(d=>d.Id==show);
        var now=DateTimeOffset.UtcNow;
        void Scan(int count,int secondsAgo)=>db.RecordScan(new(site,"main",now.AddSeconds(-secondsAgo),[1,2,3,4,5,6,7],[
            new(show,"星港",1,"日本",3,"ok",Enumerable.Range(1,count).ToArray(),[1,5],[],[],[]),
            new("WeekB40","云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[])]),now);

        Scan(5,60);
        Subscribe("只追","2,4,7+");
        box.Start();
        var limited=db.ReadEpisodeWork(target);
        Test(Catalog() is {Eligible:2,Gaps:"2,3,4"}&&Open().SequenceEqual([2,4])&&
            limited.Candidates.SequenceEqual([2,4]),"原始三处缺口均可核对，候选、可收件统计与队列只包含订阅的两集");
        Test(!limited.Full&&Refused(()=>db.PrepareFullIntake(limited.Stamp))&&
            db.PrepareEpisodePick(limited.Stamp,[4]).Episodes.SequenceEqual([4])&&
            Refused(()=>db.PrepareEpisodePick(limited.Stamp,[2,3])),
            "订阅不授予整部补全，普通逐集选择混入未订阅集时整批拒绝");
        db.SetFullCompletion(show,true);
        var work=db.ReadEpisodeWork(target);
        var full=db.PrepareFullIntake(work.Stamp);
        Test(work.FullPlan[1]=="本地复用"&&work.FullPlan[5]=="本地复用"&&work.FullPlan[3]=="未订阅"&&
            full.IsFull&&full.Episodes.SequenceEqual([2,4]),"整部补全保留已有库存标识，单列未订阅，预选只取允许的缺集");
        Test(db.ReadDesk(show,1).Filter("可投递").Select(r=>r.Episode).SequenceEqual([2,4])&&
            db.ReadDesk(show,1).Rows.Single(r=>r.Episode==3) is {Subscribed:false,Route:not null,CanReceive:false},
            "未订阅第三集可见原站路线但不占用工作台投递名额");

        Scan(8,10);
        var expanded=db.ReadEpisodeWork(target);
        Test(Catalog() is {Eligible:4,Tail:"6,7,8"}&&Open().SequenceEqual([2,4,7,8])&&
            expanded.Candidates.SequenceEqual([2,4,7,8])&&expanded.FullPlan[6]=="未订阅",
            "新目录新增三集，开放区间从第七集起生效，不提前纳入第六集");
        Test(Refused(()=>db.PrepareFullIntake(full.Stamp))&&Refused(()=>db.PrepareEpisodePick(work.Stamp,[2]))&&
            db.PrepareFullIntake(expanded.Stamp).Episodes.SequenceEqual([2,4,7,8]),
            "目录扩展后旧普通与补全凭据均失效，重新核对才能预选新增集");
        Test(db.ReadDesk(show,1).Rows.Where(r=>r.Episode>=7).Count(r=>r.Subscribed&&r.Route==null&&!r.CanReceive)==2,
            "新增集虽有独立目录依据但没有映射，不能自动获得多源收件资格");
        db.Stop();
        Subscribe("跳过","2-8");
        box.Start();
        Test(Catalog().Eligible==0&&Open().Length==0&&Refused(()=>db.PrepareFullIntake(db.ReadEpisodeWork(target).Stamp))&&
            db.FullCompletion(show)&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Single().Id=="WeekB40",
            "全部缺集被跳过时保留补全名单、不生成空批次且不影响另一番");
        db.Stop();
        Subscribe("全季","");
        box.Start();
        Test(db.PrepareFullIntake(db.ReadEpisodeWork(target).Stamp).Episodes.SequenceEqual([2,3,4,6,7,8])&&
            db.Inbox().Count==0&&db.Intakes().Count==0&&db.MirrorJobs().Length==0&&db.Submissions().Count==0,
            "恢复全季重现全部六处缺集，不自动登记、接收、镜像或投稿");
    }
}
