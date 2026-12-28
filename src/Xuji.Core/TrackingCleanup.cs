using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Sole writer: the explicit tracking toggle, in the same transaction as
    // the permission change. Stopped, imported or unavailable shows aren't jobs.
    sealed record TrackingRelease(ShowRow Owner,int Subject,int Season,MediaFolders Folders,long Requested);
    bool TrackCleanupIntent(ShowRow next){
        if(!MainLibrary)return false;
        if(MigrationTable("tracking_cleanup"))
            Exec("DELETE FROM tracking_cleanup WHERE show=$0",next.Id);
        if(next.Tracking||!MediaLibraryPaths.Enabled||!OperatingSystem.IsWindows())return false;
        TrackingRelease release;
        try{
            if(BangumiFor(next.Id) is not (>0 and var subject)||
               BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||
               LocalOrdinal(next,entry) is not (>0 and var season))throw new InvalidDataException();
            var folders=MediaLibraryPaths.ReadForEdit();
            release=new(next,subject,season,folders,DateTime.UtcNow.Ticks);
        }catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException){
            Event("TRACKING_PROTECTED",next.Site+" · 作品绑定或目录不完整，已保留文件。");
            return false;
        }
        Exec("""
            CREATE TABLE IF NOT EXISTS tracking_cleanup(
                show TEXT PRIMARY KEY,token TEXT UNIQUE NOT NULL,request TEXT NOT NULL,
                due INTEGER NOT NULL,note TEXT NOT NULL,files INTEGER NOT NULL DEFAULT 0,
                bytes INTEGER NOT NULL DEFAULT 0)
            """);
        Exec("INSERT INTO tracking_cleanup(show,token,request,due,note) VALUES($0,$1,$2,0,'待核对')",
            next.Id,Guid.NewGuid().ToString("N"),JsonSerializer.Serialize(release));
        Event("TRACKING_CLEANUP",next.Site+" · 已关闭追踪，后台核对本地文件。");
        return true;
    }

    // A desktop can revoke tracking without starting the Worker. Use our own
    // connection and one per-database file lease across both processes.
    static readonly object trackingSchedule=new();
    static readonly SemaphoreSlim trackingWake=new(0,1);
    static bool trackingScheduled;
    static void WakeTrackingCleanup(){
        lock(trackingSchedule){
            if(trackingScheduled){
                if(trackingWake.CurrentCount==0)trackingWake.Release();
                return;
            }
            trackingScheduled=true;
        }
        _=Task.Run(async ()=>{
            while(true){
                bool pending=true;
                try{
                    await ProcessTrackingCleanupAsync(RuntimePaths.Database,CancellationToken.None).ConfigureAwait(false);
                    using var db=new Store(RuntimePaths.Database);
                    using var q=db.Cmd("SELECT 1 FROM tracking_cleanup WHERE due>=0 LIMIT 1");
                    pending=q.ExecuteScalar()!=null;
                }catch(Exception e)when(e is not OutOfMemoryException){
                    System.Diagnostics.Trace.TraceWarning("取消追踪清理稍后重试 · "+e.GetType().Name);
                }
                lock(trackingSchedule){
                    if(!pending&&trackingWake.CurrentCount==0){
                        trackingScheduled=false;
                        return;
                    }
                }
                await trackingWake.WaitAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            }
        });
    }

    public static async Task ProcessTrackingCleanupAsync(string path,CancellationToken ct){
        if(!OperatingSystem.IsWindows()||!string.Equals(Path.GetFullPath(path),Path.GetFullPath(RuntimePaths.Database),
            StringComparison.OrdinalIgnoreCase)||!File.Exists(path))return;
        using var work=new Store(path);
        if(!work.MigrationTable("tracking_cleanup"))return;
        using(var q=work.Cmd("SELECT 1 FROM tracking_cleanup WHERE due>=0 AND due<=$0 LIMIT 1",DateTime.UtcNow.Ticks))
            if(q.ExecuteScalar()==null)return;
        var lockfile=path+".tracking-cleanup";
        MediaEngine.RejectLinks(lockfile);
        using var lease=new FileStream(lockfile,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        while(!ct.IsCancellationRequested){
            string token,record;
            using(var q=work.Cmd("SELECT token,request FROM tracking_cleanup WHERE due>=0 AND due<=$0 ORDER BY due,rowid LIMIT 1",DateTime.UtcNow.Ticks))
            using(var r=q.ExecuteReader()){
                if(!r.Read())return;
                token=r.GetString(0);
                record=r.GetString(1);
            }
            TrackingRelease? plan=null;
            string result;
            bool retry=false;
            try{
                plan=JsonSerializer.Deserialize<TrackingRelease>(record,WatchJson)??throw new InvalidDataException();
                var outcome=await work.CleanTrackingFiles(token,plan,ct).ConfigureAwait(false);
                retry=outcome.Retry;
                result=outcome.Note;
            }catch(OperationCanceledException)when(ct.IsCancellationRequested){return;}
            catch(Exception e)when(e is not OutOfMemoryException){
                retry=e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException;
                result="凭据或文件暂不可用 · "+e.GetType().Name;
            }
            work.Atomic(()=>{
                using var q=work.Cmd("SELECT files,bytes,note FROM tracking_cleanup WHERE token=$0",token);
                using var r=q.ExecuteReader();
                if(!r.Read())return false;
                var detail=$"清理 {r.GetInt64(0)} 个文件，释放 {r.GetInt64(1):N0} 字节 · "+result+(retry?" · 1 分钟后复核":"");
                bool changed=r.GetString(2)!=detail;
                r.Close();
                work.Exec("UPDATE tracking_cleanup SET due=$0,note=$1 WHERE token=$2",
                    retry?DateTime.UtcNow.AddMinutes(1).Ticks:-1,detail,token);
                if(changed)work.Event("TRACKING_CLEANUP",(plan?.Owner.Site??"取消追踪")+" · "+detail);
                return true;
            });
        }
    }

    bool TrackingCurrent(string token,TrackingRelease release){
        var owner=release.Owner;
        using var q=Cmd("SELECT 1 FROM tracking_cleanup WHERE token=$0 AND show=$1 AND due>=0 AND request=$2",
            token,owner.Id,JsonSerializer.Serialize(release));
        if(q.ExecuteScalar()==null||owner.Tracking||owner.Upload||release.Requested<=0||release.Requested>DateTime.UtcNow.Ticks||
           !MediaLibraryPaths.Enabled||MediaLibraryPaths.Read()!=release.Folders||BangumiFor(owner.Id)!=release.Subject||
           BangumiEntries().SingleOrDefault(x=>x.Id==release.Subject) is not {} entry||
           release.Season<=0||LocalOrdinal(owner,entry)!=release.Season||IsShowRemoved(owner.Id))return false;
        var shows=Shows();
        if(shows.SingleOrDefault(x=>x.Id==owner.Id)!=owner)return false;
        string title=MediaLibraryPaths.Title(ManualName(owner));
        foreach(var other in shows.Where(x=>x.Id!=owner.Id)){
            if(owner.Season!=""&&owner.Season==other.Season)return false;
            var aliases=string.IsNullOrWhiteSpace(other.Aliases)?"{}":other.Aliases;
            if(new[]{other.Site,other.Local}.Concat(AliasNames(aliases)).Concat(AliasNames(aliases,"localAliases"))
                .Where(n=>!string.IsNullOrWhiteSpace(n)).Any(n=>string.Equals(MediaLibraryPaths.Title(n),title,
                    StringComparison.OrdinalIgnoreCase)))return false;
        }
        return true;
    }

    async Task<(bool Retry,string Note)> CleanTrackingFiles(string token,TrackingRelease release,CancellationToken ct){
        if(!TrackingCurrent(token,release))return (false,"追踪、季集绑定或目录已变化，或其他番共用该位置，保留文件");
        var episodes=new SortedSet<int>();
        if(MigrationTable("watch_play")){
            using var q=Cmd("SELECT episode FROM watch_play WHERE show=$0 AND season=$1",release.Owner.Id,release.Season);
            using var r=q.ExecuteReader();
            while(r.Read())episodes.Add(r.GetInt32(0));
        }
        if(MigrationTable("feed_library")){
            using var q=Cmd("SELECT episode FROM feed_library WHERE show_id=$0 AND season=$1",release.Owner.Id,release.Season);
            using var r=q.ExecuteReader();
            while(r.Read())episodes.Add(r.GetInt32(0));
        }
        if(long.TryParse(release.Owner.Season,out long collection)){
            void Add(string table,string owner){
                if(!MigrationTable(table))return;
                using var q=Cmd($"SELECT ep FROM {table} WHERE {owner}=$0 AND season=$1",release.Owner.Id,collection);
                using var r=q.ExecuteReader();
                while(r.Read())episodes.Add(r.GetInt32(0));
            }
            Add("native_part_library","show_id");
            Add("approved_renders","show");
        }
        var notes=new List<string>();
        bool retry=false;
        foreach(int ep in episodes){
            ct.ThrowIfCancellationRequested();
            if(!TrackingCurrent(token,release))return (false,"开关、目录或季集归属变化，停止清理");
            try{
                var target=TrackingTarget(release,ep);
                if(target==null)continue;
                if(TrackingBusy(release,target))throw new IOException();
                var result=await RemoveTrackingMedia(token,release,target,ct).ConfigureAwait(false);
                if(result!=null)notes.Add($"第 {ep} 话 · {result}");
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){
                retry=true;
                notes.Add($"第 {ep} 话 · 文件占用、任务运行或回执待核，暂缓清理");
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or JsonException){
                notes.Add($"第 {ep} 话 · 来源、文件或独占归属未核准，已保留");
            }
        }
        return (retry,notes.Count==0?episodes.Count>0?"已核对已登记媒体，其他文件保留":"未登记可清理的下载凭据，已保留文件":
            string.Join("。",notes.Take(4))+(notes.Count>4?$"。另有 {notes.Count-4} 集保留":""));
    }
}
