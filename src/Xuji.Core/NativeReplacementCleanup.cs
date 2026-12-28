using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

// Captured before transfer, then persisted with the replacement's accepted receipt.
// Never infer a previous upload's identity from its title.
internal sealed record NativeReplacementOrigin(string ShowId,int Subject,int Season,long Collection,int Episode,
    long OriginalAid,string OriginalBvid){
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public string? Kind {get;init;}
    // Written only while the exact automatic replacement is claimed. Neither
    // a lock label nor a later review can create this evidence retrospectively.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool EditUnavailable {get;init;}
}

internal sealed record NativeCleanupItem(string ShowId,int Subject,int Season,long Collection,int Episode,
    NativePost Original,NativePost Replacement,string Blocked){
    [JsonInclude]
    internal ArchiveRemoval? Target {get;init;}
    public bool NeedsReadback {get;init;}
    public bool Ready=>!NeedsReadback&&Blocked==""&&Target!=null;
    [JsonIgnore] public bool Refused {get;init;}
    [JsonIgnore] public bool AlreadyAbsent {get;init;}
    [JsonIgnore] internal bool PendingResult {get;init;}
    [JsonIgnore] public bool AwaitingReadback=>NeedsReadback||PendingResult;
}

internal sealed record NativeCleanupAttempt(NativeCleanupItem Plan,bool Done,DateTimeOffset Updated){
    public bool Refused {get;init;}
}
internal sealed record NativeCleanupCounts(int Ready,int AwaitingReadback,int Refused,int AlreadyAbsent,int Blocked);

internal static class NativeReplacementCleanup {
    internal static NativeCleanupCounts Counts(NativeCleanupItem[] items){
        int ready=0,awaiting=0,refused=0,absent=0;
        foreach(var item in items){
            if(item.Ready)ready++;
            else if(item.AwaitingReadback)awaiting++;
            else if(item.Refused)refused++;
            else if(item.AlreadyAbsent)absent++;
        }
        return new(ready,awaiting,refused,absent,items.Length-ready-awaiting-refused-absent);
    }
    internal static NativeCleanupItem[] Preview(Store db,long uid,CreatorDirectory directory){
        if(uid<=0)return [];
        NativeCleanupItem[] result=[];
        db.ReadHome(()=>result=Evaluate(db,uid,directory));
        return result;
    }

    static bool SameReceipt(NativePost p,NativeReview r)=>p.Uid==r.Uid&&p.Collection==r.Collection&&
        p.Episode==r.Episode&&p.Aid==r.Aid&&p.Bvid==r.Bvid&&p.Title==r.Title;

    internal static bool IsCleanupOrigin(NativeReview prior,NativeReplacementOrigin? origin=null)=>
        prior.CanSubmitRevision&&prior.Edit==null&&prior.WebOrigin==null&&
        !NativeReview.SubmissionForbidden(prior.Reason)&&!NativeReview.SexualReason(prior.Reason,prior.HadPublicReceipt)&&
        (prior.Passed&&prior.Action==NativeReview.Repair||
         origin is {EditUnavailable:true,Kind:null}&&!prior.Passed&&
         (prior.Action==NativeReview.First&&prior.Attempt==0||prior.Action==NativeReview.Second&&prior.Attempt==1)&&
         prior.Input?.Digest is {Length:64} hash&&hash.All(char.IsAsciiHexDigit));

    internal static bool NormalReplacement(DirectoryVideo current)=>NativeTrafficEdit.Normal(current)||
        current.State==0&&current.Reason.Trim().TrimEnd('。') is "公开" or "已公开";

