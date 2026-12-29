namespace Xuji.Core;
public sealed partial class Store {
    // Paths in JSON can contain escaped Unicode, double-escaped separators and
    // nested serialized manifests. The producer's random ID survives all three.
    bool CacheTokenUsed(long uid,string file,long archivedAid=0){
        var key=Path.GetFileNameWithoutExtension(file).Split('-').Last();
        if(key.Length!=32||!Guid.TryParseExact(key,"N",out _)||!MigrationTable("native_reviews"))return true;
        var like="%"+key+"%";
        bool Found(string table,string filter,params object[] args){
            if(!MigrationTable(table))return false;
            using var query=Cmd("SELECT 1 FROM "+table+" WHERE "+filter+" LIMIT 1",args);
            return query.ExecuteScalar()!=null;
        }
        // The archived source receipt may itself name the replaced revision.
        // Its successor, all other accounts and active settings still win.
        return Found("native_reviews","NOT(uid=$0 AND aid=$1) AND record LIKE $2",uid,archivedAid,like)||
            Found("native_part_manifest","parts LIKE $0",like)||
            Found("native_series_resume_manifest","parts LIKE $0 AND expires>$1",like,DateTime.UtcNow.Ticks)||
            Found("native_part_library","registration LIKE $0",like)||
            Found("native_public_series_edit","confirmed=0 AND record LIKE $0",like)||
            Found("native_historical_edit","confirmed=0 AND record LIKE $0",like)||
            Found("native_historical_repost","confirmed=0 AND record LIKE $0",like)||
            Found("native_series_split_policy","recipe LIKE $0",like)||
            Found("native_episode_posting_mode","recipe LIKE $0",like)||
            Found("native_pending_series_split","recipe LIKE $0",like)||
            Found("native_series_split_backlog","review LIKE $0",like)||
            Found("native_held_episode_split","record LIKE $0",like)||
            Found("watch_play","receipt LIKE $0",like)||Found("asset_origin","source LIKE $0",like)||
            Found("feed_library","final_path LIKE $0",like)||
            Found("local_intake","source LIKE $0 OR local_file LIKE $0 OR tail LIKE $0 OR output LIKE $0",like)||
            Found("render_jobs","source LIKE $0 OR tail LIKE $0 OR output LIKE $0",like);
    }

    // CreatorCut writes this name only between starting FFmpeg and moving
    // a verified render to the name supplied by the revision operator.
    static bool AbandonedCut(FileInfo file,DateTime before){
        if(!file.Exists||file.CreationTimeUtc>before||file.LastWriteTimeUtc>before||
           file.Length<16||(file.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        var stem=Path.GetFileNameWithoutExtension(file.Name);
        return stem.StartsWith("xuji-cut-",StringComparison.Ordinal)&&
            Guid.TryParseExact(stem[9..],"N",out var id)&&id!=Guid.Empty&&file.Name==$"xuji-cut-{id:N}.mp4";
    }

    internal ReviewCacheSweep SweepInterruptedCuts(long uid,bool apply,CancellationToken ct,int limit=8){
        if(!OperatingSystem.IsWindows()||!MainLibrary||uid<=0||!MediaLibraryPaths.Enabled||
           !MigrationTable("native_reviews")||!MigrationTable("video_cover_boundaries"))return new(0,0,0,0);
        var folder=NativeReviewMedia.OutputFolder(uid);
        MediaEngine.RejectLinks(folder);
        if(!Directory.Exists(folder))return new(0,0,0,0);
        var before=DateTime.UtcNow.AddHours(-24);
        int count=0;
        long bytes=0;
        bool Available(string file){
            using var query=Cmd("SELECT 1 FROM video_cover_boundaries WHERE output=$0 COLLATE NOCASE LIMIT 1",file);
            var snapshot=ReviewCacheEvidence(uid);
            return snapshot.Ready&&query.ExecuteScalar()==null&&!IsReviewTail(file)&&!snapshot.Keep.Contains(file)&&!CacheTokenUsed(uid,file);
        }
        var header=new byte[12];
        foreach(var file in Directory.EnumerateFiles(folder,"xuji-cut-*.mp4",SearchOption.TopDirectoryOnly)){
            ct.ThrowIfCancellationRequested();
            if(count>=limit)break;
            try{
                MediaEngine.RejectLinks(file);
                if(!AbandonedCut(new FileInfo(file),before))continue;
                using var handle=OpenReviewCacheFile(file,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                if(handle.IsInvalid||!ReviewCacheHandleMatches(handle,file))continue;
                using var stream=new FileStream(handle,FileAccess.Read);
                stream.ReadExactly(header);
                if(!header.AsSpan(4,8).SequenceEqual("ftypisom"u8)||!Available(file))continue;
                long length=stream.Length;
                if(apply&&!Atomic(()=>{
                    ct.ThrowIfCancellationRequested();
                    return NativeReviewMedia.OutputFolder(uid)==folder&&ReviewCacheHandleMatches(handle,file)&&
                        AbandonedCut(new FileInfo(file),before)&&Available(file)&&
                        DisposeReviewCacheFile(handle,4,[1,0,0,0],4);
                }))continue;
                count++;
                bytes+=length;
            }catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
        }
        return new(count,bytes,0,0);
    }
    internal string LatestCacheSweep(){
        using var command=Cmd("SELECT at,detail FROM events WHERE kind='CACHE_SWEEP' ORDER BY id DESC LIMIT 1");
        using var reader=command.ExecuteReader();
        if(!reader.Read()||!DateTimeOffset.TryParse(reader.GetString(0),out var at))return "";
        return $"最近回收 · {at.LocalDateTime:MM-dd HH:mm}  {reader.GetString(1)}";
    }
}
