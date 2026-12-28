namespace Xuji.Core;

public sealed partial class Store {
    static string SeriesStopReason(int[] episodes)=>
        $"第 {string.Join("、",episodes)} 集各退回至少三次，累计三集停投";

    static int[] AutoStopEpisodes(NativeSeriesHold hold){
        var fields=hold.Reason?.Split(' ');
        if(fields is not [_,var numbers,_])return [];
        var episodes=numbers.Split('、').Select(s=>int.TryParse(s,out var n)?n:0).Distinct().Order().ToArray();
        return episodes.Length==3&&episodes[0]>0&&SeriesStopReason(episodes)==hold.Reason?episodes:[];
    }

    // A disabled switch alone cannot tell us who turned it off. Require the
    // original automatic event and exclude even a later redundant manual OFF.
    bool UnchangedAutoStop(NativeSeriesHold hold){
        using var stop=Cmd("""
            SELECT id,at FROM events WHERE kind='NATIVE_UPLOAD_STOP' AND detail=$0 AND at>=$1 ORDER BY id LIMIT 2
            """,hold.Title+" · "+hold.Reason+"，仅关闭投稿",hold.Created.ToString("O"));
        using var rows=stop.ExecuteReader();
        if(!rows.Read()||!DateTimeOffset.TryParse(rows.GetString(1),out var at)||
           at<hold.Created||at>hold.Created.AddMinutes(1))return false;
        long id=rows.GetInt64(0);
        if(rows.Read())return false;
        rows.Close();
        using var changed=Cmd("""
            SELECT 1 FROM events WHERE id>$0 AND (
                (kind IN ('PERMISSION','BANGUMI_BOUND','BANGUMI_UNBOUND','MIGRATION_REVIEW') AND instr(detail,$1||' ')=1)
                OR (kind IN ('LIBRARY_REMOVED','LIBRARY_RESTORED','LIBRARY_EDITED','LIBRARY_ADDED') AND detail=$1)
                OR (kind='NATIVE_EPISODE_RESUMED' AND instr(detail,$2||' E')=1)
                OR (kind IN ('NATIVE_UPLOAD_STOP','NATIVE_UPLOAD_RESUME') AND instr(detail,$3||' · ')=1)
            ) LIMIT 1
            """,id,hold.Show,hold.Collection,hold.Title);
        return changed.ExecuteScalar()==null;
    }

    bool CanCorrectAutoStop(NativeSeriesHold hold,CreatorDirectory directory){
        var (uid,collection,show,subject,title,_,created,through)=hold;
        if(subject<=0||through<=0||created>=directory.Captured||LastSeriesSequence(uid,collection)!=through||
           Shows().Where(s=>s.Season==collection.ToString()||s.Site==title).ToArray() is not
               [{Tracking:true,Download:true,Upload:false} owner]||
           owner.Id!=show||owner.Site!=title||owner.Season!=collection.ToString()||
           BangumiFor(show)!=subject||NativeSubjectsFor(uid).GetValueOrDefault(show)!=subject||
           MigrationExcluded(show)||IsShowRemoved(show)||ReviewBlocks().Any(b=>b.Show==show)||
           Pauses().Any(p=>p.Paused&&(p.Scope is "preparation" or "upload"||p.Scope=="show"&&p.Key==show))||
           directory.Seasons.SingleOrDefault(s=>s.Id==collection) is not {State:0,Complete:true} season||
           !new NativeAlias.Names(title,NativeAlias.For(this,owner.Season,directory)).Exact(season.Title)||
           ManualUploadQueue(uid).Any(m=>m.Collection==collection.ToString()&&m.Removed)||
           ManualSeasonExclusions(uid).Any(m=>m.Collection==collection)||!UnchangedAutoStop(hold)||
           HistoricalProhibitions(uid).Any(p=>p.Collection==collection&&p.Proof.Prohibited))return false;
        using var conflict=Cmd("""
            SELECT 1 FROM native_series_holds WHERE active=1 AND show_id=$0 AND (uid!=$1 OR season!=$2)
            """,show,uid,collection);
        if(conflict.ExecuteScalar()!=null)return false;
        foreach(var name in new[]{"native_series_split","native_held_episode_split"}){
            if(!MigrationTable(name))continue;
            using var split=Cmd($"SELECT 1 FROM {name} WHERE uid=$0 AND season=$1",uid,collection);
            if(split.ExecuteScalar()!=null)return false;
        }
        return true;
    }

