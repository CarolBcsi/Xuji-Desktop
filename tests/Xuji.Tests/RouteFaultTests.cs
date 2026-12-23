using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class RouteFaultTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string show="WeekA40",other="WeekB40";
        using var sample=new RouteSandbox(temp,fixture,ffmpeg);
        var db=sample.Db;
        using var observer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=sample.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        observer.Open();
        void Test(bool ok,string label)=>check(ok,"选源故障 · "+label);
        long Count(string sql){
            using var q=observer.CreateCommand();
            q.CommandText=sql;
            return (long)q.ExecuteScalar()!;
        }
        bool Interrupted(RoutePlan plan,string condition){
            var before=sample.Report();
            var events=db.Events().ToArray();
            using var q=observer.CreateCommand();
            q.CommandText="CREATE TRIGGER route_interrupted BEFORE INSERT ON events WHEN NEW.kind='ROUTE_ORDER' AND "+
                condition+" BEGIN SELECT RAISE(ABORT,'ROUTE_AT_EVENT'); END";
            q.ExecuteNonQuery();
            bool interrupted=false;
            try{db.ApplyRouteOrder(plan);}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19&&ex.Message.Contains("ROUTE_AT_EVENT")){
                interrupted=true;
            }finally{
                q.CommandText="DROP TRIGGER route_interrupted";
                q.ExecuteNonQuery();
            }
            return interrupted&&db.Events().SequenceEqual(events)&&sample.Report().Stamp==before.Stamp;
        }
        var others=db.SourceRoutes(other,1);
        var order=sample.First("FSDM");
        var first=db.PreviewRouteOrder(sample.Report(),order,"FSDM");
        const string tables="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='route_order'";
        Test(Count(tables)==0&&db.PinnedSource(show,1)==""&&db.Events().All(x=>x.Kind!="ROUTE_ORDER"),
            "首次预览未创建持久顺序表、固定源或事件");
        Test(Interrupted(first,"EXISTS(SELECT 1 FROM source_pin WHERE show='WeekA40' AND season=1 AND provider='FSDM')")&&
            Count(tables)==0&&db.PinnedSource(show,1)==""&&db.SourceRoutes(show,1).Single(x=>x.Episode==2).Source==sample.FlowId,
            "首次固定已写入后中断事件，顺序表、固定和逐集来源整体回滚");
        db.ApplyRouteOrder(first);
        Test(Count("SELECT count(*) FROM route_order")==1&&db.PinnedSource(show,1)=="FSDM"&&
            db.SourceRoutes(show,1).Select(x=>x.Episode).SequenceEqual([2,3])&&db.Events().Count(x=>x.Kind=="ROUTE_ORDER")==1,
            "解除故障原预览可重试，仅持久化本季一次且只取固定来源");
        var reset=db.PreviewRouteOrder(sample.Report(),[],"");
        Test(Interrupted(reset,"""
            NOT EXISTS(SELECT 1 FROM route_order WHERE show='WeekA40' AND season=1)
            AND EXISTS(SELECT 1 FROM source_pin WHERE show='WeekA40' AND season=1 AND provider='')
            """)&&db.SeasonProviders(show,1).Select(x=>x.Id).SequenceEqual(order)&&db.PinnedSource(show,1)=="FSDM",
            "恢复全局已删除本季顺序并取消固定时中断，原顺序与固定同时保留");

        db.EnableSource("FSDM",false);
        var held=sample.Report();
        Test(held.Sources.Single(x=>x.Pinned) is {Enabled:false,Options:0,Attachments:0}&&
            held.Rows.Length==5&&held.Rows.All(x=>x.Source==""&&x.Review&&!x.CanMirror&&!x.CanReceive)&&
            db.ExplainRoute(held,2).All(x=>!x.Winner&&!x.Mirror)&&db.SourceRoutes(show,1).Length==0,
            "固定来源停用时缺集保留核对，不自动改用其他候选");
        db.EnableSource("FSDM",true);
        static bool Damaged(Action read){
            try{read();return false;}
            catch(InvalidDataException){return true;}
        }
        void Replace(object value){
            using var q=observer.CreateCommand();
            q.CommandText="UPDATE route_order SET providers=$value WHERE show='WeekA40' AND season=1";
            q.Parameters.AddWithValue("$value",value);
            if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("未命中测试季顺序");
        }
        var valid=System.Text.Json.JsonSerializer.Serialize(order);
        var saved=sample.Report();
        try{
            foreach(var invalid in new object[]{"[","null","[]","[\"FSDM\",\"FSDM\"]","[\"missing-provider\"]","[null]",
                System.Text.Encoding.UTF8.GetBytes(valid)}){
                Replace(invalid);
                using var reopened=new Store(sample.Database);
                if(!Damaged(()=>reopened.ReadRouteReview(show,1))||!Damaged(()=>db.SourceRoutes(show,1))||
                    !reopened.SourceRoutes(other,1).SequenceEqual(others))throw new InvalidDataException("损坏顺序未隔离："+invalid);
            }
        }finally{Replace(valid);}
        Test(sample.Report().Stamp==saved.Stamp&&db.Events().Count(x=>x.Kind=="ROUTE_ORDER")==1,
            "畸形、空、重复、未知来源及二进制顺序重开后均阻断本季，不改写历史或干扰另一部");
        db.ApplyRouteOrder(db.PreviewRouteOrder(sample.Report(),[],""));
        Test(Count("SELECT count(*) FROM route_order")==0&&db.PinnedSource(show,1)==""&&
            db.SourceRoutes(show,1).Single(x=>x.Episode==2).Source==sample.FlowId&&db.SourceRoutes(other,1).SequenceEqual(others)&&
            db.Events().Count(x=>x.Kind=="ROUTE_ORDER")==2,
            "修复测试记录并重新预检后恢复全局顺序，其他番季及其分集不变");
    }
}
