using System.Text.Json;

namespace Xuji.Core;

// No transport, login data or writable reference to the active directory is exposed.
// The presenter can keep a preview without being able to edit a later adoption.
internal sealed class NativeDirectoryPrefetch(
    object owner,NativeIdentity account,CreatorDirectory expected,CreatorDirectory baseline,CreatorDirectory result,
    DateTimeOffset started,CancellationToken operation,Dictionary<long,(NativeDetail Detail,long Collection,long Page)> patches,
    Dictionary<long,NativeMembers> groups,List<long> pending,string issue){
    int consumed;
    internal static CreatorDirectory Copy(CreatorDirectory source)=>source with{
        Videos=[..source.Videos],
        Seasons=source.Seasons.Select(s=>s with{Members=[..s.Members]}).ToArray()
    };
    internal static bool Same(CreatorDirectory a,CreatorDirectory b)=>a.Captured==b.Captured&&a.Pages==b.Pages&&
        a.Videos.SequenceEqual(b.Videos)&&a.Seasons.Length==b.Seasons.Length&&
        a.Seasons.Zip(b.Seasons).All(pair=>pair.First with{Members=pair.Second.Members}==pair.Second&&
            pair.First.Members.SequenceEqual(pair.Second.Members));
    internal CreatorDirectory Directory=>Copy(NeedsFullSync?baseline:result);
    internal bool NeedsFullSync=>issue.Length!=0;
    internal string Reason=>NeedsFullSync?issue:PendingAids.Count>0?$"{PendingAids.Count} 份稿件尚未显示，等待定点回查。":"";
    internal IReadOnlyList<long> PendingAids{get;}=pending.AsReadOnly();
    internal IReadOnlyList<long> CheckedAids{get;}=Array.AsReadOnly(issue.Length==0?patches.Keys.ToArray():[]);
    internal IReadOnlyDictionary<long,(NativeDetail Detail,long Collection,long Page)> Patches{get;}=patches.AsReadOnly();
    internal IReadOnlyDictionary<long,NativeMembers> Groups=>groups.ToDictionary(p=>p.Key,
        p=>p.Value with{Members=[..p.Value.Members!]}).AsReadOnly();
    internal bool CheckedGroup(long id)=>groups.ContainsKey(id);
    internal bool MatchesResult(CreatorDirectory active)=>Same(active,result);
    internal DateTimeOffset Started=>started;
    internal bool Owns(object key,NativeIdentity? user)=>ReferenceEquals(owner,key)&&ReferenceEquals(user,account);
    internal bool Take(CreatorDirectory? active,CancellationToken ct){
        if(Interlocked.Exchange(ref consumed,1)!=0)return false;
        ct.ThrowIfCancellationRequested();
        operation.ThrowIfCancellationRequested();
        var age=DateTimeOffset.UtcNow-started;
        return !NeedsFullSync&&ReferenceEquals(active,expected)&&Same(expected,baseline)&&
            age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(5)&&NativeRepairPlan.Complete(result);
    }
}

public sealed partial class NativeCreator {
    readonly object prefetchOwner=new();
    (CreatorDirectory Batch,NativeDirectoryPrefetch Read)? verifiedSlice;

    // A targeted read never changes the age of other rows or of the full directory.
    internal bool VerifiedSince(CreatorDirectory batch,long aid,DateTimeOffset since,long collection=0){
        if(Account==null||!ReferenceEquals(Directory,batch)||!NativeRepairPlan.Complete(batch)||
            !batch.Videos.Any(v=>v.Aid==aid)||collection>0&&!batch.Seasons.Any(s=>s.Id==collection&&s.State==0))return false;
        if(batch.Captured>=since)return true;
        return verifiedSlice is {} proof&&ReferenceEquals(proof.Batch,batch)&&proof.Read.Owns(prefetchOwner,Account)&&
            proof.Read.Started>=since&&proof.Read.Patches.TryGetValue(aid,out var row)&&
            (collection==0||row.Collection==collection)&&proof.Read.CheckedGroup(row.Collection)&&
            proof.Read.MatchesResult(batch);
    }