    // Called only inside the full ObserveReviews transaction. Correct only
    // this automatic hold, keeping the prior manual resume watermark intact.
    // No episode decision, upload grant or pending receipt is created here.
    void ReconcilePublicSeriesHolds(long uid,NativePost[] posts,CreatorDirectory directory){
        if(!MigrationTable("native_series_holds")||!NativeRepairPlan.Complete(directory))return;
        var holds=NativeSeriesHolds(uid);
        if(holds.Length==0)return;
        var records=NativeReviews(uid);
        NativePost[]? previous=null;
        foreach(var hold in holds){
            var episodes=AutoStopEpisodes(hold);
            if(episodes.Length!=3)continue;
            var active=posts.Where(p=>p.Uid==uid&&p.Collection==hold.Collection).ToArray();
            var current=records.Where(r=>r.Collection==hold.Collection&&active.Any(p=>EditIdentity(r,p))).ToArray();
            var counted=current.Where(r=>episodes.Contains(r.Episode)).ToArray();
            if(counted.Length!=3||counted.DistinctBy(r=>r.Episode).Count()!=3||
               !counted.Any(r=>r.HadPublicReceipt)||
               counted.Any(r=>r.Attempt is not (2 or 3)||r.Action is not (NativeReview.Stop or NativeReview.Repair))||
               current.Any(r=>r.PendingEdit!=null||r.Split!=null||r.SingleSplit!=null||r.PartList!=null||
                   r.Action==NativeReview.SexualHold||NativeReview.SubmissionForbidden(r.Reason))||
               NativePosts(uid).Any(p=>p.Collection==hold.Collection&&(p.Aid<=0||PostedParts(p).Count>0))||
               !CanCorrectAutoStop(hold,directory))continue;
            bool Confirmed(NativeReview row){
                var post=active.Single(p=>p.Aid==row.Aid);
                return post.Updated<=hold.Created&&FinalReceipt(post,row)&&PostedParts(post).Count==0&&
                    directory.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is {State:-2} video&&
                    video.Bvid==row.Bvid&&video.Title==row.Title&&video.Reason==row.Reason&&
                    NativeReview.NormalReturn(video.Reason,row.HadPublicReceipt)&&
                    !directory.Seasons.Any(s=>s.Id!=hold.Collection&&s.Members.Contains(row.Aid));
            }
            if(!counted.All(Confirmed))continue;
            bool WasPublic(NativeReview row)=>VerifiedPublicHistory(row,active.Single(p=>p.Aid==row.Aid),
                records,previous??=PreviousForCleanup(uid));
            var corrected=counted.Where(WasPublic).Select(r=>r.Episode).Order().ToArray();
            if(corrected.Length==0)continue;
            using var query=Cmd("""
                SELECT r.aid FROM native_reviews r JOIN native_series_holds h ON h.uid=r.uid AND h.season=r.season
                WHERE h.uid=$0 AND h.season=$1 AND h.show_id=$2 AND h.active=1 AND r.seq>h.resume_seq
                """,uid,hold.Collection,hold.Show);
            using var reader=query.ExecuteReader();
            var round=new HashSet<long>();
            while(reader.Read())round.Add(reader.GetInt64(0));
            reader.Close();
            if(!counted.All(r=>round.Contains(r.Aid))||
               StoppedEpisodes(current.Where(r=>round.Contains(r.Aid)&&!corrected.Contains(r.Episode))).Length==3)continue;
            Exec("UPDATE native_series_holds SET active=0 WHERE uid=$0 AND season=$1 AND show_id=$2 AND active=1",
                uid,hold.Collection,hold.Show);
            Exec("UPDATE shows SET upload=1 WHERE id=$0 AND upload=0",hold.Show);
            Event("NATIVE_UPLOAD_STOP_CORRECTED",$"{hold.Title} · 第 {string.Join("、",corrected)} 集曾公开，撤销误计的整部自动停投，未追加本轮授权");
        }
    }
}
