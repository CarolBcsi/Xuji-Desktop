using System.Text.Json;

namespace Xuji.Core;

public sealed record CaptureVideo(long Aid,string Bvid,string SiteId,int Season,int Episode,string Collection,string State);
public sealed record CapturePage(string Account,DateTimeOffset Captured,int Page,int PageCount,int Total,CaptureVideo[] Videos);
public sealed record CaptureCollection(string Account,DateTimeOffset Captured,string Collection,string SiteId,int Season,int Count,long[] Members);
public sealed record CaptureAssessment(bool Complete,string Message,int[] MissingPages,string[] MissingCollections,string? Manifest);

// A complete hand-entered batch is usable for offline comparison only. It does
// not attest to a live account, grant submission permission or change a collection.
public static class ArchiveCapture {
    internal const int MaxRows=200000;
    internal static bool Id(string value)=>value is {Length:>0 and <=16}&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&
        long.TryParse(value,out var number)&&number is >0 and <=9007199254740991;
    internal static bool Site(string value)=>value is {Length:>0 and <=64}&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
    internal static string? State(string state)=>state switch{
        "public" or "公开" or "0"=>"public",
        "review" or "在审" or "审核中" or "-30"=>"review",
        "转码中" or "-60"=>"-60","处理中" or "-6"=>"-6","1" or "2"=>state,
        "rejected" or "退回" or "-2"=>"-2","仅自见" or "-50"=>"-50",
        "locked" or "锁定" or "-4"=>"-4",_=>null
    };
    public static CaptureAssessment Evaluate(string account,int collectionCount,CapturePage[] pages,
        CaptureCollection[] collections,DateTimeOffset now){
        int[] missingPages=[];
        var missing=new SortedSet<string>(StringComparer.Ordinal);
        CaptureAssessment Fail(string message)=>new(false,message,missingPages,missing.ToArray(),null);
        if(!Id(account))return Fail("目标账号须为有效正整数 UID。");
        if(collectionCount is <1 or >MaxRows)return Fail("请核实合集总数，零项或异常数量不能用于排除重复。");
        if(pages==null||pages.Length==0||pages.Length>MaxRows||pages.Any(p=>p==null||p.Videos==null))
            return Fail("请提供有效稿件分页明细，不能凭空档案判断无稿。");
        if(collections==null||collections.Length>MaxRows||collections.Any(c=>c==null||c.Members==null))
            return Fail("缺少完整的逐合集成员列表。");
        if(pages.Any(p=>p.Account!=account)||collections.Any(c=>c.Account!=account))
            return Fail("稿件页或合集的账号不一致。");
        var earliest=now;var latest=DateTimeOffset.MinValue;
        foreach(var t in pages.Select(p=>p.Captured).Concat(collections.Select(c=>c.Captured))){
            if(t<DateTimeOffset.UnixEpoch||t>now||now-t>TimeSpan.FromMinutes(40))
                return Fail("采集时间无效、晚于当前或超过 40 分钟，请重新采集。");
            if(t<earliest)earliest=t;
            if(t>latest)latest=t;
        }
        if(latest-earliest>TimeSpan.FromMinutes(20))return Fail("整批采集跨度超过 20 分钟，不能拼接不同窗口。");
        int pageCount=pages[0].PageCount,total=pages[0].Total;
        if(total is <1 or >MaxRows||pageCount<1||pageCount>total)
            return Fail("档案为空或总数、总页数无效，不能由此认定无稿。");
        if(pages.Any(p=>p.PageCount!=pageCount||p.Total!=total||p.Page<1||p.Page>pageCount))
            return Fail("分页范围、总页数或稿件总数不一致。");
        var provided=pages.Select(p=>p.Page).ToHashSet();
        missingPages=Enumerable.Range(1,pageCount).Where(i=>!provided.Contains(i)).ToArray();
        if(provided.Count!=pages.Length)return Fail("稿件页码重复，须逐页重新确认。");
        if(pages.Sum(p=>(long)p.Videos.Length)>total||collections.Sum(c=>(long)c.Members.Length)>MaxRows)
            return Fail("明细数量超出声明总数或本机处理上限。");
        var ordered=pages.OrderBy(p=>p.Page).ToArray();
        var videos=new Dictionary<long,CaptureVideo>();
        var bvids=new HashSet<string>(StringComparer.Ordinal);
        var episodes=new HashSet<(string,int,int)>();
        var bindings=new Dictionary<(string,int),string>();
        var ownership=new Dictionary<string,(string,int)>();
        bool Bind(string site,int season,string id){
            var key=(site,season);
            if(bindings.TryGetValue(key,out var known)&&known!=id||ownership.TryGetValue(id,out var owner)&&owner!=key)return false;
            bindings[key]=id;ownership[id]=key;return true;
        }
        foreach(var page in ordered){
            if(page.Videos.Length==0){missingPages=missingPages.Append(page.Page).Order().ToArray();return Fail("稿件页缺少视频明细。");}
            foreach(var v in page.Videos){
                if(v?.Collection=="")return Fail($"第 {page.Page} 页有待核合集归属的稿件（AID {v.Aid}），请核实后替换本页。");
                if(v==null||v.Aid is <1 or >9007199254740991||v.Bvid is not {Length:12}||
                   !v.Bvid.StartsWith("BV",StringComparison.Ordinal)||!v.Bvid.All(char.IsAsciiLetterOrDigit)||
                   !Site(v.SiteId)||!Id(v.Collection)||v.Season is <1 or >9999||v.Episode is <1 or >99999)
                    return Fail($"第 {page.Page} 页稿件缺少有效双 ID、站点、季集或合集身份，不能按标题认定。");
                var state=State(v.State);
                if(state==null)return Fail($"第 {page.Page} 页有未知稿件状态，请核对原始状态。");
                if(!videos.TryAdd(v.Aid,v with{State=state})||!bvids.Add(v.Bvid))return Fail("稿件 AID 或 BVID 重复，不能合并计数。");
                if(!Bind(v.SiteId,v.Season,v.Collection))return Fail("同番季对应多个合集，或同一合集混入其他番季。");
                if(!episodes.Add((v.SiteId,v.Season,v.Episode)))return Fail("同集存在多个稿件版本，请逐一人工核对。");
            }
        }
        var present=new HashSet<string>(StringComparer.Ordinal);
        foreach(var c in collections){
            if(!Id(c.Collection)||!Site(c.SiteId)||c.Season is <1 or >9999)return Fail("合集缺少有效 ID、站点或季号。");
            if(!present.Add(c.Collection))return Fail("同一合集重复采集，需明确唯一版本。");
            if(!Bind(c.SiteId,c.Season,c.Collection))return Fail("合集与稿件的站点或季号归属不一致。");
            if(c.Count<0||c.Count!=c.Members.Length)missing.Add(c.Collection);
        }
        missing.UnionWith(videos.Values.Select(v=>v.Collection).Where(id=>!present.Contains(id)));
        if(missingPages.Length>0||missing.Count>0||collections.Length!=collectionCount||videos.Count!=total)
            return Fail($"证据不足：稿件页 {pages.Length}/{pageCount}，稿件 {videos.Count}/{total}，合集 {collections.Length}/{collectionCount}，缺失或成员数量不符的已知合集 {missing.Count} 个。");
        var linked=new HashSet<long>();
        int misplaced=0;
        foreach(var c in collections){
            int last=0;bool wrongOrder=false;
            foreach(var aid in c.Members){
                if(!linked.Add(aid))return Fail("同一 AID 出现在多个成员位置。");
                if(!videos.TryGetValue(aid,out var v)||v.Collection!=c.Collection||v.State!="public")
                    return Fail("成员不存在于该合集的公开稿件中，请核对 AID、公开状态及归属。");
                if(v.Episode<=last)wrongOrder=true;
                last=v.Episode;
            }
            if(wrongOrder)misplaced++;
        }
        int unlinked=videos.Values.Count(v=>v.State=="public"&&!linked.Contains(v.Aid));
        // Keep the observed order intact, even if an operator needs to fix it.
        // Expiry starts with the oldest observation, not the export time.
        var manifest=JsonSerializer.Serialize(new{
            origin="offline-pages",platformVerified=false,account,captured=earliest.ToUniversalTime(),complete=true,
            pageCount,pages=ordered.Select(p=>p.Page),archiveCount=total,
            pageEvidence=ordered.Select(p=>new{page=p.Page,captured=p.Captured,count=p.Videos.Length}),
            archives=ordered.SelectMany(p=>p.Videos.Select(v=>new{account,page=p.Page,aid=v.Aid,bvid=v.Bvid,
                siteId=v.SiteId,season=v.Season,episode=v.Episode,collection=v.Collection,state=videos[v.Aid].State})),
            collectionCount,collections=collections.OrderBy(c=>c.Collection,StringComparer.Ordinal).Select(c=>new{
                account,captured=c.Captured,collection=c.Collection,siteId=c.SiteId,season=c.Season,complete=true,
                memberCount=c.Count,members=c.Members})
        });
        if(System.Text.Encoding.UTF8.GetByteCount(manifest)>64*1024*1024)return Fail("清单超出本机核对文件容量，未生成清单。");
        return new(true,$"离线明细完整：{pageCount} 页、{total} 稿、{collectionCount} 合集。公开未入集 {unlinked} 稿，顺序异常 {misplaced} 个合集。仅供核对，不能证明线上状态或授权投稿。",[],[],manifest);
    }
}
