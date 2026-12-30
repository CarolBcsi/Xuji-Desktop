using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A partial read must never extend the 40 minute validity of a full snapshot.
    static readonly TimeSpan FullRefreshAge=TimeSpan.FromMinutes(30);
    readonly TimeSpan reviewRefreshInterval=TimeSpan.FromSeconds(30);
    readonly Dictionary<long,DateTimeOffset> reviewNotBefore=new();
    readonly HashSet<long> changedCollections=new();
    readonly ReviewHandoff handoff=new();
    string focusedLabel="";
    bool quickHandoff,fullReadRequired;
    DateTimeOffset membershipChangedAt;

    // Keep at most one whole directory for adoption. Other completed reads
    // reserve a place in the next targeted pass, never a second write grant.
    internal sealed class ReviewHandoff {
        NativeDirectoryPrefetch? held;
        readonly Dictionary<(long Uid,long Aid),DateTimeOffset> waiting=new();
        readonly HashSet<(long Uid,long Aid)> seen=new();
        // A private read is display-only until the publisher yields its directory.
        // Keep just the observed identity, status and time, never a second directory.
        internal sealed record Observation(string Bvid,string Title,int PlatformState,DateTimeOffset CheckedAt);
        readonly Dictionary<(long Uid,long Aid),Observation> observations=new();
        internal Observation? Latest(NativePost post,DateTimeOffset baseline,DateTimeOffset now){
            if(!observations.TryGetValue((post.Uid,post.Aid),out var view)||view.Bvid!=post.Bvid||
               view.Title!=post.Title||view.CheckedAt<post.Updated||view.CheckedAt<=baseline||
               view.CheckedAt>now||now-view.CheckedAt>TimeSpan.FromMinutes(5))return null;
            return view;
        }
        internal bool Waiting=>waiting.Count!=0;
        internal void Clear(){held=null;waiting.Clear();seen.Clear();observations.Clear();}
        internal void Applied(long uid,IEnumerable<long> aids){
            foreach(var id in aids){waiting.Remove((uid,id));seen.Remove((uid,id));observations.Remove((uid,id));}
        }
        internal NativeDirectoryPrefetch? Take(){
            var result=held;
            held=null;
            seen.Clear();
            return result;
        }
        static bool Terminal(NativeDirectoryPrefetch read,long id)=>
            read.TrafficDetails.ContainsKey(id)||read.Patches[id].Detail.State is -2 or -4;
        static int Rank(NativeDirectoryPrefetch read)=>read.CheckedAids.Any(id=>Terminal(read,id))?2:
            read.CheckedAids.Any(id=>read.Patches[id].Detail.State==0)?1:0;
        internal void Remember(long uid,NativeDirectoryPrefetch read,DateTimeOffset changed){
            if(read.NeedsFullSync)observations.Clear();
            else foreach(var key in observations.Where(x=>read.Started-x.Value.CheckedAt>TimeSpan.FromMinutes(5))
                         .Select(x=>x.Key).ToArray())observations.Remove(key);
            foreach(var id in read.PendingAids)observations.Remove((uid,id));
            if(!read.NeedsFullSync)foreach(long id in read.CheckedAids){
                var detail=read.Patches[id].Detail;
                if(detail.Aid==id&&read.Recent&&(!observations.TryGetValue((uid,id),out var previous)||previous.CheckedAt<read.Started))
                    observations[(uid,id)]=new(detail.Bvid,detail.Title,detail.State,read.Started);
                // Still-public ordinary receipts can require an immediate
                // second membership read. Do not silence them during transfer.
                if(Terminal(read,id))seen.Add((uid,id));
                else if(read.Patches[id].Detail.State!=0)continue;
                waiting.TryAdd((uid,id),read.Started);
            }
            if(held==null||read.NeedsFullSync||!held.Recent||held.Started<=changed||
                Rank(read)>Rank(held)||held.CheckedAids.All(id=>read.CheckedAids.Contains(id)&&
                    (!held.TrafficDetails.ContainsKey(id)||read.TrafficDetails.ContainsKey(id))))
                held=read;
        }
        internal NativePost[] Choose(IEnumerable<NativePost> due,bool transferring,bool handoffOnly){
            bool Queued(NativePost p)=>waiting.ContainsKey((p.Uid,p.Aid));
            var ready=due.Where(p=>!transferring||!seen.Contains((p.Uid,p.Aid))).ToArray();
            var pending=ready.Where(Queued).OrderBy(p=>waiting[(p.Uid,p.Aid)]);
            if(handoffOnly)return pending.Take(4).ToArray();
            // Preserve a turn for each lane before filling any spare slots.
            // The pending membership must lead when two posts share a season.
            return ready.Where(p=>p.Stage is "等待排序" or "入集待核" or "排序待核").Take(1)
                .Concat(pending.Take(1))
                .Concat(ready.Where(p=>p.Stage=="已受理").Take(1))
                .Concat(ready.Where(p=>p.Stage=="已公开入集并核序").Take(1))
                .Concat(ready).DistinctBy(p=>p.Aid).Take(4).ToArray();
        }
    }

    void ResetFocusedReviews(){
        quickHandoff=fullReadRequired=false;
        handoff.Clear();
        focusedLabel="";
        reviewNotBefore.Clear();
        membershipReads.Clear();
        changedCollections.Clear();
    }
    void Handoff(string message){
        quickHandoff=true;
        autoState="waiting";
        nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(1);
        flowHint.Text=status.Text=automaticHint.Text=message;
    }

    bool CanStartFromSnapshot(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CreatorDirectory current){
        var now=DateTimeOffset.UtcNow;
        if(grant.AllowCleanup||approvedRestores.Values.Any(p=>p.Ready)||acceptedThisSession.Count!=0||
            !ReferenceEquals(recentlyChecked,current)||!ReferenceEquals(active.Directory,current)||
            checkedAt>now||now-checkedAt>TimeSpan.FromMinutes(2)||now-current.Captured>TimeSpan.FromMinutes(5)||
            !NativeRepairPlan.Complete(current)||grant.SelectedCategory is not {Animation:true} selected||
            !active.Categories.Contains(selected))return false;
        using var db=new Store(RuntimePaths.Database);
        return !db.NativePosts(user.Uid).Any(p=>p.Aid<=0||p.Stage is "传输中" or "提交待核" or "未提交，待复核");
    }

    NativePost[] DueReviews(NativeIdentity user,NativeAutoSlot grant,CreatorDirectory directory,CreatorQueueItem? uploading,
        bool handoffOnly=false){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var videos=directory.Videos.ToDictionary(v=>v.Aid);
        var reviews=db.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
        var excluded=db.ManualSeasonExclusions(user.Uid);
        bool Traffic(NativePost p)=>grant==cleanupGrant&&TrafficProbeDue(p,reviews.GetValueOrDefault(p.Aid),now,
            trafficProbeAfter.GetValueOrDefault((user.Uid,p.Aid)));
        // Rotate receipts so a long review cannot starve another series.
        var due=db.NativePosts(user.Uid)
            .Where(p=>p.Aid>0&&grant.CoversEpisode(p.Collection,p.Episode)&&
                (p.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核"||Traffic(p)))
            .Where(p=>uploading==null||uploading.Collection!=p.Collection.ToString()||uploading.Episode!=p.Episode)
            .Where(p=>!excluded.Contains((p.Collection,p.Aid))&&recheckAfter.GetValueOrDefault((user.Uid,p.Aid))<=now&&
                reviewNotBefore.GetValueOrDefault(p.Aid)<=now&&!membershipReads.Waiting(p,directory,now))
            // A receipt outside the complete index is a candidate for addition
            // only if we accepted it after that index was captured.
            .Where(p=>videos.TryGetValue(p.Aid,out var v)?Traffic(p)||v.State is not (-2 or -4 or -50 or -100)||
                reviews.TryGetValue(p.Aid,out var review)&&NativeReview.NeedsFocusedRecheck(p,review,v):
                p.Updated>=directory.Captured&&grant.AcceptedWithMembership(p))
            // Keep the membership/traffic lanes, but offer the review lane
            // the same series' last attempts before unrelated pending rows.
            .OrderByDescending(p=>uploading!=null&&uploading.Collection==p.Collection.ToString()&&
                reviews.GetValueOrDefault(p.Aid) is {Attempt:2 or 3,HadPublicReceipt:false,PendingEdit:null})
            .ThenBy(p=>reviewNotBefore.GetValueOrDefault(p.Aid))
            .ThenByDescending(p=>!videos.ContainsKey(p.Aid)).ThenBy(p=>p.Updated).ThenBy(p=>p.Aid);
        return handoff.Choose(due,uploading!=null,handoffOnly);
    }

    async Task<NativeDirectoryPrefetch?> ReadTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,NativePost[] posts,HashSet<long> groups,int uploading,CancellationToken ct){
        if(posts.Length==0&&groups.Count==0)return null;
        // A previous in-flight check may have added an episode whose original
        // directory row was absent or still under moderation. Read back only
        // those identities alongside their changed section before adoption.
        if(active.ObservedDirectory is {} observed&&!ReferenceEquals(observed,directory)){
            var known=directory.Videos.ToDictionary(v=>v.Aid);
            var changed=observed.Seasons.Where(s=>groups.Contains(s.Id)&&grant.HasCollection(s.Id))
                .SelectMany(s=>s.Members).Where(a=>!known.TryGetValue(a,out var old)||old.State!=0).ToHashSet();
            if(changed.Count>0){
                using var receipts=new Store(RuntimePaths.Database);
                posts=posts.Concat(receipts.NativePosts(user.Uid).Where(p=>changed.Contains(p.Aid)&&
                    groups.Contains(p.Collection)&&p.Stage is "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序"&&
                    (known.ContainsKey(p.Aid)||grant.AcceptedWithMembership(p)))).DistinctBy(p=>p.Aid).ToArray();
            }
        }
        if(uploading>0)focusedLabel=$" · 并行回查 {posts.Length} 条";
        else status.Text=$"定点核对 {posts.Length} 份稿件、{groups.Count} 个合集…";
        try{
            var traffic=new HashSet<long>();
            IReadOnlyDictionary<long,Store.ConfirmedTrafficPart>? parts=null;
            if(grant==cleanupGrant&&posts.Any(p=>p.Stage=="已公开入集并核序")){
                using var store=new Store(RuntimePaths.Database);
                var reviews=store.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
                var now=DateTimeOffset.UtcNow;
                foreach(var p in posts.Where(p=>TrafficProbeDue(p,reviews.GetValueOrDefault(p.Aid),now,
                            trafficProbeAfter.GetValueOrDefault((user.Uid,p.Aid)))))traffic.Add(p.Aid);
                if(traffic.Count!=0)parts=store.ConfirmedTrafficParts(user.Uid,posts.Where(p=>traffic.Contains(p.Aid)),reviews);
            }
            var slice=await Task.Run(()=>active.PrefetchDirectoryAsync(directory,user.Uid,groups,posts,null,ct,traffic,parts),ct);
            ct.ThrowIfCancellationRequested();
            if(closed||active!=client||slot!=grant||active.Account!=user||!ReferenceEquals(directory,active.Directory))return null;
            if(slice.NeedsFullSync){
                using var db=new Store(RuntimePaths.Database);
                db.NoteFocusedFallback(slice.Reason);
            }else{
                var completedAt=DateTimeOffset.UtcNow;
                foreach(var post in posts){
                    reviewNotBefore[post.Aid]=completedAt+reviewRefreshInterval;
                    if(traffic.Contains(post.Aid)&&slice.PendingAids.Contains(post.Aid))
                        trafficProbeAfter[(user.Uid,post.Aid)]=completedAt.AddMinutes(2);
                }
                using var db=new Store(RuntimePaths.Database);
                db.NoteFocusedRead(slice.CheckedAids.Count,slice.PendingAids.Count,groups.Count,uploading,slice.PendingReasons);
                if(uploading>0){
                    focusedLabel=" · "+slice.ProgressLabel;
                    if(slice.CheckedAids is [var checkedAid]&&posts.FirstOrDefault(p=>p.Aid==checkedAid) is {} checkedPost&&
                       slice.Patches.TryGetValue(checkedAid,out var patch)){
                        var detail=patch.Detail;
                        var result=detail.State switch{0=>"公开",-2=>"退回",-4=>"锁定",-30 or -1=>"审核中",
                            -60 or -6=>"处理中",_=>"待复核"};
                        focusedLabel=$" · 定点回读 {checkedPost.Title} · {result}（待归档）";
                    }
                }
            }
            return slice;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&
            (CreatorReadRecovery.Temporary(ex)||NativeCreator.LocalProxyRefused(ex))){
            if(!closed&&active==client&&slot==grant&&active.Account==user){
                var retry=DateTimeOffset.UtcNow+reviewRefreshInterval;
                foreach(var post in posts)
                    if(reviewNotBefore.GetValueOrDefault(post.Aid)<retry)reviewNotBefore[post.Aid]=retry;
                using var db=new Store(RuntimePaths.Database);
                db.RecordCreatorIssue(new CreatorFlowIssue("定点回查稿件和合集"),ex,true);
                reviewNote.Text="回查网络暂不可用，保留回执，稍后再试。";
                if(uploading>0)focusedLabel=" · 定点回查稍后重试";
            }
            return null;
        }
    }

    // Keep moderation reads on a private snapshot throughout the transfer.
    // Verified membership operations are serialized separately; the publisher
    // still owns the original directory until its own receipt is durable.
    async Task<T> TransferWithReviews<T>(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorQueueItem row,Func<CancellationToken,Task<T>> send,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(active.Directory is not {} directory||client!=active||slot!=grant||active.Account!=user||closed)
            throw new InvalidDataException("账号、授权或目录已变化，停止本次传输。");
        using var session=active.BeginTransferMembership(user,directory,grant,row);
        using var side=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var write=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var clock=grant.OwnsOrdinaryTransfer(row)?new PriorityReadClock(row):null;
        using var priorityStop=CancellationTokenSource.CreateLinkedTokenSource(side.Token);
        priorityReadClock=clock;
        async Task Monitor(bool priority){
            try{
                if(priority)await WatchPriorityDuringUpload(active,user,grant,row,session,clock!,priorityStop.Token);
                else await MaintainCollectionsDuringUpload(active,user,grant,directory,row,session,done.Task,side.Token);
            }catch(OperationCanceledException)when(side.IsCancellationRequested||priority&&priorityStop.IsCancellationRequested){}
            catch(Exception ex)when(!ct.IsCancellationRequested&&IsPostingOnlyLimit(ex)&&
                client==active&&active.Account==user&&slot==grant&&grant.Continuous){
                // A read on this side task cannot undo a POST whose receipt may
                // already be durable. Fence future writes in the shared store.
                try{
                    using var db=new Store(RuntimePaths.Database);
                    RememberPostingLimit(db,user.Uid,ex);
                }catch{
                    write.Cancel();
                    throw;
                }
            }
            catch(Exception ex)when(NativeCreator.NeedsLogin(ex)||NativeCreator.RequiresPause(ex)){
                write.Cancel();throw;
            }
        }
        var watch=clock==null?Monitor(false):Task.WhenAll(Monitor(false),Monitor(true));
        try{return await send(write.Token);}
        finally{
            done.TrySetResult();
            priorityReadClock=null;
            priorityStop.Cancel();
            if(!watch.IsCompleted)side.CancelAfter(TimeSpan.FromSeconds(1));
            try{await watch;}finally{focusedLabel=priorityReadLabel="";}
        }
    }

    void CheckTargetScope(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var db=new Store(RuntimePaths.Database);
        if(closed||client!=active||slot!=grant||active.Account!=user||CreatorProfile.Paused||rights.SelectedIndex!=0||
           flowOwner?.PreparingFlow!=true||follow.IsChecked!=true||!grant.SameWorkflow(db,user.Uid,DateTimeOffset.UtcNow))
            throw new InvalidDataException("账号、名单或授权已变化，停止定点回查。");
    }
    void ApplyReviewChanges(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,HashSet<long> ids){
        using var db=new Store(RuntimePaths.Database);
        if(ids.Count>0){
            db.ObserveReviews(user.Uid,active.Directory!,checkedAids:ids,reader:active);
            grant.DropStoppedShows(db,user.Uid,DateTimeOffset.UtcNow);
            // A final decision must verify the entire prior submission chain.
            if(db.NativeReviews(user.Uid).Any(r=>ids.Contains(r.Aid)&&r.Action=="同集历史稿件待核"))
                fullReadRequired=true;
            UpdateReviews(db,user.Uid);
        }
        ShowData();
        UpdateJournal();
    }

    // A handoff after adding a member deliberately reads only its collection.
    // This is enough to resume Reconcile's independent section check, but it
    // must never stand in for a fresh single-video moderation result.
    internal static HashSet<long> ConfirmedMemberReceipts(IEnumerable<NativePost> posts,long uid,
        CreatorDirectory directory,DateTimeOffset started,Func<long,bool> checkedCollection)=>
        posts.Where(p=>p.Uid==uid&&p.Aid>0&&p.Stage is "入集待核" or "等待排序" or "排序待核"&&
            p.Updated<=started&&checkedCollection(p.Collection)&&
            directory.Seasons.Any(s=>s.Id==p.Collection&&s.Complete&&s.State==0&&s.Members.Contains(p.Aid))&&
            directory.Videos.Any(v=>v.Aid==p.Aid&&v.Bvid==p.Bvid&&v.Title==p.Title&&v.State==0))
        .Select(p=>p.Aid).ToHashSet();

    async Task<bool> ContinueWithTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,CancellationToken ct,bool starting){
        CheckTargetScope(active,user,grant,ct);
        step=new("定点回查投稿和合集");
        await ReadPendingEdit(active,user,grant,ct);
        var immediate=quickHandoff&&!(trafficReadAt<=DateTimeOffset.UtcNow);
        if(trafficReadAt<=DateTimeOffset.UtcNow)trafficReadAt=null;
        quickHandoff=false;
        nextAfterReceipt=null;
        var batch=handoff.Take();
        changedCollections.UnionWith(active.ObservedCollections);
        // Concurrent membership writes can overtake the read captured during
        // transfer. Never adopt a member list from before that durable write.
        if(batch!=null&&batch.Started<=membershipChangedAt)batch=null;
        if(starting){
            recentlyChecked=null;
            await ObserveTraffic(active,user,directory,grant,ct);
            CheckTargetScope(active,user,grant,ct);
            // A fresh account list can be more informative than the detail
            // endpoint (which may omit a traffic notice). For due ordering,
            // keep that verified status and refresh only the affected members.
            using var db=new Store(RuntimePaths.Database);
            var due=ConfirmedMemberReceipts(db.NativePosts(user.Uid).Where(p=>grant.CoversEpisode(p.Collection,p.Episode)),user.Uid,directory,directory.Captured,_=>true);
            if(due.Count>0&&await FollowReceipts(active,user,directory,ct,due))return false;
            changedCollections.UnionWith(StartTargets(grant,queue.Current,queue.NextLocal));
            if(changedCollections.Count==0&&db.ManagedRevision(user.Uid,grant,directory)?.Revision is {} ready)
                changedCollections.Add(ready.Collection);
        }
        // A long transfer or a more recent first-page observation may have
        // overtaken this private read. Discard only that read, not the index.
        if(batch is {NeedsFullSync:false}&&DateTimeOffset.UtcNow-batch.Started>TimeSpan.FromMinutes(5))batch=null;
        if(batch==null&&(!immediate||changedCollections.Count!=0||handoff.Waiting)){
            var targets=DueReviews(user,grant,directory,null,handoffOnly:immediate);
            var groups=targets.Select(p=>p.Collection).Concat(changedCollections).ToHashSet();
            batch=await ReadTargets(active,user,grant,directory,targets,groups,0,ct);
            CheckTargetScope(active,user,grant,ct);
        }
        if(batch==null&&changedCollections.Count==0)return true;
        if(batch==null){
            autoState="waiting";
            nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(30);
            automaticHint.Text="刚更新的合集暂时未能回读，30 秒后再核对该合集。";
            return false;
        }
        bool Adopt(NativeDirectoryPrefetch? read)=>read is {NeedsFullSync:false}&&read.Started>membershipChangedAt&&
            changedCollections.All(read.CheckedGroup)&&active.AdoptPrefetch(read,ct);
        bool adopted=Adopt(batch);
        if(!adopted&&!batch.NeedsFullSync&&ReferenceEquals(active.Directory,directory)){
            changedCollections.UnionWith(active.ObservedCollections);
            var retryIds=batch.CheckedAids.ToHashSet();
            using var read=new Store(RuntimePaths.Database);
            var retry=read.NativePosts(user.Uid).Where(p=>retryIds.Contains(p.Aid)&&grant.CoversEpisode(p.Collection,p.Episode)).ToArray();
            batch=await ReadTargets(active,user,grant,directory,retry,
                retry.Select(p=>p.Collection).Concat(changedCollections).ToHashSet(),0,ct);
            CheckTargetScope(active,user,grant,ct);
            if(batch==null&&changedCollections.Count==0)return true;
            adopted=Adopt(batch);
        }
        if(!adopted||batch==null){
            status.Text=batch?.NeedsFullSync==true?batch.Reason:"目录发生变化，重新核对。";
            await RefreshDirectory(ct,true);
            if(slot==grant&&autoState=="checking")autoState="waiting";
            return false;
        }
        changedCollections.Clear();
        var ids=batch.CheckedAids.ToHashSet();
        ApplyReviewChanges(active,user,grant,ids);
        ApplyFocusedTraffic(active,user,grant,batch);
        handoff.Applied(user.Uid,ids);
        if(fullReadRequired){
            Handoff("本集的稿件或修订记录已变化，正在核对最新投稿记录。");
            return false;
        }
        var adoptedDirectory=active.Directory!;
        HashSet<long> pendingOrder;
        using(var journal=new Store(RuntimePaths.Database))
            pendingOrder=ConfirmedMemberReceipts(journal.NativePosts(user.Uid).Where(p=>grant.CoversEpisode(p.Collection,p.Episode)),
                user.Uid,adoptedDirectory,batch.Started,id=>batch.CheckedGroup(id));
        if(pendingOrder.Count>0){
            if(await FollowReceipts(active,user,adoptedDirectory,ct,pendingOrder))return false;
            ids.ExceptWith(pendingOrder);
        }
        if(ids.Count>0&&await FollowReceipts(active,user,adoptedDirectory,ct,ids))return false;
        return true;
    }
}
