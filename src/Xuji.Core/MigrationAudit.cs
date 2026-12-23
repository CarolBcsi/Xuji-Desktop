using System.Text.Json;
using System.Text.Json.Serialization;
namespace Xuji.Core;

public sealed record AuditLedger(string Kind,string Coverage,int Source,int Target,int Matched,int SourceOnly,int TargetOnly,int Conflicts,int Orphans);
public sealed record AuditCrosscheck(string Group,int Expected,int Stored,int Matched,int Missing,int Unanchored,int Conflict,int TargetOnly);
public sealed record AuditLocalScope(int Jobs,int Intakes,int Renders,int LocalSubmissions,int SimulatedAccepted){
    public string Status=>"已停机，任务与模拟回执独立统计。历史记录不作为平台受理、授权或执行指令。";
}
public sealed record MigrationAuditSummary(string Fingerprint,int Files,int MissingFiles,int SourceShows,int TargetShows,
    int SourceHistory,int TargetHistory,int PendingHistory,int SubmittedHistory,int Orphans,int ReviewConfirmed,
    int ReviewPending,int ReviewInvalid,bool ReviewBlocked,int Conflicts,int TargetOnly,int NotImported,
    AuditLedger[] Ledgers,AuditCrosscheck[] Links,AuditLocalScope Local){
    public string Format=>"Xuji.MigrationAudit.1";
    public string Scope=>"只读差异快照，不作验收签收。孤儿单列且可能与差异重叠。未覆盖不推断为零。";
}
public sealed record MigrationAuditReport(MigrationAuditSummary Summary,
    [property:JsonIgnore]MigrationDiff[] Findings,[property:JsonIgnore]MigrationDiff[] History){
    public string Fingerprint=>Summary.Fingerprint;
}

public sealed partial class Store {
    // Group names in the shareable document come from constants, never user or table values.
    static readonly string[] AuditKinds=["历史处置","计划","计划番","续传","限额","绑定","绑定变更","回填","排序",
        "审核","删稿","删稿隔离","成片清理","弃番","弃集","补源请求","补档处理","补档审核","分片清理","快线",
        "监测","周表","稿件快照","稿件分页","合集快照","合集分集","合集异常","投稿尝试","替换尝试","入集尝试","排序尝试"];
    static readonly string[] AuditLinks=["权限依据","流水补档","旧历史处置","旧审核","旧补源请求","旧补档处理",
        "旧补档审核","旧弃集","旧弃番","孤儿依据"];

