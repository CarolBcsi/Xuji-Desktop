using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Xuji.Core;

// Only the opt-in local receiver stages raw blocks. The upload simulator's
// fixture_blocks are receipt hashes, never recyclable bytes.
public record ChunkPlan(bool Enabled,int Minutes,long Revision,long Due,long Rounds){
    public string Next=>!Enabled?"已关闭":DateTimeOffset.FromUnixTimeMilliseconds(Due).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}
public record ChunkEntry(long Intake,string Token,string Identity,string Digest,long Bytes,long Complete,string Result,string Reason,long Released,string Path){
    public string Label=>$"接收 #{Intake} · {Result} · 源大小 {Bytes:N0} B · 分配减少 {Released:N0} B · {Reason}";
}

public sealed partial class Store {
    string ChunkFile(string name,long? intake=null){
        var root=Path.GetDirectoryName(db.DataSource)!;
        if(!Guid.TryParseExact(name,"N",out var key)||key.ToString("N")!=name||
            (db.DataSource!=RuntimePaths.Database&&!(Path.GetFileName(db.DataSource)=="offline.db"&&
             Path.GetFileName(root).StartsWith("xuji-chunks-",StringComparison.Ordinal)&&
             root.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetTempPath())+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("不是本机登记的分片库。");
        if(intake is {} id&&MigrationTable("intake_library")){
            using var q=Cmd("""
                SELECT i.show_id,i.season,i.episode,i.local_file,i.output
                FROM intake_library l LEFT JOIN local_intake i ON i.id=l.job WHERE l.job=$0
                """,id);
            using var row=q.ExecuteReader();
            if(row.Read()){
                if(row.IsDBNull(0)||IntakeRoot(id,row.GetString(0),row.GetInt32(1),row.GetInt32(2),
                    row.GetString(3),row.GetString(4)) is not {} frozen)throw new InvalidDataException("分片目录归属异常。");
                root=frozen;
            }
        }
        var path=Path.Combine(root,"intake-chunks",name+".sqlite");
        if(new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)throw new IOException("分片仅限本机磁盘。");
        MediaEngine.RejectLinks(path);
        return path;
    }
    public ChunkPlan ChunkSettings(){
        if(!MigrationTable("chunk_plan"))return new(false,360,0,0,0);
        using var q=Cmd("SELECT enabled,minutes,revision,due,rounds FROM chunk_plan WHERE id=1");
        using var r=q.ExecuteReader();
        if(!r.Read()||r.GetInt32(0) is not (0 or 1)||r.GetInt32(1) is <1 or >1440)throw new InvalidDataException("分片计划缺失或异常。");
        return new(r.GetBoolean(0),r.GetInt32(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4));
    }
    public void ConfigureChunkPlan(bool enabled,int minutes=360){
        if(minutes is <1 or >1440)throw new ArgumentOutOfRangeException(nameof(minutes));
        if(enabled)ChunkFile(Guid.NewGuid().ToString("N"));
        Atomic(()=>{
            Exec("""
              CREATE TABLE IF NOT EXISTS chunk_plan(id INTEGER PRIMARY KEY CHECK(id=1),enabled INTEGER NOT NULL,
                minutes INTEGER NOT NULL,revision INTEGER NOT NULL,due INTEGER NOT NULL,rounds INTEGER NOT NULL);
              CREATE TABLE IF NOT EXISTS intake_cache(job INTEGER PRIMARY KEY,token TEXT UNIQUE NOT NULL,
                identity TEXT NOT NULL,digest TEXT NOT NULL,bytes INTEGER NOT NULL,complete INTEGER NOT NULL DEFAULT 0,
                result TEXT NOT NULL DEFAULT '接收中',reason TEXT NOT NULL DEFAULT '尚未完整交接',released INTEGER NOT NULL DEFAULT 0);
              """);
            Exec("""
              INSERT INTO chunk_plan VALUES(1,$0,$1,1,$2,0)
              ON CONFLICT(id) DO UPDATE SET enabled=$0,minutes=$1,revision=revision+1,due=$2
              """,enabled,minutes,enabled?DateTimeOffset.UtcNow.AddMinutes(minutes).ToUnixTimeMilliseconds():0L);
            Event("CHUNK_PLAN",enabled?$"已授权本机接收分片，每 {minutes} 分钟复核":"已停止新增缓存及周期回收");return true;
        });
    }
    public List<ChunkEntry> ChunkEntries(){
        if(!MigrationTable("intake_cache"))return [];
        var entries=new List<ChunkEntry>();
        using var q=Cmd("SELECT job,token,identity,digest,bytes,complete,result,reason,released FROM intake_cache ORDER BY job DESC");
        using var r=q.ExecuteReader();
        while(r.Read()){
            var token=r.GetString(1);
            string path;
            try{path=ChunkFile(token,r.GetInt64(0));}
            catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException){path="";}
            entries.Add(new(r.GetInt64(0),token,r.GetString(2),r.GetString(3),r.GetInt64(4),r.GetInt64(5),
                path==""?"未知":r.GetString(6),path==""?"身份或路径异常，保留原件":r.GetString(7),r.GetInt64(8),path));
        }
        return entries;
    }
    ChunkCache? OpenIntakeCache(IntakeJob job,long generation){
        if(job.Local==job.Source)return null;
        var plan=ChunkSettings();
        if(!plan.Enabled)return null;
        var entry=ChunkEntries().SingleOrDefault(x=>x.Intake==job.Id);
        if(entry!=null){
            if(entry.Path==""||entry.Complete!=0||entry.Digest!=job.Digest||entry.Bytes!=job.Size)throw new InvalidDataException("分片与当前接收不符。");
            return new ChunkCache(entry,false);
        }
        var tag=Guid.NewGuid().ToString("N");
        var path=ChunkFile(tag,job.Id);
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<job.Size*2.1+32*1024*1024)
            throw new IOException("分片和成片空间不足。");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        entry=new(job.Id,tag,"",job.Digest,job.Size,0,"接收中","尚未完整交接",0,path);
        var cache=new ChunkCache(entry,true);
        try{
            Atomic(()=>{
                if(Control()!=("simulation",generation)||ChunkSettings().Revision!=plan.Revision)throw new OperationCanceledException();
                Exec("INSERT INTO intake_cache(job,token,identity,digest,bytes) VALUES($0,$1,$2,$3,$4)",job.Id,tag,cache.Identity,job.Digest,job.Size);
                return true;
            });
            return cache;
        }catch{cache.Dispose();throw;}
    }
    void CompleteIntakeCache(IntakeJob job){
        if(MigrationTable("intake_cache"))
            Exec("""
              UPDATE intake_cache SET complete=$1,result='待回收',reason='受管副本验片完成'
              WHERE job=$0 AND complete=0 AND digest=$2
              """,job.Id,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),job.Digest);
    }
    bool ChunkReference(ChunkEntry item,IntakeJob job){
        if(job.Local==job.Source||job.State!="ready"||job.Digest!=item.Digest||job.Size!=item.Bytes||job.RenderId<=0||
           !RenderJobs().Any(r=>r.Id==job.RenderId&&r.Source==job.Local&&r.SourceHash==item.Digest&&r.Show==job.Show))return true;
        if(!MigrationTable("leases"))return true;
        using var q=Cmd("SELECT 1 FROM leases WHERE resource=$0 AND expires<=$1 AND ("+ValidLease+")",
            "intake:"+item.Intake,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return q.ExecuteScalar()==null;
    }

    public bool RecycleChunks(DateTimeOffset now,CancellationToken ct,long? expectedGeneration=null){
        var control=Control();
        if(control.Intent!="simulation"||ct.IsCancellationRequested||expectedGeneration is {} g&&control.Generation!=g)return false;
        var plan=ChunkSettings();
        var stamp=now.ToUnixTimeMilliseconds();
        if(!plan.Enabled||plan.Due<=0||stamp<plan.Due)return false;
        using var owner=new Mutex(false,"Local\\"+RuntimePaths.Pipe(db.DataSource)+"-chunks");
        try{if(!owner.WaitOne(0))return false;}catch(AbandonedMutexException){}
        try{
            bool Active()=>!ct.IsCancellationRequested&&Control()==control&&ChunkSettings()==plan;
            if(!Active())return false;
            int count=0;
            foreach(var item in ChunkEntries().Where(x=>x.Complete>0&&x.Complete<=stamp&&x.Result is "待回收" or "保留")){
                if(!Active())return false;
                try{
                    var job=Intakes().SingleOrDefault(x=>x.Id==item.Intake);
                    if(job==null||ChunkReference(item,job))throw new InvalidDataException("接收状态、交接依据或活动租约未放行。");
                    if(IntakeRoot(job)==null)
                        throw new InvalidDataException("非受管接收副本。");
                    IntakePath(job.Local);
                    using var copy=File.OpenRead(job.Local);
                    if(copy.Length!=item.Bytes)throw new InvalidDataException("受管副本大小变化。");
                    using var cache=new ChunkCache(item,false);
                    var before=cache.Allocated;
                    var pending=cache.PrepareRelease(item,copy,Active);
                    Atomic(()=>{
                        if(!Active())throw new OperationCanceledException();
                        if(!Intakes().Contains(job)||ChunkReference(item,job)||!ChunkEntries().Contains(item))
                            throw new InvalidDataException("复核期间引用变化。");
                        cache.Commit();
                        // Only credit the reduction measured on this exact file,
                        // not payload length, volume free-space changes or moves.
                        var saved=pending?Math.Max(0,before-cache.Allocated):0;
                        var reason=pending?"完整分片与副本逐块一致，无活动引用":"此前已回收，缺少释放证据，不重复计量";
                        Exec("UPDATE intake_cache SET result='已回收',reason=$1,released=$2 WHERE job=$0",job.Id,reason,saved);
                        Event("CHUNK_RELEASE",$"接收 #{job.Id} · 分配减少 {saved} B · {reason}");
                        return true;
                    });
                    count++;
                }catch(OperationCanceledException){return false;}
                catch(Exception e)when(e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or SqliteException or System.ComponentModel.Win32Exception){
                    Atomic(()=>{
                        if(!Active())return false;
                        var reason=e is InvalidDataException?e.Message:"缓存不可用或被占用，保留现场 · "+e.GetType().Name;
                        Exec("UPDATE intake_cache SET result='保留',reason=$1 WHERE job=$0 AND result<>'已回收'",item.Intake,reason);
                        return true;
                    });
                }
            }
            return Atomic(()=>{
                if(!Active())return false;
                Exec("UPDATE chunk_plan SET rounds=rounds+1,due=$0",now.AddMinutes(plan.Minutes).ToUnixTimeMilliseconds());
                Event("CHUNK_SWEEP",$"本轮回收 {count} 份接收缓存");return true;
            });
        }finally{owner.ReleaseMutex();}
    }
}

