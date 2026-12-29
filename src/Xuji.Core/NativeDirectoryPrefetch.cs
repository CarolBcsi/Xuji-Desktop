using System.Text.Json;

namespace Xuji.Core;

// Only these fixed labels and numeric archive IDs may reach diagnostics.
internal enum PendingReadReason {
    None,Detail404,DetailMidMissing,DetailStateMissing,DetailStatusMissing,DetailDeleted,DetailAuditing,
    DetailProcessing,DetailStateOther,DetailPartsMissing,DetailMultipart,DetailCidMissing,
    ListIndexMissing,ListChanged,ListPageCount,ListPageNumber,ListPageSize,ListRowsMissing,ListRowsCount,
    ListAidInvalid,ListBvidInvalid,ListDuplicate,ListMidMissing,ListStatusMissing,ListReasonLong,
    ListStateMissing,ListStateOther,ListAuditing,ListProcessing,ListPartsEmpty,ListMultipart,ListAidMissing,
    ListBvidMismatch,ListTitleMismatch,ListStateMismatch,ListCidMismatch,ListNormalExtra,DetailNormalExtra,
    ListStatusConflict,ReturnStatusConflict,ReturnReasonConflict,
    DetailOwnerMismatch,DetailPartUnverified,DetailDurationMismatch,ListGroupMismatch
}

