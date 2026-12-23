using System.Text.Json.Nodes;
using Xuji.Core;

public static class ArchiveReconcileTests {
    public static void Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"archive-"+Guid.NewGuid())).FullName;
        var local=Path.Combine(folder,"pipeline_state.json");
        var file=Path.Combine(folder,"archives.json");
        var at=DateTimeOffset.Parse("2026-12-15T12:00:00+08:00");
        const string fixture="""
        {"items":[
          {"idx":0,"upload":"submitted","siteId":"a1","season":1,"ep":2,"seasonId":55,"aid":100,"bvid":"BV0000000100",
           "submittedAt":"2026-12-14T16:10:00Z","title":"同名","submissionReceipt":{"code":0,"status":"accepted","aid":"100","bvid":"BV0000000100"}},
          {"idx":1,"upload":"pending","seasonId":55,"ep":3}
        ]}
        """;
        File.WriteAllText(local,fixture);
        var ledger=ArchiveReconcile.ReadLegacy(local);
        var row=ledger.Rows.Single();
        check(row.Index==0&&row.ReceiptValid&&row.Day=="2026-12-15"&&row.Problem=="","06-36 submitted only and Shanghai date");
        ArchiveReport Check(Action<JsonNode>? edit=null,ArchiveLedger? input=null){
            var root=JsonNode.Parse(ArchiveReconcile.Example)!;
            edit?.Invoke(root);
            File.WriteAllText(file,root.ToJsonString());
            return ArchiveReconcile.Compare(input??ledger,file,"demo",at);
        }
        var result=Check();
        check(result.Complete&&result.Rows.Single().Status=="清单一致","06-36 exact receipt, scoped IDs and order");
        check(!Check(j=>j["account"]="other").Complete&&!Check(j=>j["archives"]![0]!["account"]="other").Complete,"06-36 account mismatch");
        check(!Check(j=>j["captured"]=at.AddMinutes(-41).ToString("O")).Complete&&!Check(j=>j["captured"]=at.AddSeconds(1).ToString("O")).Complete,"06-36 stale and future evidence");
        check(!Check(j=>j["complete"]=false).Complete&&!Check(j=>j["pages"]=new JsonArray(2)).Complete&&
            !Check(j=>j["archiveCount"]=2).Complete,"06-36 nonexhaustive manifests");
        check(!Check(j=>j["collections"]![0]!["complete"]=false).Complete&&!Check(j=>j["collections"]![0]!["members"]=new JsonArray(99)).Complete,"06-36 missing collection evidence");
        check(!Check(j=>{var a=j["archives"]!.AsArray();a.Add(a[0]!.DeepClone());j["archiveCount"]=2;}).Complete,"06-36 repeated archives");
        check(Check(j=>j["archives"]![0]!["bvid"]="BV0000000101").Rows.Single().Status=="双 ID 冲突","06-36 AID-only match refused");
        check(Check(j=>j["archives"]![0]!["episode"]=3).Rows.Single().Status.Contains("冲突")&&
            Check(j=>j["archives"]![0]!["season"]=2).Rows.Single().Status.Contains("冲突"),"06-36 episode and season identity");
        var sameTitle=Check(j=>{
            var a=j["archives"]![0]!;a["title"]="同名";a["aid"]=200;a["bvid"]="BV0000000200";
            j["collections"]![0]!["members"]=new JsonArray(200);
        });
        check(sameTitle.Rows.Select(x=>x.Status).SequenceEqual(["清单未见原稿","仅清单"]),"06-36 title never identifies receipt");
        var multiple=Check(j=>{
            var a=j["archives"]!.AsArray();var copy=a[0]!.DeepClone();
            copy["aid"]=101;copy["bvid"]="BV0000000101";copy["episode"]=1;
            a.Add(copy);j["archiveCount"]=2;
            var c=j["collections"]![0]!;c["members"]=new JsonArray(100,101);c["memberCount"]=2;
        });
        check(multiple.Rows.First().Order=="位置 1 → 2","06-36 wrong order");
        void EmptyMembers(JsonNode j){var c=j["collections"]![0]!;c["members"]=new JsonArray();c["memberCount"]=0;}
        check(Check(EmptyMembers).Rows.Single().Order=="公开未入集","06-36 public missing member");
        check(!Check(j=>j["archives"]![0]!["synthetic"]="own-receipt").Complete,"06-36 synthetic receipt not public");
        foreach(var (state,label) in new[]{(-30,"在审"),(-60,"转码中"),(-6,"处理中"),(-1,"未知"),(-50,"退回或自见"),(-4,"锁定"),(-999,"未知")})
            check(Check(j=>{EmptyMembers(j);j["archives"]![0]!["state"]=state;}).Rows.Single().Status==label,"06-36 state "+state);
        check(File.ReadAllText(local)==fixture,"06-36 legacy read only");
        File.WriteAllText(local,fixture.Replace("\"season\":1,",""));
        var missing=ArchiveReconcile.ReadLegacy(local);
        check(missing.Rows.Single().Season==null&&Check(input:missing).Rows.Single().Status=="历史身份待核","06-36 collection ID is not a season number");
        File.WriteAllText(local,fixture.Replace("\"code\":0","\"code\":1"));
        check(!ArchiveReconcile.ReadLegacy(local).Rows.Single().ReceiptValid,"06-36 failed code not accepted");
        File.WriteAllText(local,fixture.Replace("\"aid\":\"100\"","\"aid\":\"201\""));
        check(!ArchiveReconcile.ReadLegacy(local).Rows.Single().ReceiptValid,"06-36 conflicting receipt");
        File.WriteAllText(local,"{\"items\":[],\"items\":[]}");
        bool blocked=false;
        try{ArchiveReconcile.ReadLegacy(local);}catch(InvalidDataException){blocked=true;}
        check(blocked,"06-36 duplicate fields rejected");
    }
}
