using System.Text.Json;

namespace Xuji.Core;

internal sealed record BangumiHint(string Show,string ExpectedTitle,int Subject,string Name,string Chinese,int Year,
    string AirNumbers,string Sequence);
internal sealed record BangumiProposal(ShowRow Owner,BangumiEntry? Subject,string Basis,string Numbers){
    public bool CanSelect=>Subject!=null;
    public string Display=>Subject==null?"—":$"{Subject.Chinese}  /  {Subject.Name}";
    public string Switches=>!Owner.Tracking?"未追踪":!Owner.Download?"追踪":!Owner.Upload?"追踪、下载":"追踪、下载、投稿";
}

public sealed partial class Store {
    const string ReviewFile="bangumi-review.json";
    static BangumiHint[] ReadHints(string folder){
        var path=Path.Combine(folder,ReviewFile);
        if(!File.Exists(path))return [];
        MediaEngine.RejectLinks(path);
        using var stream=File.OpenRead(path);
        if(stream.Length is <2 or >1024*1024)throw new InvalidDataException("Bangumi 核对表大小异常。");
        var rows=JsonSerializer.Deserialize<BangumiHint[]>(stream,new JsonSerializerOptions{AllowDuplicateProperties=false,MaxDepth=5});
        if(rows==null||rows.Length>2000||rows.Any(r=>r==null||string.IsNullOrWhiteSpace(r.Show)||
               string.IsNullOrWhiteSpace(r.ExpectedTitle)||r.Subject<=0||r.AirNumbers==null||r.Sequence==null)||
           rows.DistinctBy(r=>r.Show).Count()!=rows.Length||rows.DistinctBy(r=>r.Subject).Count()!=rows.Length)
            throw new InvalidDataException("Bangumi 核对表缺少条目或编号不唯一。");
        if(rows.Length>0)BangumiCalendar.Unique(rows.Select(r=>new BangumiEntry(r.Subject,r.Name,r.Chinese,0,r.Year)));
        return rows;
    }

    static bool Compatible(ShowRow show,BangumiEntry entry){
        var names=WatchNames(new[]{show.Site,show.Local}.Concat(AliasNames(show.Aliases)).Concat(AliasNames(show.Aliases,"localAliases")));
        var subject=WatchNames([entry.Chinese,entry.Name],entry.Year);
        return !subject.Conflict&&!names.Conflict&&subject.Part==names.Part&&
            (names.Season==subject.Season||names.Season==0&&subject.Season==1||names.Season==1&&subject.Season==0)&&
            (names.Year==0||subject.Year==0||names.Year==subject.Year);
    }

    internal BangumiProposal[] PendingBangumi(string? directory=null){
        var hints=ReadHints(directory??AppContext.BaseDirectory).ToDictionary(x=>x.Show);
        var entries=BangumiEntries().ToDictionary(x=>x.Id);
        var claimed=BangumiOwners();
        var linked=claimed.Values.ToHashSet();
        var flags=LibraryFlags();
        var result=new List<BangumiProposal>();
        foreach(var owner in Shows().Where(s=>s.Tracking&&!linked.Contains(s.Id)&&!flags.GetValueOrDefault(s.Id).Removed)){
            void Hold(string why)=>result.Add(new(owner,null,why,"—"));
            if(IsReviewBlocked(owner.Id)){Hold("审核暂停");continue;}
            if(!hints.TryGetValue(owner.Id,out var hint)||owner.Site!=hint.ExpectedTitle){
                Hold("请在 Bangumi 日历按番名或编号查找");continue;
            }
            if(claimed.ContainsKey(hint.Subject)){Hold("推荐编号已有归属");continue;}
            var target=new BangumiEntry(hint.Subject,hint.Name,hint.Chinese,0,hint.Year);
            string basis="随包条目";
            if(entries.TryGetValue(hint.Subject,out var current)){
                static bool SameTitle(string left,string right)=>
                    System.Net.WebUtility.HtmlDecode(left)==System.Net.WebUtility.HtmlDecode(right);
                if(!SameTitle(current.Name,target.Name)||!SameTitle(current.Chinese,target.Chinese)||
                   current.Year!=0&&hint.Year!=0&&current.Year!=hint.Year){
                    Hold("日历标题或年份已更改，请复核");continue;
                }
                target=current;basis="本机日历";
            }
            if(!Compatible(owner,target)){Hold("季号、分部或年份冲突");continue;}
            string numbers=hint.AirNumbers==hint.Sequence?hint.AirNumbers:$"季内 {hint.AirNumbers} / 总序 {hint.Sequence}";
            result.Add(new(owner,target,basis+(target.Chinese==owner.Site?" · 同名":" · 译名待核"),numbers));
        }
        return result.OrderByDescending(x=>x.CanSelect).ThenByDescending(x=>x.Owner.Upload).ToArray();
    }

    internal int AcceptBangumi(IReadOnlyList<BangumiProposal> chosen,string? directory=null)=>Atomic(()=>{
        ShelfStopped();
        if(chosen.Count==0||chosen.Any(r=>r.Subject==null)||chosen.DistinctBy(r=>r.Owner.Id).Count()!=chosen.Count||
            chosen.DistinctBy(r=>r.Subject!.Id).Count()!=chosen.Count)
            throw new InvalidOperationException("请选择各自唯一的 Bangumi 关联。");
        var current=PendingBangumi(directory).ToHashSet();
        if(!chosen.All(current.Contains))throw new InvalidOperationException("名单或日历已变化，请重新核对。");
        foreach(var row in chosen){
            var e=row.Subject!;
            Exec("INSERT OR IGNORE INTO bangumi_calendar(subject,name,cn,day,year) VALUES($0,$1,$2,$3,$4)",e.Id,e.Name,e.Chinese,e.Weekday,e.Year);
            if(!BindBangumiCore(row.Owner.Id,e.Id))throw new InvalidOperationException("关联已变化，本批未写入。");
        }
        Event("BANGUMI_REVIEW",$"逐项确认 {chosen.Count} 项，季集编号、投稿开关与合集未改变。");
        return chosen.Count;
    });
}
