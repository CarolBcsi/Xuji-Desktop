using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record TitleEvidence(string Site,string Id,int Season,string Before,string After,
    DateTimeOffset Captured,string State,string Note);

public sealed partial class Store {
    void InitTitles()=>Exec("""
        CREATE TABLE IF NOT EXISTS title_evidence(
          site TEXT NOT NULL, id TEXT NOT NULL, season INTEGER NOT NULL, prior TEXT NOT NULL,
          candidate TEXT NOT NULL, stamp INTEGER NOT NULL, state TEXT NOT NULL, note TEXT NOT NULL,
          PRIMARY KEY(site,id,season,stamp));
        CREATE INDEX IF NOT EXISTS title_evidence_id ON title_evidence(id,stamp DESC);
        """);
    internal static string TitleKey(string title)=>string.Concat(title.Normalize(NormalizationForm.FormKC)
        .Where(c=>!char.IsWhiteSpace(c)&&char.GetUnicodeCategory(c)!=UnicodeCategory.Format)).ToUpperInvariant();

    public List<TitleEvidence> TitleHistory(){
        InitTitles();
        using var c=Cmd("SELECT site,id,season,prior,candidate,stamp,state,note FROM title_evidence ORDER BY stamp DESC,site,id,season");
        using var r=c.ExecuteReader();
        var rows=new List<TitleEvidence>();
        while(r.Read())rows.Add(new(r.GetString(0),r.GetString(1),r.GetInt32(2),r.GetString(3),r.GetString(4),
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(5)),r.GetString(6),r.GetString(7)));
        return rows;
    }
    public string[] ProtectedTitles(string id){
        InitTitles();InitDiscovery();
        var names=new HashSet<string>(StringComparer.Ordinal);
        using(var c=Cmd("SELECT site,local,aliases FROM shows WHERE id=$0",id))
        using(var r=c.ExecuteReader())if(r.Read()){
            names.Add(r.GetString(0));names.Add(r.GetString(1));
            foreach(var property in new[]{"aliases","localAliases"})names.UnionWith(AliasNames(r.GetString(2),property));
        }
        using(var c=Cmd("SELECT prior,candidate FROM title_evidence WHERE id=$0",id))
        using(var r=c.ExecuteReader())while(r.Read()){names.Add(r.GetString(0));names.Add(r.GetString(1));}
        using(var c=Cmd("SELECT observed,trusted FROM discovery WHERE id=$0 AND bound=1",id))
        using(var r=c.ExecuteReader())while(r.Read())for(int i=0;i<2;i++)if(!r.IsDBNull(i)){
            using var doc=JsonDocument.Parse(r.GetString(i));
            names.Add(doc.RootElement.GetProperty("Title").GetString()??"");
        }
        return names.Where(x=>!string.IsNullOrWhiteSpace(x)).Order(StringComparer.Ordinal).ToArray();
    }

    static string[] TitleParts(string title)=>Regex.Matches(title.Normalize(NormalizationForm.FormKC).ToUpperInvariant(),
        @"第\s*[零〇一二三四五六七八九十百两0-9]+\s*[季期部章篇]|(?:SEASON|PART|S)\s*[0-9]+|剧场版|特别篇|前篇|后篇|上篇|下篇|最终章|完结篇|OVA|OAD|SP\b")
        .Select(x=>TitleKey(x.Value)).ToArray();

    static string WithFormerTitle(string json,string old){
        var data=JsonNode.Parse(json,documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false}) as JsonObject
            ??throw new JsonException();
        var aliases=AliasNames(json);
        if(aliases.Any(string.IsNullOrWhiteSpace))throw new JsonException();
        if(!aliases.Contains(old,StringComparer.Ordinal)){
            var expanded=aliases.Append(old).ToArray();
            // Keep the exact representation used by older imports, including
            // encoded arrays, and never recreate the other metadata properties.
            if(data["aliases"]?.GetValueKind()==JsonValueKind.String)data["aliases"]=JsonSerializer.Serialize(expanded);
            else data["aliases"]=JsonSerializer.SerializeToNode(expanded);
        }
        return data.ToJsonString();
    }

    bool OtherTitleOwner(string site,SiteDetail detail,string name){
        var key=TitleKey(name);
        foreach(var x in Shows().Where(x=>x.Id!=detail.Id)){
            if(new[]{x.Site,x.Local}.Concat(AliasNames(x.Aliases)).Concat(AliasNames(x.Aliases,"localAliases"))
                .Any(n=>string.IsNullOrWhiteSpace(n)||TitleKey(n)==key))return true;
        }
        using(var c=Cmd("SELECT prior,candidate FROM title_evidence WHERE id<>$0",detail.Id))
        using(var r=c.ExecuteReader())while(r.Read())
            if(TitleKey(r.GetString(0))==key||TitleKey(r.GetString(1))==key)return true;
        using(var c=Cmd("SELECT id,season,observed,trusted FROM discovery WHERE NOT(site=$0 AND id=$1 AND season=$2)",site,detail.Id,detail.Season))
        using(var r=c.ExecuteReader())while(r.Read()){
            if(r.GetString(0)==detail.Id&&r.GetInt32(1)!=detail.Season)return true;
            for(int i=2;i<4;i++)if(!r.IsDBNull(i)){
                using var doc=JsonDocument.Parse(r.GetString(i));
                if(TitleKey(doc.RootElement.GetProperty("Title").GetString()??"")==key)return true;
            }
        }
        return false;
    }

    // Called before replacing discovery.observed, in RecordScanInside's transaction.
    void ObserveTitle(string site,SiteDetail detail,DateTimeOffset captured,DateTimeOffset now,bool conflict=false){
        var stamp=captured.ToUnixTimeMilliseconds();
        string before,aliases,prior;
        long seen,good;
        bool enabled;
        using(var c=Cmd("""
            SELECT s.site,s.aliases,s.tracking AND s.download AND s.upload,d.seen,d.good_at,d.trusted
            FROM discovery d JOIN shows s ON d.id=s.id WHERE d.site=$0 AND d.id=$1 AND d.season=$2 AND d.bound=1
            """,site,detail.Id,detail.Season))
        using(var r=c.ExecuteReader()){
            if(!r.Read()||r.IsDBNull(4)||r.IsDBNull(5))return;
            before=r.GetString(0);aliases=r.GetString(1);enabled=r.GetBoolean(2);
            seen=r.GetInt64(3);good=r.GetInt64(4);prior=r.GetString(5);
        }
        if(stamp<=seen)return; // fast and main lanes at the same time are one observation
        var after=detail.Title;
        if(before==after){
            using var previous=JsonDocument.Parse(prior);
            if(previous.RootElement.GetProperty("Title").GetString()==before)return;
        }
        InitTitles();
        void Log(string state,string note){
            Exec("INSERT INTO title_evidence VALUES($0,$1,$2,$3,$4,$5,$6,$7)",site,detail.Id,detail.Season,before,after,stamp,state,note);
            Event("TITLE_EVIDENCE",$"{site} {detail.Id} S{detail.Season} {state}：{note}");
        }
        if(before==after){Log("已撤回","站点恢复原名，保留历史保护");return;}
        string? risk=conflict?"同批存在同名或跨季冲突":
            !enabled?"未满足三开权限":
            IsShowRemoved(detail.Id)||IsReviewBlocked(detail.Id)?"已移出或审核剔除":
            detail.Region!="日本"?"地区未确认为日本":
            detail.Status!="ok"||!ValidEpisodes(detail)||captured>now||now-captured>TimeSpan.FromMinutes(45)?"采集未核实或已过期":
            string.IsNullOrWhiteSpace(before)||after!=after.Trim()||!after.Any(char.IsLetter)||
                after.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==UnicodeCategory.Format)||
                Regex.IsMatch(after,@"^(?:未知|未命名|加载中|验证码|登录|待定|暂无|敬请期待|https?://)")?"名称不可靠":
            !TitleParts(before).SequenceEqual(TitleParts(after))?"季度、篇章或版本标记变化":null;
        if(risk!=null){Log("人工核实",risk);return;}

        string updated;
        try{
            if(OtherTitleOwner(site,detail,after)){Log("人工核实","名称与其他番剧、季号或历史别名冲突");return;}
            updated=WithFormerTitle(aliases,before);
        }catch(Exception e)when(e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException){
            Log("人工核实","历史别名或身份信息格式异常，保留原始数据");return;
        }
        using var pending=Cmd("""
            SELECT 1 FROM title_evidence WHERE site=$0 AND id=$1 AND season=$2 AND stamp=$3
            AND prior=$4 AND candidate=$5 AND state='待复核'
            """,site,detail.Id,detail.Season,seen,before,after);
        if(good!=seen||stamp-seen>TimeSpan.FromHours(24).TotalMilliseconds||pending.ExecuteScalar()==null){
            Log("待复核","等待下一份独立且同名的可信快照");return;
        }
        var old=JsonSerializer.Deserialize<SiteDetail>(prior);
        if(old==null||old.Title!=after||old.Region!="日本"||old.Season!=detail.Season||old.Id!=detail.Id||
            !old.Episodes.Intersect(detail.Episodes).Any()){
            Log("人工核实","连续详情缺少相同集号或身份不一致");return;
        }
        Exec("UPDATE shows SET site=$0,aliases=$1 WHERE id=$2",after,updated,detail.Id);
        Log("已学习","同一绑定连续两次可信改名；本地名、历史别名和合集均保留");
    }
}
