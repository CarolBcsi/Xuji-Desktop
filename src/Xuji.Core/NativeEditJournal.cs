using System.Text.Json;

namespace Xuji.Core;

// Queue activity is an observation of this desktop instance. Never persist it
// as a response from the publisher or reconstruct it from a file or title.
internal readonly record struct NativeEditLive(string? Phase,bool Denied,bool Ready,bool Paused,bool Deferred,
    int? EditSequence=null);
internal sealed record NativeEditStatus(long Aid,string Bvid,long CollectionId,int Episode,string State,string Reason,
    string OriginalStatus,string Revision,string? SubmittedRevision,bool Historical,bool Active,bool Executable,string ExecutionReason,
    long? BeforeCid,long? ExpectedCid,long? ConfirmedCid,DateTimeOffset? RegisteredAt,
    bool? AcceptanceRecorded,DateTimeOffset? ConfirmedAt,DateTimeOffset? RecheckAt,DateTimeOffset? CheckedAt,
    int? EditSequence=null){
    // Distinct from Historical, which means an archived edit rather than
    // the currently displayed state of an AID.
    public bool ManualOrigin {get;init;}
    public bool Repost {get;init;}
    public long? ReplacementAid {get;init;}
    public string? ReplacementBvid {get;init;}
}
internal sealed record NativeEditJournal(NativeEditStatus[] Rows,int UnverifiedRecords);

public sealed partial class Store {
    sealed record EditProof(NativeReview Review,NativeEditReceipt Receipt,string? Prior,DateTimeOffset Verified);
    static bool EditIdentity(NativeReview r,NativePost p)=>r.Uid==p.Uid&&r.Collection==p.Collection&&
        r.Episode==p.Episode&&r.Aid==p.Aid&&r.Bvid==p.Bvid&&r.Title==p.Title;
    static bool EditKey(NativeReview r,long uid)=>r.Uid==uid&&uid>0&&r.Aid>0&&r.Collection>0&&r.Episode>0&&
        r.Bvid is {Length:12}&&r.Bvid.StartsWith("BV",StringComparison.Ordinal)&&r.Bvid.All(char.IsAsciiLetterOrDigit)&&
        !string.IsNullOrWhiteSpace(r.Title)&&r.Action!=null&&r.Reason!=null&&r.Output!=null&&r.Digest!=null;
    static bool CredibleReceipt(NativeReview r,NativeEditReceipt edit,DateTimeOffset at){
        var prior=edit.BeforeCid??r.Edit?.BeforeCid;
        return edit.Cid>0&&prior is not <=0&&prior!=edit.Cid&&edit.Sent!=default&&edit.Sent<=at&&
            (r.Edit==null||r.Edit.FirstDigest!=null&&r.Edit.Matches(r)&&r.Edit.BeforeCid==prior&&r.Edit.Started<=edit.Sent)&&
            ValidRevisionDigest(r.Digest)&&ValidRevisionDigest(r.Input?.Digest)&&VerifiedEditParts(r,edit,out _);
    }
    // Only MatchOriginalEdit inserts a history row, after an independent
    // read of the matching owner, AID, BV, title and ordered replacement CIDs.
    // Do not use a journal event, elapsed time, or CID magnitude as evidence.
    List<EditProof> EditProofs(long uid,long? aid,long? collection,DateTimeOffset now,ref int invalid){
        var rows=new List<EditProof>();
        if(!MigrationTable("native_edit_history"))return rows;
        // Expose the (uid,aid) primary-key prefix to SQLite. Keep zero as
        // the old wildcard and rowid order as the tie-breaker across edits.
        const string select="SELECT aid,cid,season,ep,prior,record,at FROM native_edit_history WHERE uid=$0";
        const string order=" ORDER BY rowid DESC";
        using var query=(aid??0,collection??0) switch{
            (0,0)=>Cmd(select+order,uid),
            (0,var c)=>Cmd(select+" AND season=$1"+order,uid,c),
            (var a,0)=>Cmd(select+" AND aid=$1"+order,uid,a),
            (var a,var c)=>Cmd(select+" AND aid=$1 AND season=$2"+order,uid,a,c)
        };
        using var results=query.ExecuteReader();
        while(results.Read()){
            try{
                if(Enumerable.Range(0,7).Any(results.IsDBNull)||
                    !DateTimeOffset.TryParse(results.GetString(6),out var at)||at>now||
                    !ValidRevisionDigest(results.GetString(4))||
                    JsonSerializer.Deserialize<NativeReview>(results.GetString(5)) is not {PendingEdit:{} receipt} r||
                    !EditKey(r,uid)||r.Aid!=results.GetInt64(0)||receipt.Cid!=results.GetInt64(1)||
                    r.Collection!=results.GetInt64(2)||r.Episode!=results.GetInt32(3)||!CredibleReceipt(r,receipt,at)){
                    invalid++;continue;
                }
                rows.Add(new(r,receipt,results.GetString(4),at));
            }catch(Exception ex)when(ex is JsonException or InvalidCastException or OverflowException or FormatException){
                invalid++;
            }
        }
        return rows;
    }

