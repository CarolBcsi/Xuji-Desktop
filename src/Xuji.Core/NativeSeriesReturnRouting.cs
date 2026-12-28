namespace Xuji.Core;

public sealed partial class Store {
    // This comparison deliberately doesn't read native_posts. Between
    // ClaimPost and the final POST the old receipt is already in history.
    internal bool CurrentRevisionMode(NativeReview row){
        if(row.SingleSplit!=null)return row.SeriesRound==null&&!row.SeriesChoice;
        if(row.SeriesRound!=null)return SeriesRevisionPermission(row);
        var policy=ReadSeriesSplitSettings(row.Uid,true,row.Collection).SingleOrDefault();
        if(row.SeriesChoice)return policy!=null&&row.SeriesToken==policy.Token&&row.Split==policy.Recipe&&
            row is {Action:NativeReview.ReplacedAction,Attempt:-1,BeforeRestart:not null,Input.Digest.Length:64}&&
            row.RestartAid==row.Aid&&row.BeforeRestart.Aid==row.Aid&&row.BeforeRestart.Bvid==row.Bvid&&
            row.BeforeRestart.Episode==row.Episode&&row.BeforeRestart.Collection==row.Collection&&
            row.BeforeRestart.Uid==row.Uid&&row.BeforeRestart.Title==row.Title&&
            !NativeTrafficEdit.RestrictedReason(row.Reason)&&!NativeReview.SexualReason(row.Reason,row.HadPublicReceipt);
        // An explicit per-episode selection remains independent. Pending
        // reads also remain independent from authorization to write.
        return policy==null||row.Split!=null&&row.Action==NativeReview.ReplacedAction&&row.BeforeRestart!=null;
    }

