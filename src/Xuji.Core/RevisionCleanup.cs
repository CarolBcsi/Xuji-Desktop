using System.Text.Json;

namespace Xuji.Core;

// Separate synthetic catalogue for the repair exercise. Immutable receipts,
// the publication simulator and the original media are never cleanup targets.
public sealed record RevisionListing(SubmissionRow Receipt,string Title,bool Public,int? Position);
public sealed record RevisionCleanupQuote(long RevisionId,long Generation,long Reviewed,RevisionListing Old,
    RevisionListing New,string Catalogue,DateTimeOffset Seen){
    public string Label=>$"{Old.Receipt.Show} S{Old.Receipt.Season}E{Old.Receipt.Episode} · 排序 {New.Position}\n"+
        $"旧：{Old.Title} · {Old.Receipt.Aid} / {Old.Receipt.Bvid} · 尝试 {Old.Receipt.Attempt}\n"+
        $"新：{New.Title} · {New.Receipt.Aid} / {New.Receipt.Bvid} · 尝试 {New.Receipt.Attempt}";
}
public sealed record RevisionCleanupTask(string Ticket,RevisionCleanupQuote Quote,string State,string Note){
    public string Label=>$"{Quote.Old.Receipt.Bvid} → {Quote.New.Receipt.Bvid} · {State} · {Note}";
}
public sealed partial class Store {
    void InitReplacementDemo()=>Exec("""
        CREATE TABLE IF NOT EXISTS fixture_repair_listing(
           attempt TEXT PRIMARY KEY, row_json TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS fixture_repair_action(
           ticket TEXT PRIMARY KEY, old_attempt TEXT NOT NULL UNIQUE, new_attempt TEXT NOT NULL, before_json TEXT NOT NULL);
        """);
    List<RevisionListing> DemoListing(){
        var result=new List<RevisionListing>();
        if(!MigrationTable("fixture_repair_listing"))return result;
        using var c=Cmd("SELECT attempt,row_json FROM fixture_repair_listing ORDER BY attempt");
        using var rows=c.ExecuteReader();
        while(rows.Read()){
            var line=JsonSerializer.Deserialize<RevisionListing>(rows.GetString(1));
            if(line?.Receipt==null||line.Receipt.Attempt!=rows.GetString(0)||string.IsNullOrWhiteSpace(line.Title))
                throw new InvalidDataException("演练档案身份错误。");
            result.Add(line);
        }
        return result;
    }
    Store ReplacementDemo(){
        var file=db.DataSource+".simulated-platform.db";
        if(!File.Exists(file))throw new InvalidOperationException("缺少独立模拟平台库，不创建替代库。");
        return new Store(file);
    }
    (SubmissionRow Replacement,long Reviewed) CleanupIdentity(Store remote,RevisionRow row,bool writing){
        var old=row.Target.Old;
        var show=Shows().SingleOrDefault(s=>s.Id==old.Show);
        if(writing&&(Control().Intent!="simulation"||Dispatch().Mode!=WorkMode.Auto||
            show is not {Tracking:true,Download:true,Upload:true}||IsTransferOnly()||
            IsShowRemoved(old.Show)||MigrationExcluded(old.Show)||IsReviewBlocked(old.Show,old.Season,old.Episode)||
            !CanRunScope("upload",old.Show)||QuotaFor(SampleAccount)!=null))
            throw new InvalidOperationException("请核对运行模式、三项权限、暂停和额度。");
        var receipt=Submissions().Where(x=>ReviewPolicy.SameEpisode(x,old)).ToList();
        var next=receipt.LastOrDefault();
        if(!remote.MigrationTable("fixture_receipts")||!RevisionRows().Contains(row)||row.State!="回读一致"||row.Proof is not {} proof||row.Target!=proof.Target||
           old.Account!=SampleAccount||next==null||receipt.Count<2||receipt[^2]!=old||
           (next.Attempt,next.Bvid,next.Version)!=(row.Attempt,row.Bvid,proof.Version)||
           proof.Version!=RevisionVersion(row.Target,proof.Value,proof.Digest,proof.CoverDigest)||
           !ExactRevisionReceipt(remote,old)||!ExactRevisionReceipt(remote,next)||remote.ReadRevisionPayload(next.Attempt)!=Payload(proof))
            throw new InvalidOperationException("新旧稿 ID、季集、尝试或修订内容变化。");
        var history=ReviewHistory().Where(x=>!x.Archived).ToArray();
        var latest=history.LastOrDefault(x=>x.Evidence.Receipt==next);
        if(history.LastOrDefault(x=>x.Evidence.Receipt==old)!=row.Target.Entry||!Rejected(row.Target.Entry.Evidence)||
           latest?.Evidence.State!=0||latest.Evidence.RevisionOf!=old.Attempt||
           ReviewPolicy.Traffic(latest.Evidence)||ReviewPolicy.RequiresManual(latest.Evidence)||
           System.Text.RegularExpressions.Regex.IsMatch(latest.Evidence.Reason,@"未公开|不公开|已下架|已锁定|仅自见|[?？]"))
            throw new InvalidOperationException("须先核对旧稿终局，并在审核中心登记新稿明确公开。");
        if(remote.MigrationTable("sample_public")){
            using var q=remote.Cmd("SELECT 1 FROM sample_public WHERE attempt=$0",old.Attempt);
            if(q.ExecuteScalar()!=null)throw new InvalidOperationException("原稿仍在其他模拟公开档案中，禁止处置。");
        }
        return (next,latest.Id);
    }
    static bool SameCatalogue(SubmissionRow a,SubmissionRow b)=>(a.Account,a.Show,a.Season)==(b.Account,b.Show,b.Season);
    // Explicit exercise setup only, never called during preview, execution or recovery.
    public void StageCleanupDemo(RevisionRow row,string oldTitle,string newTitle)=>Atomic(()=>{
        using var remote=ReplacementDemo();
        return remote.Atomic(()=>{
            var (next,_)=CleanupIdentity(remote,row,true);
            var old=row.Target.Old;
            var first=oldTitle.Trim();var last=newTitle.Trim();
            if(new[]{first,last}.Any(x=>x.Length is 0 or >80||x.Any(char.IsControl))||
               row.Target.Field=="标题"&&last!=row.Proof!.Value)
                throw new InvalidOperationException("演练标题应为 1–80 字；修订标题须与回读一致。");
            remote.InitReplacementDemo();
            var items=remote.DemoListing().Where(x=>SameCatalogue(x.Receipt,old)).ToList();
            using var exists=remote.Cmd("SELECT 1 FROM fixture_repair_action WHERE old_attempt=$0",old.Attempt);
            if(exists.ExecuteScalar()!=null||items.Any(x=>ReviewPolicy.SameEpisode(x.Receipt,old)))
                throw new InvalidOperationException("本集演练已登记，不能覆盖既有档案。");
            var pos=items.Count(x=>x.Public)+1;
            if(items.Any(x=>x.Public&&x.Receipt.Episode>=old.Episode))
                throw new InvalidOperationException("请按季集升序准备演练，不改动已确认顺序。");
            foreach(var item in new[]{new RevisionListing(old,first,false,null),new RevisionListing(next,last,true,pos)})
                remote.Exec("INSERT INTO fixture_repair_listing VALUES($0,$1)",item.Receipt.Attempt,JsonSerializer.Serialize(item));
            Event("CLEANUP_DEMO",old.Attempt+" → "+next.Attempt);
            return true;
        });
    });
    static string CatalogueHash(IEnumerable<RevisionListing> lines)=>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(lines.OrderBy(x=>x.Receipt.Attempt,StringComparer.Ordinal))));
    RevisionCleanupQuote CheckReplacement(Store remote,RevisionRow row,RevisionCleanupTask? readback=null){
        var (next,reviewed)=CleanupIdentity(remote,row,readback==null);
        var old=row.Target.Old;
        var all=remote.DemoListing();
        bool Conflicts(SubmissionRow item,SubmissionRow target)=>item!=target&&
            (item.Attempt==target.Attempt||item.Aid==target.Aid||item.Bvid==target.Bvid);
        if(all.Any(x=>Conflicts(x.Receipt,old)||Conflicts(x.Receipt,next)))
            throw new InvalidOperationException("原始投稿标识被其他记录占用或改绑。");
        var list=all.Where(x=>SameCatalogue(x.Receipt,old)).ToList();
        var predecessor=list.SingleOrDefault(x=>x.Receipt.Attempt==old.Attempt);
        var current=list.SingleOrDefault(x=>x.Receipt.Attempt==next.Attempt);
        var members=list.Where(x=>x.Public).OrderBy(x=>x.Receipt.Episode).ToArray();
        var accepted=Submissions().Where(x=>x.State=="accepted").ToHashSet();
        if(list.Any(x=>!accepted.Contains(x.Receipt))||members.Any(x=>!ExactRevisionReceipt(remote,x.Receipt)))
            throw new InvalidOperationException("同季档案与受理回执不一致。");
        if(current is not {Public:true,Position:>0}||current.Receipt!=next||
           !members.Select(x=>x.Position).SequenceEqual(Enumerable.Range(1,members.Length).Select(x=>(int?)x))||
           members.DistinctBy(x=>x.Receipt.Episode).Count()!=members.Length||list.Any(x=>!x.Public&&x.Position!=null)||
           list.DistinctBy(x=>x.Receipt.Aid).Count()!=list.Count||list.DistinctBy(x=>x.Receipt.Bvid).Count()!=list.Count)
            throw new InvalidOperationException("新稿非公开、未入集、顺序或成员身份不符。");
        var outcome=ReviewPolicy.Cleanup(old,next,predecessor?.Receipt,current.Receipt,true,true,true,readback!=null);
        if(readback==null){
            if(predecessor is not {Public:false}||predecessor.Receipt!=old||!outcome.StartsWith("可人工"))
                throw new InvalidOperationException("旧稿缺失、仍公开或目标已变。");
            if(TitleKey(predecessor.Title)==TitleKey(current.Title))
                throw new InvalidOperationException("新旧标题相同，不能处置。");
        }else{
            using var c=remote.Cmd("SELECT before_json FROM fixture_repair_action WHERE ticket=$0 AND old_attempt=$1 AND new_attempt=$2",readback.Ticket,old.Attempt,next.Attempt);
            if(predecessor!=null||outcome!="回查通过"||c.ExecuteScalar() as string!=JsonSerializer.Serialize(readback.Quote))
                throw new InvalidOperationException("未确认原操作回执或原稿仍在，不重复执行。");
            predecessor=readback.Quote.Old;
            list.Add(predecessor);
        }
        return new(row.Id,Control().Generation,reviewed,predecessor,current,CatalogueHash(list),DateTimeOffset.UtcNow);
    }
    public RevisionCleanupQuote PreviewCleanup(RevisionRow row){
        try{
            using var remote=ReplacementDemo();
            return Atomic(()=>remote.Atomic(()=>CheckReplacement(remote,row)));
        }catch(Exception e)when(e is InvalidOperationException or InvalidDataException){
            Event("CLEANUP_SKIPPED",$"#{row.Id} 跳过：{e.Message}");throw;
        }
    }
    public List<RevisionCleanupTask> CleanupTasks(){
        var rows=new List<RevisionCleanupTask>();
        if(!MigrationTable("repair_cleanup"))return rows;
        using var c=Cmd("SELECT ticket,quote,state,note FROM repair_cleanup ORDER BY rowid DESC");
        using var r=c.ExecuteReader();
        while(r.Read())rows.Add(new(r.GetString(0),JsonSerializer.Deserialize<RevisionCleanupQuote>(r.GetString(1))!,r.GetString(2),r.GetString(3)));
        return rows;
    }
    // Persist intent first. The remote mutation + marker commit together.
    // Any crash from this point is handled exclusively by an independent readback.
    public RevisionCleanupTask ApplyCleanup(RevisionCleanupQuote quote,bool authorized,bool deleteFirst=false){
        if(!authorized||deleteFirst)throw new InvalidOperationException("须逐稿授权。历史先删例外仅供人工核实，本演练不执行。");
        var ticket=Guid.NewGuid().ToString("N");
        Atomic(()=>{
            Exec("""
                CREATE TABLE IF NOT EXISTS repair_cleanup(ticket TEXT PRIMARY KEY,revision_id INTEGER NOT NULL,
                    quote TEXT NOT NULL,state TEXT NOT NULL,note TEXT NOT NULL);
                CREATE UNIQUE INDEX IF NOT EXISTS repair_cleanup_once ON repair_cleanup(revision_id) WHERE state<>'已跳过';
                """);
            if(CleanupTasks().Any(x=>x.Quote.RevisionId==quote.RevisionId&&x.State!="已跳过"))
                throw new InvalidOperationException("已有处置记录，只可回查。");
            Exec("INSERT INTO repair_cleanup VALUES($0,$1,$2,'待回查','已逐稿确认，未核实结果前不再执行')",ticket,quote.RevisionId,JsonSerializer.Serialize(quote));
            Event("CLEANUP_CONFIRMED",ticket+" "+quote.Old.Receipt.Attempt);return true;
        });
        Atomic(()=>{
            using var remote=ReplacementDemo();
            var intent=CleanupTasks().SingleOrDefault(x=>x.Ticket==ticket);
            if(intent?.State!="待回查"||intent.Quote!=quote)
                throw new InvalidOperationException("任务已变化，仅允许回查。");
            var skip=remote.Atomic(()=>{
                var row=RevisionRows().SingleOrDefault(x=>x.Id==quote.RevisionId);
                if(row==null)return "修订单缺失";
                RevisionCleanupQuote current;
                try{current=CheckReplacement(remote,row);}
                catch(Exception e)when(e is InvalidDataException or InvalidOperationException){return e.Message;}
                if(current with{Seen=quote.Seen}!=quote||current.Seen<quote.Seen||current.Seen-quote.Seen>TimeSpan.FromMinutes(5))
                    return "预览过期、身份或顺序已变化";
                using var drop=remote.Cmd("DELETE FROM fixture_repair_listing WHERE attempt=$0 AND row_json=$1",quote.Old.Receipt.Attempt,JsonSerializer.Serialize(quote.Old));
                if(drop.ExecuteNonQuery()!=1)return "旧稿记录已变";
                remote.Exec("INSERT INTO fixture_repair_action VALUES($0,$1,$2,$3)",ticket,quote.Old.Receipt.Attempt,quote.New.Receipt.Attempt,JsonSerializer.Serialize(quote));
                return "";
            });
            if(skip!=""){
                Exec("UPDATE repair_cleanup SET state='已跳过',note=$0 WHERE ticket=$1",skip,ticket);
                Event("CLEANUP_SKIPPED",ticket+" "+skip);
            }
            return true;
        });
        return CleanupTasks().Single(x=>x.Ticket==ticket);
    }
    public RevisionCleanupTask RecheckCleanup(string ticket)=>Atomic(()=>{
        var task=CleanupTasks().Single(x=>x.Ticket==ticket);
        if(task.State is not ("待回查" or "待核实"))return task;
        string state="回查通过",note="模拟旧稿已不在，新稿仍公开并按集号在位。";
        try{
            var row=RevisionRows().Single(x=>x.Id==task.Quote.RevisionId);
            using var remote=ReplacementDemo();
            var observed=remote.Atomic(()=>CheckReplacement(remote,row,task));
            if(observed with{Generation=task.Quote.Generation,Seen=task.Quote.Seen}!=task.Quote)
                throw new InvalidOperationException("回读对象与确认时不一致。");
        }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or IOException){
            state="待核实";note=e.Message;
        }
        Exec("UPDATE repair_cleanup SET state=$0,note=$1 WHERE ticket=$2",state,note,ticket);
        Event("CLEANUP_READBACK",ticket+" "+state+" "+note);
        return task with{State=state,Note=note};
    });
}

