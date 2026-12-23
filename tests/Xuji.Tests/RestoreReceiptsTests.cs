using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RestoreReceiptsTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"receipt37-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(home,"business.db");
        var aux=file+".simulated-platform.db";
        void Test(bool condition,string message)=>check(condition,"37 回执核对 "+message);
        string Snapshot()=>OfflineBackup.Create(file,Path.Combine(home,"copies")).Directory;
        static long Count(RestoreReceiptRow[] rows,string code)=>rows.SingleOrDefault(x=>x.Code==code)?.Count??0;
        static string[] Hashes(string path)=>Directory.GetFiles(path).Order(StringComparer.Ordinal)
            .Select(x=>Path.GetFileName(x)+":"+MediaEngine.Hash(x)).ToArray();
        static void Change(string path,string sql){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            db.Open();using var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        const string account="private-account",show="PrivateShow37",version="private-version";
        using var db=new Store(file);
        var empty=RestoreReceipts.Read(Snapshot());
        Test(empty is [{Code:"无记录",Count:0}]&&!File.Exists(aux),"空主库不初始化模拟库");
        db.UpsertLibraryShow(show,"本地测试","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.StartDrill();
        var generation=db.Control().Generation;
        var attempt=db.BeginOfflineSubmission(account,show,1,1,version,generation).Attempt;
        Test(Count(RestoreReceipts.Read(Snapshot()),"未提交待核")==1,"仅有意图不视为已发送");
        var platform=new DurableOfflinePlatform(aux);
        var flow=new SubmissionCoordinator(db,platform);
        Task<SubmissionRow> Submit(int ep)=>flow.Execute(account,show,1,ep,version,generation);
        var ok=await Submit(2);
        platform.LoseNextResponse=true;
        var lost=await Submit(3);
        Test(ok.State=="accepted"&&lost.State=="unknown","独立模拟库真实落账后丢失响应");
        var pair=Snapshot();
        var restored=OfflineBackup.Restore(pair,Path.Combine(home,"restored")).Directory;
        var before=Hashes(restored);
        var rows=RestoreReceipts.Read(restored);
        Test(Count(rows,"双库一致")==1&&Count(rows,"未决有回执")==1&&Count(rows,"未提交待核")==1&&
            rows.Length==3&&rows.All(x=>x.Review==(x.Code!="双库一致")),"隔离恢复区分受理、丢响应与未发送");
        Test(rows.SequenceEqual(RestoreReceipts.Read(pair))&&Hashes(restored).SequenceEqual(before)&&platform.SubmitCalls==2,
            "核查不补发、不改清单和库、不产生旁路日志");
        Test(rows.All(x=>!x.ToString().Contains("private-")&&!x.ToString().Contains(show)&&!x.ToString().Contains(ok.Bvid)&&
            !x.ToString().Contains(attempt)&&!x.ToString().Contains(lost.Attempt)),"输出不带账号、季集、版本或标识");
        var cancelled=false;
        try{RestoreReceipts.Read(restored,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
        Test(cancelled,"响应取消");
        File.AppendAllText(Path.Combine(restored,"offline.db"),"changed");
        var stopped=false;
        try{RestoreReceipts.Read(restored);}catch(InvalidDataException){stopped=true;}
        Test(stopped,"快照摘要不符时拒绝核对");

        var earlier=Snapshot();
        var manifest=Path.Combine(earlier,"snapshot.json");
        File.WriteAllText(manifest,System.Text.Json.JsonSerializer.Serialize(
            OfflineBackup.Verify(earlier) with{Created=DateTimeOffset.UnixEpoch}));
        Test(Count(RestoreReceipts.Read(earlier),"证据矛盾")==3,"以快照创建时刻为界，不因核查时钟推进接纳未来事件");
        Change(aux,"DELETE FROM fixture_receipts");
        rows=RestoreReceipts.Read(Snapshot());
        Test(Count(rows,"已受理缺回执")==1&&Count(rows,"已发送待核")==1&&Count(rows,"未提交待核")==1,"平台缺失按原状态和发送边界分流");
        using(var remote=new Store(aux)){
            remote.CreateFixtureReceipt("other-account",attempt);
            remote.CreateFixtureReceipt(account,"orphan-attempt");
            remote.CreateFixtureReceipt(account,lost.Attempt);
            remote.CreateFixtureReceipt("other-account",lost.Attempt);
        }
        rows=RestoreReceipts.Read(Snapshot());
        Test(Count(rows,"证据矛盾")==2&&Count(rows,"孤立回执")==1&&Count(rows,"未决有回执")==0,
            "错账号、同尝试多回执和平台孤立记录分离");
        var media=await flow.Execute("xuji-offline-media",show,1,4,new string('A',64),generation);
        Test(media.State=="accepted","模拟媒体账号落账");
        db.Deliveries();
        Change(file,"INSERT INTO sample_delivery(render_id,show_id,season,episode,digest) SELECT 1,show_id,season,episode,version FROM offline_submissions WHERE episode=4");
        Test(Count(RestoreReceipts.Read(Snapshot()),"双库一致")==1,"成片精确季集版本关联");
        Change(file,"UPDATE sample_delivery SET digest=lower(digest)");
        rows=RestoreReceipts.Read(Snapshot());
        Test(Count(rows,"双库一致")==0&&Count(rows,"成片未提交")==1&&Count(rows,"证据矛盾")==3,
            "版本变化不挪用原回执");
        Change(file,"UPDATE sample_delivery SET digest=upper(digest);UPDATE offline_submissions SET bvid='BV9999999999' WHERE episode=4");
        Test(Count(RestoreReceipts.Read(Snapshot()),"双库一致")==0,"相同尝试但双标识不符");
        Change(file,"UPDATE offline_submissions SET bvid=printf('BV%010d',aid),accepted_day='2001-01-01' WHERE episode=4");
        Test(Count(RestoreReceipts.Read(Snapshot()),"双库一致")==0,"受理业务日必须一致");

        var denied=db.BeginOfflineSubmission(account,show,1,5,version,generation).Attempt;
        db.RecordOfflineRefusal(denied,-400,generation);
        var quota=db.BeginOfflineSubmission(account,show,1,6,version,generation).Attempt;
        db.RecordOfflineRefusal(quota,-702,generation);
        rows=RestoreReceipts.Read(Snapshot());
        Test(Count(rows,"已拒绝")==1&&Count(rows,"限额暂缓")==1&&rows.Single(r=>r.Code=="限额暂缓").Review,
            "普通拒绝凭事件，限额另验账号暂缓与拒绝凭证");
        Test(db.CheckQuota(account,db.QuotaFor(account)!.Due.AddSeconds(1),()=>0,generation)&&
            Count(RestoreReceipts.Read(Snapshot()),"已解除限额待核")==1,"实际模拟解除暂缓后仍需核实，不能归入已拒绝");
        var baseline=Count(rows,"证据矛盾");
        Change(file,"UPDATE refusal_history SET version='wrong' WHERE episode=6");
        Test(Count(RestoreReceipts.Read(Snapshot()),"证据矛盾")==baseline+1,"限额拒绝凭证不可串用其他版本");
        Change(file,"DELETE FROM refusal_history; DELETE FROM events WHERE kind='OFFLINE_SUBMISSION_REFUSED' AND detail LIKE '% code=-400'");
        rows=RestoreReceipts.Read(Snapshot());
        Test(Count(rows,"证据矛盾")==baseline+2&&Count(rows,"已拒绝")==0&&Count(rows,"已解除限额待核")==0,
            "拒绝事件或限额凭证缺失不得仅信状态");
        Change(aux,"CREATE TABLE IF NOT EXISTS fixture_revisions(attempt TEXT PRIMARY KEY,payload TEXT NOT NULL); INSERT INTO fixture_revisions VALUES('orphan-revision','{}')");
        Test(Count(RestoreReceipts.Read(Snapshot()),"孤立修订")==1,"无本地尝试、平台回执及拒绝历史的修订载荷必须提示核实");
    }
}

