using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record ReviewEvidence(SubmissionRow Receipt,int? State,string Reason,string Recipe,
    bool Terminal=false,bool SourceReady=false,string RevisionOf="");
public sealed record ReviewEvent(long Id,string At,ReviewEvidence Evidence,string Result,bool Archived) {
    public string Label => $"{(Archived?"[已归档] ":"")}{At[..19]} · {Evidence.Receipt.Show} S{Evidence.Receipt.Season}E{Evidence.Receipt.Episode} · {Evidence.Receipt.Bvid} · {Result} · {Evidence.Reason}";
}
public sealed record ReviewBlock(string Show,string Name,int Season,int Episode,string Reason,string At){
    public string Label=>$"{Name} ({Show}) · {(Season==0?"整番":$"S{Season}E{Episode}")} · {At[..10]} · {Reason}";
}
public sealed record ReviewQueueItem(string Show,int Season,int Episode,bool Traffic);
public sealed record ReviewDecision(string Result,int Failures,int TrafficAttempts,bool Candidate=false,bool Traffic=false,bool Block=false);

public static class ReviewPolicy {
    public static bool Traffic(ReviewEvidence item)=>item.State==0 && item.Reason.Contains("稿件流量受影响",StringComparison.Ordinal)
        && !Regex.IsMatch(item.Reason,@"解除|恢复正常|取消|未出现|并非|不是|无稿件流量受影响|[?？]");
    public static bool RequiresManual(ReviewEvidence item)=>string.IsNullOrWhiteSpace(item.Reason) ||
        Regex.IsMatch(item.Reason,@"色情|淫秽|低俗|情色|露骨|裸露|性暗示|权利|版权|资格|著作权|侵权|投诉|授权|限额|限流|网络|额度|未知|原因不明|审核中|违法|违规|争议|禁止|申诉|敏感|封禁|不可修改|无法修改|未通过审核|不允许|不适宜|不宜|稿件流量受影响.*[?？]");
    public static bool Correctable(ReviewEvidence item)=>item.State is -2 or -50 or -4 &&
        !RequiresManual(item) &&
        Regex.IsMatch(item.Reason,@"标题|简介|描述|封面|标签|分区|字幕|音画|音轨|画质|黑屏|无声|音量|画面模糊|错别字") &&
        Regex.IsMatch(item.Reason,@"不符|不一致|不准确|不规范|不清晰|需修改|需调整|需补充|错误|缺失|空白|模糊|不同步|黑屏|无声|错别字|过长|过短|过低|过高");
    public static bool TrafficReady(int higherPending,int? quotaLeft,bool held)=>higherPending==0 && quotaLeft>0 && !held;
    public static bool SameEpisode(SubmissionRow a,SubmissionRow b)=>
        (a.Account,a.Show,a.Season,a.Episode)==(b.Account,b.Show,b.Season,b.Episode);
    // Read-only verdict; no operation or deletion is dispatched.
    public static string Cleanup(SubmissionRow old,SubmissionRow replacement,SubmissionRow? observedOld,
        SubmissionRow? observedNew,bool isPublic,bool ordered,bool authorized,bool readback=false,bool deleteFirst=false){
        if(!SameEpisode(old,replacement)||old.Attempt==replacement.Attempt||old.Version==replacement.Version||
           old.Aid==replacement.Aid||old.Bvid==replacement.Bvid||old.Episode<1||old.Season<1||
           new[]{old,replacement}.Any(x=>x.State!="accepted"||x.Aid<1||string.IsNullOrWhiteSpace(x.Attempt)||
           string.IsNullOrWhiteSpace(x.Version)||string.IsNullOrWhiteSpace(x.Show)||string.IsNullOrWhiteSpace(x.Account)||
           !Regex.IsMatch(x.Bvid??"",@"\ABV[0-9A-Za-z]{10}\z")))return "跳过：身份不完整或冲突";
        if(deleteFirst)return "先删例外：须单列人工确认，不执行";
        if(!authorized||!isPublic||!ordered||observedNew!=replacement)return "跳过：替代保障不足";
        if(readback)return observedOld is null?"回查通过":"回查未通过";
        return observedOld==old?"可人工核对清旧":"跳过：旧稿缺失或目标变化";
    }
}

