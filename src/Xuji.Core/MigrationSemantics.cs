using System.Text.Json;
namespace Xuji.Core;

// A read-only interpretation of historical evidence. Never project into live review,
// retirement, submission, queue or permission tables.
internal sealed partial class MigrationSource {
    internal readonly Dictionary<(string Group,string Key),(string Detail,string? Fact,long? History)> Semantics=[];
    readonly HashSet<string> unboundSeasons=[];
    readonly HashSet<string> resolvedIndices=[];
    void Project(string group,string key,string text,string? fact=null,long? history=null){
        Semantics.Add((group,key),(text+" · 仅留档待核实",fact,history));
    }
    static string Yes(bool value)=>value?"是":"否";
    void ObserveRights(JsonElement row,string id,bool tracking,bool preference,bool listed,bool requested,bool rules){
        var show=Shows[id];
        Project("权限依据",id,$"追踪 {Yes(tracking)} · 下载偏好 {Yes(preference)} · 名单启用 {Yes(listed)} · 整部补全 {Yes(show.Full)}"+
            $" · 上传请求 {Yes(requested)} · 排除规则 {(rules?ExcludedUploads.Contains(id)?"命中":"未命中":"缺失")}"+
            $" · 源侧有效下载 {Yes(tracking&&show.Download)} / 上传 {Yes(show.Upload)}");
        if(Child(row,"seasonUnbound") is {ValueKind:JsonValueKind.Array} prior)
            foreach(var record in prior.EnumerateArray())
                if(Number(record,"id") is {Length:>0} season)unboundSeasons.Add(season);
    }
    static string Reason(string reason)=>reason switch {
        ""=>"未载明",
        "RESOLVE_REPLACEMENT_SETTLED"=>"补档结案",
        "RESOLVE_SUPERSEDED_BY_DUPLICATE"=>"重复项取代",
        "REPLACEMENT_ALREADY_ACTIVE"=>"补档在途",
        "exact-collection-episode-aid"=>"合集集号与稿号匹配",
        "not-present-in-complete-collection"=>"完整合集未见",
        "locked"=>"锁定",
        "rejected"=>"退回",
        _=> (new[]{"版权","权利","资格","锁定","违规","退回","流量","标题","简介","上限"}
              .FirstOrDefault(reason.Contains) is string tag?"含「"+tag+"」":"未分类")+" #"+Key(reason)
    };
    static string Boundary(JsonElement row){
        var fields=new List<string>();
        foreach(var (key,title) in new[]{("maxAttempts","尝试"),("maxRetries","重试"),("maxReplacements","补档"),("limit","记录")}){
            if(Child(row,key).ValueKind==JsonValueKind.Undefined)continue;
            fields.Add(title+"上限 "+(Number(row,key) is {Length:>0} value?value:"格式待核"));
        }
        return fields.Count==0?"上限未载明":string.Join(" · ",fields);
    }
    static string Replacement(JsonElement row){
        var kind=Scalar(row,"kind");
        var raw=Scalar(row,"tail").Replace('\\','/');
        var tail=raw[(raw.LastIndexOf('/')+1)..];
        var tier=tail switch {
            "快速上传.mp4"=>kind=="locked"?"短版（锁定）":"短版",
            "审核.mp4"=>"较长",
            "新长审核.mp4"=>"最长",
            ""=>"未载明",
            _=>"未识别 #"+Key(tail)
        };
        var active=Child(row,"active").ValueKind switch {JsonValueKind.True=>"是",JsonValueKind.False=>"否",_=>"未载明"};
        var attempt=Number(row,"attempt");
        return $"档位 {tier} · 类别 {Reason(kind)} · 尝试 {(attempt==""?"未载明":attempt)} · {Boundary(row)}"+
            $" · 原因 {Reason(Scalar(row,"reason"))} · 当时在途 {active}";
    }
    void ObserveLedger(string kind,string key,JsonElement row,string idx,string season,string ep,bool orphan,bool seasonMissing){
        if(kind=="历史处置"&&idx!="")resolvedIndices.Add(idx);
        if(orphan){
            var causes=new List<string>();
            if(idx!=""&&(!long.TryParse(idx,out var n)||!History.ContainsKey(n))){
                causes.Add("现流水无此索引"+(kind=="历史处置"?"（处置账本身）":resolvedIndices.Contains(idx)?"（处置账同索引）":"（处置账未见）"));
            }
            if(seasonMissing)causes.Add("合集无唯一绑定"+(unboundSeasons.Contains(season)?"（有解绑记录）":"（未见解绑记录）"));
            if(causes.Count==0)causes.Add("番剧、索引或集号证据不足或不一致");
            Project("孤儿依据",kind+"/"+key,string.Join("；",causes)+" · 不自动归并",kind);
        }
        string? detail=kind switch {
            "历史处置"=>"原因 "+Reason(Scalar(row,"reason"))+(Child(Child(row,"item"),"replacement") is {ValueKind:JsonValueKind.Object} past?" · "+Replacement(past):""),
            "补源请求"=>Replacement(row),
            "补档审核"=>Replacement(row)+" · 决策 "+Reason(Scalar(Child(row,"decision"),"code")),
            "补档处理"=>"处理 "+Reason(Scalar(row,"code")),
            "审核"=>"核对依据 "+Reason(Scalar(row,"reason")),
            "弃集" or "弃番"=>(kind=="弃集"?"仅单集":"整番")+" · 原因 "+Reason(Scalar(row,"reason"))+" · "+Boundary(row)+" · 不写入剔除规则",
            _=>null
        };
        if(detail==null)return;
        if(int.TryParse(Scalar(row,"state"),out var status))detail+=" · 原状态 "+status;
        if(ep!="")detail+=" · 集 "+ep;
        if(season!="")detail+=" · 合集 "+season;
        Project("旧"+kind,key,detail+(orphan?" · 孤儿":""),kind);
    }
}
public sealed partial class Store {
    public List<MigrationDiff> MigrationSemantics(){
        var rows=new List<MigrationDiff>();
        if(!MigrationTable("migration_semantics"))return rows;
        using var cmd=Cmd("SELECT category,key,detail FROM migration_semantics ORDER BY category,key");
        using var reader=cmd.ExecuteReader();
        while(reader.Read())rows.Add(new(reader.GetString(0),reader.GetString(1),"已留档",reader.GetString(2)));
        return rows;
    }
}
