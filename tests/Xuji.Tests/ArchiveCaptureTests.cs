using System.Text.Json;
using Xuji.Core;

public static class ArchiveCaptureTests {
    public static void Run(string temp,Action<bool,string> check){
        const string uid="301";
        var now=DateTimeOffset.Parse("2026-12-15T12:40:00+08:00");
        var old=now.AddMinutes(-40);
        var latest=now.AddMinutes(-20);
        var one=new CaptureVideo(101,"BV0000000101","a1",1,1,"55","0");
        var two=new CaptureVideo(102,"BV0000000102","a1",1,2,"55","public");
        var three=new CaptureVideo(103,"BV0000000103","b2",2,1,"99","-30");
        var p1=new CapturePage(uid,old,1,2,3,[one,two]);
        var p2=new CapturePage(uid,latest,2,2,3,[three]);
        var a=new CaptureCollection(uid,latest,"55","a1",1,2,[101,102]);
        var b=new CaptureCollection(uid,latest,"99","b2",2,0,[]);
        CaptureAssessment Evaluate(CapturePage[]? pages=null,CaptureCollection[]? collections=null,string account=uid,int count=2)=>
            ArchiveCapture.Evaluate(account,count,pages??[p2,p1],collections??[b,a],now);
        void Denied(CaptureAssessment result,string label)=>check(!result.Complete&&result.Manifest==null&&result.Message!="","05-27 "+label);
        var result=Evaluate();
        check(result.Complete&&result.MissingCollections.Length==0&&result.MissingPages.Length==0&&result.Manifest!=null,"05-27 all pages, groups and inclusive 20/40 minute thresholds");
        using(var doc=JsonDocument.Parse(result.Manifest!)){
            var root=doc.RootElement;
            check(root.GetProperty("origin").GetString()=="offline-pages"&&!root.GetProperty("platformVerified").GetBoolean()&&
                root.GetProperty("captured").GetDateTimeOffset()==old,"05-27 origin is offline, expiry uses earliest evidence");
            check(root.GetProperty("pages").EnumerateArray().Select(x=>x.GetInt32()).SequenceEqual([1,2])&&
                root.GetProperty("archives")[0].GetProperty("aid").GetInt64()==101&&
                root.GetProperty("pageEvidence")[1].GetProperty("captured").GetDateTimeOffset()==latest,"05-27 pages exported in numerical order with individual capture times");
        }
        var file=Path.Combine(temp,"capture-"+Guid.NewGuid()+".json");
        File.WriteAllText(file,result.Manifest!);
        check(ArchiveGate.Check(file,uid,"a1","55",1,2,now).Verdict=="已有公开稿"&&
            ArchiveGate.Check(file,uid,"b2","99",2,1,now).Verdict=="已有处理中稿件","05-27 offline gate resolves exact IDs and states");
        check(ArchiveGate.Check(file,uid,"a1","55",1,2,now.AddTicks(1)).Verdict=="证据不足","05-27 export cannot refresh stale evidence");
        var ledger=new ArchiveLedger([new(1,"a1",1,"55",1,101,one.Bvid,old.AddMinutes(-1),true,"")],"synthetic");
        var report=ArchiveReconcile.Compare(ledger,file,uid,now);
        check(report.Complete&&report.Rows.First().Status=="清单一致","05-27 reconciler consumes generated JSON");

        foreach(var account in new[]{"0","0301","demo","３","9007199254740992",""})Denied(Evaluate(account:account),"bad UID: "+account);
        Denied(Evaluate([p1,p2 with{Account="302"}]),"account mismatch page");
        Denied(Evaluate(collections:[a,b with{Account="302"}]),"account mismatch collection");
        Denied(Evaluate([p1 with{Captured=old.AddTicks(-1)},p2]),"expired page");
        Denied(Evaluate(collections:[a,b with{Captured=now.AddTicks(1)}]),"future collection");
        Denied(Evaluate(collections:[a,b with{Captured=latest.AddTicks(1)}]),"spanning incompatible windows");
        Denied(Evaluate([]),"empty pages");
        Denied(Evaluate([p1 with{PageCount=1,Total=0,Videos=[]}]),"empty archive cannot prove absence");
        Denied(Evaluate([p1,p2 with{Page=1}]),"repeated page");
        Denied(Evaluate([p1,p2 with{Page=3}]),"page out of bounds");
        Denied(Evaluate([p1,p2 with{Total=5}]),"declared archive count changed");
        Denied(Evaluate([p1,p2 with{PageCount=3}]),"declared page count changed");
        Denied(Evaluate([p1 with{PageCount=1,Total=3}]),"truncated card list");
        var partial=Evaluate([p2],[a]);
        check(!partial.Complete&&partial.MissingPages.SequenceEqual([1])&&partial.MissingCollections.SequenceEqual(["99"]),"05-27 missing page and known missing collection identified together");
        Denied(Evaluate(count:3),"unknown missing collection not invented");
        Denied(Evaluate(collections:[a,a]),"duplicate collection");
        Denied(Evaluate(collections:[a with{SiteId="another"},b]),"wrong site");
        Denied(Evaluate(collections:[a with{Season=2},b]),"wrong season");
        Denied(Evaluate(collections:[a with{Collection="0"},b]),"invalid collection");
        foreach(var bad in new[]{
            three with{Aid=one.Aid},three with{Bvid=one.Bvid},three with{Aid=0},three with{Bvid="BV?"},
            three with{Season=0},three with{Episode=0},three with{SiteId=""},three with{Collection="55"},
            three with{State="unknown"},three with{SiteId="a1",Season=1}
        })Denied(Evaluate([p1,p2 with{Videos=[bad]}]),"video identity or binding mismatch");
        Denied(Evaluate([p1 with{Videos=[one,two with{Episode=1}]},p2]),"multiple versions of one episode");
        var truncated=Evaluate(collections:[a with{Members=[101]},b]);
        check(!truncated.Complete&&truncated.MissingCollections.SequenceEqual(["55"])&&truncated.Manifest==null,"05-27 count verified per collection");
        Denied(Evaluate(collections:[a with{Members=[101,101]},b]),"duplicate members");
        Denied(Evaluate(collections:[a with{Members=[101,200]},b]),"foreign member");
        Denied(Evaluate(collections:[a,b with{Members=[103],Count=1}]),"review is not public");
        var reversed=Evaluate(collections:[a with{Members=[102,101]},b]);
        File.WriteAllText(file,reversed.Manifest!);
        check(reversed.Complete&&reversed.Message.Contains("顺序异常 1")&&
            ArchiveReconcile.Compare(ledger,file,uid,now).Rows.First().Order=="位置 2 → 1","05-27 preserve observed order, never silently fix");
        var missing=Evaluate(collections:[a with{Count=1,Members=[102]},b]);
        File.WriteAllText(file,missing.Manifest!);
        check(missing.Complete&&missing.Message.Contains("公开未入集 1")&&
            ArchiveGate.Check(file,uid,"a1","55",1,1,now).Reason.Contains("未入集"),"05-27 distinguish full list with unjoined work from truncated evidence");
    }
}
