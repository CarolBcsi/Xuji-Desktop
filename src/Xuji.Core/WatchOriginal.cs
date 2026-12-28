namespace Xuji.Core;

public sealed partial class Store {
    // Local acquisition only. A public archive is not a missing first
    // submission. Keep its identity through the final atomic move.
    sealed record WatchOriginal(long Uid,long Collection,long Aid,string Bvid,string? Digest);
    bool ExistingWatchPost(ShowRow owner,int episode){
        if(!long.TryParse(owner.Season,out var collection)||collection<=0||!MigrationTable("native_posts"))return false;
        using var q=Cmd("SELECT 1 FROM native_posts WHERE season=$0 AND ep=$1 LIMIT 1",collection,episode);
        return q.ExecuteScalar()!=null;
    }
    WatchOriginal? OriginalForReview(ShowRow owner,int subject,int season,int episode){
        if(!MainLibrary||!MediaLibraryPaths.Enabled||!owner.Upload||!owner.Download||!owner.Tracking||
           !long.TryParse(owner.Season,out long collection)||collection<=0||
           CurrentPublicIndex() is not {} index||BangumiFor(owner.Id)!=subject||ShelfShow(owner.Id,season)!=owner||
           index.Directory.Seasons.SingleOrDefault(g=>g.Id==collection) is not {State:0} group)return null;
        var uid=index.Uid;
        if(RequiresPublicSeriesOriginal(owner.Id,subject,season,episode)){
            var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,index.Directory));
            var schedule=new NativeLibraryQueue.ScheduleIndex(index.Directory,[]);
            if(index.Directory.Videos.Where(v=>v.State==0&&group.Members.Contains(v.Aid)&&
                ExistingOrder.Episode(v.Title)==episode&&schedule.MatchesHistory(this,owner,group,names,v,episode))
                .ToArray() is [var original])return new(uid,collection,original.Aid,original.Bvid,null);
        }
        if(NativePosts(uid).SingleOrDefault(p=>p.Collection==collection&&p.Episode==episode) is not {Aid:>0} post||
           index.Directory.Videos.SingleOrDefault(v=>v.Aid==post.Aid) is not {State:0 or -2} video||
           video.Bvid!=post.Bvid||video.Title!=post.Title||NativeReview.SubmissionForbidden(video.Reason)||
           NativeReviews(uid).Where(r=>ReceiptIdentityMatches(post,r)).ToArray() is not [{PendingEdit:null} row]||
           !NativeAutoSlot.Preview(this,uid).Contains((owner.Id,subject,owner.Season))||
           ManualUploadQueue(uid).Any(q=>q.Removed&&q.Collection==owner.Season&&q.Episode==episode))return null;
        bool convert=video.State==0&&group.Members.Contains(video.Aid)&&row.Action==NativeReview.Public&&
            row.Split==null&&row.SeriesRound==null&&PartMembershipManifest(post)==null&&
            ActiveSeriesSplit(uid,owner.Id,subject,collection)!=null;
        if(!convert&&!(row.CanEdit&&row.Output==""&&row.Digest==""))return null;
        var paths=MediaLibraryPaths.Read();
        string name=ManualName(owner);
        string raw=MediaLibraryPaths.EpisodePath(paths.Download,name,episode);
        string output=MediaLibraryPaths.EpisodePath(paths.Output,name,episode);
        var evidence=LocalEpisodeRender.BeforeSourceChange(raw,output);
        var digest=row.SeriesRound?.SourceHash??row.Input?.Digest??evidence?.SourceHash??
            ReadWatch(owner.Id,season,episode)?.Digest;
        return digest is {Length:64}&&digest.All(char.IsAsciiHexDigit)&&
            (evidence==null||evidence.SourceHash==digest)?new(uid,collection,post.Aid,post.Bvid,digest):null;
    }
    static void CheckWatchSpace(string path,long expected=0){
        var disk=new DriveInfo(Path.GetPathRoot(path)!);
        if(disk.AvailableFreeSpace-32L*1024*1024<expected)
            throw new IOException("下载目录可用空间不足，已暂停本集，保留现有文件。");
    }
}
