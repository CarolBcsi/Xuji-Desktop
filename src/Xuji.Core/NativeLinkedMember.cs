using System.Text.Json;

namespace Xuji.Core;

// A pair must be established by the accepted replacement receipt, never by title alone.
internal sealed record NativeLinkedMember(NativePost Previous,NativePost Current,NativeReview Prior,NativeReview Review){
    internal bool ReturnedSplit {get;init;}
    static bool Same(NativePost post,NativeReview review)=>post.Uid==review.Uid&&post.Aid==review.Aid&&
        post.Bvid==review.Bvid&&post.Collection==review.Collection&&post.Episode==review.Episode&&post.Title==review.Title;
    internal HashSet<long> Retained(DirectorySeason season,IReadOnlyDictionary<long,DirectoryVideo> videos)=>
        season.Members.Where(a=>(ReturnedSplit||a!=Previous.Aid)&&a!=Current.Aid&&videos[a].State is -4 or -2).ToHashSet();

    internal bool Authorized(Store db,ShowRow owner,CreatorDirectory batch){
        var link=Review.Replaces!;
        var manual=db.ProtectedForCleanup(Current.Uid);
        if(manual.Contains(Previous.Aid)||manual.Contains(Current.Aid)||
           DateTimeOffset.UtcNow-batch.Captured>TimeSpan.FromMinutes(40)||batch.Captured>DateTimeOffset.UtcNow||
           owner.Id!=link.ShowId||owner.Season!=link.Collection.ToString()||db.BangumiFor(owner.Id)!=link.Subject||
           db.BangumiEntries().SingleOrDefault(x=>x.Id==link.Subject) is not {} entry||
           db.WatchSeasonForReturn(owner,entry)!=link.Season||db.IsReviewBlocked(owner.Id,link.Season,Current.Episode)||
           !db.ReceptionRule(owner.Id,link.Season).Includes(Current.Episode))return false;
        if(ReturnedSplit&&(batch.Seasons.SingleOrDefault(s=>s.Id==Current.Collection) is not {} season||
            batch.Videos.SingleOrDefault(v=>v.Aid==Previous.Aid) is not {} member||
            db.SplitMemberChain(Current,Review,batch,season,member)!=this))return false;
        var reviews=db.NativeReviews(Current.Uid);
        return reviews.Contains(Prior)&&reviews.Contains(Review)&&db.PreviousForCleanup(Current.Uid).Contains(Previous)&&
            db.NativePosts(Current.Uid).Any(p=>Same(p,Review)&&p.Sha256==Current.Sha256);
    }

