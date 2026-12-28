using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

// The repair plan and inspection identify an existing manual post. They do
// not create a local submission receipt, and must never grant a new post.
internal sealed record HistoricalEditSource(NativeRepairItem Target,HistoricalRepairEvidence Inspection,
    LocalQueueEntry Local,RenderEvidence Render){
    internal CreatorQueueItem QueueItem(int serial){
        var review=Target.InspectionKeys().Review with{Output=Local.Output,Digest=Render.OutputHash,WebOrigin=Inspection.WebOrigin};
        if(Target.Traffic is {} traffic)review=review with{
            Edit=traffic.Reservation(Target,Render.OutputHash,HistoricalTrafficProof.Seconds(Render),Inspection.Observed)};
        var item=new CreatorQueueItem(850000000+serial,Target.Collection.ToString(CultureInfo.InvariantCulture),
            Local.Name,Target.Episode,Local.Title,Local.Output,"done","pending",false,false,false,false,
            null,true){Revision=review};
        return Inspection.Code=="repost_allowed"?item with{HistoricalRepost=this}:item with{Historical=this};
    }
}

// The only archived media hashes here belong to the actual replacement
// files. The old manual video's digest is unknown and remains absent.
internal sealed record NativeHistoricalEdit(NativeRepairItem Target,string Output,string Digest,NativeRevisionInput Input,
    int Category,NativeEditReceipt Receipt,DateTimeOffset? ConfirmedAt=null){
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeTrafficEdit? TrafficEdit {get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal NativeWebOrigin? WebOrigin{get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? Caption{get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool ExactCaptionTitle{get;init;}
    [JsonIgnore] internal string SubmittedTitle=>Caption==null?Target.Original.Title:ExactCaptionTitle?
        CreatorFreshProof.FormatTitle(Target.Original.Title,Caption):CreatorFreshProof.LegacySubmittedTitle(Target.Original.Title,Caption);
    [JsonIgnore] internal NativePost Post=>Target.InspectionKeys().Post with{Title=SubmittedTitle};
    [JsonIgnore] internal NativeReview Review=>Target.InspectionKeys().Review with{
        Title=SubmittedTitle,Output=Output,Digest=Digest,Input=Input,PendingEdit=Receipt,Edit=TrafficEdit,WebOrigin=WebOrigin};
}

public sealed partial class Store {
    void HistoricalEditTable()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_historical_edit(
            uid INTEGER NOT NULL,aid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
            identity TEXT NOT NULL,record TEXT NOT NULL,confirmed INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(uid,aid),UNIQUE(uid,season,ep))
        """);

    internal NativeHistoricalEdit[] PendingHistoricalEdits(long uid)=>HistoricalEdits(uid,false);

    NativeHistoricalEdit[] HistoricalEdits(long uid,bool confirmed,long aid=0){
        if(uid<=0||!MigrationTable("native_historical_edit"))return [];
        using var cmd=Cmd("""
            SELECT aid,season,ep,identity,record FROM native_historical_edit
            WHERE uid=$0 AND confirmed=$1 AND ($2=0 OR aid=$2) ORDER BY rowid
            """,uid,confirmed?1:0,aid);
        using var rows=cmd.ExecuteReader();
        var result=new List<NativeHistoricalEdit>();
        while(rows.Read()){
            var item=JsonSerializer.Deserialize<NativeHistoricalEdit>(rows.GetString(4));
            if(item is not {Target:{Ready:true,Original.Aid:>0} target,Receipt:{Cid:>0,BeforeCid:>0} receipt,
                    Input:{Width:>0,Height:>0},Category:>0}||target.Uid!=uid||target.Original.Aid!=rows.GetInt64(0)||
                target.Collection!=rows.GetInt64(1)||target.Episode!=rows.GetInt32(2)||
                HistoricalRepairEvidence.Key(target)!=rows.GetString(3)||receipt.BeforeCid==receipt.Cid||
                item.Caption is not (null or "简中" or "简繁" or "繁中")||
                item.WebOrigin is {} origin&&(!origin.Valid||origin.Category!=item.Category)||
                !ValidRevisionDigest(item.Digest)||!ValidRevisionDigest(item.Input.Digest)||
                string.IsNullOrWhiteSpace(item.Output)||string.IsNullOrWhiteSpace(item.Input.File)||
                receipt.Sent==default||receipt.Sent>DateTimeOffset.UtcNow||confirmed!=item.ConfirmedAt.HasValue||
                item.ConfirmedAt<receipt.Sent||
                (target.Traffic==null)!=(item.TrafficEdit==null)||
                target.Traffic is {} original&&(original.Category!=item.Category||original.BeforeCid!=receipt.BeforeCid||
                    item.TrafficEdit is not {Phase:NativeTrafficEdit.Editing} traffic||traffic.Started>receipt.Sent||
                    traffic!=original.Reservation(target,item.Digest,traffic.ExpectedSeconds,traffic.Started)))
                throw new InvalidDataException("历史稿修订回执未能核实，暂停重复操作。");
            result.Add(item);
        }
        return result.ToArray();
    }

    static InvalidDataException InvalidHistoricalEdit()=>new("历史稿的账号、权限、素材或单集身份已变化，未提交编辑。");
    async Task<T> WithHistoricalMedia<T>(NativeCreator active,NativeAutoSlot grant,
        CreatorQueueItem item,Action guard,IProgress<NativeProgress> progress,CancellationToken ct,
        Func<NativeRevisionInput,Action,Action,NativeCategory,Task<T>> submit){
        static InvalidDataException Changed()=>new("历史稿的账号、权限、素材或单集身份已变化，未提交编辑。");
        if(item.HistoricalCandidate is not {} source||active.Account is not {} user||active.Directory is not {} directory||
            !grant.Continuous||grant.SelectedCategory is not {Animation:true,Tid:>0} category||
            item.Index is <=850000000 or >=900000000||item!=source.QueueItem(item.Index-850000000))
            throw Changed();
        var (t,inspection,local,render)=source;
        if(user.Uid!=t.Uid||inspection is not {Code:"edit_attempt" or "repost_allowed",Cid:>0}||
            !t.Ready||local.Traffic!=t.Traffic||
            inspection.WebOrigin is {} web&&(!web.Valid||web.Category!=category.Tid||item.Historical==null||
                item.HistoricalRepost!=null||item.Revision?.WebOrigin!=web)||
            t.Traffic is {} traffic&&(traffic.Category!=category.Tid||traffic.BeforeCid!=inspection.Cid||
                inspection.Code!="edit_attempt"||item.Historical==null||!TrafficDirectoryMatches(item.Revision!,directory,DateTimeOffset.UtcNow))||
            inspection.Code=="repost_allowed"&&!NativeRepairPlan.HistoricalRepostReason(t.Original)||
            inspection.Identity!=HistoricalRepairEvidence.Key(t)||local.Raw.Show!=t.ShowId||local.Subject!=t.Subject||
            local.Season!=t.Season||local.Collection!=t.Collection||local.Raw.Episode!=t.Episode||
            local.Kind!="补档"||local.Caption is not ("简中" or "简繁" or "繁中")||
            CreatorFreshProof.FormatTitle(t.Original.Title,local.Caption)!=local.Title||item.Title!=local.Title||local.Title.Length>80||
            local.Title!=t.Original.Title&&directory.Videos.Any(v=>v.Title==local.Title)||
            render.Timeline!=TimelineRecipe.Short||render.Output!=local.Output)throw Changed();
        void Check(){
            ct.ThrowIfCancellationRequested();
            RequireSeriesOpen(t.Uid,t.Collection);
            guard();
            if(!ReferenceEquals(active.Account,user)||!ReferenceEquals(active.Directory,directory)||
                !grant.ValidAt(DateTimeOffset.UtcNow))throw Changed();
        }
        void Verify(){
            Check();
            var now=DateTimeOffset.UtcNow;
            var latest=HistoricalEvidence(t);
            if(!inspection.SameDecision(latest,now)||latest!.Due(now)||!active.Categories.Contains(category)||!grant.Includes(item)||
               !grant.SameScope(this,user.Uid,now)||PostingHoldActive(t.Uid,now)||
               !HistoricalRepairTargets(t.Uid,directory).Contains(t)||
               !HistoricalSlotFree(t,render.OutputHash)||!ReceptionRule(t.ShowId,t.Season).Includes(t.Episode)||
               Intakes().Any(i=>i.Show==t.ShowId&&i.Episode==t.Episode)||
               PendingHistoricalEdits(t.Uid).Any(p=>p.Target.Original.Aid==t.Original.Aid||
                   p.Target.Collection==t.Collection&&p.Target.Episode==t.Episode||p.Digest==render.OutputHash)||
               PendingHistoricalReposts(t.Uid).Any(p=>p.Target.Original.Aid==t.Original.Aid||
                   p.Target.Collection==t.Collection&&p.Target.Episode==t.Episode||p.Digest==render.OutputHash)||
               LocalEpisodeRender.Read(local,out _)!=render)throw Changed();
        }
        Verify();
        var path=db.DataSource;
        using var raw=File.OpenRead(local.Raw.Path);
        using var output=File.OpenRead(local.Output);
        var proof=LocalProof(local,item,render);
        progress.Report(new($"核对第 {t.Episode} 话历史原稿与"+(t.Traffic==null?"短版成片":"第一档加长成片")));
        if(!await Task.Run(()=>{
            using var reader=new Store(path);
            return reader.VerifyLocal(local,proof,ct);
        },ct))throw Changed();
        var media=await LocalProgrammeQuality.RequireAsync(local.Raw.Path,ConfiguredEncoder()??throw Changed(),ct);
        var scan=await ProgrammeAdGuard.RequireClean(local.Raw.Path,ConfiguredEncoder()??throw Changed(),media,render.SourceHash,ct);
        if(scan.Caption is "简中" or "繁中" or "简繁"&&CreatorFreshProof.FormatTitle(t.Original.Title,scan.Caption)!=item.Title)
            throw new InvalidDataException("实片字幕与补档标题不一致，重新排片后再提交。");
        var input=new NativeRevisionInput(local.Raw.Path,media.Width,media.Height,render.SourceHash);
        Verify();
        return await submit(input,Check,Verify,category);
    }
    internal Task<NativeEditOutcome> RunHistoricalEditAsync(NativeCreator active,NativeAutoSlot grant,
        CreatorQueueItem item,Action guard,IProgress<NativeProgress> progress,CancellationToken ct){
        if(item.Historical is not {Inspection.Code:"edit_attempt"} source)throw InvalidHistoricalEdit();
        return WithHistoricalMedia(active,grant,item,guard,progress,ct,(input,check,verify,category)=>
            SendHistoricalEdit(active,item,source,input,check,verify,category,progress,ct));
    }
    async Task<NativeEditOutcome> SendHistoricalEdit(NativeCreator active,CreatorQueueItem item,HistoricalEditSource source,
        NativeRevisionInput input,Action Check,Action Verify,NativeCategory category,IProgress<NativeProgress> progress,CancellationToken ct){
        static InvalidDataException Changed()=>InvalidHistoricalEdit();
        var (t,inspection,local,render)=source;
        var review=item.Revision! with{Input=input};
        var post=t.InspectionKeys().Post;
        NativeHistoricalEdit? sent=null;
        string decision="";
        void Register(long cid,long before){
            if(cid<=0||before!=inspection.Cid||cid==before||sent!=null)throw Changed();
            sent=Atomic(()=>{
                Verify();
                HistoricalEditTable();
                var receipt=new NativeEditReceipt(cid,DateTimeOffset.UtcNow,BeforeCid:before,PayloadRevision:3);
                var next=new NativeHistoricalEdit(t,local.Output,render.OutputHash,input,category.Tid,receipt){
                    TrafficEdit=review.Edit,WebOrigin=inspection.WebOrigin,Caption=local.Caption,ExactCaptionTitle=true};
                Exec("""
                    INSERT INTO native_historical_edit(uid,aid,season,ep,identity,record)
                    VALUES($0,$1,$2,$3,$4,$5)
                    """,t.Uid,post.Aid,t.Collection,t.Episode,inspection.Identity,JsonSerializer.Serialize(next));
                RegisterEditAttempt(next.Review);
                Event("NATIVE_HISTORY_SENT",$"{t.Collection} E{t.Episode} · 历史原稿编辑发送前已登记，待回查");
                return next;
            });
        }
        void Observe(string code){
            decision=code;
            if(sent!=null)NoteOriginalDecision(sent.Review,code);
        }
        NativeEditOutcome outcome;
        try{
            (outcome,_)=await active.EditOriginalAsync(post,review,Check,progress,ct,Register,Observe,
                historicalCid:inspection.Cid,historicalCategory:category.Tid,
                historicalOrigin:inspection.WebOrigin,historicalCaption:local.Caption,historicalReturn:inspection.ReturnProof,
                renewHistorical:detail=>RenewHistoricalProof(source,active.Directory??throw Changed(),detail),
                checkSeries:token=>active.CheckSeriesBeforeCommit(this,t.Uid,t.Collection,t.Episode,token),preuploadStore:this);
        }catch(Exception error){
            bool quota=NativeCreator.DailyQuotaReached(error);
            bool login=NativeCreator.NeedsLogin(error);
            if(sent!=null){
                if(login||NativeCreator.ResponseEndpoint(error)=="/x/vu/web/edit"&&
                    (quota||NativeCreator.SubmissionFrequencyRestricted(error))){
                    Atomic(()=>{
                        if(!SetHistoricalReservation(sent,null))return false;
                        OptionalEditEvidence(()=>RecordEditAttempt(sent.Review,"rejected",
                            login?"login_required":quota?"quota":"frequency",NativeCreator.ResponseCode(error)));
                        return true;
                    });
                }else RecordInterruptedEdit(sent.Review,error);
            }
            if(quota)throw new UploadQuotaWaitException(t.Uid,StartUploadQuota(t.Uid,DateTimeOffset.UtcNow,error),error);
            throw;
        }
        return Atomic(()=>{
            if(sent!=null){
                if(outcome==NativeEditOutcome.Submitted){
                    if(!SetHistoricalReservation(sent,sent with{Receipt=sent.Receipt with{Accepted=true}}))throw Changed();
                    OptionalEditEvidence(()=>RecordEditAttempt(sent.Review,"submitted","acknowledged",0));
                }else if(outcome==NativeEditOutcome.Unavailable){
                    if(!SetHistoricalReservation(sent,null))throw Changed();
                    OptionalEditEvidence(()=>RecordEditAttempt(sent.Review,"unavailable","explicit_refusal"));
                }else OptionalEditEvidence(()=>RecordEditAttempt(sent.Review,"unconfirmed","receipt_unknown"));
            }
            if(outcome is NativeEditOutcome.NeedsAttention or NativeEditOutcome.Unavailable){
                string code=decision is "rights_complaint" or "copyright_restricted" or "publication_restricted" or
                    "sexual_hold" or "under_review" or "edit_disabled" or "locked" or "replace_disabled" or
                    "web_settings_incomplete" or "creation_statement_invalid" or "copyright_changed"?decision:
                    outcome==NativeEditOutcome.Unavailable?"edit_denied":"unverified";
                Exec("""
                    UPDATE native_repair_evidence SET code=$0,observed=$1
                    WHERE uid=$2 AND aid=$3 AND identity=$4 AND observed=$5
                    """,code,DateTimeOffset.UtcNow.UtcTicks,t.Uid,post.Aid,inspection.Identity,inspection.Observed.UtcTicks);
            }
            Event("NATIVE_HISTORY_RESULT",$"{t.Collection} E{t.Episode} · {outcome}");
            return outcome;
        });
    }


    bool HistoricalSlotFree(NativeRepairItem t,string digest){
        if(Shows().Where(s=>s.Season==t.Collection.ToString(CultureInfo.InvariantCulture)).Take(2).ToArray()
               is not [var owner]||owner.Id!=t.ShowId||BangumiFor(t.ShowId)!=t.Subject||
           BangumiEntries().SingleOrDefault(b=>b.Id==t.Subject) is not {} entry||LocalOrdinal(owner,entry)!=t.Season||
           PartCoverage(t.Uid).Contains((t.Collection,t.Episode)))return false;
        return !NativePosts(t.Uid).Concat(PreviousForCleanup(t.Uid)).Any(p=>
                   p.Aid==t.Original.Aid||p.Bvid==t.Original.Bvid||p.Title==t.Original.Title||p.Sha256==digest||
                   p.Collection==t.Collection&&p.Episode==t.Episode)&&
               !NativeReviews(t.Uid).Any(r=>r.Aid==t.Original.Aid||r.Bvid==t.Original.Bvid||
                   r.Title==t.Original.Title||r.Digest==digest||r.Collection==t.Collection&&r.Episode==t.Episode);
    }

    // Only an independent owner read of this exact edit can promote it to a
    // normal receipt. Even a successful HTTP response cannot do so by itself.
    internal bool MatchHistoricalEdit(NativeHistoricalEdit sent,NativeArchiveReadback read)=>Atomic(()=>{
        var t=sent.Target;
        var receipt=sent.Receipt;
        if(sent.ConfirmedAt!=null||!read.OwnerConfirmed||read.Uid!=t.Uid||read.Aid!=t.Original.Aid||
            read.Bvid!=t.Original.Bvid||read.Title!=sent.SubmittedTitle||read.Parts!=1||
            read.Cid!=receipt.Cid||read.Cid==receipt.BeforeCid||read.Category!=sent.Category||
            (sent.WebOrigin is {} web?!web.Matches(read):read.Copyright!=1)||
            read.State==0&&read.Pending||read.State is -2 or -4&&read.ReviewPending||
            sent.TrafficEdit is {} traffic&&(read.State is not (0 or -2 or -4)||read.ReviewPending||
                read.Duration is not long seconds||Math.Abs((double)seconds-traffic.ExpectedSeconds)>4)||
            !PendingHistoricalEdits(t.Uid).Contains(sent)||!HistoricalSlotFree(t,sent.Digest))return false;
        var stamp=DateTimeOffset.UtcNow;
        if(!SetHistoricalReservation(sent,sent with{ConfirmedAt=stamp}))return false;
        Exec("""
            INSERT INTO native_posts(uid,season,ep,title,digest,aid,bvid,stage,updated)
            VALUES($0,$1,$2,$3,$4,$5,$6,'已受理',$7)
            """,t.Uid,t.Collection,t.Episode,read.Title,sent.Digest,read.Aid,read.Bvid,stamp.ToString("O"));
        if(sent.TrafficEdit is {} first)
            WriteReview(sent.Review with{PendingEdit=null,Edit=first.Outcome(NativeEditOutcome.Submitted,receipt.Sent)});
        else WriteReview(new NativeReview(t.Uid,t.Collection,t.Episode,read.Aid,read.Bvid,read.Title,0,false,
            "编辑已受理",""){PreviouslyPublic=true,WebOrigin=sent.WebOrigin});
        Event("NATIVE_HISTORY_CONFIRMED",$"{t.Collection} E{t.Episode} · 历史原稿已回读同稿新视频");
        return true;
    });

    bool SetHistoricalReservation(NativeHistoricalEdit prior,NativeHistoricalEdit? next){
        var t=prior.Target;
        var condition=" WHERE uid=$0 AND aid=$1 AND identity=$2 AND record=$3 AND confirmed=0";
        object[] keys=[t.Uid,t.Original.Aid,HistoricalRepairEvidence.Key(t),JsonSerializer.Serialize(prior)];
        using var command=next==null?Cmd("DELETE FROM native_historical_edit"+condition,keys):
            Cmd("UPDATE native_historical_edit SET record=$4,confirmed=$5"+condition,
                [..keys,JsonSerializer.Serialize(next),next.ConfirmedAt==null?0:1]);
        return command.ExecuteNonQuery()==1;
    }

}
