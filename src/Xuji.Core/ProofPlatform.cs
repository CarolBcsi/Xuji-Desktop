using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

public sealed record ProofBlock(long Offset,long Length,string Sha);

// Independent evidence, not a submission adapter. Neither Store nor Find may
// be used here: both can initialize a missing fixture or mutate its schema.
public static class ProofPlatform {
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] info);

    static InvalidDataException Invalid()=>new("本机模拟平台凭据不可读或结构异常，未确认受理。");
    static bool Present(string path){
        MediaEngine.RejectLinks(path);
        try{
            const FileAttributes forbidden=FileAttributes.Directory|FileAttributes.Device|
                FileAttributes.ReparsePoint|FileAttributes.Offline|(FileAttributes)0x440000;
            if((File.GetAttributes(path)&forbidden)!=0)throw Invalid();
            return true;
        }catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    static FileStream Pin(string path,FileShare share){
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,share);
        try{
            var info=new uint[13];
            if(!GetFileInformationByHandle(stream.SafeFileHandle,info)||info[10]!=1||(info[0]&0xE10)!=0)throw Invalid();
            return stream;
        }catch{stream.Dispose();throw;}
    }
    static T Query<T>(string database,string table,CancellationToken token,Func<SqliteCommand,T> select){
        token.ThrowIfCancellationRequested();
        try{
            if(string.IsNullOrWhiteSpace(database)||!Path.IsPathFullyQualified(database)||
               database[0] is '\\' or '/'||database.AsSpan(2).Contains(':'))throw Invalid();
            string full=Path.GetFullPath(database);
            if(full!=database.Replace('/','\\')||string.IsNullOrEmpty(Path.GetFileName(full))||
                new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw Invalid();
            MediaEngine.RejectLinks(full);
            string path=full+".simulated-platform.db";
            if(!Present(path))throw new FileNotFoundException();
            bool wal=Present(path+"-wal");
            if(Present(path+"-journal")||Present(path+"-shm")!=wal)throw Invalid();
            // An immutable reader cannot see a live WAL. Use it only for a
            // closed snapshot pinned against writers; otherwise require both
            // existing sidecars and let SQLite take a consistent read snapshot.
            using var main=Pin(path,wal?FileShare.ReadWrite:FileShare.Read);
            using var log=wal?Pin(path+"-wal",FileShare.ReadWrite):null;
            using var shared=wal?Pin(path+"-shm",FileShare.ReadWrite):null;
            if(main.Length<100||(!wal&&(Present(path+"-wal")||Present(path+"-shm")||Present(path+"-journal"))))throw Invalid();
            RuntimeHelpers.RunClassConstructor(typeof(Store).TypeHandle);
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=wal?path:new Uri(path).AbsoluteUri+"?immutable=1",
                Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=2
            }.ToString());
            db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY; BEGIN;";
            cmd.ExecuteNonQuery();
            cmd.CommandText="SELECT sql FROM main.sqlite_master WHERE type='table' AND name=$table";
            cmd.Parameters.AddWithValue("$table",table);
            if(cmd.ExecuteScalar() is not string sql||!sql.StartsWith("CREATE TABLE ",StringComparison.OrdinalIgnoreCase))
                throw Invalid();
            cmd.Parameters.Clear();
            token.ThrowIfCancellationRequested();
            var result=select(cmd);
            token.ThrowIfCancellationRequested();
            return result;
        }catch(FileNotFoundException){throw new FileNotFoundException("未找到本机模拟平台库，不能确认受理。");}
        catch(Exception e)when(e is IOException or SqliteException or InvalidOperationException or
            ArgumentException or UnauthorizedAccessException or NotSupportedException or OverflowException or FormatException){
            token.ThrowIfCancellationRequested();
            throw Invalid();
        }
    }
    public static OfflineReceipt[] Read(string database,string account,string attempt,CancellationToken token=default)=>
        Query(database,"fixture_receipts",token,cmd=>{
            if(string.IsNullOrWhiteSpace(account)||string.IsNullOrWhiteSpace(attempt)||
               account.Any(char.IsControl)||attempt.Any(char.IsControl))throw Invalid();
            cmd.CommandText="""
                SELECT id,account,attempt,completed FROM main.fixture_receipts
                WHERE account COLLATE BINARY=$account AND attempt COLLATE BINARY=$attempt LIMIT 2
                """;
            cmd.Parameters.AddWithValue("$account",account);
            cmd.Parameters.AddWithValue("$attempt",attempt);
            token.ThrowIfCancellationRequested();
            using var reader=cmd.ExecuteReader();
            var result=new List<OfflineReceipt>();
            while(reader.Read()){
                token.ThrowIfCancellationRequested();
                if(reader.GetValue(0) is not long id||id<=0||
                    reader.GetValue(1) as string!=account||reader.GetValue(2) as string!=attempt||
                    reader.GetValue(3) is not string stamp||
                    !DateTimeOffset.TryParseExact(stamp,"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time))
                    throw Invalid();
                long aid=checked(1000000L+id);
                result.Add(new(account,attempt,0,aid,"BV"+aid.ToString("D10",CultureInfo.InvariantCulture),time));
            }
            return result.ToArray();
        });
    public static ProofBlock[] Blocks(string database,string digest,CancellationToken token=default)=>
        Query(database,"fixture_blocks",token,cmd=>{
            if(string.IsNullOrWhiteSpace(digest)||digest.Any(char.IsControl))throw Invalid();
            cmd.CommandText="""
                SELECT offset_bytes,length,sha FROM main.fixture_blocks
                WHERE digest COLLATE BINARY=$digest ORDER BY offset_bytes LIMIT 65537
                """;
            cmd.Parameters.AddWithValue("$digest",digest);
            using var reader=cmd.ExecuteReader();
            var blocks=new List<ProofBlock>();
            while(reader.Read()){
                token.ThrowIfCancellationRequested();
                if(blocks.Count>=65536||reader.GetValue(0) is not long offset||offset<0||
                    reader.GetValue(1) is not long length||length<1||offset>long.MaxValue-length||
                    reader.GetValue(2) is not string sha||sha.Length!=64||!sha.All(char.IsAsciiHexDigit))throw Invalid();
                blocks.Add(new(offset,length,sha));
            }
            return blocks.ToArray();
        });
}
