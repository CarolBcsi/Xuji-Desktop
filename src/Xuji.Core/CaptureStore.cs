using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed record CaptureSession(string Id,string Account,int CollectionCount,long Revision,DateTimeOffset Started,
    CapturePage[] Pages,CaptureCollection[] Collections){
    // Before the first valid page, 1 denotes the required seed, not a known page count.
    public int[] MissingPages{
        get{
            if(Pages.Length==0)return [1];
            var seen=Pages.Select(p=>p.Page).ToHashSet();
            return Enumerable.Range(1,Pages[0].PageCount).Where(p=>!seen.Contains(p)).ToArray();
        }
    }
    public int MissingCollectionCount=>CollectionCount-Collections.Length;
}

public sealed partial class Store {
    void InitCaptureStore()=>Exec("""
        CREATE TABLE IF NOT EXISTS capture_rounds(
          seq INTEGER PRIMARY KEY, id TEXT NOT NULL UNIQUE, account TEXT NOT NULL,
          collection_count INTEGER NOT NULL, revision INTEGER NOT NULL, started INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS capture_head ON capture_rounds(account,seq DESC);
        CREATE TABLE IF NOT EXISTS capture_parts(
          round_id TEXT NOT NULL REFERENCES capture_rounds(id), kind TEXT NOT NULL,
          item_key TEXT NOT NULL, payload TEXT NOT NULL, PRIMARY KEY(round_id,kind,item_key))
        """);
    static void CaptureRequire(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
    }
    static void CaptureAccount(string account)=>CaptureRequire(ArchiveCapture.Id(account),"请填写目标账号的公开数字 UID。");
    static string PageKey(int page)=>page.ToString(CultureInfo.InvariantCulture);
    static void CheckCapturePage(CapturePage p,string account){
        CaptureRequire(p.Account==account&&p.Total is >=1 and <=ArchiveCapture.MaxRows&&
            p.PageCount>=1&&p.PageCount<=p.Total&&p.Page>=1&&p.Page<=p.PageCount&&
            p.Videos is {Length:>0}&&p.Videos.Length<=p.Total,"账号、页码、总数或明细不符，本页未保存。");
        foreach(var v in p.Videos){
            CaptureRequire(v!=null&&v.Aid is >=1 and <=9007199254740991&&
                v.Bvid is {Length:12}&&v.Bvid.StartsWith("BV",StringComparison.Ordinal)&&v.Bvid.All(char.IsAsciiLetterOrDigit)&&
                ArchiveCapture.Site(v.SiteId)&&(v.Collection==""||ArchiveCapture.Id(v.Collection))&&v.Season is >=1 and <=9999&&
                v.Episode is >=1 and <=99999&&ArchiveCapture.State(v.State)!=null,"稿件身份或状态异常，本页未保存。");
        }
    }
    static void CheckCaptureCollection(CaptureCollection c,string account){
        CaptureRequire(c.Account==account&&ArchiveCapture.Id(c.Collection)&&ArchiveCapture.Site(c.SiteId)&&
            c.Season is >=1 and <=9999&&c.Count is >=0 and <=ArchiveCapture.MaxRows&&
            c.Members!=null&&c.Count==c.Members.Length&&c.Members.All(a=>a is >=1 and <=9007199254740991)&&
            c.Members.Distinct().Count()==c.Count,"合集账号、身份、成员数量或顺序明细异常，未保存。");
    }
    public CaptureSession BeginCapture(string account,int collectionCount)=>WithCollectionPage(account,()=>BeginCaptureCore(account,collectionCount));
    CaptureSession BeginCaptureCore(string account,int collectionCount){
        CaptureAccount(account);
        CaptureRequire(collectionCount is >=1 and <=ArchiveCapture.MaxRows,"请核实合集总数。");
        InitCaptureStore();
        return Atomic(()=>{
            var id=Guid.NewGuid().ToString("N");
            var now=DateTimeOffset.UtcNow;
            Exec("INSERT INTO capture_rounds(id,account,collection_count,revision,started) VALUES($0,$1,$2,0,$3)",id,account,collectionCount,now.UtcTicks);
            return new CaptureSession(id,account,collectionCount,0,now,[],[]);
        });
    }
    public CaptureSession? CurrentCapture(string account)=>ReadCapture(account,0);
    CaptureSession? ReadCapture(string account,int offset){
        CaptureAccount(account);
        using(var schema=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='capture_rounds'"))
            if(schema.ExecuteScalar()==null)return null;
        // One read snapshot: never combine the revision of one head with parts of another.
        using var cmd=Cmd("""
            WITH head AS (SELECT id,collection_count,revision,started FROM capture_rounds WHERE account=$0 ORDER BY seq DESC LIMIT 1 OFFSET $1)
            SELECT head.id,head.collection_count,head.revision,head.started,part.kind,part.item_key,part.payload
            FROM head LEFT JOIN capture_parts part ON head.id=part.round_id
            """,account,offset);
        using var r=cmd.ExecuteReader();
        if(!r.Read())return null;
        var id=r.GetString(0);var count=r.GetInt32(1);var revision=r.GetInt64(2);
        var started=new DateTimeOffset(r.GetInt64(3),TimeSpan.Zero);
        CaptureRequire(count is >=1 and <=ArchiveCapture.MaxRows&&revision>=0,"采集头记录异常。");
        var pages=new List<CapturePage>();
        var collections=new List<CaptureCollection>();
        try{
            do{
                if(r.IsDBNull(4))continue;
                var key=r.GetString(5);var payload=r.GetString(6);
                if(r.GetString(4)=="page"){
                    var page=JsonSerializer.Deserialize<CapturePage>(payload)??throw new JsonException();
                    CheckCapturePage(page,account);
                    CaptureRequire(PageKey(page.Page)==key,"页码与存档键冲突。");
                    pages.Add(page);
                }else if(r.GetString(4)=="collection"){
                    var c=JsonSerializer.Deserialize<CaptureCollection>(payload)??throw new JsonException();
                    CheckCaptureCollection(c,account);
                    CaptureRequire(c.Collection==key,"合集与存档键冲突。");
                    collections.Add(c);
                }else throw new InvalidOperationException("未知采集类型。");
            }while(r.Read());
        }catch(JsonException){throw new InvalidOperationException("本机采集明细损坏，请保留原件并另开轮次。");}
        return new(id,account,count,revision,started,pages.OrderBy(p=>p.Page).ToArray(),
            collections.OrderBy(c=>c.Collection,StringComparer.Ordinal).ToArray());
    }
    public CaptureSession SaveCapturePage(CaptureSession expected,CapturePage page,bool replace=false){
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(page);
        if(page.Videos==null||page.Videos.Length>ArchiveCapture.MaxRows)throw new InvalidOperationException("缺少有效分页明细。");
        var copy=page with{Videos=[..page.Videos]};
        CheckCapturePage(copy,expected.Account);
        return WithCollectionPage(expected.Account,()=>SaveCapturePart(expected,copy,null,replace));
    }
    public CaptureSession SaveCaptureCollection(CaptureSession expected,CaptureCollection collection,bool replace=false){
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(collection);
        if(collection.Members==null||collection.Members.Length>ArchiveCapture.MaxRows)throw new InvalidOperationException("缺少有效合集明细。");
        var copy=collection with{Members=[..collection.Members]};
        CheckCaptureCollection(copy,expected.Account);
        return WithCollectionPage(expected.Account,()=>SaveCapturePart(expected,null,copy,replace));
    }
    CaptureSession SaveCapturePart(CaptureSession expected,CapturePage? page,CaptureCollection? collection,bool replace){
        return Atomic(()=>{
            var current=CurrentCapture(expected.Account);
            if(current==null||current.Id!=expected.Id||current.Revision!=expected.Revision||
                current.Started!=expected.Started||current.CollectionCount!=expected.CollectionCount)
                throw new InvalidOperationException("轮次或版本已变化，请刷新后再保存。");
            var kind=page!=null?"page":"collection";
            var key=page!=null?PageKey(page.Page):collection!.Collection;
            var priorPage=page==null?null:current.Pages.SingleOrDefault(x=>x.Page==page.Page);
            var priorSet=collection==null?null:current.Collections.SingleOrDefault(x=>x.Collection==key);
            var timestamp=page?.Captured??collection!.Captured;
            var priorTime=priorPage?.Captured??priorSet?.Captured;
            var payload=page!=null?JsonSerializer.Serialize(page):JsonSerializer.Serialize(collection);
            if(priorTime.HasValue){
                var old=priorPage!=null?JsonSerializer.Serialize(priorPage):JsonSerializer.Serialize(priorSet);
                if(old==payload)return current;
                CaptureRequire(replace,"已有不同明细，必须先明确确认替换。");
                CaptureRequire(timestamp>=priorTime.Value,"不能用更早的采集覆盖新证据。");
            }
            // Started marks when the local round was opened; imports may have been
            // captured shortly before that. Never reset observation times on resume.
            var now=DateTimeOffset.UtcNow;
            CaptureRequire(timestamp<=now&&now-timestamp<=TimeSpan.FromMinutes(40),"采集时间超过 40 分钟或晚于当前，未保存。");
            var pages=page==null?current.Pages:current.Pages.Where(x=>x.Page!=page.Page).Append(page).OrderBy(x=>x.Page).ToArray();
            var sets=collection==null?current.Collections:current.Collections.Where(x=>x.Collection!=key).Append(collection)
                .OrderBy(x=>x.Collection,StringComparer.Ordinal).ToArray();
            var times=pages.Select(x=>x.Captured).Concat(sets.Select(x=>x.Captured)).ToArray();
            CaptureRequire(times.Max()-times.Min()<=TimeSpan.FromMinutes(20)&&now-times.Min()<=TimeSpan.FromMinutes(40),
                "采集时间跨度过大或有过期证据，请另开轮次。");
            CaptureRequire(sets.Length<=current.CollectionCount&&sets.Sum(x=>(long)x.Count)<=ArchiveCapture.MaxRows,
                "合集数或成员数超出已声明范围。");
            if(pages.Length>0){
                var head=pages[0];
                var n=pages.Sum(x=>(long)x.Videos.Length);
                CaptureRequire(pages.All(x=>x.PageCount==head.PageCount&&x.Total==head.Total)&&
                    n+head.PageCount-pages.Length<=head.Total&&(head.PageCount!=pages.Length||n==head.Total),
                    "分页总数或稿件计数冲突，本页未保存。");
                var videos=pages.SelectMany(p=>p.Videos);
                CaptureRequire(videos.DistinctBy(x=>x.Aid).LongCount()==n&&videos.DistinctBy(x=>x.Bvid).LongCount()==n,
                    "稿件 AID 或 BVID 重复，本页未保存。");
            }
            using var update=Cmd("UPDATE capture_rounds SET revision=revision+1 WHERE id=$0 AND account=$1 AND revision=$2",
                current.Id,current.Account,current.Revision);
            CaptureRequire(update.ExecuteNonQuery()==1,"轮次已被其他窗口更新。");
            Exec("""
                INSERT INTO capture_parts(round_id,kind,item_key,payload) VALUES($0,$1,$2,$3)
                ON CONFLICT(round_id,kind,item_key) DO UPDATE SET payload=excluded.payload
                """,current.Id,kind,key,payload);
            InitArrivalScopes();
            RememberArrivalScopes(current.Account,page,collection);
            return current with{Revision=checked(current.Revision+1),Pages=pages,Collections=sets};
        });
    }
}
