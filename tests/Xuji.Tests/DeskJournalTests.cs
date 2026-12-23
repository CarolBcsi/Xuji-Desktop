using Xuji.Core;

public static class DeskJournalTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"分集履历 · "+label);
        var folder=Directory.CreateDirectory(Path.Combine(temp,"journal-"+Guid.NewGuid().ToString("N"))).FullName;
        string file=Path.Combine(folder,"desk.db");
        const string show="Journal39",privateText="do-not-display39";
        using var db=new Store(file);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        var initial=db.Events();
        Test(db.DeskJournal(show,1,3).Length==0&&db.Events().SequenceEqual(initial),"空库不填造记录");
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"履历测试",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission(show,flag,true);
        Test(db.DeskJournal(show,1,3).Any(x=>x.Stage=="缺集记录"&&x.State=="缺口")&&
            db.DeskJournal(show,1,5).Any(x=>x.Stage=="缺集记录"&&x.State=="新增"),"缺口和新增按首次目录记录区分");
        db.StartOffline(null,false);
        long generation=db.Control().Generation;
        var attempt=db.BeginOfflineSubmission(privateText,show,1,3,Path.Combine(folder,privateText),generation).Attempt;
        db.MarkSubmissionUnknown(attempt);
        var pending=db.PendingReceipts();
        var events=db.Events();
        var snapshot=db.DeskJournal(show,1,3);
        Test(snapshot.Any(x=>x.Stage=="模拟回执"&&x.State=="结果未知")&&snapshot.Any(x=>x.Stage=="模拟回查"&&x.State.Contains("待回账")),
            "未知尝试保留原回查，不当成受理");
        Test(!snapshot.Any(x=>x.ToString().Contains(privateText)||x.ToString().Contains(folder)||x.ToString().Contains(attempt)),
            "隐藏账号、版本路径与尝试令牌");
        Test(db.PendingReceipts().SequenceEqual(pending)&&db.Events().SequenceEqual(events)&&db.Control()==("simulation",generation),
            "查看不改变回查安排、事件或运行代次");
        Test(new[]{db.DeskJournal(show,1,5),db.DeskJournal(show,2,3),db.DeskJournal("other",1,3)}
            .All(rows=>rows.All(x=>!x.Stage.StartsWith("模拟"))),"不串番、不串季、不串集");
        db.AcceptOfflineReceipt(attempt,39001,"BV1TestAB123",DateTimeOffset.UtcNow);
        const string sample="xuji-offline-media";
        var second=db.BeginOfflineSubmission(sample,show,1,3,"revision-B",generation).Attempt;
        db.AcceptOfflineReceipt(second,39002,"BV1TestAB124",DateTimeOffset.UtcNow);
        var receipt=db.Submissions().Single(x=>x.Attempt==second);
        db.RecordReview(new(receipt,null,privateText,privateText));
        db.RecordReview(new(receipt,0,"",privateText));
        db.Stop();
        using var reopened=new Store(file);
        var history=reopened.DeskJournal(show,1,3);
        Test(history.Count(x=>x.Stage=="模拟回执"&&x.State=="已受理")==2&&
            !history.Any(x=>x.Stage is "模拟回查" or "模拟投递"),"不同版本均留存；无成片绑定不伪造投递或回读");
        Test(history.Where(x=>x.Stage=="模拟审核").Select(x=>x.State).SequenceEqual(["在审或未知","公开记录"])&&
            history.All(x=>!x.ToString().Contains(privateText)),"重开保留审核先后，隐藏原始审核理由与配方");
        Test(reopened.DeskJournal(show,1,3).SequenceEqual(history)&&reopened.Control().Intent=="stopped","停机可重复只读查看");
    }
}
