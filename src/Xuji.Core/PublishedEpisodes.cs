using System.Text;

namespace Xuji.Core;

public sealed partial class Store {
    internal Dictionary<string,int> BoundSubjects(){
        InitBangumi();
        using var command=Cmd("""
            SELECT b.show_id,b.subject FROM bangumi_binding b
            JOIN bangumi_calendar c ON c.subject=b.subject WHERE b.subject>0
            """);
        using var reader=command.ExecuteReader();
        var result=new Dictionary<string,int>(StringComparer.Ordinal);
        while(reader.Read())result.Add(reader.GetString(0),reader.GetInt32(1));
        return result;
    }
    // Read-through advice for the in-process downloader only. It is never a receipt
    // and cannot authorize publishing, changing a binding, or dropping a local file.
    sealed record PublicIndex(object Session,string Database,long Uid,CreatorDirectory Directory,
        Dictionary<(string Show,int Season,int Episode),(int Subject,string Collection)> Entries,
        Dictionary<(string Show,int Season,int Episode),NativeRepairItem> Repairs);
    static PublicIndex? publicIndex;

    internal static void ClearPublished(object session){
        var prior=Volatile.Read(ref publicIndex);
        if(prior?.Session==session)Interlocked.CompareExchange(ref publicIndex,null,prior);
    }
    internal void IndexPublished(object session,long uid,CreatorDirectory directory){
        ClearPublished(session);
        if(uid<=0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Any(g=>!g.Complete||g.Count!=g.Members.Length)||
            directory.Videos.DistinctBy(v=>v.Aid).Count()!=directory.Videos.Length||
            directory.Seasons.DistinctBy(g=>g.Id).Count()!=directory.Seasons.Length)return;
        InitShelf();
        var titles=NativeAlias.Index(this);
        var groups=directory.Seasons.ToDictionary(s=>s.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var all=directory.Seasons.SelectMany(s=>s.Members).ToArray();
        if(all.Distinct().Count()!=all.Length)return;
        var publicVideos=directory.Videos.Where(v=>v.State==0).ToDictionary(v=>v.Aid);
        var entries=BangumiEntries().ToDictionary(e=>e.Id);
        var index=new PublicIndex(session,db.DataSource,uid,directory,new(),new());
        foreach(var row in Shows().Where(x=>x.Tracking&&x.Download&&x.Season!="")){
            if(!groups.TryGetValue(row.Season,out var group)||group.State is <0||
                !titles.TryGetValue(row.Season,out var aliases)||BangumiFor(row.Id) is not int id||
                !entries.TryGetValue(id,out var entry))continue;
            var names=new NativeAlias.Names(row.Site,aliases);
            if(!names.Usable||!names.Exact(group.Title))continue;
            var season=WatchSeason(row,entry);
            if(season<=0)continue;
            foreach(var aid in group.Members){
                if(!publicVideos.TryGetValue(aid,out var video))continue;
                var title=video.Title.Normalize(NormalizationForm.FormKC);
                var labels=NativeOrder.Labels.Matches(title);
                if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out int ep)||
                    !names.Exact(NativeOrder.Labels.Replace(title,"").Trim()))continue;
                index.Entries[(row.Id,season,ep)]=(id,row.Season);
            }
        }
        Volatile.Write(ref publicIndex,index);
    }
    internal void IndexRepairPlan(object session,long uid,CreatorDirectory directory,NativeRepairItem[] items){
        var index=Volatile.Read(ref publicIndex);
        if(index==null||index.Session!=session||index.Database!=db.DataSource||index.Uid!=uid||
            !ReferenceEquals(index.Directory,directory))return;
        var known=directory.Videos.ToDictionary(v=>v.Aid);
        var repairs=new Dictionary<(string,int,int),NativeRepairItem>();
        foreach(var set in items.Where(r=>r.Uid==uid&&r.ShowId!=""&&r.Season>0&&r.Episode>0&&
            known.GetValueOrDefault(r.Original.Aid)==r.Original).GroupBy(r=>(r.ShowId,r.Season,r.Episode))){
            if(index.Entries.ContainsKey(set.Key))continue;
            var first=set.First();
            repairs[set.Key]=set.Count()==1?first:first with{Blocked="同集多个原稿，暂缓自动备片"};
        }
        Interlocked.CompareExchange(ref publicIndex,index with{Repairs=repairs},index);
    }
    PublicIndex? CurrentPublicIndex(){
        var index=Volatile.Read(ref publicIndex);
        if(index==null||index.Database!=db.DataSource)return null;
        var age=DateTimeOffset.UtcNow-index.Directory.Captured;
        return age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(40)?index:null;
    }
    internal NativeRepairItem? ReadRepair(string show,int season,int episode){
        var item=CurrentPublicIndex()?.Repairs.GetValueOrDefault((show,season,episode));
        if(item==null||!item.Ready)return item;
        return BangumiFor(show)==item.Subject&&Shows().Any(s=>s.Id==show&&s.Tracking&&s.Download&&
            s.Season==item.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture))?
            item:item with{Blocked="名单或合集已变化，等待重新同步"};
    }
    internal bool ReadVerifiedPublished(string show,int season,int episode){
        var index=CurrentPublicIndex();
        return index!=null&&index.Entries.TryGetValue((show,season,episode),out var known)&&BangumiFor(show)==known.Subject&&
            Shows().Any(s=>s.Id==show&&s.Season==known.Collection);
    }
}
