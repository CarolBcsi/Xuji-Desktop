using System.Text.Json;

namespace Xuji.Core;
public sealed partial class Store {
    internal NativePost[] CollectionReceipts(NativePost row)=>NativePosts(row.Uid)
        .Where(p=>p.Collection==row.Collection).OrderBy(p=>p.Episode).ToArray();

    // Reuse the evidence that identified a historical edit, solely for
    // reading back that exact member. Never infer a general title alias.
    internal long? HistoricalMemberCid(NativePost post,NativeReview? review,ShowRow owner,CreatorDirectory data,
        DirectorySeason season,NativeAlias.Names names,DirectoryVideo video){
        if(post.Stage is not ("已受理" or "等待排序")||!names.Usable||names.Exact(season.Title)||
           review is not {Action:NativeReview.Public,Passed:true,PendingEdit:null,Restricted:false,Replaces:null}||
           !EditIdentity(review,post)||!NativeTrafficEdit.Normal(video)||video.Aid!=post.Aid||
           video.Title!=post.Title||video.Bvid!=post.Bvid||post.Collection!=season.Id||
           !season.Members.Contains(post.Aid)||owner.Season!=season.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)||
           data.Seasons.Any(g=>g.Id!=season.Id&&(names.Exact(g.Title)||names.Hint(g.Title)>=.82))||
           HistoricalEdits(post.Uid,true,post.Aid).SingleOrDefault() is not
               {Target:{Ready:true} target,ConfirmedAt:{} confirmed} history||
           confirmed>data.Captured||target.ShowId!=owner.Id||target.OriginalCollection!=season.Id||
           target.Collection!=season.Id||target.Episode!=post.Episode||target.Original.Bvid!=post.Bvid||
           history.SubmittedTitle!=post.Title||history.Digest!=post.Sha256||
           history.Receipt.PartCids!=null||history.Receipt.BeforePartCids!=null)return null;
        var subjects=BoundSubjects();
        if(subjects.GetValueOrDefault(owner.Id)!=target.Subject||subjects.Values.Count(s=>s==target.Subject)!=1||
           BangumiEntries().SingleOrDefault(b=>b.Id==target.Subject) is not {} entry||
           !names.Exact(entry.Chinese)&&!names.Exact(entry.Name)||WatchSeasonForReturn(owner,entry)!=target.Season||
           !new NativeLibraryQueue.ScheduleIndex(data,[]).MatchesHistory(this,owner,season,names,video,post.Episode))return null;
        return history.Receipt.Cid;
    }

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
        bool Owned(string key)=>Field(view,key).ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||
            N(view,key)==0||member&&N(view,key)==post.Collection;
        // Older single-archive replies omit state/videos. An explicit value
        // must agree with the current public view, even for those receipts.
        if(post.Aid<=0||post.Uid<=0||N(view,"aid")!=post.Aid||S(view,"bvid")!=post.Bvid||S(view,"title")!=post.Title||
           N(Field(view,"owner"),"mid")!=post.Uid||ArchiveUnderReview(view)||
           Field(view,"mid").ValueKind!=JsonValueKind.Undefined&&N(view,"mid")!=post.Uid||
           Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()==0||
           (manifest!=null||Field(view,"state").ValueKind!=JsonValueKind.Undefined)&&N(view,"state")!=0||
           Field(view,"videos").ValueKind!=JsonValueKind.Undefined&&N(view,"videos")!=pages.GetArrayLength()||
           !Owned("season_id")||!Owned("seasonId"))return null;
        long? SingleCid(){
            var page=pages[0];
            return pages.GetArrayLength()==1&&N(view,"cid") is >0 and <=9007199254740991 and var cid&&N(page,"cid")==cid&&
                (Field(page,"page").ValueKind==JsonValueKind.Undefined||N(page,"page")==1)&&
                (Field(page,"aid").ValueKind==JsonValueKind.Undefined||N(page,"aid")==post.Aid)&&
                (Field(page,"mid").ValueKind==JsonValueKind.Undefined||N(page,"mid")==post.Uid)&&
                (Field(page,"bvid").ValueKind==JsonValueKind.Undefined||S(page,"bvid")==post.Bvid)?cid:null;
        }
        if(manifest==null)return SingleCid();
        if(manifest.Length==0)return null;
        EpisodePart[]? parts;
        try{parts=JsonSerializer.Deserialize<EpisodePart[]>(manifest);}
        catch(JsonException){return null;}
        if(parts is not [{ } first,..]||parts.Length!=pages.GetArrayLength()||first.Sha256!=post.Sha256)return null;
        if(parts.Length==1)return SingleCid();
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
    MembershipReadback? CurrentReadback {
        get{
            lock(membershipGate)return Volatile.Read(ref membershipReadback) is {} read&&
                ReferenceEquals(read.Owner,Account)&&ReferenceEquals(read.Source,Directory)?read:null;
        }
    }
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

    // A section edit sends member IDs for the entire section. Comparing only
    // the set of AIDs would overwrite a concurrent reorder or a replacement.
    // Older season summaries can omit the member ID/CID. Any values provided
    // by either summary must agree with the independent section read.
    static OrderMember[]? ReceiptRows(JsonElement detail,NativePost post,long section,DirectorySeason season,
        NativeMembers cached,NativeMembers fresh,IReadOnlyDictionary<long,DirectoryVideo> videos,long[] expected,long? publicCid){
        var info=Field(detail,"section");
        static bool Match(JsonElement node,string key,long value)=>
            Field(node,key).ValueKind==JsonValueKind.Undefined||N(node,key)==value;
        if(!Match(detail,"mid",post.Uid)||!Match(info,"mid",post.Uid)||!Match(info,"state",0)||
            !Match(info,"seasonId",season.Id)||!Match(info,"season_id",season.Id))return null;
        if(expected.Length==0){
            NativeOrder.RequireEmpty(detail);
            return [];
        }
        // Keep explicitly returned/locked siblings in their existing slots.
        // An unchanged custom display label is never copied to the new member.
        var retained=expected.Where(a=>a!=post.Aid&&videos[a].State is -4 or -2).ToHashSet();
        bool Custom(DirectoryVideo video,long id,string label)=>
            NativeMemberTitles.MemberLabel(cached,post.Uid,video.Aid)?.Display==label&&
            NativeMemberTitles.MemberLabel(fresh,post.Uid,video.Aid)?.Display==label;
        OrderMember[] rows;
        try{
            rows=ExistingSection(detail,section,post.Uid,season,videos,expected,retained:retained,
                allowCaptionLabels:true,untouchedLabel:Custom).Rows;
        }catch(InvalidDataException error)when(!NativeOrder.IsConflict(error)){return null;}
        var entries=Field(detail,"episodes");
        if(entries.ValueKind==JsonValueKind.Object)entries=Field(entries,"episodes");
        for(int i=0;i<rows.Length;i++){
            var row=rows[i];
            var entry=entries[i];
            var archive=Field(entry,"archive");
            var video=videos[row.Aid];
            if(row.Aid!=post.Aid&&row.Episode==post.Episode||
                archive.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))return null;
            long? cid=row.Aid==post.Aid?publicCid:null;
            bool SameCid(long? value){
                if(value is not (>0 and <=9007199254740991))return false;
                cid??=value;
                return cid==value;
            }
            bool Agrees(NativeMembers members){
                var label=NativeMemberTitles.MemberLabel(members,post.Uid,row.Aid);
                return label==null||label.Section==section&&(label.Id==0||label.Id==row.Id)&&
                    (label.Cid==0||SameCid(label.Cid))&&(row.Title.Length==0||label.Display==row.Title)&&
                    (label.ArchiveTitle==null||label.ArchiveTitle==video.Title)&&
                    (label.ArchiveBvid==null||label.ArchiveBvid==video.Bvid)&&
                    (label.MemberBvid==null||label.MemberBvid==video.Bvid);
            }
            if(!Agrees(cached)||!Agrees(fresh)||
                Field(entry,"cid").ValueKind!=JsonValueKind.Undefined&&!SameCid(N(entry,"cid"))||
                Field(archive,"cid").ValueKind!=JsonValueKind.Undefined&&!SameCid(N(archive,"cid")))return null;
        }
        return rows;
    }

    // A different public AID already occupies this episode. ReceiptRows
    // would reject the add. Avoid repeating the same network reads until
    // the directory changes. Linked swaps have their own identity checks.
    internal static string? OccupiedReceiptEpisode(CreatorDirectory data,DirectorySeason? target,NativePost post){
        if(post.Stage!="已受理"||post.Episode<=0||target is not {State:0,Complete:true}||
           target.Id!=post.Collection||target.Count!=target.Members.Length||target.Members.Length==0||
           target.Members.Contains(post.Aid))return null;
        var members=target.Members.ToHashSet();
        return data.Videos.Any(v=>v.State==0&&members.Contains(v.Aid)&&ExistingOrder.Episode(v.Title)==post.Episode)
            ?$"同集多稿 · 合集已有另一条公开的第 {post.Episode} 话，保留两稿。目录更新后自动复查。":null;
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
        // A transfer retains its original directory. Only a *newer* targeted
        // read may build on a confirmed change until a new directory is adopted.
        bool CurrentMembers(){
            var latest=CurrentReadback;
            return latest==null||!latest.Collections.Contains(saved.Collection)||
                focused!=null&&focused.Read.Started>latest.At;
        }
        if(!CurrentMembers()||!NativeRepairPlan.Complete(batch))
            return "合集已有更新或目录不完整，等待重新核对。";
        using var db=new Store(database);
        // A lost manual-add acknowledgement owns this section until released.
        // Sorting a sibling would also rewrite the pending member's section.
        const string manualPending="本合集有手动加入待核，保留投稿回执，暂不自动入集或排序。";
        bool ManualAddPending()=>db.ManualSeasonEdits(saved.Uid).Any(e=>e.Collection==saved.Collection&&e.Aid>0);
        if(ManualAddPending())return manualPending;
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
        if(bound is not {State:0}||group?.OnlySection is not long section||section<=0||
            group.Id!=bound.Id||group.Title!=bound.Title||group.Count!=bound.Count||
            group.Members==null||!bound.Members.SequenceEqual(group.Members)||
            batch.Seasons.Any(x=>x.Id!=saved.Collection&&x.Members.Contains(saved.Aid)))
            return "合集或小节信息不足，不自动修改。";
        string? manifest=db.PartMembershipManifest(saved);
        ShowRow CurrentOwner()=>Permission(db,saved.Collection.ToString(),saved.Episode,membership:grant,receipt:saved);
        var owner=CurrentOwner();
        var names=new NativeAlias.Names(owner.Site,NativeAlias.For(db,saved.Collection.ToString(),batch));
        var review=db.NativeReviews(saved.Uid).SingleOrDefault(r=>r.Aid==saved.Aid);
        long? historicCid=null;
        if(!names.Usable||!names.Exact(group.Title)||batch.Seasons.Count(s=>names.Exact(s.Title))!=1){
            if(focused!=null||grant is not {Continuous:true}||manifest!=null||
               db.HistoricalMemberCid(saved,review,owner,batch,bound,names,record) is not {} verified)
                return "合集标题或绑定已变化，暂停入集与排序。";
            historicCid=verified;
        }
        NativeLinkedMember? linked=null;
        if(review?.Replaces?.Kind==NativeTrafficEdit.Linked){
            if(focused!=null)return "关联替换需要等当前传输完成后再核验。";
            if(grant is not {Continuous:true})return "限流修订需本次全流程授权，未改变合集。";
            linked=NativeLinkedMember.Match(db,saved,batch,owner,names,this);
            if(linked==null)return "限流修订的原稿、公开状态、同集关系或保留选择待核，未改变合集。";
        }else if(OccupiedReceiptEpisode(batch,bound,saved) is {} conflict)return conflict;
        else if(manifest!=null&&review is {SeriesRound:not null,Replaces.Kind:null}&&
            batch.Videos.FirstOrDefault(v=>v.State==-2&&bound.Members.Contains(v.Aid)&&
                ExistingOrder.Episode(v.Title)==saved.Episode) is {} priorMember){
            if(focused!=null||grant is not {Continuous:true})return "分 P 新旧稿需完整流程核对，保留原成员。";
            linked=db.ReturnedSplitMember(saved,review,batch,bound,priorMember,owner,names,this);
            if(linked==null)return "分 P 旧稿仍在合集，等待核对本稿通过记录、退回原因和分段回执。";
        }
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(ManualAddPending())throw new InvalidDataException(manualPending);
            if(Account?.Uid!=saved.Uid||!ReferenceEquals(Directory,original)||!CurrentMembers()||
                focused!=null&&!focused.Valid(this,original,saved,ct)||CurrentOwner()!=owner||
                grant!=null&&(!grant.CoversEpisode(saved.Collection,saved.Episode)||!grant.SameWorkflow(db,saved.Uid,DateTimeOffset.UtcNow))||
                linked!=null&&!linked.Authorized(db,owner,batch)||
                historicCid!=null&&(!db.NativeReviews(saved.Uid).Contains(review!)||
                    db.HistoricalMemberCid(saved,review,owner,batch,bound,names,record)!=historicCid)||
                db.PartMembershipManifest(saved)!=manifest||db.ManualSeasonExclusions(saved.Uid).Contains((saved.Collection,saved.Aid)))
                throw new InvalidDataException("账号或授权变化，停止入集。");
        }
        Guard();
        await Identity(ct);
        async Task<NativeMembers?> ReceiptMembers(){
            var body=await Get(Member+"/x2/creative/web/season?id="+saved.Collection,ct);
            var season=Field(body,"season");
            if(Field(season,"state").ValueKind!=JsonValueKind.Undefined&&N(season,"state")!=0)return null;
            return await NativeMembers.ReadAsync(saved.Collection,saved.Uid,body,Section,ct);
        }
        var fresh=await ReceiptMembers();
        if(fresh==null||fresh.Id!=group.Id||fresh.Title!=group.Title||fresh.OnlySection!=section||fresh.Count!=group.Count||
            fresh.Members==null||!fresh.Members.SequenceEqual(group.Members))
            return "成员或名称变化，等下次同步后核实。";
        if(linked!=null){
            var result=await ReconcileLinkedMember(database,db,linked,batch,bound,section,observed,Guard,ct);
            if(result!=null)return result;
            // Only an independently confirmed swap reaches the normal numeric sort.
            Guard();
        }
        var current=saved;
        // A receipt reader may see the SQLite commit on another connection
        // before the transfer task resumes. Publish its checked member order
        // under the same gate that protects the observer's snapshot. Acquire
        // only after BEGIN IMMEDIATE so waiting for a writer never holds the
        // gate. No async call or network request is made inside this section.
        void CommitReadback(string stage,long[] observedOrder,long? added=null,bool recovered=false){
            bool entered=false;
            void Enter(){
                Monitor.Enter(membershipGate,ref entered);
                if(Account?.Uid!=saved.Uid||!ReferenceEquals(Directory,original)||!CurrentMembers()||
                   focused!=null&&!focused.Session.Current)
                    throw new InvalidDataException("核实期间账号或目录已变化，保留回执等待复查。");
            }
            try{
                db.AdvancePost(current,stage,beforeAdvance:Enter);
                if(!recovered)focused?.Confirm(observedOrder,added);
                if(!recovered||focused!=null)
                    ObserveReceiptMembers(original,saved.Uid,saved.Collection,observedOrder,focused==null?null:record);
            }finally{
                if(entered)Monitor.Exit(membershipGate);
            }
        }
        var member=group.Members.Contains(saved.Aid);
        if(member&&current.Stage is "等待排序" or "排序待核"&&
            observed.Any(p=>p.Stage is "已受理" or "入集待核"&&group.Members.Contains(p.Aid)))
            return "等待本合集已入集回执独立核实。";
        var videos=batch.Videos.ToDictionary(v=>v.Aid);
        if(!member){
            if(historicCid!=null)return "历史成员不在原合集，保留原稿。";
            if(saved.Stage!="已受理")return "前一次入集未确认，不重复写入。";
            var view=await Get(Api+"view?aid="+saved.Aid,ct);
            if(PublicReceiptCid(saved,manifest,view) is not long cid)
                return manifest==null?"公开稿身份、分 P 或现有合集归属需核实。":
                    "分 P 数量、顺序、编号、标题、时长或合集归属未核实，暂不入集。";
            var existing=await Section(section,ct);
            ValidateSection(existing,section,saved.Collection);
            if(ReceiptRows(existing,saved,section,bound,group,fresh,videos,group.Members,null)==null)
                return "小节归属、成员编号或顺序有变化，等待核实后入集。";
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
            var verify=await ReceiptMembers();
            if(verify==null||verify.OnlySection!=section||verify.Title!=group.Title||verify.Members==null||
               verify.Members.Length!=group.Members.Length+1||!verify.Members.Contains(saved.Aid)||
               !verify.Members.Where(a=>a!=saved.Aid).SequenceEqual(group.Members))return "已请求入集，等待回读。";
            Guard();
            CommitReadback("等待排序",verify.Members,saved.Aid);
            return "已核实入集，下次独立回读后核对顺序。";
        }
        long? memberCid=null;
        if(linked==null||manifest!=null){
            var existingView=await Get(Api+"view?aid="+saved.Aid,ct);
            memberCid=PublicReceiptCid(saved,manifest,existingView,true);
            if(historicCid!=null&&memberCid!=historicCid)return "历史成员的视频编号待核，保留原回执。";
            if(memberCid==null)return "已入集稿件的公开状态、身份、分 P 或归属待核，暂不调整顺序。";
        }
        if(current.Stage is "已受理" or "入集待核"){
            // A delayed acknowledgement is verified now, not at submission time.
            Guard();
            CommitReadback("等待排序",group.Members,recovered:true);
            return "已回读核实入集，下次独立回读后核对顺序。";
        }
        // Membership is independently re-read above and the section below must
        // describe that exact set. Elapsed time adds no evidence and allowing a
        // newer sibling to reset it would indefinitely starve numeric sorting.
        var detail=await Section(section,ct);
        string title=ValidateSection(detail,section,saved.Collection);
        var order=NativeOrder.Plan(detail,section,group.Members,saved.Aid,saved.Episode,out var readback);
        var before=linked==null?ReceiptRows(detail,saved,section,bound,group,fresh,videos,group.Members,memberCid):null;
        if(linked==null&&before==null)return "分节顺序、成员或稿件信息已变化，暂不调整顺序。";
        if(linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,detail,order.Length==0))
            return "核序前成员编号与移出回执不符，保留原顺序。";
        if(order.Length>0){
            if(historicCid!=null)return "历史成员已入集，合集名称不同，仅核对顺序，不自动重排。";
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
               before!=null&&(ReceiptRows(after,saved,section,bound,group,fresh,videos,readback,memberCid) is not {} actual||
                    !actual.SequenceEqual(before.OrderBy(row=>row.Episode)))||
               linked!=null&&!LinkedOrderVerified(db,linked,batch,bound,section,after,true))
                return "排序回读不一致，暂停复核。";
        }
        Guard();
        CommitReadback("已公开入集并核序",readback);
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