    // Bounded projections are built from one SQLite snapshot. Guard optional
    // tables on older installations. The read transaction never commits a
    // schema, updates an observation, re-schedules an upload or calls a site.
    internal NativeEditJournal ReadEditJournal(long uid,long? aid,long? collection,CreatorDirectory? currentDirectory,
        Func<NativeReview,NativeEditLive> live,DateTimeOffset now){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        if(currentDirectory!=null&&(currentDirectory.Captured>now||currentDirectory.Captured<now.AddMinutes(-40)||
            !NativeRepairPlan.Complete(currentDirectory)))currentDirectory=null;
        Exec("BEGIN");
        try{
            int invalid=0;
            bool Wanted(long a,long c)=>(aid==null||aid==a)&&(collection==null||collection==c);
            var posts=(MigrationTable("native_posts")?NativePosts(uid):[]).Where(p=>p.Aid>0&&Wanted(p.Aid,p.Collection)).ToLookup(p=>p.Aid);
            var old=PreviousForCleanup(uid).Where(p=>Wanted(p.Aid,p.Collection)).ToLookup(p=>p.Aid);
            var history=EditProofs(uid,aid,collection,now,ref invalid);
            foreach(var h in HistoricalEdits(uid,true).Where(x=>Wanted(x.Target.Original.Aid,x.Target.Collection))){
                if(h.ConfirmedAt is not {} at||at>now||!CredibleReceipt(h.Review,h.Receipt,at)){invalid++;continue;}
                history.Add(new(h.Review,h.Receipt,null,at));
            }
            var latest=history.ToLookup(h=>h.Review.Aid);
            var used=new HashSet<EditProof>();
            var rows=new List<NativeEditStatus>();
            var owners=Shows().Where(s=>s.Season!="").ToLookup(s=>s.Season);
            var removed=(MigrationTable("manual_upload_queue")?ManualUploadQueue(uid):[])
                .Where(p=>p.Removed).Select(p=>(p.Collection,p.Episode)).ToHashSet();
            var paused=(MigrationTable("scope_pauses")?Pauses():[]).Where(p=>p.Paused).ToArray();
            var blocks=(MigrationTable("review_blocks")?ReviewBlocks():[]).ToLookup(b=>b.Show);
            var series=(MigrationTable("native_series_holds")?NativeSeriesHolds(uid):[])
                .Select(h=>(h.Show,h.Collection)).ToHashSet();
            var protectedAids=ProtectedForCleanup(uid);
            // PostingHoldActive also includes the user's upload pause. It
            // must not be presented as a platform quota or frequency limit.
            var quota=UploadQuotaUntil(uid,now)!=null||SubmissionFrequencyUntil(uid,now)!=null||PreuploadUntil(uid,now)!=null;
            bool uploadPaused=paused.Any(p=>p.Scope=="upload");
            var reviews=MigrationTable("native_reviews")?NativeReviews(uid):[];
            var reservations=PendingHistoricalEdits(uid);
            var reposts=PendingHistoricalReposts(uid).Concat(HistoricalReposts(uid,true)).ToArray();
            var reviewed=reviews.Select(r=>r.Aid).ToHashSet();
            var reposted=reposts.Select(r=>r.Aid).ToHashSet();
            var reserved=reservations.Select(r=>r.Target.Original.Aid)
                .Concat(reposts.Select(r=>r.Target.Original.Aid)).ToHashSet();
            EditDirectoryIndex? lookup=null;
            EditDirectoryIndex Index()=>lookup??=new(currentDirectory!);
            string ManualStatus(NativeRepairItem target,string? submittedTitle=null){
                if(currentDirectory==null)return "unverified";
                var video=target.Original;
                return Index().Status(video.Aid,video.Bvid,video.Title,submittedTitle);
            }
            foreach(var h in reservations.Where(x=>Wanted(x.Target.Original.Aid,x.Target.Collection))){
                var r=h.Review;
                if(!EditKey(r,uid)||!CredibleReceipt(r,h.Receipt,now)||posts[r.Aid].Any()||old[r.Aid].Any()||
                    reviewed.Contains(r.Aid)){invalid++;continue;}
                var obs=live(r);
                string status=ManualStatus(h.Target,h.SubmittedTitle);
                var result=EditState(r,obs,null,status,true,false,false,true);
                rows.Add(EditProjection(r,result.State,result.Reason,status,null,h.Receipt,false,
                    obs.Phase!=null,"先回读同稿新 CID，不重复提交。") with{ManualOrigin=true});
            }
            foreach(var h in reposts.Where(x=>Wanted(x.Target.Original.Aid,x.Target.Collection)||
                x.Aid>0&&Wanted(x.Aid,x.Target.Collection))){
                var r=h.Target.InspectionKeys().Review;
                if(!EditKey(r,uid)||h.Sent>now||h.ConfirmedAt>now){invalid++;continue;}
                bool confirmed=h.ConfirmedAt!=null;
                string state=confirmed?"confirmed":h.Accepted?"accepted":"unconfirmed";
                string reason=confirmed?"已核实短版补档的新稿和目标 CID，保留原稿。":
                    h.Accepted?"短版另投已受理，等待独立核实新稿的 CID。":"短版另投已登记发送，尚未确认受理。";
                rows.Add(EditProjection(r,state,reason,ManualStatus(h.Target),null,null,confirmed,false,
                    confirmed?"已另投，不再使用该历史原稿。":"先回读新稿 CID，不重复提交。") with{
                    ManualOrigin=true,Repost=true,ReplacementAid=h.Aid>0?h.Aid:null,ReplacementBvid=h.Aid>0?h.Bvid:null,
                    SubmittedRevision="short_repair",BeforeCid=h.BeforeCid,ExpectedCid=h.Cid,RegisteredAt=h.Sent,
                    AcceptanceRecorded=h.Accepted,ConfirmedAt=h.ConfirmedAt,ConfirmedCid=confirmed?h.Cid:null});
            }
            // Surface the existing, account-scoped repair index only. Do
            // not read account reports, scan media or infer a prior hash.
            if(currentDirectory!=null&&CurrentPublicIndex() is {} index&&index.Uid==uid&&
               index.Directory.Captured==currentDirectory.Captured){
                foreach(var t in index.Repairs.Values){
                    if(!t.CanInspect||t.Uid!=uid||!Wanted(t.Original.Aid,t.Collection)||
                        !Index().Contains(t.Original)||posts[t.Original.Aid].Any()||
                        old[t.Original.Aid].Any()||reviewed.Contains(t.Original.Aid)||reserved.Contains(t.Original.Aid))continue;
                    var r=t.InspectionKeys().Review;
                    if(!EditKey(r,uid)){invalid++;continue;}
                    var obs=live(r);
                    var check=HistoricalEvidence(t);
                    bool manual=protectedAids.Contains(r.Aid)||removed.Contains((r.Collection.ToString(),r.Episode))||
                        paused.Any(p=>p.Scope=="show"&&p.Key==t.ShowId);
                    bool blocked=series.Contains((t.ShowId,t.Collection))||
                        blocks[t.ShowId].Any(b=>b.Episode==0||b.Episode==t.Episode);
                    bool ready=PromoteRepair(BoundRepair(t)).Ready;
                    var (state,reason)=ManualEditState(r,check,ready?obs:default,manual,blocked,now);
                    if(!ready&&state=="deferred"&&(check==null||check.Due(now)))
                        reason="历史稿仅可定点核对，尚未获得修订依据。";
                    bool bound=owners[t.Collection.ToString()].Take(2).ToArray() is
                        [{Tracking:true,Download:true,Upload:true} owner]&&owner.Id==t.ShowId&&BangumiFor(t.ShowId)==t.Subject;
                    string execution=state!="queued"?reason:!bound?"缺少唯一的历史原稿绑定或投稿授权。":
                        quota?"账号投稿额度或频率限制尚未解除。":
                        obs.Paused||uploadPaused?"自动投稿尚未启动或已暂停。":
                        obs.Deferred?"本集正在暂缓，等待下一次定点核验。":"";
                    rows.Add(EditProjection(r,state,reason,"matched",null,null,false,ready&&obs.Phase!=null,execution)
                        with{ManualOrigin=true,Repost=check?.Code=="repost_allowed",
                            BeforeCid=check?.Cid>0?check.Cid:null,CheckedAt=check?.Observed,
                            EditSequence=state=="queued"&&check?.Code!="repost_allowed"&&obs.EditSequence>0?obs.EditSequence:null});
                }
            }
            foreach(var r in reviews){
                if(!Wanted(r.Aid,r.Collection))continue;
                if(!EditKey(r,uid)){invalid++;continue;}
                var post=posts[r.Aid].Take(2).ToArray() is [var candidate]&&EditIdentity(r,candidate)?candidate:null;
                var existing=latest[r.Aid].FirstOrDefault();
                if(post==null&&old[r.Aid].Any(p=>EditIdentity(r,p)))continue;
                var obs=post==null?default:live(r);
                bool trafficOk=r.Edit==null||r.Edit.FirstDigest!=null&&r.Edit.Matches(r)&&r.Edit.Started<=now&&
                    !(r.Edit.Checked>now||r.Edit.Accepted>now||r.Edit.Checked<r.Edit.Started||r.Edit.Accepted<r.Edit.Started);
                var proof=existing!=null&&post!=null&&EditIdentity(existing.Review with{Title=existing.Review.SubmittedTitle},post)&&r.PendingEdit==null&&obs.Phase==null&&
                    (r.Edit is {} change&&trafficOk&&existing.Review.Restricted&&existing.Review.Edit!=null&&
                        change.FirstDigest==existing.Review.Digest&&change.BeforeCid==existing.Review.Edit.BeforeCid&&
                        change.Accepted==existing.Receipt.Sent&&existing.Prior==post.Sha256||
                     r.Edit==null&&!existing.Review.Restricted&&post.Sha256==existing.Review.Digest&&!r.CanEdit)
                    ?existing:null;
                bool forbidden=NativeReview.SubmissionForbidden(r.Reason);
                bool hold=r.Action is NativeReview.Stop or NativeReview.SexualHold;
                if(r.PendingEdit==null&&proof==null&&r.Edit==null&&!r.CanEdit&&obs.Phase==null&&
                    !forbidden&&!hold&&r.Action!="编辑已受理"&&(aid==null||reposted.Contains(r.Aid)))continue;
                if(proof!=null)used.Add(proof);
                var owner=owners[r.Collection.ToString()].Take(2).ToArray() is [var show]?show:null;
                bool manual=removed.Contains((r.Collection.ToString(),r.Episode))||protectedAids.Contains(r.Aid)||
                    owner is not null&&(!owner.Upload||paused.Any(p=>p.Scope=="show"&&p.Key==owner.Id));
                bool blocked=owner!=null&&(series.Contains((owner.Id,r.Collection))||
                    blocks[owner.Id].Any(b=>b.Episode==0||b.Episode==r.Episode));
                string original=post==null?"unverified":currentDirectory==null||currentDirectory.Captured<post.Updated?
                    r.Reason==NativeReview.ConfirmedRemoval?"removed":"unverified":Index().OriginalStatus(r);
                bool identity=post!=null&&trafficOk&&ValidRevisionDigest(post.Sha256);
                var receipt=r.PendingEdit;
                bool validPending=receipt!=null&&identity&&CredibleReceipt(r,receipt,now);
                if(receipt!=null&&!validPending)invalid++;
                // Stop closes the ordinary edit chain. Only a persisted,
                // same-receipt proposal can still be pending a multipart check.
                bool pendingSplit=post!=null&&r.AutoSplit is {} choice&&owner?.Id==choice.Show&&
                    FallbackReceipt(r,post,choice);
                var outcome=EditState(r,obs,proof,original,identity,manual,blocked,validPending,pendingSplit);
                string reason=ExecutionBlock(r,obs,post,original,currentDirectory,identity,manual,blocked,owner,
                    quota,uploadPaused,outcome.State,pendingSplit);
                rows.Add(EditProjection(r,outcome.State,outcome.Reason,original,proof,validPending?receipt:null,
                    false,obs.Phase!=null&&identity,reason) with{ManualOrigin=proof is {Prior:null},
                        EditSequence=outcome.State=="queued"&&obs.EditSequence>0?obs.EditSequence:null});
            }
            foreach(var proof in history.Where(p=>!used.Contains(p))){
                var r=proof.Review;
                var anchors=posts[r.Aid].Concat(old[r.Aid]).ToArray();
                if(anchors.Length>0&&(anchors is not [var anchor]||!EditIdentity(r with{Title=r.SubmittedTitle},anchor))){
                    invalid++;continue;
                }
                rows.Add(EditProjection(r,"confirmed","历史回执已核实同稿新 CID，不代表当前审核状态。",
                    "historical",proof,null,true,false,"历史记录不参与再次投稿。") with{ManualOrigin=proof.Prior==null});
            }
            return new(rows.OrderByDescending(r=>r.Active).ThenBy(r=>r.Historical)
                .ThenByDescending(r=>r.ConfirmedAt??r.RegisteredAt).ThenBy(r=>r.CollectionId)
                .ThenBy(r=>r.Episode).ThenBy(r=>r.Aid).ToArray(),invalid);
        }finally{Exec("ROLLBACK");}
    }

