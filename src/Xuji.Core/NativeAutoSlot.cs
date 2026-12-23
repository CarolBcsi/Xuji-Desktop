using System.Globalization;

namespace Xuji.Core;

// Only the open workspace can hold a grant. Full flow requires an explicit start
// against a running preparation generation. Restoring a login cannot recreate it.
internal sealed class NativeAutoSlot {
    sealed record Scope(string Show,int Subject,string Collection);
    readonly Dictionary<string,Scope> owners;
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
    readonly System.Collections.Concurrent.ConcurrentDictionary<(string Collection,int Episode),DateTimeOffset> synopsisHolds=new();
    internal bool SynopsisReady(string collection,int episode,DateTimeOffset now)=>
        !synopsisHolds.TryGetValue((collection,episode),out var until)||until<=now;
    internal void ClearExpiredSynopses(DateTimeOffset now){
        foreach(var hold in synopsisHolds)
            if(hold.Value<=now)synopsisHolds.TryRemove(hold);
    }
    // A resumed, missing episode keeps the same queue slot. Only the verified
    // first P identifies the upload itself; the unsplit item stays its origin.
    internal CreatorQueueItem BindSeriesParts(Store db,long user,CreatorQueueItem item,EpisodeSplit recipe,EpisodePart[] parts){
        if(!Continuous||!ReferenceEquals(claiming,item)||item.Fresh==null||item.Revision!=null||
           item.ContinuousReview!=null||item.BatchGate!=null||item.Parts!=null||item.PartOrigins!=null||
           parts is not [{ } first,..]||!SameScope(db,user,DateTimeOffset.UtcNow)||!Includes(item)||
           db.SeriesSplitFor(user,item)!=recipe)throw Changed();
        var prepared=item with{Fresh=null,File=first.File,Parts=parts,PartOrigins=[item]};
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
           !long.TryParse(item.Collection,out var id)||!HasCollection(id)||
           db.NativePosts(user).Any(p=>p.Collection==id&&p.Episode==item.Episode&&
              (p.Stage is "传输中" or "提交待核"||p.Aid<=0||p.Sha256==NativePartUpload.ReceiptDigest(item)&&
               !(item.Revision is {FinalSubmission:true} previous&&p.Aid==previous.Aid&&
                 p.Bvid==previous.Bvid&&p.Title==previous.Title&&db.NativeReviews(user).Contains(previous))))||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))throw Changed();
    }
    internal void DeferQuota(Store db,long user,CreatorQueueItem item,DateTimeOffset now){
        if(db.UploadQuotaUntil(user,now)==null)throw Changed();
        ReleaseUnsubmitted(db,user,item,now);
    }
    internal void DeferSynopsis(Store db,long user,CreatorQueueItem item,DateTimeOffset now){
        ReleaseUnsubmitted(db,user,item,now);
        synopsisHolds[(item.Collection,item.Episode)]=now.AddMinutes(10);
        ClearExpiredSynopses(now);
    }
    // An unambiguous pre-submit interruption may release this in-memory turn.
    // The on-disk reservation stays in force until an independent account sync.
    internal void DeferTransfer(Store db,long user,CreatorQueueItem item,PreSubmitInterruption failure,DateTimeOffset now){
        item=Claimed(item);
        if(!Continuous||!ReferenceEquals(claiming,item)||!SameScope(db,user,now)||failure.Uid!=user||
           failure.Collection.ToString(CultureInfo.InvariantCulture)!=item.Collection||failure.Episode!=item.Episode||
           failure.Digest!=NativePartUpload.ReceiptDigest(item)||
           !OwnerSnapshot().Any(x=>x.Collection==item.Collection&&x.Subject==failure.Subject))throw Changed();
        if(failure.Reservation is not {} saved){
            ReleaseUnsubmitted(db,user,item,now);
            return;
        }
        if(item.Revision!=null||saved is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||saved.Uid!=user||
           saved.Collection!=failure.Collection||saved.Episode!=item.Episode||saved.Title!=item.Title||
           saved.Sha256!=failure.Digest||!db.NativePosts(user).Contains(saved)||
           !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))throw Changed();
    }
    // Short-lived metadata failures are scoped to this run and this subject.
    // Keep the grant itself unchanged so unrelated ready episodes can proceed.
    readonly System.Collections.Concurrent.ConcurrentDictionary<int,DateTimeOffset> deferredOrigins=new();
    internal bool OriginReady(int subject,DateTimeOffset now)=>
        !deferredOrigins.TryGetValue(subject,out var until)||until<=now;
    internal void DeferOrigin(int subject,DateTimeOffset until){
        if(!Continuous||subject<=0||!OwnerSnapshot().Any(s=>s.Subject==subject))throw Changed();
        deferredOrigins[subject]=until;
    }
    internal bool Continuous {get;}
    internal RunTailBuffer ReusableTail {get;}=new();
    internal bool AllowCleanup {get;private init;}
    internal bool IncludesLocal=>Continuous||!newOnly;
    readonly Dictionary<long,NativePost> accepted=new();
    internal int Accepted {get{lock(accepted)return accepted.Count;}}
    internal NativePost[] AcceptedThisRun {get{lock(accepted)return [..accepted.Values];}}
    internal bool AcceptedHere(NativePost post){
        lock(accepted)return accepted.TryGetValue(post.Aid,out var saved)&&saved==post;
    }
    internal bool OwnsClaim(CreatorQueueItem item){
        var held=Volatile.Read(ref claiming);
        return Continuous&&item.ContinuousReview?.Grant==this&&held!=null&&item.BatchGate==null&&
            (item.PartOrigins==null&&held.PartOrigins==null||
             item.PartOrigins is [var origin]&&held.PartOrigins is [var claimed]&&ReferenceEquals(origin,claimed))&&
            (item.Parts??[]).SequenceEqual(held.Parts??[])&&
            (item with{ContinuousReview=null,Parts=held.Parts,PartOrigins=held.PartOrigins})==held;
    }
    internal NativeCategory? SelectedCategory=>category;
    Scope[] OwnerSnapshot(){lock(ownersGate)return [..owners.Values];}
    bool TryOwner(string show,out Scope row){lock(ownersGate)return owners.TryGetValue(show,out row!);}
    internal int Count{get{lock(ownersGate)return owners.Count;}}
    internal IReadOnlySet<(string Show,int Subject,string Collection)> Approved=>OwnerSnapshot()
        .Select(x=>(x.Show,x.Subject,x.Collection)).ToHashSet();
    internal IReadOnlySet<string> Pending=>OwnerSnapshot().Where(x=>x.Collection=="").Select(x=>x.Show).ToHashSet();
    internal bool HasCollection(long id)=>id>0&&OwnerSnapshot().Any(x=>x.Collection==id.ToString(CultureInfo.InvariantCulture));
    internal bool ValidAt(DateTimeOffset now)=>Volatile.Read(ref cancelled)==0&&now<expires;
    NativeAutoSlot(long user,Dictionary<string,Scope> allowed,(string,long) state,DateTimeOffset until,
        NativeCategory? selected,bool fresh,bool continuous){
        uid=user;owners=allowed;generation=state;expires=until;category=selected;newOnly=fresh;Continuous=continuous;
    }
    static Dictionary<string,Scope> Allowed(Store db,bool includeNew,long uid=0){
        var flags=db.LibraryFlags();
        var subjects=uid>0?db.NativeSubjectsFor(uid):db.BoundSubjects();
        var holds=db.ReviewBlocks().Where(x=>x.Episode==0).Select(x=>x.Show).ToHashSet();
        var paused=db.Pauses().Where(p=>p.Paused).ToArray();
        if(paused.Any(p=>p.Scope=="upload"||includeNew&&p.Scope=="preparation"))return new();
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
    internal static NativeAutoSlot Arm(Store db,long uid,NativeCategory? category,bool newOnly,DateTimeOffset now,bool continuous=false,bool allowCleanup=false){
        var state=db.Control();
        if(continuous&&(state.Intent!="simulation"||db.Dispatch().Mode!=WorkMode.Prepare||!newOnly))
            throw new InvalidOperationException("全流程仅在准备队列运行时接续新成片。");
        var allowed=Allowed(db,continuous,uid);
        if(uid<=0||allowed.Count==0||db.Control()!=state)
            throw new InvalidOperationException("未找到当前账号可用的 Bangumi 三开名单或队列代次已变化。");
        return new(uid,allowed,state,continuous?DateTimeOffset.MaxValue:now.AddHours(4),category,newOnly,continuous){
            AllowCleanup=continuous&&allowCleanup};
    }
    internal bool Includes(CreatorQueueItem item){
        if(item.Collection==""||!SynopsisReady(item.Collection,item.Episode,DateTimeOffset.UtcNow))return false;
        if(item.Fresh is {} proof)return OriginReady(proof.Subject,DateTimeOffset.UtcNow)&&
            (proof.Local==null||IncludesLocal)&&TryOwner(proof.ShowId,out var row)&&
            row.Subject==proof.Subject&&row.Collection==item.Collection&&proof.Matches(item);
        if(!long.TryParse(item.Collection,out var id)||!HasCollection(id))return false;
        if(item.Revision?.Restricted==true)return Continuous&&item.LinkedGrant==this&&
            item.Revision.CanSubmitLinked&&item.Revision.Uid==uid&&item.Revision.Collection==id&&item.Revision.Episode==item.Episode;
        return !newOnly||Continuous&&item.Revision is {CanSubmitRevision:true} prior&&prior.Uid==uid&&
            prior.Collection==id&&prior.Episode==item.Episode;
    }
    bool Active(Store db,long user,DateTimeOffset now)=>ValidAt(now)&&user==uid&&generation==db.Control()&&
        (!Continuous||db.Dispatch().Mode==WorkMode.Prepare);
    internal bool SameScope(Store db,long user,DateTimeOffset now){
        if(!Active(db,user,now))return false;
        if(Volatile.Read(ref scopeInvalidated)!=0)return false;
        var current=Allowed(db,Continuous,uid);
        if(!Continuous){
            lock(ownersGate)return current.Count==owners.Count&&owners.All(x=>current.GetValueOrDefault(x.Key)==x.Value);
        }

        // A global pause is an explicit stop for the whole workflow. Do not
        // reinterpret it as a collection of harmless per-show revocations.
        var paused=db.Pauses().Where(p=>p.Paused).ToArray();
        if(paused.Any(p=>p.Scope is "upload" or "preparation"))return false;
        var shows=db.Shows();
        var byShow=shows.ToDictionary(x=>x.Id);
        var subjects=db.NativeSubjectsFor(uid);
        var flags=db.LibraryFlags();
        var seriesHolds=db.NativeSeriesHolds(uid);
        lock(ownersGate){
            // Additions and changed bindings are never admitted into an
            // already-issued grant, even if an unrelated show was revoked.
            if(current.Any(x=>!owners.TryGetValue(x.Key,out var saved)||saved!=x.Value))return false;
            var removed=owners.Values.Where(x=>!current.ContainsKey(x.Show)).ToArray();
            if(removed.Length==0)return true;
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
            if(owners.Count==0){
                Interlocked.Exchange(ref scopeInvalidated,1);
                return false;
            }
            return true;
        }
    }
    internal void DropStoppedShows(Store db,long user,DateTimeOffset now){
        _=SameScope(db,user,now);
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
            var current=Allowed(db,true,uid);
            var after=before with{Collection=collection.ToString(CultureInfo.InvariantCulture)};
            if(current.Count!=owners.Count||owners.Any(x=>current.GetValueOrDefault(x.Key)!=(x.Key==show?after:x.Value)))
                throw Changed();
            owners[show]=after;
        }
    }
    static InvalidDataException Changed()=>new("自动范围、分区、集号或授权已变化，本次不提交。");
    internal void Cancel(){
        Interlocked.Exchange(ref cancelled,1);
        ReusableTail.Dispose();
    }
    internal void Take(Store db,long user,CreatorQueueItem item,NativeCategory selected,DateTimeOffset now){
        if(db.UploadQuotaUntil(user,now) is {} due)throw new UploadQuotaWaitException(user,due);
        if(db.ManualUploadQueue(user).Any(x=>x.Removed&&x.Collection==item.Collection&&x.Episode==item.Episode))
            throw new InvalidOperationException("本集已由你移出上传队列，请先恢复后再投稿。");
        if(!SameScope(db,user,now)||!Includes(item)||!item.Enabled||item.Replacement||item.Review||item.HasReceipt||
            item.Upload!="pending"||item.Render!="done"||item.Throttled||item.RetryAt>now||
            (category!=null?category!=selected:!selected.Animation)||
            Interlocked.CompareExchange(ref claiming,item,null)!=null)throw Changed();
        if(!Continuous)Cancel();
    }
    internal void Complete(Store db,NativePost post){
        if(!Continuous||!Active(db,post.Uid,DateTimeOffset.UtcNow)||claiming is not {} item||
            post.Aid<=0||post.Stage!="已受理"||post.Collection.ToString(CultureInfo.InvariantCulture)!=item.Collection||
            post.Title!=item.Title||post.Episode!=item.Episode||post.Sha256!=NativePartUpload.ReceiptDigest(item)||
            !db.NativePosts(uid).Contains(post))throw new InvalidDataException("未核实本次受理凭据，停止接续。");
        lock(accepted)if(!accepted.TryAdd(post.Aid,post))throw Changed();
        claiming=null;
    }
}