    public MigrationAuditReport AuditMigration(string directory,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var version=Raw(db,"PRAGMA data_version");
        var preview=PreviewMigration(directory,token);
        // Keep original structure (including explicit empty arrays) for reverse checks.
        var source=new MigrationSource(directory,token);
        if(!source.Files.SequenceEqual(preview.Files)||!source.Issues.SequenceEqual(preview.Differences.Take(source.Issues.Count))
            ||!source.Issues.Where(x=>x.Result=="缺失").SequenceEqual(preview.Differences.Where(x=>x.Result=="缺失")))
            throw new InvalidOperationException("核对过程中副本变化，请重新审计。");
        return Atomic(()=>{
            if(!Equals(version,Raw(db,"PRAGMA data_version"))||Control().Intent!="stopped")
                throw new InvalidOperationException("资料库已变化，须停机重新核对。");
            var board=ReadMigrationBoard(preview,token);
            var facts=MigrationLedger().ToDictionary(x=>(x.Kind,x.Key));
            var history=MigrationHistory().ToDictionary(x=>x.Index);
            var targetShows=Shows().Select(x=>x.Id).ToHashSet();
            var links=MigrationSemantics().ToDictionary(x=>(x.Group,x.Key));
            var findings=preview.Differences.Concat(preview.Semantics).Where(x=>x.Result!="相同")
                .Select(x=>x.Result=="新增"?x with{Result="源独有"}:x).ToList();

            var categories=new List<AuditLedger>();
            var drift=new HashSet<(string Kind,string Key)>();
            foreach(var kind in AuditKinds){
                var count=preview.Ledgers.SingleOrDefault(x=>x.Kind==kind);
                int origin=count?.Source??0,target=count?.Target??0,matched=count?.Identical??0,conflicts=count?.Conflicts??0;
                var coverage=!source.Kinds.Contains(kind)?"未覆盖":origin==0?"明确空账":"已覆盖";
                if(coverage=="未覆盖")findings.Add(new(kind,"—","未覆盖","副本未提供此分类，不能按空账签收。"));
                var targetOnly=target-matched-conflicts;
                foreach(var row in source.Ledger.Values.Where(x=>x.Kind==kind)){
                    token.ThrowIfCancellationRequested();
                    if(facts.TryGetValue((kind,row.Key),out var stored)&&stored.Detail==row.Detail&&stored.Digest==row.Digest
                        &&(stored.Source!=row.Source||stored.Orphan!=row.Orphan)){
                        matched--;conflicts++;
                        drift.Add((kind,row.Key));
                        findings.Add(new(kind,row.Key,"冲突","来源位置或隔离标记不同，原始摘要相同仍需复核。"));
                    }
                }
                categories.Add(new(kind,coverage,origin,target,matched,count?.New??0,targetOnly,conflicts,count?.Orphans??0));
            }
            int unknown=facts.Values.Count(x=>!AuditKinds.Contains(x.Kind));
            if(unknown!=0)categories.Add(new("未知分类","未覆盖",0,unknown,0,0,unknown,0,0));

            bool Anchored(string group,string key){
                if(group=="权限依据")return targetShows.Contains(key);
                if(group=="流水补档")return key.StartsWith('#')&&long.TryParse(key.AsSpan(1),out var n)&&history.ContainsKey(n);
                if(group=="孤儿依据"){
                    var pos=key.IndexOf('/');
                    return pos>0&&facts.TryGetValue((key[..pos],key[(pos+1)..]),out var original)&&original.Orphan;
                }
                return group.StartsWith('旧')&&facts.ContainsKey((group[1..],key));
            }
            var meaningStatus=preview.Semantics.ToDictionary(x=>(x.Group,x.Key),x=>x.Result);
            foreach(var (kind,key) in drift){
                foreach(var id in new[]{("旧"+kind,key),("孤儿依据",kind+"/"+key)}){
                    if(!source.Semantics.ContainsKey(id)||meaningStatus[id]=="冲突")continue;
                    meaningStatus[id]="冲突";
                    findings.Add(new(id.Item1,id.Item2,"冲突","关联凭据来源位置或隔离标记变化，不作为已勾稽。"));
                }
            }
            var checks=new List<AuditCrosscheck>();
            foreach(var group in AuditLinks){
                var expected=source.Semantics.Keys.Where(x=>x.Group==group).ToArray();
                var present=links.Keys.Where(x=>x.Group==group).ToArray();
                var unanchored=0;
                foreach(var pair in present){
                    token.ThrowIfCancellationRequested();
                    if(Anchored(group,pair.Key))continue;
                    unanchored++;
                    findings.Add(new(group,pair.Key,"附账悬空","本机无对应原账或隔离标记，不能据附账补写。"));
                }
                int equal=expected.Count(x=>meaningStatus[x]=="相同"&&Anchored(group,x.Key));
                int missing=expected.Count(x=>!links.ContainsKey(x));
                checks.Add(new(group,expected.Length,present.Length,equal,missing,unanchored,
                    expected.Count(x=>meaningStatus[x]=="冲突"),present.Count(x=>!source.Semantics.ContainsKey(x))));
            }
            var unknownLinks=links.Keys.Count(x=>!AuditLinks.Contains(x.Group));
            if(unknownLinks!=0)checks.Add(new("未识别附账",0,unknownLinks,0,0,unknownLinks,0,unknownLinks));
            // A target-only original may itself have lost the required companion.
            foreach(var fact in facts.Values){
                token.ThrowIfCancellationRequested();
                var group="旧"+fact.Kind;
                if(AuditLinks.Contains(group)&&!links.ContainsKey((group,fact.Key)))
                    findings.Add(new(group,fact.Key,"附账缺失","本机有原账，未见对应历史语义；不自动补写。"));
                if(fact.Orphan&&!links.ContainsKey(("孤儿依据",fact.Kind+"/"+fact.Key)))
                    findings.Add(new(fact.Kind,fact.Key,"附账缺失","本机孤儿凭据缺少隔离依据。"));
            }
            foreach(var item in board.Items.Where(x=>x.Block!=""))
                findings.Add(new("隔离复核",item.Key,"依据异常",item.Block));

            var pending=new List<MigrationDiff>();
            var states=preview.Differences.Where(x=>x.Group=="流水线").ToDictionary(x=>x.Key);
            foreach(var idx in source.History.Keys.Union(history.Keys).Order()){
                var input=source.History.GetValueOrDefault(idx);
                var output=history.GetValueOrDefault(idx);
                var diff=states[idx.ToString()];
                if(input?.State!="待核实"&&output?.State!="待核实"&&!diff.Detail.Contains("待核实")&&diff.Result!="冲突")continue;
                static string Status(MigrationEntry? row)=>row==null?"未见":$"{row.Render} / {row.Upload} · {row.State}";
                pending.Add(new("旧流水","#"+idx,diff.Result=="新增"?"源独有":diff.Result,
                    $"副本：{Status(input)}；本机：{Status(output)}。只核实，不重投。"));
            }

            // Do not call queue getters here: some of them initialise missing operational tables.
            var work=new List<string>();
            int CountScope(string table,string fields,bool acceptedOnly=false){
                if(!MigrationTable(table))return 0;
                using var cmd=Cmd("SELECT state,"+fields+" FROM "+table+" ORDER BY rowid");
                using var r=cmd.ExecuteReader();
                int count=0;
                var row=new object[r.FieldCount];
                while(r.Read()){
                    token.ThrowIfCancellationRequested();
                    r.GetValues(row);
                    work.Add(ReviewDigest(new{table,row}));
                    if(!acceptedOnly||r.GetString(0)=="accepted")count++;
                }
                return count;
            }
            int jobCount=CountScope("jobs","id,stage,generation");
            int intakeCount=CountScope("local_intake","id,show_id,season,episode,digest");
            int renderCount=CountScope("render_jobs","id,show_id,source_hash,tail_hash,generation");
            int beforeReceipts=work.Count;
            int accepted=CountScope("offline_submissions","attempt,show_id,season,episode,version,generation,aid,bvid",true);
            var local=new AuditLocalScope(jobCount,intakeCount,renderCount,work.Count-beforeReceipts,accepted);
            var digest=ReviewDigest(new{preview.Fingerprint,source.Kinds,source.Issues,
                Reviews=board.Items.SelectMany(x=>x.Events),Work=work});
            var summary=new MigrationAuditSummary(digest,source.Files.Count(x=>x.Sha256!="缺失"),
                findings.Count(x=>x.Result=="缺失"),preview.SourceShows,preview.TargetShows,preview.SourceHistory,preview.TargetHistory,
                pending.Count,source.History.Values.Count(x=>x.Upload=="submitted"),preview.Orphans,
                board.Confirmed,board.Pending,board.Invalid,board.Block!=""||board.Invalid!=0||drift.Count!=0,
                findings.Count(x=>x.Result=="冲突"),findings.Count(x=>x.Result=="目标独有"),
                findings.Count(x=>x.Result is "源独有" or "随条目保存"),categories.ToArray(),checks.ToArray(),local);
            token.ThrowIfCancellationRequested();
            return new MigrationAuditReport(summary,findings.ToArray(),pending.ToArray());
        });
    }

