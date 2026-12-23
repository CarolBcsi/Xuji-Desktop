using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class EditionFaultTests {
    public static void Run(string root,string examples,string ffmpeg,Action<bool,string> check){
        using var box=new EditionSandbox(root,examples,ffmpeg);
        var db=box.Db;
        using var peer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=box.Database,Mode=SqliteOpenMode.ReadWrite,Pooling=false
        }.ToString());
        peer.Open();
        void Test(bool ok,string text)=>check(ok,"版本故障 · "+text);
        long Count(string sql){
            using var q=peer.CreateCommand();
            q.CommandText=sql;
            return (long)q.ExecuteScalar()!;
        }
        const string table="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='edition_rule'";
        const string events="SELECT count(*) FROM events WHERE kind='EDITION_RULE'";
        const string scope="FROM edition_rule WHERE show='WeekA40' AND season=1";
        const string saved=scope+" AND mode='仅简中' AND exclude_extra=1";
        EditionReview Read()=>db.ReadEdition(box.Show,box.Season);
        EditionReview Plan(string mode,bool exclude)=>db.PreviewEdition(Read(),mode,exclude);
        SourceRoute[] Routes(Store store)=>store.SourceOptions(box.Show,box.Season);
        bool Interrupted(EditionReview plan,string condition){
            var before=Read();
            var routes=Routes(db);
            var log=db.Events().ToArray();
            // Abort only after the proposed change is visible inside this transaction.
            using var q=peer.CreateCommand();
            q.CommandText="CREATE TRIGGER edition47_fault BEFORE INSERT ON events WHEN NEW.kind='EDITION_RULE' AND "+
                condition+" BEGIN SELECT RAISE(ABORT,'EDITION47_AT_EVENT'); END";
            q.ExecuteNonQuery();
            bool hit=false;
            try{db.SaveEdition(plan);}
            catch(SqliteException e)when(e.SqliteErrorCode==19&&e.Message.Contains("EDITION47_AT_EVENT")){hit=true;}
            finally{
                q.CommandText="DROP TRIGGER edition47_fault";
                q.ExecuteNonQuery();
            }
            return hit&&db.Events().SequenceEqual(log)&&Read().Stamp==before.Stamp&&Routes(db).SequenceEqual(routes);
        }

        var other=db.SourceOptions("WeekB40",1);
        var strict=Plan("仅简中",true);
        Test(Count(table)==0&&Count(events)==0&&other.Length>0&&Read().Mode=="不限",
            "双番夹具首次预览不建表、不写事件，保留原顺序");
        Test(Interrupted(strict,$"EXISTS(SELECT 1 {saved})")&&Count(table)==0&&Count(events)==0,
            "首建规则写入后事件中断，表、规则和选源结果一并回滚");
        db.SaveEdition(strict);
        var expected=Routes(db);
        Test(Count("SELECT count(*) "+saved)==1&&Count(events)==1&&
            expected.Single(r=>r.Episode==box.Episode).Source==box.Second,
            "故障解除后重试原预览，只保存一次严格规则并切到简中来源");
        Test(Interrupted(Plan("简中优先",false),$"EXISTS(SELECT 1 {scope} AND mode='简中优先' AND exclude_extra=0)")&&
            Count("SELECT count(*) "+saved)==1&&Count(events)==1,
            "覆盖规则后事件中断，原有严格模式与非正片设置均保留");
        Test(Interrupted(Plan("不限",false),$"NOT EXISTS(SELECT 1 {scope})")&&
            Count("SELECT count(*) "+saved)==1&&Count(events)==1,
            "恢复默认已删除本季规则后中断，不放宽范围或增加事件");

        void Alter(object mode,object flag){
            using var q=peer.CreateCommand();
            q.CommandText="UPDATE edition_rule SET mode=$mode,exclude_extra=$flag WHERE show=$show AND season=$season";
            q.Parameters.AddWithValue("$mode",mode);
            q.Parameters.AddWithValue("$flag",flag);
            q.Parameters.AddWithValue("$show",box.Show);
            q.Parameters.AddWithValue("$season",box.Season);
            if(q.ExecuteNonQuery()!=1)throw new InvalidDataException("未准确命中夹具中的版本规则。");
        }
        bool Isolated(Store store){
            try{store.ReadEdition(box.Show,box.Season);return false;}
            catch(InvalidDataException){}
            return Routes(store).Length==0&&store.SourceRoutes(box.Show,box.Season).Length==0&&
                store.SourceOptions("WeekB40",1).SequenceEqual(other)&&store.ReadEdition("WeekB40",1).Mode=="不限";
        }
        bool Refused(object mode,object flag){
            Alter(mode,flag);
            using var reopened=new Store(box.Database);
            return Isolated(db)&&Isolated(reopened)&&Count(events)==1;
        }
        try{
            Test(Refused("错写模式",1)&&Refused("仅简中 ",1)&&Refused("不限",0),
                "非法模式、尾空格和非规范默认行均阻断本季，云帆仍能选源");
            Test(Refused("仅简中",-1)&&Refused("仅简中",2)&&Refused("仅简中",0.5),
                "非布尔排除标记不按真值猜测，原连接与新连接均关闭本季候选");
            Test(Refused("仅简中"u8.ToArray(),1)&&Refused("仅简中","1"u8.ToArray())&&Refused("仅简中","是"),
                "二进制伪装的模式或标记及非数值文本不被隐式转换为有效规则");
        }finally{Alter("仅简中",1);}
        using var recovered=new Store(box.Database);
        Test(recovered.ReadEdition(box.Show,box.Season) is {Mode:"仅简中",Exclude:true}&&
            Routes(recovered).SequenceEqual(expected)&&Routes(db).SequenceEqual(expected)&&Count(events)==1,
            "夹具修复重开后恢复原有简中候选与版本凭据，不补写业务事件");
        db.SaveEdition(Plan("不限",false));
        Test(Count("SELECT count(*) "+scope)==0&&Count(events)==2&&
            recovered.SourceRoutes(box.Show,box.Season).Single(r=>r.Episode==box.Episode).Source==box.First&&
            recovered.Control().Intent=="stopped"&&db.Inbox().Count==0&&db.Intakes().Count==0&&db.Submissions().Count==0,
            "重新预览确认后恢复默认，重开连接见原优先源，全程未收件或投稿");
    }
}