// One short-lived owned SQLite store per intake. No file is unlinked, and
// no SQL ever deletes rows in a caller-selected database.
sealed class ChunkCache:IDisposable {
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,[Out] uint[] info);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,[Out] byte[] info,uint size);
    readonly FileStream pin;
    readonly SqliteConnection cache;
    public string Identity {get;}
    public long Allocated{
        get{
            var bytes=new byte[24];
            if(!GetFileInformationByHandleEx(pin.SafeFileHandle,1,bytes,24))
                throw new IOException("无法确认分配量。");
            return BitConverter.ToInt64(bytes);
        }
    }
    const string Header="CREATE TABLE owner(nonce TEXT PRIMARY KEY,job INTEGER,digest TEXT,total INTEGER,finished INTEGER)";
    const string Blocks="CREATE TABLE packets(pos INTEGER PRIMARY KEY,digest TEXT NOT NULL,payload BLOB NOT NULL)";
    SqliteCommand Query(string sql,params object[] args){
        var c=cache.CreateCommand();c.CommandText=sql;
        for(int i=0;i<args.Length;i++)c.Parameters.AddWithValue("$"+i,args[i]);return c;
    }
    object? Scalar(string sql,params object[] args){using var c=Query(sql,args);return c.ExecuteScalar();}
    void Run(string sql,params object[] args){using var c=Query(sql,args);c.ExecuteNonQuery();}
    public ChunkCache(ChunkEntry entry,bool create){
        var path=entry.Path;
        MediaEngine.RejectLinks(path);
        foreach(var suffix in new[]{"-journal","-wal","-shm"})
            if(Path.Exists(path+suffix))throw new InvalidDataException("发现未知日志，保留缓存。");
        pin=new FileStream(path,create?FileMode.CreateNew:FileMode.Open,create?FileAccess.ReadWrite:FileAccess.Read,FileShare.ReadWrite);
        cache=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,Mode=SqliteOpenMode.ReadWrite,DefaultTimeout=1}.ToString());
        try{
            var info=new uint[13];
            if(!GetFileInformationByHandle(pin.SafeFileHandle,info)||info[10]!=1||(info[0]&0xE10)!=0)
                throw new InvalidDataException("非独占普通缓存文件。");
            Identity=$"{info[7]:X8}-{info[11]:X8}{info[12]:X8}-{info[2]:X8}{info[1]:X8}";
            if(!create&&(entry.Identity!=Identity||pin.Length<100))throw new InvalidDataException("缓存文件身份变化。");
            cache.Open();
            Run("PRAGMA trusted_schema=OFF;PRAGMA journal_mode=DELETE;PRAGMA synchronous=FULL;");
            if(create){
                Run($"PRAGMA auto_vacuum=FULL;{Header};{Blocks};");
                Run("INSERT INTO owner VALUES($0,$1,$2,$3,0)",entry.Token,entry.Intake,entry.Digest,entry.Bytes);
            }
            if(Scalar("PRAGMA auto_vacuum") is not 1L||Scalar("SELECT count(*) FROM sqlite_master") is not 3L||
               Scalar("SELECT count(*) FROM sqlite_master WHERE sql IN ($0,$1)",Header,Blocks) is not 2L||
               Scalar("SELECT count(*) FROM owner") is not 1L||
               Scalar("SELECT 1 FROM owner WHERE nonce=$0 AND job=$1 AND digest=$2 AND total=$3 AND finished IN (0,1)",
                   entry.Token,entry.Intake,entry.Digest,entry.Bytes) is not 1L)
                throw new InvalidDataException("分片登记或结构不符。");
        }catch{Dispose();throw;}
    }
    public byte[] Stage(long offset,byte[] buffer,int n,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var data=n==buffer.Length?buffer:buffer[..n];
        var hash=Convert.ToHexString(SHA256.HashData(data));
        Run("INSERT OR IGNORE INTO packets SELECT $0,$1,$2 FROM owner WHERE finished=0",offset,hash,data);
        if(Scalar("SELECT payload FROM packets WHERE pos=$0 AND digest=$1",offset,hash) is not byte[] block||
            !block.AsSpan().SequenceEqual(data))throw new InvalidDataException("已存分片与来源不一致。");
        return block;
    }
    public bool PrepareRelease(ChunkEntry entry,FileStream copy,Func<bool> active){
        Run("BEGIN IMMEDIATE");
        if(Scalar("SELECT finished FROM owner") is 1L){
            if(Scalar("SELECT count(*) FROM packets") is not 0L)throw new InvalidDataException("已完成标记冲突。");
            return false;
        }
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[1024*1024];
        using(var q=Query("SELECT pos,digest,length(payload),substr(payload,1,1048576) FROM packets ORDER BY pos"))
        using(var r=q.ExecuteReader()){
            while(r.Read()){
                if(!active())throw new OperationCanceledException();
                var n=(int)Math.Min(buffer.Length,copy.Length-copy.Position);
                if(n<=0||r.GetInt64(0)!=copy.Position||r.GetInt64(2)!=n)throw new InvalidDataException("分片不连续或长度错误。");
                copy.ReadExactly(buffer.AsSpan(0,n));
                if(r.GetValue(3) is not byte[] data||!data.AsSpan().SequenceEqual(buffer.AsSpan(0,n))||
                    r.GetString(1)!=Convert.ToHexString(SHA256.HashData(data)))throw new InvalidDataException("分片与副本不一致。");
                hash.AppendData(data);
            }
        }
        if(copy.Position!=entry.Bytes||Convert.ToHexString(hash.GetHashAndReset())!=entry.Digest)
            throw new InvalidDataException("完整指纹复核未通过。");
        if(!active())throw new OperationCanceledException();
        // On-disk rollback journal avoids holding an entire movie in RAM.
        // A surviving journal is treated as an unknown state, never discarded.
        Run("DELETE FROM packets;UPDATE owner SET finished=1;");
        return true;
    }
    public void Commit()=>Run("COMMIT");
    public void Dispose(){try{cache.Dispose();}finally{pin.Dispose();}}
}
