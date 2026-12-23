using System.Text.Json;
using Xuji.Core;

public static class DrillExportTests {
    public static async Task Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"隔离演练汇总 · "+label);
        const string hidden="PRIVATE_DRILL_EXPORT";
        var root=Directory.CreateDirectory(Path.Combine(temp,hidden+Guid.NewGuid().ToString("N"))).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,"reports")).FullName;
        var db=Path.Combine(root,"sample.db");
        var copies=Path.Combine(root,"snapshots");
        BackupResult first,second;
        using(var store=new Store(db)){
            first=OfflineBackup.Create(db,copies);
            store.StartDrill();store.SeedDrill();
            store.TryAcquireLease(hidden,hidden,DateTimeOffset.UtcNow,TimeSpan.FromMinutes(10));
            second=OfflineBackup.Create(db,copies);
        }
        var preview=RestoreDrill.Inspect(second.Directory);
        var before=Path.Combine(folder,"预检.JSON");
        DrillExport.SaveNew(before,preview);
        var previewBytes=File.ReadAllBytes(before);
        using(var json=JsonDocument.Parse(previewBytes)){
            var report=json.RootElement;
            Test(report.GetProperty("result").ValueKind==JsonValueKind.Null&&report.GetProperty("needsReview").GetBoolean()&&
                 report.GetProperty("inventory").EnumerateArray().Any(x=>x.GetProperty("kind").GetString()=="演练任务"&&
                     x.GetProperty("count").GetInt64()==3&&x.GetProperty("review").GetBoolean()),
                 "运行中快照保留待核，预检不冒充已还原");
        }
        var trial=await RestoreDrill.Run(preview,Directory.CreateDirectory(Path.Combine(root,"runs")).FullName);
        var after=Path.Combine(folder,"试开.json");
        DrillExport.SaveNew(after,preview,trial);
        using(var json=JsonDocument.Parse(File.ReadAllBytes(after))){
            var report=json.RootElement;
            var result=report.GetProperty("result");
            Test(report.GetProperty("revision").GetString()==preview.Revision&&
                 report.GetProperty("needsReview").GetBoolean()&&result.GetProperty("stopped").GetBoolean()&&
                 result.GetProperty("restoredGeneration").GetInt64()==trial.RestoredGeneration&&
                 result.GetProperty("trialGeneration").GetInt64()==trial.TrialGeneration,
                 "绑定已核验演练的两次代次，保留源待核标记");
            var text=report.GetRawText();
            Test(!text.Contains(hidden)&&!text.Contains("模拟番")&&!text.Contains("advice")&&!text.Contains("directory")&&
                 !text.Contains("baseline")&&!text.Contains("offline.db")&&!text.Contains(":\\"),
                 "不写本机路径、任务名、租约身份和自由文本");
        }
        bool blocked=false;
        try{DrillExport.SaveNew(before,preview,trial);}catch(IOException){blocked=true;}
        Test(blocked&&File.ReadAllBytes(before).SequenceEqual(previewBytes)&&Directory.GetFiles(folder).Length==2,
             "已有预检不可被结果覆盖，失败无临时文件");
        void Deny(DrillPreview p,string label,DrillResult? r=null,string? path=null){
            bool rejected=false;
            try{DrillExport.SaveNew(path??Path.Combine(folder,"拒绝.json"),p,r);}
            catch(Exception e)when(e is InvalidDataException or IOException){rejected=true;}
            Test(rejected&&Directory.GetFiles(folder).Length==2,label);
        }
        Deny(preview with{Target=hidden},"拒绝伪造目标版本");
        Deny(preview with{Inventory=[preview.Inventory[0] with{State=hidden}]},"拒绝伪造状态和缺项");
        Deny(preview with{Receipts=[preview.Receipts[0] with{Code=hidden}]},"拒绝伪造回执分类");
        Deny(RestoreDrill.Inspect(first.Directory),"拒绝串用另一份快照的结果",trial);
        Deny(preview,"重验结果，拒绝篡改试开代次",trial with{TrialGeneration=trial.TrialGeneration+1});
        Deny(preview,"拒绝在源快照内写报告",path:Path.Combine(second.Directory,"report.json"));
        Deny(preview,"拒绝在试开副本内写报告",trial,Path.Combine(trial.Trial,"report.json"));
        foreach(var invalid in new[]{"A~1.json","NUL.json","a:stream.json","../report.json","report.txt"})
            Deny(preview,"拒绝非普通本机目标 "+invalid,path:Path.Combine(folder,invalid));
        File.AppendAllText(Path.Combine(second.Directory,"snapshot.json")," ");
        Deny(preview,"即使库内容不变，清单已更换时也须重新预检");
    }
}