// No transport, login data or writable reference to the active directory is exposed.
// The presenter can keep a preview without being able to edit a later adoption.
internal sealed class NativeDirectoryPrefetch(
    object owner,NativeIdentity account,CreatorDirectory expected,CreatorDirectory baseline,CreatorDirectory result,
    DateTimeOffset started,CancellationToken operation,Dictionary<long,(NativeDetail Detail,long Collection,long Page)> patches,
    Dictionary<long,NativeMembers> groups,List<long> pending,string issue,
    Dictionary<long,NativeArchiveReadback>? traffic=null,Dictionary<long,PendingReadReason>? reasons=null,
    Dictionary<long,NativeArchiveReadback>? returns=null){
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
    internal IReadOnlyDictionary<long,PendingReadReason> PendingReasons{get;}=
        (reasons??new Dictionary<long,PendingReadReason>()).AsReadOnly();
    internal string ProgressLabel{
        get{
            int auditing=PendingReasons.Values.Count(code=>code is PendingReadReason.DetailAuditing or PendingReadReason.ListAuditing);
            int pendingSync=PendingAids.Count-auditing,verified=0;
            foreach(var id in CheckedAids){
                switch(Patches[id].Detail.State){
                    case -30 or -1:auditing++;break;
                    case -60 or -6:pendingSync++;break;
                    default:verified++;break;
                }
            }
            return $"已核实 {verified} 条 · 审核中 {auditing} 条 · 状态待同步 {pendingSync} 条";
        }
    }
    internal IReadOnlyList<long> CheckedAids{get;}=Array.AsReadOnly(issue.Length==0?patches.Keys.ToArray():[]);
    internal IReadOnlyDictionary<long,(NativeDetail Detail,long Collection,long Page)> Patches{get;}=patches.AsReadOnly();
    internal IReadOnlyDictionary<long,NativeArchiveReadback> TrafficDetails{get;}=
        (issue.Length==0&&traffic!=null?new Dictionary<long,NativeArchiveReadback>(traffic):new()).AsReadOnly();
    // Only checked owner returns can drive a local render during another
    // upload. Keep the exact CID sequence, not the raw response or a cookie.
    internal IReadOnlyDictionary<long,NativeArchiveReadback> ReturnDetails{get;}=
        (issue.Length==0&&returns!=null?new Dictionary<long,NativeArchiveReadback>(returns):new()).AsReadOnly();
    internal IReadOnlyDictionary<long,NativeMembers> Groups=>groups.ToDictionary(p=>p.Key,
        p=>NativeMemberTitles.CopyForPrefetch(p.Value)).AsReadOnly();
    internal bool CheckedGroup(long id)=>groups.ContainsKey(id);
    internal bool MatchesResult(CreatorDirectory active)=>Same(active,result);
    internal DateTimeOffset Started=>started;
    internal bool Recent{
        get{
            var age=DateTimeOffset.UtcNow-started;
            return !operation.IsCancellationRequested&&age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(5);
        }
    }
    internal bool Owns(object key,NativeIdentity? user)=>ReferenceEquals(owner,key)&&ReferenceEquals(user,account);
    internal bool FreshFor(CreatorDirectory? active,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        operation.ThrowIfCancellationRequested();
        var age=DateTimeOffset.UtcNow-started;
        return !NeedsFullSync&&ReferenceEquals(active,expected)&&Same(expected,baseline)&&
            age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(5)&&NativeRepairPlan.Complete(result);
    }
    internal bool Take(CreatorDirectory? active,CancellationToken ct)=>
        Interlocked.Exchange(ref consumed,1)==0&&FreshFor(active,ct);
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

    internal bool AdoptedTraffic(CreatorDirectory data,NativeDirectoryPrefetch batch,NativeReview row)=>
        Account?.Uid==row.Uid&&verifiedSlice is {} proof&&ReferenceEquals(proof.Batch,data)&&ReferenceEquals(proof.Read,batch)&&
        batch.Recent&&batch.Owns(prefetchOwner,Account)&&batch.CheckedGroup(row.Collection)&&
        batch.Patches.TryGetValue(row.Aid,out var entry)&&entry.Collection==row.Collection&&
        detailPages.GetValueOrDefault(row.Aid)<=entry.Page&&batch.MatchesResult(data)&&
        VerifiedSince(data,row.Aid,batch.Started,row.Collection);

    // ProjectVideos updates the foreground detail cache. This read must be
    // isolated until adoption, and retain only the requested rows and anchors.
    // This exact boilerplate occurs on both pending edits and public rows.
    // Strip it only in the narrow, CID-proven double-read path below.
    static string FocusLabel(string raw){
        var fields=raw.Trim().Split(" · ",StringSplitOptions.TrimEntries);
        return fields.Length==2&&fields[1] is "稿件中发现问题" or "稿件中发现问题。"?fields[0]:raw;
    }
    static bool PriorTrafficEvidence(DirectoryVideo video){
        if(NativeTrafficEdit.Normal(video)||NativeTrafficEdit.Allowed(video))return true;
        var label=FocusLabel(video.Reason);
        return video.State==-6&&label is "修改内容待审核…" or "修改内容待审核"||
            video.State==0&&label is "开放浏览" or "已开放浏览";
    }
    sealed record TrafficPage(int Count,int First,int Last,
        Dictionary<long,(DirectoryVideo? Video,long? Cid,PendingReadReason Issue,long? Group)> Targets,
        PendingReadReason Issue=PendingReadReason.None){
        internal static TrafficPage? Parse(JsonElement data,int page,long uid,Dictionary<long,int> positions,HashSet<long> targets){
            var metadata=Field(data,"page");
            var rows=Field(data,"arc_audits");
            static TrafficPage Invalid(PendingReadReason code)=>new(0,0,0,new(),code);
            if(N(metadata,"count") is not long total||total is <0 or >10000)return Invalid(PendingReadReason.ListPageCount);
            if(N(metadata,"pn") is long pn&&pn!=page)return Invalid(PendingReadReason.ListPageNumber);
            if(N(metadata,"ps") is long ps&&ps!=50)return Invalid(PendingReadReason.ListPageSize);
            if(rows.ValueKind!=JsonValueKind.Array)return Invalid(PendingReadReason.ListRowsMissing);
            if(rows.GetArrayLength()!=Math.Clamp(total-(page-1)*50,0,50))return Invalid(PendingReadReason.ListRowsCount);
            var selected=new Dictionary<long,(DirectoryVideo?,long?,PendingReadReason,long?)>();
            var ids=new HashSet<long>();
            var bvids=new HashSet<string>(StringComparer.Ordinal);
            int first=int.MaxValue,last=-1;
            foreach(var item in rows.EnumerateArray()){
                var arc=Field(item,"Archive");
                var owner=N(arc,"mid");
                if(owner>0&&owner!=uid)throw Expired();
                var bvid=S(arc,"bvid");
                if(N(arc,"aid") is not long aid||aid is <=0 or >9007199254740991)return Invalid(PendingReadReason.ListAidInvalid);
                if(bvid.Length!=12)return Invalid(PendingReadReason.ListBvidInvalid);
                if(!ids.Add(aid)||!bvids.Add(bvid))return Invalid(PendingReadReason.ListDuplicate);
                if(positions.TryGetValue(aid,out int index)){
                    first=Math.Min(first,index);
                    last=Math.Max(last,index);
                }
                if(!targets.Contains(aid))continue;
                var status=S(arc,"state_desc").Trim();
                var reason=ArchiveReason(status,ArchiveExplanation(arc,item));
                var state=N(arc,"state");
                var parts=Field(item,"Videos");
                var problem=owner!=uid?PendingReadReason.ListMidMissing:
                    state==null?PendingReadReason.ListStateMissing:
                    status.Length==0?PendingReadReason.ListStatusMissing:
                    reason.Length>4096?PendingReadReason.ListReasonLong:
                    ArchiveUnderReview(arc)||state is -30 or -1?PendingReadReason.ListAuditing:
                    state is -60 or -6?PendingReadReason.ListProcessing:
                    state is not (0 or -2 or -4)?PendingReadReason.ListStateOther:
                    parts.ValueKind==JsonValueKind.Array&&parts.GetArrayLength()>1||N(arc,"videos") is >1?PendingReadReason.ListMultipart:
                    parts.ValueKind==JsonValueKind.Array&&parts.GetArrayLength()==0?PendingReadReason.ListPartsEmpty:
                    PendingReadReason.None;
                if(problem is not (PendingReadReason.None or PendingReadReason.ListPartsEmpty)){
                    selected[aid]=(null,null,problem,null);continue;
                }
                var cid=problem==PendingReadReason.ListPartsEmpty?N(arc,"cid"):
                    parts.ValueKind==JsonValueKind.Array?N(parts[0],"cid"):null;
                selected[aid]=(new(aid,bvid,S(arc,"title"),(int)state!.Value,reason),cid,problem,N(arc,"season_id"));
            }
            return new((int)total,first,last,selected);
        }
        internal int Correction(int index,int page,int oldCount){
            int shifted=Math.Max(0,index+Count-oldCount)/50+1;
            if(shifted!=page)return shifted;
            return First==int.MaxValue?page:index<First?page-1:index>Last?page+1:page;
        }
        internal (DirectoryVideo? Video,PendingReadReason Issue) Match(NativeArchiveReadback row,Store.ConfirmedTrafficPart? part,
            out bool provenNormal){
            provenNormal=false;
            if(!Targets.TryGetValue(row.Aid,out var entry))return (null,PendingReadReason.ListAidMissing);
            if(entry.Video is not {} v)return (null,entry.Issue);
            if(v.Bvid!=row.Bvid)return (null,PendingReadReason.ListBvidMismatch);
            if(v.Title!=row.Title)return (null,PendingReadReason.ListTitleMismatch);
            if(v.State!=row.State)return (null,PendingReadReason.ListStateMismatch);
            if(entry.Cid!=null&&entry.Cid!=row.Cid)return (null,PendingReadReason.ListCidMismatch);
            var reason=ArchiveReason(row.Status,row.Explanation);
            var listLabel=FocusLabel(v.Reason);
            var detailLabel=FocusLabel(reason);
            bool listNotice=row.State==0&&listLabel!=v.Reason&&listLabel is "开放浏览" or "已开放浏览";
            bool detailNotice=row.State==0&&detailLabel!=reason&&detailLabel is "开放浏览" or "已开放浏览";
            if(entry.Issue==PendingReadReason.ListPartsEmpty||listNotice||detailNotice){
                // The list can omit all P rows on an otherwise complete public
                // archive. Only a previously confirmed replacement plus a fresh
                // exact owner detail can account for the missing single part.
                if(part==null)return (null,entry.Issue==PendingReadReason.ListPartsEmpty?entry.Issue:
                    listNotice?PendingReadReason.ListNormalExtra:PendingReadReason.DetailNormalExtra);
                if(entry.Group is not (null or 0)&&entry.Group!=part.Post.Collection)
                    return (null,PendingReadReason.ListGroupMismatch);
                if(!row.OwnerConfirmed||row.CanEdit==false||(part.WebOrigin is {} web?!web.Matches(row):row.Copyright!=1))
                    return (null,PendingReadReason.DetailOwnerMismatch);
                if(row.Parts!=1||row.Cid!=part.Cid)return (null,PendingReadReason.DetailPartUnverified);
                if(row.Duration is not long seconds||Math.Abs((double)seconds-part.Seconds)>4)
                    return (null,PendingReadReason.DetailDurationMismatch);
                if(row.Pending||row.ReviewPending||!(row.Normal||detailNotice)||!NativeTrafficEdit.Normal(v with{Reason=listLabel}))
                    return (null,PendingReadReason.ListStatusConflict);
                provenNormal=true;
                return (v with{Reason=listLabel},PendingReadReason.None);
            }
            if(row.State==0){
                if(NativeTrafficEdit.Normal(v)&&row.Normal)return (v,PendingReadReason.None);
                // A public detail can omit a current list-only restriction.
                if(NativeTrafficEdit.Allowed(v)&&(row.Normal||row.Affected&&!NativeTrafficEdit.RestrictedReason(reason)))
                    return (v,PendingReadReason.None);
                if(v.Reason.Contains(" · ")&&NativeTrafficEdit.Normal(v with{Reason=v.Reason.Split(" · ",2)[0]}))
                    return (null,PendingReadReason.ListNormalExtra);
                if(!row.Normal&&row.Status is "开放浏览" or "已开放浏览")return (null,PendingReadReason.DetailNormalExtra);
                return (null,PendingReadReason.ListStatusConflict);
            }
            if(!NativeTrafficEdit.ReturnLabel(row.State,row.Status)||!NativeTrafficEdit.ReturnLabel(v.State,v.Reason))
                return (null,PendingReadReason.ReturnStatusConflict);
            if(NativeTrafficEdit.StillProcessing(reason))return (null,PendingReadReason.DetailProcessing);
            if(NativeTrafficEdit.StillProcessing(v.Reason))return (null,PendingReadReason.ListProcessing);
            return EquivalentArchiveReason(row.State,reason,v.Reason)?(v,PendingReadReason.None):(null,PendingReadReason.ReturnReasonConflict);
        }
    }

    internal async Task<NativeDirectoryPrefetch> PrefetchDirectoryAsync(CreatorDirectory expected,long uid,
        IReadOnlySet<long> focus,IReadOnlyList<NativePost> targets,IProgress<string>? progress,CancellationToken ct,
        IReadOnlySet<long>? trafficAids=null,IReadOnlyDictionary<long,Store.ConfirmedTrafficPart>? confirmedParts=null){
        ct.ThrowIfCancellationRequested();
        if(uid<=0||Account is not {} user||user.Uid!=uid)throw Expired();
        var started=DateTimeOffset.UtcNow;
        var baseline=NativeDirectoryPrefetch.Copy(expected);
        var posts=targets.Distinct().ToArray();
        var traffic=posts.Where(p=>trafficAids?.Contains(p.Aid)==true).Select(p=>p.Aid).ToHashSet();
        var confirmations=new Dictionary<long,Store.ConfirmedTrafficPart>();
        var omittedParts=new HashSet<long>();
        var targetGroups=focus.Concat(posts.Where(p=>traffic.Contains(p.Aid)).Select(p=>p.Collection)).Distinct().Order().ToArray();
        var trafficDetails=new Dictionary<long,NativeArchiveReadback>();
        var returned=new Dictionary<long,NativeArchiveReadback>();
        var patches=new Dictionary<long,(NativeDetail Detail,long Collection,long Page)>();
        var groups=new Dictionary<long,NativeMembers>();
        var pending=new List<long>();
        var reasons=new Dictionary<long,PendingReadReason>();
        void Defer(long aid,PendingReadReason reason){pending.Add(aid);reasons[aid]=reason;}
        NativeDirectoryPrefetch Finish(string issue,CreatorDirectory? result=null)=>
            new(prefetchOwner,user,expected,baseline,result??baseline,started,ct,patches,groups,pending,issue,trafficDetails,reasons,returned);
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
        bool SingleMember(long[] members,NativePost post)=>members.Count(a=>a==post.Aid)==1&&
            !members.Any(a=>a!=post.Aid&&videos.TryGetValue(a,out var v)&&ExistingOrder.Episode(v.Title)==post.Episode);
        if(confirmedParts!=null)foreach(var post in posts){
            if(!traffic.Contains(post.Aid)||!confirmedParts.TryGetValue(post.Aid,out var part)||part.Post!=post||
               post.Stage!="已公开入集并核序"||part.Verified==default||part.Verified>started||part.Cid<=0||part.Seconds<=0||
               !videos.TryGetValue(post.Aid,out var original)||!PriorTrafficEvidence(original)||
               baseline.Videos.Any(v=>v.Aid!=post.Aid&&v.Title==post.Title)||
               seasons[post.Collection].State!=0||!SingleMember(seasons[post.Collection].Members,post)||
               baseline.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid)))continue;
            confirmations.Add(post.Aid,part);
        }
        var clock=new DirectoryClock();
        async Task<bool> Verify(){
            if(!Current())return false;
            if((await Identity(ct).ConfigureAwait(false)).Uid!=uid)throw Expired();
            return Current();
        }
        if(!await Verify().ConfigureAwait(false))return Finish(changed);
        string issue="";
        var pages=new Dictionary<int,TrafficPage?>();
        var positions=traffic.Count==0?null:baseline.Videos.Select((v,i)=>(v.Aid,i)).ToDictionary(p=>p.Aid,p=>p.i);
        async Task<TrafficPage?> ReadPage(int page){
            if(pages.TryGetValue(page,out var known))return known;
            await clock.Wait(ct).ConfigureAwait(false);
            if(!Current())return null;
            var reply=await Get(Member+$"/x/web/archives?status=all&pn={page}&ps=50&coop=1&interactive=1",ct).ConfigureAwait(false);
            if(!Current())return null;
            return pages[page]=TrafficPage.Parse(reply,page,uid,positions!,traffic);
        }
        async Task<(DirectoryVideo? Video,PendingReadReason Issue)> ReadTraffic(NativeArchiveReadback row){
            if(row.Parts!=1)return (null,row.Parts==0?PendingReadReason.DetailPartsMissing:PendingReadReason.DetailMultipart);
            if(row.Cid is not >0)return (null,PendingReadReason.DetailCidMissing);
            if(positions==null||!positions.TryGetValue(row.Aid,out int index))return (null,PendingReadReason.ListIndexMissing);
            int number=index/50+1;
            var page=await ReadPage(number).ConfigureAwait(false);
            if(page==null)return (null,PendingReadReason.ListChanged);
            if(page.Issue!=PendingReadReason.None)return (null,page.Issue);
            if(!page.Targets.ContainsKey(row.Aid)){
                int next=page.Correction(index,number,baseline.Videos.Length);
                if(next==number||next<1||next>(page.Count+49)/50)return (null,PendingReadReason.ListAidMissing);
                var retry=await ReadPage(next).ConfigureAwait(false);
                if(retry==null)return (null,PendingReadReason.ListChanged);
                if(retry.Issue!=PendingReadReason.None)return (null,retry.Issue);
                if(retry.Count!=page.Count)return (null,PendingReadReason.ListChanged);
                page=retry;
            }
            var match=page.Match(row,confirmations.GetValueOrDefault(row.Aid),out var provenNormal);
            if(provenNormal)omittedParts.Add(row.Aid);
            return match;
        }
        foreach(var post in posts){
            progress?.Report($"定点核对稿件 {patches.Count+pending.Count+1} / {posts.Length}");
            await clock.Wait(ct).ConfigureAwait(false);
            if(!Current())return Finish(changed);
            long page=Volatile.Read(ref latestPage);
            var root=await Send(site,new(HttpMethod.Get,Member+"/x/vupre/web/archive/view?bvid="+Escape(post.Bvid)),
                ct,allowMissing:true).ConfigureAwait(false);
            if(root.ValueKind==JsonValueKind.Undefined||N(root,"code")==-404){
                Defer(post.Aid,PendingReadReason.Detail404);
                if(traffic.Contains(post.Aid)||!videos.ContainsKey(post.Aid)&&post.Stage=="已受理")continue;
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
                Defer(post.Aid,N(arc,"mid")==null?PendingReadReason.DetailMidMissing:
                    N(arc,"state")==null?PendingReadReason.DetailStateMissing:PendingReadReason.DetailStatusMissing);
                continue;
            }
            NativeArchiveReadback row;
            try{row=ParseOwnArchive(data,uid,post);}
            catch(InvalidDataException){issue="单稿身份或审核状态不完整，需要完整核对。";break;}
            var explanation=ArchiveExplanation(arc,data);
            var status=row.Status;
            var reason=ArchiveReason(status,explanation);
            bool focused=traffic.Contains(post.Aid);
            // The platform can keep a detail page long after an archive has
            // disappeared from the account list. It is not a new submission.
            if(row.State==-100||row.Status is "已删除" or "稿件已删除"){
                if(known){issue="目录内的稿件已显示删除，需要重新核对。";break;}
                Defer(post.Aid,PendingReadReason.DetailDeleted);
                continue;
            }
            if(focused&&(row.State is not (0 or -2 or -4)||row.ReviewPending||row.Status.Length==0)){
                Defer(post.Aid,row.ReviewPending||row.State is -30 or -1?PendingReadReason.DetailAuditing:
                    row.State is -60 or -6?PendingReadReason.DetailProcessing:
                    row.Status.Length==0?PendingReadReason.DetailStatusMissing:PendingReadReason.DetailStateOther);
                continue;
            }
            if(N(arc,"mid")!=uid||row.Status.Length==0||row.State==0&&row.Pending||reason.Length>4096){
                issue="单稿归属、审核状态或说明无法核实，需要完整核对。";break;
            }
            if(focused){
                var paired=await ReadTraffic(row).ConfigureAwait(false);
                if(paired.Video is not {} list){
                    Defer(post.Aid,paired.Issue);
                    continue;
                }
                if(omittedParts.Contains(row.Aid)&&!row.Normal)
                    row=row with{Status=FocusLabel(ArchiveReason(row.Status,row.Explanation)),Explanation=""};
                trafficDetails.Add(row.Aid,row);
                reason=list.Reason;
                var fields=reason.Split(" · ",2);
                status=fields[0];explanation=fields.Length>1?fields[1]:"";
            }
            // An unpaired detail response saying "开放浏览" cannot clear a
            // list-only distribution notice.
            else if(previousVideo!=null&&NativeReview.TrafficAffected(previousVideo.State,previousVideo.Reason)&&
                !NativeReview.TrafficAffected(row.State,reason)){
                if(!row.Normal){
                    issue="单稿与原目录的流量限制状态不一致，需要完整核对。";break;
                }
                // The precise owner/aid/BV/title read confirms it is public,
                // not that the list-only distribution notice was lifted.
                // Preserve both projections until the scheduled full sync.
                reason=previousVideo.Reason;
                var prior=reason.Split(" · ",2);
                status=prior[0];explanation=prior.Length>1?prior[1]:"";
            }
            if(!focused&&row.State is -2 or -4&&row.OwnerConfirmed&&!row.ReviewPending&&
                ArchiveReason(row.Status,row.Explanation)==reason)returned.Add(row.Aid,row);
            videos[row.Aid]=new(row.Aid,row.Bvid,row.Title,row.State,reason);
            var detail=new NativeDetail(row.Aid,row.Bvid,row.Title,row.State,status,explanation,row.Category,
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
        foreach(long aid in omittedParts){
            var post=confirmations[aid].Post;
            if(groups.TryGetValue(post.Collection,out var group)&&group.Members is {} ids&&SingleMember(ids,post)&&
               !videos.Values.Any(v=>v.Aid!=aid&&v.Title==post.Title))continue;
            // Do not publish even a display-only normal status if membership
            // changed between the owner detail and this round's group read.
            videos[aid]=baseline.Videos.Single(v=>v.Aid==aid);
            trafficDetails.Remove(aid);patches.Remove(aid);Defer(aid,PendingReadReason.ListGroupMismatch);
        }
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
        lock(membershipGate)return AdoptCurrentPrefetch(prefetch,ct);
    }
    bool AdoptCurrentPrefetch(NativeDirectoryPrefetch prefetch,CancellationToken ct){
        if(!prefetch.Owns(prefetchOwner,Account))throw Expired();
        if(!prefetch.Take(Directory,ct))return false;
        var newer=CurrentReadback;
        if(newer!=null&&(prefetch.Started<=newer.At||!newer.Collections.All(prefetch.CheckedGroup)))return false;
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
        // Rebuild both read-only reports on the new directory. Only the exact
        // original detail objects have part evidence; a patch never inherits it.
        ExistingPartOutline.BindPrefetch(newer?.View??Directory!,next,Account!.Uid,nextDetails,nextMembers,prefetch);
        details=nextDetails;
        members=nextMembers;
        MemberChecks=null;
        DirectoryTiming=$"定点核对稿件 {prefetch.Patches.Count} 份、合集 {groups.Count} 个，完整目录时间未变。";
        verifiedSlice=(next,prefetch);
        Directory=next;
        return true;
    }
}