public sealed partial class Store {
    void InitReview()=>Exec("""
        CREATE TABLE IF NOT EXISTS review_events(id INTEGER PRIMARY KEY, at TEXT NOT NULL, show_id TEXT NOT NULL,
          attempt TEXT NOT NULL, payload TEXT NOT NULL, result TEXT NOT NULL, archived INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS review_blocks(show_id TEXT NOT NULL,name TEXT NOT NULL,season INTEGER NOT NULL,
          episode INTEGER NOT NULL,reason TEXT NOT NULL,at TEXT NOT NULL,PRIMARY KEY(show_id,season,episode));
        CREATE TABLE IF NOT EXISTS review_retired(attempt TEXT PRIMARY KEY);
        CREATE TABLE IF NOT EXISTS review_released(attempt TEXT PRIMARY KEY, restored_ms INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS review_restores(id INTEGER PRIMARY KEY, at TEXT NOT NULL, scope TEXT NOT NULL, payload TEXT NOT NULL);
        """);
    public bool IsReviewBlocked(string show,int season=0,int episode=0){
        InitReview();
        using var c=Cmd("SELECT 1 FROM review_blocks WHERE show_id=$0 AND (season=0 OR (season=$1 AND episode=$2))",show,season,episode);
        return c.ExecuteScalar()!=null;
    }
    public List<ReviewBlock> ReviewBlocks(){
        InitReview();
        using var c=Cmd("SELECT show_id,name,season,episode,reason,at FROM review_blocks ORDER BY at DESC,season,episode");
        using var r=c.ExecuteReader();
        var rows=new List<ReviewBlock>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),r.GetString(4),r.GetString(5)));
        return rows;
    }
    public List<ReviewEvent> ReviewHistory(){
        InitReview();
        using var c=Cmd("SELECT id,at,payload,result,archived FROM review_events ORDER BY id");
        using var r=c.ExecuteReader();
        var rows=new List<ReviewEvent>();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),JsonSerializer.Deserialize<ReviewEvidence>(r.GetString(2))!,r.GetString(3),r.GetBoolean(4)));
        return rows;
    }
    public List<SubmissionRow> ReviewReceipts(){
        InitReview();
        var retired=new HashSet<string>();
        using(var c=Cmd("SELECT attempt FROM review_retired"))
        using(var r=c.ExecuteReader())while(r.Read())retired.Add(r.GetString(0));
        return Submissions().Where(x=>x.Account==SampleAccount && x.State=="accepted" && !retired.Contains(x.Attempt)).ToList();
    }
    // Retirement alone is not proof of failure. Release only the proven rejected
    // attempts from a restored block, and only after a fresh bound scan.
    IEnumerable<SubmissionRow> IntakeSubmissionGuards(){
        var rows=Submissions();
        if(!MigrationTable("review_released")||!MigrationTable("discovery"))return rows;
        var released=new HashSet<string>();
        using var q=Cmd("""
            SELECT r.attempt FROM review_released r
            JOIN review_retired t ON t.attempt=r.attempt
            JOIN offline_submissions s ON s.attempt=r.attempt AND s.account=$0 AND s.state='accepted'
            JOIN discovery d ON d.id=s.show_id AND d.season=s.season
            WHERE d.bound=1 AND d.status='可信' AND d.good_at>r.restored_ms
            """,SampleAccount);
        using var reader=q.ExecuteReader();
        while(reader.Read())released.Add(reader.GetString(0));
        return rows.Where(x=>!released.Contains(x.Attempt));
    }
    static bool Rejected(ReviewEvidence x)=>x.State is -2 or -50&&x.Terminal&&ReviewPolicy.Correctable(x);

    // Walk actual revision links, not the number of reports, recipe names, or
    // unrelated branches. Missing, corrected or pending parents invalidate proof.
    static int ChainFailures(ReviewEvidence item,Dictionary<string,ReviewEvidence> latest){
        var seen=new HashSet<string>();
        int failed=0;
        while(item.RevisionOf!=""){
            if(!seen.Add(item.Receipt.Attempt)||!latest.TryGetValue(item.RevisionOf,out var parent)||
                !ReviewPolicy.SameEpisode(item.Receipt,parent.Receipt)||!Rejected(parent))return 0;
            if(Rejected(item))failed++;
            item=parent;
        }
        return failed;
    }
    static ReviewDecision Decide(ReviewEvidence item,List<ReviewEvidence> history,bool enabled){
        var latest=history.Append(item).GroupBy(x=>x.Receipt.Attempt).ToDictionary(g=>g.Key,g=>g.Last());
        bool FromTraffic(ReviewEvidence x)=>history.Any(y=>y.Receipt.Attempt==x.RevisionOf && ReviewPolicy.Traffic(y));
        var traffic=latest.Values.Count(x=>FromTraffic(x)&&x.Terminal);
        var failed=ChainFailures(item,latest);
        ReviewDecision Status(string message)=>new(message,failed,traffic);
        if(latest.Values.Any(x=>x.State==0&&!ReviewPolicy.Traffic(x)))return Status("已有公开稿，结案");
        var affected=latest.Values.Any(ReviewPolicy.Traffic);
        if(affected){
            if(latest.Values.Any(x=>ReviewPolicy.Traffic(x)&&ReviewPolicy.RequiresManual(x)))return Status("仍公开，争议原因转人工");
            if(traffic>=2)return Status("仍公开，流量复核已达上限");
            if(latest.Values.Any(x=>FromTraffic(x)&&!x.Terminal&&x.State!=0))return Status("仍公开，修订稿待回查");
            var visible=latest.Values.Last(ReviewPolicy.Traffic);
            if(!enabled||!visible.SourceReady)return Status("仍公开，等待权限或源文件");
            return new("仍公开，待高优先级清空及额度核实",failed,traffic,true,true);
        }
        if(item.State is not (-2 or -50 or -4))return Status("在审或未知，等待回查");
        if(!ReviewPolicy.Correctable(item))return Status("人工核实原因，不自动重投");
        if(item.State==-4&&!history.Any(x=>x.Receipt.Attempt==item.Receipt.Attempt&&x.State==0))return Status("未核实先公开，人工处理");
        if(!item.Terminal)return Status("未确认终局，等待回查");
        if(item.State!=-4&&failed>=3)return new("三次修订终局失败，剔除本集",failed,traffic,Block:true);
        if(!enabled)return Status("未三开，不进入修订");
        if(!item.SourceReady)return Status("缺源，先补源");
        return new(item.State==-4?"锁定，人工短版复核":"待人工修正原因并复核",failed,traffic,true);
    }
    public IReadOnlyList<ReviewQueueItem> ReviewQueue(){
        var active=ReviewHistory().Where(x=>!x.Archived).Select(x=>x.Evidence);
        var enabled=Shows().Where(x=>x.Tracking&&x.Download&&x.Upload).Select(x=>x.Id).ToHashSet();
        var rows=new List<ReviewQueueItem>();
        var receipts=ReviewReceipts();
        var current=receipts.Select((x,i)=>(x,i)).GroupBy(t=>(t.x.Show,t.x.Season,t.x.Episode))
            .ToDictionary(g=>g.Key,g=>g.Last().i);
        var order=receipts.Select((x,i)=>(x.Attempt,i)).ToDictionary(x=>x.Attempt,x=>x.i);
        foreach(var group in active.GroupBy(x=>(x.Receipt.Show,x.Receipt.Season,x.Receipt.Episode))){
            var (show,season,episode)=group.Key;
            if(!enabled.Contains(show)||IsReviewBlocked(show,season,episode)||IsShowRemoved(show))continue;
            var history=group.ToList();
            var latest=history.OrderBy(x=>order[x.Receipt.Attempt]).Last();
            var decision=Decide(latest,history,true);
            if(decision.Candidate&&order[latest.Receipt.Attempt]==current[(show,season,episode)])rows.Add(new(show,season,episode,decision.Traffic));
        }
        return rows.OrderBy(x=>x.Traffic).ToList();
    }
    public ReviewDecision PreviewReview(ReviewEvidence item)=>ReviewCore(item,false);
    public ReviewDecision RecordReview(ReviewEvidence item)=>Atomic(()=>ReviewCore(item,true));
    ReviewDecision ReviewCore(ReviewEvidence item,bool save){
        var r=item.Receipt;
        var receipts=ReviewReceipts();
        if(!receipts.Contains(r)||IsShowRemoved(r.Show))
            throw new InvalidOperationException("须使用未剔除、未归档且身份一致的离线受理回执");
        if(string.IsNullOrWhiteSpace(item.Recipe)||item.Recipe.Length>240||item.Reason.Length>1000)
            throw new ArgumentException("请填写实际配方（1–240 字）及不超过 1000 字的原始理由");
        var show=Shows().Single(x=>x.Id==r.Show);
        var history=ReviewHistory().Where(x=>!x.Archived&&ReviewPolicy.SameEpisode(x.Evidence.Receipt,r)).Select(x=>x.Evidence).ToList();
        var prior=history.LastOrDefault(x=>x.Receipt==r);
        if(IsReviewBlocked(r.Show,r.Season,r.Episode)){
            if(prior==item&&ReviewBlocks().Any(x=>x.Show==r.Show&&x.Season==r.Season&&x.Episode==r.Episode))
                return Decide(item,history,false) with{Result="本集已剔除，重复回执未计次",Candidate=false};
            throw new InvalidOperationException("本集或本番已剔除。");
        }
        if(prior!=null&&(prior.RevisionOf!=item.RevisionOf||prior.Recipe!=item.Recipe))
            throw new InvalidOperationException("同次尝试不得更改修订来源或配方");
        var predecessor=receipts.TakeWhile(x=>x!=r).LastOrDefault(x=>ReviewPolicy.SameEpisode(x,r));
        if(prior==null&&item.RevisionOf==""&&predecessor!=null&&
            history.LastOrDefault(x=>x.Receipt==predecessor) is {} last&&Rejected(last))
            throw new InvalidOperationException("上一版已确认可修正终局，请明确关联该修订来源。");
        if(item.RevisionOf!=""&&prior==null){
            var source=history.LastOrDefault(x=>x.Receipt.Attempt==item.RevisionOf);
            if(source==null||source.Receipt!=predecessor||ReviewPolicy.RequiresManual(source)||
                (source.State==-4&&!history.Any(x=>x.Receipt==source.Receipt&&x.State==0))||
                !(ReviewPolicy.Traffic(source)||(source.Terminal&&ReviewPolicy.Correctable(source))))
                throw new InvalidOperationException("修订须关联本轮同集上一版的可修正终局或流量受影响稿");
        }
        var verdict=Decide(item,history,show.Tracking&&show.Download&&show.Upload);
        if(receipts.Last(x=>ReviewPolicy.SameEpisode(x,r))!=r)
            verdict=verdict with{Candidate=false,Block=false,Result="已有更新版本，旧回查仅记入历史"};
        // An intervening correction may have completed an otherwise identical
        // terminal report's chain. Require the current report to be confirmed
        // again; an older report on its own may never cause the exclusion.
        if(!save||prior==item&&!verdict.Block)return verdict;
        var now=DateTimeOffset.UtcNow.ToString("O");
        if(prior!=item)
            Exec("INSERT INTO review_events(at,show_id,attempt,payload,result) VALUES($0,$1,$2,$3,$4)",now,r.Show,r.Attempt,JsonSerializer.Serialize(item),verdict.Result);
        Event("OFFLINE_REVIEW",$"{r.Show} S{r.Season}E{r.Episode} {r.Attempt} {verdict.Result}");
        if(verdict.Block){
            Exec("INSERT INTO review_blocks VALUES($0,$1,$2,$3,$4,$5)",r.Show,show.Local,r.Season,r.Episode,item.Reason,now);
            if(ReviewBlocks().Count(x=>x.Show==r.Show&&x.Season>0)>=3){
                Exec("INSERT INTO review_blocks VALUES($0,$1,0,0,$2,$3)",r.Show,show.Local,"三个不同集终局弃投",now);
                Exec("UPDATE shows SET tracking=0,download=0,upload=0 WHERE id=$0",r.Show);
                Event("OFFLINE_REVIEW_BLOCK",r.Show+" 已三关");
                RetireReviewWork(r.Show,0,0,now);
            }else RetireReviewWork(r.Show,r.Season,r.Episode,now);
        }
        return verdict;
    }
    public List<string> ReviewRestores(){
        InitReview();
        var rows=new List<string>();
        using var c=Cmd("SELECT at,scope,payload FROM review_restores ORDER BY id DESC");
        using var r=c.ExecuteReader();
        while(r.Read()){
            var b=JsonSerializer.Deserialize<ReviewBlock>(r.GetString(2))!;
            rows.Add($"{r.GetString(0)[..19]} · {r.GetString(1)} · {b.Label}");
        }
        return rows;
    }
    public void RestoreReviewEpisode(ReviewBlock expected){
        if(expected.Season<=0||expected.Episode<=0)throw new InvalidOperationException("请选择单集剔除记录。");
        RestoreScope(expected.Show,expected,null);
    }
    public void RestoreReview(string show,IReadOnlyList<ReviewBlock>? expected=null)=>RestoreScope(show,null,expected);
    void RestoreScope(string show,ReviewBlock? episode,IReadOnlyList<ReviewBlock>? expected)=>Atomic(()=>{
        InitReview();InitSubmissions();
        if(episode==null&&FinalTrackingBlocked(show))
            throw new InvalidOperationException("该番已最终停投。请先在投稿工作台的“停投与恢复”核对，未恢复追踪或清除单集记录。");
        var blocks=ReviewBlocks().Where(x=>x.Show==show).ToList();
        if(IsShowRemoved(show)||blocks.Count==0||expected!=null&&!blocks.SequenceEqual(expected))
            throw new InvalidOperationException("剔除范围已变化，请刷新后核对。");
        if(episode!=null){
            if(!blocks.Contains(episode))throw new InvalidOperationException("该集记录已变化，请刷新后核对。");
            if(blocks.Any(x=>x.Season==0))throw new InvalidOperationException("整番已剔除，不能单独解除这一集。");
            blocks=[episode];
        }
        var now=DateTimeOffset.UtcNow;
        var scope=episode==null?"整番恢复，仅开追踪":"单集恢复，权限不变";
        var latest=ReviewHistory().Where(x=>x.Evidence.Receipt.Show==show&&!x.Archived)
            .GroupBy(x=>x.Evidence.Receipt.Attempt).Select(g=>g.Last().Evidence).ToList();
        foreach(var b in blocks){
            Exec("INSERT INTO review_restores(at,scope,payload) VALUES($0,$1,$2)",now.ToString("O"),scope,JsonSerializer.Serialize(b));
            var group=latest.Where(e=>e.Receipt.Season==b.Season&&e.Receipt.Episode==b.Episode).ToDictionary(e=>e.Receipt.Attempt);
            // Never relax protection on unrelated, pending or public submissions.
            if(!group.Values.Any(e=>Rejected(e)&&ChainFailures(e,group)>=3))continue;
            foreach(var e in group.Values.Where(Rejected))
                Exec("INSERT OR IGNORE INTO review_released VALUES($0,$1)",e.Receipt.Attempt,now.ToUnixTimeMilliseconds());
        }
        Exec("""
            INSERT OR IGNORE INTO review_retired SELECT attempt FROM offline_submissions
            WHERE show_id=$0 AND account=$1 AND ($2=0 OR (season=$2 AND episode=$3))
            """,show,SampleAccount,episode?.Season??0,episode?.Episode??0);
        Exec("UPDATE review_events SET archived=1 WHERE show_id=$0 AND attempt IN (SELECT attempt FROM review_retired)",show);
        Exec("DELETE FROM review_blocks WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2))",show,episode?.Season??0,episode?.Episode??0);
        if(episode==null)Exec("UPDATE shows SET tracking=1,download=0,upload=0 WHERE id=$0",show);
        Event("OFFLINE_REVIEW_RESTORE",show+" "+scope+(episode==null?"":$" S{episode.Season}E{episode.Episode}"));
        return true;
    });
}
