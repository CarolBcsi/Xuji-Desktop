using Xuji.Core;

public static class ReceiptSummaryTests {
    public static void Run(string temp,Action<bool,string> check){
        var now=DateTimeOffset.Parse("2026-12-15T00:40:00+08:00");
        var start=now.AddMinutes(-40);
        var item=new SubmissionRow("first","alias","show",1,1,"one","accepted",100,"BV0000000100","2026-12-15");
        var second=item with{Attempt="second",Episode=2,Aid=101,Bvid="BV0000000101",AcceptedDay="2026-12-14"};
        var third=item with{Attempt="third",Episode=3,Aid=102,Bvid="BV0000000102"};
        var audit=new SeasonAudit(1,"show",1,0,now,start,1,2,2,"全序一致",0);
        var snap=new CollectionSnapshot("alias","show",1,"42",start,1,[1],3,true,2,[
            new ArchiveItem(item.Aid,item.Bvid,1,"public"),new ArchiveItem(second.Aid,second.Bvid,2,"public"),
            new ArchiveItem(third.Aid,third.Bvid,3,"review")],[100,101]);
        (SubmissionRow Row,DateTimeOffset? At)[] entries=[(item,start),(second,start.AddMilliseconds(-1)),(third,start),(item,start)];
        ReceiptOverview Report(SeasonAudit? a=null,CollectionSnapshot? s=null)=>ReceiptSummary.FromJournal(entries,[a??audit],[s??snap],now);
        var daily=Report();
        check(daily.Days.Length==2&&daily.Days[0].Day=="2026-12-15"&&daily.Days[0].Accepted==2&&daily.Days[1].Accepted==1,"06-36 Shanghai midnight splits on completion");
        check(daily.Duplicates==1&&daily.Total is {Accepted:3,Published:2,Joined:2,Sorted:2,Reviewing:1,Issues:0},"06-36 exact age threshold and deduplicated stages");
        check(Report(audit with{Checked=start.AddMilliseconds(-1)}).Total is {Accepted:3,Published:0,Issues:3},"06-36 stale season suppresses derived state only");
        check(Report(s:snap with{Captured=start.AddMilliseconds(-1)}).Total.Issues==3,"06-36 stale snapshot blocked");
        check(Report(s:snap with{Members=[101,100]}).Total is {Published:2,Joined:2,Sorted:0,Issues:2},"06-36 joined not necessarily sorted");
        check(Report(audit with{Members=1},snap with{Members=[100],MemberCount=1}).Total is {Published:2,Joined:1,Sorted:1,Issues:1},"06-36 public without insertion");
        check(Report(audit with{Members=1}).Total is {Published:0,Issues:3},"06-36 audit mismatch");
        check(Report(s:snap with{Account="other"}).Total is {Published:0,Issues:3},"06-36 wrong account snapshot");
        check(ReceiptSummary.FromJournal([(item,start),(item with{Bvid="BV0000000211"},start)],[audit],[snap],now).Total is {Accepted:0,Issues:1},"06-36 conflicting same aid");
        check(ReceiptSummary.FromJournal([(item,start),(second with{Bvid=item.Bvid},start.AddMilliseconds(-1))],[audit],[snap],now).Total.Accepted==0,"06-36 conflicting same bvid");
        check(ReceiptSummary.FromJournal([(item,start.AddMilliseconds(-1)),(third with{State="unknown"},null)],[],[],now).Days.Single() is {Day:"待核日",Accepted:0,Issues:2},"06-36 unconfirmed dates never assigned to today");
        var old=new ArchiveLegacy(0,"a1",1,"55",2,item.Aid,item.Bvid,start,true,"");
        var ledger=new ArchiveLedger([old,old],"fixture");
        var history=ReceiptSummary.FromHistory(ledger);
        check(history.Source=="历史副本"&&history.Total is {Accepted:1,Issues:1,Published:0}&&history.Duplicates==1,"06-36 history isolated from simulated receipts");
        var path=Path.Combine(temp,"daily-"+Guid.NewGuid()+".json");
        File.WriteAllText(path,ArchiveReconcile.Example);
        var single=new ArchiveLedger([old],"fixture");
        var report=ArchiveReconcile.Compare(single,path,"demo",now.AddHours(12));
        check(ReceiptSummary.FromHistory(single,report).Total is {Accepted:1,Published:1,Sorted:1},"06-36 history manifest stages");
        check(ReceiptSummary.FromHistory(single,ArchiveReconcile.Compare(single,path,"demo",now.AddHours(13))).Rows.Single().State=="待刷新","06-36 outdated manifest");
        var database=Path.Combine(temp,"daybook-"+Guid.NewGuid()+".db");
        using var db=new Store(database);
        db.UpsertLibraryShow("summary1","测试番","",[],"");
        foreach(var p in new[]{"tracking","download","upload"})db.SetPermission("summary1",p,true);
        db.StartDrill();
        var attempt=db.BeginOfflineSubmission("summary","summary1",1,1,"version",db.Control().Generation).Attempt;
        db.AcceptOfflineReceipt(attempt,500,"BV0000000500",DateTimeOffset.UtcNow.AddDays(-1));
        db.Stop();
        var control=db.Control();
        var events=db.Events().Count;
        var read=db.SummarizeReceipts(DateTimeOffset.UtcNow);
        check(read.Total is {Accepted:1,Issues:1,Published:0}&&read.Source=="本机模拟","06-36 persisted journal without audit");
        check(!File.Exists(database+".simulated-platform.db")&&db.Control()==control&&db.Events().Count==events,"06-36 statistics neither creates sidecar nor activates queue");
        db.StartDrill();
        const string sample="xuji-offline-media";
        var key=db.BeginOfflineSubmission(sample,"summary1",1,2,"sample-version",db.Control().Generation).Attempt;
        using(var platform=new Store(database+".simulated-platform.db")){
            var receipt=platform.CreateFixtureReceipt(sample,key);
            db.AcceptOfflineReceipt(key,receipt.Aid,receipt.Bvid,receipt.Completed);
        }
        db.Deliveries();
        // Only seed the local fixture's media binding. Use regular sample and
        // season-audit transitions to exercise the independent sidecar read.
        using(var seed=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+database)){
            seed.Open();using var cmd=seed.CreateCommand();
            cmd.CommandText="INSERT INTO sample_delivery VALUES(17,'summary1',1,2,'sample-version','回读一致')";
            cmd.ExecuteNonQuery();
        }
        db.RequestSeasonAudit(17);
        db.AuditNextSeason(DateTimeOffset.UtcNow);
        check(db.SummarizeReceipts(DateTimeOffset.UtcNow).Total is {Accepted:2,Reviewing:1,Published:0},"06-36 persisted review status from matched fixture");
        db.PublishSample(17);
        db.ApplySampleOrder(17,db.SampleSnapshot(17));
        db.RequestSeasonAudit(17);
        db.AuditNextSeason(DateTimeOffset.UtcNow);
        db.Stop();
        check(db.SummarizeReceipts(DateTimeOffset.UtcNow).Total is {Accepted:2,Reviewing:0,Published:1,Joined:1,Sorted:1,Issues:1},"06-36 independently reread ordered fixture while stopped");
    }
}
