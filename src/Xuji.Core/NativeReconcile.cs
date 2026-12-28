using System.Text.Json;

namespace Xuji.Core;
public sealed partial class Store {
    internal NativePost[] CollectionReceipts(NativePost row)=>NativePosts(row.Uid)
        .Where(p=>p.Collection==row.Collection).OrderBy(p=>p.Episode).ToArray();

    // A section edit rewrites every member. Reserve the whole observed set in
    // one transaction so two different episode workers cannot both send it.
    internal NativePost? ReserveCollectionOrder(NativePost row,NativePost[] observed)=>Atomic<NativePost?>(()=>{
        if(row.Stage!="等待排序"||!observed.Contains(row)||observed.Any(p=>p.Stage=="排序待核")||
           !CollectionReceipts(row).SequenceEqual(observed))return null;
        var pending=row with{Stage="排序待核",Updated=DateTimeOffset.UtcNow};
        using var cmd=Cmd("UPDATE native_posts SET stage=$0,updated=$1 WHERE uid=$2 AND season=$3 AND ep=$4",
            pending.Stage,pending.Updated.ToString("O"),row.Uid,row.Collection,row.Episode);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException("核序回执已变动。");
        Event("NATIVE_STATE",$"{row.Collection} E{row.Episode} · {pending.Stage}");
        return pending;
    });
}

public sealed partial class NativeCreator {
    // The season API adds a single archive. A first CID identifies that
    // archive only after all pages, including the last, have been verified.
    internal static long? PublicReceiptCid(NativePost post,string? manifest,JsonElement view,bool member=false){
        if(post.Aid<=0||post.Uid<=0||N(view,"aid")!=post.Aid||S(view,"bvid")!=post.Bvid||S(view,"title")!=post.Title||
           N(Field(view,"owner"),"mid")!=post.Uid||ArchiveUnderReview(view)||
           Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()==0||
           Field(view,"season_id").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
               N(view,"season_id")!=0&&(!member||N(view,"season_id")!=post.Collection))return null;
        if(manifest==null)return pages.GetArrayLength()==1&&N(view,"cid") is >0 and var single&&
            N(pages[0],"cid")==single?single:null;
        if(manifest.Length==0||N(view,"state")!=0||
           Field(view,"videos").ValueKind!=JsonValueKind.Undefined&&N(view,"videos")!=pages.GetArrayLength())return null;
        EpisodePart[]? parts;
        try{parts=JsonSerializer.Deserialize<EpisodePart[]>(manifest);}
        catch(JsonException){return null;}
        if(parts is not [{ } first,..]||parts.Length!=pages.GetArrayLength()||first.Sha256!=post.Sha256)return null;
        if(parts.Length==1)return N(view,"cid") is >0 and var one&&N(pages[0],"cid")==one?one:null;
        var identifiers=new HashSet<long>();
        var labels=new HashSet<string>(StringComparer.Ordinal);
        var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        double end=0;
        for(int i=0;i<parts.Length;i++){
            var current=pages[i];
            if(parts[i] is not {} local||local.Number!=i+1||N(current,"page")!=local.Number||
               local.UploadedCid is <=0 or >9007199254740991||!identifiers.Add(local.UploadedCid)||
               N(current,"cid")!=local.UploadedCid||string.IsNullOrWhiteSpace(local.Title)||!labels.Add(local.Title)||
               local.Sha256 is not {Length:64}||!local.Sha256.All(char.IsAsciiHexDigit)||!hashes.Add(local.Sha256)||
               !double.IsFinite(local.Start)||!double.IsFinite(local.Duration)||!double.IsFinite(local.EncodedSeconds)||
               local.Duration<=0||local.EncodedSeconds<0||Math.Abs(local.Start-end)>.001||
               Field(current,"aid").ValueKind!=JsonValueKind.Undefined&&N(current,"aid")!=post.Aid||
               Field(current,"mid").ValueKind!=JsonValueKind.Undefined&&N(current,"mid")!=post.Uid||
               Field(current,"bvid").ValueKind!=JsonValueKind.Undefined&&S(current,"bvid")!=post.Bvid)return null;
            end=local.Start+local.Duration;
            bool titled=Field(current,"part").ValueKind!=JsonValueKind.Undefined;
            bool timed=Field(current,"duration").ValueKind!=JsonValueKind.Undefined&&local.EncodedSeconds>0;
            if(!titled&&!timed||titled&&S(current,"part")!=local.Title||
               timed&&(N(current,"duration") is not (>=0 and var seconds)||Math.Abs(seconds-local.EncodedSeconds)>1.05))return null;
        }
        return first.UploadedCid;
    }
    // An upload must keep the exact directory it was authorized against.
    // Publish independently confirmed member lists for observers without
    // mutating that directory, its timestamp or the pre-commit grant.
    sealed record MembershipReadback(NativeIdentity Owner,CreatorDirectory Source,CreatorDirectory View,
        DateTimeOffset At,IReadOnlySet<long> Collections);
    readonly object membershipGate=new();
    MembershipReadback? membershipReadback;
    MembershipReadback? CurrentReadback=>Volatile.Read(ref membershipReadback) is {} read&&
        ReferenceEquals(read.Owner,Account)&&ReferenceEquals(read.Source,Directory)?read:null;
    internal CreatorDirectory? ObservedDirectory=>CurrentReadback?.View??Directory;
    internal IReadOnlySet<long> ObservedCollections=>CurrentReadback?.Collections??System.Collections.Immutable.ImmutableHashSet<long>.Empty;
    void ObserveMembers(CreatorDirectory source,long uid,long collection,long[] observed)=>
        ObserveReceiptMembers(source,uid,collection,observed,null);
    void ObserveReceiptMembers(CreatorDirectory source,long uid,long collection,long[] observed,DirectoryVideo? published){
        lock(membershipGate){
            if(Account is not {} owner||owner.Uid!=uid||!ReferenceEquals(source,Directory))return;
            var previous=CurrentReadback;
            var view=previous?.View??source;
            var group=view.Seasons.SingleOrDefault(s=>s.Id==collection);
            if(group is not {Complete:true})return;
            if(published is {State:0}&&observed.Contains(published.Aid)){
                var existing=view.Videos.SingleOrDefault(v=>v.Aid==published.Aid);
                if(existing!=null&&(existing.Bvid!=published.Bvid||existing.Title!=published.Title)||
                    view.Videos.Any(v=>v.Aid!=published.Aid&&v.Bvid==published.Bvid))return;
                if(existing!=published){
                    DirectoryVideo[] videos=existing==null?[published,..view.Videos]:
                        view.Videos.Select(v=>v.Aid==published.Aid?published:v).ToArray();
                    view=view with{Videos=videos,Pages=Math.Max(1,(videos.Length+49)/50)};
                }
            }
            if(group.Members.SequenceEqual(observed)&&ReferenceEquals(view,previous?.View??source))return;
            var ids=observed.ToHashSet();
            if(ids.Count!=observed.Length||view.Videos.Count(v=>ids.Contains(v.Aid))!=observed.Length||
               view.Seasons.Any(s=>s.Id!=collection&&s.Members.Any(ids.Contains)))return;
            var next=group with{Members=[..observed],Count=observed.Length};
            var updated=view with{Seasons=view.Seasons.Select(s=>s.Id==collection?next:s).ToArray()};
            var changes=previous==null?new HashSet<long>():new HashSet<long>(previous.Collections);
            changes.Add(collection);
            ExistingPartOutline.BindUnchanged(source,updated,uid);
            Volatile.Write(ref membershipReadback,new MembershipReadback(owner,source,updated,DateTimeOffset.UtcNow,changes));
        }
    }

