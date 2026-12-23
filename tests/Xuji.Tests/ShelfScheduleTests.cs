using System.Text.Json;
using Xuji.Core;

public static class ShelfScheduleTests {
    public static Task Run(string temp,Action<bool,string> check){
        const string show="Star41",title="星港",source="FSDM",work="https://example.invalid/detail/41",line="简中";
        const int offset=-12,hour=14,minute=25;
        var root=Directory.CreateDirectory(Path.Combine(temp,"shelf-plan-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(root,"分集.json");
        var tomorrow=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddDays(1);
        var at=new DateTimeOffset(tomorrow.Year,tomorrow.Month,tomorrow.Day,hour,minute,0,tomorrow.Offset);
        int weekday=at.DayOfWeek==DayOfWeek.Sunday?7:(int)at.DayOfWeek;
        void Test(bool ok,string label)=>check(ok,"多源计划 · "+label);
        static bool Denied(Action operation){
            try{operation();return false;}
            catch(Exception ex) when(ex is InvalidOperationException or InvalidDataException or ArgumentException){return true;}
        }
        void Write(int[] items,string key=work)=>File.WriteAllText(file,JsonSerializer.Serialize(new{
            source,work=key,title,season=1,
            lines=new[]{new{name="另一路",episodes=new[]{81}},new{name=line,episodes=items}}
        }));
        SourceCandidate Seed(Store db){
            db.UpsertLibraryShow(show,title,title,[],"");
            db.SetPermission(show,"tracking",true);
            db.SaveBangumiCalendar([new(41001,"Star Harbor",title,weekday,2026)]);
            db.BindBangumi(show,41001);
            db.ImportSourcePage(source,show,1,JsonSerializer.Serialize(new[]{new{title,link=work}}));
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            return db.SourceCandidates(show,1).Single();
        }
        string Preview(Store db,SourceCandidate hit)=>Store.PackDigest(db.PreviewPack(hit,file,line,offset));
        long Arm(Store db,SourceCandidate hit,long generation,int day=0)=>
            db.ArmShelf(hit,file,line,offset,day,hour,minute,generation,Preview(db,hit));
        static long Start(Store db){
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("离线启动失败");
            return db.Control().Generation;
        }
        static bool NoBusiness(Store db)=>db.Shows().Single() is {Download:false,Upload:false}
            &&db.Intakes().Count==0&&db.Inbox().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0;
        static ShelfSchedule Plan(Store db,long id)=>db.ShelfSchedules().Single(x=>x.Id==id);
        static int[] Episodes(Store db)=>db.SourceRoutes(show,1).Select(x=>x.Episode).ToArray();

        var path=Path.Combine(root,"daily.db");
        long generation,id;
        using(var db=new Store(path)){
            var hit=Seed(db);
            Write([13]);
            var preview=Preview(db,hit);
            Test(db.SourceRoutes(show,1).Length==0&&db.ShelfSchedules().Length==0,"单纯预览不提交映射或授权");
            Write([13,14]);
            Test(Denied(()=>db.ApplyPack(hit,file,line,offset,preview))&&Episodes(db).Length==0,
                "预览后换件阻止写入");
            Write([13]);
            var stamp=db.Control().Generation;
            Test(Denied(()=>db.ApplyPack(hit,file,line,offset,preview,stamp+1))&&Episodes(db).Length==0,
                "预览窗口代次不一致时拒绝提交");
            db.ApplyPack(hit,file,line,offset,preview,stamp);
            Test(db.SourceRoutes(show,1).Single() is {Line:line,Original:13,Episode:1,Attachment:false},
                "停机导入指定线路，保留原集号和偏移后集号");
            Test(Denied(()=>Arm(db,hit,db.Control().Generation)),"停机不得登记自动追踪");
            generation=Start(db);
            Write([13,14]);
            var confirmed=Preview(db,hit);
            Test(Denied(()=>db.ApplyPack(hit,file,line,offset,confirmed))&&Episodes(db).SequenceEqual([1]),
                "运行中禁止直接覆盖线路");
            Write([13,14,15]);
            Test(Denied(()=>db.ArmShelf(hit,file,line,offset,0,hour,minute,generation,confirmed)),
                "自动追踪也需匹配刚预览的内容");
            Write([13,14]);
            Test(Denied(()=>Arm(db,hit,generation-1))&&Denied(()=>Arm(db,hit,generation,weekday%7+1))
                &&db.ShelfSchedules().Length==0,"旧代次和非绑定更新日不能登记");
            id=Arm(db,hit,generation);
            Test(Denied(()=>Arm(db,hit,generation))&&db.ShelfSchedules().Length==1,
                "重复确认不插入第二份同源计划");
            Test(Plan(db,id).State=="等待"&&Episodes(db).SequenceEqual([1])&&NoBusiness(db),
                "登记只排程，不立即更新分集或发起业务");
            Test(!db.PollShelf(at.AddSeconds(-1),generation)&&Episodes(db).SequenceEqual([1]),
                "上海时刻未到不执行、不过日补跑");
            Test(!db.PollShelf(at,generation-1)&&Plan(db,id).Last==null&&Episodes(db).SequenceEqual([1]),
                "旧代次轮询不会消费执行点");
            Test(db.PollShelf(at,generation)&&Episodes(db).SequenceEqual([1,2])&&Plan(db,id).Last==at,
                "上海日计划到点读取指定线路并保存执行点");
            var snapshot=OfflineBackup.Create(path,Path.Combine(root,"before"));
            var restore=OfflineBackup.Restore(snapshot.Directory,Path.Combine(root,"restore"));
            var copy=Path.Combine(root,"copy.db");
            File.Copy(Path.Combine(restore.Directory,"offline.db"),copy);
            using var restored=new Store(copy);
            Test(restored.Control().Intent=="stopped"&&Plan(restored,id).State=="已失效"&&Episodes(restored).SequenceEqual([1,2]),
                "恢复真实活动快照后仅保留分集，原文件观察计划不复活");
        }
        using(var db=new Store(path)){
            Write([13,14,15]);
            Test(!db.PollShelf(at.AddHours(1),generation)&&!db.PollShelf(at.AddDays(-1),generation)
                &&Episodes(db).SequenceEqual([1,2]),"重开不重复消费当日时段，时钟回拨不重放");
            var earlier=db.SourceRoutes(show,1);
            Test(db.PollShelf(at.AddDays(1),generation)&&Episodes(db).SequenceEqual([1,2,3])
                &&db.SourceRoutes(show,1).All(x=>x.Original==x.Episode-offset&&x.Line==line&&!x.Attachment),
                "次日仅扩展原线路，保持集号映射且无附件权限");
            Test(db.SourceRoutes(show,1).Take(2).SequenceEqual(earlier),"追加新集不使已核对的旧集凭据失效");
            // Keep the approved baseline but drop a later observed episode.
            Write([13,14,16]);
            db.PollShelf(at.AddDays(2),generation);
            Test(Plan(db,id).State=="待复核"&&Episodes(db).Length==0,"缺少历史集时不导入混入的新集");
            Write([13,14,15,16]);
            Test(!db.PollShelf(at.AddDays(3),generation)&&!Episodes(db).Contains(4)&&NoBusiness(db),
                "文件修复不会绕过人工复核或自动接单");
            db.Stop();
        }
        using(var db=new Store(Path.Combine(root,"weekly.db"))){
            var hit=Seed(db);
            Write([13]);
            db.SetPermission(show,"tracking",false);
            var g=Start(db);
            Test(Denied(()=>Arm(db,hit,g))&&db.ShelfSchedules().Length==0,"未开启追踪时拒绝计划");
            db.SetPermission(show,"tracking",true);
            var removed=Arm(db,hit,g);
            Test(db.CancelShelf(removed)&&Plan(db,removed).State=="已撤销"&&!db.PollShelf(at,g)&&Episodes(db).Length==0,
                "撤销后到点不读取、不写入");
            var old=Arm(db,hit,g);
            db.Stop();
            var next=Start(db);
            Test(Plan(db,old).State=="已失效"&&!db.PollShelf(at,next)&&Episodes(db).Length==0,
                "停止后再启动不会接管旧授权");
            var weekly=Arm(db,hit,next,weekday);
            Test(!db.PollShelf(at.AddDays(1),next)&&Episodes(db).Length==0,
                "周计划不在非更新日补读");
            Test(db.PollShelf(at.AddDays(7),next)&&Episodes(db).SequenceEqual([1]),"绑定周几按上海日期执行");
            Write([13,14],"https://example.invalid/detail/42");
            db.PollShelf(at.AddDays(14),next);
            Test(Plan(db,weekly).State=="待复核"&&Episodes(db).Length==0&&NoBusiness(db),
                "同名换作品标识不得接续先前授权");
            db.Stop();
        }
        return Task.CompletedTask;
    }
}