    internal async Task<NativeDirectoryPrefetch> PrefetchDirectoryAsync(CreatorDirectory expected,long uid,
        IReadOnlySet<long> focus,IReadOnlyList<NativePost> targets,IProgress<string>? progress,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(uid<=0||Account is not {} user||user.Uid!=uid)throw Expired();
        var started=DateTimeOffset.UtcNow;
        var baseline=NativeDirectoryPrefetch.Copy(expected);
        var targetGroups=focus.Order().ToArray();
        var posts=targets.Distinct().ToArray();
        var patches=new Dictionary<long,(NativeDetail Detail,long Collection,long Page)>();
        var groups=new Dictionary<long,NativeMembers>();
        var pending=new List<long>();
        NativeDirectoryPrefetch Finish(string issue,CreatorDirectory? result=null)=>
            new(prefetchOwner,user,expected,baseline,result??baseline,started,ct,patches,groups,pending,issue);
        bool Current(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Account,user))throw Expired();
            return ReferenceEquals(Directory,expected);
        }
        const string changed="原目录已变化或超过有效期，需要完整核对。";
        if(!Current()||!NativeRepairPlan.Complete(baseline))return Finish(changed);
        var videos=baseline.Videos.ToDictionary(v=>v.Aid);
        var seasons=baseline.Seasons.ToDictionary(s=>s.Id);
        var bvids=baseline.Videos.ToDictionary(v=>v.Bvid,v=>v.Aid,StringComparer.Ordinal);
        if(posts.Any(p=>p.Uid!=uid))throw Expired();
        if(targetGroups.Any(id=>!seasons.ContainsKey(id))||posts.DistinctBy(p=>p.Aid).Count()!=posts.Length||
            posts.DistinctBy(p=>p.Bvid).Count()!=posts.Length||posts.Any(p=>!seasons.ContainsKey(p.Collection)||
            p.Aid is <=0 or >9007199254740991||p.Bvid is not {Length:12}||!p.Bvid.StartsWith("BV",StringComparison.Ordinal)||
            !p.Bvid.All(char.IsAsciiLetterOrDigit)||string.IsNullOrWhiteSpace(p.Title)||p.Title.Length>1024||p.Title.Any(char.IsControl)||
            videos.TryGetValue(p.Aid,out var known)&&(known.Bvid!=p.Bvid||known.Title!=p.Title)||
            bvids.TryGetValue(p.Bvid,out long other)&&other!=p.Aid))
            return Finish("回执、稿件或合集身份与原目录不一致，需要完整核对。");
        if(posts.Length==0&&targetGroups.Length==0)return Finish("");
        var clock=new DirectoryClock();
        async Task<bool> Verify(){
            if(!Current())return false;
            if((await Identity(ct).ConfigureAwait(false)).Uid!=uid)throw Expired();
            return Current();
        }
        if(!await Verify().ConfigureAwait(false))return Finish(changed);
        string issue="";
        foreach(var post in posts){
            progress?.Report($"定点核对稿件 {patches.Count+pending.Count+1} / {posts.Length}");
            await clock.Wait(ct).ConfigureAwait(false);
            if(!Current())return Finish(changed);
            long page=Volatile.Read(ref latestPage);
            var root=await Send(site,new(HttpMethod.Get,Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid)),
                ct,allowMissing:true).ConfigureAwait(false);
            if(root.ValueKind==JsonValueKind.Undefined||N(root,"code")==-404){
                pending.Add(post.Aid);
                if(!videos.ContainsKey(post.Aid)&&post.Stage=="已受理")continue;
                issue="此前已核实的稿件暂不可见，需要完整核对。";break;
            }
            var data=Data(root);
            var arc=Field(data,"archive");
            if(N(arc,"mid") is >0 and long mid&&mid!=uid)throw Expired();
            // A new receipt may become addressable before all owner and state
            // fields have propagated. It cannot supply a row or authorize a write.
            bool known=videos.TryGetValue(post.Aid,out var previousVideo);
            if(!known&&post.Stage=="已受理"&&N(arc,"aid")==post.Aid&&S(arc,"bvid")==post.Bvid&&
                S(arc,"title")==post.Title&&(N(arc,"mid")==uid||Field(arc,"mid").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)&&
                (N(arc,"mid")==null||Field(arc,"state").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined||
                    string.IsNullOrWhiteSpace(S(arc,"state_desc")))){
                pending.Add(post.Aid);
                continue;
            }
            NativeArchiveReadback row;
            try{row=ParseOwnArchive(data,uid,post);}
            catch(InvalidDataException){issue="单稿身份或审核状态不完整，需要完整核对。";break;}
            var explanation=ArchiveExplanation(arc,data);
            var reason=ArchiveReason(row.Status,explanation);
            // The platform can keep a detail page long after an archive has
            // disappeared from the account list. It is not a new submission.
            if(row.State==-100||row.Status is "已删除" or "稿件已删除"){
                if(known){issue="目录内的稿件已显示删除，需要重新核对。";break;}
                pending.Add(post.Aid);
                continue;
            }
            if(N(arc,"mid")!=uid||row.Status.Length==0||row.State==0&&row.Pending||reason.Length>4096){
                issue="单稿归属、审核状态或说明无法核实，需要完整核对。";break;
            }
            // A detail response can say "开放浏览" for the very same restricted
            // AID. Only a new directory scan may clear the observed restriction.
            if(previousVideo!=null&&NativeReview.TrafficAffected(previousVideo.State,previousVideo.Reason)&&
                !NativeReview.TrafficAffected(row.State,reason)){
                issue="单稿与原目录的流量限制状态不一致，需要完整核对。";break;
            }
            videos[row.Aid]=new(row.Aid,row.Bvid,row.Title,row.State,reason);
            var detail=new NativeDetail(row.Aid,row.Bvid,row.Title,row.State,row.Status,explanation,row.Category,
                S(arc,"typename") is {Length:>0} label?label:S(arc,"tname"),row.Copyright,row.Duration,N(arc,"ctime"),
                N(arc,"ptime"),N(arc,"dtime"),row.Parts>0?row.Parts:null,null,null,S(arc,"desc")){
                    DescriptionReceived=Field(arc,"desc").ValueKind==JsonValueKind.String};
            patches.Add(row.Aid,(detail,post.Collection,page));
        }
        bool sectionRequest=false;
        async Task<JsonElement> ReadSection(long id,CancellationToken token){
            await clock.Wait(token).ConfigureAwait(false);
            if(!Current())throw new InvalidDataException(changed);
            sectionRequest=true;
            var section=await Get(Member+"/x2/creative/web/season/section?id="+id,token).ConfigureAwait(false);
            sectionRequest=false;
            return section;
        }
        foreach(long id in targetGroups){
            if(issue.Length>0)break;
            progress?.Report($"定点核对合集 {groups.Count+1} / {targetGroups.Length}");
            await clock.Wait(ct).ConfigureAwait(false);
            if(!Current())return Finish(changed);
            var data=await Get(Member+"/x2/creative/web/season?id="+id,ct).ConfigureAwait(false);
            var season=Field(data,"season");
            var previous=seasons[id];
            var owner=N(season,"mid")??N(data,"mid");
            if(owner>0&&owner!=uid)throw Expired();
            if(owner!=uid||N(season,"state")!=0||previous.State!=0||S(season,"title")!=previous.Title||N(season,"id")!=id){
                issue="合集标题、状态或编号发生变化，需要完整核对。";break;
            }
            NativeMembers group;
            try{group=await NativeMembers.ReadAsync(id,uid,data,ReadSection,ct).ConfigureAwait(false);}
            catch(InvalidDataException ex)when(!sectionRequest&&!NeedsLogin(ex)&&!RequiresPause(ex)){
                issue="合集和分节归属无法核实，需要完整核对。";break;
            }
            if(group.Members==null||group.Count!=group.Members.Length||group.Members.Any(a=>!videos.ContainsKey(a))){
                issue="合集成员缺失或出现尚未核实的稿件，需要完整核对。";break;
            }
            groups.Add(id,group);
            seasons[id]=previous with{Members=[..group.Members],Count=group.Count};
        }
        if(!await Verify().ConfigureAwait(false)||!NativeDirectoryPrefetch.Same(expected,baseline))return Finish(changed);
        if(issue.Length!=0)return Finish(issue);
        // The exact detail endpoint cannot return a server position. Put additions
        // first for the subsequent head comparison, which still validates the prefix.
        var added=posts.Where(p=>!bvids.ContainsKey(p.Bvid)&&videos.ContainsKey(p.Aid))
            .OrderByDescending(p=>p.Updated).Select(p=>videos[p.Aid]);
        var result=baseline with{
            Videos=[..added,..baseline.Videos.Select(v=>videos[v.Aid])],
            Seasons=baseline.Seasons.Select(s=>seasons[s.Id]).ToArray(),Pages=Math.Max(1,(videos.Count+49)/50)};
        if(!NativeRepairPlan.Complete(result)||posts.Any(p=>result.Seasons.Any(s=>s.Id!=p.Collection&&s.Members.Contains(p.Aid))))
            return Finish("稿件编号或合集归属出现冲突，需要完整核对。");
        return Finish("",result);
    }

    // The workspace calls this synchronously on its owning thread after all writes have settled.
    internal bool AdoptPrefetch(NativeDirectoryPrefetch prefetch,CancellationToken ct){
        if(!prefetch.Owns(prefetchOwner,Account))throw Expired();
        if(!prefetch.Take(Directory,ct))return false;
        var groups=prefetch.Groups;
        if(prefetch.Patches.Count==0&&groups.Count==0)return true;
        var next=prefetch.Directory;
        var nextDetails=new Dictionary<long,NativeDetail>(details);
        var nextMembers=new Dictionary<long,NativeMembers>(members);
        foreach(var (id,entry) in prefetch.Patches){
            var row=entry.Detail;
            if(nextDetails.TryGetValue(id,out var prior)){
                if(prior.Title!=row.Title||prior.Bvid!=row.Bvid)return false;
                // A foreground pre-commit page may have completed after this
                // detail request started, without replacing the directory object.
                if(detailPages.GetValueOrDefault(id)>entry.Page){
                    if(prior.State!=row.State||prior.Status!=row.Status||
                        ArchiveReason(prior.Status,prior.Reason)!=ArchiveReason(row.Status,row.Reason))return false;
                    continue;
                }
                row=row with{Tid=row.Tid??prior.Tid,Category=row.Category.Length>0?row.Category:prior.Category,
                    Copyright=row.Copyright??prior.Copyright,Duration=row.Duration??prior.Duration,
                    Created=row.Created??prior.Created,Published=row.Published??prior.Published,Scheduled=row.Scheduled??prior.Scheduled,
                    Parts=row.Parts??prior.Parts,Views=prior.Views,Likes=prior.Likes,
                    Description=row.DescriptionReceived?row.Description:prior.Description,
                    DescriptionReceived=row.DescriptionReceived||prior.DescriptionReceived};
            }
            nextDetails[id]=row;
        }
        foreach(var (id,group) in groups)nextMembers[id]=group;
        ct.ThrowIfCancellationRequested();
        details=nextDetails;
        members=nextMembers;
        MemberChecks=null;
        DirectoryTiming=$"定点核对稿件 {prefetch.Patches.Count} 份、合集 {groups.Count} 个，完整目录时间未变。";
        verifiedSlice=(next,prefetch);
        Directory=next;
        return true;
    }
}