    static (string State,string Reason) ManualEditState(NativeReview r,HistoricalRepairEvidence? check,NativeEditLive live,
        bool manual,bool blocked,DateTimeOffset now){
        if(live.Phase!=null){
            var result=EditState(r,live,null,"matched",true,false,false,false);
            return check?.Code=="repost_allowed"?(result.State,"正在按独立短版补档流程另投，保留原稿。"):result;
        }
        if(check is {Prohibited:true})return (check.Code switch{
            "sexual_hold"=>"review_hold","publication_restricted"=>"permission_restricted",_=>"rights_restricted"
        },check.Display.Message);
        if(blocked)return ("review_hold","本集或整部已因审核结果停投。");
        if(manual)return ("user_hold","已手动移出、暂停或指定保留原稿。");
        if(check==null||check.Due(now))return ("deferred","历史原稿待定点核对，尚无有效编辑依据。");
        if(check.Code is "edit_denied" or "edit_disabled")return ("unavailable","平台明确不可编辑，保留原稿并核对补档条件。");
        if(check.Code=="repost_allowed"&&check.Cid>0)return live.Ready?
            ("queued","短版补档已进入独立另投队列。"):("deferred","已核实另投条件，等待短版成片和队列条件。");
        if(check.Code!="edit_attempt"||check.Cid<=0)return ("deferred",check.Display.Message);
        if(check.ReturnProof!=null)return live.Ready?
            ("queued",HistoricalReturnProof.Summary+"短版已排队。"):("deferred",HistoricalReturnProof.Summary+"等待短版成片和队列条件。");
        if(r.Restricted)return live.Ready?("queued","第一档加长已进入历史原稿编辑队列。"):
            ("deferred","已核实原稿，等待第一档加长成片和队列条件。");
        return live.Ready?("queued","短版已进入历史原稿编辑队列。"):("deferred","已核实原稿，等待短版成片和队列条件。");
    }

