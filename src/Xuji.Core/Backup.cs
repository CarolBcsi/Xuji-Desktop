using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record BackupFile(string Name,long Bytes,string Sha256,string Intent,long Generation,Dictionary<string,long> Tables);
public sealed record BackupResult(string Directory,DateTimeOffset Created,BackupFile[] Files);
public static class OfflineBackup {
    const string Main="offline.db",Aux=Main+".simulated-platform.db",Manifest="snapshot.json";
    static readonly JsonSerializerOptions Format=new(){WriteIndented=true};
    // Reuse the application's Windows SQLite provider without calling Store's
    // constructor: opening a broken or missing source must never initialize it.
    static OfflineBackup()=>RuntimeHelpers.RunClassConstructor(typeof(Store).TypeHandle);
    static string Local(string path){
        var full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("仅允许本机目录");
        MediaEngine.RejectLinks(full);
        return full;
    }
    static SqliteConnection Open(string file,SqliteOpenMode mode){
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Local(file),Pooling=false,Mode=mode,DefaultTimeout=3,Cache=SqliteCacheMode.Private
        }.ToString());
        try{
            db.Open();
            Exec(db,"PRAGMA trusted_schema=OFF");
            if(mode==SqliteOpenMode.ReadOnly)Exec(db,"PRAGMA query_only=ON");
            return db;
        }catch{db.Dispose();throw;}
    }
    static object? Exec(SqliteConnection db,string sql){
        using var c=db.CreateCommand();
        c.CommandText=sql;
        return c.ExecuteScalar();
    }
    static BackupFile Describe(SqliteConnection db,string name,bool hash){
        if(Exec(db,"PRAGMA integrity_check") as string!="ok"||Exec(db,"PRAGMA foreign_key_check")!=null)
            throw new InvalidDataException("SQLite 完整性或外键检查失败");
        if(Exec(db,"SELECT 1 FROM sqlite_master WHERE sql LIKE 'CREATE VIRTUAL TABLE%' LIMIT 1")!=null)
            throw new InvalidDataException("出现未支持的触发器或虚拟表，需人工检查");
        using(var triggers=db.CreateCommand()){
            triggers.CommandText="SELECT sql FROM sqlite_master WHERE type='trigger'";
            using var rows=triggers.ExecuteReader();
            while(rows.Read()){
                // Handle CRLF/LF from preview builds without accepting modified statements.
                var sql=rows.GetString(0).ReplaceLineEndings("\n").Replace("\n  UPDATE "," UPDATE ");
                if(!Store.ContinuityTriggers.Contains(sql,StringComparer.Ordinal)&&rows.GetString(0)!=Store.TrackingTrigger&&
                   !Store.WatchPriorityTriggers.Contains(rows.GetString(0).ReplaceLineEndings("\n"),StringComparer.Ordinal))
                    throw new InvalidDataException("发现非标准触发器，未执行恢复或写入");
            }
        }
        var names=new List<string>();
        using(var c=db.CreateCommand()){
            c.CommandText="SELECT name FROM sqlite_master WHERE type='table' AND name NOT GLOB 'sqlite_*' ORDER BY name";
            using var r=c.ExecuteReader();while(r.Read())names.Add(r.GetString(0));
        }
        if(!new[]{"shows","control","jobs","events","imports","import_reports"}.All(names.Contains))
            throw new InvalidDataException("非完整序集数据库，缺少基础表");
        var tables=names.ToDictionary(n=>n,n=>Convert.ToInt64(Exec(db,"SELECT COUNT(*) FROM \""+n.Replace("\"","\"\"")+"\"")));
        var intent=Exec(db,"SELECT intent FROM control WHERE id=1") as string;
        if(tables["control"]!=1||intent is not ("stopped" or "simulation")||
            Exec(db,"SELECT generation FROM control WHERE id=1") is not long generation||generation<0)
            throw new InvalidDataException("运行意图或停机代次异常");
        var path=db.DataSource;
        return new(name,new FileInfo(path).Length,hash?MediaEngine.Hash(path):"",intent,generation,tables);
    }
    public static BackupFile Inspect(string database){
        using var db=Open(database,SqliteOpenMode.ReadOnly);
        Exec(db,"BEGIN");
        return Describe(db,Path.GetFileName(database),false);
    }
    static BackupFile Frozen(string file){
        foreach(var suffix in new[]{"-wal","-shm","-journal"})
            if(File.Exists(file+suffix))throw new InvalidDataException("备份含活动日志，请勿直接使用备份库");
        using var db=Open(file,SqliteOpenMode.ReadOnly);
        return Describe(db,Path.GetFileName(file),true);
    }
    static bool SameRows(BackupFile a,BackupFile b)=>a.Tables.Count==b.Tables.Count&&a.Tables.All(x=>b.Tables.TryGetValue(x.Key,out var n)&&x.Value==n);

    public static string[] ListSnapshots(string root){
        root=Local(root);
        if(!Directory.Exists(root))return [];
        return Directory.EnumerateDirectories(root,"snapshot-*",SearchOption.TopDirectoryOnly)
            .Where(path=>!path.EndsWith(".partial",StringComparison.OrdinalIgnoreCase))
            .OrderDescending(StringComparer.Ordinal).Select(Local).ToArray();
    }
    public static BackupResult Verify(string folder){
        folder=Local(folder);
        var manifest=Local(Path.Combine(folder,Manifest));
        using var stream=File.OpenRead(manifest);
        if(stream.Length is <=0 or >1048576)throw new InvalidDataException("备份清单大小异常");
        var data=JsonSerializer.Deserialize<BackupResult>(stream);
        if(data?.Files is not {Length:1 or 2} files||files[0]?.Name!=Main||(files.Length==2&&files[1]?.Name!=Aux)||
            (files.Length==1&&File.Exists(Path.Combine(folder,Aux))))throw new InvalidDataException("备份清单不完整");
        foreach(var entry in files){
            var actual=Frozen(Local(Path.Combine(folder,entry.Name)));
            if(entry.Tables==null||entry.Bytes!=actual.Bytes||entry.Sha256!=actual.Sha256||entry.Intent!=actual.Intent||
                entry.Generation!=actual.Generation||!SameRows(entry,actual))throw new InvalidDataException("校验不一致："+entry.Name);
        }
        return data with{Directory=folder};
    }
    static BackupResult Publish(string root,string kind,long bytes,long reserve,Func<string,BackupFile[]> write){
        root=Local(root);
        var space=new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
        if(reserve<0||bytes<0||bytes>space||space-bytes<reserve)throw new IOException("磁盘空间不足，未执行写入");
        Directory.CreateDirectory(root);
        var nonce=Guid.NewGuid().ToString("N");
        // CreateNew never takes over an existing token. DeleteOnClose releases
        // only this open handle, including when the process terminates.
        using var guard=new FileStream(Path.Combine(root,".snapshot.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None,128,FileOptions.DeleteOnClose);
        guard.Write(System.Text.Encoding.ASCII.GetBytes(nonce));guard.Flush(true);
        // A rehearsal already has a unique parent. Avoid duplicating GUIDs and timestamps
        // below it: Windows' SQLite provider may reject otherwise-valid long paths.
        var final=Path.Combine(root,kind is "baseline" or "trial"?kind:kind+"-"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+nonce);
        var stage=final+".partial";
        Directory.CreateDirectory(stage);
        var result=new BackupResult(final,DateTimeOffset.UtcNow,write(stage));
        using(var manifest=new FileStream(Path.Combine(stage,Manifest),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(manifest,result,Format);manifest.Flush(true);
        }
        Verify(stage);
        Directory.Move(stage,final);
        return result;
    }
    static void Pin(SqliteConnection db){
        Exec(db,"BEGIN");
        Exec(db,"SELECT count(*) FROM sqlite_master");
    }
    static long ByteEstimate(SqliteConnection db)=>checked(Convert.ToInt64(Exec(db,"PRAGMA page_size"))*Convert.ToInt64(Exec(db,"PRAGMA page_count")));
    static BackupFile CopyPinned(SqliteConnection source,string dest){
        var before=Describe(source,Path.GetFileName(dest),false);
        using(var target=Open(dest,SqliteOpenMode.ReadWriteCreate)){
            source.BackupDatabase(target);
            if(Exec(target,"PRAGMA journal_mode=DELETE") as string!="delete")throw new IOException("无法固化备份日志");
        }
        var after=Frozen(dest);
        if(!SameRows(before,after)||before.Generation!=after.Generation||before.Intent!=after.Intent)
            throw new InvalidDataException("快照与源事务不一致");
        return after;
    }
    public static BackupResult Create(string database,string root,long reserve=8*1024*1024)=>CreateCore(database,root,reserve,false);
    internal static BackupResult CreateCore(string database,string root,long reserve,bool trial){
        database=Local(database);
        var partner=Local(database+".simulated-platform.db");
        using var main=Open(database,SqliteOpenMode.ReadOnly);
        using var observer=Open(database,SqliteOpenMode.ReadOnly);
        var before=Exec(observer,"PRAGMA data_version");
        Pin(main);
        using var auxiliary=File.Exists(partner)?Open(partner,SqliteOpenMode.ReadOnly):null;
        if(auxiliary!=null)Pin(auxiliary);
        // The main DB cannot have changed between pinning the two read
        // transactions. If it did, retry later rather than publish a mixed set.
        if(!Equals(before,Exec(observer,"PRAGMA data_version"))||(auxiliary==null&&File.Exists(partner)))
            throw new IOException("两库取样期间主库变化，请稍后重试");
        var required=checked(ByteEstimate(main)+(auxiliary==null?0:ByteEstimate(auxiliary)));
        return Publish(root,trial?"trial":"snapshot",required,reserve,dir=>{
            var first=CopyPinned(main,Path.Combine(dir,Main));
            return auxiliary==null?[first]:[first,CopyPinned(auxiliary,Path.Combine(dir,Aux))];
        });
    }
    public static BackupResult Restore(string snapshot,string root)=>RestoreCore(snapshot,root,false);
    internal static BackupResult RestoreCore(string snapshot,string root,bool baseline){
        var verified=Verify(snapshot);
        return Publish(root,baseline?"baseline":"isolated",verified.Files.Sum(f=>f.Bytes),8*1024*1024,dir=>{
            var results=new List<BackupFile>();
            foreach(var file in verified.Files){
                var dest=Path.Combine(dir,file.Name);
                File.Copy(Local(Path.Combine(verified.Directory,file.Name)),dest,false);
                if(MediaEngine.Hash(dest)!=file.Sha256)throw new InvalidDataException("复制过程中源快照变化");
                if(file.Name==Main){
                    using var isolated=Open(dest,SqliteOpenMode.ReadWrite);
                    Exec(isolated,"BEGIN IMMEDIATE; UPDATE control SET intent='stopped', generation=generation+1 WHERE id=1; UPDATE jobs SET state='paused' WHERE state='ready'; COMMIT");
                }
                var after=Frozen(dest);
                if(!SameRows(file,after)||file.Name==Main&&(after.Intent!="stopped"||after.Generation!=checked(file.Generation+1))||
                    file.Name==Aux&&after.Sha256!=file.Sha256)throw new InvalidDataException("恢复后计数、代次或模拟库摘要不匹配");
                results.Add(after);
            }
            return results.ToArray();
        });
    }
}
