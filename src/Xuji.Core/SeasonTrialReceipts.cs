using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

// Display only. Never expose trial posts, digests, or a database path to publishing code.
internal static class SeasonTrialReceipts {
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle file,[Out] uint[] info);

    internal static NativeReceiptView[] Read(long uid,CreatorDirectory? directory){
        if(uid<=0)return [];
        var list=new List<NativeReceiptView>();
        string home=RuntimePaths.TestDirectory??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji");
        foreach(bool legacy in new[]{true,false})try{
            if(!legacy&&!MediaLibraryPaths.Enabled)continue;
            string root=legacy?Path.Combine(home,"SeasonTrials"):MediaLibraryPaths.TrialsOnMediaDisk;
            if(!Path.IsPathFullyQualified(root)||root.StartsWith(@"\\")||!Directory.Exists(root)||
                new DriveInfo(Path.GetPathRoot(root)!).DriveType!=DriveType.Fixed)continue;
            MediaEngine.RejectLinks(root);
            foreach(string folder in Directory.EnumerateDirectories(root,"BGM*",SearchOption.TopDirectoryOnly)){
                var name=Path.GetFileName(folder);
                if(!name.StartsWith("BGM",StringComparison.Ordinal)||name.Length is <4 or >13||name[3]=='0'||
                   !int.TryParse(name.AsSpan(3),NumberStyles.None,CultureInfo.InvariantCulture,out int id)||id<1)continue;
                try{
                    MediaEngine.RejectLinks(folder);
                    list.AddRange(ReadClosed(Path.Combine(folder,"offline.db"),name,uid,directory));
                }catch(Exception e)when(Unreadable(e)){ /* Skip this trial only. */ }
            }
        }catch(Exception e)when(Unreadable(e)){ /* The normal journal is independent. */ }
        return list.Distinct().OrderByDescending(x=>x.Updated).ToArray();
    }
    static bool Unreadable(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException
        or SqliteException or ArgumentException or InvalidOperationException or InvalidCastException or NotSupportedException
        or OverflowException or FormatException or System.Security.SecurityException;

    static List<NativeReceiptView> ReadClosed(string path,string label,long uid,CreatorDirectory? directory){
        MediaEngine.RejectLinks(path);
        if(!File.Exists(path)||(File.GetAttributes(path)&(FileAttributes.Offline|FileAttributes.Device|FileAttributes.ReparsePoint))!=0)return [];
        // Never open Store on a trial. Pin a closed snapshot and skip live WALs instead
        // of opening them as immutable or letting SQLite create shared memory files.
        using var pin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        var info=new uint[13];
        if(!GetFileInformationByHandle(pin.SafeFileHandle,info)||info[10]!=1||pin.Length<100||
            new[]{"-wal","-shm","-journal",".write-hold"}.Any(s=>Path.Exists(path+s)))return [];
        RuntimeHelpers.RunClassConstructor(typeof(Store).TypeHandle);
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=new Uri(path).AbsoluteUri+"?immutable=1",Mode=SqliteOpenMode.ReadOnly,
            Cache=SqliteCacheMode.Private,Pooling=false,DefaultTimeout=1
        }.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; PRAGMA temp_store=MEMORY;";
        cmd.ExecuteNonQuery();
        cmd.CommandText="SELECT sql FROM main.sqlite_master WHERE name='native_posts' AND type='table'";
        if(cmd.ExecuteScalar() is not string sql||!sql.StartsWith("CREATE TABLE ",StringComparison.OrdinalIgnoreCase))return [];
        cmd.CommandText="""
            SELECT season,ep,title,aid,bvid,stage,updated FROM main.native_posts
            WHERE uid=$uid AND typeof(uid)='integer' AND typeof(season)='integer' AND typeof(ep)='integer'
              AND typeof(aid)='integer' AND length(title) BETWEEN 1 AND 1024 AND length(stage) BETWEEN 1 AND 64
              AND length(bvid)<=64 AND length(updated)<=64
            LIMIT 1000
            """;
        cmd.Parameters.AddWithValue("$uid",uid);
        using var rows=cmd.ExecuteReader();
        var result=new List<NativeReceiptView>();
        while(rows.Read()){
            long season=rows.GetInt64(0),ep=rows.GetInt64(1),aid=rows.GetInt64(3);
            string title=rows.GetString(2),bv=rows.GetString(4),stage=rows.GetString(5);
            if(season<=0||ep is <1 or >int.MaxValue||aid<0||title.Any(char.IsControl)||bv.Any(char.IsControl)||
               stage.Any(char.IsControl)||!DateTimeOffset.TryParseExact(rows.GetString(6),"O",CultureInfo.InvariantCulture,
                   DateTimeStyles.None,out var updated))continue;
            var display=new NativePost(uid,season,(int)ep,title,"",aid,bv,stage,updated);
            var view=NativeReceiptView.From(display,directory);
            if(aid>0&&(string.IsNullOrWhiteSpace(bv)||directory!=null&&
               (directory.Videos.Count(x=>x.Aid==aid||x.Bvid==bv)>1||
                directory.Videos.Any(x=>x.Bvid==bv&&x.Aid!=aid))))
                view=view with{Online="身份待核",Message=""};
            result.Add(view with{Title="『单番实测』"+title,Message=$"{label} · 只读"+(view.Message==""?"":" · "+view.Message)});
        }
        return result;
    }
}