    internal static NativeLinkedMember? Match(Store db,NativePost current,CreatorDirectory batch,ShowRow owner,NativeAlias.Names names,
        NativeCreator? reader=null){
        // The original directory keeps its timestamp. Only an adopted read of
        // this receipt and its actual collection may attest to a newer update.
        if(!NativeRepairPlan.Complete(batch)||current.Updated>batch.Captured&&
           (reader?.Account?.Uid!=current.Uid||!reader.VerifiedSince(batch,current.Aid,current.Updated,current.Collection))||
           current.Uid<=0||current.Episode<=0||
           current.Collection<=0||!names.Usable||ExistingOrder.Episode(current.Title)!=current.Episode||
           !names.Exact(ExistingOrder.Stem(current.Title)))return null;
        var reviews=db.NativeReviews(current.Uid);
        var review=reviews.SingleOrDefault(r=>r.Aid==current.Aid);
        if(review?.Replaces is not {Kind:NativeTrafficEdit.Linked,Subject:>0,Season:>0} link||
           !Same(current,review)||!review.Passed||review.Action!=NativeReview.Public||
           link.Collection!=current.Collection||link.Episode!=current.Episode||link.OriginalAid==current.Aid||
           link.OriginalBvid==current.Bvid||link.ShowId!=owner.Id)return null;
        var previous=db.PreviousForCleanup(current.Uid).Where(p=>p.Aid==link.OriginalAid||p.Bvid==link.OriginalBvid||
            p.Collection==current.Collection&&p.Episode==current.Episode).ToArray();
        if(previous is not [var old]||old.Aid!=link.OriginalAid||old.Bvid!=link.OriginalBvid||old.Title!=current.Title||
           old.Collection!=link.Collection||old.Episode!=link.Episode||old.Updated>current.Updated||
           old.Stage!="已公开入集并核序"||old.Sha256==current.Sha256||current.Sha256 is not {Length:64}||
           !current.Sha256.All(char.IsAsciiHexDigit))return null;
        var prior=reviews.SingleOrDefault(r=>r.Aid==old.Aid);
        if(prior==null||!Same(old,prior)||!prior.Restricted||prior.Digest!=current.Sha256||
           string.IsNullOrWhiteSpace(prior.Output)||!NativeReview.TrafficAffected(0,prior.Reason)||
           reviews.Any(r=>r.Aid!=current.Aid&&r.Aid!=old.Aid&&r.Collection==current.Collection&&r.Episode==current.Episode))
            return null;
        var videos=batch.Videos.ToDictionary(v=>v.Aid);
        if(!videos.TryGetValue(old.Aid,out var before)||before.Title!=old.Title||before.Bvid!=old.Bvid||
           !NativeTrafficEdit.Allowed(before)||before.Reason!=prior.Reason||
           !videos.TryGetValue(current.Aid,out var after)||after.Title!=current.Title||after.Bvid!=current.Bvid||
           !NativeTrafficEdit.Normal(after))return null;
        var season=batch.Seasons.SingleOrDefault(g=>g.Id==current.Collection);
        if(season?.State!=0||!names.Exact(season.Title)||batch.Seasons.Any(g=>g.Id!=season.Id&&
            (g.Members.Contains(old.Aid)||g.Members.Contains(current.Aid)||names.Exact(g.Title)||names.Hint(g.Title)>=.82)))return null;
        var numbers=new HashSet<int>();
        int last=0;
        bool preserveOrder=season.Members.Any(a=>videos[a].State is -4 or -2);
        foreach(var aid in season.Members){
            var video=videos[aid];
            var ep=ExistingOrder.Episode(video.Title);
            if(video.State is not (0 or -4 or -2)||ep==0||!names.Exact(ExistingOrder.Stem(video.Title))||ExistingOrder.Special(video.Title))return null;
            if(aid==old.Aid||aid==current.Aid)continue;
            if(ep==current.Episode||!numbers.Add(ep)||preserveOrder&&ep<=last)return null;
            last=ep;
        }
        foreach(var video in batch.Videos){
            if(video.Aid==old.Aid||video.Aid==current.Aid)continue;
            int ep=ExistingOrder.Episode(video.Title);
            if(ep!=0&&ep!=current.Episode)continue;
            var stem=ExistingOrder.Stem(video.Title);
            if(names.Exact(stem)||names.Hint(stem)>=.82)return null;
        }
        var plan=new NativeLinkedMember(old,current,prior,review);
        return plan.Authorized(db,owner,batch)&&(season.Members.Contains(old.Aid)||db.LinkedAttempt(plan)!=null)?plan:null;
    }
}

// Keep the exact section IDs and all unrelated members across a lost response.
// Presence of this row permanently prohibits a second removal request.
internal sealed record LinkedMemberAttempt(NativePost Previous,NativePost Current,long Section,string Title,
    NativeCreator.OrderMember[] Before,DateTimeOffset Started);