    public string ExportMigrationAudit(string directory,string outputDirectory,string fingerprint,CancellationToken token=default){
        ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);
        token.ThrowIfCancellationRequested();
        var output=Path.GetFullPath(outputDirectory);
        var input=Path.GetFullPath(directory).TrimEnd('\\')+"\\";
        if(!Path.IsPathFullyQualified(outputDirectory)||output.StartsWith(@"\\")||output.AsSpan(2).Contains(':')
            ||new DriveInfo(Path.GetPathRoot(output)!).DriveType is not (DriveType.Fixed or DriveType.Removable)
            ||(output.TrimEnd('\\')+"\\").StartsWith(input,StringComparison.OrdinalIgnoreCase)
            ||output.Split('\\').Concat(input.Split('\\')).Any(x=>x.EndsWith('.')||x.EndsWith(' ')||x.Contains('~')))
            throw new IOException("请使用隔离副本之外的本机报告目录。");
        MediaEngine.RejectLinks(output);
        var version=Raw(db,"PRAGMA data_version");
        var report=AuditMigration(directory,token);
        if(report.Fingerprint!=fingerprint)throw new InvalidOperationException("来源、资料库或复核事件已变化，请重新审计。");
        var data=JsonSerializer.SerializeToUtf8Bytes(report.Summary,new JsonSerializerOptions{
            WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        Directory.CreateDirectory(output);
        MediaEngine.RejectLinks(output);
        var file=Path.Combine(output,$"migration-audit-{Guid.NewGuid():N}.json");
        var temporary=file+".partial";
        bool owned=false;
        try{
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                stream.Write(data);stream.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            if(!Equals(version,Raw(db,"PRAGMA data_version")))throw new InvalidOperationException("导出期间资料库变化，请重新审计。");
            File.Move(temporary,file);
            return file;
        }finally{if(owned&&File.Exists(temporary))File.Delete(temporary);}
    }
}
