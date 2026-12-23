using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;

public sealed record MigrationReviewEvent(long Id,string Key,string Evidence,bool Keep,string At){
    public string Action=>Keep?"保留隔离":"撤回复核";
}
public sealed record MigrationReviewItem(string Key,string Kind,string Reason,string Source,string Detail,
    string Evidence,string Fingerprint,string Block,MigrationReviewEvent[] Events){
    public bool Reviewed=>Events.LastOrDefault() is {Keep:true} last&&last.Evidence==Evidence&&Block=="";
    public string State=>Block!=""?"依据异常":Reviewed?"保留隔离":"待复核";
    public string LastAction=>Events.Length==0?"—":Events[^1].Action;
}
public sealed record MigrationReviewBoard(MigrationReviewItem[] Items,string Block){
    public int Confirmed=>Items.Count(x=>x.Reviewed);
    public int Pending=>Items.Count(x=>!x.Reviewed&&x.Block=="");
    public int Invalid=>Items.Count(x=>x.Block!="");
    public IEnumerable<MigrationReviewItem> Filter(string reason="",string kind="",string state="",string search=""){
        var query=search.Trim();
        return Items.Where(x=>(reason==""||x.Reason==reason)&&(kind==""||x.Kind==kind)&&(state==""||x.State==state)
            &&(query==""||$"{x.Key} {x.Source} {x.Detail} {x.Reason}".Contains(query,StringComparison.OrdinalIgnoreCase)));
    }
}

// These receipts only acknowledge retaining isolation. A receipt never replaces
// an orphan flag, release decision, permission, or migration source of truth.
public sealed partial class Store {
    static string ReviewDigest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    List<MigrationReviewEvent> ReviewReceiptsForMigration(){
        var events=new List<MigrationReviewEvent>();
        if(!MigrationTable("migration_review_events"))return events;
        using var cmd=Cmd("SELECT id,key,evidence,keep,at FROM migration_review_events ORDER BY id");
        using var r=cmd.ExecuteReader();
        while(r.Read()){
            if(r.GetInt64(3) is not (0 or 1))throw new InvalidDataException("复核事件值异常，须核对备份。");
            events.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetBoolean(3),r.GetString(4)));
        }
        return events;
    }
    MigrationReviewBoard ReadMigrationBoard(MigrationReport? report,CancellationToken token){
        var facts=MigrationLedger().Where(x=>x.Orphan).ToDictionary(x=>x.Kind+"/"+x.Key);
        var reasons=MigrationSemantics().Where(x=>x.Group=="孤儿依据").ToDictionary(x=>x.Key,x=>x.Detail);
        var history=ReviewReceiptsForMigration().ToLookup(x=>x.Key);
        var block=report switch {
            null=>"只读进度。请选择迁移时的隔离副本，核对一致后才可操作。",
            { Conflicts:>0 } or { SemanticConflicts:>0 }=>"副本与本机存在迁移冲突，保留原账，请先查看迁移报告。",
            { Added:>0 } or { SemanticAdded:>0 }=>"副本有未合并条目，请先在迁移页核对。",
            _ when report.Semantics.Any(x=>x.Group=="孤儿依据"&&x.Result!="相同")
                ||report.Differences.Any(x=>x.Result=="目标独有"&&facts.ContainsKey(x.Group+"/"+x.Key))
                =>"副本未覆盖本机孤儿凭据与依据，禁止复核。",
            _=>""
        };
        var rows=new List<MigrationReviewItem>();
        foreach(var key in facts.Keys.Union(reasons.Keys).Union(history.Select(g=>g.Key)).Order(StringComparer.Ordinal)){
            token.ThrowIfCancellationRequested();
            var fact=facts.GetValueOrDefault(key);
            var reason=reasons.GetValueOrDefault(key)??"";
            var events=history[key].ToArray();
            var evidence=ReviewDigest(new{fact,reason});
            var issue=fact==null?"缺少对应的孤儿凭据":reason==""?"未留存孤儿依据，请先补齐历史语义":
                events.Where((e,i)=>e.Evidence!=evidence||e.Keep!=(i%2==0)).Any()?"凭据或复核事件链变化，须核对备份":"";
            var proof=block==""&&issue==""?ReviewDigest(new{report!.Fingerprint,key,evidence,events}):"";
            var group=reason.Split(" · ",2)[0];
            rows.Add(new(key,fact?.Kind??"缺失",group==""?"缺少依据":group,fact?.Source??"",
                fact?.Detail??"",evidence,proof,issue,events));
        }
        return new(rows.ToArray(),block);
    }

    // PreviewMigration has its own read transaction. data_version is compared
    // on this same connection under BEGIN IMMEDIATE before appending any receipt.
    MigrationReviewBoard ReviewTransaction(string? directory,CancellationToken token,Action<MigrationReviewBoard>? change){
        token.ThrowIfCancellationRequested();
        long Version()=>Convert.ToInt64(Raw(db,"PRAGMA data_version"));
        var generation=Version();
        var report=directory==null?null:PreviewMigration(directory,token);
        return Atomic(()=>{
            token.ThrowIfCancellationRequested();
            if(generation!=Version())throw new InvalidOperationException("资料库在核对期间已有变动，请刷新。");
            var board=ReadMigrationBoard(report,token);
            if(change==null)return board;
            if(report==null||board.Block!=""||Control().Intent!="stopped")
                throw new InvalidOperationException(board.Block!=""?board.Block:"请停止队列并重新核对副本。");
            change(board);
            var updated=ReadMigrationBoard(report,token);
            token.ThrowIfCancellationRequested();
            return updated;
        });
    }
    public MigrationReviewBoard MigrationReviews(string? directory=null,CancellationToken token=default)=>
        ReviewTransaction(directory,token,null);

    public MigrationReviewBoard SetMigrationReview(string directory,string key,string fingerprint,bool keep,CancellationToken token=default){
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        return ReviewTransaction(directory,token,board=>{
            var row=board.Items.SingleOrDefault(x=>x.Key==key)??throw new InvalidOperationException("找不到所选孤儿凭据。");
            if(row.Block!="")throw new InvalidOperationException(row.Block);
            if(row.Fingerprint!=fingerprint)throw new InvalidOperationException("副本、资料库或该条复核记录已变化，请刷新后逐条确认。");
            if(row.Reviewed==keep)throw new InvalidOperationException(keep?"本条已复核。":"本条尚未复核，不能撤回。");
            Exec("""
                CREATE TABLE IF NOT EXISTS migration_review_events(
                    id INTEGER PRIMARY KEY,key TEXT NOT NULL,evidence TEXT NOT NULL,keep INTEGER NOT NULL CHECK(keep IN (0,1)),at TEXT NOT NULL);
                """);
            Exec("INSERT INTO migration_review_events(key,evidence,keep,at) VALUES($0,$1,$2,$3)",
                row.Key,row.Evidence,keep,DateTimeOffset.UtcNow.ToString("O"));
            Event("MIGRATION_REVIEW",$"{(keep?"保留隔离":"撤回复核")} {row.Key} · 证据 {row.Evidence[..12]} · 不归并，不授权");
        });
    }
}