    // Only used after Complete checks uniqueness of both AID and BV, and
    // that every member belongs to the video set. Never cache across reads.
    sealed class EditDirectoryIndex(CreatorDirectory data){
        readonly Dictionary<long,DirectoryVideo> byAid=data.Videos.ToDictionary(v=>v.Aid);
        HashSet<string>? bvids,titles;
        internal bool Contains(DirectoryVideo row)=>byAid.GetValueOrDefault(row.Aid)==row;
        internal string Status(long aid,string bvid,string title,string? submitted){
            if(byAid.TryGetValue(aid,out var video))
                return video.Bvid==bvid&&(video.Title==title||video.Title==submitted)?"matched":"conflict";
            bvids??=data.Videos.Select(v=>v.Bvid).ToHashSet(StringComparer.Ordinal);
            return bvids.Contains(bvid)?"conflict":"missing";
        }
        internal string OriginalStatus(NativeReview row){
            var status=Status(row.Aid,row.Bvid,row.Title,row.PendingEdit==null?null:row.SubmittedTitle);
            if(status!="missing")return status;
            titles??=data.Videos.Select(v=>v.Title).ToHashSet(StringComparer.Ordinal);
            if(titles.Contains(row.Title))return "conflict";
            return row.Reason==NativeReview.ConfirmedRemoval?"removed":"missing";
        }
    }

