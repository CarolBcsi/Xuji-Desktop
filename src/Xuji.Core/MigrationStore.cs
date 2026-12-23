using System.Security.Cryptography;
using System.Text.Json;
namespace Xuji.Core;

public sealed partial class Store {
    bool MigrationTable(string name){
        using var cmd=Cmd("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$0",name);
        return (long)cmd.ExecuteScalar()!>0;
    }
    public List<MigrationEntry> MigrationHistory(){
        var list=new List<MigrationEntry>();
        if(!MigrationTable("migration_history"))return list;
        using var cmd=Cmd("SELECT idx,show_id,episode,render,upload,state FROM migration_history ORDER BY idx");
        using var reader=cmd.ExecuteReader();
        while(reader.Read())list.Add(new(reader.GetInt64(0),reader.GetString(1),reader.GetString(2),reader.GetString(3),reader.GetString(4),reader.GetString(5)));
        return list;
    }
    public MigrationReport PreviewMigration(string directory,CancellationToken token=default)=>RunMigration(directory,null,token);
    public MigrationReport CommitMigration(string directory,string fingerprint,CancellationToken token=default){
        ArgumentException.ThrowIfNullOrEmpty(fingerprint);
        return RunMigration(directory,fingerprint,token);
    }
    MigrationReport RunMigration(string directory,string? expected,CancellationToken token){
        var source=new MigrationSource(directory,token);
        return Atomic(()=>{
            var control=Control();
            if(control.Intent!="stopped")throw new InvalidOperationException("请先停止队列");
            var shows=Shows().ToDictionary(x=>x.Id);
            var flags=MigrationTable("library_flags")?LibraryFlags():new Dictionary<string,(bool Removed,bool Full)>();
            var history=MigrationHistory().ToDictionary(x=>x.Index);
            var exclusions=new SortedDictionary<string,int>(StringComparer.Ordinal);
            if(MigrationTable("migration_exclusion")){
                using var excl=Cmd("SELECT id,cleared FROM migration_exclusion");
                using var r=excl.ExecuteReader();
                while(r.Read())exclusions.Add(r.GetString(0),r.GetInt32(1));
            }
            var previous=MigrationLedger().ToDictionary(x=>(x.Kind,x.Key));
            var priorSemantics=MigrationSemantics().ToDictionary(x=>(x.Group,x.Key));
            var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
                control.Generation,source.Files,shows,history,exclusions,Ledger=previous.Values,Semantics=priorSemantics.Values,
                Flags=flags.OrderBy(x=>x.Key,StringComparer.Ordinal).Select(x=>new{x.Key,x.Value.Removed,x.Value.Full})
            })));
            if(expected!=null&&expected!=digest)throw new InvalidOperationException("源或目标已变化，请重新预检");

            var diff=new List<MigrationDiff>(source.Issues);
            var insert=new List<ShowRow>();
            var archive=new List<MigrationEntry>();
            var seasons=shows.Values.Concat(source.Shows.Values).Where(x=>x.Season!="")
                .GroupBy(x=>x.Season).Where(g=>g.Select(x=>x.Id).Distinct().Count()>1)
                .Select(g=>g.Key).ToHashSet();
            var blocked=new HashSet<string>();
            foreach(var x in source.Shows.Values){
                token.ThrowIfCancellationRequested();
                var changes=new List<string>();
                if(seasons.Contains(x.Season))changes.Add("合集重复绑定");
                var existing=shows.TryGetValue(x.Id,out var prev);
                var f=flags.GetValueOrDefault(x.Id);
                if(f.Removed)changes.Add("目标已移出");
                if(prev!=null){
                    if(prev.Site!=x.Site)changes.Add("站点名称");
                    if(prev.Local!=x.Local)changes.Add("本地名称");
                    if(prev.Season!=x.Season)changes.Add("合集");
                    if(prev.Tracking!=x.Tracking)changes.Add("追踪");
                    if(prev.Download!=x.Download)changes.Add("下载");
                    if(prev.Upload!=x.Upload)changes.Add("上传");
                    if(f.Full!=x.Full)changes.Add("整部补全");
                    foreach(var key in new[]{"aliases","localAliases"})
                        if(!AliasNames(prev.Aliases,key).ToHashSet().SetEquals(AliasNames(x.Aliases,key)))changes.Add(key);
                }else if(flags.ContainsKey(x.Id))changes.Add("目标残留标记");
                if(changes.Count>0)blocked.Add(x.Id);
                else if(!existing)insert.Add(x);
                diff.Add(new("番库",x.Id,changes.Count>0?"冲突":existing?"相同":"新增",string.Join("、",changes)));
            }
            var holds=source.ExcludedUploads.Where(id=>!blocked.Contains(id)&&!exclusions.ContainsKey(id)).ToArray();
            foreach(var id in holds)diff.Add(new("上传排除",id,shows.ContainsKey(id)?"新增":"随条目保存","迁移排除单独保留，不随开关或别名变化解除。"));
            foreach(var id in shows.Keys.Except(source.Shows.Keys))diff.Add(new("番库",id,"目标独有","保留"));
            foreach(var x in source.History.Values){
                var row=blocked.Contains(x.ShowId)?x with {ShowId="",State="待核实"}:x;
                var result=history.TryGetValue(x.Index,out var old)?old==row?"相同":"冲突":"新增";
                if(result=="新增")archive.Add(row);
                diff.Add(new("流水线",row.Index.ToString(),result,
                    row.State+" · "+row.Render+" / "+row.Upload+(row.ShowId==""?" · 未关联":"")));
            }
            foreach(var idx in history.Keys.Except(source.History.Keys))diff.Add(new("流水线",idx.ToString(),"目标独有","保留"));
            var facts=new List<LegacyFact>();
            var counts=new List<LedgerCount>();
            var byKind=source.Ledger.Values.ToLookup(x=>x.Kind);
            foreach(var kind in source.Kinds.Union(previous.Values.Select(x=>x.Kind))){
                int added=0,same=0,conflicts=0,orphans=0;
                foreach(var fact in byKind[kind]){
                    token.ThrowIfCancellationRequested();
                    string result;
                    if(!previous.TryGetValue((kind,fact.Key),out var prior)){
                        facts.Add(fact);added++;result="新增";
                    }else if(prior.Digest==fact.Digest&&prior.Detail==fact.Detail){same++;result="相同";}
                    else{conflicts++;result="冲突";}
                    var detail=fact.Detail+" · "+fact.Source+" · "+fact.Digest[..12];
                    if(result=="冲突")detail+="（保留目标 "+prior!.Digest[..12]+"）";
                    diff.Add(new(kind,fact.Key,result,detail));
                    if(fact.Orphan){orphans++;diff.Add(new(kind,fact.Key,"孤儿",detail));}
                }
                var target=previous.Values.Count(x=>x.Kind==kind);
                counts.Add(new(kind,added+same+conflicts,target+(expected==null?0:added),added,same,conflicts,orphans));
            }
            foreach(var x in previous.Values.Where(x=>!source.Ledger.ContainsKey((x.Kind,x.Key))))
                diff.Add(new(x.Kind,x.Key,"目标独有","保留"));
            token.ThrowIfCancellationRequested();
            var semanticDiff=new List<MigrationDiff>();
            var conflictedFacts=diff.Where(x=>x.Result=="冲突").Select(x=>(x.Group,x.Key)).ToHashSet();
            foreach(var (id,meaning) in source.Semantics){
                token.ThrowIfCancellationRequested();
                var factKey=id.Group=="孤儿依据"?id.Key[(id.Key.IndexOf('/')+1)..]:id.Key;
                bool linkedConflict=meaning.Fact!=null&&conflictedFacts.Contains((meaning.Fact,factKey))
                    ||meaning.History!=null&&conflictedFacts.Contains(("流水线",meaning.History.ToString()!))
                    ||id.Group=="权限依据"&&blocked.Contains(id.Key);
                var prior=priorSemantics.GetValueOrDefault(id);
                var result=linkedConflict?"冲突":prior==null?"新增":meaning.Detail==prior.Detail?"相同":"冲突";
                var note=linkedConflict?" · 原账冲突，不追加":result=="冲突"?" · 保留目标："+prior!.Detail:"";
                semanticDiff.Add(new(id.Group,id.Key,result,meaning.Detail+note));
            }
            foreach(var (id,old) in priorSemantics)
                if(!source.Semantics.ContainsKey(id))semanticDiff.Add(old with {Result="目标独有"});
            var newMeanings=semanticDiff.Where(x=>x.Result=="新增").ToArray();
            if(expected!=null&&(newMeanings.Length!=0||facts.Count!=0||insert.Count!=0||archive.Count!=0||holds.Length!=0)){
                InitLibrary();
                Exec("""
                    CREATE TABLE IF NOT EXISTS migration_history(
                        idx INTEGER PRIMARY KEY,show_id TEXT NOT NULL,episode TEXT NOT NULL,
                        render TEXT NOT NULL,upload TEXT NOT NULL,state TEXT NOT NULL);
                    """);
                Exec("CREATE TABLE IF NOT EXISTS migration_exclusion(id TEXT PRIMARY KEY,cleared INTEGER NOT NULL DEFAULT 0)");
                foreach(var id in holds)Exec("INSERT INTO migration_exclusion(id) VALUES($0)",id);
                foreach(var x in insert){
                    token.ThrowIfCancellationRequested();
                    Exec("INSERT INTO shows VALUES($0,$1,$2,$3,$4,$5,$6,$7)",x.Id,x.Site,x.Local,x.Tracking,x.Download,x.Upload,x.Aliases,x.Season);
                    if(x.Full)Exec("INSERT INTO library_flags(id,full_completion) VALUES($0,1)",x.Id);
                }
                foreach(var x in archive){
                    token.ThrowIfCancellationRequested();
                    Exec("INSERT INTO migration_history VALUES($0,$1,$2,$3,$4,$5)",x.Index,x.ShowId,x.Episode,x.Render,x.Upload,x.State);
                }
                if(facts.Count>0){
                    Exec("""
                        CREATE TABLE IF NOT EXISTS migration_ledger(
                            kind TEXT NOT NULL,key TEXT NOT NULL,source TEXT NOT NULL,digest TEXT NOT NULL,
                            detail TEXT NOT NULL,orphan INTEGER NOT NULL,PRIMARY KEY(kind,key));
                        """);
                    foreach(var x in facts){
                        token.ThrowIfCancellationRequested();
                        Exec("INSERT INTO migration_ledger VALUES($0,$1,$2,$3,$4,$5)",x.Kind,x.Key,x.Source,x.Digest,x.Detail,x.Orphan);
                    }
                }
                if(newMeanings.Length!=0){
                    Exec("CREATE TABLE IF NOT EXISTS migration_semantics(category TEXT NOT NULL,key TEXT NOT NULL,detail TEXT NOT NULL,PRIMARY KEY(category,key))");
                    foreach(var x in newMeanings){
                        token.ThrowIfCancellationRequested();
                        Exec("INSERT INTO migration_semantics VALUES($0,$1,$2)",x.Group,x.Key,x.Detail);
                    }
                }
                Event("MIGRATION",$"离线合并 番库+{insert.Count} 历史+{archive.Count} 凭据账+{facts.Count} 语义+{newMeanings.Length} 指纹={digest}");
                token.ThrowIfCancellationRequested();
            }
            return new MigrationReport(digest,source.Files.ToArray(),diff.ToArray(),
                source.Shows.Count,shows.Count+(expected==null?0:insert.Count),
                source.History.Count,history.Count+(expected==null?0:archive.Count),expected!=null){Ledgers=counts.ToArray(),Semantics=semanticDiff.ToArray()};
        });
    }
}
