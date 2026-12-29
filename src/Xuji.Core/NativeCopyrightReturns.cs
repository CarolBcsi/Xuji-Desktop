namespace Xuji.Core;

// This is a routing decision for other eligible episodes. A rejected file
// never gets permission to publish from an aggregate or a mode change.
public sealed partial class Store {
    internal static bool ExplicitCopyrightReturn(int state,string? reason){
        if(state!=-2||string.IsNullOrWhiteSpace(reason)||!NativeTrafficEdit.ReturnLabel(state,reason)||
           NativeReview.SexualReason(reason)||NativeTrafficEdit.StillProcessing(reason)||
           reason.Contains("已删除")||reason.Contains("锁定")||reason.Contains("验证")||
           reason.Contains("账号")||reason.Contains("登录")||reason.Contains("限流")||
           reason.Contains("额度")||reason.Contains("操作频繁"))return false;
        string[] negative=["无版权","无侵权","没有版权问题","不涉及","不涉嫌","不存在","并非","未发现",
            "已解除","已撤销","申诉通过","撤回投诉","请注意版权","请确认版权","版权类型","版权声明"];
        if(negative.Any(reason.Contains))return false;
        string[] explicitReasons=["版权原因","因版权","版权限制","版权受限","涉及版权问题","涉嫌版权",
            "版权问题","侵犯版权","侵犯著作权","版权争议","版权方投诉","著作权侵权","版权侵权",
            "版权归属争议","未经版权方授权","未经著作权人授权","版权保护内容"];
        return explicitReasons.Any(reason.Contains)||
            NativeReview.RightsComplaint(reason)&&(reason.Contains("版权")||reason.Contains("著作权"));
    }

    // A receipt is scoped to one current binding and one episode. Replacement
    // AIDs and repeated observations of a detail never multiply its weight.
    internal int[] CopyrightEpisodes(long uid,string show,int subject,int ordinal,long collection){
        if(!MigrationTable("native_copyright_returns"))return [];
        using var q=Cmd("""
            SELECT ep FROM native_copyright_returns WHERE uid=$0 AND show_id=$1 AND subject=$2 AND ordinal=$3
            AND season=$4 AND counted=1 ORDER BY ep
            """,uid,show,subject,ordinal,collection);
        using var reader=q.ExecuteReader();
        List<int> result=[];
        while(reader.Read())result.Add(reader.GetInt32(0));
        return result.ToArray();
    }

    void ClearCopyrightCount(long uid,string show,int subject,long collection){
        if(MigrationTable("native_copyright_returns"))
            Exec("UPDATE native_copyright_returns SET counted=0 WHERE uid=$0 AND show_id=$1 AND subject=$2 AND season=$3",
                uid,show,subject,collection);
    }