    static (string State,string Reason) EditState(NativeReview r,NativeEditLive live,EditProof? proof,
        string original,bool identity,bool manual,bool blocked,bool validPending,bool pendingSplit=false){
        if(!identity||r.PendingEdit!=null&&!validPending)return ("unknown","原稿凭据缺失或回执身份不一致。");
        if(live.Phase is "checking")return ("checking","本机正在核对原稿与编辑条件。");
        if(live.Phase is "transmitting")return ("transmitting","正在传输原稿修订视频。");
        if(live.Phase is "waitingCommit")return ("waiting_commit","视频已传完，正在等待提交前核对。");
        if(live.Phase is "submitting")return ("submitting","原稿编辑正在提交，尚无受理结论。");
        if(r.PendingEdit is {} pending)return pending.Accepted?
            ("accepted","平台已受理，尚未核实同稿新 CID。"):
            ("unconfirmed","已登记发送，平台是否受理尚未确认。");
        if(NativeReview.RightsComplaint(r.Reason)||r.Reason.Contains("版权")||r.Reason.Contains("侵权"))
            return ("rights_restricted","原稿涉及权利投诉或版权限制。");
        if(NativeReview.SubmissionForbidden(r.Reason))return ("permission_restricted","原稿存在明确投稿限制或权限阻断。");
        if(blocked||r.Action==NativeReview.SexualHold||r.Action==NativeReview.Stop&&!pendingSplit)
            return ("review_hold","本集或整部已因审核结果停投。");
        if(manual)return ("user_hold","已手动移出、暂停、保留或关闭投稿。");
        if(r.NewSplitSubmission)return ("deferred","分 P 退回走新稿，保留原稿和已受理的分段，不执行编辑。");
        if(original is "missing" or "removed")return ("original_missing",original=="removed"?
            "原稿已有明确移除凭据，单独核对补档条件。":"完整目录未见原稿，未取得明确移除凭据。");
        if(original=="conflict")return ("unknown","目录中的稿件身份不一致。");
        if(r.Edit is {Phase:NativeTrafficEdit.Restored,Checked:{} checkedAt,Accepted:{} accepted}&&
            checkedAt>=accepted+NativeTrafficEdit.Delay&&r is {Passed:true,Action:NativeReview.Public})
            return ("restored","流量复查记录已确认恢复正常。");
        if(r.Edit is {Phase:NativeTrafficEdit.Waiting,Accepted:not null})
            return ("traffic_recheck","已登记流量复查，需等待独立核验。");
        if(live.Denied||r.Edit is {Phase:NativeTrafficEdit.Alternate,Checked:not null,Accepted:null})
            return ("unavailable","平台明确不可编辑，按原审核记录核对另投条件。");
        if(pendingSplit)return ("deferred","普通修订已用尽，本集待转分 P，需核对原片和投稿权限。");
        if(r.Edit is {Phase:NativeTrafficEdit.Alternate,Checked:not null,Accepted:not null})
            return ("traffic_alternate","到期复查仍限流，需核对第二档关联投稿。");
        if(r.Edit is {Phase:NativeTrafficEdit.Held})return ("deferred","传输前核验暂缓，保留原稿及成片。");
        if(r.Edit is {Phase:NativeTrafficEdit.OriginalOnly})return ("deferred",r.Edit.Label);
        if(proof!=null)return ("confirmed","已核实同稿新 CID，审核及流量另计。");
        if(r.Edit!=null)return ("unknown","缺少可核对的编辑回执。");
        if(r.CanEdit&&r.Output.Length==0)return ("waiting_render","已登记修订，等待本集成片。");
        if(r.CanEdit&&live.Ready)return ("queued","当前上传队列有对应的修订成片。");
        if(r.CanEdit)return ("deferred","修订尚未进入可执行上传顺序。");
        return ("unknown","没有可确认的编辑证据。");
    }

