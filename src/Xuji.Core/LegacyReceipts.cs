using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Read-only historical evidence. Never construct NativePost, NativeReview or media provenance here.
public sealed record LegacyReceipt(long Aid,string Bvid,string Title,string Show,int Episode,long? Collection=null,
    string? Site=null,string? RenderSuffix=null);

public sealed record LegacyReceiptRow(long Aid,string Bvid,string Title,string Show,int? Episode,long? Collection,
    string Status,string Reason,string Check,bool Matched,bool Verified,string Render,string[] Candidates) {
    public string Evidence=>Candidates.Length==0?"本地原片证据不足":$"待核原片候选 {Candidates.Length} 份";
    public bool Matches(string filter,string query){
        if(filter switch{
            "全部"=>false,"精确回执"=>!Matched,"待核对"=>Verified,"有原片候选"=>Candidates.Length==0,
            "原片证据不足"=>Candidates.Length!=0,"旧成片缺失"=>Render!="旧成片缺失","归属已核"=>!Verified,
            "无旧回执"=>Check!="无旧回执",_=>filter!=Status
        })return false;
        return query==""||new[]{Title,Show,Aid.ToString(),Bvid,Collection?.ToString()??"",Episode?.ToString()??"",
            Reason,Check,Status,Render,Evidence}.Concat(Candidates).Any(x=>x.Contains(query,StringComparison.OrdinalIgnoreCase));
    }
}

