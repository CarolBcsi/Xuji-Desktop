using Xuji.Core;

public static class CaptureDeskTests {
    public static void Run(string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,Guid.NewGuid().ToString("N"))).FullName;
        string Local(string name)=>Path.Combine(dir,name);
        var path=Local("desk.db");
        const string uid="789";
        static bool Blocked(Action act){
            try{act();return false;}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or IOException){return true;}
        }
        string ts=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
        var first=Local("p1.csv");var second=Local("p2.csv");var members=Local("m.csv");
        var row1=CaptureImport.PageHeader+$"\n789,{ts},1,2,4,101,BV0000000101,a1,1,1,55,0";
        File.WriteAllText(first,row1);
        File.WriteAllText(second,CaptureImport.PageHeader+$"\n789,{ts},2,2,4,102,BV0000000102,a1,1,2,55,-30\n789,{ts},2,2,4,107,BV0000000107,a1,1,7,55,0\n789,{ts},2,2,4,109,BV0000000109,a1,1,9,55,0");
        File.WriteAllText(members,CaptureImport.CollectionHeader+$"\n789,{ts},55,a1,1,2,1,107\n789,{ts},55,a1,1,2,2,101");
        using(var a=new Store(path)){
            var session=a.BeginCapture(uid,1);
            var read=a.ImportCaptureFiles(session,[second],false,false);
            check(read.Passed==1&&read.View.Assessment.MissingPages.SequenceEqual([1]),"capture desk receives last page first");
            check(Blocked(()=>a.CheckCapturedDraft(uid,"a1","55",1,1)),"capture desk prevents partial lookups");
        }
        using var db=new Store(path);
        var initial=db.CaptureOverview(uid);
        check(initial.Session.Pages.Single().Page==2&&!initial.Assessment.Complete,"capture desk resumes after reopen");
        var both=db.ImportCaptureFiles(initial.Session,[first],false,false);
        check(both.Passed==1&&!both.View.Assessment.Complete&&both.View.Rows.Length==0,"capture desk requires membership after last page");
        var final=db.ImportCaptureFiles(both.View.Session,[members],true,false);
        var view=final.View;
        check(view.Assessment.Complete&&view.Rows.Length==4,"capture desk builds full offline list");
        check(view.Rows.Count(x=>x.Action=="位置不符")==2&&view.Rows.Last() is {Action:"公开未入集",Proposed:3,Episode:9},"capture desk sorts without inventing missing episodes");
        check(view.Rows[1] is {Proposed:null,State:"在审"},"capture desk pending not sorted");
        check(db.CheckCapturedDraft(uid,"a1","55",1,1).Verdict=="已有公开稿"&&db.CheckCapturedDraft(uid,"a1","55",1,2).Verdict=="已有处理中稿件","capture desk distinguishes duplicate and in-review");
        check(Blocked(()=>db.CheckCapturedDraft("999","a1","55",1,1)),"capture desk account cannot cross-read");
        var ledger=new ArchiveLedger([new ArchiveLegacy(1,"a1",1,"55",1,101,"BV0000000101",DateTimeOffset.UtcNow.AddDays(-1),true,"")],"");
        check(db.CompareCaptured(ledger,uid).Rows.Any(x=>x.Index==1&&x.Status=="合集待核"),"capture desk reconciles receipt and flags wrong order");
        string json=Local("offline.json");
        db.ExportCapture(view.Session,json);
        check(ArchiveGate.Check(json,uid,"a1","55",1,1,DateTimeOffset.UtcNow).Verdict=="已有公开稿","capture desk exported manifest roundtrip");
        check(ArchiveGate.Check(json,uid,"a1","55",1,1,DateTimeOffset.UtcNow.AddHours(1)).Verdict=="证据不足","capture desk export expires");
        check(Blocked(()=>db.ExportCapture(view.Session,json))&&!Directory.EnumerateFiles(dir,"*.partial").Any(),"capture desk never overwrites export");
        File.WriteAllText(first,"invalid");
        var bad=db.ImportCaptureFiles(view.Session,[first],false,true);
        check(bad.Passed==0&&bad.View.Blocked==1&&!bad.View.Assessment.Complete,"capture desk bad replacement invalidates good revision");
        using(var again=new Store(path)){
            check(Blocked(()=>again.CompareCaptured(ledger,uid))&&Blocked(()=>again.ExportCapture(view.Session,Local("blocked.json"))),"capture desk unresolved replacement survives restart");
        }
        File.WriteAllText(first,row1);
        var fixedView=db.ImportCaptureFiles(bad.View.Session,[first],false,true).View;
        check(fixedView.Blocked==0&&fixedView.Assessment.Complete,"capture desk corrected file clears fault");
        db.BeginCapture(uid,1);
        check(Blocked(()=>db.ExportCapture(fixedView.Session,Local("stale.json")))&&Blocked(()=>db.CheckCapturedDraft(uid,"a1","55",1,1)),"capture desk no fallback after new round");
        check(db.Control().Intent=="stopped"&&!db.Submissions().Any(),"capture desk no business side effects");
    }
}