    static string ExecutionBlock(NativeReview row,NativeEditLive live,NativePost? post,string original,
        CreatorDirectory? directory,bool identity,bool manual,bool blocked,ShowRow? owner,bool quota,bool paused,string state,
        bool pendingSplit){
        if(!identity||post==null)return "缺少一致的原稿凭据。";
        if(live.Phase!=null)return "本次编辑正在进行，不重复提交。";
        if(row.PendingEdit!=null)return "先回读同稿新 CID，不重复提交。";
        if(NativeReview.SubmissionForbidden(row.Reason)||state is "rights_restricted" or "permission_restricted")
            return "权利或投稿权限受限。";
        if(blocked||manual||row.Action==NativeReview.SexualHold||row.Action==NativeReview.Stop&&!pendingSplit)
            return "当前集或整部暂停投稿。";
        if(row.NewSplitSubmission)return "本轮走分 P 新稿，原稿不进入编辑队列。";
        if(!row.CanEdit&&!pendingSplit)return state=="traffic_recheck"?"等待流量复查。":"当前没有可提交的修订。";
        if(original is not ("matched" or "removed")||directory==null)return "目录或原稿身份尚未核实。";
        if(owner is not {Tracking:true,Download:true,Upload:true})return "缺少唯一的启用绑定或投稿授权。";
        if(quota)return "账号投稿额度或频率限制尚未解除。";
        if(pendingSplit&&state=="unavailable")return "原稿不可编辑，须另行核实本集分 P 投稿条件。";
        if(paused||live.Paused)return "自动投稿尚未启动或已暂停。";
        if(live.Deferred)return "本集正在暂缓，等待下一次定点核验。";
        if(pendingSplit)return "本集待转分 P，核对原片和投稿权限后重新排片。";
        if(row.Output.Length==0)return "修订尚未出片。";
        if(!ValidRevisionDigest(row.Digest)||!ValidRevisionDigest(row.Input?.Digest))return "缺少原片或修订成片指纹。";
        if(!live.Ready||!AutomaticReview(row,directory))return "本次可执行顺序未匹配同一原稿和修订。";
        return "";
    }

