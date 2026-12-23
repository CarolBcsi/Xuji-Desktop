using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;

// Counts describe a committed observation, not the number of items allowed to run now.
public sealed record ScanRound(long Id,string Site,string Lane,DateTimeOffset Checked,DateTimeOffset? Captured,
    int Total,int Valid,int Failed,int DetailFailed,int Skipped,int Unchecked,int Conflicts,string Coverage,
    string Outcome,string Detail,string Freshness) {
    public string Ratio=>Captured==null?"—":$"{Valid}/{Total}";
    public string Channel=>Lane=="today"?"当日快线":"全站主线";
    public string Time=>Checked.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm:ss");
    public string SourceTime=>Captured?.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss")??"未取得";
}
public sealed partial class Store {
    void InitScanHistory()=>Exec("""
        CREATE TABLE IF NOT EXISTS discovery_round(
            id INTEGER PRIMARY KEY,site TEXT NOT NULL,lane TEXT NOT NULL,observed INTEGER NOT NULL,
            captured INTEGER,total INTEGER NOT NULL,valid INTEGER NOT NULL,failed INTEGER NOT NULL,
            detail_failed INTEGER NOT NULL,skipped INTEGER NOT NULL,unchecked_count INTEGER NOT NULL,
            conflicts INTEGER NOT NULL,coverage TEXT NOT NULL,outcome TEXT NOT NULL,detail TEXT NOT NULL,signature TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS discovery_round_site ON discovery_round(site,lane,id DESC);
        CREATE INDEX IF NOT EXISTS discovery_round_complete ON discovery_round(site,lane,id DESC) WHERE signature<>'';
        """);

    // All writes run in the scan/claim transaction. Do not store raw payloads or paths here.
    void SaveScanRound(string site,string lane,DateTimeOffset now,DateTimeOffset? captured,ScanReport report,
        int details,int conflicts,string coverage,string result,string signature=""){
        Exec("""
            INSERT INTO discovery_round(site,lane,observed,captured,total,valid,failed,detail_failed,
              skipped,unchecked_count,conflicts,coverage,outcome,detail,signature)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)
            """,site,lane,now.ToUnixTimeMilliseconds(),captured is {} t?t.ToUnixTimeMilliseconds():DBNull.Value,
            report.Total,report.Valid,report.Failed,details,report.Skipped,report.Unchecked,conflicts,coverage,result,report.Summary,signature);
    }
    void RecordReadError(string site,string lane,DateTimeOffset now,string message){
        InitScanHistory();
        SaveScanRound(site,lane,now,null,new(0,0,0,0,0,message),0,0,"未知","读取失败");
    }
    ScanReport IgnoredRound(SiteScan scan,DateTimeOffset now,int total,string note){
        InitScanHistory();
        var report=new ScanReport(total,0,0,0,total,$"{note}，未覆盖新记录 · 未检查 {total}");
        SaveScanRound(scan.Site,scan.Lane,now,scan.Captured,report,0,0,"未采信",note);
        return report;
    }

    // Compare complete observations only. The task queue and the previous trusted time
    // remain untouched on an unchanged watch poll, even if the worker restarts.
    void RecordUnchangedScan(SiteScan scan,DateTimeOffset now,CancellationToken token){
        var rows=scan.Entries.DistinctBy(d=>(d.Id,d.Season)).ToArray();
        FinishRound(scan,now,rows,rows.Length,0,0,0,0,0,"",token,true);
    }

    ScanReport FinishRound(SiteScan scan,DateTimeOffset now,SiteDetail[] rows,int valid,int failed,int skipped,
        int notChecked,int details,int conflicts,string hold,CancellationToken token,bool unchangedPoll=false){
        InitScanHistory();
        var total=rows.Length;
        var missing=Enumerable.Range(1,7).Except(scan.Days).ToArray();
        string coverage=scan.Lane=="today"?"当日 "+scan.Days.Single():
            missing.Length>0?"缺日 "+string.Join("、",missing):scan.Days.Length==7?"全周":"周表异常";
        var causes=new List<string>();
        if(total==0)causes.Add("空目录，结果未知");
        if(scan.Lane=="main"&&coverage!="全周")causes.Add("周表不全");
        if(hold!="")causes.Add("站点暂停");
        if(conflicts>0)causes.Add("元数据冲突");
        if(details>0)causes.Add("详情失败");
        if(skipped>0)causes.Add(scan.BlockReason==null?"熔断跳过":"暂停跳过");
        if(notChecked>0)causes.Add("未检查");
        if(valid!=total&&causes.Count==0)causes.Add("证据无效");
        string result=string.Join("、",causes),signature="";
        if(causes.Count==0){
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach(var row in rows.OrderBy(d=>d.Id,StringComparer.Ordinal).ThenBy(d=>d.Season)){
                token.ThrowIfCancellationRequested();
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(row with{
                    Episodes=row.Episodes.Order().ToArray(),Local=row.Local.Order().ToArray(),Rendered=row.Rendered.Order().ToArray(),
                    Published=row.Published.Order().ToArray(),Review=row.Review.Order().ToArray()}));
            }
            signature=Convert.ToHexString(hash.GetHashAndReset());
            using var query=Cmd("SELECT signature FROM discovery_round WHERE site=$0 AND lane=$1 AND signature<>'' ORDER BY id DESC LIMIT 1",scan.Site,scan.Lane);
            var prior=query.ExecuteScalar() as string;
            result=prior==null?"首次完整":prior==signature?"正常无更新":"内容有变化";
        }
        string summary=$"{scan.Site} · {scan.Lane} · 可信 {valid}/{total} · 失败 {failed}（详情 {details}，冲突 {conflicts}） · 跳过 {skipped} · 未检查 {notChecked} · {coverage} · {result}";
        if(hold!="")summary+=" · "+hold;
        if(unchangedPoll)summary+=" · 未延长可信时间";
        var report=new ScanReport(total,valid,failed,skipped,notChecked,summary);
        token.ThrowIfCancellationRequested();
        SaveScanRound(scan.Site,scan.Lane,now,scan.Captured,report,details,conflicts,coverage,result,signature);
        if(!unchangedPoll)Event("OFFLINE_DISCOVERY",summary);
        return report;
    }

    public List<ScanRound> ScanHistory(DateTimeOffset now,string site="",string lane="",long before=long.MaxValue){
        if(lane is not ("" or "main" or "today")||site!=""&&!StableId(site))throw new ArgumentException("请输入正确站点 ID 和通道");
        if(!MigrationTable("discovery_round"))return [];
        using var q=Cmd("""
            SELECT id,site,lane,observed,captured,total,valid,failed,detail_failed,skipped,unchecked_count,
                   conflicts,coverage,outcome,detail FROM discovery_round
            WHERE id<$0 AND ($1='' OR site=$1) AND ($2='' OR lane=$2) ORDER BY id DESC LIMIT 100
            """,before,site,lane);
        var items=new List<ScanRound>();
        using var r=q.ExecuteReader();
        while(r.Read()){
            DateTimeOffset? at=r.IsDBNull(4)?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4));
            string age=at==null?"未知":at>now?"时钟异常":now-at>TimeSpan.FromMinutes(45)?"已过期":"45 分钟内";
            items.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)),
                at,r.GetInt32(5),r.GetInt32(6),r.GetInt32(7),r.GetInt32(8),r.GetInt32(9),r.GetInt32(10),
                r.GetInt32(11),r.GetString(12),r.GetString(13),r.GetString(14),age));
        }
        return items;
    }
}

