using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // A partial read must never extend the 40 minute validity of a full snapshot.
    static readonly TimeSpan FullRefreshAge=TimeSpan.FromMinutes(30);
    readonly TimeSpan reviewRefreshInterval=TimeSpan.FromSeconds(30);
    readonly Dictionary<long,DateTimeOffset> reviewNotBefore=new();
    readonly HashSet<long> changedCollections=new();
    NativeDirectoryPrefetch? prefetched;
    string focusedLabel="";
    bool quickHandoff,fullReadRequired;
    DateTimeOffset membershipChangedAt;

    void ResetFocusedReviews(){
        quickHandoff=fullReadRequired=false;
        prefetched=null;
        focusedLabel="";
        reviewNotBefore.Clear();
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
        if(grant.AllowCleanup||approvedRestores.Count!=0||acceptedThisSession.Count!=0||
            !ReferenceEquals(recentlyChecked,current)||!ReferenceEquals(active.Directory,current)||
            checkedAt>now||now-checkedAt>TimeSpan.FromMinutes(2)||now-current.Captured>TimeSpan.FromMinutes(5)||
            !NativeRepairPlan.Complete(current)||grant.SelectedCategory is not {Animation:true} selected||
            !active.Categories.Contains(selected))return false;
        using var db=new Store(RuntimePaths.Database);
        return !db.NativePosts(user.Uid).Any(p=>p.Aid<=0||p.Stage is "传输中" or "提交待核" or "未提交，待复核");
    }

    NativePost[] DueReviews(NativeIdentity user,NativeAutoSlot grant,CreatorDirectory directory,CreatorQueueItem? uploading){
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var videos=directory.Videos.ToDictionary(v=>v.Aid);
        var reviews=db.NativeReviews(user.Uid).ToDictionary(r=>r.Aid);
        var excluded=db.ManualSeasonExclusions(user.Uid);
        // Rotate receipts so a long review cannot starve another series.
        return db.NativePosts(user.Uid)
            .Where(p=>p.Aid>0&&grant.HasCollection(p.Collection)&&
                p.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")
            .Where(p=>uploading==null||uploading.Collection!=p.Collection.ToString()||uploading.Episode!=p.Episode)
            .Where(p=>!excluded.Contains((p.Collection,p.Aid))&&recheckAfter.GetValueOrDefault((user.Uid,p.Aid))<=now&&
                reviewNotBefore.GetValueOrDefault(p.Aid)<=now)
            // A receipt outside the complete index is a candidate for addition
            // only if we accepted it after that index was captured.
            .Where(p=>videos.TryGetValue(p.Aid,out var v)?v.State is not (-2 or -4 or -50 or -100)||
                reviews.TryGetValue(p.Aid,out var review)&&NativeReview.NeedsFocusedRecheck(p,review,v):
                p.Updated>=directory.Captured&&grant.AcceptedHere(p))
            .OrderBy(p=>reviewNotBefore.GetValueOrDefault(p.Aid))
            .ThenByDescending(p=>!videos.ContainsKey(p.Aid)).ThenBy(p=>p.Updated).ThenBy(p=>p.Aid)
            .Take(4).ToArray();
    }

    async Task<NativeDirectoryPrefetch?> ReadTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,NativePost[] posts,HashSet<long> groups,int uploading,CancellationToken ct){
        if(posts.Length==0&&groups.Count==0)return null;
        if(uploading>0)focusedLabel=$" · 并行回查 {posts.Length} 条";
        else status.Text=$"定点核对 {posts.Length} 份稿件、{groups.Count} 个合集…";
        try{
            var slice=await Task.Run(()=>active.PrefetchDirectoryAsync(directory,user.Uid,groups,posts,null,ct),ct);
            ct.ThrowIfCancellationRequested();
            if(closed||active!=client||slot!=grant||active.Account!=user||!ReferenceEquals(directory,active.Directory))return null;
            if(slice.NeedsFullSync){
                using var db=new Store(RuntimePaths.Database);
                db.NoteFocusedFallback(slice.Reason);
            }else{
                foreach(var post in posts)reviewNotBefore[post.Aid]=DateTimeOffset.UtcNow.AddSeconds(30);
                using var db=new Store(RuntimePaths.Database);
                db.NoteFocusedRead(slice.CheckedAids.Count,slice.PendingAids.Count,groups.Count,uploading);
                if(uploading>0)focusedLabel=$" · 已回查 {slice.CheckedAids.Count} 条";
            }
            return slice;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&!NativeCreator.NeedsLogin(ex)&&!NativeCreator.RequiresPause(ex)&&
            (CreatorReadRecovery.Temporary(ex)||NativeCreator.LocalProxyRefused(ex))){
            if(!closed&&active==client&&slot==grant&&active.Account==user){
                using var db=new Store(RuntimePaths.Database);
                db.RecordCreatorIssue(new CreatorFlowIssue("定点回查稿件和合集"),ex,true);
                reviewNote.Text="回查网络暂不可用，保留回执，稍后再试。";
                if(uploading>0)focusedLabel=" · 定点回查稍后重试";
            }
            return null;
        }
    }

    // The reader has a private copy. Only the dispatcher's next turn can
    // adopt it, after the transfer and its durable receipt have settled.
    async Task<NativePost> TransferWithReviews(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorQueueItem row,Func<CancellationToken,Task<NativePost>> send,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(active.Directory is not {} directory||client!=active||slot!=grant||active.Account!=user||closed)
            throw new InvalidDataException("账号、授权或目录已变化，停止本次传输。");
        var targets=DueReviews(user,grant,directory,row);
        if(targets.Length==0)return await SendWithMembership(active,user,grant,directory,row,send,ct);
        using var read=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var write=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var groups=targets.Select(p=>p.Collection).ToHashSet();
        Task<NativeDirectoryPrefetch?> ReadBatch()=>ReadTargets(active,user,grant,directory,targets,groups,row.Episode,read.Token);
        var check=ReadBatch();
        var transfer=SendWithMembership(active,user,grant,directory,row,send,write.Token);
        try{
            // Refresh the same small set if a large upload outlives the
            // five-minute preview. Never start a second concurrent reader.
            while(await Task.WhenAny(check,transfer)==check){
                if(check.IsFaulted||check.IsCanceled){
                    write.Cancel();
                    try{await transfer;}catch(Exception)when(check.IsFaulted||check.IsCanceled){}
                    await check;
                }
                if(transfer.IsCompleted||await check is not {NeedsFullSync:false} slice||
                   slice.PendingAids.Count==0&&!slice.Patches.Values.Any(x=>x.Detail.State is -60 or -6 or -30 or -1))break;
                using var stopDelay=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var delay=Task.Delay(reviewRefreshInterval,stopDelay.Token);
                if(await Task.WhenAny(transfer,delay)==transfer){
                    stopDelay.Cancel();
                    break;
                }
                if(transfer.IsCompleted||ct.IsCancellationRequested||closed||client!=active||slot!=grant||
                   active.Account!=user||!ReferenceEquals(active.Directory,directory))break;
                check=ReadBatch();
            }
            var receipt=await transfer;
            // An unresponsive optional read cannot hold a completed upload.
            if(!check.IsCompleted)read.CancelAfter(TimeSpan.FromSeconds(1));
            try{
                var slice=await check;
                if(!closed&&client==active&&slot==grant&&active.Account==user&&!read.IsCancellationRequested)prefetched=slice;
            }catch(OperationCanceledException)when(read.IsCancellationRequested&&!ct.IsCancellationRequested){}
            return receipt;
        }catch(EpisodeSynopsisException)when(!ct.IsCancellationRequested){
            // A metadata miss has not issued a submission. The independent read
            // is still useful for the other receipts on the next queue turn.
            if(!closed&&client==active&&slot==grant&&active.Account==user&&check.IsCompletedSuccessfully)
                prefetched=await check;
            throw;
        }finally{
            if(!check.IsCompleted)read.Cancel();
            try{await check;}catch(Exception)when(check.IsFaulted||check.IsCanceled){}
            focusedLabel="";
        }
    }

    void CheckTargetScope(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        using var db=new Store(RuntimePaths.Database);
        if(closed||client!=active||slot!=grant||active.Account!=user||CreatorProfile.Paused||rights.SelectedIndex!=0||
           flowOwner?.PreparingFlow!=true||follow.IsChecked!=true||!grant.SameScope(db,user.Uid,DateTimeOffset.UtcNow))
            throw new InvalidDataException("账号、名单或授权已变化，停止定点回查。");
    }
    void ApplyReviewChanges(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,HashSet<long> ids){
        using var db=new Store(RuntimePaths.Database);
        if(ids.Count>0){
            db.ObserveReviews(user.Uid,active.Directory!,checkedAids:ids);
            grant.DropStoppedShows(db,user.Uid,DateTimeOffset.UtcNow);
            // A final decision must verify the entire prior submission chain.
            if(db.NativeReviews(user.Uid).Any(r=>ids.Contains(r.Aid)&&r.Action=="同集历史稿件待核"))
                fullReadRequired=true;
            UpdateReviews(db,user.Uid);
        }
        ShowData();
        UpdateJournal();
    }

    async Task<bool> ContinueWithTargets(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory directory,CancellationToken ct,bool starting){
        CheckTargetScope(active,user,grant,ct);
        step=new("定点回查投稿和合集");
        var immediate=quickHandoff;
        quickHandoff=false;
        nextAfterReceipt=null;
        var batch=prefetched;
        prefetched=null;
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
            var due=db.NativePosts(user.Uid).Where(p=>p.Aid>0&&p.Stage=="等待排序"&&
                grant.HasCollection(p.Collection)&&p.Updated<=directory.Captured&&
                directory.Seasons.Any(s=>s.Id==p.Collection&&s.Complete&&s.State==0&&s.Members.Contains(p.Aid)))
                .Select(p=>p.Aid).ToHashSet();
            if(due.Count>0&&await FollowReceipts(active,user,directory,ct,due))return false;
            changedCollections.UnionWith(StartTargets(grant,queue.Current,queue.NextLocal));
            if(changedCollections.Count==0&&db.ManagedRevision(user.Uid,grant,directory)?.Revision is {} ready)
                changedCollections.Add(ready.Collection);
        }
        // A long transfer or a more recent first-page observation may have
        // overtaken this private read. Discard only that read, not the index.
        if(batch is {NeedsFullSync:false}&&DateTimeOffset.UtcNow-batch.Started>TimeSpan.FromMinutes(5))batch=null;
        if(batch==null&&(!immediate||changedCollections.Count!=0)){
            var targets=immediate?Array.Empty<NativePost>():DueReviews(user,grant,directory,null);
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
        bool Adopt(NativeDirectoryPrefetch? read)=>read is {NeedsFullSync:false}&&
            changedCollections.All(read.CheckedGroup)&&active.AdoptPrefetch(read,ct);
        bool adopted=Adopt(batch);
        if(!adopted&&!batch.NeedsFullSync&&ReferenceEquals(active.Directory,directory)){
            var retryIds=batch.CheckedAids.ToHashSet();
            using var read=new Store(RuntimePaths.Database);
            var retry=read.NativePosts(user.Uid).Where(p=>retryIds.Contains(p.Aid)&&grant.HasCollection(p.Collection)).ToArray();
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
        if(fullReadRequired){
            Handoff("本集涉及多份历史稿件，正在核对完整投稿记录。");
            return false;
        }
        if(ids.Count>0&&await FollowReceipts(active,user,active.Directory!,ct,ids))return false;
        return true;
    }
}
