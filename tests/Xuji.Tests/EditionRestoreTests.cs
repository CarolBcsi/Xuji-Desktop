using Xuji.Core;

public static class EditionRestoreTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        const string table="edition_rule";
        using var box=new EditionSandbox(root,examples,ffmpeg);
        var dir=Directory.CreateDirectory(Path.Combine(root,"er-"+Path.GetRandomFileName())).FullName;
        var snapshots=Path.Combine(dir,"snap");
        var db=box.Db;
        void Test(bool ok,string name)=>check(ok,"版本恢复 · "+name);
        EditionReview Read(Store store)=>store.ReadEdition(box.Show,box.Season);
        SourceRoute Choice(Store store)=>store.SourceRoutes(box.Show,box.Season).Single(x=>x.Episode==box.Episode);
        static bool Refused(Action act){
            try{act();return false;}catch(InvalidOperationException){return true;}
        }
        static bool Idle(Store store)=>store.Control().Intent=="stopped"&&!store.Inbox().Any()&&
            !store.Intakes().Any()&&!store.MirrorJobs().Any()&&!store.RenderJobs().Any()&&
            !store.Submissions().Any()&&!store.Jobs().Any()&&!store.ShelfSchedules().Any();
        // Never open a frozen SQLite file as a Store. Use a fresh working copy of
        // the verified restore, including when checking pre-policy behavior.
        string Fork(BackupResult snapshot,string name){
            var isolated=OfflineBackup.Restore(snapshot.Directory,Path.Combine(dir,"restore"));
            var file=OfflineBackup.Verify(isolated.Directory).Files.Single();
            var path=Path.Combine(dir,name+".db");
            File.Copy(Path.Combine(isolated.Directory,file.Name),path,false);
            if(MediaEngine.Hash(path)!=file.Sha256)throw new InvalidDataException("版本测试分支复制校验失败。");
            return path;
        }
        var baseline=Choice(db);
        var legacy=OfflineBackup.Create(box.Database,snapshots);
        box.SetLine(box.First,"简中 PV2");
        db.SaveEdition(db.PreviewEdition(Read(db),"仅简中",true));
        var prior=Read(db);
        var chosen=Choice(db);
        var draft=db.PreviewEdition(prior,"不限",false);
        var strict=OfflineBackup.Create(box.Database,snapshots);
        var saved=OfflineBackup.Verify(strict.Directory).Files.Single();
        Test(!legacy.Files.Single().Tables.ContainsKey(table)&&saved.Tables[table]==1&&saved.Intent=="stopped"&&
            saved.Generation==prior.Generation&&baseline.Source==box.First&&chosen.Source==box.Second,
            "旧快照无规则表，后续快照保留本季严格规则且不含尚未确认的恢复默认草稿");

        db.SaveEdition(draft);
        box.SetLine(box.First,"简繁");
        var live=Read(db);
        Test(live is {Mode:"不限",Exclude:false}&&Choice(db).Line=="简繁"&&
            OfflineBackup.Inspect(box.Database).Tables[table]==0&&Refused(()=>db.SaveEdition(draft)),
            "源库恢复默认并更换线路后，旧确认无法再次执行");

        var branchPath=Fork(strict,"strict");
        using(var branch=new Store(branchPath)){
            var restored=Read(branch);
            Test(Idle(branch)&&restored.Generation==prior.Generation+1&&restored is {Mode:"仅简中",Exclude:true}&&
                restored.Rows.SequenceEqual(prior.Rows)&&Choice(branch)==chosen,
                "隔离还原停机升代，逐集资格、版本修订与实际选源仍对应封存时刻");
            Test(restored.Rows.Any(r=>r.Episode==box.Episode&&r.Source==box.First&&r.Extra&&!r.Eligible&&!r.Winner)&&
                !branch.SourceRoutes(box.Show,box.Season).Any(r=>r.Episode==1)&&
                branch.ReadEdition("WeekB40",box.Season) is {Mode:"不限",Exclude:false}&&
                branch.ReadEdition(box.Show,box.Season+1) is {Mode:"不限",Exclude:false},
                "简中预告依然排除，独有预告的集不作正片，其他番季未继承严格规则");
            Test(Refused(()=>branch.SaveEdition(draft))&&Refused(()=>branch.PreviewEdition(prior,"不限",false))&&
                Read(branch).Stamp==restored.Stamp&&Idle(branch),
                "快照前的确认和摘要不能跨代次带进还原分支");
            branch.SaveEdition(branch.PreviewEdition(restored,"简中优先",false));
        }
        using(var reopened=new Store(branchPath)){
            var updated=Choice(reopened);
            Test(Idle(reopened)&&Read(reopened) is {Mode:"简中优先",Exclude:false}&&updated.Source==box.First&&
                updated.Line=="简中 PV2"&&updated.Edition is {} newer&&chosen.Edition is {} older&&
                newer.Revision>older.Revision&&
                reopened.Events().Count(e=>e.Kind=="EDITION_RULE")==2,
                "分支重新确认允许预告后恢复其原排序，重开仅保留一次分支修订");
        }
        var rollbackPath=Fork(legacy,"legacy");
        using(var previous=new Store(rollbackPath)){
            Test(Idle(previous)&&Read(previous) is {Mode:"不限",Exclude:false}&&Choice(previous)==baseline&&
                baseline.Line=="繁中"&&baseline.Edition==null&&!OfflineBackup.Inspect(rollbackPath).Tables.ContainsKey(table),
                "回退只打开无表旧副本，按原序选择繁中，读取不建表或改写历史凭据");
            Test(Refused(()=>previous.SaveEdition(draft))&&!previous.Events().Any(e=>e.Kind=="EDITION_RULE")&&
                !OfflineBackup.Inspect(rollbackPath).Tables.ContainsKey(table),
                "旧副本拒绝来自新库的确认，不新增规则表或设置事件");
        }
        Test(Idle(db)&&Read(db).Stamp==live.Stamp&&Choice(db).Line=="简繁"&&
            OfflineBackup.Verify(legacy.Directory).Files.Single().Sha256==legacy.Files.Single().Sha256&&
            OfflineBackup.Verify(strict.Directory).Files.Single().Sha256==saved.Sha256,
            "隔离修改和回退未触碰源库设置、两份封存摘要或启动任何业务");
    }
}
