using Xuji.Core;

public static class DeskWaitTests {
    public static void Run(string temp,Action<bool,string> check){
        const string show="DeskWait39";
        void Test(bool ok,string label)=>check(ok,"按季等待 · "+label);
        var root=Directory.CreateDirectory(Path.Combine(temp,"desk-wait-"+Guid.NewGuid().ToString("N"))).FullName;
        string Fixture(string name){
            string f=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"fixtures")).FullName,name);
            File.WriteAllText(f,"isolated fixture: "+name);
            return f;
        }
        var file=Path.Combine(root,"offline.db");
        var drop=Directory.CreateDirectory(Path.Combine(root,"inbox")).FullName;
        var tail=Fixture("end.mp4");
        var source=Fixture("input.mp4");
        var start=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddMinutes(-8).ToUnixTimeMilliseconds());
        using var db=new Store(file);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        // Passive path validation only. Both failure branches precede any media process.
        Fixture("ffprobe.exe");db.ConfigureEncoder(Fixture("ffmpeg.exe"));
        var detail=new SiteDetail(show,"等待测试",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new("FSDM","main",start,[1,2,3,4,5,6,7],[detail]),start);
        db.ConfirmDiscovery("FSDM",show,1,start);
        foreach(var flag in new[]{"tracking","download"})db.SetPermission(show,flag,true);
        db.StartOffline(null,false);
        var gen=db.Control().Generation;
        var gaps=db.DiscoveryQueue(DateTimeOffset.UtcNow).ToDictionary(g=>g.Episode);
        DeskRow Row(int n)=>db.ReadDesk(show,1).Rows.Single(r=>r.Episode==n);
        DeskJournalRow[] History(int n)=>db.DeskJournal(show,1,n);
        Test(Row(3) is {Wait:"待接收",Gap:"缺口",Active:false}&&Row(5) is {Wait:"待接收",Gap:"新增"}&&
            History(3).Single(x=>x.Stage=="缺集记录").Detail.Contains(start.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
            "缺口与新增独立等待，保留首次发现时间");
        var armed=db.WatchInbox([gaps[3],gaps[5]],drop,tail,false,gen);
        var current=db.ReadDesk(show,1);
        Test(current.Filter("处理中").Select(r=>r.Episode).SequenceEqual([3,5])&&
            current.Rows.Count(x=>x.Wait=="收件等待"&&!x.CanReceive&&x.IntakeId==0)==2,
            "整批等待不冒充接收，不重复占位");
        Test(db.PollInbox(default,gen).GetAwaiter().GetResult()&&
            Row(3).RetryAt?.ToUnixTimeMilliseconds()==db.Inbox().Single(x=>x.Id==armed[0]).Due&&
            History(3).Any(x=>x.Stage=="收件"&&x.State=="等待"&&x.Detail.Contains("下次检查")),
            "缺文件后展示原任务的下次检查，不凭空计接收失败");
        bool denied=false;
        try{db.AddIntake(gaps[3],source,tail,false,gen);}catch(InvalidOperationException){denied=true;}
        Test(denied&&db.Intakes().Count==0&&db.CancelInbox(armed[0])&&!db.CancelInbox(armed[0])&&
            Row(3) is {Wait:"待接收",RetryAt:null,Active:false}&&Row(5).Active&&
            History(3).Any(x=>x.Stage=="收件"&&x.State=="已取消"),
            "单集撤销才释放占用，不影响同批另一集");
        var id=db.AddIntake(gaps[3],source,tail,false,gen);
        Test(Row(3) is {Wait:"已排队",Active:true,Failures:0} r&&r.IntakeId==id&&!r.Received,
            "解除占用后原缺口仅生成一项接收任务");
        using(var locked=File.Open(tail,FileMode.Open,FileAccess.Read,FileShare.None)){
            if(!db.ProcessIntake(default,gen).GetAwaiter().GetResult())throw new InvalidOperationException("未领取合成接收任务");
        }
        var failed=db.Intakes().Single();
        Test(failed.State=="retry"&&failed.FirstSeen==start&&Row(3) is {Wait:"退避等待",Failures:1} blocked&&
            blocked.RetryAt==failed.Due&&History(3).Single(x=>x.Stage=="接收").State=="等待重试",
            "实际文件占用触发退避，履历、截止与失败数一致");
        db.Stop();
        using(var reopened=new Store(file)){
            var stopped=reopened.ReadDesk(show,1);
            Test(stopped.Intent=="stopped"&&stopped.Rows.All(r=>!r.CanReceive&&!r.CanMirror)&&
                stopped.Rows.Single(r=>r.Episode==3).RetryAt==failed.Due&&
                reopened.DeskJournal(show,1,5).Single(x=>x.Stage=="收件").State=="已失效"&&
                !reopened.PollInbox(default,gen).GetAwaiter().GetResult()&&
                !reopened.ProcessIntake(default,gen).GetAwaiter().GetResult()&&reopened.Intakes().Single()==failed,
                "重开停机库保留断点期限，原收件及过时代次均不能运行");
        }
        db.StartOffline(null,false);
        db.RetryIntake(id);
        Test(Row(3) is {Failures:1,Wait:"已排队",RetryAt:null}&&Row(5) is {Wait:"待接收",Active:false}&&
            db.Intakes().Single().Id==id&&db.DownloadWaitStatus(DateTimeOffset.UtcNow).Rows.All(x=>x.FirstSeen==start),
            "人工重试复用原任务，首次等待不重置，旧收件不自行恢复");
        File.AppendAllText(tail,"changed");
        Test(db.ProcessIntake(default,db.Control().Generation).GetAwaiter().GetResult()&&
            Row(3) is {Wait:"待人工核对",Review:true,Failures:2,RetryAt:null,Active:false}&&
            db.ReadDesk(show,1).Filter("待核对").Any(r=>r.Episode==3)&&
            db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "重试时尾段变更转人工核对，不继续自动重试、渲染或提交");
        db.Stop();
    }
}