public static class LegacyReceipts {
    public const string Name="creator-receipts.json";
    static readonly JsonSerializerOptions Format=new(){
        AllowDuplicateProperties=false,MaxDepth=8,RespectRequiredConstructorParameters=true,
        RespectNullableAnnotations=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull,
        Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    static bool Id(long n)=>n is >0 and <=9007199254740991;
    static bool Safe(string text)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=512&&!text.Any(char.IsControl)&&
        !text.Contains("://")&&!text.Contains('\\')&&!Path.IsPathRooted(text);
    static void Validate(LegacyReceipt[] rows){
        if(rows.Length>10000||rows.Any(x=>x==null||!Id(x.Aid)||x.Bvid is not {Length:12}||
           !x.Bvid.StartsWith("BV",StringComparison.Ordinal)||!x.Bvid.All(char.IsAsciiLetterOrDigit)||
           !Safe(x.Title)||!Safe(x.Show)||x.Episode is <1 or >99999||x.Collection is long n&&!Id(n)||
           x.Site!=null&&!ArchiveCapture.Site(x.Site)||x.RenderSuffix!=null&&
             !Regex.IsMatch(x.RenderSuffix,@"\A(?:__补档[0-9]{1,4})?\z"))||
           rows.DistinctBy(x=>x.Aid).Count()!=rows.Length||rows.DistinctBy(x=>x.Bvid).Count()!=rows.Length)
            throw new InvalidDataException("旧回执字段无效或编号重复。");
    }
    public static LegacyReceipt[] Read(string file){
        MediaEngine.RejectLinks(file);
        using var input=File.OpenRead(file);
        if(input.Length is <2 or >16777216)throw new InvalidDataException("旧回执索引大小异常。");
        var rows=JsonSerializer.Deserialize<LegacyReceipt[]>(input,Format)??throw new InvalidDataException("缺少回执数组。");
        Validate(rows);return rows;
    }

    // Only invoked by the offline projection tool. No paths or submission bodies are persisted.
    public static void Project(Stream pipeline,Stream destination){
        using var json=JsonDocument.Parse(pipeline,new JsonDocumentOptions{AllowDuplicateProperties=false});
        static string Get(JsonElement x,string key)=>x.TryGetProperty(key,out var v)?v.ToString():"";
        var rows=new List<LegacyReceipt>();
        foreach(var job in json.RootElement.GetProperty("items").EnumerateArray()){
            if(Get(job,"upload")!="submitted")continue;
            if(!job.TryGetProperty("submissionReceipt",out var receipt)||receipt.ValueKind!=JsonValueKind.Object||
               Get(receipt,"status")!="accepted"||Get(receipt,"code")!="0")continue;
            if(!long.TryParse(Get(job,"aid"),out long aid)||Get(job,"aid")!=Get(receipt,"aid")||Get(job,"bvid")!=Get(receipt,"bvid"))
                throw new InvalidDataException("旧回执与稿件编号不一致。");
            string title=Get(job,"title"),site=Get(job,"siteId"),season=Get(job,"seasonId"),file=Get(job,"file");
            string? output=null;
            if(file!=""){
                string name=Path.GetFileName(file);
                if(Path.GetFileName(Path.GetDirectoryName(file))!="番剧_拼接"||
                   !Regex.IsMatch(name,"^"+Regex.Escape(title.Replace('/','_'))+@"(?:__补档\d+)?\.mp4\z"))
                    throw new InvalidDataException("成片名与标题不一致，请核对旧库存。");
                output=name[title.Length..^4];
            }
            rows.Add(new(aid,Get(job,"bvid"),title,Get(job,"anime"),job.GetProperty("ep").GetInt32(),
                season==""?null:long.Parse(season),site==""?null:site,output));
        }
        Validate(rows.ToArray());
        JsonSerializer.Serialize(destination,rows,Format);
    }

    public static void Export(Stream target,DateTimeOffset captured,IEnumerable<LegacyReceiptRow> rows)=>
        JsonSerializer.Serialize(target,new{Captured=captured,Notice="仅核对旧回执和文件名候选，未确认原片或授权。",Rows=rows},Format);

    static int? Number(string title){
        var tags=NativeOrder.Labels.Matches(title.Normalize(NormalizationForm.FormKC));
        return tags.Count==1&&NativeOrder.TryNumber(tags[0],out var ep)?ep:null;
    }

    public static LegacyReceiptRow[] Compare(CreatorDirectory data,ShowRow[] library,LegacyReceipt[] receipts,
        LegacyLocalMedia local,CancellationToken token=default){
        Validate(receipts);
        if(data.Videos.Length>10000||data.Pages!=Math.Max(1,(data.Videos.Length+49)/50)||
           data.Videos.Any(x=>!Id(x.Aid)||x.Bvid.Length!=12)||data.Videos.DistinctBy(v=>v.Aid).Count()!=data.Videos.Length||
           data.Videos.DistinctBy(v=>v.Bvid).Count()!=data.Videos.Length||data.Seasons.DistinctBy(s=>s.Id).Count()!=data.Seasons.Length)
            throw new InvalidDataException("稿件目录页数或编号异常，不能核对旧回执。");
        var videos=data.Videos.ToDictionary(x=>x.Aid);
        var codes=data.Videos.ToDictionary(x=>x.Bvid);
        var archive=NativeArchive.List(data.Videos).Videos.ToDictionary(x=>x.Aid!.Value);
        var owners=library.ToLookup(x=>x.Season);
        var groups=data.Seasons.ToDictionary(x=>x.Id);
        var members=data.Seasons.SelectMany(s=>s.Members.Select(a=>(Aid:a,Group:s))).ToLookup(x=>x.Aid,x=>x.Group);
        bool complete=data.Seasons.All(x=>x.Complete&&x.Count==x.Members.Length)&&
            members.All(m=>m.Count()==1&&videos.ContainsKey(m.Key));
        var slots=receipts.ToLookup(r=>(r.Collection,r.Episode));
        var result=new List<LegacyReceiptRow>();
        var exact=new HashSet<long>();
        foreach(var r in receipts){
            token.ThrowIfCancellationRequested();
            var current=videos.GetValueOrDefault(r.Aid);
            bool matched=current!=null&&current.Bvid==r.Bvid&&current.Title==r.Title;
            if(matched)exact.Add(r.Aid);
            var owner=r.Collection is long id&&owners[id.ToString()].Count()==1?owners[id.ToString()].Single():null;
            var group=groups.GetValueOrDefault(r.Collection??0);
            var names=owner==null?[r.Show]:Aliases(owner);
            string Check(){
                if(!matched)return current==null&&!codes.ContainsKey(r.Bvid)?"本次目录未见旧编号":"编号或标题有变化";
                if(!complete)return "合集成员目录不完整";
                if(r.Collection==null)return "旧记录无合集编号";
                if(owner==null||r.Site!=null&&owner.Id!=r.Site)return "番库未唯一绑定原合集";
                if(group==null||group.State is not >=0)return "合集缺失或状态异常";
                if(members[r.Aid].SingleOrDefault()?.Id!=group.Id)return "稿件未在原合集";
                if(slots[(r.Collection,r.Episode)].Count()!=1)return "旧记录同集冲突";
                if(Number(r.Title)!=r.Episode)return "标题集号待核";
                var aliases=new NativeAlias.Names(owner.Site,names);
                if(!aliases.Usable||!aliases.Exact(r.Show)||!aliases.Exact(group.Title)||
                   !aliases.Exact(NativeOrder.Labels.Replace(r.Title.Normalize(NormalizationForm.FormKC),"")))
                    return "番名或季别待核";
                if(group.Members.Any(a=>a!=r.Aid&&Number(videos[a].Title)==r.Episode))return "合集内同集冲突";
                return "身份和归属一致";
            }
            var check=Check();
            result.Add(new(r.Aid,r.Bvid,r.Title,r.Show,r.Episode,r.Collection,matched?archive[r.Aid].Status:"身份待核",
                matched?current!.Reason:"",check,matched,check=="身份和归属一致",local.Render(r),
                local.Find(r.Episode,matched&&owner!=null&&check=="身份和归属一致"?
                    names.Where(new NativeAlias.Names(owner.Site,names).Exact).ToArray():[r.Show])));
        }
        foreach(var v in data.Videos.Where(x=>!exact.Contains(x.Aid)&&
                    (x.State is -2 or -4||NativeReview.TrafficAffected(x.State,x.Reason)))){
            var group=members[v.Aid].Count()==1?members[v.Aid].Single():null;
            var title=NativeOrder.Labels.Replace(v.Title.Normalize(NormalizationForm.FormKC),"");
            var episode=Number(v.Title);
            result.Add(new(v.Aid,v.Bvid,v.Title,group?.Title??"",episode,group?.Id,archive[v.Aid].Status,v.Reason,
                "无旧回执",false,false,"未记录旧成片",episode.HasValue?local.Find(episode.Value,[title]):[]));
        }
        return result.OrderBy(x=>x.Status switch{"公开限流"=>0,"退回"=>1,"锁定"=>2,"审核中"=>3,_=>4})
            .ThenBy(x=>x.Show).ThenBy(x=>x.Episode).ToArray();
    }
    static string[] Aliases(ShowRow owner)=>[owner.Site,owner.Local,..Store.AliasNames(owner.Aliases),..Store.AliasNames(owner.Aliases,"localAliases")];
}
