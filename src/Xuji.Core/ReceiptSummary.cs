using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record ReceiptLine(string Day,string Show,int? Season,int Episode,long Aid,string Bvid,
    bool Accepted,string State,string Position,string Note){
    public bool Reviewing=>State=="在审";
    public bool Published=>State=="公开";
    public bool Joined=>Published&&(Position=="顺序一致"||Position.StartsWith("位置 ",StringComparison.Ordinal));
    public bool Sorted=>Joined&&Position=="顺序一致";
    public bool Issue=>Note!="";
    public string AcceptedText=>Accepted?"已受理":"未确认";
}
public sealed record ReceiptDay(string Day,int Accepted,int Reviewing,int Published,int Joined,int Sorted,int Issues);
public sealed record ReceiptOverview(string Source,ReceiptLine[] Rows,ReceiptDay[] Days,int Duplicates){
    public ReceiptDay Total=>ReceiptSummary.Tally("全部",Rows);
}

public static class ReceiptSummary {
    public static string ShanghaiDay(DateTimeOffset completed)=>completed.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    public static ReceiptDay Tally(string day,IReadOnlyCollection<ReceiptLine> rows)=>new(day,
        rows.Count(x=>x.Accepted),rows.Count(x=>x.Reviewing),rows.Count(x=>x.Published),
        rows.Count(x=>x.Joined),rows.Count(x=>x.Sorted),rows.Count(x=>x.Issue));
    static bool Valid(long aid,string bvid)=>aid is >0 and <=9007199254740991&&Regex.IsMatch(bvid??"",@"\ABV[A-Za-z0-9]{10}\z");
    // Deduplicate before grouping by completion day. A conflicting ID must never
    // manufacture a second success, even when the second record crosses midnight.
    static ReceiptOverview Build(string source,IEnumerable<(string Account,ReceiptLine Line)> input){
        var all=input.ToArray();
        var counted=all.Where(x=>x.Line.Accepted).ToArray();
        var aliases=counted.ToLookup(x=>(x.Account,x.Line.Bvid),x=>x.Line.Aid);
        var rows=all.Where(x=>!x.Line.Accepted).Select(x=>x.Line).ToList();
        foreach(var group in counted.GroupBy(x=>(x.Account,x.Line.Aid))){
            var line=group.First().Line;
            if(group.Any(x=>x.Line!=line||aliases[(x.Account,x.Line.Bvid)].Any(a=>a!=line.Aid)))
                line=line with{Day="待核日",Accepted=false,State="冲突",Position="—",Note="重复 ID 对应不同回执或状态，请逐条核实"};
            rows.Add(line);
        }
        var sorted=rows.OrderByDescending(x=>x.Day).ThenBy(x=>x.Show).ThenBy(x=>x.Season).ThenBy(x=>x.Episode).ToArray();
        return new(source,sorted,sorted.GroupBy(x=>x.Day).Select(g=>Tally(g.Key,g.ToArray())).ToArray(),all.Length-sorted.Length);
    }

    public static ReceiptOverview FromHistory(ArchiveLedger ledger,ArchiveReport? report=null){
        var lookup=report?.Rows.Where(x=>x.Index!=null).ToLookup(x=>(x.Index,x.Aid,x.Bvid,x.Day));
        ReceiptLine Map(ArchiveLegacy x){
            var valid=x.ReceiptValid&&x.SubmittedAt!=null&&Valid(x.Aid,x.Bvid);
            var day=valid?x.Day:"待核日";
            ReceiptLine Row(string state,string position,string note)=>new(day,x.SiteId,x.Season,x.Episode,x.Aid,x.Bvid,valid,state,position,note);
            if(!valid)return Row("回执异常","—","缺少有效受理码、时间或双 ID");
            if(x.Problem!="")return Row("历史待核","—",x.Problem);
            if(report==null)return Row("未回查","—","仅历史回执，需导入完整清单");
            if(!report.Complete)return Row("待刷新","—",report.Summary);
            var hits=lookup![(x.Index,x.Aid,x.Bvid,x.Day)].ToArray();
            if(hits.Length!=1||hits[0].Receipt!="字段一致"||hits[0].Collection!=x.Collection||hits[0].Episode!=x.Episode||
               hits[0].SiteId!=x.SiteId||hits[0].Season!=x.Season)return Row("待核实","—","清单与历史身份不一致");
            var hit=hits[0];
            return Row(hit.State,hit.Order,hit.Status is "清单一致" or "在审" or "处理中" or "转码中"?"":hit.Status+" · "+hit.Next);
        }
        return Build(report==null?"历史副本":"历史副本与手工清单",ledger.Rows.Select(x=>("",Map(x))));
    }

