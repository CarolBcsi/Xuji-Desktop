using Xuji.Core;

public static class SweepRouteTests {
    public static Task Run(string temp,string fixture,Action<bool,string> check){
        const string show="Sweep38",original="FSDM",reserve="AniCh";
        const int subject=380001;
        var root=Directory.CreateDirectory(Path.Combine(temp,"sweep-route-"+Guid.NewGuid().ToString("N"))).FullName;
        var input=Directory.CreateDirectory(Path.Combine(root,"联搜 样例")).FullName;
        foreach(var f in Directory.GetFiles(fixture,"*.json"))
            File.Copy(f,Path.Combine(input,Path.GetFileName(f)),false);
        var files=Directory.GetFiles(input).ToDictionary(f=>f,MediaEngine.Hash);
        var initial=Path.Combine(input,"sweep.json");
        var update=Path.Combine(input,"sweep-update.json");
        var path=Path.Combine(root,"offline.db");
        void Test(bool ok,string label)=>check(ok,"本机联搜路线 · "+label);
        static bool Denied(Action test){
            try{test();return false;}
            catch(Exception e)when(e is InvalidDataException or ArgumentException or InvalidOperationException){return true;}
        }
        static bool Matches(Store db,SweepPreview preview)=>db.SourceRoutes(show,1)
            .Select(r=>new SweepRoute(r.Episode,r.Source,r.Provider,r.Original,r.Line,r.Alternatives)).SequenceEqual(preview.Routes);
        static bool Idle(Store db)=>db.Control().Intent=="stopped"&&db.Shows().Single() is {Tracking:true,Download:false,Upload:false}
            &&db.ShelfSchedules().Length==0&&db.SourceOptions(show,1).All(r=>!r.Attachment)&&db.MirrorJobs().Length==0
            &&db.Inbox().Count==0&&db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0&&db.Jobs().Count==0;

        SweepPreview updated;
        string primary;
        using(var db=new Store(path)){
            if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
            // Neither local label matches 星港. The selected Bangumi alias must actually participate.
            db.UpsertLibraryShow(show,"远航记录","灯塔档案",[],"");
            db.SetPermission(show,"tracking",true);
            var calendar=BangumiCalendar.Parse(File.ReadAllText(Path.Combine(input,"calendar.json")));
            db.SaveBangumiCalendar(calendar);
            Test(calendar.Single() is {Id:subject,Weekday:3,Year:2026,Chinese:"星港"}&&
                Denied(()=>db.PreviewSweep(show,1,initial)),"周三更新表未与所选番绑定时禁止套用同名清单");
            db.BindBangumi(show,subject);
            Test(Denied(()=>db.PreviewSweep(show,2,initial))&&db.SourceCandidates(show,2).Length==0,
                "关联正确但季度不符，第二季不串入第一季结果");
            primary=RouteSandbox.PreferRice(db);
            var first=db.PreviewSweep(show,1,initial);
            Test(first.Subject==subject&&first.CanApply&&!first.CanArm&&first.Rows.Select(x=>x.Source).SequenceEqual([primary,original,reserve])
                &&first.Rows.All(x=>x.Write&&x.Title=="星港"&&x.Candidates==1)&&db.SourceCandidates(show,1).Length==0&&Idle(db),
                "按关联中文名匹配三源，逆序清单仍依照用户排序；预览不写候选或授权");
            Test(first.Rows.Sum(x=>x.Added)==6&&first.Routes.Select(x=>x.Episode).SequenceEqual([1,2,3,4,5])&&
                first.Routes.Select(x=>x.Source).SequenceEqual([primary,primary,original,primary,reserve])&&
                first.Routes.All(x=>x.Episode==x.Original&&x.Alternatives==(x.Episode==2?1:0))&&
                first.Routes.Where(x=>x.Source==primary).All(x=>x.Line=="简中"),
                "六条映射合为五集；限定简中线，原站补第三集，备源仅第五集，不推算未见集号");
            Test(db.ApplySweep(first)==3&&Matches(db,first)&&db.SourceOptions(show,1).Length==6&&
                db.SourceCandidates(show,1).Count(x=>x.Bound&&x.Verdict=="精确")==3&&Idle(db),
                "三源确认后实际逐集追踪与预览一致，保留第二集两条路线");
            var baseline=db.SourceRoutes(show,1);
            var repeat=db.PreviewSweep(show,1,initial);
            Test(!repeat.CanApply&&repeat.Rows.All(x=>!x.Write&&x.Added==0)&&Matches(db,repeat)
                &&Denied(()=>db.ApplySweep(first))&&baseline.SequenceEqual(db.SourceRoutes(show,1)),
                "相同清单重读无新增，拒绝二次提交旧预览，保留原路线修订号");
            updated=db.PreviewSweep(show,1,update);
            Test(updated.CanApply&&updated.Rows.Select(x=>x.Added).SequenceEqual([1,1,0])&&
                updated.Routes.Take(5).SequenceEqual(first.Routes)&&updated.Routes.Skip(5).Select(x=>(x.Episode,x.Source))
                    .SequenceEqual([(6,primary),(7,original)])&&baseline.SequenceEqual(db.SourceRoutes(show,1)),
                "更新版只追加主源第六集和原站第七集，确认前原五集不变");
            Test(db.ApplySweep(updated)==2&&Matches(db,updated)&&db.SourceRoutes(show,1).Take(5).SequenceEqual(baseline)&&
                !db.PreviewSweep(show,1,update).CanApply,"只写两份变化来源，原线路修订号保持且重复更新无写入");
            Test(!db.PreviewSweep(show,1,initial).CanApply&&Matches(db,updated),"旧清单不能把已观察的六、七集覆盖掉");
            db.MoveSource(original,-1);
            var reordered=db.PreviewSweep(show,1,update);
            Test(Matches(db,reordered)&&reordered.Routes.Single(x=>x.Episode==2) is {Source:original,Alternatives:1}
                &&reordered.Routes.Where(x=>x.Episode!=2).SequenceEqual(updated.Routes.Where(x=>x.Episode!=2)),
                "原站前移后仅第二集切换优选，不重写其他集");
            db.MoveSource(original,1);
            db.EnableSource(primary,false);
            var disabled=db.PreviewSweep(show,1,update);
            Test(disabled.Rows.Single(x=>x.Source==primary).Episodes.Length==0&&Matches(db,disabled)&&
                disabled.Routes.Select(x=>x.Episode).SequenceEqual([2,3,5,7])&&disabled.Routes.All(x=>x.Alternatives==0),
                "停用主源后仅保留原站及备源实际可见的四集");
            db.EnableSource(primary,true);
            Test(Matches(db,updated),"重启来源后恢复七集原排序与选择");
            db.PinSource(show,1,reserve);
        }
        using(var reopened=new Store(path)){
            var pinned=reopened.PreviewSweep(show,1,update);
            Test(pinned.Pin==reserve&&pinned.Routes.Single() is {Source:reserve,Episode:5,Alternatives:0}&&Matches(reopened,pinned)
                &&reopened.PinnedSource(show,2)=="","重开后本季固定备源只取第五集，不跨季或回退其他源");
            reopened.PinSource(show,1,"");
            Test(Matches(reopened,updated)&&reopened.SourceOptions(show,1).Length==8&&reopened.BangumiFor(show)==subject&&Idle(reopened)
                &&!File.Exists(path+".simulated-platform.db")&&Directory.GetFiles(input).Length==files.Count&&files.All(f=>MediaEngine.Hash(f.Key)==f.Value),
                "解除单源后八条映射恢复，清单原件未变，无媒体、投稿、后台任务或模拟平台写入");
        }
        return Task.CompletedTask;
    }
}