    // The complete directory proves uniqueness, membership and order. It is
    // not a substitute for a fresh ownership and moderation check on both IDs.
    static bool OwnSingle(NativePost post,NativeArchiveReadback read)=>read.OwnerConfirmed&&
        read.Uid==post.Uid&&read.Aid==post.Aid&&read.Bvid==post.Bvid&&read.Title==post.Title&&
        !read.ReviewPending&&read.Parts==1&&read.Cid is >0;
    internal static bool ConfirmReplacement(NativeCleanupItem item,NativeArchiveReadback read)=>
        item.Ready&&OwnSingle(item.Replacement,read)&&!read.Pending&&read.Explanation.Trim().Length==0&&
        NormalReplacement(new(read.Aid,read.Bvid,read.Title,read.State,read.Status));
    internal static bool ConfirmOriginal(NativeCleanupItem item,NativeArchiveReadback read){
        if(!item.Ready||!OwnSingle(item.Original,read)||read.State!=item.Target?.Row.State)return false;
        var text=string.Join(" · ",new[]{read.Status,read.Explanation}.Select(x=>x.Trim()).Where(x=>x!="").Distinct());
        if(text==""||NativeReview.SubmissionForbidden(text)||NativeReview.SexualReason(text,false))return false;
        var video=new DirectoryVideo(read.Aid,read.Bvid,read.Title,read.State,text);
        return read.State==0?!read.Pending&&NativeTrafficEdit.Allowed(video):
            read.State is -2 or -4&&NativeRepairPlan.KnownReason(video);
    }

    internal static bool HasReplacement(Store db,NativePost post,NativeAutoSlot grant){
        if(post.Aid<=0||post.Stage!="已公开入集并核序"||!grant.Continuous||!grant.HasCollection(post.Collection))return false;
        var rows=db.NativeReviews(post.Uid);
        var review=rows.SingleOrDefault(r=>SameReceipt(post,r));
        if(review is not {Replaces:{} link,PendingEdit:null}||link.OriginalAid==post.Aid||link.OriginalBvid==post.Bvid||
            link.Collection!=post.Collection||link.Episode!=post.Episode||
            !grant.Approved.Contains((link.ShowId,link.Subject,link.Collection.ToString())))return false;
        var prior=rows.SingleOrDefault(r=>r.Aid==link.OriginalAid&&r.Bvid==link.OriginalBvid&&
            r.Collection==post.Collection&&r.Episode==post.Episode&&r.Digest==post.Sha256);
        return prior!=null&&(link.Kind==null&&IsCleanupOrigin(prior,link)||LinkedCleanupOrigin(prior,link))&&
            db.PreviousForCleanup(post.Uid).Count(p=>SameReceipt(p,prior))==1&&
            !db.CleanupAttempts(post.Uid).ContainsKey(prior.Aid);
    }

    internal static string OriginalBlock(NativeReview prior,DirectoryVideo original){
        if(original.State==0)return "原稿和补档均公开，请人工选择保留稿件";
        return original.State is -4 or -2&&!string.IsNullOrWhiteSpace(original.Reason)&&
            NativeRepairPlan.KnownReason(original)&&original.Reason==prior.Reason?
            "":"原稿不再处于明确锁定或退回状态，或原因待核";
    }
    internal static bool LinkedCleanupOrigin(NativeReview prior,NativeReplacementOrigin origin){
        if(origin.Kind!=NativeTrafficEdit.Linked||!prior.CanSubmitLinked||prior.Edit is not {} edit||
           !NativeReview.TrafficAffected(0,prior.Reason)||edit.Checked is not {} check||check<edit.Started)return false;
        return edit.Accepted is null||edit.Accepted>=edit.Started&&check>=edit.Accepted+NativeTrafficEdit.Delay;
    }

    static (string Name,int Episode) Parse(string title){
        var text=title.Normalize(NormalizationForm.FormKC);
        var labels=NativeOrder.Labels.Matches(text);
        return (NativeOrder.Labels.Replace(text,"").Trim(),
            labels.Count==1&&NativeOrder.TryNumber(labels[0],out var ep)?ep:0);
    }

