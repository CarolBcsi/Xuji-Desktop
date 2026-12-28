using Microsoft.Data.Sqlite;
using Xuji.Core;

partial class Program {
    static void HomeSummaryCheck(){
        var folder=Directory.CreateTempSubdirectory("xuji-home-");
        var file=Path.Combine(folder.FullName,"summary.db");
        try{
            using var store=new Store(file);
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            db.Open();
            object? Sql(string text){
                using var cmd=db.CreateCommand();
                cmd.CommandText=text;
                return cmd.ExecuteScalar();
            }
            Sql("""
                INSERT INTO shows VALUES ('a','A','A',1,1,1,'[]',''),('b','B','B',1,1,0,'[]',''),
                    ('c','C','C',1,0,1,'[]',''),('d','D','D',1,1,1,'[]',''),
                    ('e','E','E',0,1,1,'[]',''),('__xuji_media_fixture__','自制样片（仅离线）','',1,1,1,'[]','');
                """);
            Check(store.HomeTrackingCounts()==(0,0,0,4)&&store.HomePostCounts(1)==(0,0,0,0)&&
                Sql("SELECT count(*) FROM sqlite_master WHERE name IN ('bangumi_binding','bangumi_calendar','native_posts')") is 0L,
                "旧库工作台只读统计不建表，不把未关联作品或离线样片算作可投稿");
            store.BangumiEntries();store.NativePosts(1);
            Sql("""
                WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<3000)
                INSERT INTO bangumi_calendar SELECT i,'title'||i,'番剧'||i,i%7,2026 FROM n;
                INSERT INTO bangumi_binding VALUES ('a',1),('b',2),('c',3),('d',4000),('e',5);
                INSERT INTO native_posts
                SELECT 1,1,subject,name,cn,CASE WHEN subject=1 THEN 0 ELSE subject END,
                    CASE WHEN subject=2 THEN '' ELSE 'BV'||subject END,
                    CASE subject WHEN 1 THEN '已公开入集并核序' WHEN 2 THEN '已受理' WHEN 3 THEN '已公开入集并核序'
                        WHEN 4 THEN '已受理' WHEN 5 THEN '等待排序' WHEN 6 THEN '入集待核' WHEN 7 THEN '排序待核'
                        ELSE '未分类' END,'2026-01-01T00:00:00.0000000+00:00' FROM bangumi_calendar;
                INSERT INTO native_posts VALUES(2,1,1,'other','other',4,'BV4','已受理','2026-01-01T00:00:00.0000000+00:00');
                """);
            store.ReadHome(()=>{
                Check(store.HomeTrackingCounts()==(3,2,1,1),"工作台追踪、下载和投稿逐级生效，日历失效保留待关联");
                Check(store.HomePostCounts(1)==(1,4,2993,2)&&store.HomePostCounts(2)==(0,1,0,0)&&
                    store.HomePostCounts(0)==(0,0,0,0),"工作台区分账号、回查阶段、待核回执及其他状态");
            });
            Sql("DELETE FROM bangumi_calendar WHERE subject=1;UPDATE native_posts SET aid=1 WHERE uid=1 AND ep=1;");
            Check(store.HomeTrackingCounts()==(2,1,0,2)&&store.HomePostCounts(1)==(2,4,2993,1),
                "下一次刷新立即反映日历移除和回执补全");
            static long Alloc(Action read){
                read();
                long start=GC.GetAllocatedBytesForCurrentThread();
                for(int i=0;i<3;i++)read();
                return (GC.GetAllocatedBytesForCurrentThread()-start)/3;
            }
            long before=Alloc(()=>store.ReadHome(()=>{
                store.BangumiEntries();store.BangumiOwners();store.Shows();store.NativePosts(1);
            }));
            long after=Alloc(()=>store.ReadHome(()=>{store.HomeTrackingCounts();store.HomePostCounts(1);}));
            Check(after<before/2,$"3000 条日历与投稿，每次读取线程分配量 {before:N0} → {after:N0} 字节");
            Sql("""
                UPDATE shows SET aliases='{}';
                CREATE TABLE migration_exclusion(id TEXT PRIMARY KEY,cleared INTEGER NOT NULL DEFAULT 0);
                INSERT INTO migration_exclusion VALUES('b',0),('c',1);
                """);
            var expected=store.BangumiWatchlist().Where(x=>x.Show!="").ToArray();
            var view=store.WatchLibrarySnapshot();
            Check(expected.SequenceEqual(view.Rows)&&view.Rows.Length==5&&
                view.Rows.Single(x=>x.Show=="b").Status=="旧上传排除"&&
                view.Rows.Single(x=>x.Show=="d").Status=="已关联，日历缺项",
                "我的追番与完整投影一致，保留旧上传排除和缺失日历条目");
            store.UpsertLibraryShow("Unbound","title2","",["旧别名"],"");
            var pending=store.WatchLibrarySnapshot();
            Check(store.BangumiWatchlist().Where(x=>x.Show!="").SequenceEqual(pending.Rows)&&
                pending.Rows.Single(x=>x.Show=="Unbound").Subject==0,
                "已有同名关联时不擅自转移，不跳过未关联作品");
            Check(Store.AliasLabel("""{"aliases":"[\"甲\",\"乙\"]","localAliases":["乙","丙"]}""")=="甲、乙、丙",
                "同时支持旧式字符串和新数组，保留顺序并去重");
        }finally{
            using var pool=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=SqliteOpenMode.ReadWrite,Pooling=true,DefaultTimeout=5}.ToString());
            SqliteConnection.ClearPool(pool);
            folder.Delete(true);
        }
    }
}