    public static ReceiptOverview FromJournal(IEnumerable<(SubmissionRow Row,DateTimeOffset? At)> journal,
        IEnumerable<SeasonAudit> audits,IEnumerable<CollectionSnapshot> snapshots,DateTimeOffset now){
        var audit=audits.ToLookup(x=>(x.Show,x.Season));
        var views=snapshots.ToLookup(x=>(x.Account,x.Show,x.Season));
        var plans=new Dictionary<(string,string,int),CollectionPlan>();
        ReceiptLine Map(SubmissionRow row,DateTimeOffset? at){
            bool accepted=row.State=="accepted"&&at is {} whenAt&&whenAt<=now&&whenAt.Year is >=1970 and <9999&&
                ShanghaiDay(whenAt)==row.AcceptedDay&&Valid(row.Aid,row.Bvid)&&!string.IsNullOrWhiteSpace(row.Account)&&
                !string.IsNullOrWhiteSpace(row.Attempt)&&!string.IsNullOrWhiteSpace(row.Show)&&row.Season>0&&row.Episode>0;
            ReceiptLine Row(string state,string position,string note)=>new(accepted?row.AcceptedDay:"待核日",row.Show,row.Season,row.Episode,row.Aid,row.Bvid,accepted,state,position,note);
            if(!accepted)return Row("未确认","—",row.State switch{
                "intent" or "unknown"=>"未收到唯一回执，先回账","throttled"=>"额度暂缓，等待复核",
                "retry_ready"=>"等待重新受理","rejected"=>"模拟提交被拒",_=>"完成时间、身份或回执异常"});
            var checks=audit[(row.Show,row.Season)].ToArray();
            if(checks.Length!=1||checks[0].Failures>0||checks[0].Checked is not {} time)
                return Row("待核实","—","等待有效的整季复核");
            if(time>now||time.ToUnixTimeMilliseconds()<at?.ToUnixTimeMilliseconds()||now-time>TimeSpan.FromMinutes(40))
                return Row("待刷新","—","巡检时间异常、早于受理或已超过 40 分钟");
            var key=(row.Account,row.Show,row.Season);
            var local=views[key].ToArray();
            if(local.Length!=1)return Row("待核实","—","模拟档案缺失、重复或回读失败");
            var snap=local[0];
            if(!plans.TryGetValue(key,out var plan))plans[key]=plan=CollectionReview.Analyze(snap,now);
            if(!plan.Verified)return Row("待刷新","—",plan.Reason);
            var check=checks[0];
            if(check.Pending!=snap.Archives.Count(x=>x.State=="review")||check.Published!=plan.Order.Length||check.Members!=snap.MemberCount)
                return Row("待刷新","—","当前模拟档案与巡检数量不符");
            var entry=snap.Archives.SingleOrDefault(x=>x.Aid==row.Aid&&x.Bvid==row.Bvid&&x.Episode==row.Episode);
            if(entry==null)return Row("待核实","—","档案与回执身份不符");
            if(entry.State=="review")return Row("在审","—","");
            if(entry.State!="public")return Row("未公开","—","请核对退回或锁定原因");
            var match=plan.Rows.Single(x=>x.Aid==entry.Aid);
            if(match.Current==null)return Row("公开","未入集","公开稿尚未补入合集");
            if(match.Current!=match.Proposed)return Row("公开",$"位置 {match.Current} → {match.Proposed}","位置不一致");
            return Row("公开","顺序一致","");
        }
        return Build("本机模拟",journal.Select(x=>(x.Row.Account,Map(x.Row,x.At))));
    }
}

public sealed partial class Store {
    // Do not create or initialize a missing simulated platform when viewing statistics.
    private Store(SqliteConnection summaryReader){db=summaryReader;}
    public ReceiptOverview SummarizeReceipts(DateTimeOffset now){
        var journal=new List<(SubmissionRow Row,DateTimeOffset? At)>();
        var audits=new List<SeasonAudit>();
        var snapshots=new List<CollectionSnapshot>();
        ReadHome(()=>{
            var rows=Submissions();
            var times=new Dictionary<string,DateTimeOffset?>();
            using(var cmd=Cmd("SELECT attempt,accepted_at FROM offline_submissions WHERE state='accepted'"))
            using(var r=cmd.ExecuteReader())while(r.Read())
                times[r.GetString(0)]=DateTimeOffset.TryParseExact(r.GetString(1),"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)?t:null;
            journal.AddRange(rows.Select(row=>(row,times.GetValueOrDefault(row.Attempt))));
            audits=SeasonAudits();
            var path=db.DataSource+".simulated-platform.db";
            if(!File.Exists(path)||audits.Count==0)return;
            try{
                MediaEngine.RejectLinks(path);
                using var platform=new Store(new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=path,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=2}.ToString()));
                platform.db.Open();
                platform.Exec("BEGIN");
                var deliveries=Deliveries().Where(d=>d.State=="回读一致").ToLookup(d=>(d.Show,d.Season));
                foreach(var audit in audits){
                    var selected=deliveries[(audit.Show,audit.Season)].FirstOrDefault();
                    if(selected==null||audit.Checked==null)continue;
                    try{snapshots.Add(ReadSampleArchive(platform,selected) with{Captured=now});}
                    catch(Exception e)when(e is InvalidOperationException or ArgumentException or FormatException or SqliteException){}
                }
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or SqliteException){}
        });
        return ReceiptSummary.FromJournal(journal,audits,snapshots,now);
    }
}