    static HashSet<long>? CollectionChain(NativeReplacementOrigin origin,long current,NativePost post,
        ReturnState[] bindings,CreatorDirectory directory,NativeAlias.Names names){
        var chain=new HashSet<long>{current};
        var links=bindings.Where(x=>x.Plan.Show==origin.ShowId||x.Plan.Subject==origin.Subject||
            x.Plan.OldId==origin.Collection||x.Target==current).ToArray();
        if(links.Any(x=>!x.Done||x.Pending!=0||x.Plan.Show!=origin.ShowId||x.Plan.Subject!=origin.Subject))return null;
        while(current!=origin.Collection){
            var previous=links.Where(x=>x.Target==current).ToArray();
            if(previous is not [var link]||!link.Plan.Ready||!names.Exact(link.Plan.Title)||
                link.Plan.OldId<=0||!chain.Add(link.Plan.OldId)||directory.Seasons.Any(g=>g.Id==link.Plan.OldId)||
                link.Confirmed==null||link.Confirmed.Count(a=>a==post.Aid)!=1)return null;
            var matches=link.Plan.Members.Where(m=>m.Aid==post.Aid||m.Bvid==post.Bvid||m.Episode==post.Episode).ToArray();
            if(matches is not [var member]||member.Aid!=post.Aid||member.Bvid!=post.Bvid||
                member.Title!=post.Title||member.Episode!=post.Episode)return null;
            current=link.Plan.OldId;
        }
        if(links.Any(l=>chain.Contains(l.Plan.OldId)&&!chain.Contains(l.Target)))return null;
        return chain;
    }

