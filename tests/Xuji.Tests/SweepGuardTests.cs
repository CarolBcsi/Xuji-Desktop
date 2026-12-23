using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SweepGuardTests {
    public static Task Run(string temp,string fixture,Action<bool,string> check){
        const string show="Sweep38";
        var root=Directory.CreateDirectory(Path.Combine(temp,"sweep-guard-"+Guid.NewGuid().ToString("N"))).FullName;
        string Input(string name)=>Path.Combine(root,name);
        foreach(var file in Directory.GetFiles(fixture,"*.json"))File.Copy(file,Input(Path.GetFileName(file)));
        var path=Input("test.db");
        void Test(bool ok,string message)=>check(ok,"联搜防护 · "+message);
        static bool Denied(Action action){
            try{action();return false;}
            catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){return true;}
        }
        // Install each sentinel only on this private synthetic DB. Requiring the
        // first row to exist ensures the failure is mid-transaction, not preflight.
        bool Aborted(string sql,Action action){
            using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false
            }.ToString());
            conn.Open();
            using var cmd=conn.CreateCommand();
            cmd.CommandText=sql;cmd.ExecuteNonQuery();
            try{action();return false;}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19&&ex.Message.Contains("SWEEP_SECOND_ROW")){return true;}
            finally{cmd.CommandText="DROP TRIGGER sweep_guard";cmd.ExecuteNonQuery();}
        }
        SweepRecord[] history;
        using(var db=new Store(path)){
            if(Store.InstalledVersion is {} installed)db.ActivateRelease(installed);
            RouteSandbox.PreferRice(db);
            db.UpsertLibraryShow(show,"星港","星港",[],"");
            db.SetPermission(show,"tracking",true);
            db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Input("calendar.json"))));
            db.BindBangumi(show,380001);
            SweepPreview Preview(string name="sweep.json")=>db.PreviewSweep(show,1,Input(name));
            bool Empty()=>db.SourceCandidates(show,1).Length==0&&db.SweepHistory(show,1).Length==0;
            var old=Preview();
            db.UnbindBangumi(show);db.BindBangumi(show,380001);
            Test(Denied(()=>db.ApplySweep(old))&&Empty(),"解除并重新关联同一条目也须再次预检");
            var pristine=Preview();
            var search=Input("fsdm-search.json");
            var bytes=File.ReadAllBytes(search);
            File.AppendAllText(search," ");
            Test(Denied(()=>db.ApplySweep(pristine))&&Empty(),"搜索页只变空白也须重新核对");
            File.WriteAllBytes(search,bytes);
            var forged=Preview();
            forged.Rows[0].Episodes[0]=8888;
            Test(Denied(()=>db.ApplySweep(forged))&&Empty(),"调用方篡改嵌套集号不能沿用旧摘要");
            db.MoveSource("FSDM",-1);
            Test(Denied(()=>db.ApplySweep(pristine))&&Empty(),"跨窗口调整优先顺序后拒绝旧预检");
            db.MoveSource("FSDM",1);
            db.StartDrill();db.Stop();
            Test(Denied(()=>db.ApplySweep(pristine))&&Empty(),"同为停机但已换代，不接收上代预检");
            var fresh=Preview();
            var before=db.Events().ToArray();
            Test(Aborted("""
                CREATE TRIGGER sweep_guard BEFORE INSERT ON source_page
                WHEN NEW.provider='FSDM' AND EXISTS(
                    SELECT 1 FROM source_page WHERE show=NEW.show AND provider LIKE 'AF%' AND chosen<>'' AND revision LIKE 'map:%')
                BEGIN SELECT RAISE(ABORT,'SWEEP_SECOND_ROW'); END
                """,()=>db.ApplySweep(fresh))&&Empty()&&db.Events().SequenceEqual(before),
                "主源映射后原站插入中断，整批候选、选择、事件与历史均回滚");
            Test(db.ApplySweep(Preview())==3&&db.SweepHistory(show,1).Single() is
                {Action:"写入联搜",Sources:3,Mapped:3,Episodes:5,Subject:380001} first&&first.Stamp==fresh.Stamp,
                "移除故障后只写一份三源历史，跨源同集去重");
            var routes=db.SourceRoutes(show,1);
            var next=Input("fsdm-update.json");
            var nextBytes=File.ReadAllBytes(next);
            // Search and detail agree with one another but point to a different work.
            File.WriteAllText(search,File.ReadAllText(search).Replace("Sweep38.html","Other38.html"));
            File.WriteAllText(next,File.ReadAllText(next).Replace("Sweep38.html","Other38.html"));
            var conflict=Preview("sweep-update.json");
            Test(!conflict.CanApply&&conflict.Rows.Any(r=>r.Source=="FSDM"&&r.Status=="绑定待核")&&
                conflict.Rows.Any(r=>r.Added>0)&&Denied(()=>db.ApplySweep(conflict with{CanApply=true}))&&
                db.SourceRoutes(show,1).SequenceEqual(routes)&&db.SweepHistory(show,1).Length==1,
                "同名换作品时即使另一源可追加也不得覆盖原绑定或写入半批");
            File.WriteAllBytes(next,nextBytes);File.WriteAllBytes(search,bytes);
            db.StartDrill();
            var plan=Preview();
            db.SetPermission(show,"tracking",false);
            Test(plan.CanArm&&Denied(()=>db.ArmSweep(plan,3,14,20))&&db.ShelfSchedules().Length==0,
                "撤销追踪后不接受旧观察许可");
            db.SetPermission(show,"tracking",true);
            Test(Denied(()=>db.ArmSweep(plan,3,14,20))&&db.ShelfSchedules().Length==0,"恢复追踪不能复用撤权前的同意");
            var active=Preview();
            var other=Directory.CreateDirectory(Input("另一目录")).FullName;
            foreach(var f in Directory.GetFiles(root,"*.json"))File.Copy(f,Path.Combine(other,Path.GetFileName(f)));
            Test(Denied(()=>db.ArmSweep(active with{File=Path.Combine(other,"sweep.json")},3,14,20))&&db.ShelfSchedules().Length==0,
                "同字节清单与响应不能偷换授权观察目录");
            Test(Denied(()=>db.ArmSweep(active,1,14,20))&&db.ShelfSchedules().Length==0,
                "与关联更新日不符时不得登记");
            var events=db.Events().ToArray();
            Test(Aborted("""
                CREATE TRIGGER sweep_guard BEFORE INSERT ON shelf_schedule
                WHEN NEW.provider='FSDM' AND EXISTS(
                    SELECT 1 FROM shelf_schedule WHERE show=NEW.show AND provider LIKE 'AF%' AND state='等待')
                BEGIN SELECT RAISE(ABORT,'SWEEP_SECOND_ROW'); END
                """,()=>db.ArmSweep(active,3,14,20))&&db.ShelfSchedules().Length==0&&
                db.SweepHistory(show,1).Length==1&&db.Events().SequenceEqual(events),
                "第二个观察计划故障，首个计划和事件回滚，保留原写入历史");
            var ids=db.ArmSweep(Preview(),3,14,20);
            history=db.SweepHistory(show,1);
            Test(ids.Length==3&&history.Length==2&&history[0] is {Action:"登记观察",Sources:3,Mapped:3,Episodes:5} &&
                history[0].Generation==active.Generation&&history[0].Stamp==active.Stamp&&
                Denied(()=>db.ArmSweep(active,3,14,20))&&db.SweepHistory(show,1).SequenceEqual(history),
                "登记历史与实际代次及摘要相符，重复回调不追加历史");
            db.Stop();
        }
        using var reopened=new Store(path);
        Test(reopened.SweepHistory(show,1).SequenceEqual(history)&&reopened.SweepHistory(show,2).Length==0&&
            reopened.ShelfSchedules().Length==3&&reopened.ShelfSchedules().All(p=>p.State=="已失效")&&
            reopened.Control().Intent=="stopped","重开后按季隔离历史，旧计划均失效且不重新授权");
        return Task.CompletedTask;
    }
}
