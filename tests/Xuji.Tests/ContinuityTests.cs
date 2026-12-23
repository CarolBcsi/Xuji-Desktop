using Xuji.Core;

public static class ContinuityTests {
    public static void Run(string folder,Action<bool,string> check){
        var file=Path.Combine(folder,"continuity-"+Guid.NewGuid()+".db");
        using var s=new Store(file);
        var now=DateTimeOffset.UtcNow;
        check(!s.SampleContinuity(now,0)&&s.Continuity(now).Count==0,"08-47 stopped never samples");
        s.StartDrill();
        var gen=s.Control().Generation;
        check(s.SampleContinuity(now,gen)&&!s.SampleContinuity(now.AddMilliseconds(44999),gen),"08-47 throttle <45 seconds");
        check(s.SampleContinuity(now.AddSeconds(45),gen)&&s.Continuity(now.AddSeconds(45)).CleanMilliseconds==45000,"08-47 45s exact interval");
        using var other=new Store(file);
        check(!other.SampleContinuity(now.AddSeconds(46),gen),"08-47 persisted throttle");
        check(other.Continuity(now.AddSeconds(196)).CleanMilliseconds==0,"08-47 stale missing sample immediately resets");
        check(s.SampleContinuity(now.AddSeconds(196),gen)&&s.Continuity(now.AddSeconds(196)).CleanMilliseconds==0,"08-47 no stitching once sampling resumes");
        s.Stop();
        check(!s.SampleContinuity(now.AddSeconds(250),gen),"08-47 stale callback after stop");
        s.StartDrill();
        check(!s.SampleContinuity(now.AddSeconds(251),gen)&&s.SampleContinuity(now.AddSeconds(251),s.Control().Generation)
            &&s.Continuity(now.AddSeconds(251)).CleanMilliseconds==0,"08-47 generation resets");
        var first=s.ContinuityHandoff(1);
        check(first.More&&first.Events.Count==1,"08-47 bounded incremental page");
        s.ConfirmContinuityPage(first);
        bool stale=false;
        try{other.ConfirmContinuityPage(first);}catch(InvalidOperationException){stale=true;}
        check(stale&&other.ContinuityHandoff().After==first.Through,"08-47 stale checkpoint cannot overwrite");
        s.UpsertLibraryShow("ct123","离线连续性","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission("ct123",key,true);
        gen=s.Control().Generation;
        var attempt=s.BeginOfflineSubmission("continuity","ct123",1,1,"v1",gen).Attempt;
        s.MarkSubmissionUnknown(attempt);
        s.SampleContinuity(now.AddSeconds(300),gen);
        var fault=s.Continuity(now.AddSeconds(300));
        check(fault.FirstError!=null&&fault.Unresolved.Contains("受理")&&fault.CleanMilliseconds==0,"08-47 first failure and unresolved");
        s.AcceptOfflineReceipt(attempt,98001,"BV0000098001",now);
        s.SampleContinuity(now.AddSeconds(345),gen);
        var recovery=s.Continuity(now.AddSeconds(345));
        check(recovery.Recovered!=null&&recovery.Latest?.Receipts==1&&recovery.CleanMilliseconds==0,"08-47 evidence matched; recovery begins new window");
        var quota=s.BeginOfflineSubmission("continuity","ct123",1,2,"v2",gen).Attempt;
        s.RecordOfflineRefusal(quota,-702);
        s.SampleContinuity(now.AddSeconds(390),gen);
        check(s.Continuity(now.AddSeconds(390)).CleanMilliseconds==45000,"08-47 documented quota hold is not a fault");
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+file)){
            db.Open();using var c=db.CreateCommand();
            c.CommandText="DELETE FROM continuity_sample WHERE id=2";c.ExecuteNonQuery();
        }
        check(s.Continuity(now.AddSeconds(395)).Reset.Contains("改写"),"08-47 historical truncation");
        ContinuitySample Sample(int i)=>new(i+1,i*45000L,1,"worker","A",1,0,"","",0);
        ContinuityReport Scan(params ContinuitySample[] data)=>ContinuityRules.Inspect(data,data.Last().At,true,1,0);
        check(Scan(Sample(0),Sample(1) with{At=150000}).CleanMilliseconds==150000,"08-47 inclusive 150s");
        check(Scan(Sample(0),Sample(1) with{At=150001}).CleanMilliseconds==0,"08-47 over ceiling by 1ms");
        check(Scan(Sample(0),Sample(1) with{Host="other"}).CleanMilliseconds==0,"08-47 host change");
        check(Scan(Sample(0),Sample(1) with{Code="B"},Sample(2)).LastCodeChange==90000&&
              Scan(Sample(0),Sample(1) with{Code="B"},Sample(2)).CleanMilliseconds==0,"08-47 A-B-A code resets twice");
        check(Scan(Sample(0),Sample(2)).CleanMilliseconds==0,"08-47 missing id within time ceiling");
        var day=Enumerable.Range(0,1921).Select(Sample).ToArray();
        var offline=Scan(day);
        check(offline.OfflineDurationReached&&!offline.ProductionAccepted,"08-47 24h virtual fixture never means production accepted");
        day[^1]=day[^1] with{At=86_399_999};
        check(!Scan(day).OfflineDurationReached,"08-47 no rounding");
    }
}
