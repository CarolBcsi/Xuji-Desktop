namespace Xuji.Core;
public sealed partial class Store {
    // Called inside the transaction that inserts the block. Never release another
    // process's lease: revoke its work and let the owner drain its own handles.
    partial void RetireRevisionWork(string show,int season,int episode);
    bool RenderExcluded(RenderJob job){
        if(IsReviewBlocked(job.Show))return true;
        if(ShortBatchItem(job.Id) is {} line&&IsReviewBlocked(job.Show,line.Season,line.Episode))return true;
        if(!MigrationTable("local_intake"))return false;
        using var c=Cmd("""
            SELECT 1 FROM local_intake i JOIN review_blocks b
            ON b.show_id=i.show_id AND b.season=i.season AND b.episode=i.episode
            WHERE i.render_id=$0
            """,job.Id);
        return c.ExecuteScalar()!=null;
    }
    long ReviewEpoch(string show,int season,int episode){
        if(!MigrationTable("review_stops"))return 0;
        using var c=Cmd("SELECT MAX(id) FROM review_stops WHERE show_id=$0 AND (season=0 OR (season=$1 AND episode=$2))",show,season,episode);
        return c.ExecuteScalar() is long value?value:0;
    }
    void RetireReviewWork(string show,int season,int episode,string at){
        InitIntakes();InitInbox();InitRenderQueue();InitShortBatch();InitDeliveries();InitTransfers();InitSubmissions();
        Exec("""
            CREATE TABLE IF NOT EXISTS review_stops(id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,
                episode INTEGER NOT NULL,at TEXT NOT NULL,summary TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS review_interrupted(attempt TEXT PRIMARY KEY);
            CREATE INDEX IF NOT EXISTS review_stop_scope ON review_stops(show_id,season,episode);
            """);
        int Retire(string sql){
            using var q=Cmd(sql,show,season,episode);
            return q.ExecuteNonQuery();
        }
        int mirrors=MigrationTable("mirror_queue")?Retire("""
            UPDATE mirror_queue SET state='已失效',due=0,owner='',note='审核剔除，须重新核准。'
            WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2)) AND state IN ('等待','传输中','退避')
            """):0;
        int waiting=Retire("""
            UPDATE local_inbox SET state='已取消',bind=0,due=0,note='审核剔除，保留原件'
            WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2)) AND state IN ('等待','复检')
            """);
        int copies=Retire("""
            UPDATE local_intake SET state=CASE WHEN state='ready' THEN state ELSE 'review' END,
              bind=0,due=0,error='审核剔除，恢复后须人工核实'
            WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))
              AND (state IN ('queued','retry','copying') OR bind=1)
            """);
        int renders=Retire("""
            UPDATE render_jobs SET state='cancelled',error='审核剔除'
            WHERE show_id=$0 AND state IN ('running','queued') AND
              ($1=0 OR id IN (SELECT render_id FROM local_intake WHERE show_id=$0 AND season=$1 AND episode=$2)
                    OR id IN (SELECT render_id FROM short_batch_items WHERE season=$1 AND episode=$2))
            """);
        int transfers=Retire("""
            UPDATE sample_transfer SET state='审核剔除',speed=0
            WHERE state IN ('传输中','已中断') AND render_id IN
                (SELECT render_id FROM sample_delivery WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2)))
            """);
        // Keep all unconfirmed submissions eligible for lookup only, never replay.
        Retire("""
            INSERT OR IGNORE INTO review_interrupted SELECT attempt FROM offline_submissions
            WHERE state IN ('intent','unknown') AND show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))
            """);
        int pending=Retire("""
            UPDATE offline_submissions SET state='unknown' WHERE state='intent'
            AND show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))
            """);
        int retries=Retire("""
            UPDATE offline_submissions SET state='rejected' WHERE state IN ('throttled','retry_ready')
            AND show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))
            """);
        int plans=Retire("""
            UPDATE sample_delivery SET result='审核剔除'
            WHERE result='' AND show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))
              AND NOT EXISTS (SELECT 1 FROM offline_submissions s WHERE s.show_id=sample_delivery.show_id
                 AND s.season=sample_delivery.season AND s.episode=sample_delivery.episode
                 AND s.version=sample_delivery.digest AND s.state IN ('intent','unknown','accepted'))
            """);
        if(season==0){
            InitLibrary();
            Exec("UPDATE library_flags SET full_completion=0 WHERE id=$0",show);
            UpdateFullIntake(show,false);
        }
        RetireRevisionWork(show,season,episode);
        var scope=season==0?"整番":$"S{season}E{episode}";
        var summary=$"{show} · {scope} · 收件 {waiting} · 接收/解绑 {copies} · 渲染 {renders} · 传输 {transfers} · 投稿计划 {plans} · 重试 {retries} · 转待核 {pending}"+(mirrors>0?$" · 撤销镜像 {mirrors}":"");
        Exec("INSERT INTO review_stops(show_id,season,episode,at,summary) VALUES($0,$1,$2,$3,$4)",show,season,episode,at,summary);
        Event("REVIEW_RETIRE",summary);
    }
    public string ReviewStopSummary(ReviewBlock b){
        if(!MigrationTable("review_stops"))return "";
        using var c=Cmd("SELECT summary FROM review_stops WHERE show_id=$0 AND at=$1 AND (season=0 OR (season=$2 AND episode=$3)) ORDER BY id DESC LIMIT 1",b.Show,b.At,b.Season,b.Episode);
        return c.ExecuteScalar() as string??"";
    }
}

