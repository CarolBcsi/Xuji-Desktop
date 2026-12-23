using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class EditionGuardTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        using var box=new EditionSandbox(root,examples,ffmpeg);
        var db=box.Db;
        void Test(bool ok,string label)=>check(ok,"版本保护 · "+label);
        EditionReview Read()=>db.ReadEdition(box.Show,box.Season);
        static bool Denied(Action run){
            try{run();return false;}
            catch(Exception e)when(e is InvalidOperationException or ArgumentException or InvalidDataException){return true;}
        }
        bool Rejected(EditionReview draft)=>Denied(()=>db.SaveEdition(draft));
        var token=new CancellationToken(true);
        bool Cancelled(Action run){
            try{run();return false;}
            catch(OperationCanceledException e){return e.CancellationToken==token;}
        }
        var events=db.Events();
        var initial=Read();
        var draft=db.PreviewEdition(initial,"仅简中",true);
        Test(initial.Mode=="不限"&&!initial.Exclude&&initial.Intent=="stopped"&&
            draft.Rows.Single(x=>x.Episode==box.Episode&&x.Winner).Source==box.Second&&
            draft.Rows.Any(x=>x.Episode==box.Episode&&x.Source==box.First&&!x.Eligible&&x.Changed)&&
            Read().Stamp==initial.Stamp,"预览改变第三集优选和候选资格，但不写入原规则");
        Test(Denied(()=>db.PreviewEdition(initial,"简体",true))&&Rejected(db.PreviewEdition(initial,"不限",false))&&
            Rejected(initial with{Mode="仅简中",Exclude=true}),"未知偏好、无变化及跳过预览直接确认均被拒绝");
        Test(Denied(()=>db.PreviewEdition(initial with{Rows=initial.Rows[1..]},"仅简中",true))&&
            Denied(()=>db.PreviewEdition(draft,"简中优先",false))&&Rejected(draft with{Stamp=initial.Stamp}),
            "删改基线、草稿冒充实库或沿用旧确认戳均不放行");
        Test(Rejected(draft with{Show="WeekB40"})&&Rejected(draft with{Season=2})&&
            Rejected(draft with{Generation=draft.Generation+1})&&Rejected(draft with{CurrentMode="简中优先"}),
            "不能把确认移给另一番季，不能替换代次和原偏好");
        var falseRows=draft.Rows.Select(r=>r.Episode==box.Episode&&r.Source==box.First
            ?r with{Eligible=true,Winner=true,Language="简中"}:r).ToArray();
        Test(Rejected(draft with{Rows=falseRows})&&Rejected(draft with{Rows=[..draft.Rows,draft.Rows[0]]})&&
            Rejected(draft with{Mode="简中优先"})&&Rejected(draft with{Exclude=false}),
            "改写线路语言与优选资格、复制行或偷换任一选项均不保存");
        Test(Cancelled(()=>db.ReadEdition(box.Show,box.Season,token))&&
            Cancelled(()=>db.PreviewEdition(initial,"仅简中",true,token))&&Cancelled(()=>db.SaveEdition(draft,token))&&
            Read().Stamp==initial.Stamp&&db.Events().SequenceEqual(events),
            "读取、预览和保存响应取消，拒绝与取消不写事件或改变设置");

        // A byte-equivalent logical snapshot isolates the database identity check.
        static SqliteConnection Open(string file){
            var c=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            c.Open();return c;
        }
        var copy=Path.Combine(Path.GetDirectoryName(box.Database)!,"edition-clone.db");
        using(var source=Open(box.Database))
        using(var target=Open(copy))source.BackupDatabase(target);
        using(var other=new Store(copy)){
            var snapshot=other.ReadEdition(box.Show,box.Season);
            Test(snapshot.Rows.SequenceEqual(initial.Rows)&&snapshot.Generation==initial.Generation&&
                snapshot.Stamp!=initial.Stamp&&Denied(()=>other.SaveEdition(draft))&&
                other.ReadEdition(box.Show,box.Season).Stamp==snapshot.Stamp,
                "同代次同线路的独立数据库副本拒绝复用原库预览");
        }
        box.Start();
        try{
            var running=Read();
            Test(running.Intent=="simulation"&&Denied(()=>db.PreviewEdition(running,"仅简中",true))&&
                Rejected(draft)&&Read().Stamp==running.Stamp,"运行中允许查看，禁止新预览和提交旧停机草稿");
        }finally{db.Stop();}
        Test(Read().Generation!=initial.Generation&&Rejected(draft)&&Read().Mode=="不限",
            "重新停止后旧代次确认仍失效");

        var before=Read();
        var stale=db.PreviewEdition(before,"仅简中",true);
        using(var peer=new Store(box.Database)){
            void Set(string mode)=>peer.SaveEdition(peer.PreviewEdition(peer.ReadEdition(box.Show,box.Season),mode,false));
            Set("简中优先");
            Set("不限");
        }
        var restored=Read();
        Test(restored.Rows.SequenceEqual(before.Rows)&&restored.Mode==before.Mode&&restored.Stamp!=before.Stamp&&
            Rejected(stale)&&Denied(()=>db.PreviewEdition(before,"仅简中",true)),
            "另一连接修改再恢复到相同结果后，旧清单与旧草稿均过期");
        var oldLine=db.PreviewEdition(restored,"仅简中",true);
        box.SetLine(box.Second,"繁中");
        Test(Rejected(oldLine)&&!db.PreviewEdition(Read(),"仅简中",true).Rows.Any(x=>x.Episode==box.Episode&&x.Winner),
            "预览后简中线路变为繁中必须重新选择，不能保留过期优选");
        var valid=db.PreviewEdition(Read(),"简中优先",false);
        int revisions=db.Events().Count(e=>e.Kind=="EDITION_RULE");
        db.SaveEdition(valid);
        Test(Rejected(valid)&&Read().Mode=="简中优先"&&db.Events().Count(e=>e.Kind=="EDITION_RULE")==revisions+1&&
            db.Inbox().Count==0&&db.Intakes().Count==0&&db.MirrorJobs().Length==0&&db.Submissions().Count==0,
            "新确认仅可写入一次，不隐式登记、收件、镜像或提交");
    }
}
