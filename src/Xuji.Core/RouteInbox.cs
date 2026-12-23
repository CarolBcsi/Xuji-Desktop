using System.Text.Json;

namespace Xuji.Core;
public sealed partial class Store {
    // The inbox can also be used independently. Only source-backed receipts have a route fence.
    void InitRouteProof()=>Exec("""
        CREATE TABLE IF NOT EXISTS shelf_receipt(
            inbox INTEGER PRIMARY KEY, route TEXT NOT NULL, intake INTEGER);
        CREATE UNIQUE INDEX IF NOT EXISTS shelf_receipt_item ON shelf_receipt(intake) WHERE intake IS NOT NULL;
        """);
    public long[] WatchSourceInbox(SourceRoute[] routes,string folder,string tail,bool bind,long generation){
        var selected=routes.ToArray();
        if(selected.Length is <1 or >200||selected.Select(x=>(x.Show,x.Season)).Distinct().Count()!=1||
            selected.Select(x=>x.Episode).Distinct().Count()!=selected.Length)
            throw new InvalidOperationException("请选择同一番季的 1 至 200 个不同分集。");
        if(Control()!=("simulation",generation))throw new InvalidOperationException("运行代次已变化。");
        var show=selected[0].Show;var season=selected[0].Season;
        folder=ShelfFiles.Folder(folder);
        tail=CheckedShelfFile(tail);
        var open=DiscoveryQueue(DateTimeOffset.UtcNow).Where(g=>g.Id==show&&g.Season==season).ToLookup(g=>g.Episode);
        var gaps=selected.Select(route=>{
            var matches=open[route.Episode];
            if(matches.Count()!=1)throw new InvalidOperationException($"第 {route.Episode} 集没有唯一可信的缺集依据，请核对。");
            var gap=matches.Single();
            ShelfFiles.Sample(folder,InboxItem.NameFor(gap));
            return gap;
        }).ToArray();
        return RegisterInbox(gaps,folder,tail,bind,generation,null,ids=>RecordInboxRoutes(ids,selected,bind));
    }
    void RecordInboxRoutes(long[] ids,SourceRoute[] selected,bool bind){
            var show=selected[0].Show;var season=selected[0].Season;
            if(!CanRunScope("preparation",show))throw new InvalidOperationException("准备已暂停。");
            var current=SourceRoutes(show,season).ToHashSet();
            if(!selected.All(current.Contains))throw new InvalidOperationException("来源、线路或集号已变化，整批未登记。");
            InitRouteProof();
            for(int i=0;i<ids.Length;i++)
                Exec("INSERT INTO shelf_receipt(inbox,route) VALUES($0,$1)",ids[i],JsonSerializer.Serialize(selected[i]));
            Event("SHELF_INBOX",$"{show} S{season} · {ids.Length} 集 · 仅模拟绑定={bind}");
    }
    static string CheckedShelfFile(string file)=>ShelfFiles.Sample(Path.GetDirectoryName(file)??"",Path.GetFileName(file));
    static bool SameOrigin(SourceRoute prior,SourceRoute current)=>
        prior with{Alternatives=current.Alternatives}==current;
    SourceRoute? ReadRoute(long id,bool intake){
        if(!MigrationTable("shelf_receipt"))return null;
        using var q=Cmd(intake?"SELECT route FROM shelf_receipt WHERE intake=$0":"SELECT route FROM shelf_receipt WHERE inbox=$0",id);
        if(q.ExecuteScalar() is not string json)return null;
        try{return JsonSerializer.Deserialize<SourceRoute>(json)??throw new InvalidDataException("来源凭据损坏");}
        catch(JsonException e){throw new InvalidDataException("来源凭据损坏",e);}
    }
    bool ValidOrigin(SourceRoute proof,string show,int season,int episode,bool handedOff=false){
        if(PlaybackLineBlocklist.Listed(proof.Source,proof.Line))return false;
        if(proof.Show!=show||proof.Season!=season||proof.Episode!=episode)return false;
        // Policy edits govern new handoffs, never substitute a different source in a received job.
        // Continue checking live source bindings, pins, ordering, pauses and the exact mapped revision.
        var options=handedOff?ApplyEdition(RawSourceOptions(show,season),proof.Edition??DefaultEdition):
            SourceOptions(show,season);
        if(proof.BatchPolicy==null)return options.FirstOrDefault(x=>x.Episode==episode) is {} winner&&SameOrigin(proof,winner);
        return proof.Attachment&&(handedOff||proof.BatchPolicy==BatchPolicy(show,season))&&
            options.Any(x=>SameOrigin(proof with{BatchPolicy=null},x));
    }
    void CheckWatchedRoute(InboxItem item,long? handoff=null){
        var proof=ReadRoute(item.Id,false);
        if(proof==null){
            if(RequiresWeekProof(item.Id,false))throw new InvalidDataException("周收件来源凭据缺失。");
            return;
        }
        var g=item.Gap;
        if(!ValidOrigin(proof,g.Id,g.Season,g.Episode))throw new InvalidOperationException("多源选择已变化");
        CheckedShelfFile(item.ExpectedPath);
        CheckedShelfFile(item.Tail);
        if(handoff.HasValue){
            CheckWeekDuplicate(item.Id,handoff.Value);
            using var update=Cmd("UPDATE shelf_receipt SET intake=$0 WHERE inbox=$1 AND intake IS NULL",handoff.Value,item.Id);
            if(update.ExecuteNonQuery()!=1)throw new InvalidOperationException("来源凭据已使用");
            Event("SHELF_HANDOFF",$"{proof.Source} · {proof.Show} S{proof.Season}E{proof.Episode} → #{handoff}");
        }
    }
    string? OriginHold(IntakeJob job){
        try{
            var proof=ReadRoute(job.Id,true);
            if(proof==null)return RequiresWeekProof(job.Id,true)?"周收件来源凭据缺失，请复核。":null;
            if(PlaybackLineBlocklist.Listed(proof.Source,proof.Line)||WatchLineBlocked(job))return PlaybackLineBlocklist.Rejected;
            if(!ValidOrigin(proof,job.Show,job.Season,job.Episode,handedOff:true)&&
               !WatchPlayVerified(job,proof,BangumiFor(job.Show)??0))return "来源或线路已变化，不能继续。";
            CheckedShelfFile(job.Source);CheckedShelfFile(job.Tail);
            return null;
        }catch(Exception ex)when(ex is IOException or InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException){
            return "多源文件或来源凭据不可用，请复核。";
        }
    }
}
