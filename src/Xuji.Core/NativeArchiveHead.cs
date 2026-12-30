using System.Text.Json;

namespace Xuji.Core;

internal sealed class ArchiveRefreshRequiredException(Exception? cause=null,string context=""):
    IOException("近期稿件、原稿或合集与已核实目录不符，请重新同步后核对。",cause){
    // Generated labels and numeric IDs only. Do not propagate a server message.
    internal string Explanation {get;}=context;
    internal bool CountDropped {get;init;}
}

public sealed partial class NativeCreator {
    // A private re-read never updates the workbench's clock, evidence or cache.
    // Only previously known identities may survive. A missing item may not
    // have belonged to the target season. No missing AID is marked deleted.
    internal static bool SameUploadScope(CreatorDirectory prior,CreatorDirectory fresh,long collection,
        Store? db=null,NativePost? target=null,CreatorQueueItem? item=null){
        if(!NativeRepairPlan.Complete(fresh)||fresh.Captured<=prior.Captured||
           prior.Seasons.SingleOrDefault(x=>x.Id==collection) is not {Complete:true,State:0} before||
           fresh.Seasons.SingleOrDefault(x=>x.Id==collection) is not {Complete:true,State:0} after||
           before.Title!=after.Title||!before.Members.SequenceEqual(after.Members))return false;
        var old=prior.Videos.ToDictionary(x=>x.Aid);
        PendingLabelEvidence? labels=db!=null&&target?.Collection==collection&&item!=null&&
            fresh.Videos.Length==prior.Videos.Length?new(db,target,item):null;
        return fresh.Videos.Length>0&&fresh.Videos.All(v=>old.TryGetValue(v.Aid,out var previous)&&
            (previous==v||labels!=null&&PendingLabelOnly(previous,v)&&labels.Accept(v)))&&labels?.Current()!=false;
    }
    async Task<CreatorDirectory> RefreshUploadEvidence(CreatorDirectory prior,long collection,Action guard,CancellationToken ct,
        Store db,NativePost target,CreatorQueueItem item){
        var clock=new DirectoryClock();
        guard();
        await Identity(ct);
        var fresh=await ReadForArchiveGuard(()=>CreatorDirectory.ReadAsync((kind,page,id,token)=>{
            guard();
            return Page(kind,page,id,token,clock:clock,cache:false);
        },token:ct));
        guard();
        await Identity(ct);
        guard();
        if(!SameUploadScope(prior,fresh,collection,db,target,item))
            throw new ArchiveRefreshRequiredException(context:"长传复核发现稿件身份、状态或目标合集变化");
        return fresh;
    }
    static int HeadPages(int oldCount,int growth)=>Math.Max(1,(growth+Math.Min(20,oldCount)+49)/50);
    static async Task<T> ReadForArchiveGuard<T>(Func<Task<T>> fetch){
        try{return await fetch().ConfigureAwait(false);}
        catch(Exception ex)when((ex is InvalidDataException or JsonException or KeyNotFoundException or FormatException)&&
            !NeedsLogin(ex)&&!RequiresPause(ex)&&!DailyQuotaReached(ex)){
            throw new ArchiveRefreshRequiredException(ex,"稿件或合集响应无法核实");
        }
    }

    // Read-only, before the first submission request. On one temporary
    // collection failure keep the upload in hand and rerun the account
    // and archive guards. A second failure goes through normal recovery.
    internal static async Task<NativeMembers> ReadUploadMembers(Func<Task<NativeMembers>> read,Func<Task> recheck){
        try{return await ReadForArchiveGuard(read).ConfigureAwait(false);}
        catch(ArchiveRefreshRequiredException ex)when(ex.InnerException is {} error&&
            CreatorReadRecovery.TemporaryCollection(error)&&
            CreatorReadRecovery.DirectoryFailure(error)?.Endpoint is "/x2/creative/web/season" or "/x2/creative/web/season/section"){
            await recheck().ConfigureAwait(false);
            return await ReadForArchiveGuard(read).ConfigureAwait(false);
        }
    }