    bool SaveCopyrightReturn(NativePost post,NativeReview current,CreatorDirectory directory,DirectoryVideo video,DateTimeOffset checkedAt){
        if(current.PendingEdit!=null||current.Action==NativeReview.SexualHold||current.WebOrigin!=null||
           current.RemovedSource!=null||current.Edit!=null||current.Uid<=0||current.Episode is <=0 or >99999||
           !ReceiptIdentityMatches(post,current)||post.Updated>=checkedAt||
           post.Stage is not ("已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核")||
           video.State!=-2||video.Title!=post.Title||video.Aid!=post.Aid||video.Bvid!=post.Bvid||
           !NativeTrafficEdit.ReturnLabel(-2,video.Reason)||NativeTrafficEdit.StillProcessing(video.Reason)||
           NativeReview.SexualReason(video.Reason)||!NativeRepairPlan.Complete(directory)||
           directory.Seasons.SingleOrDefault(s=>s.Id==post.Collection) is not {State:0} group||
           directory.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid))||
           directory.Videos.Any(v=>v.Title==post.Title&&v.Aid!=post.Aid&&v.State is not (-2 or -4))||
           Shows().Where(s=>s.Season==post.Collection.ToString()).ToArray() is not
                [{Tracking:true,Download:true,Upload:true} owner]||
           IsOfflineSample(owner)||MigrationExcluded(owner.Id)||IsShowRemoved(owner.Id)||IsReviewBlocked(owner.Id)||
           NativeSubjectsFor(post.Uid).GetValueOrDefault(owner.Id) is not (>0 and var subject)||
           BangumiFor(owner.Id)!=subject||BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry||
           LocalOrdinal(owner,entry) is not (>0 and var ordinal)||SeriesUploadHeld(owner.Id)||
           current.Replaces is {} link&&(link.ShowId!=owner.Id||link.Subject!=subject||link.Season!=ordinal)||
           current.SeriesRound is {} round&&(round.Show!=owner.Id||round.Subject!=subject||round.Season!=ordinal))
            return false;
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,directory));
        if(!names.Usable||!names.Exact(group.Title)||
           directory.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))!=1)return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_copyright_returns(
            uid INTEGER NOT NULL,show_id TEXT NOT NULL,subject INTEGER NOT NULL,ordinal INTEGER NOT NULL,
            season INTEGER NOT NULL,ep INTEGER NOT NULL,aid INTEGER NOT NULL,digest TEXT NOT NULL,
            observed INTEGER NOT NULL,counted INTEGER NOT NULL,
            PRIMARY KEY(uid,show_id,subject,ordinal,season,ep))
            """);
        using var save=Cmd("""
            INSERT INTO native_copyright_returns VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,1)
            ON CONFLICT(uid,show_id,subject,ordinal,season,ep) DO UPDATE SET
               aid=excluded.aid,digest=excluded.digest,observed=excluded.observed,counted=1
            WHERE (aid<>excluded.aid OR digest<>excluded.digest) AND observed<excluded.observed
            """,post.Uid,owner.Id,subject,ordinal,post.Collection,post.Episode,post.Aid,post.Sha256,checkedAt.UtcTicks);
        if(save.ExecuteNonQuery()==0)return false;
        var episodes=CopyrightEpisodes(post.Uid,owner.Id,subject,ordinal,post.Collection);
        Event("NATIVE_COPYRIGHT_RETURN",$"{post.Collection} E{post.Episode} · 明确版权退回 · 已记录 {episodes.Length} 个不同集");
        if(episodes.Length<3||ReadSeriesSplitSettings(post.Uid,true,post.Collection).Length!=0)return true;
        WriteSeriesSplit(post.Uid,post.Collection,owner.Id,subject,EpisodeSplit.DefaultSeries,automatic:true);
        Event("NATIVE_SERIES_SPLIT",$"{post.Collection} · 第 {string.Join("、",episodes.Take(3))} 集版权退回，整部改为分 P，保留受限集与原追踪权限");
        return true;
    }

    // Only a just-read, personally owned archive may supply the explanation
    // missing from the list. The legacy generic protection code is inadequate.
    internal void ObserveCopyrightDetail(NativePost post,NativeReview row,CreatorDirectory directory,
        DirectoryVideo listed,NativeArchiveReadback detail){
        if(detail.Uid!=post.Uid||row.Uid!=post.Uid||detail.State!=listed.State||!detail.OwnerConfirmed||
           detail.ReviewPending||detail.Aid!=post.Aid||
           detail.Bvid!=post.Bvid||detail.Title!=post.Title||
           !ExplicitCopyrightReturn(detail.State,NativeCreator.ArchiveReason(detail.Status,detail.Explanation))||
           !directory.Videos.Contains(listed))return;
        Atomic(()=>{
            if(!NativePosts(post.Uid).Contains(post)||!NativeReviews(row.Uid).Contains(row))return false;
            return SaveCopyrightReturn(post,row,directory,listed,directory.Captured);
        });
    }

    internal bool FreshModeCurrent(long uid,CreatorQueueItem item,long collection){
        if(item.Revision!=null||item.PreparedSeriesToken!=null)return true;
        var origins=item.PartOrigins??[item];
        foreach(var original in origins){
            if(original.Fresh is not {} fresh||fresh.Local?.HeldSplit!=null)continue;
            if(EffectiveEpisodeSplit(uid,fresh.ShowId,fresh.Subject,fresh.Season,collection,original.Episode)!=null)
                return false;
        }
        return true;
    }
}