    // Only accepted receipts created by this program can cause membership changes.
    // On uncertain results, re-read instead of repeating a write.
    public Task<string> Reconcile(string database,NativePost saved,CancellationToken ct)=>Reconcile(database,saved,ct,null);
    internal Task<string> Reconcile(string database,NativePost saved,CancellationToken ct,NativeAutoSlot? grant)=>
        ReconcileReceipt(database,saved,ct,grant,null);
    async Task<string> ReconcileReceipt(string database,NativePost saved,CancellationToken ct,NativeAutoSlot? grant,
        TransferReceipt? focused){
        if(Account?.Uid!=saved.Uid||Directory is not {} original||!File.Exists(database)||
            DateTimeOffset.UtcNow-original.Captured>TimeSpan.FromMinutes(40)||saved.Aid<=0||
            saved.Stage is not ("已受理" or "入集待核" or "排序待核" or "等待排序"))
            return "没有可安全续办的回执。";
        var batch=focused?.Directory??original;
        if(focused!=null&&!focused.Valid(this,original,saved,ct))
            return "定点回执已变化，等待独立回查。";
        using var db=new Store(database);
        if(NativeMembershipWork.Pending(database,saved.Uid).Any(w=>w.Item.Collection==saved.Collection))
            return "账号入集查漏正在独立核实本合集，保留投稿回执，稍后续办。";
        if(db.ManualSeasonExclusions(saved.Uid).Contains((saved.Collection,saved.Aid)))return "已手动移出或正在核实，跳过自动入集。";
        var observed=db.CollectionReceipts(saved);
        if(!observed.Contains(saved))throw new InvalidDataException("回执已更新。");
        if(db.PendingHistoricalReposts(saved.Uid).Any(h=>h.Aid==saved.Aid&&h.Bvid==saved.Bvid))
            return "历史补档已受理，独立核对新稿视频编号后再入集。";
        var record=batch.Videos.SingleOrDefault(v=>v.Aid==saved.Aid);
        if(record==null||record.Bvid!=saved.Bvid||record.Title!=saved.Title)return "已受理，等待稿件身份核对。";
        if(record.State!=0)return $"稿件状态 {record.State} · {record.Reason}，未公开，不操作合集。";
        var bound=batch.Seasons.SingleOrDefault(x=>x.Id==saved.Collection);
        var group=focused?.Group??members.GetValueOrDefault(saved.Collection);
        if(bound==null||group?.OnlySection is not long section||
            bound.Title!=group.Title||
            group.Members==null||batch.Seasons.Any(x=>!x.Complete||x.State<0&&x.Id==saved.Collection||
            x.Id!=saved.Collection&&x.Members.Contains(saved.Aid)))return "合集或小节信息不足，不自动修改。";
        string? manifest=db.PartMembershipManifest(saved);
        ShowRow CurrentOwner()=>Permission(db,saved.Collection.ToString(),saved.Episode,membership:grant,receipt:saved);
        var owner=CurrentOwner();
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(db,saved.Collection.ToString(),batch));
        if(!names.Usable||!names.Exact(group.Title))return "合集标题或绑定已变化，暂停入集与排序。";
        NativeLinkedMember? linked=null;
        if(db.NativeReviews(saved.Uid).Any(r=>r.Aid==saved.Aid&&r.Replaces?.Kind==NativeTrafficEdit.Linked)){
            if(focused!=null)return "关联替换需要等当前传输完成后再核验。";
            if(grant is not {Continuous:true})return "限流修订需本次全流程授权，未改变合集。";
            if(!bound.Members.SequenceEqual(group.Members))return "合集快照与分节成员不一致，暂停替换。";
            linked=NativeLinkedMember.Match(db,saved,batch,owner,names,this);
            if(linked==null)return "限流修订的原稿、公开状态、同集关系或保留选择待核，未改变合集。";
        }
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Account?.Uid!=saved.Uid||!ReferenceEquals(Directory,original)||
                focused!=null&&!focused.Valid(this,original,saved,ct)||CurrentOwner()!=owner||
                grant!=null&&(!grant.CoversEpisode(saved.Collection,saved.Episode)||!grant.SameWorkflow(db,saved.Uid,DateTimeOffset.UtcNow))||
                linked!=null&&!linked.Authorized(db,owner,batch)||
                db.PartMembershipManifest(saved)!=manifest||db.ManualSeasonExclusions(saved.Uid).Contains((saved.Collection,saved.Aid)))
                throw new InvalidDataException("账号或授权变化，停止入集。");
        }
        Guard();
        await Identity(ct);
        var fresh=await ReadMembers(saved.Collection,ct);
        if(fresh.Title!=group.Title||fresh.OnlySection!=section||fresh.Members==null||!fresh.Members.SequenceEqual(group.Members))
            return "成员或名称变化，等下次同步后核实。";
        if(linked!=null){
            var result=await ReconcileLinkedMember(database,db,linked,batch,bound,section,observed,Guard,ct);
            if(result!=null)return result;
            // Only an independently confirmed swap reaches the normal numeric sort.
            Guard();
        }
        var current=saved;
        if(manifest!=null&&group.Members.Contains(saved.Aid)){
            var existingView=await Get(Api+"view?aid="+saved.Aid,ct);
            if(PublicReceiptCid(saved,manifest,existingView,true)==null)
                return "已入集分 P 的编号、顺序或时长未核实，暂不调整顺序。";
        }
        if(!group.Members.Contains(saved.Aid)){
            if(saved.Stage!="已受理")return "前一次入集未确认，不重复写入。";
            var view=await Get(Api+"view?aid="+saved.Aid,ct);
            if(PublicReceiptCid(saved,manifest,view) is not long cid)
                return manifest==null?"公开稿身份、分 P 或现有合集归属需核实。":
                    "分 P 数量、顺序、编号、标题、时长或合集归属未核实，暂不入集。";
            var existing=await Section(section,ct);
            ValidateSection(existing,section,saved.Collection);
            if(group.Members.Length>0)NativeOrder.Plan(existing,section,group.Members);
            else NativeOrder.RequireEmpty(existing);
            // Exclude only the exact accepted AID; other copies, renamed seasons or new ambiguity block this write.
            var prior=db.HistoricalPredecessors(saved.Uid,batch,receipt:saved);
            var lookup=batch with{Videos=batch.Videos.Where(v=>v.Aid!=saved.Aid&&!prior.Contains(v.Aid)).ToArray()};
            var candidate=new CreatorQueueItem(0,saved.Collection.ToString(),owner.Site,saved.Episode,saved.Title,
                "receipt","done","pending",false,false,false,false,null,true);
            var decision=CreatorDirectoryPlan.Evaluate(db.RevisionDirectory(saved.Uid,lookup,saved.Collection),candidate,aliases:NativeAlias.For(db,candidate.Collection,batch));
            if(decision.Action!="已匹配")return "入集已暂停："+decision.Message;
            Guard();
            current=db.AdvancePost(current,"入集待核");
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{
                sectionId=section,episodes=new[]{new{aid=saved.Aid,cid,title=saved.Title,charging_pay=0,member_first=0,limited_free=false}}
            },ct);
            var verify=await ReadMembers(saved.Collection,ct);
            if(verify.OnlySection!=section||verify.Title!=group.Title||verify.Members==null||
               !verify.Members.ToHashSet().SetEquals(group.Members.Append(saved.Aid)))return "已请求入集，等待回读。";
            Guard();
            db.AdvancePost(current,"等待排序");
            focused?.Confirm(verify.Members,saved.Aid);
            ObserveReceiptMembers(original,saved.Uid,saved.Collection,verify.Members,focused==null?null:record);
            return "已核实入集，下次独立回读后核对顺序。";
        }
        if(current.Stage is "已受理" or "入集待核"){
            // A delayed acknowledgement is verified now, not at submission time.
            Guard();
            db.AdvancePost(current,"等待排序");
            if(focused!=null)ObserveReceiptMembers(original,saved.Uid,saved.Collection,group.Members,record);
            return "已回读核实入集，下次独立回读后核对顺序。";
        }
        // Membership is independently re-read above and the section below must
        // describe that exact set. Elapsed time adds no evidence and allowing a
        // newer sibling to reset it would indefinitely starve numeric sorting.
        if(observed.Any(p=>p.Stage is "已受理" or "入集待核"&&group.Members.Contains(p.Aid)))
            return "等待本合集已入集回执独立核实。";
        var detail=await Section(section,ct);
        string title=ValidateSection(detail,section,saved.Collection);
        var order=NativeOrder.Plan(detail,section,group.Members,saved.Aid,saved.Episode,out var readback);
        if(linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,detail,order.Length==0))
            return "核序前成员编号与移出回执不符，保留原顺序。";
        if(order.Length>0){
            if(observed.Any(p=>p.Stage=="排序待核")||
               Path.Exists(Path.GetFullPath(database)+$".order-{saved.Uid}-{saved.Collection}.pending"))
                return "本合集上次排序结果未确认，不重复操作。";
            Guard();
            if(db.ReserveCollectionOrder(current,observed) is not {} reserved)return "本合集回执变化，等待重新同步。";
            current=reserved;
            Guard();
            await Post("/x2/creative/web/season/section/edit",_=>new{
                section=new{id=section,type=1,seasonId=saved.Collection,title},
                sorts=order.Select((id,i)=>new{id,sort=i+1}).ToArray(),captcha_token=""
            },ct);
            var after=await Section(section,ct);
            if(ValidateSection(after,section,saved.Collection)!=title||
               NativeOrder.Plan(after,section,group.Members,saved.Aid,saved.Episode,out readback,order).Length!=0||
               linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,after,true))
                return "排序回读不一致，暂停复核。";
        }
        Guard();
        db.AdvancePost(current,"已公开入集并核序");
        focused?.Confirm(readback,null);
        ObserveReceiptMembers(original,saved.Uid,saved.Collection,readback,focused==null?null:record);
        return "公开、入集与集号顺序均已回读。";
    }
    static string ValidateSection(JsonElement detail,long section,long collection){
        var info=Field(detail,"section");
        if(N(info,"id")!=section||(N(info,"seasonId")??N(info,"season_id"))!=collection||
            S(info,"title")==""||N(info,"type") is not 1||N(info,"state") is <0)
            throw new InvalidDataException("小节类型或归属不明确，不修改。");
        return S(info,"title");
    }
}