    // A readback after the one attempted removal requires the very same proof,
    // except that both IDs of the removed upload must now be absent.
    internal static NativeCleanupItem[] Evaluate(Store db,long uid,CreatorDirectory directory,NativeCleanupItem? readback=null,
        NativeCleanupItem? reserved=null){
        var previous=db.PreviousForCleanup(uid);
        if(previous.Length==0)return [];
        var posts=db.NativePosts(uid);
        var reviews=db.NativeReviews(uid).ToDictionary(x=>x.Aid);
        var attempts=db.CleanupAttempts(uid);
        var protectedIds=db.ProtectedForCleanup(uid);
        var bindings=db.RepairBindings(uid);
        var owners=db.Shows().ToDictionary(x=>x.Id);
        var authorized=NativeAutoSlot.Preview(db);
        var subjects=db.BoundSubjects();
        var calendar=db.BangumiEntries().ToDictionary(x=>x.Id);
        var aliases=NativeAlias.Index(db);
        bool complete=NativeRepairPlan.Complete(directory);
        var videos=complete?directory.Videos.ToDictionary(v=>v.Aid):[];
        var parsed=videos.ToDictionary(x=>x.Key,x=>Parse(x.Value.Title));
        var archive=complete?NativeArchive.Directory(directory).Videos.ToDictionary(v=>v.Aid!.Value):[];
        var result=new List<NativeCleanupItem>();
        foreach(var post in posts.Where(p=>p.Aid>0)){
            var review=reviews.GetValueOrDefault(post.Aid);
            var origin=review?.Replaces;
            var candidates=previous.Where(p=>p.Aid==origin?.OriginalAid||
                p.Collection==post.Collection&&p.Episode==post.Episode&&
                (origin==null||reviews.GetValueOrDefault(p.Aid)?.Digest==post.Sha256)).ToArray();
            foreach(var old in candidates){
                if(readback!=null&&(old!=readback.Original||post!=readback.Replacement))continue;
                if(reserved!=null&&(old!=reserved.Original||post!=reserved.Replacement))continue;
                var attempt=attempts.GetValueOrDefault(old.Aid);
                bool absent=complete&&!videos.ContainsKey(old.Aid)&&!videos.Values.Any(v=>v.Bvid==old.Bvid);
                if(readback==null&&attempt is {Done:true}&&absent)continue;
                bool recover=readback==null&&attempt is {Done:false}&&absent&&directory.Captured>=attempt.Updated;
                var expected=recover?attempt!.Plan:readback;
                var prior=reviews.GetValueOrDefault(old.Aid);
                var owner=owners.GetValueOrDefault(origin?.ShowId??"");
                if(owner==null||!long.TryParse(owner.Season,out long collection))collection=0;
                ArchiveRemoval? target=null;
                bool alreadyAbsent=false;
                string Check(){
                    if(!complete)return "账号目录缺页、已过期或身份、合集成员不完整";
                    if(reserved!=null&&(attempt is not {Done:false,Refused:false}||attempt.Plan!=reserved||
                        directory.Captured>attempt.Updated||absent))return "本次清理占位或目录已变化";
                    if(expected==null&&reserved==null&&attempt!=null)return attempt.Refused?
                        "平台未允许删除，保留旧稿，不重复请求":attempt.Done?
                        "已核销的旧稿再次出现，保留稿件，不重复请求":"已登记移除请求，等待完整目录回查，不重复请求";
                    if(expected!=null&&(attempt==null||attempt.Done||attempt.Plan!=expected||directory.Captured<attempt.Updated))
                        return "清理回执已变化";
                    if(origin==null||review==null||prior==null||candidates.Length!=1||!SameReceipt(old,prior)||
                        !SameReceipt(post,review)||old.Aid==post.Aid||old.Bvid==post.Bvid||old.Collection!=post.Collection||
                        prior.SubmittedTitle!=post.Title||old.Episode!=post.Episode||old.Updated>post.Updated||post.Updated>directory.Captured||
                        origin.OriginalAid!=old.Aid||origin.OriginalBvid!=old.Bvid||origin.Collection!=old.Collection||
                        origin.Episode!=old.Episode||string.IsNullOrWhiteSpace(prior.Output)||
                        old.Sha256 is not {Length:64}||!old.Sha256.All(char.IsAsciiHexDigit)||
                        post.Sha256 is not {Length:64}||!post.Sha256.All(char.IsAsciiHexDigit)||prior.Digest!=post.Sha256||
                        old.Sha256==post.Sha256&&!(origin.EditUnavailable&&prior.Passed&&prior.Action==NativeReview.Repair&&
                            prior.Input?.Digest is {Length:64} hash&&hash.All(char.IsAsciiHexDigit))||
                        !(origin.Kind==null&&IsCleanupOrigin(prior,origin)||LinkedCleanupOrigin(prior,origin)))
                        return "缺少同账号原稿和对应补档回执，须人工核对";
                    if(!review.Passed||review.Action!=NativeReview.Public||review.PendingEdit!=null||post.Stage!="已公开入集并核序")
                        return "新稿尚未完成公开、入集和核序";
                    if(owner==null||collection<=0||!authorized.Contains((origin.ShowId,origin.Subject,owner.Season))||
                        subjects.Count(x=>x.Value==origin.Subject)!=1||!calendar.TryGetValue(origin.Subject,out var entry)||
                        origin.Season<=0||db.WatchSeasonForReturn(owner,entry)!=origin.Season||
                        db.IsReviewBlocked(owner.Id,origin.Season,post.Episode)||!db.ReceptionRule(owner.Id,origin.Season).Includes(post.Episode))
                        return "名单权限、Bangumi 绑定、季号、集号或复核状态已变化";
                    var names=new NativeAlias.Names(owner.Site,aliases.GetValueOrDefault(owner.Season)??[]);
                    var group=directory.Seasons.SingleOrDefault(g=>g.Id==collection);
                    if(!names.Usable||!names.Exact(entry.Name)&&!names.Exact(entry.Chinese)||group?.State!=0||
                        !names.Exact(group.Title)||directory.Seasons.Any(g=>g.Id!=collection&&(names.Exact(g.Title)||names.Hint(g.Title)>=.82)))
                        return "合集缺失、标题或归属不唯一";
                    var chain=CollectionChain(origin,collection,post,bindings,directory,names);
                    if(chain==null||posts.Any(p=>p!=post&&(p.Aid==old.Aid||p.Bvid==old.Bvid||p.Aid==post.Aid||p.Bvid==post.Bvid||
                        p.Episode==post.Episode&&chain.Contains(p.Collection))))return "合集恢复记录或同集回执冲突";
                    if(protectedIds.Contains(old.Aid)||protectedIds.Contains(post.Aid))return "存在人工保留或移出记录，请手动核对";
                    if(!videos.TryGetValue(post.Aid,out var current)||current.Bvid!=post.Bvid||current.Title!=post.Title||
                        !NormalReplacement(current)||!group.Members.Contains(post.Aid)||
                        parsed[post.Aid].Episode!=post.Episode)return "新稿公开状态、身份或入集情况已变化";
                    if(origin.Kind==NativeTrafficEdit.Linked&&!NativeTrafficEdit.Normal(current))
                        return "尚未明确确认关联修订稿的流量状态";
                    if(expected==null){
                        if(absent){
                            alreadyAbsent=true;
                            return "完整账号目录中已无原稿的 AID 和 BV，无需删除";
                        }
                        if(!videos.TryGetValue(old.Aid,out var original)||original.Bvid!=old.Bvid||original.Title!=old.Title)
                            return "原稿身份已变化，保留稿件";
                        var reason=origin.Kind==NativeTrafficEdit.Linked?
                            NativeTrafficEdit.Allowed(original)&&original.Reason==prior.Reason?"":"原稿限流状态或原因已变化":
                            OriginalBlock(prior,original);
                        if(reason!="")return reason;
                        if(directory.Seasons.Any(g=>g.Members.Contains(old.Aid)))return "原稿仍在合集中，请人工核对";
                        target=new(uid,archive[old.Aid]);
                    }else{
                        if(!absent)return "原稿仍在目录中";
                        target=expected.Target;
                    }
                    int last=0;
                    foreach(long aid in group.Members){
                        var member=parsed[aid];
                        if(member.Episode<=last||!names.Exact(member.Name))return "合集集号、标题或升序核验未通过";
                        last=member.Episode;
                    }
                    foreach(var (id,item) in parsed){
                        if(id==post.Aid||id==old.Aid||item.Episode!=0&&item.Episode!=post.Episode)continue;
                        if(names.Exact(item.Name)||names.Hint(item.Name)>=.82)return "另有同集或疑似同集稿件，请人工选择";
                    }
                    return "";
                }
                var blocked=Check();
                var item=new NativeCleanupItem(origin?.ShowId??"",origin?.Subject??0,origin?.Season??0,collection,post.Episode,
                    old,post,blocked){Target=blocked==""?target:null};
                if(recover&&item.Ready)item=item==expected?item with{NeedsReadback=true}:
                    item with{Blocked="待核记录与本次回查的补档身份不符",Target=null};
                if(reserved==null&&readback==null&&!item.Ready&&!item.NeedsReadback)item=item with{
                    AlreadyAbsent=alreadyAbsent,Refused=attempt is {Done:false,Refused:true},
                    PendingResult=attempt is {Done:false,Refused:false}};
                result.Add(item);
            }
        }
        return result.ToArray();
    }

