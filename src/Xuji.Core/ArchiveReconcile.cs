using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Xuji.Core;

public sealed record ArchiveLegacy(long Index,string SiteId,int? Season,string Collection,int Episode,long Aid,
    string Bvid,DateTimeOffset? SubmittedAt,bool ReceiptValid,string Problem){
    public string Day=>SubmittedAt?.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)??"";
}
public sealed record ArchiveLedger(ArchiveLegacy[] Rows,string Summary);
public sealed record ArchiveResult(long? Index,string SiteId,int? Season,string Collection,int Episode,long Aid,
    string Bvid,string Day,string Receipt,string State,string Order,string Status,string Next);
public sealed record ArchiveReport(ArchiveResult[] Rows,string Summary,bool Complete);

public static partial class ArchiveReconcile {
    public const string Example="""
    {
      "account":"demo", "captured":"2026-12-15T12:00:00+08:00", "complete":true,
      "pageCount":1, "pages":[1], "archiveCount":1,
      "archives":[{"aid":100,"bvid":"BV0000000100","siteId":"a1","season":1,"episode":2,"collection":"55","state":0}],
      "collectionCount":1, "collections":[{"collection":"55","complete":true,"memberCount":1,"members":[100]}]
    }
    """;
    sealed record Entry(long Aid,string Bvid,string Site,int? Season,int Episode,string Collection,string State);
    static JsonDocument Open(string path){
        try{
            if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':')||
               !Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("只可选择本机 JSON 业务副本。");
            var full=Path.GetFullPath(path);
            if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new InvalidDataException("不能从网络位置读取清单。");
            var chain=new Stack<string>();
            for(string? p=full;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
            foreach(var p in chain)
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("清单路径不能包含链接。");
            using var file=File.OpenRead(full);
            if(file.Length>64*1024*1024)throw new InvalidDataException("清单超过 64 MiB，请分批核实。");
            return JsonDocument.Parse(file,new JsonDocumentOptions{AllowDuplicateProperties=false});
        }catch(JsonException){throw new InvalidDataException("JSON 格式异常或包含重复属性。");}
    }
    static JsonElement Field(JsonElement row,string key)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(key,out var value)?value:default;
    static string Text(JsonElement value)=>value.ValueKind switch{
        JsonValueKind.Number=>value.GetRawText(),JsonValueKind.String=>value.GetString()??"",_=>""
    };
    static string Get(JsonElement row,string key)=>Text(Field(row,key));
    static long Num(JsonElement value){
        var s=Text(value);
        return s.Length is >0 and <=16&&(s.Length==1||s[0]!='0')&&s.All(char.IsAsciiDigit)&&long.TryParse(s,out var n)&&n<=9007199254740991?n:-1;
    }
    static long N(JsonElement row,string key)=>Num(Field(row,key));
    static int Positive(JsonElement row,string key)=>N(row,key) is >0 and <=99999?(int)N(row,key):0;
    static string Identifier(JsonElement row,string key)=>N(row,key)>0?Get(row,key):"";
    static string Site(JsonElement row)=>Regex.IsMatch(Get(row,"siteId"),@"\A[A-Za-z0-9_-]{1,64}\z")?Get(row,"siteId"):"";
    static string Bv(JsonElement row)=>Regex.IsMatch(Get(row,"bvid"),@"\ABV[A-Za-z0-9]{10}\z")?Get(row,"bvid"):"";
    static DateTimeOffset? Stamp(JsonElement row,string key){
        var stamp=Get(row,key);
        if(!Regex.IsMatch(stamp,@"\A\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d:\d\d)\z"))return null;
        return DateTimeOffset.TryParse(stamp,CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed)&&parsed.Year is >=1970 and <9999?parsed:null;
    }
    static JsonElement[]? ListOf(JsonElement row,string key){
        var list=Field(row,key);
        return list.ValueKind==JsonValueKind.Array?list.EnumerateArray().ToArray():null;
    }
    static HashSet<T> Repeated<T>(IEnumerable<T> input)=>input.GroupBy(x=>x).Where(x=>x.Count()>1).Select(x=>x.Key).ToHashSet();
    public static ArchiveLedger ReadLegacy(string path){
        using var doc=Open(path);
        var items=ListOf(doc.RootElement,"items")??throw new InvalidDataException("业务副本缺少 items。");
        var rows=new List<ArchiveLegacy>();
        foreach(var x in items){
            if(x.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("流水线记录格式异常。");
            if(Get(x,"upload")!="submitted")continue;
            var receipt=Field(x,"submissionReceipt");
            var aid=N(x,"aid");var bvid=Bv(x);var stamp=Stamp(x,"submittedAt");
            var index=N(x,"idx");var episode=Positive(x,"ep");
            // In the old pipeline seasonId is the collection, never the numeric season.
            var collection=Identifier(x,"seasonId");var season=Positive(x,"season");
            var valid=aid>0&&bvid!=""&&stamp!=null&&N(receipt,"code")==0&&Get(receipt,"status")=="accepted"
                &&N(receipt,"aid")==aid&&Bv(receipt)==bvid;
            var problem=!valid?"回执不完整或冲突":index<0||episode==0||collection==""?"历史集号或合集缺失":
                (Get(x,"siteId")!=""&&Site(x)=="")||(Get(x,"season")!=""&&season==0)?"历史身份格式异常":"";
            rows.Add(new(index,Site(x),season>0?season:null,collection,episode,aid,bvid,stamp,valid,problem));
        }
        var aidDup=Repeated(rows.Select(x=>x.Aid));var bvDup=Repeated(rows.Select(x=>x.Bvid));var idxDup=Repeated(rows.Select(x=>x.Index));
        var epDup=Repeated(rows.Select(x=>(x.Collection,x.Episode)));
        var checkedRows=rows.Select(x=>x.Problem!=""?x:
            aidDup.Contains(x.Aid)||bvDup.Contains(x.Bvid)||idxDup.Contains(x.Index)||epDup.Contains((x.Collection,x.Episode))
            ?x with{Problem="历史身份重复，需人工核实"}:x).ToArray();
        return new(checkedRows,$"历史 submitted {rows.Count} 条 · 唯一有效回执 {checkedRows.Count(x=>x.Problem=="")} · 异常 {checkedRows.Count(x=>x.Problem!="")} · 合集 {rows.Select(x=>x.Collection).Where(x=>x!="").Distinct().Count()} · 缺站点 ID {rows.Count(x=>x.SiteId=="")} · 缺独立季号 {rows.Count(x=>x.Season==null)}");
    }
    static ArchiveResult Result(ArchiveLegacy x,string status,string next,string state="待查",string order="待查")=>
        new(x.Index,x.SiteId,x.Season,x.Collection,x.Episode,x.Aid,x.Bvid,x.Day,x.ReceiptValid?"字段一致":"待核",state,order,status,next);
    public static ArchiveReport Preview(ArchiveLedger ledger)=>new(ledger.Rows.Select(x=>Result(x,x.Problem==""?"仅历史":x.Problem,
        x.Problem==""?"导入同一账号的完整稿件清单":"核实旧记录，不重投")).ToArray(),ledger.Summary+" · 尚未对账",false);

    public static ArchiveReport Compare(ArchiveLedger ledger,string manifestPath,string expectedAccount,DateTimeOffset now){
        using var doc=Open(manifestPath);
        return CompareDocument(ledger,doc.RootElement,expectedAccount,now);
    }
    internal static ArchiveReport CompareDocument(ArchiveLedger ledger,JsonElement root,string expectedAccount,DateTimeOffset now){
        ArchiveReport Block(string reason)=>new(ledger.Rows.Select(x=>Result(x,"证据不足",reason)).ToArray(),reason+"；不判定缺稿。",false);
        if(!Regex.IsMatch(expectedAccount??"",@"\A[A-Za-z0-9_-]{1,64}\z")||Get(root,"account")!=expectedAccount)return Block("目标账号标识缺失或不一致");
        var captured=Stamp(root,"captured");
        if(captured==null||captured>now||now-captured>TimeSpan.FromMinutes(40))return Block("清单时间无效或超过 40 分钟，请刷新");
        var pages=ListOf(root,"pages");var archive=ListOf(root,"archives");var collections=ListOf(root,"collections");
        if(Field(root,"complete").ValueKind!=JsonValueKind.True||pages==null||pages.Length==0||pages.Length!=N(root,"pageCount")||
            !pages.Select(Num).Order().SequenceEqual(Enumerable.Range(1,pages.Length).Select(i=>(long)i))||
            archive==null||archive.Length!=N(root,"archiveCount")||collections==null||collections.Length!=N(root,"collectionCount"))
            return Block("清单未确认完整、分页缺失或总数不符");
        var byAid=new Dictionary<long,Entry>();var byBv=new HashSet<string>();
        foreach(var item in archive){
            if(Field(item,"account").ValueKind!=JsonValueKind.Undefined&&Get(item,"account")!=expectedAccount)return Block("清单包含其他账号或归属不明的稿件");
            if(Get(item,"synthetic")!=""&&Get(item,"synthetic")!="false"||Field(item,"synthetic").ValueKind==JsonValueKind.True)
                return Block("清单含合成回执，不能代替实际平台稿件");
            var state=Get(item,"state") switch{
                "0" or "public"=>"公开","-30" or "review"=>"在审","-60"=>"转码中","-6" or "1" or "2"=>"处理中",
                "-2" or "-50" or "rejected"=>"退回或自见","-4" or "locked"=>"锁定",_=>"未知"
            };
            if(Regex.IsMatch(Get(item,"state_desc"),"审核中|转码中|处理中|排队中|上传中|生成中|等待审核")&&state is not ("在审" or "转码中"))
                state="处理中";
            var season=Positive(item,"season");
            var entry=new Entry(N(item,"aid"),Bv(item),Site(item),season>0?season:null,Positive(item,"episode"),Identifier(item,"collection"),state);
            if(entry.Aid<1||entry.Bvid==""||!byAid.TryAdd(entry.Aid,entry)||!byBv.Add(entry.Bvid))
                return Block("清单稿件 ID 缺失或重复");
        }
        var groups=byAid.Values.ToLookup(x=>x.Collection);
        var positions=new Dictionary<string,Dictionary<long,string>>();
        foreach(var c in collections){
            var id=Identifier(c,"collection");var members=ListOf(c,"members")?.Select(Num).ToArray();
            if(Field(c,"account").ValueKind!=JsonValueKind.Undefined&&Get(c,"account")!=expectedAccount)return Block("合集账号标识不一致");
            if(id==""||positions.ContainsKey(id)||Field(c,"complete").ValueKind!=JsonValueKind.True||
                members==null||members.Length!=N(c,"memberCount")||members.Distinct().Count()!=members.Length||
                members.Any(a=>!byAid.TryGetValue(a,out var entry)||entry.Collection!=id||entry.State!="公开"))
                return Block("合集成员不完整、重复或归属异常");
            var scoped=groups[id].ToArray();
            var pub=scoped.Where(x=>x.State=="公开").OrderBy(x=>x.Episode).ToArray();
            var ambiguous=scoped.Any(x=>x.State=="未知"||x.Site==""||x.Season==null||x.Episode==0)||
                scoped.Select(x=>(x.Site,x.Season)).Distinct().Count()!=1||pub.DistinctBy(x=>x.Episode).Count()!=pub.Length;
            var current=members.Select((aid,i)=>(aid,i)).ToDictionary(x=>x.aid,x=>x.i);
            positions[id]=pub.Select((item,i)=>(item.Aid,order:ambiguous?"归属或版本待核":
                !current.TryGetValue(item.Aid,out var pos)?"公开未入集":pos==i?"顺序一致":$"位置 {pos+1} → {i+1}")).ToDictionary(x=>x.Aid,x=>x.order);
        }
        ArchiveResult Match(ArchiveLegacy x){
            if(x.Problem!="")return Result(x,x.Problem,"核实历史原稿，不按标题认领");
            if(x.SubmittedAt>captured)return Result(x,"清单早于受理","刷新清单再查");
            if(!byAid.TryGetValue(x.Aid,out var hit))return byBv.Contains(x.Bvid)?
                Result(x,"双 ID 冲突","核实 AID，不自动匹配"):Result(x,"清单未见原稿","核查原始回执，不自行重投");
            if(hit.Bvid!=x.Bvid)return Result(x,"双 ID 冲突","核实 BVID，不自动匹配");
            if(hit.Episode!=x.Episode||hit.Collection!=x.Collection||x.SiteId!=""&&x.SiteId!=hit.Site||x.Season!=null&&x.Season!=hit.Season)
                return Result(x,"番季集或合集冲突","核实稿件归属与集号，不能按标题推断",hit.State);
            var sort=hit.State!="公开"?"不适用":positions.TryGetValue(hit.Collection,out var order)&&order.TryGetValue(x.Aid,out var info)?info:"缺合集证据";
            if(x.Season==null||x.SiteId=="")return Result(x,"历史身份待核","双 ID 相符，另核旧番、季号与账号归属",hit.State,sort);
            if(hit.State!="公开")return Result(x,hit.State,hit.State is "在审" or "转码中" or "处理中"?"等待复查，不重投":"人工核对状态及原因",hit.State,sort);
            return sort=="顺序一致"?Result(x,"清单一致","仅离线证据一致，仍须确认实际账号",hit.State,sort)
                :Result(x,"合集待核","回查完整合集与顺序，不自动调整",hit.State,sort);
        }
        var rows=ledger.Rows.Select(Match).ToList();
        var ids=ledger.Rows.Select(x=>x.Aid).ToHashSet();
        foreach(var entry in byAid.Values.Where(x=>!ids.Contains(x.Aid)))
            rows.Add(new(null,entry.Site,entry.Season,entry.Collection,entry.Episode,entry.Aid,entry.Bvid,"","无旧回执",entry.State,"待核","仅清单","人工核实来源，不认领同名稿件"));
        return new(rows.ToArray(),$"清单 {archive.Length} 条 · 仅离线比对，未验证登录身份 · "+
            string.Join(" · ",rows.GroupBy(x=>x.Status).Select(g=>$"{g.Key} {g.Count()}")),true);
    }
}
