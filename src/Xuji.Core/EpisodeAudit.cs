using System.Text.Json;
using System.Globalization;

namespace Xuji.Core;

// The local collection snapshot can rule out a duplicate. It never grants submission.
public sealed record EpisodeAudit(string Show,string Title,int Subject,int Season,string Collection,
    int[] Aired,int[] Originals,int[] Rendered,int[] Public,int[] Review,int[] Candidates,string Note);

public sealed partial class Store {
    public EpisodeAudit[] AuditEpisodes(string raw,string output,string snapshot,
        CancellationToken token=default)=>AuditEpisodesCore(raw,output,snapshot,null,token);

    internal EpisodeAudit[] AuditEpisodesCore(string raw,string output,string snapshot,
        Func<int,CalendarEpisode[]>? lookup,CancellationToken token){
        var shows=Shows().Where(s=>s.Tracking&&!IsShowRemoved(s.Id)).ToArray();
        var materials=TrackedLocalFiles.Scan(raw,shows,token);
        var renders=TrackedLocalFiles.Scan(output,shows,token);
        if(Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(output)),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("原素材和出片目录不能相同。");
        JsonDocument Read(string name){
            var path=Path.Combine(snapshot,name);
            MediaEngine.RejectLinks(path);
            using var file=File.OpenRead(path);
            if(file.Length is <2 or >33554432)throw new InvalidDataException("B 站快照大小异常。");
            return JsonDocument.Parse(file,new(){AllowDuplicateProperties=false,MaxDepth=24});
        }
        using var collections=Read("collection_episodes.json");
        using var videos=Read("bili_down.json");
        var c=collections.RootElement;
        var v=videos.RootElement;
        foreach(var root in new[]{c,v})
            if(!root.GetProperty("ok").GetBoolean()||!root.GetProperty("complete").GetBoolean())
                throw new InvalidDataException("B 站快照未完成。");
        var checkedAt=c.GetProperty("checkedAt").GetDateTimeOffset();
        var videoAt=v.GetProperty("checkedAt").GetDateTimeOffset();
        if(!c.GetProperty("episodesComplete").GetBoolean()||c.GetProperty("conflicts").GetArrayLength()!=0||
           (checkedAt-videoAt).Duration()>TimeSpan.FromHours(1)||v.GetProperty("total").GetInt32()!=v.GetProperty("items").GetArrayLength())
            throw new InvalidDataException("B 站合集和稿件快照不一致。");
        var byId=c.GetProperty("collections").EnumerateArray().ToDictionary(r=>r.GetProperty("id").ToString());
        var states=v.GetProperty("items").EnumerateArray().ToDictionary(r=>r.GetProperty("aid").GetInt64(),r=>r.GetProperty("state").GetInt32());
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var today=DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var busy=Intakes().ToLookup(x=>(x.Show,x.Season));
        var taken=shows.GroupBy(x=>x.Season).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var rows=new List<EpisodeAudit>();
        foreach(var s in shows){
            token.ThrowIfCancellationRequested();
            var id=BangumiFor(s.Id)??0;
            var season=Ordinal(s,calendar.GetValueOrDefault(id));
            var proof=Proof(s.Id);
            var air=id<=0?[]:lookup!=null?lookup(id):proof?.Subject==id&&proof.Season==season&&proof.Title==s.Site?proof.Air:[];
            var aired=air.Where(x=>DateOnly.TryParseExact(x.Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)&&d<=today)
                .Select(x=>x.Episode).Distinct().Order().ToArray();
            var live=new HashSet<int>();var review=new HashSet<int>();
            var reason=id==0?"待关联 Bangumi":season<=0?"季号冲突":air.Length==0?"排期待核":"";
            if(!taken.Contains(s.Season)&&byId.TryGetValue(s.Season,out var group)&&group.GetProperty("episodesComplete").GetBoolean()){
                foreach(var e in group.GetProperty("episodes").EnumerateArray()){
                    var ep=e.GetProperty("ep").GetInt32();
                    if(ep<=0)continue;
                    if(states.TryGetValue(e.GetProperty("aid").GetInt64(),out var state)&&state==0)live.Add(ep);
                    else review.Add(ep);
                }
                foreach(var dup in group.GetProperty("duplicates").EnumerateArray())review.Add(dup.GetProperty("ep").GetInt32());
            }else reason="合集缺失、重复或不完整";
            var done=renders[s.Id].Union(PublicVodShelf.LocalEpisodes(s.Id,id,season,token)).Order().ToArray();
            var rule=season>0?ReceptionRule(s.Id,season):NoEpisodes;
            var candidates=reason!=""||!s.Download?[]:aired.Except(live).Except(review).Except(materials[s.Id]).Except(done)
                .Except(busy[(s.Id,season)].Select(j=>j.Episode)).Where(n=>rule.Includes(n)&&!IsReviewBlocked(s.Id,season,n)).ToArray();
            rows.Add(new(s.Id,s.Site,id,season,s.Season,aired,materials[s.Id],done,live.Order().ToArray(),review.Order().ToArray(),candidates,
                reason!=""?reason:!s.Download?"只追踪":$"合集快照 {checkedAt.ToLocalTime():MM-dd HH:mm}，候选需核实线路与平台状态"));
        }
        return rows.OrderByDescending(x=>x.Candidates.Length).ThenBy(x=>x.Subject).ToArray();
    }
}
