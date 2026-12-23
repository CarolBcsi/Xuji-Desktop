using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeSeriesHold(long Uid,long Collection,string Show,int Subject,string Title,string Reason,
    DateTimeOffset Created,long ThroughSeq);

public sealed partial class Store {
    void SeriesHoldTable()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_series_holds(
        uid INTEGER NOT NULL,season INTEGER NOT NULL,show_id TEXT NOT NULL,active INTEGER NOT NULL,
        resume_seq INTEGER NOT NULL,record TEXT NOT NULL,PRIMARY KEY(uid,season,show_id));
        """);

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

    // Inside ObserveReviews' transaction. A release advances the watermark
    // past all old receipts, including the ones still awaiting a decision.
    void TryHoldSeries(long uid,long collection,NativePost[] posts){
        if(Shows().Where(s=>s.Season==collection.ToString()).ToArray() is not [{Upload:true} show])return;
        SeriesHoldTable();
        long released;
        using(var query=Cmd("SELECT resume_seq FROM native_series_holds WHERE uid=$0 AND season=$1 AND show_id=$2",
                  uid,collection,show.Id))released=Convert.ToInt64(query.ExecuteScalar());
        var active=posts.Where(p=>p.Collection==collection).Select(p=>p.Aid).ToHashSet();
        var current=new List<NativeReview>();
        using(var query=Cmd("SELECT aid,record FROM native_reviews WHERE uid=$0 AND season=$1 AND seq>$2 ORDER BY seq DESC",
                  uid,collection,released))
        using(var reader=query.ExecuteReader())
            while(reader.Read()){
                if(!active.Contains(reader.GetInt64(0)))continue;
                var row=JsonSerializer.Deserialize<NativeReview>(reader.GetString(1));
                if(row==null||row.Uid!=uid||row.Collection!=collection||row.Aid!=reader.GetInt64(0))return;
                current.Add(row);
            }
        var episodes=StoppedEpisodes(current);
        if(episodes.Length!=3)return;
        string why=$"第 {string.Join("、",episodes)} 集各退回至少三次，累计三集停投";
        var hold=new NativeSeriesHold(uid,collection,show.Id,BangumiFor(show.Id)??0,show.Site,why,
            DateTimeOffset.UtcNow,LastSeriesSequence(uid,collection));
        Exec("""
            INSERT INTO native_series_holds(uid,season,show_id,active,resume_seq,record) VALUES($0,$1,$2,1,0,$3)
            ON CONFLICT(uid,season,show_id) DO UPDATE SET active=1,record=excluded.record
            """,uid,collection,show.Id,JsonSerializer.Serialize(hold));
        Exec("UPDATE shows SET upload=0 WHERE id=$0",show.Id);
        RevokeMirrors(show.Id,true);
        Event("NATIVE_UPLOAD_STOP",show.Site+" · "+why+"，仅关闭投稿");
    }
    internal void ResumeSeriesUpload(long uid,NativeSeriesHold hold)=>Atomic(()=>{
        ResumeSeriesUploadInside(uid,hold);
        return true;
    });
    internal int ResumeSeriesUpload(long uid,NativeSeriesHold hold,CreatorDirectory directory,EpisodeSplit? split,CancellationToken ct)=>Atomic(()=>{
        ct.ThrowIfCancellationRequested();
        split?.Validate();
        int[] episodes=[];
        if(split!=null){
            if(!NativeRepairPlan.Complete(directory)||directory.Seasons.Count(s=>s.Id==hold.Collection)!=1)
                throw new InvalidDataException("合集目录不完整，不能为整部保存分 P 设置。");
            var show=Shows().SingleOrDefault(s=>s.Id==hold.Show)??throw new InvalidDataException("整部名单已变化，请重新核对。");
            var ordinal=Ordinal(show,BangumiEntries().SingleOrDefault(e=>e.Id==hold.Subject));
            var proof=Proof(show.Id);
            if(proof is {Subject:var subject,Title:var title,Season:>0}&&subject==hold.Subject&&title==hold.Title)ordinal=proof.Season;
            if(ordinal<=0)throw new InvalidDataException("未核实 Bangumi 季集号，不能保存整部分 P 设置。");
            episodes=UnpostedEpisodes(hold,directory,NativePosts(uid),ordinal,ct);
            if(episodes.Length==0)throw new InvalidDataException("没有当前可投且未投稿的集，未解除整部停投。");
        }
        ResumeSeriesUploadInside(uid,hold,split,episodes);
        return episodes.Length;
    });
    internal void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold){
        ResumeSeriesUploadInside(uid,hold,null,null);
    }
    void ResumeSeriesUploadInside(long uid,NativeSeriesHold hold,EpisodeSplit? split,int[]? episodes){
        if(uid<=0||hold.Uid!=uid||hold.Subject<=0||!NativeSeriesHolds(uid).Contains(hold)||
           Shows().Where(s=>s.Season==hold.Collection.ToString()).ToArray() is not [{Tracking:true,Download:true,Upload:false} show]||
           show.Id!=hold.Show||show.Site!=hold.Title||BangumiFor(show.Id)!=hold.Subject||MigrationExcluded(show.Id)||
           IsShowRemoved(show.Id)||IsReviewBlocked(show.Id))
            throw new InvalidOperationException("账号、停投记录、名单绑定或开关已变化。请先核对追踪、下载和整部复核状态。");
        long boundary=LastSeriesSequence(uid,hold.Collection);
        if(boundary<hold.ThroughSeq)throw new InvalidOperationException("原审核记录不完整，请先核对。");
        if(episodes!=null)SaveSeriesSplit(uid,hold.Collection,hold.Show,hold.Subject,split,episodes);
        Exec("UPDATE native_series_holds SET active=0,resume_seq=$0 WHERE uid=$1 AND season=$2 AND show_id=$3 AND active=1",
            boundary,uid,hold.Collection,show.Id);
        if(SeriesUploadHeld(show.Id))throw new InvalidOperationException("该作品还有其他停投记录，请先核对账号和合集。");
        Exec("UPDATE shows SET upload=1 WHERE id=$0",show.Id);
        Event("NATIVE_UPLOAD_RESUME",show.Site+" · 已按用户选择恢复整部上传，原有单集停投保持不变"+
            (episodes==null?"":split==null?"，当前未投稿集使用原流程":$"，当前 {episodes.Length} 集保存为分 P 方案"));
    }
}
