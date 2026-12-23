using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class SubFaultTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        using var box=new RouteSandbox(temp,fixture,ffmpeg);
        var db=box.Db;
        using var peer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=box.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        peer.Open();
        void Test(bool ok,string label)=>check(ok,"分集故障 · "+label);
        long Count(string sql){
            using var q=peer.CreateCommand();
            q.CommandText=sql;
            return (long)q.ExecuteScalar()!;
        }
        const string table="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='episode_subscription'";
        const string events="SELECT count(*) FROM events WHERE kind='EPISODE_SUBSCRIPTION'";
        const string saved="SELECT 1 FROM episode_subscription WHERE show='WeekA40' AND season=1 AND mode='只追' AND expression='3'";
        SubscriptionPlan Plan(string mode,string expression)=>db.PreviewSubscription(db.ReadSubscription(a,1),mode,expression);
        bool Interrupt(SubscriptionPlan plan,string condition){
            var before=db.Events().ToArray();
            using var q=peer.CreateCommand();
            q.CommandText="CREATE TRIGGER sub45_interrupt BEFORE INSERT ON events WHEN NEW.kind='EPISODE_SUBSCRIPTION' AND "+
                condition+" BEGIN SELECT RAISE(ABORT,'SUB45_AT_EVENT'); END";
            q.ExecuteNonQuery();
            bool hit=false;
            try{db.ApplySubscription(plan);}
            catch(SqliteException e)when(e.SqliteErrorCode==19&&e.Message.Contains("SUB45_AT_EVENT")){hit=true;}
            finally{
                q.CommandText="DROP TRIGGER sub45_interrupt";
                q.ExecuteNonQuery();
            }
            return hit&&db.Events().SequenceEqual(before)&&db.ReadSubscription(a,1).Stamp==plan.Previous.Stamp;
        }
        var first=Plan("只追","3");
        Test(Count(table)==0&&Count(events)==0&&db.Subscription(a,1).Mode=="全季",
            "首次预览不创建订阅表、不改默认范围、不写事件");
        Test(Interrupt(first,$"EXISTS({saved})")&&Count(table)==0&&Count(events)==0,
            "首条范围已写入但事件中断，建表与首条订阅一并回滚");
        db.ApplySubscription(first);
        Test(Count(table)==1&&Count(saved)==1&&Count(events)==1&&db.Subscription(a,1)==first.Proposed.Rule,
            "解除故障使用原确认重试，只持久化一次订阅及一次事件");
        Test(Interrupt(Plan("跳过","3"),"EXISTS(SELECT 1 FROM episode_subscription WHERE mode='跳过' AND expression='3')")&&
            Count(saved)==1&&Count(events)==1,"替换已写入后失败，重读仍是原有只追范围");
        Test(Interrupt(Plan("全季",""),"NOT EXISTS(SELECT 1 FROM episode_subscription)")&&Count(saved)==1&&Count(events)==1,
            "恢复全季已删除本季记录后失败，原规则与事件保持一致");

        void Alter(object mode,object expression){
            using var q=peer.CreateCommand();
            q.CommandText="UPDATE episode_subscription SET mode=$mode,expression=$expr WHERE show='WeekA40' AND season=1";
            q.Parameters.AddWithValue("$mode",mode);
            q.Parameters.AddWithValue("$expr",expression);
            if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("未命中测试订阅");
        }
        static bool Rejected(Action read){
            try{read();return false;}
            catch(InvalidDataException){return true;}
        }
        box.Start();
        var original=db.DiscoveryQueue(DateTimeOffset.UtcNow);
        var star=original.Single(x=>x.Id==a);
        var cloud=original.Single(x=>x.Id==b);
        Test(original.Count==2&&star.Episode==3&&cloud.Episode==3,"故障前两番第三集均有独立收件资格");
        (object Mode,object Expression)[] damaged=[
            ("未知","3"),("全季",""),("只追",""),("只追","3-1"),("跳过","100000"),
            ("只追","03"),("只追","3,3"),("只追","3, 5"),("只追","3"u8.ToArray()),("只追"u8.ToArray(),"3")
        ];
        try{
            foreach(var bad in damaged){
                Alter(bad.Mode,bad.Expression);
                using var reopened=new Store(box.Database);
                var now=DateTimeOffset.UtcNow;
                var discovery=reopened.Discoveries(now);
                if(!Rejected(()=>reopened.ReadSubscription(a,1))||!Rejected(()=>db.CheckArrival(star))||
                   discovery.Single(x=>x.Id==a).Eligible!=0||discovery.Single(x=>x.Id==b).Eligible!=1||
                   !reopened.DiscoveryQueue(now).SequenceEqual([cloud])||!db.DiscoveryQueue(now).SequenceEqual([cloud])||
                   reopened.Subscription(a,2).Mode!="全季"||reopened.Subscription(b,1).Mode!="全季")
                    throw new InvalidDataException("异常订阅未隔离："+bad.Mode+" / "+bad.Expression);
            }
        }finally{Alter("只追","3");}
        Test(Count(events)==1&&db.DiscoveryQueue(DateTimeOffset.UtcNow).SequenceEqual(original)&&db.Intakes().Count==0&&
            db.Inbox().Count==0,"非法模式、非规范范围和二进制均关闭本季新收件，另一番及其他季正常，修复后不自动登记");
        db.Stop();
        db.ApplySubscription(Plan("全季",""));
        Test(Count("SELECT count(*) FROM episode_subscription")==0&&Count(events)==2&&db.Subscription(a,1).Mode=="全季",
            "修复测试记录后重新确认恢复全季，仅增加一次事件");
    }
}
