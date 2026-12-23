using Microsoft.Data.Sqlite;
using Xuji.Core;

static class BackupCompareTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"compare-"+Guid.NewGuid().ToString("N"))).FullName;
        var input=Path.Combine(home,"business.db");
        void Test(bool condition,string label)=>check(condition,"40-"+label);
        static async Task<bool> Refused(Func<Task> work){
            try{await work();return false;}
            catch(Exception e)when(e is IOException or InvalidDataException or InvalidOperationException or SqliteException or UnauthorizedAccessException){return true;}
        }
        string Backup()=>OfflineBackup.Create(input,Path.Combine(home,"copies")).Directory;
        string Clone(string dir){
            var target=Directory.CreateDirectory(Path.Combine(home,Guid.NewGuid().ToString("N"))).FullName;
            foreach(var path in Directory.GetFiles(dir))File.Copy(path,Path.Combine(target,Path.GetFileName(path)));
            return target;
        }
        void Exec(string sql){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=input,Pooling=false,Mode=SqliteOpenMode.ReadWrite}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        using var live=new Store(input);
        live.StartDrill();live.SeedDrill();live.UpsertLibraryShow("SENSITIVE123","私密站点","私密番名",[],"");
        Exec("""CREATE TABLE "私密表名"(value);INSERT INTO "私密表名" VALUES(42),(NULL),('42'),(x'0042'),('重复'),('重复');CREATE TABLE 空表(id);""");
        var single=Backup();
        var lone=await BackupCompare.Compare(single,Backup());
        Test(lone.Matched&&lone.Pairing.Contains("均仅有主库"),"11 双侧合法单库，不假称平台完整");
        using var platform=new Store(input+".simulated-platform.db");
        platform.CreateFixtureReceipt("私密账号","私密稿件");
        var pair=Backup();
        var gap=await BackupCompare.Compare(single,pair);
        Test(!gap.Matched&&gap.Pairing.Contains("左侧缺少")&&gap.Tables.Any(x=>x is {Database:"模拟平台",Table:"模拟回执",Left:null,Right:1}),"11 区分未备份的平台库");
        var reverse=await BackupCompare.Compare(pair,single);
        Test(!reverse.Matched&&reverse.Pairing.Contains("右侧缺少"),"11 反向配对识别");
        var broken=Clone(pair);var aux=Path.Combine(broken,"offline.db.simulated-platform.db");
        File.Move(aux,aux+".missing");
        var missing=false;
        try{await BackupCompare.Compare(pair,broken);}catch(InvalidDataException e){missing=e.Message.Contains("右侧缺少清单声明的模拟平台库");}
        Test(missing,"11 清单声明但缺失平台库，标明具体侧别");
        var extra=Clone(single);
        File.Copy(aux+".missing",Path.Combine(extra,"offline.db.simulated-platform.db"));
        Test(await Refused(()=>BackupCompare.Compare(extra,pair)),"11 清单外附加平台库不能静默忽略");
        Test(await Refused(()=>BackupCompare.Compare(pair,pair)),"11 同目录自比不当作双快照");
        var partial=Directory.CreateDirectory(Path.Combine(home,"snapshot-bad.partial")).FullName;
        Test(await Refused(()=>BackupCompare.Compare(pair,partial)),"11 未完成副本不可比对");
        var linked=Path.Combine(home,"linked-pair");
        try{Directory.CreateSymbolicLink(linked,pair);}
        catch(UnauthorizedAccessException){ /* Windows may lack the separate symbolic-link privilege. */ }
        if(Directory.Exists(linked))Test(await Refused(()=>BackupCompare.Compare(linked,single)),"11 目录符号链接拒绝");
        var tampered=Clone(pair);File.AppendAllText(Path.Combine(tampered,"offline.db.simulated-platform.db"),"x");
        Test(await Refused(()=>BackupCompare.Compare(tampered,pair)),"11 平台库字节不符拒绝");
        var wal=Clone(pair);var sidecar=Path.Combine(wal,"offline.db-wal");File.WriteAllText(sidecar,"保留");
        Test(await Refused(()=>BackupCompare.Compare(pair,wal))&&File.ReadAllText(sidecar)=="保留","11 活动日志拒绝且不清理");
        var badHeader=Clone(pair);
        using(var f=File.OpenWrite(Path.Combine(badHeader,"offline.db"))){f.Position=18;f.Write([2,2]);}
        Test(await Refused(()=>BackupCompare.Compare(pair,badHeader))&&Directory.GetFiles(badHeader).Length==3,"11 WAL 头在 SQLite 打开前拦截，不生成旁路文件");
        using(var writer=File.Open(Path.Combine(pair,"offline.db"),FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
            Test(await Refused(()=>BackupCompare.Compare(pair,single)),"11 写入占用期间不出结论");
        var brokenMain=Clone(pair);
        File.AppendAllText(Path.Combine(brokenMain,"offline.db"),"x");
        Test(await Refused(()=>BackupCompare.Compare(pair,brokenMain)),"11 主库字节不符拒绝");
        var before=Directory.GetFiles(pair).ToDictionary(x=>x,MediaEngine.Hash);
        var restored=OfflineBackup.Restore(pair,Path.Combine(home,"isolated")).Directory;
        var exercise=await BackupCompare.Compare(pair,restored,true);
        Test(exercise.Matched&&exercise.Tables.Count(x=>x.Change==BackupChange.Expected)==2&&exercise.Control.Contains("递增 1"),"14 还原需停止、递增代次和全部就绪任务改暂停");
        Test(!(await BackupCompare.Compare(pair,restored)).Matched,"14 普通快照核对不忽略控制差异");
        Test(!(await BackupCompare.Compare(pair,Clone(pair),true)).Matched,"14 伪隔离副本仍在运行拒绝");
        Exec("""DELETE FROM "私密表名";INSERT INTO "私密表名" VALUES('重复'),(x'0042'),('重复'),(NULL),('42'),(42);""");
        var shuffled=Backup();
        Test((await BackupCompare.Compare(pair,shuffled)).Matched,"13 重排记录、重复值和混合类型不依赖页序");
        Exec("""UPDATE "私密表名" SET value='42' WHERE typeof(value)='integer';""");
        var typeChanged=await BackupCompare.Compare(pair,Backup());
        Test(!typeChanged.Matched&&typeChanged.Tables.Count(x=>x.Change==BackupChange.Content)==1,"13 同值不同类型和重复次数变化");
        Exec("""UPDATE shows SET local='私密变更';DROP TABLE 空表;CREATE TABLE 另一空表(id);INSERT INTO imports VALUES('保密哈希',1);""");
        var changed=Backup();
        var diff=await BackupCompare.Compare(pair,changed);
        Test(diff.Tables.Any(x=>x is {Left:null,Right:0,Change:BackupChange.Added})&&diff.Tables.Any(x=>x is {Left:0,Right:null,Change:BackupChange.Missing}),"12 增表和删表明确区分零记录");
        Test(diff.Tables.Any(x=>x is {Table:"导入批次",Left:0,Right:1,Change:BackupChange.Count}),"12 非空数量差异");
        Test(diff.Tables.Any(x=>x is {Table:"番剧库",Left:1,Right:1,Change:BackupChange.Content}),"13 同一主键同条数不同业务内容");
        var altered=OfflineBackup.Restore(changed,Path.Combine(home,"isolated")).Directory;
        Test(!(await BackupCompare.Compare(pair,altered,true)).Matched,"14 代次正确不掩盖业务变化");
        Exec("UPDATE control SET intent='stopped',generation=generation+1");
        var unfrozen=await BackupCompare.Compare(changed,Backup(),true);
        Test(!unfrozen.Matched&&unfrozen.Tables.Any(x=>x is {Table:"演练任务",Change:BackupChange.Content}),
            "14 控制字段正确但仍有未暂停任务拒绝");
        Exec("UPDATE control SET intent='simulation',generation=generation-1");
        var text=Path.Combine(home,"核验.txt");
        await BackupCompare.Export(pair,changed,diff,text);
        var report=File.ReadAllText(text);
        Test(report==diff.Report()&&!new[]{"SENSITIVE","私密","保密",home,".db","42","另一空表"}.Any(report.Contains),"15 导出无路径、原值、用户表名或外部编号");
        Test(await Refused(()=>BackupCompare.Export(pair,changed,diff,text))&&File.ReadAllText(text)==report,"15 不覆盖已有报告");
        Test(await Refused(()=>BackupCompare.Export(pair,changed,diff,Path.Combine(pair,"报告.txt"))),"15 快照目录禁止写入");
        var stale=Path.Combine(home,"过期.txt");
        Test(await Refused(()=>BackupCompare.Export(single,changed,diff,stale))&&!File.Exists(stale),"15 来源变化使旧结论失效");
        try{await BackupCompare.Compare(pair,changed,false,new CancellationToken(true));Test(false,"15 取消");}
        catch(OperationCanceledException){Test(true,"15 已取消请求不输出结果");}
        Test(before.All(x=>MediaEngine.Hash(x.Key)==x.Value)&&Directory.GetFiles(pair).Length==3&&live.Control().Intent=="simulation",
            "15 双库及快照原件、主库运行意图不变");
    }
}

