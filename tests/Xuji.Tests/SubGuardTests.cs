using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SubGuardTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        using var box=new RouteSandbox(temp,fixture,ffmpeg);
        var db=box.Db;
        void Test(bool ok,string label)=>check(ok,"分集保护 · "+label);
        static bool Denied(Action operation){
            try{operation();return false;}
            catch(Exception e)when(e is InvalidOperationException or ArgumentException or InvalidDataException){return true;}
        }
        var token=new CancellationToken(true);
        bool Cancelled(Action operation){
            try{operation();return false;}
            catch(OperationCanceledException e){return e.CancellationToken==token;}
        }
        SubscriptionSheet Read()=>db.ReadSubscription(a,1);
        var all=EpisodeRule.Parse("全季","");
        var initial=Read();
        var original=db.SourceRoutes(a,1);
        var preview=db.PreviewSubscription(initial,"只追","5，1、3-4");
        var proposed=preview.Proposed;
        Test(initial.Intent=="stopped"&&initial.Rule==all&&initial.Rows.Length==5&&initial.Rows.All(x=>x.Included)&&
            proposed.Rule==EpisodeRule.Parse("只追","1,3-5")&&proposed.Rows.Single(x=>x.Changed) is {Episode:2,Included:false}&&
            Read().Stamp==initial.Stamp&&db.Subscription(a,1)==all,"预览归并范围只排除第二集，不写入实际订阅");
        Test(Denied(()=>db.ApplySubscription(db.PreviewSubscription(initial,"全季","")))&&
            Denied(()=>db.PreviewSubscription(initial,"只追","5-2"))&&Read().Stamp==initial.Stamp,
            "无变化不能提交，非法范围不污染原清单");
        var altered=initial with{Rows=[initial.Rows[0] with{Included=false},..initial.Rows[1..]]};
        Test(Denied(()=>db.PreviewSubscription(altered,"只追","3"))&&
            Denied(()=>db.PreviewSubscription(proposed,"跳过","2"))&&
            Denied(()=>db.ApplySubscription(preview with{Previous=altered})),
            "伪造当前集、把草稿当实库或替换确认基线均失败");
        Test(Denied(()=>db.ApplySubscription(preview with{Previous=initial with{Season=2}}))&&
            Denied(()=>db.ApplySubscription(preview with{Previous=initial with{Show=b}}))&&
            Denied(()=>db.ApplySubscription(preview with{Proposed=proposed with{Rows=[]}}))&&
            Denied(()=>db.ApplySubscription(preview with{Proposed=proposed with{Rule=EpisodeRule.Parse("跳过","3")}}))&&
            Denied(()=>db.ApplySubscription(preview with{Stamp=""}))&&Read().Stamp==initial.Stamp,
            "换番、换季、删行、偷换规则或清空确认指纹均不保存");
        Test(Cancelled(()=>db.ReadSubscription(a,1,token))&&
            Cancelled(()=>db.PreviewSubscription(initial,"只追","3",token))&&
            Cancelled(()=>db.ApplySubscription(preview,token))&&Read().Stamp==initial.Stamp,
            "读、预览和提交均遵守取消，不遗留配置");

        // Copy all rows and events so the database identity is the only difference.
        var copy=Path.Combine(Path.GetDirectoryName(box.Database)!,"other-subscription.db");
        static SqliteConnection Open(string file){
            var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            conn.Open();return conn;
        }
        using(var src=Open(box.Database))
        using(var dst=Open(copy))src.BackupDatabase(dst);
        using(var other=new Store(copy)){
            var cloned=other.ReadSubscription(a,1);
            Test(cloned.Generation==initial.Generation&&cloned.Rows.SequenceEqual(initial.Rows)&&cloned.Stamp!=initial.Stamp&&
                Denied(()=>other.ApplySubscription(preview))&&other.Subscription(a,1)==all,
                "相同事件、分集和运行代次的副本也不能复用原库确认");
        }
        box.Start();
        var running=Read();
        Test(running.Intent=="simulation"&&running.Rule==all&&Denied(()=>db.PreviewSubscription(running,"跳过","3"))&&
            Denied(()=>db.ApplySubscription(preview))&&db.Subscription(a,1)==all,
            "运行中可查看，但不能创建草稿或提交停机时的确认");
        db.Stop();
        Test(Denied(()=>db.ApplySubscription(preview))&&Read().Generation!=initial.Generation,
            "重新停止不复用上一代确认");

        var stale=db.PreviewSubscription(Read(),"只追","3");
        using(var peer=new Store(box.Database)){
            peer.ApplySubscription(peer.PreviewSubscription(peer.ReadSubscription(a,1),"跳过","3"));
            peer.ApplySubscription(peer.PreviewSubscription(peer.ReadSubscription(a,1),"全季",""));
        }
        Test(Read().Rule==all&&Read().Stamp!=stale.Previous.Stamp&&Denied(()=>db.ApplySubscription(stale))&&
            Denied(()=>db.PreviewSubscription(stale.Previous,"跳过","1"))&&db.Subscription(a,1)==all,
            "另一连接改订再还原后拒绝原预览和旧清单，防止覆盖新确认");
        var fresh=db.PreviewSubscription(Read(),"只追","1,3-5");
        db.ApplySubscription(fresh);
        var saved=Read();
        Test(saved.Rule==proposed.Rule&&Denied(()=>db.ApplySubscription(fresh))&&
            Denied(()=>db.ApplySubscription(db.PreviewSubscription(saved,"只追","5,4,3,1")))&&
            Read().Stamp==saved.Stamp,"同一确认仅能使用一次，等价写法不重复变更");
        using(var reopened=new Store(box.Database)){
            var persisted=reopened.ReadSubscription(a,1);
            Test(persisted.Rule==proposed.Rule&&persisted.Rows.Where(x=>x.Included).Select(x=>x.Episode)
                .SequenceEqual([1,3,4,5])&&reopened.Subscription(a,2)==all&&reopened.Subscription(b,1)==all,
                "重开只保留本番本季选择，不影响同番另一季或另一番同季");
            var future=reopened.PreviewSubscription(persisted,"只追","1,3-5,9+");
            reopened.ApplySubscription(future);
        }
        Test(Read().Rule.Includes(9)&&!Read().Rule.Includes(8)&&Read().Rows.Length==5&&
            db.SourceRoutes(a,1).SequenceEqual(original)&&db.Inbox().Count==0&&db.Intakes().Count==0&&
            db.MirrorJobs().Length==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
            "仅新增未来范围也能持久保存，不凭空造集、删观察或触发收件、镜像、拼接与投稿");
    }
}
