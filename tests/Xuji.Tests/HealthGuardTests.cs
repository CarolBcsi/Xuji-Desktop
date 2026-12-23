using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class HealthGuardTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        const string show="WeekA40";
        void Test(bool ok,string label)=>check(ok,"日报防护 · "+label);
        static bool Refused(Action action){
            try{action();return false;}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException){return true;}
        }
        var slot=new DateTimeOffset(2026,4,1,19,35,0,TimeSpan.FromHours(8));
        long Arm(WeekSandbox sample){
            var s=sample.Db;
            var hit=s.SourceCandidates(show,1).Single(x=>x.Source=="FSDM"&&x.Bound);
            var detail=sample.FileFor("400001-fsdm-detail.json");
            var digest=Store.PackDigest(s.PreviewPack(hit,detail,"主线",0));
            return s.ArmShelf(hit,detail,"主线",0,0,19,35,s.Control().Generation,digest);
        }
        ShelfRepair Prepare(WeekSandbox sample){
            var s=sample.Db;
            s.ApplyWeek(sample.Preview());
            s.StartDrill();
            Arm(sample);
            var detail=sample.FileFor("400001-fsdm-detail.json");
            File.WriteAllText(detail,"{");
            if(!s.PollShelf(slot,s.Control().Generation))throw new InvalidOperationException("未领取观察");
            s.Stop();
            File.Copy(sample.FileFor("400001-fsdm-update.json"),detail,true);
            return s.PreviewRepair(s.ReadHealth().Rows.Single());
        }

        using var w=new WeekSandbox(temp,fixture);
        var db=w.Db;
        var first=Prepare(w);
        var file=w.FileFor("400001-fsdm-detail.json");
        ShelfHealth Current()=>db.ReadHealth().Rows.Single(x=>x.Id==first.Row.Id);
        bool Held()=>Current() is {State:"待复核",Result:"待复核",Current:"未知"} row&&
            row.Episodes.SequenceEqual([2,3])&&!db.SourceOptions(show,1).Any(x=>x.Source=="FSDM")&&
            db.Events().All(x=>x.Kind!="SHELF_REPAIR");

        Test(first.Added.SequenceEqual([6])&&
            Refused(()=>db.ApplyRepair(first with{Episodes=[2,3,7]}))&&
            Refused(()=>db.ApplyRepair(first with{Added=[]}))&&Held(),
            "篡改预检集号或隐藏新增集都不能交接");
        Test(Refused(()=>db.PreviewRepair(first.Row with{Episodes=[2]}))&&
            Refused(()=>db.ApplyRepair(first with{Row=first.Row with{Line="原声"}}))&&Held(),
            "删减可信基线或调包线路均不接受");
        // Keep the JSON, its parsed mapping, length and timestamp equivalent. Only the bytes differ.
        var original=File.ReadAllBytes(file);
        var changed=original.ToArray();
        var stamp=File.GetLastWriteTimeUtc(file);
        changed[Array.IndexOf(changed,(byte)' ')]=(byte)'\t';
        File.WriteAllBytes(file,changed);
        File.SetLastWriteTimeUtc(file,stamp);
        var other=db.PreviewRepair(first.Row);
        Test(File.GetLastWriteTimeUtc(file)==stamp&&other.Episodes.SequenceEqual(first.Episodes)&&
            other.Stamp!=first.Stamp&&Refused(()=>db.ApplyRepair(first))&&Held(),
            "同长度同时间且集号相同的详情替换仍要求重新预检");

        using(var peer=new Store(w.Database)){
            peer.SetPermission(show,"tracking",false);
            Test(!Current().CanRepair&&Refused(()=>db.ApplyRepair(other))&&Held(),
                "另一窗口关闭追踪后修复失效");
            peer.SetPermission(show,"tracking",true);
            Test(Current().CanRepair&&Refused(()=>db.ApplyRepair(other))&&Held(),
                "重开追踪不恢复撤回前的确认");
            var before=db.PreviewRepair(Current());
            peer.EnableSource("FSDM",false);
            peer.EnableSource("FSDM",true);
            Test(Refused(()=>db.ApplyRepair(before))&&Held(),"停用后重新启用同源仍须重新预检");
            var pinned=db.PreviewRepair(Current());
            peer.PinSource(show,1,"AniCh");
            Test(!Current().CanRepair&&Refused(()=>db.ApplyRepair(pinned))&&Held(),"固定其他来源即撤销修复可用性");
            peer.PinSource(show,1,"");
            Test(Current().CanRepair&&Refused(()=>db.ApplyRepair(pinned))&&Held(),"取消固定不能复用此前的修复确认");
            var old=db.PreviewRepair(Current());
            peer.StartDrill();
            peer.Stop();
            Test(db.Control().Generation!=old.Generation&&Refused(()=>db.ApplyRepair(old))&&
                Refused(()=>db.PreviewRepair(old.Row))&&Held(),"跨代次拒绝旧日报与旧预检");
        }

        var fresh=db.PreviewRepair(Current());
        using(var twin=new WeekSandbox(temp,fixture)){
            var duplicate=Prepare(twin);
            Test(duplicate.Row.Id==fresh.Row.Id&&duplicate.Row.Title==fresh.Row.Title&&
                Refused(()=>db.PreviewRepair(duplicate.Row))&&Refused(()=>db.ApplyRepair(duplicate))&&Held(),
                "同番同季同名同编号的另一隔离库不能代为授权");
            twin.Db.StartDrill();
            long newer=Arm(twin);
            twin.Db.Stop();
            var rows=twin.Db.ReadHealth().Rows;
            var superseded=rows.Single(r=>r.Id==duplicate.Row.Id);
            var expired=rows.Single(r=>r.Id==newer);
            Test(!superseded.CanRepair&&expired is {State:"已失效",CanRepair:false}&&
                Refused(()=>twin.Db.PreviewRepair(superseded))&&Refused(()=>twin.Db.PreviewRepair(expired)),
                "同线路已有新计划，即使新计划已失效也不得复活旧故障");
        }

        var prior=db.Events().ToArray();
        using(var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=w.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString())){
            observer.Open();
            using var cmd=observer.CreateCommand();
            // Abort at the final event, after the mapping, plan and health checkpoint actually changed.
            cmd.CommandText="""
                CREATE TRIGGER health_abort BEFORE INSERT ON events
                WHEN NEW.kind='SHELF_REPAIR'
                AND EXISTS(SELECT 1 FROM source_page WHERE provider='FSDM' AND show='WeekA40' AND revision LIKE 'map:%')
                AND EXISTS(SELECT 1 FROM shelf_schedule s JOIN shelf_health h ON s.id=h.plan
                           WHERE s.state='已修复' AND h.result='已修复')
                BEGIN SELECT RAISE(ABORT,'HEALTH_REPAIR_ABORT'); END
                """;
            cmd.ExecuteNonQuery();
            bool aborted=false;
            try{db.ApplyRepair(fresh);}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19&&ex.Message.Contains("HEALTH_REPAIR_ABORT")){
                aborted=true;
            }finally{
                cmd.CommandText="DROP TRIGGER health_abort";
                cmd.ExecuteNonQuery();
            }
            Test(aborted&&Held()&&prior.SequenceEqual(db.Events())&&db.PreviewRepair(Current()).Stamp==fresh.Stamp,
                "修复末笔事件中断时映射、计划、可信集号和日志全部回滚");
        }
        Test(db.ApplyRepair(fresh)==1&&Current() is {State:"已修复",CanRepair:false,Next:null}&&
            db.SourceOptions(show,1).Where(x=>x.Source=="FSDM").Select(x=>x.Episode).Order().SequenceEqual([2,3,6]),
            "清除故障后仅恢复当前线路映射和正确增量");
        using var reopened=new Store(w.Database);
        Test(Refused(()=>reopened.ApplyRepair(fresh))&&reopened.Events().Count(e=>e.Kind=="SHELF_REPAIR")==1&&
            reopened.Control().Intent=="stopped"&&reopened.Inbox().Count==0&&reopened.RenderJobs().Count==0&&
            reopened.Submissions().Count==0,"重开不重放确认、不运行旧计划、不产生媒体任务");
    }
}
