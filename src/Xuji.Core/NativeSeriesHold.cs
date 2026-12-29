using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeSeriesHold(long Uid,long Collection,string Show,int Subject,string Title,string Reason,
    DateTimeOffset Created,long ThroughSeq){
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Final {get;init;}
}

public sealed partial class Store {
    void SeriesHoldTable()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_series_holds(
        uid INTEGER NOT NULL,season INTEGER NOT NULL,show_id TEXT NOT NULL,active INTEGER NOT NULL,
        resume_seq INTEGER NOT NULL,record TEXT NOT NULL,PRIMARY KEY(uid,season,show_id));
        CREATE TABLE IF NOT EXISTS native_series_round_start(
        uid INTEGER NOT NULL,season INTEGER NOT NULL,show_id TEXT NOT NULL,
        through_seq INTEGER NOT NULL,PRIMARY KEY(uid,season,show_id));
        """);

    // SQLite can reuse the last rowid after a confirmed deletion. Both new
    // AIDs and confirmed same-AID edits must pass every saved cutoff. Allocate
    // in the writing statement so concurrent stores cannot share a number.
    const string NextReviewSequence="""
        (SELECT 1+MAX(IFNULL((SELECT MAX(seq) FROM native_reviews),0),
                      IFNULL((SELECT MAX(resume_seq) FROM native_series_holds),0),
                      IFNULL((SELECT MAX(through_seq) FROM native_series_round_start),0)))
        """;

    void BeginSeriesSplitRound(long uid,long collection,string show){
        SeriesHoldTable();
        Exec("""
            INSERT INTO native_series_round_start(uid,season,show_id,through_seq) VALUES($0,$1,$2,$3)
            ON CONFLICT(uid,season,show_id) DO UPDATE SET through_seq=MAX(through_seq,excluded.through_seq)
            """,uid,collection,show,LastSeriesSequence(uid,collection));
    }

    long SeriesSplitBoundary(long uid,long collection,string show){
        if(!MigrationTable("native_series_round_start"))return 0;
        using var query=Cmd("SELECT through_seq FROM native_series_round_start WHERE uid=$0 AND season=$1 AND show_id=$2",
            uid,collection,show);
        return Convert.ToInt64(query.ExecuteScalar());
    }

    internal NativeSeriesHold[] NativeSeriesHolds(long uid){
        if(uid<=0)return [];
        SeriesHoldTable();
        using var query=Cmd("SELECT record FROM native_series_holds WHERE uid=$0 AND active=1",uid);
        using var reader=query.ExecuteReader();
        var holds=new List<NativeSeriesHold>();
        while(reader.Read()){
            var hold=JsonSerializer.Deserialize<NativeSeriesHold>(reader.GetString(0));
            if(hold==null||hold.Uid!=uid)throw new InvalidDataException("整部停投记录与账号不符。");
            holds.Add(hold);
        }
        return holds.OrderByDescending(x=>x.Created).ToArray();
    }

    internal bool FinalSeriesBlocked(long uid,string show,int subject,long collection){
        if(uid<=0||string.IsNullOrWhiteSpace(show)||subject<=0||collection<=0||!MigrationTable("native_series_holds"))return false;
        using var query=Cmd("SELECT record FROM native_series_holds WHERE uid=$0 AND season=$1 AND show_id=$2 AND active=1",
            uid,collection,show);
        if(query.ExecuteScalar() is not string record)return false;
        if(JsonSerializer.Deserialize<NativeSeriesHold>(record) is not {} hold||hold.Uid!=uid||
           hold.Show!=show||hold.Collection!=collection||hold.Subject!=subject)
            throw new InvalidDataException("整部停投与当前绑定不符。");
        return hold.Final;
    }
    internal bool FinalTrackingBlocked(string show){
        if(!MigrationTable("native_series_holds"))return false;
        using var query=Cmd("SELECT record FROM native_series_holds WHERE show_id=$0 AND active=1",show);
        using var reader=query.ExecuteReader();
        while(reader.Read()){
            var hold=JsonSerializer.Deserialize<NativeSeriesHold>(reader.GetString(0));
            if(hold==null||hold.Show!=show||hold.Final)return true;
        }
        return false;
    }
    internal bool SeriesUploadHeld(string show){
        SeriesHoldTable();
        using var query=Cmd("SELECT 1 FROM native_series_holds WHERE show_id=$0 AND active=1 LIMIT 1",show);
        return query.ExecuteScalar()!=null;
    }
    long LastSeriesSequence(long uid,long collection){
        using var query=Cmd("SELECT IFNULL(MAX(seq),0) FROM native_reviews WHERE uid=$0 AND season=$1",uid,collection);
        return Convert.ToInt64(query.ExecuteScalar());
    }

    // A release advances the watermark past all old receipts, including
    // the ones still awaiting a decision. The precommit read uses it too.
    NativeReview[]? CurrentSeriesRound(long uid,long collection,string showId,Dictionary<long,NativePost> active){
        long released=0;
        if(MigrationTable("native_series_holds")){
            using var cutoff=Cmd("SELECT resume_seq FROM native_series_holds WHERE uid=$0 AND season=$1 AND show_id=$2",
                uid,collection,showId);
            released=Convert.ToInt64(cutoff.ExecuteScalar());
        }
        released=Math.Max(released,SeriesSplitBoundary(uid,collection,showId));
        var current=new List<NativeReview>();
        using(var query=Cmd("SELECT aid,record FROM native_reviews WHERE uid=$0 AND season=$1 AND seq>$2 ORDER BY seq DESC",
                  uid,collection,released))
        using(var reader=query.ExecuteReader())
            while(reader.Read()){
                if(!active.TryGetValue(reader.GetInt64(0),out var post))continue;
                var row=JsonSerializer.Deserialize<NativeReview>(reader.GetString(1));
                if(row==null||!EditIdentity(row,post))return null;
                current.Add(row);
            }
        // The same collection can be rebound. Check immutable ownership
        // once for each distinct binding, independent of the current token.
        var bindings=new Dictionary<(string Show,int Subject,int Season),bool>();
        NativeReview[]? records=null;
        NativePost[]? previous=null;
        current.RemoveAll(row=>{
            var round=row.SeriesRound;
            var link=row.Replaces;
            if(round==null&&link==null)return row.SeriesChoice;
            (string Show,int Subject,int Season) key=round!=null?(round.Show,round.Subject,round.Season):
                (link!.ShowId,link.Subject,link.Season);
            if(key.Show!=showId)return true;
            if(!bindings.TryGetValue(key,out var valid))
                bindings[key]=valid=SeriesReceiptOwner(row,showId,key.Subject,key.Season);
            if(!valid)return true;
            if(round==null||row.Action!=NativeReview.Stop)return false;
            var post=active[row.Aid];
            return PriorSeriesParts(post,row)==null||TracePublicHistory(row,post,records??=NativeReviews(uid),
                previous??=PreviousForCleanup(uid))!=false;
        });
        return current.ToArray();
    }
    bool TryHoldSeries(long uid,long collection,NativePost[] posts,CreatorDirectory directory,NativeDirectoryPrefetch? transferRead){
        if(Shows().Where(s=>s.Season==collection.ToString()).ToArray() is not
                [{Tracking:true,Download:true,Upload:true} show]||
           NativeSubjectsFor(uid).GetValueOrDefault(show.Id) is not (>0 and var subject)||BangumiFor(show.Id)!=subject||
           IsOfflineSample(show)||IsShowRemoved(show.Id)||MigrationExcluded(show.Id)||IsReviewBlocked(show.Id)||
           SeriesUploadHeld(show.Id)||!NativeRepairPlan.Complete(directory)||
           directory.Seasons.SingleOrDefault(g=>g.Id==collection) is not {State:0} group)return false;
        var names=new NativeAlias.Names(show.Site,NativeAlias.For(this,show.Season,directory));
        if(!names.Usable||!names.Exact(group.Title)||
           directory.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))!=1)return false;
        var active=posts.Where(p=>p.Uid==uid&&p.Collection==collection).ToDictionary(p=>p.Aid);
        var current=CurrentSeriesRound(uid,collection,show.Id,active);
        if(current==null)return false;
        // A new episode may be under review while other episodes finish out
        // of order. Require three independent terminal CID histories, each
        // still matching the account's current, complete view.
        var records=NativeReviews(uid);
        var previous=PreviousForCleanup(uid);
        bool Proven(NativeReview row){
            if(row is not {Action:NativeReview.Stop,Attempt:3,SeriesRound:{Level:3} round,
               PendingEdit:null,Edit:null,HadPublicReceipt:false,SingleSplit:null,BeforeRestart:null,Split:null}||
               round.Show!=show.Id||round.Subject!=subject||round.Token==Guid.Empty||
               !active.TryGetValue(row.Aid,out var post)||!FinalReceipt(post,row)||
               !SafeSeriesReturn(row.Reason,false)||post.Updated>=directory.Captured&&
                    (transferRead==null||transferRead.Started<=post.Updated||!transferRead.CheckedGroup(collection)||
                     !transferRead.ReturnDetails.TryGetValue(row.Aid,out var latest)||latest.PartCids!=round.Cids||
                     latest.State!=-2||latest.ReviewPending||!latest.OwnerConfirmed)||
               directory.Videos.SingleOrDefault(v=>v.Aid==row.Aid) is not {State:-2} live||
               live.Reason!=row.Reason||live.Title!=post.Title||live.Bvid!=post.Bvid||
               directory.Videos.Any(v=>v.Title==row.Title&&v.Aid!=row.Aid&&v.State is not (-2 or -4))||
               directory.Seasons.Any(s=>s.Id!=collection&&s.Members.Contains(post.Aid)))return false;
            return PriorSeriesParts(post,row)!=null&&TracePublicHistory(row,post,records,previous)==false;
        }
        var episodes=current.GroupBy(r=>r.Episode).Where(g=>g.Key>0&&!g.Any(r=>r.HadPublicReceipt)&&
                Proven(g.First())).Select(g=>g.Key).Order().Take(3).ToArray();
        if(episodes.Length!=3)return false;
        string why=$"第 {string.Join("、",episodes)} 话分 P 档位全部用尽且均未通过，整部最终停投。追踪、下载和投稿已关闭。";
        var hold=new NativeSeriesHold(uid,collection,show.Id,subject,show.Site,why,
            DateTimeOffset.UtcNow,LastSeriesSequence(uid,collection)){Final=true};
        Exec("""
            INSERT INTO native_series_holds(uid,season,show_id,active,resume_seq,record) VALUES($0,$1,$2,1,$4,$3)
            ON CONFLICT(uid,season,show_id) DO UPDATE SET active=1,record=excluded.record,
                resume_seq=MAX(resume_seq,excluded.resume_seq)
            """,uid,collection,show.Id,JsonSerializer.Serialize(hold),SeriesSplitBoundary(uid,collection,show.Id));
        Exec("UPDATE shows SET tracking=0,download=0,upload=0 WHERE id=$0",show.Id);
        // Retain all receipt chains, the last recipes and outstanding POSTs.
        // An expired prepared file, single-episode override or download must
        // not survive as authorization. Never delete paths inside this lock.
        if(MigrationTable("native_series_split_policy"))
            Exec("UPDATE native_series_split_policy SET enabled=0 WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3",
                uid,collection,show.Id,subject);
        if(MigrationTable("native_episode_posting_mode"))
            Exec("UPDATE native_episode_posting_mode SET enabled=0 WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3",
                uid,collection,show.Id,subject);
        if(MigrationTable("native_upload_priority"))
            Exec("DELETE FROM native_upload_priority WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3",
                uid,show.Season,show.Id,subject);
        RevokeMirrors(show.Id);
        RetireReviewWork(show.Id,0,0,hold.Created.ToString("O"));
        Event("NATIVE_FINAL_STOP",show.Site+" · "+why);
        return TrackCleanupIntent(show with{Tracking=false,Download=false,Upload=false});
    }
    internal void ResumeSeriesUpload(long uid,NativeSeriesHold hold)=>Atomic(()=>{
        ResumeSeriesUploadInside(uid,hold);
        return true;
    });
    internal void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold){
        ResumeSeriesUploadInside(uid,hold,null,null);
    }
    void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold,EpisodeSplit? split,int[]? episodes,int resumed=0){
        if(hold.Final)throw new InvalidOperationException("该番已进入最终停投名单。请先在最终名单核对原因。");
        if(uid<=0||hold.Uid!=uid||hold.Subject<=0||!NativeSeriesHolds(uid).Contains(hold)||
           Shows().Where(s=>s.Season==hold.Collection.ToString()).ToArray() is not [{Tracking:true,Download:true,Upload:false} show]||
           show.Id!=hold.Show||show.Site!=hold.Title||BangumiFor(show.Id)!=hold.Subject||MigrationExcluded(show.Id)||
           IsShowRemoved(show.Id)||IsReviewBlocked(show.Id))
            throw new InvalidOperationException("账号、停投记录、名单绑定或开关已变化。请先核对追踪、下载和整部复核状态。");
        long boundary=LastSeriesSequence(uid,hold.Collection);
        if(boundary<hold.ThroughSeq)throw new InvalidOperationException("原审核记录不完整，请先核对。");
        if(episodes!=null)SaveSeriesSplit(uid,hold.Collection,hold.Show,hold.Subject,split);
        Exec("UPDATE native_series_holds SET active=0,resume_seq=$0 WHERE uid=$1 AND season=$2 AND show_id=$3 AND active=1",
            boundary,uid,hold.Collection,show.Id);
        if(SeriesUploadHeld(show.Id))throw new InvalidOperationException("该作品还有其他停投记录，请先核对账号和合集。");
        Exec("UPDATE shows SET upload=1 WHERE id=$0",show.Id);
        Event("NATIVE_UPLOAD_RESUME",show.Site+" · 已按用户选择恢复整部上传"+
            (split==null?"，单集停投保持不变":$"，{episodes!.Length} 集未投、{resumed} 集核实退回，按分 P 方案准备"));
    }
}
