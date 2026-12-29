using System.IO;
using System.Net.Http;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    DateTimeOffset? trafficReadAt;
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> trafficProbeAfter=new();
    internal static bool TrafficProbeDue(NativePost post,NativeReview? row,DateTimeOffset now,DateTimeOffset after){
        if(row is not {Restricted:true,PendingEdit:null,Edit:{Phase:NativeTrafficEdit.Waiting,Accepted:{} sent} edit}||
           !edit.Matches(row)||post.Stage!="已公开入集并核序"||post.Uid!=row.Uid||post.Aid!=row.Aid||
           post.Bvid!=row.Bvid||post.Title!=row.Title||post.Collection!=row.Collection||post.Episode!=row.Episode||
           NativeTrafficEdit.RestrictedReason(row.Reason)&&!NativeReview.TrafficAffected(0,row.Reason))return false;
        return now>=sent.AddMinutes(2)&&now>=after;
    }
    internal static DateTimeOffset NextTrafficProbe(DateTimeOffset? accepted,DateTimeOffset now){
        var limit=accepted+NativeTrafficEdit.Delay;
        var next=now.AddMinutes(5);
        return limit is {} due&&due>now&&due<next?due:next;
    }

    void ApplyFocusedTraffic(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,NativeDirectoryPrefetch batch){
        if(batch.TrafficDetails.Count==0||active.Directory is not {} directory||grant!=cleanupGrant)return;
        using var db=new Store(RuntimePaths.Database);
        bool changed=false;
        foreach(var row in db.NativeReviews(user.Uid).Where(r=>batch.TrafficDetails.ContainsKey(r.Aid)&&
            r.PendingEdit==null&&r.Restricted&&r.Edit?.Phase==NativeTrafficEdit.Waiting&&grant.HasCollection(r.Collection))){
            var next=db.CheckFocusedTraffic(active,row,directory,batch);
            var key=(user.Uid,row.Aid);
            if(next.Edit?.Monitoring==true)trafficProbeAfter[key]=NextTrafficProbe(next.Edit.Accepted,DateTimeOffset.UtcNow);
            else trafficProbeAfter.Remove(key);
            if(next==row)continue;
            changed=true;
            if(next.Edit?.Phase==NativeTrafficEdit.Alternate)fullReadRequired=true;
            result.Text=$"{row.Title} · {CreatorLabels.Review(next)} · {row.Bvid}";
        }
        if(changed)UpdateReviews(db,user.Uid);
    }
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> trafficDeferred=new();

    void TrafficNotice(string message){
        autoState="waiting";
        status.Text=reviewNote.Text=automaticHint.Text=result.Text=message;
    }
    static bool ReadTrouble(Exception error)=>!NativeCreator.RequiresPause(error)&&!NativeCreator.NeedsLogin(error)&&
        error is HttpRequestException or TimeoutException or InvalidDataException or TaskCanceledException or System.Text.Json.JsonException;
    async Task ObserveTraffic(NativeCreator active,NativeIdentity user,CreatorDirectory directory,NativeAutoSlot permit,CancellationToken ct){
        if(permit!=cleanupGrant||!permit.Continuous)return;
        using var db=new Store(RuntimePaths.Database);
        trafficReadAt=null;
        void Schedule(DateTimeOffset time){
            if(trafficReadAt==null||time<trafficReadAt)trafficReadAt=time;
        }
        var posts=db.NativePosts(user.Uid);
        int read=0;
        foreach(var row in db.NativeReviews(user.Uid).Where(x=>x.Edit?.Phase is NativeTrafficEdit.Editing or NativeTrafficEdit.Waiting)
            .OrderBy(x=>trafficProbeAfter.GetValueOrDefault((x.Uid,x.Aid))).ThenBy(x=>x.Edit!.Started)){
            if(!permit.HasCollection(row.Collection)||!row.Restricted||row.PendingEdit!=null)continue;
            var post=posts.SingleOrDefault(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title&&
                p.Collection==row.Collection&&p.Episode==row.Episode);
            if(post==null)continue;
            var edit=row.Edit!;
            var due=edit.Accepted+NativeTrafficEdit.Delay??edit.Started.AddMinutes(5);
            var now=DateTimeOffset.UtcNow;
            bool returned=Store.TrafficReturnCandidate(row,directory,now);
            if(!returned&&directory.Captured<due){Schedule(due);continue;}
            if(!returned&&!Store.TrafficDirectoryMatches(row,directory,now,true)){
                Schedule(now.AddMinutes(5));continue;
            }
            var key=(user.Uid,row.Aid);
            if(read>=4||!returned&&trafficProbeAfter.GetValueOrDefault(key)>now){
                Schedule(now.AddSeconds(30));continue;
            }
            read++;
            trafficProbeAfter[key]=NextTrafficProbe(edit.Accepted,now);
            try{
                var detail=await active.ReadOwnArchiveAsync(post,ct);
                ct.ThrowIfCancellationRequested();
                if(closed||active!=client||active.Account!=user||active.Directory!=directory||
                   slot!=permit||!permit.SameScope(db,user.Uid,DateTimeOffset.UtcNow))return;
                var next=db.CheckTrafficEdit(row,directory,detail);
                if(next.Edit?.Monitoring==true)Schedule(next.Edit.Accepted is {} stamp&&stamp+NativeTrafficEdit.Delay>directory.Captured?
                    stamp+NativeTrafficEdit.Delay:DateTimeOffset.UtcNow.AddMinutes(5));
                if(next!=row){
                    if(next.Edit?.Monitoring!=true)trafficProbeAfter.Remove(key);
                    if(next.Edit?.Phase==NativeTrafficEdit.Alternate)fullReadRequired=true;
                    UpdateReviews(db,user.Uid);
                    result.Text=$"{row.Title} · {CreatorLabels.Review(next)} · {row.Bvid}";
                }
            }catch(Exception error)when(!ct.IsCancellationRequested&&ReadTrouble(error)){
                Schedule(DateTimeOffset.UtcNow.AddMinutes(5));
                reviewNote.Text=$"{post.Title} · 这条稿件尚未核实，5 分钟后重查。";
            }
        }
    }

    // The account editor has an independent order. Both the workbench and
    // the actual dispatcher use the same receipt identities and tie breaks.
    internal static (NativeReview Review,NativePost Post)[] TrafficCandidates(Store db,long uid,
        CreatorDirectory directory,NativeAutoSlot permit,DateTimeOffset now,IReadOnlySet<long> deferred,
        CreatorQueueItem? primary=null){
        if(!permit.Continuous||!permit.ValidAt(now)||db.PostingHoldActive(uid,now))return [];
        var posts=db.NativePosts(uid).Where(p=>p.Aid>0&&p.Stage=="已公开入集并核序").ToDictionary(p=>p.Aid);
        var positions=db.ManualUploadQueue(uid).ToDictionary(x=>(x.Collection,x.Episode));
        var rows=db.NativeReviews(uid).Where(r=>r.CanEdit&&permit.HasCollection(r.Collection)&&
            (primary==null||CanEditBeside(primary,r))&&
            positions.GetValueOrDefault((r.Collection.ToString(),r.Episode))?.Removed!=true&&
            permit.EpisodeReady(r.Collection.ToString(),r.Episode,now)&&
            posts.ContainsKey(r.Aid)&&
            r.Restricted&&r.Output.Length>0&&(r.Action==NativeReview.First&&r.Edit==null||r.CanSubmitLinked)&&
            !deferred.Contains(r.Aid)&&
            Store.TrafficDirectoryMatches(r,directory,now))
            .OrderBy(r=>permit.PriorityTurn.Order.Rank(r.Collection,r.Episode))
            .ThenBy(r=>positions.GetValueOrDefault((r.Collection.ToString(),r.Episode))?.Position??int.MaxValue)
            .ThenByDescending(r=>r.Edit!=null)
            .ThenBy(r=>primary!=null&&r.Collection.ToString()==primary.Collection)
            .ThenBy(r=>posts[r.Aid].Updated).ThenBy(r=>r.Episode).ToArray();
        return rows.Where(r=>posts[r.Aid].Episode==r.Episode&&posts[r.Aid].Collection==r.Collection&&
            posts[r.Aid].Bvid==r.Bvid&&posts[r.Aid].Title==r.Title).Select(r=>(r,posts[r.Aid])).ToArray();
    }

    internal static NativeReview[] PlannedTrafficEdits(Store db,long uid,CreatorDirectory directory,
        NativeAutoSlot permit,IReadOnlySet<long> deferred){
        var planned=new List<NativeReview>();
        foreach(var (row,_) in TrafficCandidates(db,uid,directory,permit,DateTimeOffset.UtcNow,deferred)){
            // A verified linked submission is a foreground job, never an
            // original edit. It still competes for the user's priority turn.
            try{
                if(db.CurrentRevisionMode(row)&&db.TrafficItem(row,directory,permit) is {} item&&
                   (row.Edit==null||row.CanSubmitLinked&&permit.Includes(item)))planned.Add(row);
            }
            catch(InvalidDataException){ /* The dispatcher reports failed preflight separately. */ }
        }
        return planned.ToArray();
    }

    // null lets the regular queue proceed. true selects the sole linked
    // revision for the existing upload service. false completes this turn.
    async Task<bool?> PrepareTraffic(NativeCreator active,NativeIdentity user,CreatorDirectory directory,
        NativeAutoSlot permit,Action guard,CancellationToken ct,ParallelEdit? parallel=null){
        if(permit!=cleanupGrant||!permit.Continuous||Window.GetWindow(this) is not {} owner)return null;
        using var db=new Store(RuntimePaths.Database);
        // A held edit means the managed editor stopped before any bytes were
        // transferred. It is a recoverable preflight failure, not a terminal
        // review decision. Clear only the exact, identity-checked held rows so
        // the normal traffic/revision path can retry them on this turn.
        var restored=db.RestoreUnsentEdits(user.Uid,directory);
        if(restored>0){
            UpdateReviews(db,user.Uid);
            reviewNote.Text=$"已自动恢复 {restored} 个未开始传输的待核修订，继续按原流程处理。";
        }
        var now=DateTimeOffset.UtcNow;
        var deferred=trafficDeferred.Where(p=>p.Key.Owner==user.Uid&&p.Value>now).Select(p=>p.Key.Aid).ToHashSet();
        var rows=TrafficCandidates(db,user.Uid,directory,permit,now,deferred,parallel?.Primary);
        foreach(var (row,post) in rows){
            if(!permit.AllowsNewUpload(user.Uid,directory,row.Collection,row.Episode)||!db.CurrentRevisionMode(row))continue;
            // A side transfer can only stage an original edit. A linked new
            // submission must always go back through the main account queue.
            if(parallel!=null&&(!CanStageTrafficEdit(row)||parallel.TargetAid>0&&parallel.TargetAid!=row.Aid))continue;
            guard();
            if(parallel==null)step=new("回读及核对流量受影响的稿件",0,row.Episode);
            else parallel.Row=row;
            if(post.Episode!=row.Episode||post.Collection!=row.Collection||post.Bvid!=row.Bvid||post.Title!=row.Title)continue;
            if(row.CanSubmitLinked&&row.Edit?.Checked>directory.Captured){
                // The alternate route must be revalidated against a snapshot
                // taken after the explicit refusal, not held until a later timer.
                fullReadRequired=true;
                continue;
            }
            CreatorQueueItem? item;
            try{item=db.TrafficItem(row,directory,permit);}
            catch(InvalidDataException e){
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(10);
                reviewNote.Text=e.Message;continue;
            }
            if(item==null)continue;
            if(parallel==null&&StageWhileWaiting(active,user,permit,directory,row))return false;
            if(row.CanSubmitLinked){
                if(!permit.Includes(item))continue;
                guard();
                queue.SelectRevision(item);
                await inspection;
                guard();
                if(!ReferenceEquals(queue.Current,item)||!permit.PriorityTurn.Allows(item)){
                    Handoff("排片顺序已变化，未领取原稿的关联投稿。");
                    return false;
                }
                if(!permit.Includes(item)||media.Verified(item)!=row.Digest){
                    trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(5);
                    Handoff("第二档修订的授权或成片发生变化，保留原稿，5 分钟后复核本集。");
                    return false;
                }
                return true;
            }
            NativeArchiveReadback detail;
            try{detail=await active.ReadOwnArchiveAsync(post,ct);}
            catch(Exception e)when(!ct.IsCancellationRequested&&ReadTrouble(e)){
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(10);
                reviewNote.Text="未核实单稿身份，本次保留，其他作品继续。";continue;
            }
            guard();
            if(detail.Category!=permit.SelectedCategory?.Tid||detail.Copyright!=1||detail.Parts!=1||
               detail.Duration is not >0||detail.Cid is not >0||!detail.Normal&&!detail.Affected){
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(5);
                reviewNote.Text=detail.ReviewPending?$"{row.Title} · 修改仍在审核，5 分钟后复查。":
                    $"{row.Title} · 原稿分区、类型或分 P 信息有变化，5 分钟后复查。";
                continue;
            }
            // Check the owner response before opening multi-gigabyte media.
            // The editor verifies quality, then hashes the pinned stream it sends.
            NativeReview reserved;
            try{
                var encoder=db.ConfiguredEncoder()??throw new InvalidDataException("未配置视频探测器。");
                var path=ShelfFiles.Sample(Path.GetDirectoryName(row.Output)!,Path.GetFileName(row.Output));
                var video=await LocalProgrammeQuality.ProbeAsync(path,encoder,ct,true);
                if(!video.Audio||!double.IsFinite(video.Duration))throw new InvalidDataException("换源成片缺少音轨或有效时长。");
                guard();
                reserved=db.PlanTrafficEdit(row,detail,checked((long)Math.Round(video.Duration)),directory,permit);
            }catch(Exception error)when(!ct.IsCancellationRequested&&!NativeCreator.RequiresPause(error)&&
                !NativeCreator.NeedsLogin(error)&&error is IOException or InvalidDataException or UnauthorizedAccessException){
                guard();
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(5);
                db.RecordCreatorIssue(new CreatorFlowIssue("复核单集换源成片",0,row.Episode),error,true);
                continue;
            }
            if(parallel==null)status.Text=$"{row.Title} · 正在用当前投稿账号核对原稿编辑。";
            else parallel.Message="核对原稿编辑权限";
            var outcome=await RunOriginalEdit(active,user,permit,post,reserved,directory,item,ct,detail,parallel);
            guard();
            var latest=db.NativeReviews(user.Uid).Single(x=>x.Aid==row.Aid);
            // An explicit refusal may arrive before a byte was sent. Only
            // reserve the alternate path for a still verifiable original.
            if(outcome==NativeEditOutcome.Unavailable&&latest==row&&active.Directory is {} latestView)
                latest=db.ReserveTrafficEdit(row,detail,reserved.Edit!.ExpectedSeconds,latestView,permit);
            var after=latest.PendingEdit==null&&latest.Edit?.Phase==NativeTrafficEdit.Editing&&
                outcome==NativeEditOutcome.Unavailable?db.RecordTrafficOutcome(latest,outcome):latest;
            if(after.Edit?.Phase==NativeTrafficEdit.Alternate)fullReadRequired=true;
            if(outcome==NativeEditOutcome.NeedsAttention)
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(5);
            if(after.PendingEdit==null&&after.Edit?.Monitoring==true&&after.Edit.Phase!=NativeTrafficEdit.Held){
                var due=after.Edit.Accepted+NativeTrafficEdit.Delay??DateTimeOffset.UtcNow.AddMinutes(5);
                if(trafficReadAt==null||due<trafficReadAt)trafficReadAt=due;
            }
            var message=$"{row.Title} · "+(outcome switch{
                NativeEditOutcome.Submitted=>"平台已受理编辑，等待原稿新视频编号",
                NativeEditOutcome.Unavailable=>"平台明确不可编辑，核实关联投稿条件",
                NativeEditOutcome.Unconfirmed=>"编辑已发送，等待读回原稿视频编号",
                _=>"编辑条件尚未核实，保留成片，稍后定点重查"
            });
            UpdateReviews(db,user.Uid);
            if(parallel!=null){
                parallelEditResult=reviewNote.Text=message;
                if(after.PendingEdit!=null)editReadAfter.Remove(row.Aid);
            }else{
                nextAfterReceipt=DateTimeOffset.UtcNow.AddSeconds(2);
                TrafficNotice(message+"。其他任务继续排片。");
            }
            return false;
        }
        return null;
    }
}
