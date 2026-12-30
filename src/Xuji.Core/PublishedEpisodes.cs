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
        var titles=NativeAlias.Index(this,directory);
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
            var first=set.First();
            if(index.Entries.ContainsKey(set.Key)&&!(set.Count()==1&&first is {MemberProbe:true,Original.State:0}&&first.CanInspect))continue;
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
    // This identity is a read-only lookup key for an older account archive.
    // It grants no rights and must never be inserted as a local receipt.
    internal NativeRepairItem[] HistoricalRepairTargets(long uid,CreatorDirectory current,bool includeParked=false){
        return HistoricalTargets(uid,current,includeParked,false);
    }
    internal NativeRepairItem[] HistoricalInspectionTargets(long uid,CreatorDirectory current)=>
        HistoricalTargets(uid,current,false,true);
    internal NativeRepairItem[] HistoricalForPreparation(long uid,CreatorDirectory current,NativeAutoSlot grant,bool inspect)=>
        grant.Continuous?HistoricalTargets(uid,current,!inspect,inspect,grant):[];
    NativeRepairItem[] HistoricalTargets(long uid,CreatorDirectory current,bool includeParked,bool inspect,NativeAutoSlot? grant=null){
        var index=CurrentPublicIndex();
        if(index==null||index.Repairs.Count==0||uid<=0||index.Uid!=uid||index.Directory.Captured!=current.Captured||
            grant!=null&&!ReferenceEquals(current,index.Directory)||
            !NativeRepairPlan.Complete(current))return [];
        var known=NativePosts(uid).Concat(PreviousForCleanup(uid)).ToArray();
        var existing=NativeReviews(uid);
        var pending=PendingHistoricalEdits(uid).Select(p=>p.Target).Concat(PendingHistoricalReposts(uid).Select(p=>p.Target)).ToArray();
        var enabled=grant==null?NativeAutoSlot.Preview(this,uid):NativePreparation.WorkflowOwners(this,uid,grant);
        var excluded=ManualUploadQueue(uid).Where(q=>q.Removed).Select(q=>(q.Collection,q.Episode)).ToHashSet();
        var preserved=ProtectedForCleanup(uid);
        var removed=ManualSeasonExclusions(uid);
        return index.Repairs.Values.Where(r=>r.CanInspect&&r.Uid==uid&&r.Original.Aid>0&&
            !known.Any(p=>p.Aid==r.Original.Aid||p.Bvid==r.Original.Bvid||p.Title==r.Original.Title||
                p.Collection==r.Collection&&p.Episode==r.Episode)&&
            !existing.Any(p=>p.Aid==r.Original.Aid||p.Collection==r.Collection&&p.Episode==r.Episode)&&
            !pending.Any(p=>p.Original.Aid==r.Original.Aid||p.Original.Bvid==r.Original.Bvid||
                p.Collection==r.Collection&&p.Episode==r.Episode)&&
            enabled.Contains((r.ShowId,r.Subject,r.Collection.ToString()))&&
            (includeParked||!excluded.Contains((r.Collection.ToString(),r.Episode)))&&
            !preserved.Contains(r.Original.Aid)&&!removed.Contains((r.Collection,r.Original.Aid))&&
            !IsReviewBlocked(r.ShowId,r.Season,r.Episode)&&
            current.Videos.Contains(r.Original)&&
            (r.MissingLockProbe?
                inspect&&r.MemberProbe&&r.Original.State==-4&&r.Collection==r.OriginalCollection&&
                !current.Seasons.Any(g=>g.Id==r.Collection||g.Members.Contains(r.Original.Aid))&&
                !ManualSeasonEdits(uid).Any(x=>x.Collection==r.Collection&&x.Aid==0):
                current.Seasons.Any(g=>g.Id==r.Collection&&g.State==0&&g.Complete&&
                    (!r.MemberProbe||g.Members.Contains(r.Original.Aid)))&&
                !current.Seasons.Any(g=>g.Id!=r.Collection&&g.Members.Contains(r.Original.Aid)))&&
            BoundRepair(r)==r)
            .Select(r=>inspect?r:PromoteRepair(r)).Where(r=>inspect||r.Ready)
            .OrderBy(r=>r.Collection).ThenByDescending(r=>r.Episode).ToArray();
    }
    internal NativeRepairItem? ReadRepair(string show,int season,int episode){
        var item=CurrentPublicIndex()?.Repairs.GetValueOrDefault((show,season,episode));
        if(item==null||!item.CanInspect)return item;
        return PromoteRepair(BoundRepair(item));
    }
    NativeRepairItem BoundRepair(NativeRepairItem item)=>
        BangumiFor(item.ShowId)==item.Subject&&Shows().Any(s=>s.Id==item.ShowId&&s.Tracking&&s.Download&&
            s.Season==item.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture))?
            item:item with{Blocked="名单或合集已变化，等待重新同步"};
    NativeRepairItem PromoteRepair(NativeRepairItem item){
        if(item.MissingLockProbe||!item.MemberProbe||!item.CanInspect||HistoricalEvidence(item) is not {Code:"edit_attempt",Cid:>0} proof||
            proof.Due(DateTimeOffset.UtcNow))return item;
        var traffic=item.Original.State==0?ReadHistoricalTraffic(item,proof):null;
        return item.Original.State==0&&traffic==null?item:item with{MemberProbe=false,Traffic=traffic};
    }
    // UI only. The session index must retain the immutable plan so expiration
    // or a later negative owner read immediately revokes an earlier result.
    internal NativeRepairItem DisplayRepair(NativeRepairItem item){
        if(!item.CanInspect)return item;
        var proof=HistoricalEvidence(item);
        if(proof!=null&&!proof.Due(DateTimeOffset.UtcNow)&&(!proof.Candidate||
            proof.Code is "edit_disabled" or "edit_denied" or "locked"))
            return item with{Blocked=proof.Display.Message};
        if(item.MissingLockProbe)return item with{Blocked="原合集未见，先核对锁定原因。保留原稿，不重投。"};
        if(!item.MemberProbe)return item;
        var live=PromoteRepair(BoundRepair(item));
        if(!live.Ready)return live.Blocked!=""?live:live with{Blocked="同合集历史原稿等待定点核对身份、编辑权限和视频编号。"};
        return live with{Reason=proof?.ReturnProof!=null?HistoricalReturnProof.Summary:
            live.Reason+(live.Traffic!=null?" · 第一档加长":" · 短版修订")};
    }
    internal bool ReadVerifiedPublished(string show,int season,int episode){
        var index=CurrentPublicIndex();
        return index!=null&&index.Entries.TryGetValue((show,season,episode),out var known)&&
            !(index.Repairs.ContainsKey((show,season,episode))&&ReadRepair(show,season,episode) is {Ready:true,Traffic:not null})&&
            BangumiFor(show)==known.Subject&&
            Shows().Any(s=>s.Id==show&&s.Season==known.Collection);
    }
}
