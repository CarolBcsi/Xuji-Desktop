using Microsoft.Data.Sqlite;
using Xuji.Core;

partial class Program {
    static void CollectionCoverCheck(Store db){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("合集封面测试仅允许使用隔离资料库。");
        const long a=894531,b=894532,one=701,two=702;
        var session=new object();
        var control=db.Control();
        var global=db.GetPostingPreferences();
        CreatorDirectory Fresh()=>new(DateTimeOffset.UtcNow,
            [new(41,"BV1234567890","测试分集",0,"")],
            [new(one,"同名合集",0,1,[41],true),new(two,"同名合集",0,0,[],true),new(703,"不可用",-1,0,[],true)],1);
        static bool Rejected(Action change){
            try{change();return false;}
            catch(Exception e)when(e is InvalidOperationException or ArgumentException){return true;}
        }
        var first=Fresh();
        try{
            const PostingCoverMode fallback=PostingCoverMode.Middle;
            Check(!db.CanSetCollectionCover(a,first,one)&&db.CollectionCovers(a,null).Count==0&&
                Rejected(()=>db.SetCollectionCover(a,first,one,PostingCoverMode.Late)),
                "未登录同步时不能凭目录副本保存合集封面");
            db.IndexPublished(session,a,first);
            Check(db.CanSetCollectionCover(a,first,one)&&!db.CanSetCollectionCover(a,first,703)&&
                !db.CanSetCollectionCover(a,first,704)&&!db.CanSetCollectionCover(b,first,one)&&
                !db.CanSetCollectionCover(a,first with{},one)&&db.GetCollectionCover(a,first,one)==null&&
                db.ResolveCollectionCover(a,first,one,fallback)==fallback,
                "仅同账号当前完整可用合集能设置，无偏好跟随本轮");
            foreach(var mode in Enum.GetValues<PostingCoverMode>()){
                db.SetCollectionCover(a,first,one,mode);
                Check(db.ResolveCollectionCover(a,first,one,fallback)==mode,"合集封面取帧 · "+mode);
            }
            db.SetCollectionCover(a,first,one,PostingCoverMode.Early);
            db.SetCollectionCover(a,first,two,PostingCoverMode.Late);
            var snapshot=db.CollectionCovers(a,first);
            Check(snapshot.Count==2&&snapshot[one]==PostingCoverMode.Early&&snapshot[two]==PostingCoverMode.Late&&
                Rejected(()=>db.SetCollectionCover(a,first,one,(PostingCoverMode)99))&&
                Rejected(()=>db.SetCollectionCover(a,first,703,PostingCoverMode.Detail))&&
                Rejected(()=>db.SetCollectionCover(a,first,0,PostingCoverMode.Detail)),
                "同名合集按编号分别读取，拒绝未知模式及无效合集");
            var second=Fresh();
            db.IndexPublished(session,b,second);
            Check(db.GetCollectionCover(b,second,one)==null&&db.CollectionCovers(a,first).Count==0&&
                db.ResolveCollectionCover(a,second,one,fallback)==fallback&&
                Rejected(()=>db.SetCollectionCover(a,first,one,null)),
                "切换账号后同号合集中不借用其他账号偏好，旧窗口不可清除");
            db.SetCollectionCover(b,second,one,PostingCoverMode.Detail);
            Store.ClearPublished(session);
            Check(db.GetCollectionCover(b,second,one)==null&&!db.CanSetCollectionCover(b,second,one),
                "注销后旧账号目录立即失效");
            foreach(var (label,invalid) in new[]{
                ("过期",Fresh() with{Captured=DateTimeOffset.UtcNow.AddMinutes(-41)}),
                ("未来时间",Fresh() with{Captured=DateTimeOffset.UtcNow.AddMinutes(5)}),
                ("缺页",Fresh() with{Pages=2}),
                ("未齐",Fresh() with{Seasons=[new(one,"未齐",0,1,[],false)]}),
                ("状态不明",Fresh() with{Seasons=[new(one,"未知",null,0,[],true)]}),
                ("停用",Fresh() with{Seasons=[new(one,"停用",-1,0,[],true)]}),
                ("同名重建",Fresh() with{Seasons=[new(704,"同名合集",0,0,[],true)]}),
                ("成员缺失",Fresh() with{Seasons=[new(one,"成员无对应稿件",0,1,[404],true)]})}){
                db.IndexPublished(session,a,invalid);
                Check(db.CollectionCovers(a,invalid).Count==0&&db.GetCollectionCover(a,invalid,one)==null&&
                    Rejected(()=>db.SetCollectionCover(a,invalid,one,null)),
                    "现有合集偏好不带入也不清除 · "+label);
            }
            var refreshed=Fresh();
            db.IndexPublished(session,a,refreshed);
            using(var again=new Store(RuntimePaths.Database)){
                Check(again.GetCollectionCover(a,refreshed,one)==PostingCoverMode.Early&&
                    again.GetCollectionCover(a,first,one)==null,"重新同步及重开连接后按账号和合集恢复，不认过期目录");
                again.SetCollectionCover(a,refreshed,one,null);
            }
            Check(snapshot[one]==PostingCoverMode.Early&&db.ResolveCollectionCover(a,refreshed,one,fallback)==fallback&&
                db.GetCollectionCover(a,refreshed,two)==PostingCoverMode.Late,
                "清除只影响该合集后续领取，既有批量快照保持原值");
            db.SetCollectionCover(a,refreshed,two,null);
            db.IndexPublished(session,b,second);
            Check(db.GetCollectionCover(b,second,one)==PostingCoverMode.Detail&&
                db.GetPostingPreferences()==global&&db.Control()==control,
                "清除不会改动同号其他账号、全局偏好或运行授权");
            using var inspect=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,
                Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
            inspect.Open();
            using var command=inspect.CreateCommand();
            command.CommandText="PRAGMA table_info(collection_cover_preferences)";
            var fields=new List<string>();
            using(var reader=command.ExecuteReader())while(reader.Read())fields.Add(reader.GetString(1));
            Check(fields.SequenceEqual(["uid","collection","cover"]),"仅存账号编号、合集编号与取帧枚举");
            db.SetCollectionCover(b,second,one,null);
        }finally{Store.ClearPublished(session);}
    }
}