    // A policy chosen on the watch page also applies to earlier ordinary
    // submissions that return after the switch. Do not relabel their old
    // upload as a new first attempt. Keep it as the exact edit target.
    bool CanStartSeriesReturn(long uid,SeriesSplitSetting policy,NativePost post,NativeReview row,
        NativeReview[] records,CreatorDirectory data,NativeAutoSlot? grant){
        if(row.Uid!=uid||row.Collection!=policy.Collection||row.Episode<=0||!ReceiptIdentityMatches(post,row)||
           row is not {Split:null,SeriesRound:null,SingleSplit:null,SeriesChoice:false,SeriesToken:null,RestartAid:0,
               BeforeRestart:null,RemovedSource:null,PendingEdit:null,Edit:null,WebOrigin:null,Restricted:false}||
           row.Action is not (NativeReview.First or NativeReview.Second or NativeReview.Repair or NativeReview.Stop)||
           !SafeSeriesReturn(row.Reason,row.HadPublicReceipt)||post.Updated>=data.Captured||
           data.Videos.SingleOrDefault(v=>v.Aid==post.Aid) is not {State:-2} live||
           live.Title!=post.Title||live.Bvid!=post.Bvid||live.Reason!=row.Reason||row.Observe(live.State,live.Reason)!=row||
           !ConsistentFinalDirectory(row,post,records,data)||PartMembershipManifest(post)!=null||
           grant!=null&&(!grant.Continuous||!grant.AllowsReview(row)||grant.IsClaiming(row.Collection,row.Episode))||
           ActiveSeriesSplit(uid,policy.Show,policy.Subject,policy.Collection)!=policy||
           data.Seasons.SingleOrDefault(g=>g.Id==row.Collection) is not {State:0} group||
           Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray() is not
               [{Tracking:true,Download:true,Upload:true} owner]||owner.Id!=policy.Show||
           NativeSubjectsFor(uid).GetValueOrDefault(owner.Id)!=policy.Subject||
           BangumiEntries().SingleOrDefault(e=>e.Id==policy.Subject) is not {} entry||
           LocalOrdinal(owner,entry) is not (>0 and var season)||!ReceptionRule(owner.Id,season).Includes(row.Episode)||
           SeriesUploadHeld(owner.Id)||IsReviewBlocked(owner.Id,season,row.Episode)||IsShowRemoved(owner.Id)||
           MigrationExcluded(owner.Id)||ProtectedForCleanup(uid).Contains(row.Aid)||
           ManualSeasonExclusions(uid).Contains((row.Collection,row.Aid))||
           ManualUploadQueue(uid).Any(m=>m.Collection==owner.Season&&m.Episode==row.Episode&&m.Removed)||
           PendingHistoricalEdits(uid).Select(x=>x.Target).Concat(PendingHistoricalReposts(uid).Select(x=>x.Target))
               .Any(t=>t.Collection==row.Collection&&t.Episode==row.Episode)||
           HistoricalProhibitions(uid).Any(p=>p.Proof.Prohibited&&p.Collection==row.Collection&&p.Episode==row.Episode))return false;
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(this,owner.Season,data));
        if(!names.Usable||!names.Exact(group.Title)||data.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))!=1)
            return false;
        if(row.Action==NativeReview.Stop&&!SeriesBacklogMatches(post,row,policy))return false;
        return row.HadPublicReceipt?row.CanSubmitRevision&&post.Stage is
            "已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核":
            SeriesReturnEligible(post,row,records,PreviousForCleanup(uid));
    }

    internal async Task<int> PrepareSeriesReturnsAsync(long uid,CreatorDirectory directory,NativeAutoSlot? grant,
        Func<long,int,bool> available,Func<bool> current,CancellationToken ct){
        if(uid<=0||!current()||!NativeRepairPlan.Complete(directory))return 0;
        var policies=ReadSeriesSplitSettings(uid,true).ToDictionary(p=>p.Collection);
        if(policies.Count==0)return 0;
        var records=NativeReviews(uid);
        var posts=NativePosts(uid).Where(p=>p.Aid>0&&policies.ContainsKey(p.Collection)).ToDictionary(p=>p.Aid);
        var seen=new HashSet<long>();
        int prepared=0;
        foreach(var row in records.Where(r=>posts.ContainsKey(r.Aid)&&r.SeriesRound==null&&r.Split==null&&
                    r.Action is NativeReview.First or NativeReview.Second or NativeReview.Repair or NativeReview.Stop)){
            ct.ThrowIfCancellationRequested();
            if(!current()||seen.Count>=4)break;
            if(!available(row.Collection,row.Episode)||!policies.TryGetValue(row.Collection,out var policy))continue;
            var post=posts[row.Aid];
            try{
                if(!CanStartSeriesReturn(uid,policy,post,row,records,directory,grant))continue;
                seen.Add(row.Aid);
                var source=await ChangedEpisodeSourceAsync(row,ct,series:true).ConfigureAwait(false);
                var ready=RestartPosting(row,directory,source,policy.Recipe) with{SeriesChoice=true,SeriesToken=policy.Token};
                if(!current()||!available(row.Collection,row.Episode))continue;
                if(Atomic(()=>{
                    ct.ThrowIfCancellationRequested();
                    var live=NativeReviews(uid);
                    if(!current()||!live.Contains(row)||!NativePosts(uid).Contains(post)||
                       !CanStartSeriesReturn(uid,policy,post,row,live,directory,grant))return false;
                    WriteReview(ready);
                    Event("NATIVE_SERIES_CONVERT",$"{row.Collection} E{row.Episode} · 原稿退回，采用整部的首档分 P，保留旧审核回执");
                    return true;
                }))prepared++;
            }catch(Exception ex)when(CreatorFreshProof.Rejected(ex)){
                if(!current())break;
                grant?.HoldEpisode(row.Collection.ToString(),row.Episode,DateTimeOffset.UtcNow.AddMinutes(5));
                NoteReviewPreparation(row,"分 P 原片、账号或回执尚未核准，稍后复核本集");
            }
        }
        return prepared;
    }
}
