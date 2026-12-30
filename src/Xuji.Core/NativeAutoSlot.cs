using System.Globalization;
using EpisodeGrant=(string Show,int Subject,string Collection,int Episode,long Aid,System.Guid Token);

namespace Xuji.Core;

// Only the open workspace can hold a grant. Full flow requires an explicit start
// against a running preparation generation. Restoring a login cannot recreate it.
internal sealed partial class NativeAutoSlot {
    sealed record Scope(string Show,int Subject,string Collection);
    readonly Dictionary<string,Scope> owners;
    readonly HashSet<EpisodeGrant> singleSplits;
    readonly object ownersGate=new();
    readonly (string Intent,long Generation) generation;
    readonly long uid;
    readonly DateTimeOffset expires;
    readonly NativeCategory? category;
    readonly bool newOnly;
    // Once the last explicitly revoked owner is removed, this grant must not
    // become valid again merely because its in-memory owner set is empty.
    int scopeInvalidated;
    int cancelled;
    CreatorQueueItem? claiming;
    // Keep a denial scoped to the next exact claim. Never infer it from
    // the presence of a local render or from a missing UI flag.
    CreatorQueueItem? editUnavailable;
    // A monitor may observe the exact denial while its original claim is
    // still current. Neither the receipt log nor a "locked" label suffices.
    internal bool IsEditUnavailable(NativeReview row)=>row.Uid==uid&&Continuous&&
        editUnavailable is {} item&&item.Revision==row&&(claiming==null||ReferenceEquals(claiming,item))&&
        ValidAt(DateTimeOffset.UtcNow);
    internal void ConfirmEditUnavailable(CreatorQueueItem item){
        if(!Continuous||claiming!=null||!Includes(item)||item.Revision is not
            {CanSubmitRevision:true,PendingEdit:null,WebOrigin:null} revision||
            revision.NewSplitSubmission||revision.ReviewedRestart&&!HasReviewedDenial(item)||
            revision.Split!=null&&(revision.Action!=NativeReview.ReplacedAction||item.Parts is not {Length:>0} parts||
                revision.PartList!=System.Text.Json.JsonSerializer.Serialize(parts)||
                NativePartUpload.Issue(item,revision.Digest)!=null))throw Changed();
        editUnavailable=item;
    }
    internal bool ConfirmedRepair(NativeReview row,NativePost old,NativePost next)=>
        Continuous&&claiming is {} item&&ReferenceEquals(editUnavailable,item)&&item.Revision==row&&
        row is {HadPublicReceipt:true,Action:NativeReview.Repair,CanSubmitRevision:true,PendingEdit:null,Input.Digest.Length:64}&&
        !NativeReview.SubmissionForbidden(row.Reason)&&!NativeReview.TrafficAffected(0,row.Reason)&&
        uid==row.Uid&&old.Uid==uid&&next.Uid==uid&&row.Collection==old.Collection&&row.Collection==next.Collection&&
        row.Episode==old.Episode&&row.Episode==next.Episode&&row.Title==old.Title&&
        (row.SubmittedTitle==next.Title||ReferenceEquals(old,next))&&
        old.Aid==row.Aid&&old.Bvid==row.Bvid&&old.Aid>0&&old.Stage is not ("传输中" or "提交待核")&&
        row.Digest.Length==64&&row.Digest==next.Sha256&&next.Sha256==old.Sha256;
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Collection,int Episode),DateTimeOffset> synopsisHolds=new();
    // A single item can fail local evidence validation after a quota hold or
    // account refresh. Keep it out of this run temporarily without revoking
    // the workflow grant or blocking unrelated episodes.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Collection,int Episode),DateTimeOffset> episodeHolds=new();
    // A pending add is tied to its exact receipt, not a date. Keep timed
    // backoffs independent so a confirmed refusal cannot erase another wait.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Collection,int Episode),NativePost> pendingSubmissions=new();
    // This backoff belongs only to one on-disk input, never to the episode's
    // download permission or a replacement source. It dies with the grant.
    readonly System.Collections.Concurrent.ConcurrentDictionary<(long Collection,int Subject,int Season,LocalEpisodeFile Raw),DateTimeOffset> inputHolds=new();
    internal bool LocalInputReady(LocalQueueEntry task,DateTimeOffset now)=>
        !inputHolds.TryGetValue((task.Collection,task.Subject,task.Season,task.Raw),out var until)||until<=now;
    // Failure to prepare a priority render (for example a missing ending)
    // must not turn its raw input into a bad source or hold a ready upload.
    // A different file, output or historical decision is a separate task.
    readonly System.Collections.Concurrent.ConcurrentDictionary<LocalQueueEntry,DateTimeOffset> priorityRenderHolds=new();
    internal bool PriorityPreparationReady(LocalQueueEntry task,DateTimeOffset now)=>
        !priorityRenderHolds.TryGetValue(task,out var until)||until<=now;
    internal bool DeferPriorityPreparation(LocalQueueEntry task,Exception error,DateTimeOffset now){
        if(!Continuous||!ValidAt(now)||!CoversFresh(task)||
           PriorityTurn.Order.Rank(task.Collection,task.Raw.Episode)==int.MaxValue||
           error is not (IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException))return false;
        foreach(var prior in priorityRenderHolds)
            if(prior.Value<=now)priorityRenderHolds.TryRemove(prior);
        return priorityRenderHolds.TryAdd(task,now.AddMinutes(2));
    }
    internal bool DeferLocalInput(LocalQueueEntry task,Exception error,DateTimeOffset now){
        if(!Continuous||!ValidAt(now)||!CoversFresh(task))return false;
        if(error is not LocalProgrammeException&&
           !(error is InvalidDataException&&error.Data["AdReport"] is ProgrammeAdReport)&&
           !(error is FileNotFoundException missing&&string.Equals(missing.FileName,task.Raw.Path,StringComparison.OrdinalIgnoreCase)))
            return false;
        foreach(var prior in inputHolds)
            if(prior.Value<=now)inputHolds.TryRemove(prior);
        return inputHolds.TryAdd((task.Collection,task.Subject,task.Season,task.Raw),now.AddMinutes(2));
    }
    internal bool SynopsisReady(string collection,int episode,DateTimeOffset now)=>
        !synopsisHolds.TryGetValue((collection,episode),out var until)||until<=now;
    internal void ClearExpiredSynopses(DateTimeOffset now){
        foreach(var hold in synopsisHolds)
            if(hold.Value<=now)synopsisHolds.TryRemove(hold);
    }
    internal bool EpisodeReady(string collection,int episode,DateTimeOffset now)=>
        !pendingSubmissions.ContainsKey((collection,episode))&&
        (!episodeHolds.TryGetValue((collection,episode),out var until)||until<=now);
    internal void HoldPendingSubmission(Store db,string collection,NativePost post){
        if(!Continuous||post.Uid!=uid||post.Stage!="提交待核"||
           !long.TryParse(collection,out var id)||id!=post.Collection)throw Changed();
        // A late transfer callback may have read its receipt before another
        // connection finished recovery. Serialize its final read with release.
        lock(pendingSubmissions){
            if(db.PendingSubmissionCurrent(post))pendingSubmissions[(collection,post.Episode)]=post;
        }
    }
    internal void RecoveredFrequencyRefusals(List<NativePost> released){
        lock(pendingSubmissions){
            foreach(var pair in pendingSubmissions)
                if(pair.Value.Uid==uid&&released.Contains(pair.Value))pendingSubmissions.TryRemove(pair);
        }
    }
    internal void HoldEpisode(string collection,int episode,DateTimeOffset until){
        episodeHolds.AddOrUpdate((collection,episode),until,(_,prior)=>prior>until?prior:until);
        ClearExpiredEpisodes(DateTimeOffset.UtcNow);
    }
    // Temporary scheduling evidence only. Neither an episode timer nor an
    // old multipart ticket says why the latest transfer ended. Retain the
    // exact unsent reservation within this grant, never across restarts.
    internal sealed record InterruptedTransfer(NativePost Post,CreatorQueueItem Original,Guid? Token,
        DateTimeOffset Until,DateTimeOffset? Cleared=null);
    readonly System.Collections.Concurrent.ConcurrentDictionary<(long Collection,int Episode),InterruptedTransfer>
        interruptedTransfers=new();
    internal void RememberInterruptedTransfer(NativePost? post,CreatorQueueItem item,DateTimeOffset until){
        var now=DateTimeOffset.UtcNow;
        if(!Continuous||!ValidAt(now)||post is not {Stage:"未提交，待复核",Aid:0,Bvid:"",Episode:>0}||
           post.Uid!=uid||post.Updated==default||post.Updated>now||until<=now||until>now.AddMinutes(5)||
           post.Collection.ToString(CultureInfo.InvariantCulture)!=item.Collection||post.Episode!=item.Episode||
           !CoversEpisode(post.Collection,post.Episode)||item.Revision!=null||item.Title!=post.Title||
           item.PartOrigins is not (null or [_])||NativePartUpload.ReceiptDigest(item)!=post.Sha256)return;
        var source=item.PartOrigins is [var origin]?origin:item;
        if(source.Episode!=post.Episode||source.Collection!=item.Collection||source.Title!=post.Title||
           source.Fresh is not {} proof||!proof.Matches(source)||proof.Digest.Length!=64)return;
        var wait=new InterruptedTransfer(post,source,item.PreparedSeriesToken,until);
        interruptedTransfers.AddOrUpdate((post.Collection,post.Episode),wait,
            (_,prior)=>prior.Post.Updated>=post.Updated?prior:wait);
    }
    internal void ClearedInterruptedTransfers(List<NativePost> released,DateTimeOffset captured){
        foreach(var post in released){
            var key=(post.Collection,post.Episode);
            if(interruptedTransfers.TryGetValue(key,out var wait)&&wait.Post==post&&captured>post.Updated)
                interruptedTransfers.TryUpdate(key,wait with{Cleared=captured},wait);
        }
    }
    internal InterruptedTransfer[] InterruptedTransfers(long user,DateTimeOffset now){
        if(user!=uid||!Continuous||!ValidAt(now))return [];
        return interruptedTransfers.Values.Where(x=>x.Until>now&&x.Post.Updated<=now&&
            CoversEpisode(x.Post.Collection,x.Post.Episode)&&
            !pendingSubmissions.ContainsKey((x.Original.Collection,x.Post.Episode))&&
            episodeHolds.TryGetValue((x.Original.Collection,x.Post.Episode),out var until)&&until==x.Until).ToArray();
    }
    internal void ClearExpiredEpisodes(DateTimeOffset now){
        foreach(var hold in episodeHolds)
            if(hold.Value<=now)episodeHolds.TryRemove(hold);
        foreach(var wait in interruptedTransfers)
            if(wait.Value.Until<=now)interruptedTransfers.TryRemove(wait);
    }
    // A resumed, missing episode keeps the same queue slot. Only the verified
    // first P identifies the upload itself; the unsplit item stays its origin.
    internal CreatorQueueItem BindSeriesParts(Store db,long user,CreatorQueueItem item,EpisodeSplit recipe,EpisodePart[] parts,
        Guid? preparedToken=null){
        if(!Continuous||!ReferenceEquals(claiming,item)||item.Fresh==null||item.Revision!=null||
           item.ContinuousReview!=null||item.BatchGate!=null||item.Parts!=null||item.PartOrigins!=null||
           parts is not [{ } first,..]||!SameScope(db,user,DateTimeOffset.UtcNow)||!Includes(item)||
           db.SeriesSplitFor(user,item)!=recipe)throw Changed();
        var live=SeriesPartRequest.For(db,user,item);
        if(preparedToken is {} token&&live?.Token!=token)throw Changed();
        preparedToken??=live?.Token;
        var prepared=item with{Fresh=null,File=first.File,Parts=parts,PartOrigins=[item],PreparedSeriesToken=preparedToken};
        if(NativePartUpload.Issue(prepared,first.Sha256)!=null||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,NativePartUpload.Freeze(prepared),item),item))throw Changed();
        return prepared;
    }
    CreatorQueueItem Claimed(CreatorQueueItem original){
        var held=Volatile.Read(ref claiming);
        if(held!=null&&(ReferenceEquals(original,held)||held.PartOrigins is [var origin]&&ReferenceEquals(original,origin)))return held;
        throw Changed();
    }
    // No active write or new receipt may remain. The final attempt deliberately
    // reuses the verified second cut, so its own exact rejected predecessor is expected.
    void ReleaseUnsubmitted(Store db,long user,CreatorQueueItem item,DateTimeOffset now){
        item=Claimed(item);
        if(!Continuous||!SameScope(db,user,now)||!ReferenceEquals(claiming,item)||
           !long.TryParse(item.Collection,out var id)||!CoversEpisode(id,item.Episode)||
           db.NativePosts(user).Any(p=>p.Collection==id&&p.Episode==item.Episode&&
              (p.Stage is "传输中" or "提交待核"||p.Aid<=0||p.Sha256==NativePartUpload.ReceiptDigest(item)&&
               !(item.Revision is {} previous&&(previous.FinalSubmission||ConfirmedRepair(previous,p,p))&&p.Aid==previous.Aid&&
                 p.Bvid==previous.Bvid&&p.Title==previous.Title&&db.NativeReviews(user).Contains(previous))))||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))throw Changed();
    }
    // A frequency refusal may arrive before Take, during a transfer, or
    // from the final POST. Leave any uncertain persistent receipt fenced.
    internal void DeferFrequency(Store db,long user,DateTimeOffset now){
        if(!Continuous||!SameScope(db,user,now)||db.SubmissionFrequencyUntil(user,now)==null)throw Changed();
        var held=Volatile.Read(ref claiming);
        if(held!=null&&(!long.TryParse(held.Collection,out var id)||!CoversEpisode(id,held.Episode)||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,held),held)))throw Changed();
        editUnavailable=null;
    }
    internal void DeferQuota(Store db,long user,CreatorQueueItem item,DateTimeOffset now,DateTimeOffset? refusedUntil=null){
        // The UI may be dispatched across the instant the persisted gate
        // expires. Require the same gate on disk before returning the claim.
        if(db.UploadQuotaUntil(user,now)==null&&
           (refusedUntil is not {} due||due>now||due<=DateTimeOffset.MinValue||
            db.UploadQuotaUntil(user,due.AddTicks(-1))!=due))throw Changed();
        // A parallel read can close the gate after transfer began, leaving
        // the pre-submit reservation for independent directory recovery.
        if(TryDeferReserved(db,user,item,now))return;
        ReleaseUnsubmitted(db,user,item,now);
    }
    internal void DeferSynopsis(Store db,long user,CreatorQueueItem item,DateTimeOffset now){
        ReleaseUnsubmitted(db,user,item,now);
        synopsisHolds[(item.Collection,item.Episode)]=now.AddMinutes(10);
        ClearExpiredSynopses(now);
    }
    internal void DeferEpisode(Store db,long user,CreatorQueueItem item,DateTimeOffset now,TimeSpan delay){
        ReleaseUnsubmitted(db,user,item,now);
        HoldEpisode(item.Collection,item.Episode,now+delay);
    }
    // Preparation runs before Take. Never consume another item's claim here.
    internal void DeferPreparation(Store db,long user,CreatorQueueItem item,DateTimeOffset now,TimeSpan delay){
        if(!Continuous||!SameScope(db,user,now)||!Includes(item)||Volatile.Read(ref claiming)!=null)throw Changed();
        HoldEpisode(item.Collection,item.Episode,now+delay);
    }
    // Only end this in-memory turn. A pending POST has no safe retry deadline.
    // A pre-submit reservation still requires independent directory recovery.
    internal bool ReleaseStoppedClaim(Store db,long user,CreatorQueueItem item,SeriesPostingStopped stop){
        if(!Continuous||user!=uid||stop.Uid!=uid||!long.TryParse(item.Collection,out var id)||
           stop.Collection!=id||!db.HasSeriesStop(user,id))return false;
        var held=Volatile.Read(ref claiming);
        // In-place edits run before Take. A different claim must never
        // be released, even when it belongs to the same collection.
        if(held==null)return true;
        if(!ReferenceEquals(held,item)&&!(held.PartOrigins is [var origin]&&ReferenceEquals(origin,item)))return false;
        var saved=db.NativePosts(user).SingleOrDefault(p=>p.Collection==id&&p.Episode==held.Episode);
        if(saved!=null&&!(saved is {Stage:"未提交，待复核" or "提交待核",Aid:0,Bvid:""}&&
            saved.Title==held.Title&&saved.Sha256==NativePartUpload.ReceiptDigest(held))&&
            !(held.Revision is {} prior&&saved.Aid==prior.Aid&&saved.Bvid==prior.Bvid&&saved.Title==prior.Title))return false;
        if(!ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,held),held))return false;
        Interlocked.CompareExchange(ref editUnavailable,null,item);
        return true;
    }
    // An elapsed, receipt-bound refusal is due for directory verification.
    // Never add another generic delay merely because its callback was late.
    internal static DateTimeOffset? RefusalRecheck(Store db,NativePost? post)=>
        post is {Stage:"未提交，待复核",Aid:0,Bvid:""}&&
        db.ReceiptPartRefusalUntil(post) is {} due&&due>post.Updated?due:null;
    internal bool TryDeferReserved(Store db,long user,CreatorQueueItem item,DateTimeOffset now){
        var held=Volatile.Read(ref claiming);
        if(!Continuous||held==null||!(ReferenceEquals(item,held)||
           held.PartOrigins is [var origin]&&ReferenceEquals(origin,item))||
           !SameScope(db,user,now)||!long.TryParse(held.Collection,out var id)||!CoversEpisode(id,held.Episode)||
           NativePartUpload.ReceiptDigest(held) is not {Length:64} digest)return false;
        var saved=db.NativePosts(user).SingleOrDefault(p=>p.Collection==id&&p.Episode==held.Episode);
        if(saved is not {Stage:"提交待核" or "未提交，待复核",Aid:0,Bvid:""}||
           saved.Title!=held.Title||saved.Sha256!=digest||saved.Updated==default)return false;
        // A delayed callback must not restart the 406 wait. Only a refusal
        // bound to this exact interrupted attempt can supply its deadline.
        var until=RefusalRecheck(db,saved)??now.AddMinutes(10);
        if(!ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,held),held))return false;
        Interlocked.CompareExchange(ref editUnavailable,null,item);
        if(saved.Stage=="提交待核")HoldPendingSubmission(db,held.Collection,saved);
        else if(until>now)HoldEpisode(held.Collection,held.Episode,until);
        return true;
    }
    // An unambiguous pre-submit interruption may release this in-memory turn.
    // The on-disk reservation stays in force until an independent account sync.
    internal void DeferTransfer(Store db,long user,CreatorQueueItem item,PreSubmitInterruption failure,DateTimeOffset now){
        item=Claimed(item);
        if(!Continuous||!ReferenceEquals(claiming,item)||!SameScope(db,user,now)||failure.Uid!=user||
           failure.Collection.ToString(CultureInfo.InvariantCulture)!=item.Collection||failure.Episode!=item.Episode||
           failure.Digest!=NativePartUpload.ReceiptDigest(item)||
           !OwnerSnapshot().Any(x=>x.Collection==item.Collection&&x.Subject==failure.Subject)&&
           !ApprovedSingleSplits.Any(x=>x.Collection==item.Collection&&x.Subject==failure.Subject&&x.Episode==item.Episode))throw Changed();
        if(failure.Reservation is not {} saved){
            ReleaseUnsubmitted(db,user,item,now);
            return;
        }
        if(item.Revision is {} revision&&(!revision.NewSplitSubmission||!db.InterruptedSplitMatch(saved,revision))||
           saved is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||saved.Uid!=user||
           saved.Collection!=failure.Collection||saved.Episode!=item.Episode||saved.Title!=item.Title||
           saved.Sha256!=failure.Digest||!db.NativePosts(user).Contains(saved)||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))throw Changed();
        if(item.Revision is {NewSplitSubmission:true}){
            BeginSplitCheck();
            if(RefusalRecheck(db,saved) is {} deadline&&deadline>now)HoldEpisode(item.Collection,item.Episode,deadline);
            return;
        }
        if(failure.RequiresDirectoryRefresh)RememberInterruptedTransfer(saved,item,now.AddMinutes(2));
        else if(failure.InnerException is NativeTransferException{MediaSessionInterrupted:true})
            RememberInterruptedTransfer(saved,item,now.AddMinutes(5));
    }
    // Short-lived metadata failures are scoped to this run and this subject.
    // Keep the grant itself unchanged so unrelated ready episodes can proceed.
    readonly System.Collections.Concurrent.ConcurrentDictionary<int,(DateTimeOffset Until,string Note)> deferredOrigins=new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<int,DateTimeOffset> verifiedOrigins=new();
    internal bool OriginReady(int subject,DateTimeOffset now)=>
        !deferredOrigins.TryGetValue(subject,out var hold)||hold.Until<=now;
    internal string? OriginHold(int subject,DateTimeOffset now)=>
        deferredOrigins.TryGetValue(subject,out var hold)&&hold.Until>now?hold.Note:null;
    internal bool VerifiedOrigin(int subject,DateTimeOffset now)=>verifiedOrigins.TryGetValue(subject,out var until)&&until>now;
    bool OwnsSubject(int subject){
        lock(ownersGate)return Continuous&&subject>0&&
            (owners.Values.Any(s=>s.Subject==subject)||singleSplits.Any(s=>s.Subject==subject));
    }
    internal bool VerifyOrigin(int subject,JapanSeasonCandidate result,DateTimeOffset now){
        if(!OwnsSubject(subject))throw Changed();
        if(result.Id!=subject)throw new InvalidDataException("Bangumi 返回的条目与本集不匹配。");
        // Country is a discovery filter. An exact Bangumi binding on
        // an approved watchlist is allowed regardless of its origin tag.
        if(result.Type is 2 or 6){
            verifiedOrigins[subject]=now.AddHours(6);
            deferredOrigins.TryRemove(subject,out _);
            return true;
        }
        DeferOrigin(subject,DateTimeOffset.MaxValue,"Bangumi 条目类型不在自动出片范围内。");
        return false;
    }
    internal void DeferOrigin(int subject,DateTimeOffset until,string note="Bangumi 条目尚未核实，等待定点重查。"){
        if(!OwnsSubject(subject))throw Changed();
        verifiedOrigins.TryRemove(subject,out _);
        deferredOrigins[subject]=(until,note);
    }
    internal bool Continuous {get;}
    internal RunTailBuffer ReusableTail {get;}=new();
    internal SeriesPartBuffer PreparedSeries {get;}=new();
    internal bool AllowCleanup {get;private set;}
    // The cleanup choice belongs to this exact live run, never to a saved login.
    internal Guid CleanupRevision {get;private set;}=Guid.NewGuid();
    internal bool SetCleanup(Store db,long user,Guid expected,bool value){
        if(!Continuous||user!=uid||CleanupRevision!=expected||!ValidAt(DateTimeOffset.UtcNow)||
           value&&!SameScope(db,user,DateTimeOffset.UtcNow))return false;
        AllowCleanup=value;
        CleanupRevision=Guid.NewGuid();
        return true;
    }
    internal bool IncludesLocal=>Continuous||!newOnly;
    readonly Dictionary<long,NativePost> accepted=new();
    internal int Accepted {get{lock(accepted)return accepted.Count;}}
    internal NativePost[] AcceptedThisRun {get{lock(accepted)return [..accepted.Values];}}
    internal bool AcceptedHere(NativePost post){
        lock(accepted)return accepted.TryGetValue(post.Aid,out var saved)&&saved==post;
    }
    // The immutable grant records acceptance. Independent collection work
    // may advance only the stage and timestamp of that exact receipt.
    internal static bool SameReceiptOrMembership(NativePost original,NativePost current){
        static int Step(string stage)=>stage switch{
            "已受理"=>1,"入集待核"=>2,"等待排序"=>3,"排序待核"=>4,"已公开入集并核序"=>5,_=>0
        };
        var from=Step(original.Stage);
        return original==current||from>0&&Step(current.Stage)>from&&original.Aid>0&&current.Updated>=original.Updated&&
            (current with{Stage=original.Stage,Updated=original.Updated})==original;
    }
    internal bool AcceptedWithMembership(NativePost post){
        lock(accepted)return accepted.TryGetValue(post.Aid,out var saved)&&SameReceiptOrMembership(saved,post);
    }
    internal bool OwnsClaim(CreatorQueueItem item){
        return MatchesClaim(item,Volatile.Read(ref claiming))||ParallelClaimFor(item)!=null;
    }
    bool MatchesClaim(CreatorQueueItem item,CreatorQueueItem? held){
        return Continuous&&item.ContinuousReview?.Grant==this&&held!=null&&item.BatchGate==null&&
            (item.PartOrigins==null&&held.PartOrigins==null||
             item.PartOrigins is [var origin]&&held.PartOrigins is [var claimed]&&ReferenceEquals(origin,claimed))&&
            (item.Parts??[]).SequenceEqual(held.Parts??[])&&
            (item with{ContinuousReview=null,Parts=held.Parts,PartOrigins=held.PartOrigins})==held;
    }
    internal NativeCategory? SelectedCategory=>category;
    Scope[] OwnerSnapshot(){lock(ownersGate)return [..owners.Values];}
    bool TryOwner(string show,out Scope row){lock(ownersGate)return owners.TryGetValue(show,out row!);}
    internal int Count{get{lock(ownersGate)return owners.Count+singleSplits.Count;}}
    internal IReadOnlySet<(string Show,int Subject,string Collection)> Approved=>OwnerSnapshot()
        .Select(x=>(x.Show,x.Subject,x.Collection)).ToHashSet();
    internal IReadOnlySet<string> Pending=>OwnerSnapshot().Where(x=>x.Collection=="").Select(x=>x.Show).ToHashSet();
    internal bool HasCollection(long id)=>id>0&&OwnerSnapshot().Any(x=>x.Collection==id.ToString(CultureInfo.InvariantCulture));
    internal bool IsClaiming(long collection,int episode)=>
        Covers(Volatile.Read(ref claiming),collection,episode)||Covers(Volatile.Read(ref parallelSeries)?.Item,collection,episode);
    static bool Covers(CreatorQueueItem? item,long collection,int episode)=>item!=null&&
        item.Collection==collection.ToString(CultureInfo.InvariantCulture)&&
        (item.Episode==episode||item.PartOrigins?.Any(p=>p.Episode==episode)==true);
    internal IReadOnlySet<EpisodeGrant> ApprovedSingleSplits{get{lock(ownersGate)return singleSplits.ToHashSet();}}
    static EpisodeGrant SingleKey(NativeReview row){
        var single=row.SingleSplit!;
        return (single.Hold.Show,single.Hold.Subject,row.Collection.ToString(CultureInfo.InvariantCulture),row.Episode,row.Aid,single.Token);
    }
    static EpisodeGrant FreshKey(FreshSingleSplit row)=>
        (row.Hold.Show,row.Hold.Subject,row.Collection,row.Raw.Episode,0,row.Token);
    static HashSet<EpisodeGrant> ScopedEpisodes(Store db,long uid,bool maintenance=false)=>
        db.SingleSplitRows(uid,maintenance).Select(SingleKey)
            .Concat(db.FreshSplitRows(uid,maintenance).Select(FreshKey)).ToHashSet();
    internal static IReadOnlySet<EpisodeGrant> PreviewSingleSplits(Store db,long uid)=>ScopedEpisodes(db,uid);
    internal bool TracksFresh(FreshSingleSplit row){
        lock(ownersGate)return Continuous&&row.Hold.Uid==uid&&singleSplits.Contains(FreshKey(row));
    }
    internal bool CoversFresh(LocalQueueEntry local)=>local.HeldSplit is {} held?
        held.Matches(local)&&TracksFresh(held):TryOwner(local.Raw.Show,out var owner)&&
        local.Subject==owner.Subject&&local.Collection.ToString(CultureInfo.InvariantCulture)==owner.Collection;
    // Episode-level visibility is for observation, never for selecting an
    // unrelated fresh video. New claims must match the saved review token.
    internal bool CoversEpisode(long collection,int episode){
        if(HasCollection(collection))return true;
        lock(ownersGate)return singleSplits.Any(x=>x.Collection==collection.ToString(CultureInfo.InvariantCulture)&&x.Episode==episode);
    }
    internal bool AllowsReview(NativeReview row){
        if(row.Uid!=uid)return false;
        if(HasCollection(row.Collection))return true;
        lock(ownersGate)return Continuous&&row.SingleSplit is {} single&&single.Matches(row)&&singleSplits.Contains(SingleKey(row));
    }
    internal bool TracksSelection(NativeReview row){
        lock(ownersGate)return row.Uid==uid&&Continuous&&row.SingleSplit is {} single&&single.Identifies(row)&&
            singleSplits.Contains(SingleKey(row));
    }
    // Scope for display only. This function cannot authorize a submission.
    internal bool CoversPlan(NativePlannedEpisode row)=>Continuous&&ValidAt(DateTimeOffset.UtcNow)&&
        (TryOwner(row.ShowId,out var owner)&&owner.Subject==row.Subject&&owner.Collection==row.Collection||
         ApprovedSingleSplits.Any(x=>(row.Review||x.Aid==0)&&x.Show==row.ShowId&&x.Subject==row.Subject&&
            x.Collection==row.Collection&&x.Episode==row.Episode));
    internal bool ValidAt(DateTimeOffset now)=>Volatile.Read(ref cancelled)==0&&now<expires;
    NativeAutoSlot(long user,Dictionary<string,Scope> allowed,(string,long) state,DateTimeOffset until,
        NativeCategory? selected,bool fresh,bool continuous,HashSet<EpisodeGrant> splits){
        uid=user;owners=allowed;generation=state;expires=until;category=selected;newOnly=fresh;Continuous=continuous;
        singleSplits=splits;
    }
    static Dictionary<string,Scope> Allowed(Store db,bool includeNew,long uid=0,bool maintenance=false){
        var flags=db.LibraryFlags();
        var subjects=uid>0?db.NativeSubjectsFor(uid):db.BoundSubjects();
        var holds=db.ReviewBlocks().Where(x=>x.Episode==0).Select(x=>x.Show).ToHashSet();
        var paused=db.Pauses().Where(p=>p.Paused).ToArray();
        if(paused.Any(p=>p.Scope=="upload"&&!maintenance||includeNew&&p.Scope=="preparation"))return new();
        var shows=db.Shows();
        var groups=shows.ToLookup(s=>s.Season);
        var pending=includeNew?db.UnboundSeasons().Select(x=>x.Show).ToHashSet():[];
        return shows.Where(s=>s.Season==""?pending.Contains(s.Id):groups[s.Season].Count()==1&&ArchiveCapture.Id(s.Season))
            .Where(s=>s.Tracking&&s.Download&&s.Upload&&subjects.ContainsKey(s.Id)&&!flags.GetValueOrDefault(s.Id).Removed&&
                !db.MigrationExcluded(s.Id)&&!holds.Contains(s.Id)&&!paused.Any(p=>p.Scope=="show"&&p.Key==s.Id))
            .ToDictionary(s=>s.Id,s=>new Scope(s.Id,subjects[s.Id],s.Season));
    }
    internal static IReadOnlySet<(string Show,int Subject,string Collection)> Preview(Store db,long uid=0)=>
        Allowed(db,true,uid).Values.Select(x=>(x.Show,x.Subject,x.Collection)).ToHashSet();
    // This view can prove ownership of a local render only. New transfers
    // and every submission still require the normal unpaused upload scope.
    internal static IReadOnlySet<(string Show,int Subject,string Collection)> PreparationOwners(Store db,long uid)=>
        Allowed(db,true,uid,maintenance:true).Values.Select(x=>(x.Show,x.Subject,x.Collection)).ToHashSet();
    internal bool MayPrepareLocal(Store db,long user,LocalQueueEntry task){
        if(!Continuous||!CoversFresh(task)||db.AlreadyPublic(user,task)||!SameWorkflow(db,user,DateTimeOffset.UtcNow))return false;
        var collection=task.Collection.ToString(CultureInfo.InvariantCulture);
        return Allowed(db,true,user,maintenance:true).TryGetValue(task.Raw.Show,out var owner)&&
            owner.Subject==task.Subject&&owner.Collection==collection||
            db.FreshSplitRows(user,maintenance:true).Any(c=>c.Hold.Show==task.Raw.Show&&c.Hold.Subject==task.Subject&&
                c.Collection==collection&&c.Raw.Episode==task.Raw.Episode);
    }
    internal static NativeAutoSlot Arm(Store db,long uid,NativeCategory? category,bool newOnly,DateTimeOffset now,bool continuous=false,bool allowCleanup=false){
        var state=db.Control();
        if(continuous&&(state.Intent!="simulation"||db.Dispatch().Mode!=WorkMode.Prepare||!newOnly))
            throw new InvalidOperationException("全流程仅在准备队列运行时接续新成片。");
        var allowed=Allowed(db,continuous,uid);
        HashSet<EpisodeGrant> splits=continuous?ScopedEpisodes(db,uid):[];
        if(uid<=0||allowed.Count+splits.Count==0||db.Control()!=state)
            throw new InvalidOperationException("未找到当前账号可用的 Bangumi 三开名单或队列代次已变化。");
        return new(uid,allowed,state,continuous?DateTimeOffset.MaxValue:now.AddHours(4),category,newOnly,continuous,splits){
            AllowCleanup=continuous&&allowCleanup,
            PriorityTurn=continuous?new(db.UploadPriorities(uid),int.MaxValue):UploadPriorityTurn.None};
    }
    internal bool Includes(CreatorQueueItem item){
        if(item.Collection==""||!SynopsisReady(item.Collection,item.Episode,DateTimeOffset.UtcNow)||
           !EpisodeReady(item.Collection,item.Episode,DateTimeOffset.UtcNow))return false;
        if(item.Fresh is {Local:{HeldSplit:not null} local} single)return OriginReady(single.Subject,DateTimeOffset.UtcNow)&&
            item.BatchGate==null&&item.Revision==null&&item.Parts==null&&item.PartOrigins==null&&
            single.ShowId==local.Raw.Show&&single.Subject==local.Subject&&item.Episode==local.Raw.Episode&&
            item.Collection==local.HeldSplit.Collection&&single.Matches(item)&&CoversFresh(local);
        if(item.Fresh is {} proof)return OriginReady(proof.Subject,DateTimeOffset.UtcNow)&&
            (proof.Local==null||IncludesLocal)&&TryOwner(proof.ShowId,out var row)&&
            row.Subject==proof.Subject&&row.Collection==item.Collection&&proof.Matches(item);
        if(item.HistoricalCandidate is {Target:var target} historical)return Continuous&&target.Uid==uid&&
            OriginReady(target.Subject,DateTimeOffset.UtcNow)&&TryOwner(target.ShowId,out var bound)&&
            bound.Subject==target.Subject&&bound.Collection==item.Collection&&item.Index is >850000000 and <900000000&&
            item==historical.QueueItem(item.Index-850000000);
        if(!long.TryParse(item.Collection,out var id))return false;
        if(!HasCollection(id))return item.Revision is {SingleSplit:not null,PartList:not null} selected&&
            selected.Collection==id&&selected.Episode==item.Episode&&selected.SubmittedTitle==item.Title&&AllowsReview(selected)&&
            item.Parts is {Length:>0} parts&&item.HistoricalRepost==null&&item.LinkedGrant==null&&
            NativePartUpload.Issue(item,selected.Digest)==null&&
            System.Text.Json.JsonSerializer.Serialize(parts)==selected.PartList;
        if(item.Revision?.Restricted==true)return Continuous&&item.LinkedGrant==this&&
            item.Revision.CanSubmitLinked&&item.Revision.Uid==uid&&item.Revision.Collection==id&&item.Revision.Episode==item.Episode;
        return !newOnly||Continuous&&item.Revision is {CanSubmitRevision:true} prior&&prior.Uid==uid&&
            prior.Collection==id&&prior.Episode==item.Episode;
    }
    bool Active(Store db,long user,DateTimeOffset now)=>ValidAt(now)&&user==uid&&generation==db.Control()&&
        (!Continuous||db.Dispatch().Mode==WorkMode.Prepare);
    // A manual upload pause must still reject every new Take or publish.
    // An existing full workflow may finish local preparation, exact readback
    // and membership work for the very same bound account and series.
    internal bool SameWorkflow(Store db,long user,DateTimeOffset now)=>CheckScope(db,user,now,Continuous);
    internal bool SameScope(Store db,long user,DateTimeOffset now)=>CheckScope(db,user,now,false);
    bool CheckScope(Store db,long user,DateTimeOffset now,bool maintenance){
        if(!Active(db,user,now))return false;
        if(Volatile.Read(ref scopeInvalidated)!=0)return false;
        var current=Allowed(db,Continuous,uid,maintenance);
        if(!Continuous){
            lock(ownersGate)return current.Count==owners.Count&&owners.All(x=>current.GetValueOrDefault(x.Key)==x.Value);
        }

        // A preparation stop invalidates the run. A paused submission lane
        // cannot be used as evidence of a change in series ownership.
        var paused=db.Pauses().Where(p=>p.Paused).ToArray();
        if(paused.Any(p=>p.Scope=="preparation"||!maintenance&&p.Scope=="upload"))return false;
        var shows=db.Shows();
        var byShow=shows.ToDictionary(x=>x.Id);
        var subjects=db.NativeSubjectsFor(uid);
        var flags=db.LibraryFlags();
        var seriesHolds=db.NativeSeriesHolds(uid);
        var selected=seriesHolds.Length==0?[]:ScopedEpisodes(db,uid,maintenance);
        lock(ownersGate){
            // Additions and changed bindings are never admitted into an
            // already-issued grant, even if an unrelated show was revoked.
            if(current.Any(x=>!owners.TryGetValue(x.Key,out var saved)||saved!=x.Value))return false;
            if(!selected.IsSubsetOf(singleSplits))return false;
            var removed=owners.Values.Where(x=>!current.ContainsKey(x.Show)).ToArray();
            if(removed.Length==0&&selected.Count==singleSplits.Count)return true;
            foreach(var row in removed){
                if(!byShow.TryGetValue(row.Show,out var show)||show.Season!=row.Collection||
                   db.BangumiFor(row.Show)!=row.Subject||subjects.GetValueOrDefault(row.Show)!=row.Subject||
                   row.Collection!=""&&shows.Count(x=>x.Season==row.Collection)!=1)
                    return false;
                bool held=long.TryParse(row.Collection,out var id)&&seriesHolds.Any(h=>
                    h.Collection==id&&h.Show==row.Show&&h.Subject==row.Subject);
                bool showPaused=paused.Any(p=>p.Scope=="show"&&p.Key==row.Show);
                bool explicitlyRevoked=!show.Tracking||!show.Download||!show.Upload||
                    flags.GetValueOrDefault(row.Show).Removed||db.MigrationExcluded(row.Show)||showPaused||held;
                if(!explicitlyRevoked)return false;
            }
            foreach(var row in removed)owners.Remove(row.Show);
            singleSplits.IntersectWith(selected);
            if(owners.Count+singleSplits.Count==0){
                Interlocked.Exchange(ref scopeInvalidated,1);
                return false;
            }
            return true;
        }
    }
    internal void DropStoppedShows(Store db,long user,DateTimeOffset now){
        _=SameWorkflow(db,user,now);
    }
    // An explicitly authorized first-season transaction can change only its
    // own blank collection. No other new show, subject or collection can enter.
    internal void Bound(Store db,long user,string show,long collection,DateTimeOffset now){
        ReplaceBinding(db,user,show,"",collection,now);
    }
    internal void Rebound(Store db,long user,string show,long previous,long collection,DateTimeOffset now){
        if(previous<=0||previous==collection)throw Changed();
        ReplaceBinding(db,user,show,previous.ToString(CultureInfo.InvariantCulture),collection,now);
    }
    void ReplaceBinding(Store db,long user,string show,string expected,long collection,DateTimeOffset now){
        if(!Continuous||!Active(db,user,now)||claiming!=null||collection<=0)throw Changed();
        lock(ownersGate){
            if(!owners.TryGetValue(show,out var before)||before.Collection!=expected||
               owners.Values.Any(x=>x.Collection==collection.ToString(CultureInfo.InvariantCulture)))throw Changed();
            var current=Allowed(db,true,uid,maintenance:true);
            var after=before with{Collection=collection.ToString(CultureInfo.InvariantCulture)};
            if(current.Count!=owners.Count||owners.Any(x=>current.GetValueOrDefault(x.Key)!=(x.Key==show?after:x.Value)))
                throw Changed();
            owners[show]=after;
        }
    }
    static InvalidDataException Changed()=>new("自动范围、分区、集号或授权已变化，本次不提交。");
    internal void Cancel(){
        Interlocked.Exchange(ref cancelled,1);
        Volatile.Read(ref parallelSeries)?.Cancel();
        ReusableTail.Dispose();
        PreparedSeries.Dispose();
    }
    internal void Take(Store db,long user,CreatorQueueItem item,NativeCategory selected,DateTimeOffset now){
        if(item.HistoricalCandidate!=null||item.Revision?.WebOrigin!=null)throw new InvalidDataException("历史原稿不得领取普通新稿名额。");
        if(db.AlreadyPublic(user,item))throw new AlreadyPublicEpisodeException();
        TakeCore(db,user,item,selected,now);
    }
    internal void TakeHistoricalReplacement(Store db,long user,CreatorQueueItem item,NativeCategory selected,DateTimeOffset now){
        if(!Continuous||item.HistoricalRepost is not {Inspection:{Code:"repost_allowed",WebOrigin:null}} source||
           !NativeRepairPlan.HistoricalRepostReason(source.Target.Original))throw Changed();
        TakeCore(db,user,item,selected,now);
    }
    internal void ReleaseHistoricalReplacement(CreatorQueueItem item){
        if(item.HistoricalRepost!=null)Interlocked.CompareExchange(ref claiming,null,item);
    }
    void TakeCore(Store db,long user,CreatorQueueItem item,NativeCategory selected,DateTimeOffset now){
        if(db.UploadQuotaUntil(user,now) is {} due)throw new UploadQuotaWaitException(user,due);
        if(!ReferenceEquals(editUnavailable,item))RequirePriorityClaim(user,item);
        if(db.ManualUploadQueue(user).Any(x=>x.Removed&&x.Collection==item.Collection&&x.Episode==item.Episode))
            throw new InvalidOperationException("本集已由你移出上传队列，请先恢复后再投稿。");
        if(!SameScope(db,user,now)||!Includes(item)||!item.Enabled||item.Replacement||item.Review||item.HasReceipt||
            item.Fresh?.Local?.HeldSplit is {} fresh&&(db.SeriesSplitFor(user,item)==null||
                db.NativePosts(user).Any(p=>p.Collection==fresh.Hold.Collection&&p.Episode==item.Episode))||
            item.Revision is {NewSplitSubmission:true}&&!SelectedSplit(item)||
            Continuous&&item.Revision is {Split:not null,RestoredRemoval:false,NewSplitSubmission:false}&&!ReferenceEquals(editUnavailable,item)||
            item.Revision is {ReviewedRestart:true,NewSplitSubmission:false}&&(!Continuous||!ReferenceEquals(editUnavailable,item)||!HasReviewedDenial(item))||
            Continuous&&item.Revision is {} mode&&!db.CurrentRevisionMode(mode)||
            item.Revision is {SingleSplit:not null} choice&&!HasCollection(choice.Collection)&&
                (!db.SingleSplitAuthorized(user,choice)||!db.NativePosts(user).Any(p=>p.Aid==choice.Aid))||
            item.Upload!="pending"||item.Render!="done"||item.Throttled||item.RetryAt>now||
           (category!=null?category!=selected:!selected.Animation))throw Changed();
        lock(accepted){
            if(!ValidAt(now)||parallelSeries is {} other&&(other.Committing||other.Conflicts(item))||
               Interlocked.CompareExchange(ref claiming,item,null)!=null)throw Changed();
        }
        if(!ReferenceEquals(editUnavailable,item))editUnavailable=null;
        if(!ReferenceEquals(Volatile.Read(ref splitGrant)?.Item,item))BeginSplitCheck();
        if(!Continuous)Cancel();
    }
    internal void Complete(Store db,NativePost post){
        if(!Continuous||!Active(db,post.Uid,DateTimeOffset.UtcNow)||claiming is not {} item||
            post.Aid<=0||post.Stage!="已受理"||post.Collection.ToString(CultureInfo.InvariantCulture)!=item.Collection||
            post.Title!=item.Title||post.Episode!=item.Episode||post.Sha256!=NativePartUpload.ReceiptDigest(item)||
            item.Fresh?.Local?.HeldSplit!=null||
            !db.NativePosts(uid).Any(current=>SameReceiptOrMembership(post,current)))
            throw new InvalidDataException("未核实本次受理凭据，停止接续。");
        lock(accepted){
            if(accepted.ContainsKey(post.Aid)||!ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))
                throw Changed();
            accepted.Add(post.Aid,post);
            Interlocked.CompareExchange(ref editUnavailable,null,item);
            if(Volatile.Read(ref splitGrant) is {} approval&&ReferenceEquals(approval.Item,item))
                Interlocked.CompareExchange(ref splitGrant,null,approval);
        }
    }
}
