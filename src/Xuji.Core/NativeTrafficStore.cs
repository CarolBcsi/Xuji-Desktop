namespace Xuji.Core;

public sealed partial class Store {
    internal static bool TrafficDirectoryMatches(NativeReview row,CreatorDirectory data,DateTimeOffset now,bool allowNormal=false){
        if(row.Uid<=0||!row.Restricted||row.Replaces?.Kind==NativeTrafficEdit.Linked||data.Captured>now||
           now-data.Captured>TimeSpan.FromMinutes(40)||data.Pages!=Math.Max(1,(data.Videos.Length+49)/50)||
           data.Seasons.Any(g=>!g.Complete||g.Members.Length!=g.Count))return false;
        var matches=data.Videos.Where(v=>v.Bvid==row.Bvid||v.Aid==row.Aid||v.Title==row.Title).ToArray();
        if(matches is not [var original]||original.Aid!=row.Aid||original.Bvid!=row.Bvid||original.Title!=row.Title||
           !(NativeTrafficEdit.Allowed(original)&&original.Reason==row.Reason||allowNormal&&NativeTrafficEdit.Normal(original)))return false;
        var owners=data.Seasons.Where(s=>s.Members.Contains(row.Aid)).ToArray();
        return owners is [{State:0} season]&&season.Id==row.Collection&&season.Members.Count(x=>x==row.Aid)==1;
    }

