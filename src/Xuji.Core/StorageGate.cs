using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed partial class Store {
    const long WriteReserve=8L*1024*1024;
    static readonly ConcurrentDictionary<string,string> Faults=new(StringComparer.OrdinalIgnoreCase);
    const string HoldSuffix=".write-hold";

    static object? Raw(SqliteConnection connection,string sql){
        using var c=connection.CreateCommand();
        c.CommandText=sql;
        return c.ExecuteScalar();
    }

    static void ValidateControl(SqliteConnection connection){
        if(Raw(connection,"""
            SELECT count(*)=1 AND min(typeof(id)='integer' AND id=1 AND intent IN ('stopped','simulation')
              AND typeof(generation)='integer' AND generation>=0 AND generation<9223372036854775807)
            FROM control
            """) is not 1L)
            throw new InvalidDataException("运行意图或停机代次损坏。已阻止写入，不重建控制行。");
    }

    static void ValidateExisting(SqliteConnection connection,bool pooled=false){
        Raw(connection,"PRAGMA trusted_schema=OFF");
        // The desktop and parallel Worker loops retain separate SQLite page caches
        // in their connection pools. Set a per-connection target before quick_check.
        // This does not persist to the database or limit a transaction's dirty pages.
        if(pooled)Raw(connection,"PRAGMA main.cache_size=-512");
        if(Raw(connection,"""
            SELECT count(*) FROM sqlite_master WHERE type='table'
            AND name IN ('control','jobs','shows','events','imports','import_reports')
            """) is not 6L)
            throw new InvalidDataException("非完整序集库，已阻止写入，不自动补表。");
        ValidateControl(connection);
        if(Raw(connection,"PRAGMA quick_check(1)") as string!="ok")
            throw new InvalidDataException("数据库页损坏，请先检查备份。");
    }

    static void WriteSpace(string path){
        if(Faults.TryGetValue(path,out var problem))
            throw new IOException("存储异常，写入已暂停。"+problem+" 请保留现场并校验备份。");
        if(Path.Exists(path+HoldSuffix))
            throw new IOException("写入保护标记待核实。请保留主库、日志和 .write-hold，先检查备份。");
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<WriteReserve)
            throw new IOException("可用空间不足 8 MiB，已阻止数据库写入。");
    }

    static void RecordStorageFault(string path,string reason){
        if(!Faults.TryAdd(path,reason))return;
        // Never replace an unknown marker, even when it is empty. On a completely
        // full disk creation can fail: the process latch and space check still apply.
        try{
            using var stream=new FileStream(path+HoldSuffix,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
            stream.Write(System.Text.Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} · {reason}"));
            stream.Flush(true);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
    }

    internal Store(string path,bool pooling){db=OpenStore(path,pooling);}
    // Compare only on this connection. Another connection (including a
    // Worker writing to WAL) invalidates previously displayed snapshots.
    public long DisplayRevision()=>(long)Raw(db,"PRAGMA main.data_version")!;
    internal void FreezeTrial(){
        if(Raw(db,"PRAGMA journal_mode=DELETE") as string!="delete")
            throw new IOException("试开分支无法固化，保留临时目录。");
    }
    static SqliteConnection OpenStore(string path,bool pooling=true){
        path=Path.GetFullPath(path);
        MediaEngine.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if(!File.Exists(path)){
            WriteSpace(path);
            // Publish a complete initial database without ever adopting a file
            // another process created while we were preparing the first launch.
            if(new[]{"-wal","-shm","-journal",".simulated-platform.db"}.Any(x=>Path.Exists(path+x))&&!File.Exists(path))
                throw new InvalidDataException("缺少主库但发现旧日志或关联库，须核实，未初始化。");
            if(!File.Exists(path)){
                // WinSQLite appends its own journal suffix. A simulator beside
                // a long profile can fit even when "<db>.<guid>.partial-journal"
                // does not. Keep the staging file on this volume, independent
                // of the database basename, and reserve it without overwriting.
                var temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid().ToString("N")+".partial");
                using(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}

                using(var init=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=temp,Pooling=false}.ToString())){
                    init.Open();
                    Raw(init,"PRAGMA synchronous=FULL; BEGIN IMMEDIATE; "+InitialSchema+" COMMIT;");
                    ValidateExisting(init);
                    // Initialise WAL before publication so concurrent openers need
                    // no DELETE-to-WAL mode change against each other's readers.
                    if(Raw(init,"PRAGMA journal_mode=WAL") as string!="wal")
                        throw new IOException("新库无法启用 WAL，已保留临时件。");
                }
                try{File.Move(temp,path,false);}
                catch(IOException)when(File.Exists(path)){File.Delete(temp);}
            }
        }
        WriteSpace(path);
        using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
            Span<byte> signature=stackalloc byte[16];
            if(file.Length<100||file.Read(signature)!=signature.Length||!signature.SequenceEqual("SQLite format 3\0"u8))
                throw new InvalidDataException("数据库为空、截断或文件头异常，已阻止初始化。请保留原件并核对备份。");
        }
        var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=pooling,DefaultTimeout=5}.ToString());
        try{
            connection.Open();
            ValidateExisting(connection,pooling);
            WriteSpace(path);
            if(Raw(connection,"PRAGMA journal_mode=WAL") as string!="wal")
                throw new IOException("未能启用 WAL，已阻止写入。");
            Raw(connection,"PRAGMA synchronous=FULL");
            return connection;
        }catch{SqliteConnection.ClearPool(connection);connection.Dispose();throw;}
    }

    // Route both Exec and direct parameterized commands through the same gate.
    // ROLLBACK must be possible even after a fatal error or external hold.
    sealed class StoreCommand(SqliteConnection connection,SqliteCommand command):IDisposable {
        T Run<T>(Func<T> execute){
            var sql=command.CommandText.AsSpan().TrimStart();
            var path=connection.DataSource;
            try{
                if(!sql.StartsWith("SELECT ",StringComparison.OrdinalIgnoreCase)&&!sql.StartsWith("ROLLBACK")
                    &&!sql.StartsWith("SAVEPOINT ")&&!sql.StartsWith("RELEASE ")&&!sql.StartsWith("PRAGMA table_info")&&!sql.SequenceEqual("BEGIN")){
                    // Check direct writes and both transaction boundaries. Inner
                    // writes cannot publish before the guarded commit.
                    if(SQLitePCL.raw.sqlite3_get_autocommit(connection.Handle!)!=0||sql.SequenceEqual("COMMIT")){
                        WriteSpace(path);
                        ValidateControl(connection);
                    }else if(Faults.ContainsKey(path))WriteSpace(path);
                }
                return execute();
            }catch(SqliteException ex)when(ex.SqliteErrorCode is 8 or 10 or 11 or 13 or 14 or 26){
                RecordStorageFault(path,"SQLite "+ex.SqliteErrorCode);
                throw;
            }
        }
        public SqliteDataReader ExecuteReader()=>Run(command.ExecuteReader);
        public object? ExecuteScalar()=>Run(command.ExecuteScalar);
        public int ExecuteNonQuery()=>Run(command.ExecuteNonQuery);
        public void Dispose()=>command.Dispose();
    }

    public static string StorageReport(string file){
        var path=Path.GetFullPath(file);
        MediaEngine.RejectLinks(path);
        var result=OfflineBackup.Inspect(path);
        using var read=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        read.Open();
        var bad=result.Tables.ContainsKey("leases")?Raw(read,"SELECT count(*) FROM leases WHERE NOT ("+ValidLease+")"):0L;
        var state="写入保护未触发";
        try{WriteSpace(path);}catch(IOException ex){state=ex.Message;}
        return $"{state}\n异常租约：{bad} 条。只读检查，不释放任何锁。存在异常请保留原库、临时件及日志，优先核验快照并隔离恢复。";
    }
}

