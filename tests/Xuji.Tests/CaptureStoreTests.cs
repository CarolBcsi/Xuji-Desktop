using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class CaptureStoreTests {
    public static void Run(string temp,Action<bool,string> check){
        var path=Path.Combine(temp,"capture-"+Guid.NewGuid().ToString("N")+".db");
        const string account="1001",other="1002";
        var stamp=DateTimeOffset.UtcNow.AddSeconds(-30);
        var one=new CaptureVideo(1,"BV0000000001","site1",1,1,"71","public");
        var two=new CaptureVideo(2,"BV0000000002","site1",1,2,"71","0");
        var first=new CapturePage(account,stamp,1,2,2,[one]);
        var second=new CapturePage(account,stamp,2,2,2,[two]);
        var collection=new CaptureCollection(account,stamp,"71","site1",1,2,[1,2]);
        static bool Refused(Action action){
            try{action();return false;}
            catch(InvalidOperationException){return true;}
        }
        CaptureSession started,saved;
        using(var store=new Store(path)){
            check(store.CurrentCapture(account)==null&&Refused(()=>store.BeginCapture("Cookie: fixture",1))&&
                Refused(()=>store.BeginCapture(account,0)),"05-27 capture needs a valid public UID and collection count");
            started=store.BeginCapture(account,1);
            check(started.Revision==0&&started.Pages.Length==0&&started.MissingPages.SequenceEqual([1])&&
                started.MissingCollectionCount==1,"05-27 empty capture never appears complete");
            check(Refused(()=>store.SaveCapturePage(started,first with{Account=other}))&&
                Refused(()=>store.SaveCapturePage(started,first with{Videos=[]}))&&
                Refused(()=>store.SaveCapturePage(started,first with{Videos=[one with{State="token=fixture"}]}))&&
                Refused(()=>store.SaveCapturePage(started,first with{Videos=[one with{SiteId="not a site!"}]}))&&
                Refused(()=>store.SaveCapturePage(started,first with{Captured=stamp.AddHours(-1)}))&&
                Refused(()=>store.SaveCapturePage(started,first with{Captured=stamp.AddHours(1)}))&&
                store.CurrentCapture(account)!.Revision==0,"05-27 invalid pages leave no payload or revision");
            saved=store.SaveCapturePage(started,second);
            check(saved.Started>stamp&&saved.Pages.Single().Captured==stamp&&saved.MissingPages.SequenceEqual([1]),
                "05-27 fresh pre-session evidence and out-of-order arrival retain true time and missing page");
        }
        using var next=new Store(path);
        using var anotherWindow=new Store(path);
        var reopened=next.CurrentCapture(account)!;
        check(reopened.Id==saved.Id&&reopened.Revision==saved.Revision&&reopened.Started==started.Started&&
            reopened.Pages.Single().Videos.Single()==two,"05-27 capture resumes persisted page after reopen");
        var isolated=next.BeginCapture(other,1);
        check(next.CurrentCapture(other)!.Pages.Length==0&&Refused(()=>next.SaveCaptureCollection(isolated,collection))&&
            next.CurrentCapture(account)!.Id==saved.Id,"05-27 account captures isolated across current heads");
        var same=next.SaveCapturePage(reopened,second with{Videos=[two]});
        check(same.Revision==reopened.Revision&&Refused(()=>next.SaveCapturePage(started,second,true)),
            "05-27 identical page idempotent but stale revision rejected");
        var changed=second with{Videos=[two with{State="review"}]};
        check(Refused(()=>next.SaveCapturePage(same,changed))&&
            Refused(()=>next.SaveCapturePage(same,changed with{Captured=stamp.AddSeconds(-1)},true))&&
            next.CurrentCapture(account)!.Pages.Single().Videos.Single()==two,
            "05-27 conflict and older replacement cannot overwrite a page");
        var edited=anotherWindow.SaveCapturePage(same,changed,true);
        check(edited.Revision==same.Revision+1&&edited.Pages.Single().Videos.Single().State=="review"&&
            Refused(()=>next.SaveCapturePage(same,first))&&Refused(()=>next.SaveCaptureCollection(same,collection)),
            "05-27 explicit replacement fences stale independent connections");
        var reset=next.SaveCapturePage(edited,second,true);
        check(Refused(()=>next.SaveCapturePage(reset,first with{Videos=[two]}))&&
            Refused(()=>next.SaveCapturePage(reset,first with{Total=3}))&&
            Refused(()=>next.SaveCapturePage(reset,first with{Captured=stamp.AddMinutes(-21)}))&&
            next.CurrentCapture(account)!.MissingPages.SequenceEqual([1]),
            "05-27 failed duplicate identity, total and time-window conflicts remain missing");
        reset.Pages[0]=first;
        var completePages=next.SaveCapturePage(reset,first);
        check(completePages.Pages.Select(x=>x.Page).SequenceEqual([1,2])&&completePages.MissingPages.Length==0&&
            completePages.MissingCollectionCount==1,"05-27 writes use persisted snapshot rather than caller arrays");
        check(Refused(()=>next.SaveCaptureCollection(completePages,collection with{Count=50}))&&
            Refused(()=>next.SaveCaptureCollection(completePages,collection with{Members=[1,1]}))&&
            next.CurrentCapture(account)!.Collections.Length==0,"05-27 truncated or repeated member rows cannot become evidence");
        var withMembers=next.SaveCaptureCollection(completePages,collection with{Members=[2,1]});
        check(Refused(()=>next.SaveCaptureCollection(withMembers,collection))&&
            Refused(()=>next.SaveCaptureCollection(withMembers,collection with{Collection="72"}))&&
            next.CurrentCapture(account)!.Collections.Single().Members.SequenceEqual([2L,1L]),
            "05-27 collection conflict cannot silently reorder or exceed declared count");
        var finished=next.SaveCaptureCollection(withMembers,collection,true);
        var checkedRound=anotherWindow.CurrentCapture(account)!;
        check(next.SaveCaptureCollection(finished,collection).Revision==finished.Revision&&
            ArchiveCapture.Evaluate(account,1,checkedRound.Pages,checkedRound.Collections,DateTimeOffset.UtcNow).Complete,
            "05-27 explicitly corrected collection survives reopen for independent assessment");
        var fresh=next.BeginCapture(account,1);
        check(fresh.Id!=finished.Id&&fresh.Revision==0&&fresh.Pages.Length==0&&
            Refused(()=>anotherWindow.SaveCapturePage(finished,first,true))&&
            Refused(()=>anotherWindow.SaveCaptureCollection(finished,collection,true))&&
            next.CurrentCapture(other)!.Id==isolated.Id,"05-27 a new round fences prior round without disturbing other account");
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT count(*) FROM capture_parts WHERE round_id=$id";
        cmd.Parameters.AddWithValue("$id",finished.Id);
        check(Convert.ToInt64(cmd.ExecuteScalar())==3&&next.Control().Intent=="stopped",
            "05-27 previous round retained without queue activation");
    }
}
