using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeSeriesHold(long Uid,long Collection,string Show,int Subject,string Title,string Reason,
    DateTimeOffset Created,long ThroughSeq);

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
    void TryHoldSeries(long uid,long collection,NativePost[] posts){
        if(Shows().Where(s=>s.Season==collection.ToString()).ToArray() is not [{Upload:true} show])return;
        SeriesHoldTable();
        var active=posts.Where(p=>p.Uid==uid&&p.Collection==collection).ToDictionary(p=>p.Aid);
        var current=CurrentSeriesRound(uid,collection,show.Id,active);
        if(current==null)return;
        var episodes=StoppedEpisodes(current);
        if(episodes.Length!=3)return;
        // resume_seq limits failures, never the lookback for public receipts.
        var records=NativeReviews(uid);
        var previous=PreviousForCleanup(uid);
        episodes=StoppedEpisodes(current.Where(r=>r.Action!=NativeReview.Stop||
            !VerifiedPublicHistory(r,active[r.Aid],records,previous)));
        if(episodes.Length!=3)return;
        string why=SeriesStopReason(episodes);
        var hold=new NativeSeriesHold(uid,collection,show.Id,BangumiFor(show.Id)??0,show.Site,why,
            DateTimeOffset.UtcNow,LastSeriesSequence(uid,collection));
        Exec("""
            INSERT INTO native_series_holds(uid,season,show_id,active,resume_seq,record) VALUES($0,$1,$2,1,$4,$3)
            ON CONFLICT(uid,season,show_id) DO UPDATE SET active=1,record=excluded.record,
                resume_seq=MAX(resume_seq,excluded.resume_seq)
            """,uid,collection,show.Id,JsonSerializer.Serialize(hold),SeriesSplitBoundary(uid,collection,show.Id));
        Exec("UPDATE shows SET upload=0 WHERE id=$0",show.Id);
        RevokeMirrors(show.Id,true);
        Event("NATIVE_UPLOAD_STOP",show.Site+" · "+why+"，仅关闭投稿");
    }
    internal void ResumeSeriesUpload(long uid,NativeSeriesHold hold)=>Atomic(()=>{
        ResumeSeriesUploadInside(uid,hold);
        return true;
    });
    internal void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold){
        ResumeSeriesUploadInside(uid,hold,null,null);
    }
    void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold,EpisodeSplit? split,int[]? episodes,int resumed=0){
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