public sealed partial class Store {
    internal LinkedMemberAttempt? LinkedAttempt(NativeLinkedMember pair){
        if(!MigrationTable("native_linked_member"))return null;
        using var query=Cmd("SELECT proof FROM native_linked_member WHERE uid=$0 AND (old_aid=$1 OR new_aid=$2)",
            pair.Current.Uid,pair.Previous.Aid,pair.Current.Aid);
        using var rows=query.ExecuteReader();
        if(!rows.Read())return null;
        var proof=JsonSerializer.Deserialize<LinkedMemberAttempt>(rows.GetString(0));
        if(rows.Read()||proof?.Previous!=pair.Previous||proof.Current==null||
           proof.Current with{Stage=pair.Current.Stage,Updated=pair.Current.Updated}!=pair.Current||
           proof.Section<=0||proof.Before is not {Length:>1}||proof.Before.Any(m=>m==null||m.Id<=0)||
           proof.Before.Count(x=>x.Aid==pair.Previous.Aid&&x.Episode==pair.Current.Episode)!=1||
           proof.Before.Count(x=>x.Aid==pair.Current.Aid&&x.Episode==pair.Current.Episode)!=1)
            throw new InvalidDataException("合集成员移出回执不完整，不重复操作。");
        return proof;
    }
    internal bool ReserveLinkedMember(NativeLinkedMember pair,NativePost[] observed,LinkedMemberAttempt proof,Action guard)=>Atomic(()=>{
        guard();
        var row=pair.Current;
        if(row.Stage!="等待排序"||proof.Current!=row||proof.Previous!=pair.Previous||!observed.Contains(row)||
           !CollectionReceipts(row).SequenceEqual(observed)||LinkedAttempt(pair)!=null)return false;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_linked_member(
                uid INTEGER NOT NULL,old_aid INTEGER NOT NULL,new_aid INTEGER NOT NULL,proof TEXT NOT NULL,
                PRIMARY KEY(uid,old_aid),UNIQUE(uid,new_aid))
            """);
        Exec("INSERT INTO native_linked_member VALUES($0,$1,$2,$3)",row.Uid,pair.Previous.Aid,row.Aid,JsonSerializer.Serialize(proof));
        Event("NATIVE_MEMBER_SWITCH",$"{row.Collection} E{row.Episode} · 原合集成员移出待核");
        return true;
    });
}

public sealed partial class NativeCreator {
    // Each pass writes at most one step. A later, fresh directory must confirm it
    // before the next step. This path can change section membership only.
    async Task<string?> ReconcileLinkedMember(string database,Store db,NativeLinkedMember pair,CreatorDirectory batch,
        DirectorySeason season,long section,NativePost[] observed,Action guard,CancellationToken ct){
        var old=pair.Previous;
        var post=pair.Current;
        var oldIn=season.Members.Contains(old.Aid);
        var newIn=season.Members.Contains(post.Aid);
        var attempt=db.LinkedAttempt(pair);
        if(attempt!=null&&oldIn)return "旧成员移出结果待核，不重复请求。";
        if(!oldIn&&attempt==null||!newIn&&post.Stage!="已受理"||attempt!=null&&
           (attempt.Section!=section||!VerifiedSince(batch,post.Aid,attempt.Started,post.Collection)||
            !newIn||post.Stage is not ("等待排序" or "排序待核")))
            return "新旧稿合集归属或操作回执待核，未重复写入。";
        if(oldIn&&post.Stage=="排序待核"||
           observed.Any(p=>p!=post&&p.Stage is "入集待核" or "排序待核")||
           Path.Exists(Path.GetFullPath(database)+$".order-{post.Uid}-{post.Collection}.pending"))
            return "另有未确认的合集变更，暂停替换。";
        if(oldIn&&newIn&&post.Stage=="等待排序"&&observed.Any(p=>p.Stage=="等待排序"&&
            p.Updated>DateTimeOffset.UtcNow.AddMinutes(-5)))return "等待最近一次入集核实满五分钟。";
        var videos=batch.Videos.ToDictionary(v=>v.Aid);
        async Task<(string Title,OrderMember[] Members)> SectionNow(long[] expected){
            guard();
            var raw=await Get(Member+"/x2/creative/web/season?id="+post.Collection,ct);
            var info=Field(raw,"season");
            if(N(info,"mid")!=post.Uid||N(info,"state")!=0)throw new InvalidDataException("合集账号或公开状态已变化。");
            foreach(var item in new[]{raw,info}){
                RequireFree(item);
                var check=Field(item,"checkin");
                if(check.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&N(check,"status") is not (0 or 4 or 5))
                    throw new InvalidDataException("合集打卡状态待核，暂停替换。");
            }
            var live=await NativeMembers.ReadAsync(post.Collection,post.Uid,raw,Section,ct);
            if(live.Title!=season.Title||live.OnlySection!=section||live.Count!=expected.Length||
               live.Members==null||!live.Members.SequenceEqual(expected))
                throw new InvalidDataException("合集成员或分节发生变化，等待核实。");
            var detail=await Section(section,ct);
            RequireFree(Field(detail,"section"));
            guard();
            var result=ExistingSection(detail,section,post.Uid,season,videos,expected,true,pair.Retained(season,videos));
            if(pair.ReturnedSplit){
                // A multi-part entry can keep its AID while its selected page
                // changes. Never remove the old member on that evidence.
                var entries=Field(detail,"episodes");
                if(entries.ValueKind==JsonValueKind.Object)entries=Field(entries,"episodes");
                for(int i=0;i<result.Rows.Length;i++){
                    var member=result.Rows[i];
                    if(member.Aid!=old.Aid&&member.Aid!=post.Aid)continue;
                    var saved=member.Aid==old.Aid?db.PriorSeriesParts(old,pair.Prior):db.PriorSeriesParts(post,pair.Review);
                    var label=NativeMemberTitles.MemberLabel(live,post.Uid,member.Aid);
                    bool Mismatch(JsonElement e)=>Field(e,"cid").ValueKind!=JsonValueKind.Undefined&&
                        N(e,"cid")!=saved![0].UploadedCid;
                    if(saved is not {Length:>1}||Mismatch(entries[i])||Mismatch(Field(entries[i],"archive"))||
                       label!=null&&(label.Section!=section||label.Id!=0&&label.Id!=member.Id||
                            label.Cid!=0&&label.Cid!=saved[0].UploadedCid))
                        throw new InvalidDataException("小节成员或分段编号变化，等待核实。");
                }
            }
            return result;
        }
        guard();
        // Only removing the original requires ruling out a same-count rename on
        // an older page. Joining and sorting still block unknown new archives.
        if(attempt==null&&oldIn&&newIn&&post.Stage=="等待排序")
            await RecheckArchives(batch,n=>Page("videos",n,0,ct),guard);
        else
            await RecheckArchiveHead(batch,n=>Page("videos",n,0,ct),guard,[],new HashSet<long>{old.Aid,post.Aid});
        await Identity(ct);
        var original=await ReadOwnArchiveAsync(old,ct);
        var replacement=await ReadOwnArchiveAsync(post,ct);
        bool Unchanged(NativeArchiveReadback detail)=>videos[detail.Aid]==new DirectoryVideo(detail.Aid,detail.Bvid,
            detail.Title,detail.State,ArchiveReason(detail.Status,detail.Explanation));
        long? entryCid=replacement.Cid;
        if(pair.ReturnedSplit){
            if(!db.SameReturnedFile(old,pair.Prior,original)||!Store.AllowsSplitCorrection(pair.Prior,videos[old.Aid],original)||
               !replacement.Normal||!replacement.OwnerConfirmed||replacement.ReviewPending||!Unchanged(replacement)||
               replacement.PartCids==null||replacement.PartCids!=pair.Review.SeriesRound?.Cids||
               db.PriorSeriesParts(post,pair.Review) is not {Length:>1} parts||parts.Length!=replacement.Parts)
                return "分 P 原稿的审核意见、新稿状态或视频编号变化，保留原成员。";
            var view=await Get(Api+"view?aid="+post.Aid,ct);
            entryCid=PublicReceiptCid(post,db.PartMembershipManifest(post),view,newIn);
            if(entryCid!=parts[0].UploadedCid||N(view,"cid") is long head&&head!=entryCid)
                return "分 P 新稿的完整分段、公开状态或合集归属未核实。";
        }else{
            if(original.Normal)return "原稿已恢复开放浏览，保留两稿，等待目录同步。";
            if(original.Pending||!original.Affected||!NativeTrafficEdit.Allowed(videos[old.Aid]))
                return "原稿当前限流状态待核，保留两稿。";
            if(!Unchanged(original))
                return "原稿限流说明与目录不一致，保留两稿，等待单稿核实。";
            if(!replacement.Normal)return "新稿尚未确认开放浏览，保留原成员。";
            if(!Unchanged(replacement))return "新稿的审核说明与目录不一致，保留原成员。";
            if(original.Parts!=1||original.Cid is not >0||replacement.Parts!=1||replacement.Cid is not >0)
                return "原稿或新稿的视频编号与分段待核，保留原成员。";
        }
        var before=await SectionNow(season.Members);
        if(attempt!=null){
            var expected=attempt.Before.Where(x=>x.Aid!=old.Aid).ToArray();
            bool same=before.Members.SequenceEqual(expected)||post.Stage=="排序待核"&&
                before.Members.SequenceEqual(expected.OrderBy(x=>x.Episode));
            if(attempt.Title!=before.Title||!same)return "换入后的成员编号或顺序有变化，请先核实。";
            return null;
        }
        if(!newIn&&!pair.ReturnedSplit){
            var view=await Get(Api+"view?aid="+post.Aid,ct);
            if(N(view,"aid")!=post.Aid||S(view,"bvid")!=post.Bvid||S(view,"title")!=post.Title||
               N(Field(view,"owner"),"mid")!=post.Uid||N(view,"cid")!=replacement.Cid||N(view,"season_id") is >0||
               Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
               N(pages[0],"cid")!=replacement.Cid)return "新稿公开身份、分 P 或合集归属待核。";
        }
        if(!newIn){
            guard();
            var pending=db.AdvancePost(post,"入集待核");
            guard();
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{
                sectionId=section,episodes=new[]{new{aid=post.Aid,cid=entryCid,title=post.Title,
                    charging_pay=0,member_first=0,limited_free=false}}
            },ct);
            var joined=await ReadMembers(post.Collection,ct);
            if(joined.OnlySection!=section||joined.Title!=season.Title||joined.Members==null||
               joined.Members.Count(a=>a==post.Aid)!=1||!joined.Members.Where(a=>a!=post.Aid).SequenceEqual(season.Members))
                return "已请求修订稿入集，等待回读，未移出原稿。";
            var added=await SectionNow(joined.Members);
            if(added.Title!=before.Title||!added.Members.Where(m=>m.Aid!=post.Aid).SequenceEqual(before.Members))
                return "入集回读时原成员编号有变化，保留原稿待核。";
            guard();
            db.AdvancePost(pending,"等待排序");
            return "新稿已回读入集，保留原稿，五分钟后核对成员。";
        }
        if(post.Stage is "已受理" or "入集待核"){
            guard();
            db.AdvancePost(post,"等待排序");
            return "新旧稿均已在本合集，五分钟后重新核实。";
        }
        var removal=before.Members.Single(x=>x.Aid==old.Aid);
        var remaining=before.Members.Where(x=>x.Aid!=old.Aid).ToArray();
        if(removal.Episode!=post.Episode||remaining.Count(x=>x.Aid==post.Aid&&x.Episode==post.Episode)!=1||
           remaining.DistinctBy(x=>x.Episode).Count()!=remaining.Length)return "同集成员冲突，保留原有选择。";
        var proof=new LinkedMemberAttempt(old,post,section,before.Title,before.Members,DateTimeOffset.UtcNow);
        if(!db.ReserveLinkedMember(pair,observed,proof,guard))return "合集或移出回执已变化，未重复请求。";
        guard();
        await RemoveSeasonMember(removal,ct);
        var after=await SectionNow(remaining.Select(x=>x.Aid).ToArray());
        if(after.Title!=before.Title||!remaining.SequenceEqual(after.Members))return "移出旧成员后的回读待核，不重复请求。";
        guard();
        db.AdvancePost(post,"等待排序");
        return "已核实合集改用新稿，账号原稿保留。下次同步按集号核序。";
    }

    static bool LinkedOrderVerified(Store db,NativeLinkedMember pair,CreatorDirectory batch,DirectorySeason season,
        long section,JsonElement detail,bool ordered){
        if(db.LinkedAttempt(pair) is not {} attempted||attempted.Section!=section)return false;
        var remaining=attempted.Before.Where(x=>x.Aid!=pair.Previous.Aid);
        var expected=(ordered?remaining.OrderBy(x=>x.Episode):remaining).ToArray();
        var videos=batch.Videos.ToDictionary(x=>x.Aid);
        var after=ExistingSection(detail,section,pair.Current.Uid,season,videos,expected.Select(x=>x.Aid).ToArray(),
            true,pair.Retained(season,videos));
        return after.Section==attempted.Title&&after.Rows.SequenceEqual(expected);
    }
}