    internal static async Task RecheckContinuousArchives(CreatorDirectory directory,
        Func<int,Task<string>> fetch,Func<NativePost,Task<NativeArchiveReadback>> read,Action guard,
        Store db,NativePost pending,CreatorQueueItem item){
        if(item.ContinuousReview is not {} run||run.Accepted==null||
           pending is not {Stage:"传输中",Aid:0,Bvid:""}||pending.Episode!=item.Episode||
           pending.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)!=item.Collection||
           pending.Title!=item.Title||pending.Sha256!=NativePartUpload.ReceiptDigest(item))
            throw new ArchiveRefreshRequiredException();
        long uid=pending.Uid;
        var accepted=run.Accepted.ToArray();
        void CheckClaim(){
            guard();
            if(!run.Grant.OwnsClaim(item)||!run.Grant.SameScope(db,uid,DateTimeOffset.UtcNow)||
               accepted.Length!=run.Grant.Accepted||accepted.Any(p=>p.Uid!=uid||!run.Grant.AcceptedHere(p)))
                throw new ArchiveRefreshRequiredException();
        }
        CheckClaim();
        var revisions=db.NativeReviews(uid).Where(r=>r.Collection==pending.Collection&&r.Episode==item.Episode).ToArray();
        var previous=db.PreviousForCleanup(uid);
        var protectedAids=revisions.Select(r=>r.Aid).Concat(previous.Where(p=>p.Collection==pending.Collection&&
            p.Episode==pending.Episode).Select(p=>p.Aid)).ToHashSet();
        if(item.Revision is {} prior&&!revisions.Contains(prior))throw new ArchiveRefreshRequiredException();
        // An unrelated episode can become public with a traffic notice while
        // this file is transferring. Limit this allowance to an exact local
        // receipt on the same authorized account. The affected episode keeps
        // its own review and its own restriction.
        var matched=new Dictionary<long,NativePost>();
        bool OtherReceipt(DirectoryVideo video){
            if(db.NativePosts(uid).Where(p=>p.Aid==video.Aid).Take(2).ToArray() is not [var known]||
               known.Uid!=uid||known.Bvid!=video.Bvid||known.Title!=video.Title||known.Title==item.Title||
               known.Collection==pending.Collection&&known.Episode==pending.Episode||
               !run.Grant.CoversEpisode(known.Collection,known.Episode)||known.Episode<=0||
               known.Stage is not ("已受理" or "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序"))return false;
            matched[video.Aid]=known;
            return true;
        }
        // An original edit enters -6 even though the previous representation
        // was a public video. Only a locally confirmed new CID explains this
        // reversal. Never borrow the current upload's own review or an AID
        // that was only accepted, whose identity changed, or whose CID is pending.
        var staged=new Dictionary<long,Store.ConfirmedTrafficPart>();
        bool OtherEdited(DirectoryVideo video){
            if(!OtherReceipt(video))return false;
            var known=matched[video.Aid];
            var reviews=db.NativeReviews(uid).Where(r=>r.Aid==video.Aid).ToDictionary(r=>r.Aid);
            if(!db.ConfirmedTrafficParts(uid,[known],reviews).TryGetValue(video.Aid,out var proof))return false;
            staged.Add(video.Aid,proof);
            return true;
        }
        var held=new Dictionary<long,NativeReview>();
        bool OtherStopped(DirectoryVideo prior){
            if(!OtherReceipt(prior))return false;
            var known=matched[prior.Aid];
            // A source-replacement hold belongs to one episode. For two
            // receipts in this collection, require both titles to confirm
            // the distinct episode numbers already checked by OtherReceipt.
            if(known.Collection==pending.Collection&&
               (ExistingOrder.Episode(known.Title)!=known.Episode||ExistingOrder.Episode(pending.Title)!=pending.Episode))
                return false;
            if(db.NativeReviews(uid).Where(r=>r.Aid==known.Aid).ToArray()
                    is not [{Action:NativeReview.SexualHold,PendingEdit:null} row]||
               row.Uid!=known.Uid||row.Collection!=known.Collection||row.Episode!=known.Episode||
               row.Title!=known.Title||row.Bvid!=known.Bvid||row.Reason!=prior.Reason||
               !row.SameHeldReturn(-2,"退回仅自见 · 稿件中发现问题。")||NativeTrafficEdit.StillProcessing(row.Reason))return false;
            held[known.Aid]=row;
            return true;
        }
        var labels=new PendingLabelEvidence(db,pending,item);
        var added=await RecheckArchiveHead(directory,fetch,guard,accepted,protectedAids,OtherReceipt,OtherEdited,OtherStopped,
            labels.Accept).ConfigureAwait(false);
        // ClaimPost moves the prior receipt to native_previous before transfer.
        // Compare older drafts outside the observed prefix by their exact BV.
        int checkedRows=HeadPages(directory.Videos.Length,added.Length)*50-added.Length;
        foreach(var old in directory.Videos.Skip(checkedRows).Where(v=>protectedAids.Contains(v.Aid))){
            if(previous.Where(p=>p.Aid==old.Aid&&p.Collection==pending.Collection&&p.Episode==item.Episode&&
               p.Bvid==old.Bvid&&p.Title==old.Title).ToArray() is not [var receipt])throw new ArchiveRefreshRequiredException();
            guard();
            var detail=await ReadForArchiveGuard(()=>read(receipt)).ConfigureAwait(false);
            string reason=ArchiveReason(detail.Status,detail.Explanation);
            // A list placeholder is insufficient proof. For a reviewed replacement
            // the exact prior owner decision must still cover every original CID.
            bool reviewed=item.Revision is {ManualSource:{} approval,BeforeRestart:{HeldSeriesSource:true} heldSource,
                    SeriesRound:{} round} correctedRow&&correctedRow.Aid==old.Aid&&correctedRow.Bvid==old.Bvid&&
                approval.Matches(correctedRow)&&run.Grant.IsEditUnavailable(correctedRow)&&
                detail.OwnerConfirmed&&!detail.ReviewPending&&detail.PartCids==round.Cids&&
                correctedRow.SameHeldReturn(old.State,old.Reason)&&heldSource.MatchesSourceDetail(detail.State,reason);
            if(item.Revision is {NewSplitSubmission:true} resubmitting&&resubmitting.Aid==old.Aid)
            {
                reviewed=run.Grant.SplitApproval(resubmitting)?.Matches(resubmitting,detail)==true&&
                    Store.AllowsSplitCorrection(resubmitting,old,detail);
                if(!reviewed){
                    db.ObserveChangedSplit(receipt,resubmitting,directory,detail);
                    throw new ArchiveRefreshRequiredException(context:"分 P 原稿状态发生变化，先保留本轮进度");
                }
            }
            else if(item.Revision is {ReviewedRestart:true} approved&&approved.Aid==old.Aid)
                reviewed=run.Grant.ReviewedDenialMatches(approved,detail)&&approved.SameHeldReturn(old.State,old.Reason);
            if(detail.Uid!=uid||detail.State==0&&detail.Pending||
               old.Aid!=detail.Aid||old.Bvid!=detail.Bvid||old.Title!=detail.Title||old.State!=detail.State||
               !reviewed&&!EquivalentArchiveReason(detail.State,old.Reason,reason))
                throw new ArchiveRefreshRequiredException();
        }
        CheckClaim();
        var current=db.NativePosts(uid);
        if(!current.Contains(pending)||!labels.Current()||matched.Values.Any(old=>!current.Any(p=>NativeAutoSlot.SameReceiptOrMembership(old,p))))
            throw new ArchiveRefreshRequiredException();
        if(held.Count!=0){
            var still=db.NativeReviews(uid);
            if(held.Values.Any(r=>!still.Contains(r)))
                throw new ArchiveRefreshRequiredException(context:"其他稿件的单集停投状态已变化");
        }
        if(staged.Count!=0){
            var reviews=db.NativeReviews(uid).Where(r=>staged.ContainsKey(r.Aid)).ToDictionary(r=>r.Aid);
            var still=db.ConfirmedTrafficParts(uid,staged.Values.Select(p=>p.Post),reviews);
            if(staged.Any(pair=>still.GetValueOrDefault(pair.Key)!=pair.Value))
                throw new ArchiveRefreshRequiredException(context:"其他修订稿件的换片回执已变化");
        }
        if(added.Length==0)return;
        foreach(var video in added){
            var receipt=accepted.Single(p=>p.Aid==video.Aid);
            if(receipt.Collection==pending.Collection&&receipt.Episode==pending.Episode||receipt.Title==item.Title||
               !run.Grant.CoversEpisode(receipt.Collection,receipt.Episode)||!current.Concat(previous).Any(p=>NativeAutoSlot.SameReceiptOrMembership(receipt,p)))
                throw new ArchiveRefreshRequiredException();
        }
        // Check the extra identities against the same aliases and episode
        // rules, retaining the original directory's age and memberships.
        var check=directory with{Videos=[..added,..directory.Videos],Pages=(added.Length+directory.Videos.Length+49)/50};
        if(item.Revision is {} revision)
            check=revision.Restricted?db.TrafficPreflight(revision,check,run.Grant):
                db.RevisionDirectory(uid,check,pending.Collection,revision);
        if(CreatorDirectoryPlan.Evaluate(check,item,aliases:NativeAlias.For(db,item.Collection,directory)).Action!="已匹配")
            throw new ArchiveRefreshRequiredException();
    }

    // This is a guard for a write against an existing verified directory. A
    // first page is never a replacement directory or proof that a post is gone.
    internal static async Task<DirectoryVideo[]> RecheckArchiveHead(CreatorDirectory directory,
        Func<int,Task<string>> fetch,Action guard,IReadOnlyCollection<NativePost> accepted,IReadOnlySet<long> protectedAids,
        Func<DirectoryVideo,bool>? otherReceipt=null,Func<DirectoryVideo,bool>? confirmedEdit=null,
        Func<DirectoryVideo,bool>? stoppedDetail=null,Func<DirectoryVideo,bool>? pendingLabel=null){
        if(!NativeRepairPlan.Complete(directory))throw new ArchiveRefreshRequiredException(context:"原目录已过期或不完整");
        var old=directory.Videos;
        var expected=old.ToDictionary(v=>v.Aid);
        var bvids=old.Select(v=>v.Bvid).ToHashSet(StringComparer.Ordinal);
        var receipts=new Dictionary<long,NativePost>();
        foreach(var p in accepted){
            if(p.Stage!="已受理"||p.Aid<=0||p.Bvid is not {Length:12}||!p.Bvid.StartsWith("BV",StringComparison.Ordinal)||
               !p.Bvid.All(char.IsAsciiLetterOrDigit)||string.IsNullOrWhiteSpace(p.Title)||!receipts.TryAdd(p.Aid,p)||
               expected.TryGetValue(p.Aid,out var prior)&&(prior.Bvid!=p.Bvid||prior.Title!=p.Title))
                throw new ArchiveRefreshRequiredException(context:"本轮受理回执有重复或身份不一致");
        }
        var seen=new HashSet<long>();
        var additions=new List<DirectoryVideo>();
        int pages=1,total=-1;
        for(int index=1;index<=pages;index++){
            ArchiveRefreshRequiredException Mismatch(string note)=>new(context:$"近期稿件第 {index} 页 · {note}");
            guard();
            var json=await ReadForArchiveGuard(()=>fetch(index)).ConfigureAwait(false);
            try{
                using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
                var body=doc.RootElement;
                if(N(body,"code")!=0||N(body,"total") is not long reported||reported<0||reported>10000)
                    throw Mismatch($"总数减少或响应异常，原有 {old.Length} 条");
                if(reported<old.Length)throw new ArchiveRefreshRequiredException(context:$"稿件总数减少，原有 {old.Length} 条"){CountDropped=index==1};
                if(index==1){
                    total=(int)reported;
                    int growth=total-old.Length;
                    // Leave enough old identities to check the boundary even
                    // when a burst of verified posts fills the first page.
                    if(growth>receipts.Count||growth>100)throw Mismatch($"增加 {growth} 条，本轮回执 {receipts.Count} 条");
                    pages=HeadPages(old.Length,growth);
                }
                var rows=Field(body,"rows");
                if(reported!=total||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=Math.Min(50,total-50*(index-1)))
                    throw Mismatch("分页总数变化或缺行");
                foreach(var row in rows.EnumerateArray()){
                    if(N(row,"aid") is not long aid||aid is <=0 or >9007199254740991||!seen.Add(aid)||
                       N(row,"state") is not long state||state is <int.MinValue or >int.MaxValue||
                       Field(row,"reason").ValueKind is not (JsonValueKind.String or JsonValueKind.Undefined))
                        throw Mismatch("稿件编号重复或状态字段无效");
                    var current=new DirectoryVideo(aid,S(row,"bvid"),S(row,"title"),(int)state,S(row,"reason"));
                    if(expected.TryGetValue(aid,out var previous)){
                        if(previous==current)continue;
                        if(previous.Bvid!=current.Bvid||previous.Title!=current.Title)
                            throw Mismatch($"稿件 {aid} 的 BV 号或标题变动");
                        // A detailed owner read may include the exact rejection
                        // while the list provides only its generic placeholder.
                        // Never change the hold, adopt the label or accept a new restriction.
                        if(!protectedAids.Contains(aid)&&previous.State==-2&&current.State==-2&&
                           current.Reason is "退回仅自见 · 稿件中发现问题。" or "退回仅自见 · 稿件中发现问题"&&
                           previous.Reason.StartsWith("已退回 · ",StringComparison.Ordinal)&&
                           NativeReview.SexualReason(previous.Reason)&&!NativeReview.SubmissionForbidden(previous.Reason)&&
                           stoppedDetail?.Invoke(previous)==true)continue;
                        if(protectedAids.Contains(aid)||!OrdinaryReviewProgress(previous,current,otherReceipt,confirmedEdit)&&
                           !(pendingLabel!=null&&PendingLabelOnly(previous,current)&&pendingLabel(current))){
                            var who=protectedAids.Contains(aid)?"本集原稿":"其他稿件";
                            var change=previous.State==current.State?$"状态 {current.State} 的说明有变动":
                                $"状态 {previous.State} → {current.State}";
                            var explanation=protectedAids.Contains(aid)?"":$" · {StatusKey(previous)} → {StatusKey(current)}";
                            throw Mismatch($"{who} {aid} · {change}{explanation}");
                        }
                    }else{
                        if(!receipts.TryGetValue(aid,out var receipt)||receipt.Bvid!=current.Bvid||receipt.Title!=current.Title||
                           protectedAids.Contains(aid)||!bvids.Add(current.Bvid)||!OrdinaryReviewProgress(null,current,otherReceipt))
                            throw Mismatch($"新增稿件 {aid} 与回执不符或状态异常");
                        additions.Add(current);
                    }
                }
            }catch(JsonException ex){throw new ArchiveRefreshRequiredException(ex,$"稿件第 {index} 页格式异常");}
        }
        // All growth must be explained by this run. Permit reordering inside
        // the observed prefix, never a missing old row filled by an extra AID.
        if(additions.Count!=total-old.Length||old.Take(seen.Count-additions.Count).Any(v=>!seen.Contains(v.Aid)))
            throw new ArchiveRefreshRequiredException(context:"近期稿件缺失或新增数量与回执不一致");
        guard();
        return additions.ToArray();
    }

    // The single-archive view can spell the same pending state differently
    // from the list. Match a complete plain label, never a substring of a
    // moderation notice or an account warning.
    static bool ReviewLabel(string value)=>value is
        "待审" or "待审核" or "待审核中" or "等待审核" or "等待审核中" or "排队审核中" or "审核排队中" or
        "审核中" or "审核处理中" or "审核进行中" or "正在审核" or "正在审核中" or "视频审核中" or
        "视频正在审核中" or "稿件审核中" or "稿件正在审核中" or "内容审核中" or "审核中，请耐心等待";
    internal static string StatusKey(DirectoryVideo row){
        var first=row.Reason.Split(" · ",2)[0].Trim().TrimEnd('。');
        return first switch{
            _ when row.State==-1&&PlainReviewText(row.Reason)&&!ReviewLabel(first)=>"审核中（标点差异）",
            _ when ReviewLabel(first)=>first+(row.Reason.Contains(" · ")?"（含说明）":""),
            "转码中" or "处理中" or "修改内容待审核…" or "修改内容待审核" or "退回仅自见" or
            "开放浏览" or "已开放浏览" or "稿件流量受到影响" or "稿件流量受影响"=>first+
                (row.Reason.Contains(" · ")?"（含说明）":""),
            ""=>"无说明",
            _ when NativeReview.PlatformHold(row.Reason)||NativeTrafficEdit.RestrictedReason(row.Reason)=>"其他状态文案（限制提示）",
            _ when row.Reason.Contains(" · ")=>"其他状态文案（含说明）",
            _ when first.Contains("审核")=>"其他状态文案（含审核字样）",
            _=>"其他状态文案"
        };
    }
    static bool OrdinaryReviewProgress(DirectoryVideo? before,DirectoryVideo now,Func<DirectoryVideo,bool>? otherReceipt,
        Func<DirectoryVideo,bool>? confirmedEdit=null){
        static int Step(DirectoryVideo video){
            string reason=video.Reason.Trim().TrimEnd('。');
            // Single-archive detail and list projections can differ by this
            // exact, empty moderation placeholder. Never trim a real reason.
            const string generic=" · 稿件中发现问题";
            if(video.State is -1 or -30 or -60 or -6 or 0&&reason.EndsWith(generic,StringComparison.Ordinal))
                reason=reason[..^generic.Length];
            return video.State switch{
                -60 when reason is "" or "转码中"=>1,
                -6 when reason is "" or "处理中"=>2,
                -30 when reason==""||ReviewLabel(reason)=>3,
                -1 when reason==""||ReviewLabel(reason)=>4,
                0 when reason is "" or "开放浏览" or "已开放浏览" or "公开" or "已公开"=>5,
                -2 when reason is "" or "退回" or "已退回" or "退回仅自见" or "稿件中发现问题" or
                    "退回仅自见 · 稿件中发现问题"=>5,
                _=>0
            };
        }
        static bool Traffic(DirectoryVideo row)=>row.State==0&&row.Reason.Trim().TrimEnd('。') is
            "稿件流量受影响" or "稿件流量受到影响" or "稿件流量受影响 · 稿件中发现问题" or "稿件流量受到影响 · 稿件中发现问题";
        static bool Revising(DirectoryVideo row)=>row.State==-6&&row.Reason.Trim().TrimEnd('。') is
            "修改内容待审核…" or "修改内容待审核" or "修改内容待审核… · 稿件中发现问题" or "修改内容待审核 · 稿件中发现问题";
        if(before!=null&&(Traffic(before)||Revising(before)||before.State==0&&Step(before)==5&&Revising(now))){
            // Limit this exception to a different verified original edit and
            // explicit, uncomplicated review labels. A state code alone is not proof.
            bool ordinary=Revising(now)||Traffic(now)||now.State is -60 or -6 or -30 or -1 or 0&&Step(now)>0;
            return ordinary&&confirmedEdit?.Invoke(now)==true;
        }
        if(Traffic(now))
            return (before==null||before.State!=-2&&Step(before)>0)&&otherReceipt?.Invoke(now)==true;
        int next=Step(now);
        if(before==null)return next>0;
        int start=Step(before);
        // The creator list can report review before transcoding (#6346).
        // Only a separate receipted post with unchanged identity may do so.
        if(start==3&&next==1)return otherReceipt?.Invoke(now)==true;
        // A detail read can omit the generic explanation supplied by the
        // list. Keep the allowlist on BOTH sides and never exchange 0 and -2.
        return start>0&&(start<next||start==next&&before.State==now.State);
    }
}
