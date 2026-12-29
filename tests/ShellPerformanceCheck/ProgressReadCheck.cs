using System.Reflection;
using Microsoft.Data.Sqlite;
using Xuji.Core;

partial class Program {
    static void ProgressReadCheck(){
        const int n=160;
        var root=RuntimePaths.TestDirectory??throw new InvalidOperationException("仅允许隔离库");
        using var store=new Store(Path.Combine(root,"progress-reading.db"));
        var catalog=Enumerable.Range(1,n).Select(i=>new BangumiEntry(410000+i,"星港"+i,"星港"+i,1,2026)).ToArray();
        store.SaveBangumiCalendar(catalog);
        store.LibraryFlags();
        var db=(SqliteConnection)typeof(Store).GetField("db",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(store)!;
        long Scalar(string text){
            using var query=db.CreateCommand();
            query.CommandText=text;
            return (long)query.ExecuteScalar()!;
        }
        Sql(db,"""
            INSERT INTO shows(id,site,local,tracking,download,upload,aliases,season)
                SELECT 'BGM'||subject,name,cn,1,0,0,'{}','' FROM bangumi_calendar;
            INSERT INTO bangumi_binding(show_id,subject) SELECT 'BGM'||subject,subject FROM bangumi_calendar;
            """);
        var show=store.Shows()[0];
        var subject=store.BangumiFor(show.Id)!.Value;
        store.SaveProof(show,1,subject,[new(1,1,"2020-01-01"),new(2,2,"2099-01-01")],[]);
        Check(Scalar("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='source_list'")==0,
            "已关联但从未初始化来源的 160 部追番");
        void Read(string label){
            long before=Scalar("SELECT total_changes()");
            LiveEpisodeBook? episodes=null;
            Dictionary<string,WatchCount>? counts=null;
            Measure("progress-"+label,()=>episodes=store.ReadLiveEpisodes(0,null,default));
            Measure("totals-"+label,()=>counts=store.WatchCounts());
            long writes=Scalar("SELECT total_changes()")-before;
            Console.WriteLine($"progress-{label} sqlite_changes={writes}");
            Check(episodes!.Shows.Length==n&&counts!.Count==n&&counts[show.Id].UpdatedThrough==1&&
                episodes.Shows.Single(s=>s.Key==show.Id).UpdatedThrough==1,
                "进度和追番列表保留相同排期、未播与已关联状态 · "+label);
            Check(writes==0,"只读进度不临时写入可选来源目录 · "+label);
        }
        Read("uninitialized");
        store.SourceProviders();
        Read("warm");
    }
}