    // Replace a single previously proven AID only in the read-only preflight.
    // Foreign duplicates, incomplete membership and competing aliases still block the operation.
    internal CreatorDirectory TrafficPreflight(NativeReview row,CreatorDirectory data,NativeAutoSlot grant){
        if(!grant.Continuous||!grant.SameScope(this,row.Uid,DateTimeOffset.UtcNow)||!grant.HasCollection(row.Collection)||
           !TrafficDirectoryMatches(row,data,DateTimeOffset.UtcNow)||!NativeReviews(row.Uid).Contains(row)||
           ProtectedForCleanup(row.Uid).Contains(row.Aid)||ManualSeasonExclusions(row.Uid).Contains((row.Collection,row.Aid))||
           !AutomaticReview(row,data)||!row.CanSubmitLinked&&row is not {Action:NativeReview.First,Edit:null})
            throw new InvalidDataException("换源授权、同集回执、目录或人工保留记录变化，保留原稿。");
        var previous=NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid)??
            PreviousForCleanup(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid);
        if(previous==null||previous.Bvid!=row.Bvid||previous.Title!=row.Title||previous.Episode!=row.Episode||
           previous.Collection!=row.Collection||previous.Stage!="已公开入集并核序"||previous.Updated>data.Captured||
           previous.Sha256==row.Digest||row.Edit is {} edit&&
            (edit.Checked==null||edit.Checked>data.Captured||edit.Accepted is {} accepted&&edit.Checked<accepted+NativeTrafficEdit.Delay))
            throw new InvalidDataException("尚未看到完整的原稿、换源或到期回查证据。");
        var filtered=data with{
            Videos=data.Videos.Where(v=>v.Aid!=row.Aid).ToArray(),
            Seasons=data.Seasons.Select(g=>g.Id!=row.Collection?g:g with{
                Members=g.Members.Where(a=>a!=row.Aid).ToArray(),Count=g.Count-1}).ToArray()
        };
        return filtered;
    }

    internal CreatorQueueItem? TrafficItem(NativeReview row,CreatorDirectory directory,NativeAutoSlot grant){
        if(!row.Restricted||!row.CanEdit||row.Input?.Digest is not {Length:64}||row.Digest.Length!=64||
           !File.Exists(row.Output)||!string.Equals(Path.GetDirectoryName(row.Output),NativeReviewMedia.OutputFolder(row.Uid),StringComparison.OrdinalIgnoreCase))
            return null;
        var show=Shows().SingleOrDefault(s=>s.Season==row.Collection.ToString());
        if(show==null||BangumiFor(show.Id) is not >0||ReviewBlocks().Any(h=>h.Show==show.Id&&(h.Episode==0||h.Episode==row.Episode)))return null;
        if(row.SubmittedTitle.Length>80)return null;
        var candidate=new CreatorQueueItem(0,show.Season,show.Site,row.Episode,row.SubmittedTitle,row.Output,
            "done","pending",false,false,false,false,null,true){Revision=row,LinkedGrant=grant};
        var check=TrafficPreflight(row,directory,grant);
        return CreatorDirectoryPlan.Evaluate(check,candidate,aliases:NativeAlias.For(this,show.Season,directory)).Action=="已匹配"?candidate:null;
    }

    internal NativeReview ReserveTrafficEdit(NativeReview row,NativeArchiveReadback original,long seconds,CreatorDirectory data,
        NativeAutoSlot grant)=>Atomic(()=>{
        var next=PlanTrafficEdit(row,original,seconds,data,grant);
        WriteReview(next);
        Event("NATIVE_EDIT_PENDING",row.Bvid+" · 原稿换源待核");
        return next;
    });

    // A plan is local-only until the dispatcher grants the commit turn. A crash
    // during byte transfer therefore cannot leave an unsent edit as "pending".
    internal NativeReview PlanTrafficEdit(NativeReview row,NativeArchiveReadback original,long seconds,CreatorDirectory data,
        NativeAutoSlot grant){
        if(TrafficItem(row,data,grant)==null||row.Action!=NativeReview.First||row.Edit!=null||
           original.Uid!=row.Uid||original.Aid!=row.Aid||original.Bvid!=row.Bvid||original.Title!=row.Title||
           original.Parts!=1||original.State!=0||original.Pending||!original.Normal&&!original.Affected||
           original.Duration is not >0||original.Cid is not >0||seconds<original.Duration+60||original.Copyright is not 1)
            throw new InvalidDataException("原稿分 P、时长、投稿类型或第一档成片待核。");
        var edit=new NativeTrafficEdit(row.Uid,row.Aid,row.Bvid,row.Collection,row.Episode,row.Digest,original.Cid.Value,
            original.Duration.Value,seconds,NativeTrafficEdit.Editing,DateTimeOffset.UtcNow);
        if(!edit.Matches(row))throw new InvalidDataException("第一档成片回执不符。");
        return row with{Edit=edit};
    }

    internal NativeReview BeginStagedEdit(NativePost post,NativeReview original,NativeReview staged,NativeArchiveReadback detail,
        CreatorDirectory directory,NativeAutoSlot grant,long cid,long beforeCid)=>Atomic(()=>{
        if(staged.Edit is not {Phase:NativeTrafficEdit.Editing} edit||edit.BeforeCid!=beforeCid||
           staged with{Edit=null}!=original||edit.Started>DateTimeOffset.UtcNow||
           PlanTrafficEdit(original,detail,edit.ExpectedSeconds,directory,grant).Edit! with{Started=edit.Started}!=edit||
           !NativePosts(post.Uid).Contains(post)||ManualUploadQueue(post.Uid).Any(x=>x.Removed&&
               x.Collection==post.Collection.ToString()&&x.Episode==post.Episode)||
           PostingHoldActive(post.Uid,DateTimeOffset.UtcNow))
            throw new InvalidDataException("并行修订的回执、授权、成片或投稿范围已变化。");
        WriteReview(staged);
        return BeginOriginalEditCore(post,staged,cid,beforeCid);
    });

    internal NativeReview RecordTrafficOutcome(NativeReview row,NativeEditOutcome outcome)=>Atomic(()=>{
        if(row.Edit==null||!row.Edit.Matches(row)||!NativeReviews(row.Uid).Contains(row))
            throw new InvalidDataException("换源登记已更新，保持待核。");
        return ApplyEdit(row,row.Edit.Outcome(outcome,DateTimeOffset.UtcNow));
    });

    // Called only after the creator has logged into the official manager.
    // Held means no bytes were offered. A lost receipt remains Editing.
    internal int RestoreUnsentEdits(long uid,CreatorDirectory directory)=>Atomic(()=>{
        int count=0;
        foreach(var row in NativeReviews(uid)){
            if(row.Edit is not {Phase:NativeTrafficEdit.Held,Accepted:null,Checked:{} check} edit||
                !edit.Matches(row)||row.Digest!=edit.FirstDigest||row.Action!=NativeReview.First||directory.Captured<check||
                !TrafficDirectoryMatches(row,directory,DateTimeOffset.UtcNow)||!File.Exists(row.Output)||
                !NativePosts(uid).Any(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title&&p.Collection==row.Collection&&
                    p.Episode==row.Episode&&p.Stage=="已公开入集并核序"))continue;
            // This is a pre-transfer failure. The live, public original
            // still exists: keep both the edit recipe and its verified file.
            var restored=row with{Edit=null};
            WriteReview(restored);
            Event("NATIVE_EDIT_RESTORED",row.Bvid+" · 已核对管理账号，恢复未传输的待办");
            count++;
        }
        return count;
    });
    // This predicate schedules a read only. A return can disappear from its
    // original collection during moderation. Never widen TrafficDirectoryMatches,
    // which authorizes changes to a still-public, affected original.
    internal static bool TrafficReturnCandidate(NativeReview row,CreatorDirectory data,DateTimeOffset now){
        if(row.Edit is not {Phase:NativeTrafficEdit.Waiting,Accepted:{} sent} edit||!edit.Matches(row)||
           row.PendingEdit!=null||!row.Restricted||row.Action!=NativeReview.First||row.Digest!=edit.FirstDigest||
           row.Replaces?.Kind==NativeTrafficEdit.Linked||data.Captured<sent||data.Captured>now||
           now-data.Captured>TimeSpan.FromMinutes(40)||!NativeRepairPlan.Complete(data)||
           NativeTrafficEdit.RestrictedReason(row.Reason)||NativeReview.SexualReason(row.Reason,true))return false;
        var matches=data.Videos.Where(v=>v.Aid==row.Aid||v.Bvid==row.Bvid||v.Title==row.Title).Take(2).ToArray();
        if(matches is not [var video]||video.Aid!=row.Aid||video.Bvid!=row.Bvid||video.Title!=row.Title||
           !NativeTrafficEdit.ReturnLabel(video.State,video.Reason)||NativeTrafficEdit.RestrictedReason(video.Reason)||
           NativeTrafficEdit.StillProcessing(video.Reason)||NativeReview.SexualReason(video.Reason,true)||
           data.Seasons.SingleOrDefault(s=>s.Id==row.Collection) is not {State:0} own||
           data.Seasons.Any(s=>s.Id!=row.Collection&&s.Members.Contains(row.Aid)))return false;
        var members=own.Members.ToHashSet();
        return !data.Videos.Any(v=>v.Aid!=row.Aid&&members.Contains(v.Aid)&&ExistingOrder.Episode(v.Title)==row.Episode);
    }

    NativeReview ObserveTrafficReturn(NativeReview row,CreatorDirectory data,NativeArchiveReadback detail,DateTimeOffset now){
        var video=data.Videos.Single(v=>v.Aid==row.Aid);
        if(detail.State!=video.State||!NativeTrafficEdit.ReturnLabel(detail.State,detail.Status)||
           (row.WebOrigin is {} web?!web.Matches(detail):detail.Copyright is not (null or 1))||
           detail.Duration is long seconds&&Math.Abs((double)seconds-row.Edit!.ExpectedSeconds)>4||
           !ConfirmedTrafficRead(row,detail,now))return row;
        string reason=NativeCreator.ArchiveReason(detail.Status,detail.Explanation);
        NativeReview next;
        if(NativeTrafficEdit.StillProcessing(reason))return row;
        if(NativeReview.SexualReason(reason,true))next=row.Observe(detail.State,reason);
        else if(NativeTrafficEdit.RestrictedReason(reason))next=row with{Reason=reason};
        else{
            if(!NativeCreator.EquivalentArchiveReason(video.State,video.Reason,reason)||
               NativeAutoSlot.Preview(this,row.Uid).Where(x=>x.Collection==row.Collection.ToString()).ToArray() is not [var owner]||
               ReviewBlocks().Any(b=>b.Show==owner.Show&&(b.Episode==0||b.Episode==row.Episode))||
               ManualUploadQueue(row.Uid).Any(x=>x.Removed&&x.Collection==owner.Collection&&x.Episode==row.Episode)||
               ProtectedForCleanup(row.Uid).Contains(row.Aid)||ManualSeasonExclusions(row.Uid).Contains((row.Collection,row.Aid)))
                return row;
            // Keep the original public receipt and its short source. The
            // confirmed edit is already archived and is not an initial failure.
            next=(row with{Edit=null}).Observe(video.State,video.Reason);
            if(next.Action!=NativeReview.Repair||!AutomaticReview(next,data))return row;
        }
        if(next!=row){
            WriteReview(next);
            Event("NATIVE_EDIT_RETURN",$"{row.Collection} E{row.Episode} · AID {row.Aid} · 新 CID {detail.Cid} · "+
                (next.Edit==null?next.Action:"平台限制，保留回执"));
        }
        return next;
    }

    internal NativeReview CheckFocusedTraffic(NativeCreator active,NativeReview row,CreatorDirectory data,NativeDirectoryPrefetch batch){
        if(!batch.TrafficDetails.TryGetValue(row.Aid,out var detail)||!active.AdoptedTraffic(data,batch,row))return row;
        // The adopted directory still expires at its original full-sync time.
        // Only this exact pair of list and owner reads has the later timestamp.
        return CheckTrafficEdit(row,data with{Captured=batch.Started},detail);
    }
    internal NativeReview CheckTrafficEdit(NativeReview row,CreatorDirectory data,NativeArchiveReadback detail)=>Atomic(()=>{
        var now=DateTimeOffset.UtcNow;
        if(row.Edit==null||!row.Edit.Matches(row)||row.PendingEdit!=null||!NativeReviews(row.Uid).Contains(row))return row;
        if(TrafficReturnCandidate(row,data,now))return ObserveTrafficReturn(row,data,detail,now);
        if(!TrafficDirectoryMatches(row,data,now,true))return row;
        var next=row.Edit.Observe(data.Videos.Single(v=>v.Aid==row.Aid),detail,data.Captured,now);
        if(next.Phase is NativeTrafficEdit.Restored or NativeTrafficEdit.Alternate&&!ConfirmedTrafficRead(row,detail,now))return row;
        return ApplyEdit(row,next);
    });

    NativeReview ApplyEdit(NativeReview row,NativeTrafficEdit edit){
        if(edit==row.Edit)return row;
        if(edit.Phase==NativeTrafficEdit.Alternate&&row.WebOrigin!=null)
            edit=edit with{Phase=NativeTrafficEdit.OriginalOnly};
        var result=edit.Phase switch{
            NativeTrafficEdit.Restored=>row with{Edit=edit,Passed=true,Action=NativeReview.Public,Output="",Digest="",Input=null},
            NativeTrafficEdit.Alternate=>row with{Edit=edit,Action=NativeReview.Second,Output="",Digest="",Input=null},
            _=>row with{Edit=edit}
        };
        WriteReview(result);
        Event("NATIVE_EDIT_STATE",row.Bvid+" · "+edit.Label);
        return result;
    }
}