    // Both callbacks belong to the caller's currently authorized account. The caller
    // also guards the final platform interaction. No network or UI retries here.
    internal static async Task<string?> RunOneAsync(Store db,long uid,CreatorDirectory directory,
        Func<CancellationToken,Task<CreatorDirectory>> refresh,Func<ArchiveRemoval,CancellationToken,Task> remove,
        Action guard,CancellationToken ct,NativeCleanupItem? selected=null,
        Func<NativeCleanupItem,CancellationToken,Task<bool>>? verifyReplacement=null){
        void Guard(){ct.ThrowIfCancellationRequested();guard();ct.ThrowIfCancellationRequested();}
        Guard();
        var items=Preview(db,uid,directory).Where(i=>selected==null||i==selected).ToArray();
        if(items.FirstOrDefault(x=>x.NeedsReadback) is {} pending){
            Guard();
            return db.ConfirmCleanup(pending with{NeedsReadback=false},directory)?
                $"第 {pending.Episode} 集已回查，原稿不在目录，补档公开且入集顺序正确，未再次请求移除。":
                "待核记录已变化，未重复请求。";
        }
        var plan=items.FirstOrDefault(x=>x.Ready);
        if(plan?.Target is not {} target)return null;
        Guard();
        var since=DateTimeOffset.UtcNow;
        var fresh=await refresh(ct);
        Guard();
        if(ReferenceEquals(fresh,directory)||fresh.Captured<since||!ArchiveRemoval.MatchesBatch([target],uid,fresh))
            return "旧稿、补档或授权已变化，未清理，请重新核对。";
        if(verifyReplacement!=null&&!await verifyReplacement(plan,ct))
            return "新稿归属、审核或流量状态未获单稿确认，保留旧稿。";
        Guard();
        if(!db.ReserveCleanup(plan,fresh))return "旧稿、补档或授权已变化，未清理，请重新核对。";
        // Intentionally durable before invoking the platform. A rejection, cancellation,
        // lost response or process crash leaves this attempt pending, never retried.
        Guard();
        try{await remove(target,ct);}
        catch(InvalidDataException ex)when(ex.Data["ArchiveRemovalDenied"] is long code&&code is -403 or -111 or -400 or -404){
            db.RecordCleanupRefusal(plan,code);
            return $"第 {plan.Episode} 集原稿删除未获平台允许（{code}），保留回执，不重复请求。";
        }
        Guard();
        since=DateTimeOffset.UtcNow;
        var after=await refresh(ct);
        Guard();
        if(ReferenceEquals(fresh,after)||after.Captured<since||!db.ConfirmCleanup(plan,after))
            return "旧稿移除结果或补档状态待核，等待完整目录回查，不重复请求。";
        return $"第 {plan.Episode} 集已回查，原稿 {plan.Original.Bvid} 已不在目录，补档 {plan.Replacement.Bvid} 公开且入集顺序正确。";
    }
}

