using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace
{
    DateTimeOffset nextReceiptInspection;
    async Task<CreatorReply> InspectCreatorReceipt(CreatorControlRequest request)
    {
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot){Workflow=CaptureWorkflowRuntime()};
        try{
            RequireArguments(request.Arguments,"aid");
            long aid=RequiredLong(request.Arguments,"aid",1,9_007_199_254_740_991);
            if(closed||client is not {} active||active.Account is not {} user)
                return Reply(false,"loginRequired","请先登录投稿账号。");
            if(CreatorProfile.Paused||active.Directory is not {} directory||DirectoryState(directory)!="current")
                return Reply(false,"notSynced","需要已同步且未暂停的账号目录。");
            using var db=new Store(RuntimePaths.Database);
            // Roll back even lazy table initialization by legacy readers.
            // Never keep a transaction open across a network await.
            T Preview<T>(Func<T> read){
                T result=default!;
                db.ReadHome(()=>result=read());
                return result;
            }
            var (post,reviews)=Preview(()=>(db.NativePosts(user.Uid).SingleOrDefault(p=>p.Aid==aid),
                LatestReviews(db.NativeReviews(user.Uid))));
            var review=reviews.GetValueOrDefault(aid);
            // This read-only set contains both unverified historical members and
            // confirmed originals. Execution still uses HistoricalRepairTargets.
            var sent=post==null&&review==null?db.PendingHistoricalEdits(user.Uid)
                .SingleOrDefault(h=>h.Target.Original.Aid==aid):null;
            var historical=sent?.Target??(post==null&&review==null?Preview(()=>db.HistoricalInspectionTargets(user.Uid,directory))
                .SingleOrDefault(r=>r.Original.Aid==aid):null);
            if(sent!=null)(post,review)=(sent.Post,sent.Review);
            else if(historical!=null)(post,review)=historical.InspectionKeys();
            if((post==null)!=(review==null))
                return Reply(false,"unknown","本账号没有这份稿件的唯一回执或可核实的公开历史。");
            if(VerificationPending)return Reply(false,"deferred",VerificationLabel);
            using var turn=DateTimeOffset.UtcNow<nextReceiptInspection?null:ownerReads.TryBegin();
            if(turn==null)
                return Reply(false,"deferred","请稍后再定点查询，当前回执未变更。");
            nextReceiptInspection=DateTimeOffset.UtcNow.AddSeconds(3);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if(post==null||review==null){
                var member=await active.InspectPublicMemberAsync(db,user.Uid,directory,aid,timeout.Token);
                if(member==null)return Reply(false,"unknown","未找到本账号的唯一回执或可核对的分 P 合集成员。");
                if(closed||client!=active||user!=active.Account||directory!=active.Directory||
                   Preview(()=>db.NativePosts(user.Uid).Any(p=>p.Aid==aid)||db.NativeReviews(user.Uid).Any(r=>r.Aid==aid)))
                    return Reply(false,"stale","检查期间账号或稿件已变化。");
                return Reply(true,"ok","已核对公开的历史成员，仅供查看。没有建立新的本机投稿记录。",
                    new{source="public_member_inspection",observedAt=DateTimeOffset.UtcNow,inspection=member});
            }
            if(historical==null&&review.PendingEdit==null&&NativeRepairPlan.Complete(directory)&&
               !directory.Videos.Any(v=>v.Aid==aid||v.Bvid==post.Bvid)&&
               !directory.Seasons.Any(s=>s.Members.Contains(aid))){
                if(!await active.RemovalReadGate.WaitAsync(0,timeout.Token))
                    return Reply(false,"deferred","本轮缺失回执正在核对，稍后查看结果。");
                try{
                    var noticeChecks=new List<RemovalReasonTag>();
                    var observation=await active.ReadRemovedObservationAsync(post,timeout.Token,noticeChecks);
                    if(closed||client!=active||user!=active.Account||directory!=active.Directory||
                       Preview(()=>!db.NativePosts(user.Uid).Contains(post)||!db.NativeReviews(user.Uid).Contains(review)))
                        return Reply(false,"stale","检查期间账号或稿件已变化。");
                    return Reply(true,"ok",observation.Evidence.Summary+"。只读核对，不改变排片。",new{
                        source="missing_archive_inspection",observedAt=DateTimeOffset.UtcNow,
                        receipt=ReceiptRow(post,directory,reviews),
                        inspection=new{result=observation.Result.ToString(),code=observation.Code.ToString(),
                            observation.ApiCode,observation.ArchiveState,status=observation.StatusCode.ToString(),observation.Evidence,
                            priorNotice=observation.PriorNotice,noticeChecks}
                    });
                }finally{active.RemovalReadGate.Release();}
            }
            var read=await active.InspectOriginalAsync(post,review,timeout.Token);
            if(closed||client!=active||user!=active.Account||directory!=active.Directory||
               Preview(()=>sent!=null?!db.PendingHistoricalEdits(user.Uid).Contains(sent):
                historical!=null?!db.HistoricalInspectionTargets(user.Uid,directory).Contains(historical):
               !db.NativePosts(user.Uid).Contains(post)||!db.NativeReviews(user.Uid).Contains(review)))
                return Reply(false,"stale","读取期间账号或回执变化，请重新核对。");
            // This owner read is diagnostic. Reflect a stronger decision in this
            // response only. It must not write a review or confer a permission.
            if(historical==null&&read is {OwnerConfirmed:true,OwnerLinkMatches:true,State:-4,PendingReview:false}&&
               review.PendingEdit==null&&review.Action!=NativeReview.SexualHold&&
               directory.Videos.Any(x=>x.State==-4&&x.Aid==aid&&x.Bvid==post.Bvid&&x.Title==post.Title)){
                var reason=read.ReasonCode switch{
                    "rights_complaint"=>"原稿详情已确认权利投诉",
                    "copyright_restricted"=>NativeReview.OriginalCopyrightRestriction,
                    "publication_restricted"=>NativeReview.OriginalPublicationRestriction,
                    _=>null};
                if(reason!=null)reviews=new Dictionary<long,NativeReview>{{aid,review with{Reason=reason}}};
            }
            return Reply(true,"ok","已读取该稿详情和编辑条件。查询不改变稿件、登录和本地排片。",new{
                source="creator_archive_detail",observedAt=DateTimeOffset.UtcNow,
                receipt=historical==null?ReceiptRow(post,directory,reviews):null,inspection=read,
                historicalOrigin=historical==null?null:new{historical.Collection,historical.Episode,historical.Evidence},
                pendingEdit=review.PendingEdit!=null,expectedCidMatched=review.PendingEdit is {} pending&&pending.Cid==read.Cid
            });
        }catch(ArgumentException){return Reply(false,"invalid","仅支持一个有效的稿件 AID。");}
        catch(Exception error)when(error is not OutOfMemoryException){
            if(NativeCreator.RequiresPause(error))nextReceiptInspection=DateTimeOffset.UtcNow.AddMinutes(30);
            return Reply(false,NativeCreator.NeedsLogin(error)?"loginRequired":NativeCreator.RequiresPause(error)?"deferred":"unavailable",
                "本次未能完整核实稿件身份、权限和状态。未作变更。");
        }
    }

    internal CreatorReply? HandleMcpAccountControl(CreatorControlRequest request)
    {
        if (request.Operation is not ("get_creator_account" or "list_creator_collections" or "list_creator_receipts" or "list_membership_audit"))
            return null;

        CreatorReply Reply(bool ok, string state, string message, object? snapshot = null) =>
            new(ok, state, message, client?.Account is not null, slot is not null,
                running is not null || controlling, submit.IsEnabled, queue.Current?.Episode ?? 0, receiptCount, snapshot)
            { Workflow = CaptureWorkflowRuntime() };

        try
        {
            if (request.Operation == "list_membership_audit")
            {
                var page = MembershipAuditPage(request.Arguments);
                return Reply(page.Ok,page.State,page.Message,page.Snapshot);
            }
            if (request.Operation == "get_creator_account")
            {
                RequireArguments(request.Arguments);
                var owner = client?.Account;
                var directory = client?.ObservedDirectory;
                NativePost[] posts = [];
                NativeReview[] reviews = [];
                if (owner is not null)
                {
                    (posts,reviews) = ReadAccountPage(owner.Uid,db=>(db.NativePosts(owner.Uid),db.NativeReviews(owner.Uid)));
                }

                string directoryState = DirectoryState(directory);
                var index=new NativeReceiptIndex(directory);
                string[] receiptStates = posts.Select(post => NormalizeOnlineState(index.View(post).Online)).ToArray();
                return Reply(true, "ok", owner is null ? "已读取投稿账号状态；当前未登录。" :
                    directoryState == "current" ? "已读取当前账号与完整目录状态。" :
                    $"已读取当前账号；目录状态为 {directoryState}，不能据此判断账号中没有稿件或合集。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(owner),
                    directory = DirectorySummary(owner?.Uid, directory, directoryState),
                    localReceipts = new
                    {
                        total = owner is null ? (int?)null : posts.Length,
                        reviewRecords = owner is null ? (int?)null : reviews.Length,
                        states = owner is null ? null : receiptStates.GroupBy(x => x, StringComparer.Ordinal)
                            .OrderBy(x => x.Key, StringComparer.Ordinal)
                            .Select(x => new { state = x.Key, count = x.Count() }).ToArray()
                    }
                });
            }

            if (request.Operation == "list_creator_collections")
            {
                RequireArguments(request.Arguments, "offset", "limit");
                int offset = RequiredInteger(request.Arguments, "offset", 0, int.MaxValue);
                int limit = RequiredInteger(request.Arguments, "limit", 1, 50);
                var owner = client?.Account;
                var directory = client?.ObservedDirectory;
                if (owner is null || directory is null)
                    return Reply(false, owner is null ? "loginRequired" : "notSynced",
                        owner is null ? "请先登录投稿账号；当前列表不是空目录。" : "当前账号尚无同步目录；无法判断账号中是否有合集。",
                        new
                        {
                            source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                            account = AccountSummary(owner), directory = DirectorySummary(owner?.Uid, directory),
                            total = (int?)null, offset, limit, has_more = false, items = Array.Empty<object>()
                        });

                var (posts,storedReviews) = ReadAccountPage(owner.Uid,db=>(db.NativePosts(owner.Uid),db.NativeReviews(owner.Uid)));
                var reviews = LatestReviews(storedReviews);
                var collections = directory.Seasons.OrderBy(x => x.Id).ToArray();
                int start = Math.Min(offset, collections.Length);
                var videos=new NativeReceiptIndex(directory);
                var byCollection=posts.ToLookup(p=>p.Collection);
                var byReview=reviews.Values.ToLookup(r=>r.Collection);
                var page = collections.Skip(start).Take(limit).Select(group =>
                    CollectionRow(group,videos,byCollection,byReview)).ToArray();
                string directoryState = DirectoryState(directory);
                string version = DirectoryVersion(owner.Uid, directory);
                return Reply(true, "ok", directoryState == "current" ? "已读取当前内存中的合集与核验状态。" :
                    $"已返回本机最近一次目录（{directoryState}）；请同步后再据此处理合集。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(owner), directory = DirectorySummary(owner.Uid, directory, directoryState, version),
                    expected_version = version,
                    total = collections.Length, offset = start, limit, has_more = start + page.Length < collections.Length, items = page
                });
            }

            RequirePagedReceiptArguments(request.Arguments, out int receiptOffset, out int receiptLimit, out long? collectionFilter);
            var receiptOwner = client?.Account;
            var receiptDirectory = client?.ObservedDirectory;
            if (receiptOwner is null)
                return Reply(false, "loginRequired", "请先登录本人投稿账号；无法安全读取其他账号的本机回执。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(null), directory = DirectorySummary(null, receiptDirectory),
                    total = (int?)null, offset = receiptOffset, limit = receiptLimit, has_more = false, items = Array.Empty<object>()
                });

            {
                string directoryState = DirectoryState(receiptDirectory);
                string? version = receiptDirectory is null ? null : DirectoryVersion(receiptOwner.Uid, receiptDirectory);
                var (total,page) = ReadAccountPage(receiptOwner.Uid,db=>{
                    var posts=db.NativePosts(receiptOwner.Uid)
                        .Where(x=>collectionFilter is null||x.Collection==collectionFilter.Value)
                        .OrderByDescending(x=>x.Updated).ThenBy(x=>x.Collection).ThenBy(x=>x.Episode).ThenBy(x=>x.Aid)
                        .ToArray();
                    var selected=posts.Skip(receiptOffset).Take(receiptLimit).ToArray();
                    var latestReviews=LatestReviews(db.NativeReviews(receiptOwner.Uid));
                    var missing=db.MissingReceiptDiagnostics(receiptOwner.Uid).ToDictionary(m=>m.Aid);
                    var progress=db.ReadPartProgressPage(selected);
                    var index=NativeReceiptIndex.ForJournal(receiptDirectory,directoryState=="current");
                    var revisions=new ReceiptReviewIndex(receiptDirectory,db.RemovedSplitReady);
                    return (posts.Length,selected
                        .Select(post=>IndexedReceiptRow(post,index,revisions,latestReviews,directoryState,
                            directoryState=="current"&&receiptDirectory!=null?
                                handoff.Latest(post,receiptDirectory.Captured,DateTimeOffset.UtcNow):null,
                            missing.GetValueOrDefault(post.Aid),progress.GetValueOrDefault(post))).ToArray());
                });
                int start = Math.Min(receiptOffset,total);
                return Reply(true, "ok", directoryState == "current" ? "已读取本账号限定页内的投稿回执。" :
                    $"已读取本账号本机回执；平台目录为 {directoryState}，在线审核和入集状态需要重新同步。", new
                {
                    source = "live_desktop_memory", current = true, observedAt = DateTimeOffset.UtcNow,
                    account = AccountSummary(receiptOwner), directory = DirectorySummary(receiptOwner.Uid, receiptDirectory, directoryState, version),
                    expected_version = version,
                    filter = new
                    {
                        collection_id = collectionFilter,
                        collection_found = collectionFilter is null || receiptDirectory?.Seasons.Count(x => x.Id == collectionFilter.Value) == 1
                    },
                    total, offset = start, limit = receiptLimit, has_more = start + page.Length < total, items = page
                });
            }
        }
        catch (ArgumentException ex)
        {
            return Reply(false, "invalid", ex.Message);
        }
        catch (InvalidDataException)
        {
            return Reply(false, "unavailable", "账号目录或本机回执数据无法安全核验；请重新同步后重读。");
        }
        catch (InvalidOperationException)
        {
            return Reply(false, "stale", "账号、目录或本机回执状态已变化；请重新读取当前页。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or FormatException or JsonException)
        {
            return Reply(false, "unavailable", "本机账号目录或回执暂不可读；请检查工作台状态后重读。");
        }
    }

    // Only the dispatcher owns this connection. No account data, decisions,
    // authentication results or WAL snapshots survive from one page to the next.
    Store.WorkerPoll? accountReader;
    DispatcherTimer? releaseAccountReader;
    (long Uid,string File) readerOwner;
    void CloseAccountReader()
    {
        releaseAccountReader?.Stop();
        accountReader?.Dispose();
        accountReader=null;
        readerOwner=default;
    }
    T ReadAccountPage<T>(long uid,Func<Store,T> project)
    {
        Dispatcher.VerifyAccess();
        if(closed||uid<=0||client?.Account?.Uid!=uid)throw new InvalidOperationException("账号已变化");
        var key=(Uid:uid,File:RuntimePaths.Database);
        if(key!=readerOwner)CloseAccountReader();
        try
        {
            readerOwner=key;
            accountReader??=new Store.WorkerPoll(key.File);
            var db=accountReader.Next(out _);
            // One snapshot for related tables. Roll back even lazy schema creation.
            T result=default!;
            db.ReadHome(()=>result=project(db));
            if(releaseAccountReader is null)
            {
                releaseAccountReader=new DispatcherTimer(DispatcherPriority.Background,Dispatcher)
                    {Interval=TimeSpan.FromSeconds(5)};
                releaseAccountReader.Tick+=(_,_)=>CloseAccountReader();
            }
            releaseAccountReader.Stop();
            releaseAccountReader.Start();
            return result;
        }
        catch
        {
            CloseAccountReader();
            throw;
        }
    }

    // Read only the view model already computed by the normal journal update.
    // A query must never trigger a plan, account sync, network call or write.
    (bool Ok,string State,string Message,object Snapshot) MembershipAuditPage(JsonElement args)
    {
        if (args.ValueKind!=JsonValueKind.Object) throw new ArgumentException("arguments 必须为对象。");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach (var prop in args.EnumerateObject())
            if (prop.Name is not ("offset" or "limit" or "collection_id" or "aid" or "state" or "query")||!names.Add(prop.Name))
                throw new ArgumentException("arguments 含有重复或不支持的字段。");
        int offset=RequiredInteger(args,"offset",0,int.MaxValue),limit=RequiredInteger(args,"limit",1,50);
        long? Id(string field)=>names.Contains(field)?RequiredLong(args,field,1,9_007_199_254_740_991):null;
        long? collection=Id("collection_id"),aid=Id("aid");
        string state=names.Contains("state")?RequiredString(args,"state",32):"all";
        if (!membershipAuditStates.Contains(state)) throw new ArgumentException("不支持此入集状态。");
        string query=names.Contains("query")?RequiredString(args,"query",128,true).Trim():"";
        var words=CreatorVisual.Terms(query);
        var owner=closed?null:client?.Account;
        var directory=owner==null?null:client?.ObservedDirectory;
        object Unavailable()=>new{source="live_desktop_memory",current=false,account=AccountSummary(owner),
            total=(int?)null,offset,limit,has_more=false,items=Array.Empty<object>()};
        if (owner==null)return(false,"loginRequired","请先登录投稿账号。",Unavailable());
        if (directory==null)return(false,"notSynced","当前账号尚未同步目录。",Unavailable());
        if (membershipAuditLoading||membershipAuditCache is not {} cache||!ReferenceEquals(cache.Owner,owner)||
            !ReferenceEquals(cache.Directory,directory)||!ReferenceEquals(membershipAuditDirectory,directory))
            return(false,membershipAuditLoading?"loading":"unavailable","当前目录的查漏结果尚未就绪，不能据此判断没有遗漏。",Unavailable());
        string status=AuditExpired(directory)?"stale":cache.DirectoryStatus;
        bool current=status=="current";
        string Code(MembershipAuditDisplay row)=>current?row.Code:"unverified";
        string Reason(MembershipAuditDisplay row)=>current?row.Reason:status=="stale"?"账号目录已过期":"账号目录尚不完整";
        bool Matches(MembershipAuditDisplay row){
            if (aid!=null&&row.Video.Aid!=aid||collection!=null&&row.Collection!=collection&&row.Actual!=collection)return false;
            if (current?!AuditMatches(row,state):state is not ("all" or "unverified"))return false;
            return words.All(row.Matches);
        }
        var results=state=="all"&&collection==null&&aid==null&&words.Length==0?cache.Rows:cache.Rows.Where(Matches).ToArray();
        int start=Math.Min(offset,results.Length);
        // The desktop pipe has a 256 KiB limit including escaped CJK text
        // and workflow metadata. Keep a full page safe even for long titles.
        const int titleLimit=256,collectionTitleLimit=128;
        var page=results.Skip(start).Take(limit).Select(row=>new{
            aid=row.Video.Aid,bvid=SafeLabel(row.Bvid,12),title=SafeLabel(row.Title,titleLimit),
            titleTruncated=row.Title.Length>titleLimit,episode=row.Episode>0?(int?)row.Episode:null,
            videoState=row.Video.State,targetCollectionId=row.Collection>0?(long?)row.Collection:null,
            observedCollectionId=row.Actual>0?(long?)row.Actual:null,observedCollectionTitle=SafeLabel(row.ActualTitle,collectionTitleLimit),
            observedCollectionTitleTruncated=row.ActualTitle.Length>collectionTitleLimit,
            observedPosition=row.Position>0?(int?)row.Position:null,orderState=current?row.Order:"unverified",
            duplicateEpisode=current?(bool?)row.DuplicateEpisode:null,
            collectionMissing=current&&row.Collection>0?(bool?)row.CollectionMissing:null,
            lockDecision=current?row.LockDecision:null,
            membershipState=!current?"unverified":row.Actual<=0?"unassigned":row.Collection<=0?"assigned":
                row.Actual==row.Collection?"target":"other",
            receiptStage=row.Receipt.Length==0?null:NormalizeReceiptStage(row.Receipt),
            state=Code(row),label=current?row.State:MembershipLabel(Code(row)),reason=Reason(row),
            planReady=current&&row.PlanReady,planBlocker=current?row.Blocked:Reason(row)
        }).ToArray();
        var counts=cache.StateCounts;
        var reasons=cache.ReasonCounts;
        if(!current){
            var outdated=EmptyAuditCounts();
            outdated["unverified"]=cache.Rows.Length;
            counts=outdated;
            reasons=cache.Rows.Length==0?new Dictionary<string,int>():
                new Dictionary<string,int>{{Reason(cache.Rows[0]),cache.Rows.Length}};
        }
        if(!ReferenceEquals(client?.Account,owner)||!ReferenceEquals(client.ObservedDirectory,directory))
            return(false,"stale","账号或目录已变更，请重新读取。",Unavailable());
        return(true,"ok",current?"已读取入集查漏缓存，未触发平台刷新。":"最近目录已过期或不完整，不能据此判断遗漏。",new{
            source="live_desktop_memory",current,observedAt=cache.At,account=AccountSummary(owner),
            directory=new{state=status,complete=current,capturedAt=directory.Captured,version=cache.Version,
                videoCount=directory.Videos.Length,collectionCount=directory.Seasons.Length,pageCount=directory.Pages},
            expected_version=current?cache.Version:null,
            summary=new{totalVideos=cache.Rows.Length,publicUnassignedCount=current?(int?)cache.PublicUnassigned:null,
                unmatchedPendingReceipts=cache.PendingOutsideDirectory,
                stateCounts=counts,reasonCounts=reasons,incidents=current?IncidentSummary(cache.Incidents):null},
            filter=new{collection_id=collection,aid,state,query},total=results.Length,offset=start,limit,has_more=start+page.Length<results.Length,items=page
        });
    }

    static void RequirePagedReceiptArguments(JsonElement arguments, out int offset, out int limit, out long? collectionId)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("arguments 必须为对象。");
        bool hasCollection = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (property.Name is not ("offset" or "limit" or "collection_id") || !seen.Add(property.Name))
                throw new ArgumentException("arguments 含有重复或不支持的字段。");
            hasCollection |= property.Name == "collection_id";
        }
        if (!seen.Contains("offset") || !seen.Contains("limit"))
            throw new ArgumentException("arguments 缺少必需字段。");
        offset = RequiredInteger(arguments, "offset", 0, int.MaxValue);
        limit = RequiredInteger(arguments, "limit", 1, 50);
        collectionId = hasCollection ? RequiredLong(arguments, "collection_id", 0, 9_007_199_254_740_991) : null;
        if (collectionId == 0) collectionId = null;
    }

    object AccountSummary(NativeIdentity? owner) => new
    {
        loggedIn = owner is not null,
        displayName = SafeLabel(owner?.Name, 128),
        postingAuthorized = owner is not null && slot is not null,
        workflowBusy = running is not null || controlling
    };

    static object DirectorySummary(long? uid, CreatorDirectory? directory, string? observedState=null, string? observedVersion=null)
    {
        string state = uid is null && directory is not null ? "account_unavailable" : observedState??DirectoryState(directory);
        return new
        {
            state, complete = state == "current", capturedAt = directory?.Captured,
            version = uid is > 0 && directory is not null ? observedVersion??DirectoryVersion(uid.Value, directory) : null,
            videoCount = directory?.Videos.Length, collectionCount = directory?.Seasons.Length,
            pageCount = directory?.Pages
        };
    }

    static string DirectoryState(CreatorDirectory? directory)
    {
        if (directory is null) return "not_synced";
        var age = DateTimeOffset.UtcNow - directory.Captured;
        if (age < TimeSpan.Zero || age > TimeSpan.FromMinutes(40)) return "stale";
        return NativeRepairPlan.Complete(directory) ? "current" : "incomplete";
    }

    internal static object CollectionRow(DirectorySeason group, NativeReceiptIndex directory,
        ILookup<long,NativePost> posts, ILookup<long,NativeReview> reviews)
    {
        var videos = group.Members.Distinct().Select(directory.UniqueVideo).OfType<DirectoryVideo>().ToArray();
        var memberReviews = reviews[group.Id];
        return new
        {
            id = group.Id, title = SafeLabel(group.Title, 1024), state = CollectionState(group.State),
            reportedCount = group.Count, observedMemberCount = group.Members.Length,
            directoryComplete = directory.Verified(group.Id),
            statusCounts = new
            {
                published = videos.Count(x => x.State == 0 && !NativeReview.TrafficAffected(x.State, x.Reason)),
                trafficAffected = videos.Count(x => NativeReview.TrafficAffected(x.State, x.Reason)),
                underReview = videos.Count(x => x.State is -1 or -30 or -60 or -6),
                returned = videos.Count(x => x.State == -2), locked = videos.Count(x => x.State == -4),
                selfVisible = videos.Count(x => x.State == -50), unknown = videos.Count(x => x.State is not (0 or -1 or -2 or -4 or -30 or -60 or -6 or -50))
            },
            localReceipts = posts[group.Id].Count(),
            review = new
            {
                records = memberReviews.Count(), pendingRevision = memberReviews.Count(x => x.CanSubmitRevision),
                passed = memberReviews.Count(x => x.Passed), restricted = memberReviews.Count(x => x.Restricted),
                pendingEpisodeSplit = memberReviews.Count(x => x.PendingEpisodeSplit),
                stopped = memberReviews.Count(x => !x.PendingEpisodeSplit&&x.Action is NativeReview.Stop or NativeReview.SexualHold)
            }
        };
    }

    // Read-only eligibility for the current receipt. An upload still requires
    // its own active grant, series policy, verified media and submission checks.
    internal sealed class ReceiptReviewIndex(CreatorDirectory? source,
        Func<NativeReview,CreatorDirectory,bool>? splitProof=null)
    {
        Dictionary<string,long>? titles;
        bool TitleConflict(NativePost post,long? expected){
            if(source==null)return true;
            if(titles==null){
                titles=new(source.Videos.Length,StringComparer.Ordinal);
                foreach(var video in source.Videos)
                    if(!titles.TryAdd(video.Title,video.Aid))titles[video.Title]=0;
            }
            return titles.TryGetValue(post.Title,out var aid)&&aid!=expected;
        }
        internal MissingReceiptDiagnostic? CurrentAbsence(NativePost post,NativeReceiptIndex index,
            MissingReceiptDiagnostic? info,ReviewHandoff.Observation? latest)=>
            info!=null&&source!=null&&post.Updated<source.Captured&&latest==null&&info.Describes(post)&&
            index.NoTrace(post)&&!TitleConflict(post,null)?info:null;
        internal NativeReceiptView? AbsentHold(NativePost post,NativeReceiptIndex index,NativeReview? review,
            MissingReceiptDiagnostic? missing=null,ReviewHandoff.Observation? latest=null){
            if(source==null||post.Updated==default||post.Updated>=source.Captured||
               review==null||latest!=null||!index.NoTrace(post))return null;
            // A conflicting title cannot prove removal. A documented stop
            // remains in force for the exact local receipt.
            return MissingReviewProtection(post,index,review,CurrentAbsence(post,index,missing,latest));
        }
        // Only use a complete current directory, as for ApplyAbsence. A
        // matching explicit review survives removal of the transient probe.
        internal bool ConfirmedRemoval(NativePost post,NativeReceiptIndex index,NativeReview? review,
            MissingReceiptDiagnostic? missing=null,ReviewHandoff.Observation? latest=null)=>
            source!=null&&post.Updated!=default&&post.Updated<source.Captured&&
            post.Stage is "已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"&&
            review!=null&&index.NoTrace(post)&&latest==null&&
            (review.NewSplitSubmission?
                SameReceiptReview(post,review)&&index.Verified(post.Collection)&&index.Collection(post.Collection)?.State==0&&
                !TitleConflict(post,null)&&
                (missing?.Describes(post)!=true||missing is {Result:"Protected",Code:"RemovedSplitReturn" or "RetainedParts" or "Sexual"})&&
                // This is the same database-backed proof as the queue scan.
                // Absence, the old explanation and a saved preview are insufficient.
                splitProof?.Invoke(review,source)==true:
                review.Reason==NativeReview.ConfirmedRemoval&&missing?.Describes(post)!=true&&
                CanRevise(post,index,review,null,true,latest,null));
        internal bool CanRevise(NativePost post,NativeReceiptIndex index,NativeReview? review,
            DirectoryVideo? observed,bool absent,ReviewHandoff.Observation? latest,MissingReceiptDiagnostic? missing)
        {
            if(source==null||review is not {CanSubmitRevision:true}||!SameReceiptReview(post,review)||
               !index.Verified(post.Collection)||index.Collection(post.Collection)?.State!=0||
               missing!=null||latest!=null&&(latest.PlatformState!=observed?.State||latest.Bvid!=post.Bvid||latest.Title!=post.Title)||
               observed==null&&(!absent||review.Reason!=NativeReview.ConfirmedRemoval)||
               observed!=null&&(review.Reason==NativeReview.ConfirmedRemoval||NativeReview.SubmissionForbidden(observed.Reason)))
                return false;
            if(TitleConflict(post,observed?.Aid)||observed!=null&&index.InAnotherCollection(post))return false;
            // Exact/NoTrace already checked AID and BV on the full directory.
            // Title and collection conflicts were resolved above. Run the
            // shared review rules on this identity without rescanning the list.
            return Store.AutomaticReview(review,source with{Videos=observed==null?[]:[observed],Seasons=[]});
        }
    }
    static object ReceiptRow(NativePost post, CreatorDirectory? directory, IReadOnlyDictionary<long, NativeReview> reviews,
        string? directoryState=null,ReviewHandoff.Observation? latest=null,MissingReceiptDiagnostic? missing=null)
    {
        directoryState??=DirectoryState(directory);
        return IndexedReceiptRow(post,NativeReceiptIndex.ForJournal(directory,directoryState=="current"),
            new ReceiptReviewIndex(directory),reviews,directoryState,latest,missing);
    }
    static object IndexedReceiptRow(NativePost post, NativeReceiptIndex index,ReceiptReviewIndex revisions,
        IReadOnlyDictionary<long,NativeReview> reviews,
        string directoryState,ReviewHandoff.Observation? latest,MissingReceiptDiagnostic? missing,NativePartProgressRead? parts=null)
    {
        var view = index.View(post);
        var group = index.Collection(post.Collection);
        var review = reviews.GetValueOrDefault(post.Aid);
        if(review!=null&&!SameReceiptReview(post,review))review=null;
        string reviewState = NormalizeReviewState(review);
        var observed = directoryState=="current"?index.Exact(post):null;
        if(review?.PendingEpisodeSplit==true&&review.AutoSplit is {} pending)
            reviewState=observed is {State:-2}&&observed.Reason==review.Reason&&
                Store.FallbackReceipt(review,post,pending)?"episode_split_pending":"series_split_check";
        var absent=directoryState=="current"&&index.NoTrace(post);
        missing=absent?revisions.CurrentAbsence(post,index,missing,latest):null;
        var held=absent?revisions.AbsentHold(post,index,review,missing,latest):null;
        bool removed=held==null&&absent&&revisions.ConfirmedRemoval(post,index,review,missing,latest);
        // Keep the platform field free of local interpretations. Add the
        // same evidence-based grouping the desktop uses as a separate field.
        var displayed=held??(removed?RemovedRevisionView(view,review!):missing==null?view:ApplyAbsence(view,post,index,missing));
        var groupKey=directoryState=="current"?HomeReceiptKey(displayed):null;
        bool publicationRestricted=NativeReview.SubmissionForbidden(review?.Reason)||
            held!=null&&missing is {Result:"Protected",Code:"Copyright",ConfirmedRights:true};
        var lockDecision=observed is {State:-4}?LockCode(post,review):null;
        if(lockDecision=="lock_check"&&review?.PendingEdit==null)reviewState="lock_check";
        if(groupKey=="protected"&&review?.PendingEdit==null&&review?.Action!=NativeReview.SexualHold)
            reviewState=publicationRestricted?"publication_restricted":"removal_protected";
        bool inCollection = index.IsMember(post);
        bool membershipKnown = index.Verified(post.Collection);
        return new
        {
            collectionId = post.Collection, collectionTitle = SafeLabel(group?.Title, 1024),
            collectionState = CollectionState(group?.State),
            collectionDirectoryComplete = membershipKnown,
            focusedRead=latest==null?null:new{latest.PlatformState,latest.CheckedAt,adopted=false},
            platformState=observed?.State, statusLabel=observed==null?null:NativeCreator.StatusKey(observed),
            membershipState = !membershipKnown || observed==null
                ? "unverified" : inCollection ? "member" : "not_member",
            episode = post.Episode, title = SafeLabel(post.Title, 1024), aid = post.Aid > 0 ? post.Aid : (long?)null,
            bvid = post.Bvid.Length == 12 && post.Bvid.StartsWith("BV", StringComparison.Ordinal) && post.Bvid.All(char.IsAsciiLetterOrDigit) ? post.Bvid : null,
            localStage = NormalizeReceiptStage(post.Stage), onlineState = NormalizeOnlineState(view.Online),
            absenceCheck=missing,workbenchStatus=groupKey=="protected"?displayed.Online:null,
            workbenchGroup=groupKey,workbenchLabel=groupKey==null?null:ReceiptTitle(groupKey),
            updatedAt = post.Updated, directoryState,
            localPartProgress=PartProgressSummary(parts),
            review = new
            {
                state = reviewState, attempt = review?.Attempt, passed = review?.Passed, restricted = review?.Restricted,
                lockDecision,canSubmitRevision = removed||lockDecision==null&&observed!=null&&revisions.CanRevise(post,index,review,observed,absent,latest,missing),
                removalConfirmed=removed,
                seriesSplitLevel=review?.SeriesRound?.Level,
                seriesNextLevel=lockDecision==null&&groupKey!="protected"&&review is {SeriesRound:not null,Action:NativeReview.ReplacedAction}?review.NextAttempt:(int?)null,
                hadPublicReceipt=review?.HadPublicReceipt, pendingEdit=review?.PendingEdit!=null,
                editAccepted=review?.PendingEdit?.Accepted, renderAttached=review?.Output.Length>0,
                editStage=review?.Edit?.Phase, publicationRestricted
            }
        };
    }

    static IReadOnlyDictionary<long, NativeReview> LatestReviews(IEnumerable<NativeReview> rows) =>
        rows.GroupBy(x => x.Aid).Where(x => x.Key > 0).ToDictionary(x => x.Key, x => x.First());

    static string NormalizeReviewState(NativeReview? review)
    {
        if (review is null) return "none";
        if (review.PendingEdit is {} pending) return pending.Accepted?"edit_accepted":"edit_unconfirmed";
        if (review.Action==NativeReview.SexualHold)return "sexual_hold";
        if (NativeReview.SubmissionForbidden(review.Reason))return "publication_restricted";
        if (review.Restricted)return "traffic_affected";
        if (review.Passed&&review.Action==NativeReview.Public) return "passed";
        if (review is {SeriesRound:not null,Action:NativeReview.ReplacedAction})return "series_split_revision";
        if (review.Action.StartsWith("分 P ",StringComparison.Ordinal)||review.Action.StartsWith("整部分 P ",StringComparison.Ordinal))
            return "series_split_check";
        return review.Action switch
        {
            NativeReview.SexualHold => "sexual_hold",
            NativeReview.Stop => "stopped",
            NativeReview.Repair => "repair_due",
            NativeReview.First => "extension_1",
            NativeReview.Second => "extension_2",
            "待回查" or "编辑已受理" => "awaiting_review",
            "末次投稿待核" or "末次投稿回执待核" => "receipt_check",
            "身份待核" or "同集历史稿件待核" => "identity_check",
            "状态待核" => "status_check",
            NativeReview.Final => "final_attempt",
            NativeReview.ReplacedAction => "replacement_ready",
            _ => "unknown"
        };
    }

    static string NormalizeReceiptStage(string value) => value switch
    {
        "已公开入集并核序" => "published_ordered", "提交待核" => "submission_pending",
        "已受理" => "accepted", "等待排序" => "awaiting_order", "入集待核" => "membership_check",
        "排序待核" => "order_check", "已公开" => "published", "未提交，待复核" => "pre_submit_interrupted",
        "传输中" => "transmitting", "已手动加入" => "manually_added", "手动移出待核" => "manual_removal_check",
        "已替换" => "replaced", "已取消" => "cancelled", _ => "other"
    };

    static string NormalizeOnlineState(string value) => value switch
    {
        "尚未提交" => "not_submitted", "未提交，待复核" => "pre_submit_interrupted",
        "未确认受理" => "submission_uncertain", "等待回查" or "目录待同步" => "lookup_pending", "身份待核" => "identity_mismatch",
        "状态待核" => "status_unknown", "退回" => "returned", "锁定" => "locked", "仅自见" => "self_visible",
        "审核中" => "under_review", "转码中" => "transcoding", "处理中" => "processing",
        "已公开 · 已入集" => "published_in_collection", "已公开 · 待核入集" => "published_membership_pending",
        _ when value.StartsWith("公开限流", StringComparison.Ordinal) => "traffic_affected", _ => "unknown"
    };

    static string CollectionState(int? state) => state switch
    {
        0 => "active", null => "unknown", -2 => "returned", -4 => "locked", -30 => "under_review",
        -60 => "transcoding", -6 => "processing", -50 => "self_visible", _ => "unknown"
    };

    static string SafeLabel(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string clean = new string(value.Where(c => !char.IsControl(c)).Take(maximum).ToArray()).Trim();
        return clean.Length>0&&char.IsHighSurrogate(clean[^1])?clean[..^1]:clean;
    }
}