    static NativeEditStatus EditProjection(NativeReview row,string state,string reason,string original,
        EditProof? proof,NativeEditReceipt? pending,bool historical,bool active,string blocked){
        var receipt=proof?.Receipt??pending;
        var edit=historical?null:row.Edit;
        static string Revision(NativeReview review)=>review.Action switch{
            NativeReview.Repair=>"short_repair",NativeReview.First=>"first_extension",
            NativeReview.Second=>"second_extension",NativeReview.ReplacedAction when review.Split!=null=>"split",
            NativeReview.ReplacedAction=>"source_replaced",_=>"none"
        };
        return new(row.Aid,row.Bvid,row.Collection,row.Episode,state,reason,original,Revision(row),
            receipt==null?null:Revision(proof?.Review??row),historical,active,
            blocked=="",blocked==""?"已在可执行队列，提交前仍须核对权限和成片。":blocked,
            receipt?.BeforeCid??proof?.Review.Edit?.BeforeCid??(state=="unknown"?null:edit?.BeforeCid),
            receipt?.Cid,proof?.Receipt.Cid,receipt?.Sent,receipt?.Accepted,proof?.Verified,
            state=="traffic_recheck"?edit?.Accepted+NativeTrafficEdit.Delay:null,state=="unknown"?null:edit?.Checked);
    }
}
