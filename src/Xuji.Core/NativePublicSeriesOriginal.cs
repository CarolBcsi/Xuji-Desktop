using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Xuji.Core;

public sealed partial class Store {
    internal void NoteSeriesMember(long collection,int episode,string message)=>
        Event("NATIVE_SERIES_MEMBER",$"{collection} E{episode} · {message}");
    // Never persist the account form. The downloader may use this narrow hint
    // only while it has this exact directory and the same enabled policy.
    sealed record PublicSeriesSource(SeriesSplitSetting Policy,int Season,int Episode,DirectoryVideo Video);
    static readonly ConditionalWeakTable<CreatorDirectory,ConcurrentDictionary<(long Uid,string Db,long Aid),PublicSeriesSource>>
        publicSeriesSources=new();

    internal void OfferPublicSeriesSource(CreatorDirectory directory,NativeCreator.PublicSeriesSnapshot snapshot){
        var policy=snapshot.Setting;
        if(snapshot.Owner.Uid<=0||snapshot.BeforeCid<=0||snapshot.Rechecked||
           CurrentPublicIndex() is not {} index||!ReferenceEquals(index.Directory,directory)||index.Uid!=snapshot.Owner.Uid||
           ActiveSeriesSplit(index.Uid,policy.Show,policy.Subject,policy.Collection)!=policy||
           !directory.Videos.Contains(snapshot.Original))return;
        var observed=publicSeriesSources.GetOrCreateValue(directory);
        observed[(index.Uid,index.Database,snapshot.Original.Aid)]=new(policy,snapshot.Season,snapshot.Episode,snapshot.Original);
    }

    internal bool RequiresPublicSeriesOriginal(string show,int subject,int season,int ep){
        if(CurrentPublicIndex() is not {} index||!publicSeriesSources.TryGetValue(index.Directory,out var observations))return false;
        var found=observations.Where(kv=>kv.Key.Uid==index.Uid&&kv.Key.Db==index.Database).Select(kv=>kv.Value)
            .Where(s=>s.Policy.Show==show&&s.Policy.Subject==subject&&s.Season==season&&s.Episode==ep).ToArray();
        if(found is not [{Video.State:0} candidate])return false;
        var collection=candidate.Policy.Collection;
        return ActiveSeriesSplit(index.Uid,show,subject,collection)==candidate.Policy&&
            !PublicSeriesPending(index.Uid,collection,ep)&&
            index.Directory.Videos.SingleOrDefault(v=>v.Aid==candidate.Video.Aid)==candidate.Video&&
            !SeriesUploadHeld(show)&&!IsReviewBlocked(show,season,ep)&&ReceptionRule(show,season).Includes(ep)&&
            !NativePosts(index.Uid).Any(p=>p.Aid==candidate.Video.Aid||p.Collection==collection&&p.Episode==ep)&&
            !ManualUploadQueue(index.Uid).Any(q=>q.Removed&&q.Collection==collection.ToString()&&q.Episode==ep);
    }
}

public sealed partial class NativeCreator {
    DateTimeOffset nextSeriesCandidate;
    readonly Dictionary<(long Uid,Guid Token,long Aid),DateTimeOffset> seriesProbes=new();
    // A title is just an ordering hint for a read. PublicMemberTarget still
    // checks the complete account, group and episode before any inspection.
    internal static IEnumerable<(SeriesSplitSetting Policy,long Aid)> PublicSeriesProbeOrder(
        CreatorDirectory directory,SeriesSplitSetting[] settings,UploadPriorityOrder order){
        var groups=directory.Seasons.Where(g=>g.State==0).ToDictionary(g=>g.Id);
        var members=settings.Where(s=>groups.ContainsKey(s.Collection))
            .SelectMany(s=>groups[s.Collection].Members.Select(aid=>(Policy:s,Aid:aid)));
        if(!order.Any)return members;
        var singles=order.Targets.Where(t=>t.Episode>0).Select(t=>t.Collection).ToHashSet();
        var titles=singles.Count>0?directory.Videos.ToDictionary(v=>v.Aid,v=>v.Title):null;
        return members.OrderBy(x=>order.Rank(x.Policy.Collection,
            titles!=null&&singles.Contains(x.Policy.Collection.ToString())&&titles.TryGetValue(x.Aid,out var title)?
                ExistingOrder.Episode(title):0));
    }
    // Called by a single long-preparation lane. One inspection per tick;
    // a read failure never grants a repost or occupies a submission slot.
    internal async Task ProbePublicSeriesAsync(Store db,long uid,CreatorDirectory directory,NativeAutoSlot grant,
        Func<long,int,bool> allowed,Func<bool> current,CancellationToken ct){
        var now=DateTimeOffset.UtcNow;
        if(now<nextSeriesCandidate||!current()||!ReferenceEquals(Directory,directory)||!grant.Continuous||
            Account?.Uid!=uid||!NativeRepairPlan.Complete(directory))return;
        nextSeriesCandidate=now.AddMinutes(1);
        foreach(var key in seriesProbes.Where(x=>x.Value<=now).Select(x=>x.Key).ToArray())seriesProbes.Remove(key);
        var settings=db.SeriesSplitSettings(uid).Where(p=>p.Collection>0&&grant.HasCollection(p.Collection)).ToArray();
        if(settings.Length==0)return;
        var posts=db.NativePosts(uid).Select(p=>p.Aid).ToHashSet();
        foreach(var (policy,aid) in PublicSeriesProbeOrder(directory,settings,grant.PriorityTurn.Order)){
            var key=(uid,policy.Token,aid);
            if(posts.Contains(aid)||seriesProbes.ContainsKey(key))continue;
            if(!current()||!ReferenceEquals(Directory,directory))return;
            if(PublicMemberTarget(db,uid,directory,aid) is not {} target||target.Setting!=policy||
               !allowed(policy.Collection,target.Episode)||db.PublicSeriesPending(uid,policy.Collection,target.Episode))continue;
            seriesProbes[key]=now.AddMinutes(20);
            string step="本人稿件";
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(25));
            try{
                var read=await ReadPublicSeriesSnapshotAsync(db,uid,directory,aid,policy.Token,limit.Token,
                    stage:s=>step=s).ConfigureAwait(false);
                if(!current()||!ReferenceEquals(Directory,directory)||!allowed(policy.Collection,target.Episode))return;
                if(read!=null)db.OfferPublicSeriesSource(directory,read);
                db.NoteSeriesMember(policy.Collection,target.Episode,
                    read==null?step+"待核，保留公开原稿":read.MemberLayout+"已核对公开单 P 的原稿权限、声明及合集顺序，未修改稿件");
            }catch(Exception ex)when(!ct.IsCancellationRequested&&ex is not OutOfMemoryException){
                if(VerificationRequired(ex))throw;
                if(RequiresPause(ex)||NeedsLogin(ex))nextSeriesCandidate=now.AddMinutes(30);
                if(current())db.NoteSeriesMember(policy.Collection,target.Episode,step+"只读核验未完成，保留公开原稿");
            }
            return;
        }
    }
}