public sealed partial class Store {
    internal NativeReplacementOrigin? ReplacementOrigin(NativeReview original,ShowRow owner,int subject,NativeAutoSlot? grant=null){
        if(!(original.CanSubmitRevision||original.CanSubmitLinked)||subject<=0||original.Collection.ToString()!=owner.Season||
            BangumiFor(owner.Id)!=subject||BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)return null;
        int season=WatchSeasonForReturn(owner,entry);
        return season>0?new(owner.Id,subject,season,original.Collection,original.Episode,original.Aid,original.Bvid){
            Kind=original.CanSubmitLinked?NativeTrafficEdit.Linked:null,
            EditUnavailable=grant!=null&&grant.IsEditUnavailable(original)&&grant.HasCollection(original.Collection)
        }:null;
    }
    internal NativePost[] PreviousForCleanup(long uid){
        if(!MigrationTable("native_previous"))return [];
        using var command=Cmd("SELECT aid,receipt FROM native_previous WHERE uid=$0",uid);
        using var rows=command.ExecuteReader();
        var result=new List<NativePost>();
        while(rows.Read()){
            var item=JsonSerializer.Deserialize<NativePost>(rows.GetString(1));
            if(item==null||item.Uid!=uid||item.Aid!=rows.GetInt64(0))
                throw new InvalidDataException("旧稿回执与账号或稿件编号不一致。");
            result.Add(item);
        }
        return result.ToArray();
    }
    internal HashSet<long> ProtectedForCleanup(long uid){
        if(!MigrationTable("manual_season_removals"))return [];
        using var command=Cmd("SELECT aid,keeper FROM manual_season_removals WHERE uid=$0",uid);
        using var rows=command.ExecuteReader();
        HashSet<long> result=[];
        while(rows.Read()){result.Add(rows.GetInt64(0));result.Add(rows.GetInt64(1));}
        return result;
    }
    internal Dictionary<long,NativeCleanupAttempt> CleanupAttempts(long uid){
        if(!MigrationTable("native_replacement_cleanup"))return [];
        string refusal=MigrationTable("native_cleanup_refusals")?
            "EXISTS(SELECT 1 FROM native_cleanup_refusals f WHERE f.uid=r.uid AND f.old_aid=r.old_aid AND f.new_aid=r.new_aid)":"0";
        using var command=Cmd("SELECT old_aid,new_aid,done,request,updated,"+refusal+" FROM native_replacement_cleanup r WHERE uid=$0",uid);
        using var rows=command.ExecuteReader();
        Dictionary<long,NativeCleanupAttempt> result=[];
        while(rows.Read()){
            var plan=JsonSerializer.Deserialize<NativeCleanupItem>(rows.GetString(3));
            if(plan is not {Ready:true}||plan.Original.Uid!=uid||plan.Replacement.Uid!=uid||
                plan.Original.Aid!=rows.GetInt64(0)||plan.Replacement.Aid!=rows.GetInt64(1)||
                plan.Target?.Uid!=uid||plan.Target.Row.Aid!=plan.Original.Aid||plan.Target.Row.Bvid!=plan.Original.Bvid)
                throw new InvalidDataException("待核移除记录与账号或稿件编号不一致。");
            result.Add(plan.Original.Aid,new(plan,rows.GetBoolean(2),DateTimeOffset.Parse(rows.GetString(4))){Refused=rows.GetBoolean(5)});
        }
        return result;
    }
    internal bool CleanupStillAllowed(NativeCleanupItem plan,CreatorDirectory fresh){
        bool valid=false;
        ReadHome(()=>valid=plan.Ready&&NativeReplacementCleanup.Evaluate(this,plan.Original.Uid,fresh,reserved:plan).Contains(plan));
        return valid;
    }
    internal void RecordCleanupRefusal(NativeCleanupItem plan,long code)=>Atomic(()=>{
        if(code is not (-403 or -111 or -400 or -404)||
           !CleanupAttempts(plan.Original.Uid).TryGetValue(plan.Original.Aid,out var attempt)||
           attempt.Done||attempt.Refused||attempt.Plan!=plan)return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_cleanup_refusals(
                uid INTEGER NOT NULL,old_aid INTEGER NOT NULL,new_aid INTEGER NOT NULL,code INTEGER NOT NULL,
                PRIMARY KEY(uid,old_aid))
            """);
        Exec("INSERT INTO native_cleanup_refusals VALUES($0,$1,$2,$3)",plan.Original.Uid,plan.Original.Aid,plan.Replacement.Aid,code);
        Event("NATIVE_CLEANUP_REFUSED",$"{plan.Original.Bvid} → {plan.Replacement.Bvid} · 平台未允许删除（{code}），不重复请求");
        return true;
    });
    internal bool ReserveCleanup(NativeCleanupItem plan,CreatorDirectory fresh)=>Atomic(()=>{
        long uid=plan.Original.Uid;
        if(!plan.Ready||!NativeReplacementCleanup.Evaluate(this,uid,fresh).Contains(plan))return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_replacement_cleanup(
            uid INTEGER NOT NULL,old_aid INTEGER NOT NULL,new_aid INTEGER NOT NULL,done INTEGER NOT NULL,
            request TEXT NOT NULL,updated TEXT NOT NULL,PRIMARY KEY(uid,old_aid),UNIQUE(uid,new_aid))
            """);
        using var command=Cmd("INSERT OR IGNORE INTO native_replacement_cleanup VALUES($0,$1,$2,0,$3,$4)",
            uid,plan.Original.Aid,plan.Replacement.Aid,JsonSerializer.Serialize(plan),DateTimeOffset.UtcNow.ToString("O"));
        if(command.ExecuteNonQuery()!=1)return false;
        Event("NATIVE_CLEANUP_PENDING",$"{plan.Original.Bvid} → {plan.Replacement.Bvid} · 待回查");
        return true;
    });
    internal bool ConfirmCleanup(NativeCleanupItem plan,CreatorDirectory fresh)=>Atomic(()=>{
        long uid=plan.Original.Uid;
        if(!plan.Ready||!NativeReplacementCleanup.Evaluate(this,uid,fresh,plan).Contains(plan))return false;
        using var command=Cmd("""
            UPDATE native_replacement_cleanup SET done=1,updated=$4
            WHERE uid=$0 AND old_aid=$1 AND new_aid=$2 AND done=0 AND request=$3
            """,uid,plan.Original.Aid,plan.Replacement.Aid,JsonSerializer.Serialize(plan),DateTimeOffset.UtcNow.ToString("O"));
        if(command.ExecuteNonQuery()!=1)return false;
        Event("NATIVE_CLEANUP_CONFIRMED",$"{plan.Original.Bvid} → {plan.Replacement.Bvid} · 已回查");
        return true;
    });
}
