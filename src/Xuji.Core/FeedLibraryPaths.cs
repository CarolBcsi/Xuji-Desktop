namespace Xuji.Core;

public sealed partial class Store {
    sealed record FeedFiles(string Cache,string Final);

    // Keep path ownership independent of the current preferences. Existing receipts and
    // pre-migration checkpoints keep their original directory, including after a restart.
    FeedFiles LocateFeed(string key,string show,int season,int episode,bool reserve=false){
        bool mirror=key.StartsWith("mirror-",StringComparison.Ordinal);
        FeedFiles Library(string folder,string title){
            if(!MainLibrary||Path.GetFullPath(folder)!=folder||MediaLibraryPaths.Title(title)!=title||
               title.Equals(".序集工作区",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("订阅下载目录登记无效。");
            var target=MediaLibraryPaths.EpisodePath(folder,title,episode);
            var cache=Path.Combine(folder,".序集工作区","feed-downloads",key);
            MediaEngine.RejectLinks(cache);
            return new(cache,mirror?Path.Combine(cache,"source.mp4"):target);
        }
        if(MigrationTable("feed_library")){
            using var q=Cmd("SELECT show_id,season,episode,folder,title,final_path FROM feed_library WHERE episode_key=$0",key);
            using var row=q.ExecuteReader();
            if(row.Read()){
                if(row.GetString(0)!=show||row.GetInt32(1)!=season||row.GetInt32(2)!=episode)
                    throw new InvalidDataException("订阅下载登记与作品或季集不符。");
                var files=Library(row.GetString(3),row.GetString(4));
                if(row.GetString(5)!=files.Final)throw new InvalidDataException("订阅原片位置与登记不符。");
                return files;
            }
        }
        string old=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db.DataSource))!,"feed-downloads",key);
        MediaEngine.RejectLinks(old);
        var legacy=new FeedFiles(old,Path.Combine(old,"source.mp4"));
        if(!MainLibrary||!MediaLibraryPaths.Enabled||Path.Exists(old))return legacy;
        if(MigrationTable("feed_receipt")){
            using var q=Cmd("SELECT 1 FROM feed_receipt WHERE episode_key=$0",key);
            if(q.ExecuteScalar()!=null)return legacy;
        }
        if(!reserve)return legacy;
        var owner=ShelfShow(show,season);
        string name=MediaLibraryPaths.Title(string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local);
        var download=MediaLibraryPaths.Read().Download;
        var fresh=Library(download,name);
        if(Path.Exists(fresh.Final)||Path.Exists(fresh.Cache))
            throw new IOException("同名原件或未登记的订阅缓存已存在，禁止覆盖。");
        Exec("""
            CREATE TABLE IF NOT EXISTS feed_library(
              episode_key TEXT PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
              folder TEXT NOT NULL,title TEXT NOT NULL,final_path TEXT NOT NULL UNIQUE COLLATE NOCASE)
            """);
        using(var check=Cmd("SELECT 1 FROM feed_library WHERE final_path=$0",fresh.Final))
            if(check.ExecuteScalar()!=null)throw new InvalidOperationException("其他订阅已占用该原片位置。");
        Exec("INSERT INTO feed_library VALUES($0,$1,$2,$3,$4,$5,$6)",key,show,season,episode,download,name,fresh.Final);
        return fresh;
    }
    FeedFiles LocateFeed(FeedDownloadRequest request)=>LocateFeed(EpisodeKey(request),request.Show,request.Season,request.Episode);
}
