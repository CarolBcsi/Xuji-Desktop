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
}

internal sealed record NativeCleanupItem(string ShowId,int Subject,int Season,long Collection,int Episode,
    NativePost Original,NativePost Replacement,string Blocked){
    [JsonInclude]
    internal ArchiveRemoval? Target {get;init;}
    public bool NeedsReadback {get;init;}
    public bool Ready=>!NeedsReadback&&Blocked==""&&Target!=null;
}

internal sealed record NativeCleanupAttempt(NativeCleanupItem Plan,bool Done,DateTimeOffset Updated);

internal static class NativeReplacementCleanup {
    internal static NativeCleanupItem[] Preview(Store db,long uid,CreatorDirectory directory){
        if(uid<=0)return [];
        NativeCleanupItem[] result=[];
        db.ReadHome(()=>result=Evaluate(db,uid,directory));
        return result;
    }

    static bool SameReceipt(NativePost p,NativeReview r)=>p.Uid==r.Uid&&p.Collection==r.Collection&&
        p.Episode==r.Episode&&p.Aid==r.Aid&&p.Bvid==r.Bvid&&p.Title==r.Title;

    internal static bool IsCleanupOrigin(NativeReview prior)=>prior.Passed&&prior.Action==NativeReview.Repair;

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
    internal static NativeCleanupItem[] Evaluate(Store db,long uid,CreatorDirectory directory,NativeCleanupItem? readback=null){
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
                var attempt=attempts.GetValueOrDefault(old.Aid);
                bool absent=complete&&!videos.ContainsKey(old.Aid)&&!videos.Values.Any(v=>v.Bvid==old.Bvid);
                if(readback==null&&attempt is {Done:true}&&absent)continue;
                bool recover=readback==null&&attempt is {Done:false}&&absent&&directory.Captured>=attempt.Updated;
                var expected=recover?attempt!.Plan:readback;
                var prior=reviews.GetValueOrDefault(old.Aid);
                var owner=owners.GetValueOrDefault(origin?.ShowId??"");
                if(owner==null||!long.TryParse(owner.Season,out long collection))collection=0;
                ArchiveRemoval? target=null;
                string Check(){
                    if(!complete)return "账号目录缺页、已过期或身份、合集成员不完整";
                    if(expected==null&&attempt!=null)return "旧稿已请求移除或结果待核，请在创作中心核对，不重复请求";
                    if(expected!=null&&(attempt==null||attempt.Done||attempt.Plan!=expected||directory.Captured<attempt.Updated))
                        return "清理回执已变化";
                    if(origin==null||review==null||prior==null||candidates.Length!=1||!SameReceipt(old,prior)||
                        !SameReceipt(post,review)||old.Aid==post.Aid||old.Bvid==post.Bvid||old.Collection!=post.Collection||
                        old.Title!=post.Title||old.Episode!=post.Episode||old.Updated>post.Updated||post.Updated>directory.Captured||
                        origin.OriginalAid!=old.Aid||origin.OriginalBvid!=old.Bvid||origin.Collection!=old.Collection||
                        origin.Episode!=old.Episode||old.Sha256==post.Sha256||string.IsNullOrWhiteSpace(prior.Output)||
                        string.IsNullOrWhiteSpace(prior.Digest)||prior.Digest!=post.Sha256||
                        !(origin.Kind==null&&IsCleanupOrigin(prior)||LinkedCleanupOrigin(prior,origin)))
                        return "缺少同账号原稿和对应补档回执，须人工核对";
                    if(!review.Passed||review.Action!=NativeReview.Public||post.Stage!="已公开入集并核序")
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
                        current.State!=0||NativeReview.TrafficAffected(0,current.Reason)||!group.Members.Contains(post.Aid)||
                        parsed[post.Aid].Episode!=post.Episode)return "新稿公开状态、身份或入集情况已变化";
                    if(origin.Kind==NativeTrafficEdit.Linked&&!NativeTrafficEdit.Normal(current))
                        return "尚未明确确认关联修订稿的流量状态";
                    if(expected==null){
                        if(!videos.TryGetValue(old.Aid,out var original)||original.Bvid!=old.Bvid||original.Title!=old.Title)
                            return "原稿身份变化或未找到，请人工核对";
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
                result.Add(item);
            }
        }
        return result.ToArray();
    }

    // Both callbacks belong to the caller's currently authorized account. The caller
    // also guards the final platform interaction. No network or UI retries here.
    internal static async Task<string?> RunOneAsync(Store db,long uid,CreatorDirectory directory,
        Func<CancellationToken,Task<CreatorDirectory>> refresh,Func<ArchiveRemoval,CancellationToken,Task> remove,
        Action guard,CancellationToken ct){
        void Guard(){ct.ThrowIfCancellationRequested();guard();ct.ThrowIfCancellationRequested();}
        Guard();
        var items=Preview(db,uid,directory);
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
        if(ReferenceEquals(fresh,directory)||fresh.Captured<since||!ArchiveRemoval.MatchesBatch([target],uid,fresh)||
            !db.ReserveCleanup(plan,fresh))return "旧稿、补档或授权已变化，未清理，请重新核对。";
        // Intentionally durable before invoking the platform. A rejection, cancellation,
        // lost response or process crash leaves this attempt pending, never retried.
        Guard();
        await remove(target,ct);
        Guard();
        since=DateTimeOffset.UtcNow;
        var after=await refresh(ct);
        Guard();
        if(ReferenceEquals(fresh,after)||after.Captured<since||!db.ConfirmCleanup(plan,after))
            return "旧稿移除结果或补档状态待核，不会重复请求，请在创作中心核对。";
        return $"第 {plan.Episode} 集已回查，原稿 {plan.Original.Bvid} 已不在目录，补档 {plan.Replacement.Bvid} 公开且入集顺序正确。";
    }
}

public sealed partial class Store {
    internal NativeReplacementOrigin? ReplacementOrigin(NativeReview original,ShowRow owner,int subject){
        if(!(original.CanSubmitRevision||original.CanSubmitLinked)||subject<=0||original.Collection.ToString()!=owner.Season||
            BangumiFor(owner.Id)!=subject||BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)return null;
        int season=WatchSeasonForReturn(owner,entry);
        return season>0?new(owner.Id,subject,season,original.Collection,original.Episode,original.Aid,original.Bvid){
            Kind=original.CanSubmitLinked?NativeTrafficEdit.Linked:null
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
        using var command=Cmd("SELECT old_aid,new_aid,done,request,updated FROM native_replacement_cleanup WHERE uid=$0",uid);
        using var rows=command.ExecuteReader();
        Dictionary<long,NativeCleanupAttempt> result=[];
        while(rows.Read()){
            var plan=JsonSerializer.Deserialize<NativeCleanupItem>(rows.GetString(3));
            if(plan is not {Ready:true}||plan.Original.Uid!=uid||plan.Replacement.Uid!=uid||
                plan.Original.Aid!=rows.GetInt64(0)||plan.Replacement.Aid!=rows.GetInt64(1)||
                plan.Target?.Uid!=uid||plan.Target.Row.Aid!=plan.Original.Aid||plan.Target.Row.Bvid!=plan.Original.Bvid)
                throw new InvalidDataException("待核移除记录与账号或稿件编号不一致。");
            result.Add(plan.Original.Aid,new(plan,rows.GetBoolean(2),DateTimeOffset.Parse(rows.GetString(4))));
        }
        return result;
    }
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
