using Microsoft.Data.Sqlite;
using Xuji.Core;

static partial class Program {
    static int count;
    static void Check(bool condition,string label){
        if(!condition)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++count} {label}");
    }
    static void Main(string[] args){
        if(args.Length!=0||!OperatingSystem.IsWindows()||
           !Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("仅在 E 盘隔离临时目录运行。");
        var root=Directory.CreateTempSubdirectory("Xuji-StorageSummary-").FullName;
        MediaEngine.RejectLinks(root);
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"模拟库")).FullName;
        InventoryChecks(root);
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        var paths=new MediaFolders(Folder("原片"),Folder("成片"));
        const string show="stardock",title="星港";
        const int mb=1048576,uid=618;
        var files=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        string FileAt(string root,string sub,int bytes){
            var path=Path.Combine(root,sub);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream=File.OpenWrite(path);
            stream.SetLength(bytes);
            files.Add(path,bytes);
            return path;
        }
        string Raw(string sub,int bytes)=>FileAt(paths.Download,sub,bytes);
        string Out(string sub,int bytes)=>FileAt(paths.Output,sub,bytes);
        var raw=Raw(@"星港\《星港》第1集.mp4",mb);
        Raw(@"《星港》第2集.mkv",mb+7);
        Raw(@"《星港》第2集.mp4",mb+8);
        Raw(@"《星港》第3集.mp4",mb-1);
        Raw(@"独立备份\《星港》第4集.mp4",mb);
        Raw(@".序集工作区\watch-downloads\BGM100-S1-E4\p0001.ts",82);
        Raw(@".序集工作区\watch-downloads\BGM100-S2-E5\p0001.ts",50);
        Out(@"星港\《星港》第1集.mp4",mb*2);
        string saved=Out(@"星港\已通过\618\第2集\通过.mp4",91);
        string part=Out(@"星港\投稿修订\618\第3集分P\0-分P-A\P001.mp4",40);
        Out(@"星港\投稿修订\618\第3集分P\0-分P-A\P002.mp4",43);
        Out(@"星港\投稿修订\618\第3集分P\0-分P-A\手动备份.mp4",47);
        string scratch=Out(@".序集工作区\审核修订\618\work.mp4",78);
        var manual=Out(@".序集工作区\审核修订\618\手动\work.mp4",89);
        Out(@".序集工作区\隐私目录\通知",8);
        Out(@".序集工作区\索引",6);
        var missing=Path.Combine(root,"missing.db");
        StorageSummary Read(long user=uid,string? path=null)=>StorageSummary.Measure(path??RuntimePaths.Database,user,paths,default);
        var summary=Read(uid,missing);
        Check(summary.Files==files.Count&&summary.Bytes==files.Values.Sum()&&summary.Titles==0&&
            summary.Unresolved>0&&!File.Exists(missing),"缺资料库仍显示总量，不创建、不推测归属");
        using(var db=new Store(RuntimePaths.Database)){
            db.UpsertLibraryShow(show,title,title,[],"72");
            db.SaveBangumiCalendar([new(100,title,title,3,2026)]);
            db.BindBangumi(show,100);
        }
        using(var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
            conn.Open();
            void Install(string sql,params string[] values){
                using var cmd=conn.CreateCommand();
                cmd.CommandText=sql;
                for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
                cmd.ExecuteNonQuery();
            }
            Install("""
                CREATE TABLE IF NOT EXISTS approved_renders(uid,season,ep,show,file,digest,tier,aid,cid);
                INSERT INTO approved_renders VALUES(618,72,2,'stardock',$0,'mock',1,1,1);
                CREATE TABLE IF NOT EXISTS native_part_library(uid,season,ep,show_id,folder,registration,approved,created);
                INSERT INTO native_part_library VALUES(618,72,3,'stardock',$1,'mock',0,5);
                CREATE TABLE IF NOT EXISTS native_reviews(seq,uid,season,ep,aid,record);
                INSERT INTO native_reviews VALUES(1,618,72,5,15,$2),(2,618,72,6,16,$3),(3,618,72,7,17,'{');
                """,saved,Path.GetDirectoryName(part)!,
                System.Text.Json.JsonSerializer.Serialize(new{Uid=uid,Collection=72,Episode=5,Output=scratch}),
                System.Text.Json.JsonSerializer.Serialize(new{Uid=uid,Collection=72,Episode=6,Output=manual}));
        }
        summary=Read();
        var known=summary.Slices.Where(s=>s.Id==show).ToArray();
        Check(summary.Titles==1&&summary.Files==files.Count&&summary.Bytes==files.Values.Sum()&&summary.Skipped==0,
            "按作品与按用途合计均等于去重总量");
        Check(known.Where(s=>s.Episode==1).Sum(s=>s.Bytes)==3*mb&&known.Count(s=>s.Episode==1)==2,
            "同一话的下载原片与普通出片分别保留");
        Check(known.Single(s=>s.Episode==2).Bytes==91,"同话多份原片均不选，已通过记录按账号归属");
        Check(known.Single(s=>s.Episode==3) is {Files:2,Bytes:83},"按登记目录汇总整组分 P，跳过手动备份与不完整原片");
        Check(known.Single(s=>s.Episode==4) is {Category:"下载工作区",Bytes:82},"下载缓存对齐条目、季度和集数");
        Check(known.Single(s=>s.Episode==5) is {Category:"审核修订",Bytes:78}&&summary.Unresolved>0,
            "坏记录不阻断其余审阅缓存，拒绝错季");
        Check(known.Length==6&&known.All(s=>s.Episode<6)&&summary.Slices.All(s=>!s.Category.Contains("隐私目录")),
            "手动材料不认领，不泄漏任意文件夹名");
        foreach(var id in new long[]{0,619}){
            var other=Read(id);
            Check(other.Bytes==summary.Bytes&&other.Slices.Where(s=>s.Id.Length!=0).Sum(s=>s.Bytes)==3*mb+82,
                $"账号 {id} 只计算公共资料对应的作品，不认领其他账号的私有记录");
        }
        var index=new StorageAttribution(uid,[new("show-a","甲",101,1,"73",[title]),new("show-b","乙",102,1,"74",[title])]);
        Check(index.Resolve(new(StorageArea.Download,raw,Path.GetFileName(raw),mb,false))==null,"别名冲突不强行选定作品");
        var fake=new StorageInventory([new(StorageArea.Download,raw,Path.GetFileName(raw),mb,true)],0,3);
        var shared=StorageSummary.Summarize(fake,index,default);
        Check(shared.Slices.Single() is {Name:StorageSummary.Shared,Id:""}&&shared.Duplicates==3,"共享分组与作品完全分离");
        bool cancelled=false;
        try{StorageSummary.Measure(RuntimePaths.Database,uid,paths,new(true));}
        catch(OperationCanceledException){cancelled=true;}
        Check(cancelled&&files.All(x=>new FileInfo(x.Key).Length==x.Value),"可取消，不触碰业务文件");
        Console.WriteLine($"TOTAL {count} checks passed");
    }
}
