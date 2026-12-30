using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

// A write fence on the exact, existing post. An accepted edit does not
// create another AID or increment the number of current episode slots.
internal sealed record NativeEditReceipt(long Cid, DateTimeOffset Sent, bool Accepted=false,long? BeforeCid=null,int PayloadRevision=0){
    // The immutable JSON string participates in record equality across
    // restarts. Cid remains the first part for older, single-CID consumers.
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? PartCids{get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? BeforePartCids{get;init;}
    static long[]? OrderedIds(string? text,long? head){
        if(text is not {Length:>=3 and <=200002}||head is not >0)return null;
        try{
            var ids=JsonSerializer.Deserialize<long[]>(text);
            return ids is {Length:>0 and <=10000}&&ids[0]==head&&ids.All(id=>id is >0 and <=9007199254740991)&&
                ids.Distinct().Count()==ids.Length&&JsonSerializer.Serialize(ids)==text?ids:null;
        }catch(JsonException){return null;}
    }
    internal long[]? TargetCids(){
        if(PartCids==null)return PayloadRevision<4&&BeforePartCids==null&&Cid>0&&Cid!=BeforeCid?[Cid]:null;
        if(BeforeCid is not >0||OrderedIds(PartCids,Cid) is not {} ids)return null;
        if(PayloadRevision==4)return BeforePartCids==null&&!ids.Contains(BeforeCid.Value)?ids:null;
        return PayloadRevision==5&&OrderedIds(BeforePartCids,BeforeCid) is {} prior&&
            prior.Length>1&&prior.Length==ids.Length&&!prior.Intersect(ids).Any()?ids:null;
    }
    internal TimeSpan ReadInterval(DateTimeOffset now){
        var age=now-Sent;
        if(age>=TimeSpan.FromDays(1))return TimeSpan.FromMinutes(30);
        if(age>=TimeSpan.FromHours(1))return TimeSpan.FromMinutes(10);
        if(age>=TimeSpan.FromMinutes(15))return TimeSpan.FromMinutes(2);
        return age<TimeSpan.FromMinutes(1)&&Accepted?TimeSpan.FromSeconds(10):TimeSpan.FromSeconds(30);
    }
}

public sealed partial class Store {
    // A failed diagnostic must not turn a completed POST into a different
    // result. Never suppress a fault that rolled back the enclosing fence.
    void OptionalEditEvidence(Action write){
        var mode=SQLitePCL.raw.sqlite3_get_autocommit(db.Handle!);
        try{write();}
        catch(Exception e)when((e is Microsoft.Data.Sqlite.SqliteException or IOException or
              InvalidDataException or UnauthorizedAccessException or TimeoutException)&&
              SQLitePCL.raw.sqlite3_get_autocommit(db.Handle!)==mode){}
    }

    // This is an append-only identity per dispatch. Observations never grant
    // a retry and never change NativeReview equality or the CID readback fence.
    void RegisterEditAttempt(NativeReview row){
        var sent=row.PendingEdit!;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_edit_attempts(
                uid INTEGER NOT NULL,aid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
                before_cid INTEGER,target_cid INTEGER NOT NULL,sent TEXT NOT NULL,payload_revision INTEGER NOT NULL,
                outcome TEXT NOT NULL,observation TEXT,response_code INTEGER,observed_at TEXT,finished_at TEXT,
                PRIMARY KEY(uid,aid,target_cid,sent))
            """);
        Exec("""
            INSERT INTO native_edit_attempts(uid,aid,season,ep,before_cid,target_cid,sent,payload_revision,outcome)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,'registered')
            """,row.Uid,row.Aid,row.Collection,row.Episode,(object?)sent.BeforeCid??DBNull.Value,
            sent.Cid,sent.Sent.ToString("O"),sent.PayloadRevision);
    }

    // Keep the first bounded observation even if the process exits between
    // the response callback and FinishOriginalEdit. Never backfill old attempts.
    bool RecordEditAttempt(NativeReview row,string? outcome,string observation,long? code=null){
        if(row.PendingEdit is not {} sent||!MigrationTable("native_edit_attempts"))return false;
        using var update=Cmd("""
            UPDATE native_edit_attempts SET outcome=COALESCE($8,outcome),
                response_code=CASE WHEN observation IS NULL THEN $10 ELSE response_code END,
                observation=COALESCE(observation,$9),observed_at=COALESCE(observed_at,$11),
                finished_at=CASE WHEN $8 IS NOT NULL THEN $11 END
            WHERE uid=$0 AND aid=$1 AND season=$2 AND ep=$3 AND before_cid IS $4 AND target_cid=$5
              AND sent=$6 AND payload_revision=$7 AND outcome='registered' AND ($8 IS NOT NULL OR observation IS NULL)
            """,row.Uid,row.Aid,row.Collection,row.Episode,(object?)sent.BeforeCid??DBNull.Value,
            sent.Cid,sent.Sent.ToString("O"),sent.PayloadRevision,(object?)outcome??DBNull.Value,
            observation,(object?)code??DBNull.Value,DateTimeOffset.UtcNow.ToString("O"));
        return update.ExecuteNonQuery()==1;
    }

    static (string Kind,long? Code)? EditObservation(string tag){
        const string prefix="edit_response_";
        if(tag.StartsWith(prefix,StringComparison.Ordinal)){
            var culture=System.Globalization.CultureInfo.InvariantCulture;
            var digits=tag[prefix.Length..];
            if(long.TryParse(digits.Replace('n','-'),System.Globalization.NumberStyles.AllowLeadingSign,culture,out var value)&&
               value!=0&&digits==value.ToString(culture).Replace('-','n'))return ("platform_response",value);
            return null;
        }
        return tag switch{
            "accepted_without_ids"=>("accepted_without_ids",0),
            "receipt_ids_mismatch"=>("receipt_ids_mismatch",0),
            "edit_reply_TaskCanceledException" or "edit_reply_OperationCanceledException"=>("cancelled",null),
            "edit_reply_TimeoutException"=>("timeout",null),
            "edit_reply_HttpRequestException" or "edit_reply_IOException"=>("transport_unknown",null),
            "edit_reply_InvalidDataException" or "edit_reply_JsonException"=>("invalid_response",null),
            _=>null
        };
    }

    internal void RecordInterruptedEdit(NativeReview row,Exception error){
        // A challenge may carry the edit route for diagnostics. Its HTTP status
        // or challenge code is not a definitive reply to the edit itself.
        var code=!NativeCreator.VerificationRequired(error)&&NativeCreator.ResponseEndpoint(error)=="/x/vu/web/edit"
            ?NativeCreator.ResponseCode(error):null;
        string kind=code!=null?"platform_response":NativeCreator.RequiresPause(error)?"platform_pause":
            error switch{
                OperationCanceledException=>"cancelled",TimeoutException=>"timeout",
                HttpRequestException or IOException=>"transport_unknown",
                InvalidDataException or System.Text.Json.JsonException=>"invalid_response",
                _=>"receipt_unknown"
            };
        OptionalEditEvidence(()=>RecordEditAttempt(row,"unconfirmed",kind,code));
    }

    internal void NoteOriginalDecision(NativeReview row,string code){
        if(code.Length>48||!code.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_'))return;
        if(row.PendingEdit!=null){
            if(EditObservation(code) is not {} details)return;
            OptionalEditEvidence(()=>Atomic(()=>{
                if(!RecordEditAttempt(row,null,details.Kind,details.Code))return false;
                Event("NATIVE_EDIT_CHECK",$"{row.Collection} E{row.Episode} · {code}");
                return true;
            }));
            return;
        }
        if(code is "rights_complaint" or "copyright_restricted" or "sexual_hold" or "locked_publication_restricted"&&!row.Restricted){
            Atomic(()=>{
                if(row.PendingEdit!=null||!NativeReviews(row.Uid).Contains(row)||
                   !NativePosts(row.Uid).Any(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Collection==row.Collection&&
                       p.Title==row.Title&&p.Episode==row.Episode))return false;
                ApplyReviewHold(row,code);
                return true;
            });
        }
        Event("NATIVE_EDIT_CHECK",$"{row.Collection} E{row.Episode} · {code}");
    }
    void ApplyReviewHold(NativeReview row,string code){
        ForgetSplitDecision(row);
        var stopped=row with{Action=NativeReview.SexualHold,Reason=NativeReview.OwnerSexualHold};
        // Drop only the unsubmitted revision. The last accepted round
        // and its original part IDs stay bound to that submission.
        if(row.SeriesRound is {} round&&row.SingleSplit==null&&row.Edit==null&&
           NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is {} post&&PriorSeriesParts(post,row)!=null)
            stopped=stopped with{Attempt=round.Level,Passed=false,PreviouslyPublic=row.HadPublicReceipt,
                Output="",Digest="",Input=null,PartList=null,OutputCaption=null,SplitCaption=null,
                RestartAid=0,BeforeRestart=null,Split=null,SeriesChoice=false,SeriesToken=null,ManualSource=null};
        WriteReview(code=="rights_complaint"?row with{Reason="原稿详情已确认权利投诉"}:
            code=="copyright_restricted"?row with{Reason=NativeReview.OriginalCopyrightRestriction}:
            code=="locked_publication_restricted"?row with{Reason=NativeReview.OriginalPublicationRestriction}:
            stopped);
    }

    // Validate the exact revision as it was just before the send fence.
    // Reading a server response must never require local files to still exist.
    static bool VerifiedEditParts(NativeReview row,NativeEditReceipt receipt,out EpisodePart[]? parts){
        parts=null;
        var priorCids=row.SeriesRound?.Cids??ReviewedBeforePartCids(row);
        if(row.ReviewedRestart&&row.Reviewed?.Matches(row)!=true||
           (priorCids!=null)!=(receipt.PayloadRevision==5)||priorCids!=receipt.BeforePartCids||
           row.SeriesRound is {} round&&(row.SingleSplit!=null||row.WebOrigin!=null||row.RemovedSource!=null||
               round.Cids!=receipt.BeforePartCids))return false;
        if(receipt.PartCids==null)return receipt.PayloadRevision<4&&receipt.BeforePartCids==null&&row.Split==null&&row.PartList==null;
        var candidate=row with{PendingEdit=null};
        if(!candidate.CanSubmitRevision||candidate is not {Action:NativeReview.ReplacedAction,Split:not null,
            PartList:not null,Edit:null,Attempt:-1}||row.RestartAid!=row.Aid||
            candidate.SingleSplit is {} permit&&!permit.Matches(candidate)||
            receipt.TargetCids() is not {} cids)return false;
        try{
            var list=JsonSerializer.Deserialize<EpisodePart[]>(candidate.PartList);
            if(list==null||list.Length!=cids.Length)return false;
            var validation=new CreatorQueueItem(0,row.Collection.ToString(),"",row.Episode,row.SubmittedTitle,
                row.Output,"","",true,false,true,false,null){Revision=candidate,Parts=list};
            if(NativePartUpload.Issue(validation,row.Digest)!=null)return false;
            parts=list;
            return true;
        }catch(Exception e)when(e is JsonException or ArgumentException or InvalidDataException or OverflowException){return false;}
    }
    internal NativeReview BeginOriginalEdit(NativePost post,NativeReview row,long cid,long? beforeCid=null,long[]? partCids=null,
        long[]? beforePartCids=null)=>Atomic(()=>BeginOriginalEditCore(post,row,cid,beforeCid,partCids,beforePartCids));

    NativeReview BeginOriginalEditCore(NativePost post,NativeReview row,long cid,long? beforeCid,long[]? partCids=null,
        long[]? beforePartCids=null){
        if(HasSeriesStop(post.Uid,post.Collection)&&(row.SingleSplit==null||!SingleSplitAuthorized(post.Uid,row)))
            throw new SeriesPostingStopped(post.Uid,post.Collection);
        beforeCid??=row.Edit?.BeforeCid;
        if(cid<=0||beforeCid is <=0||beforeCid==cid||row.Edit!=null&&beforeCid!=row.Edit.BeforeCid||
           row.PendingEdit!=null||row.Aid<=0||row.Uid!=post.Uid||row.Collection!=post.Collection||
           row.Episode!=post.Episode||row.Title!=post.Title||row.Aid!=post.Aid||row.Bvid!=post.Bvid||
           !ValidRevisionDigest(row.Digest)||!ValidRevisionDigest(row.Input?.Digest)||
           !(row.CanSubmitRevision||row.Edit is {Phase:NativeTrafficEdit.Editing} edit&&edit.Matches(row))||
           !NativePosts(row.Uid).Contains(post)||!NativeReviews(row.Uid).Contains(row)||
           row.SubmittedTitle.Length>80||row.SubmittedTitle!=row.Title&&
               NativePosts(row.Uid).Any(p=>p.Aid!=row.Aid&&p.Title==row.SubmittedTitle)||
           PostingHoldActive(post.Uid,DateTimeOffset.UtcNow))
            throw new InvalidDataException("原稿或修订状态已变化，未提交编辑。");
        if(!CurrentRevisionMode(row))throw new InvalidDataException("原稿投稿方式或分 P 授权已变化，未提交。");
        if(row.ReviewedRestart&&(!ReviewedOriginalParts(post,row)||beforeCid==null||
           row.Reviewed!.OldCids!=null&&(partCids==null||beforePartCids==null||
               JsonSerializer.Serialize(beforePartCids)!=row.Reviewed.OldCids)))
            throw new InvalidDataException("已审阅的原片或原稿分段编号已变化，未提交编辑。");
        if(row.SeriesRound!=null&&(row.SingleSplit!=null||!AuthorizedSeriesRevision(row)||
           PriorSeriesParts(post,row) is not {Length:>1} prior||beforePartCids==null||
           !prior.Select(p=>p.UploadedCid).SequenceEqual(beforePartCids)))
            throw new InvalidDataException("整部分 P 授权或原稿视频编号已变化，未提交编辑。");
        var receipt=new NativeEditReceipt(cid,DateTimeOffset.UtcNow,BeforeCid:beforeCid,PayloadRevision:beforePartCids!=null?5:partCids==null?3:4){
            PartCids=partCids==null?null:JsonSerializer.Serialize(partCids),
            BeforePartCids=beforePartCids==null?null:JsonSerializer.Serialize(beforePartCids)
        };
        if(!VerifiedEditParts(row,receipt,out _)||partCids!=null&&post.Sha256==row.Digest)
            throw new InvalidDataException("同稿分 P 的编号、顺序或修订清单与本次上传不符，未提交。");
        var saved=row with{PendingEdit=receipt};
        WriteReview(saved);
        RegisterEditAttempt(saved);
        Event("NATIVE_EDIT_SENT",$"{row.Collection} E{row.Episode} · 编辑发送前已登记，待回查");
        return saved;
    }

    internal NativeReview FinishOriginalEdit(NativeReview row,NativeEditOutcome outcome)=>Atomic(()=>{
        if(row.PendingEdit is not {} receipt||!NativeReviews(row.Uid).Contains(row))
            throw new InvalidDataException("编辑回执已变化，先回读原稿。");
        var next=outcome switch{
            NativeEditOutcome.Submitted=>row with{PendingEdit=receipt with{Accepted=true}},
            NativeEditOutcome.Unavailable=>row with{PendingEdit=null},
            _=>row
        };
        WriteReview(next);
        OptionalEditEvidence(()=>{
            if(outcome==NativeEditOutcome.Submitted)RecordEditAttempt(row,"submitted","acknowledged",0);
            else if(outcome==NativeEditOutcome.Unavailable)RecordEditAttempt(row,"unavailable","explicit_refusal");
            else RecordEditAttempt(row,"unconfirmed","receipt_unknown");
        });
        OptionalEditEvidence(()=>Event("NATIVE_EDIT_RESULT",$"{row.Collection} E{row.Episode} · {outcome}"));
        return next;
    });

    internal bool CancelRejectedOriginalEdit(NativeReview sent,Exception rejection)=>Atomic(()=>{
        // Releasing the fence is not permission to switch to a new submission.
        // Unknown replies, network failures and accepted edits remain reserved.
        if(sent.PendingEdit is not {Accepted:false}||
           !(NativeCreator.NeedsLogin(rejection)||NativeCreator.ResponseEndpoint(rejection)=="/x/vu/web/edit"&&
             (NativeCreator.DailyQuotaReached(rejection)||NativeCreator.SubmissionFrequencyRestricted(rejection)))||
           !NativeReviews(sent.Uid).Contains(sent))return false;
        WriteReview(sent with{PendingEdit=null,Edit=sent.Edit?.Phase==NativeTrafficEdit.Editing?null:sent.Edit});
        OptionalEditEvidence(()=>RecordEditAttempt(sent,"rejected",NativeCreator.NeedsLogin(rejection)?"login_required":
            NativeCreator.DailyQuotaReached(rejection)?"quota":"frequency",
            NativeCreator.ResponseEndpoint(rejection)=="/x/vu/web/edit"?NativeCreator.ResponseCode(rejection):null));
        OptionalEditEvidence(()=>Event("NATIVE_EDIT_REJECTED",$"{sent.Collection} E{sent.Episode} · 平台明确未受理，保留本次成片"));
        return true;
    });

    // v0.56.06 alone recorded explicit parameter failures without a structured
    // receipt. Match a single bounded journal triplet and the OLD live part.
    // A timeout, missing log, new CID, ongoing audit or a v2 request never
    // authorizes another attempt. No path here authorizes a new submission.
    internal bool RestoreRejectedPayload(NativePost post,NativeReview row,NativeArchiveReadback read,CreatorDirectory? directory=null)=>Atomic(()=>{
        if(!read.OwnerConfirmed||row.PendingEdit is not {PayloadRevision:0 or 2,Accepted:false,Cid:>0} sent||
           !CredibleReceipt(row,sent,DateTimeOffset.UtcNow)||
           row.Edit is not {Phase:NativeTrafficEdit.Editing,Accepted:null} before||
           !before.Matches(row)||!row.Restricted||row.Action!=NativeReview.First||before.FirstDigest!=row.Digest||
           post.Uid!=row.Uid||post.Collection!=row.Collection||post.Episode!=row.Episode||
           post.Aid!=row.Aid||post.Bvid!=row.Bvid||post.Title!=row.Title||post.Stage!="已公开入集并核序"||
           read.Uid!=row.Uid||read.Aid!=row.Aid||read.Bvid!=row.Bvid||read.Title!=row.Title||
           read.State!=0||read.Pending||read.Parts!=1||read.Cid!=before.BeforeCid||
           !read.Affected&&(!read.Normal||directory==null||directory.Captured<=sent.Sent||
               !TrafficDirectoryMatches(row,directory,DateTimeOffset.UtcNow))||
           sent.Cid==read.Cid||read.Duration!=before.OriginalSeconds||read.Copyright!=1||
           NativeReview.SubmissionForbidden(read.Explanation)||sent.Sent<before.Started||
           sent.Sent>DateTimeOffset.UtcNow||!NativeReviews(row.Uid).Contains(row)||!NativePosts(row.Uid).Contains(post))
            return false;
        string key=$"{row.Collection} E{row.Episode} · ";
        using(var cmd=Cmd("""
            SELECT kind,detail,at FROM events WHERE kind IN ('NATIVE_EDIT_SENT','NATIVE_EDIT_CHECK','NATIVE_EDIT_RESULT')
                AND at>=$0 AND at<=$1 AND detail LIKE $2 ORDER BY id LIMIT 4
            """,sent.Sent.ToString("O"),sent.Sent.AddSeconds(40).ToString("O"),key+"%"))
        using(var reader=cmd.ExecuteReader()){
            if(!reader.Read()||reader.GetString(0)!="NATIVE_EDIT_SENT"||reader.GetString(1)!=key+"编辑发送前已登记，待回查"||
               !DateTimeOffset.TryParse(reader.GetString(2),out var logged)||logged<sent.Sent||logged>sent.Sent.AddSeconds(1)||
               !reader.Read()||reader.GetString(0)!="NATIVE_EDIT_CHECK"||reader.GetString(1)!=key+"edit_response_21001"||
               !reader.Read()||reader.GetString(0)!="NATIVE_EDIT_RESULT"||reader.GetString(1)!=key+"Unconfirmed"||reader.Read())return false;
        }
        WriteReview(row with{Edit=null,PendingEdit=null});
        Event("NATIVE_EDIT_PAYLOAD_RECOVERED",key+$"AID {row.Aid} · 原稿未变，旧参数被明确拒绝，沿用已核实成片");
        return true;
    });

    // A policy may be disabled while the server is processing the request.
    // Reconcile an existing write against its archived source, never a new grant.
    bool MatchesSeriesEditSource(NativePost post,NativeReview row)=>
        (!row.ReviewedRestart||ReviewedOriginalParts(post,row))&&(row.SeriesRound==null||PriorSeriesParts(post,row)!=null);
    internal bool MatchOriginalEdit(NativePost post,NativeReview row,NativeArchiveReadback read)=>Atomic(()=>{
        if(row.PendingEdit is not {Cid:>0} edit||!CredibleReceipt(row,edit,DateTimeOffset.UtcNow)||
           !VerifiedEditParts(row,edit,out var parts)||edit.TargetCids() is not {} targets||!MatchesSeriesEditSource(post,row)||
           read.Uid!=row.Uid||read.Aid!=row.Aid||read.Bvid!=row.Bvid||
           read.Title!=row.SubmittedTitle||
           post.Uid!=row.Uid||post.Aid!=row.Aid||post.Bvid!=row.Bvid||post.Episode!=row.Episode||
           post.Collection!=row.Collection||post.Title!=row.Title||
           !ValidRevisionDigest(post.Sha256)||
           !NativePosts(row.Uid).Contains(post)||!NativeReviews(row.Uid).Contains(row))return false;
        // Older traffic records keep the original CID on Edit. No CID is
        // inferred from elapsed time, video duration or number ordering.
        var before=edit.BeforeCid??row.Edit?.BeforeCid;
        string? mismatch=!read.OwnerConfirmed&&(!read.OwnerOmitted||read.CorroboratedEdit!=edit)?"原稿归属未核实":
            read.Parts!=targets.Length?"分 P 数量已变化":
            read.Parts==1&&read.Cid is not >0?"未返回视频编号":
            read.Parts==1&&read.Cid==before?"仍为原视频":
            read.Parts==1&&read.Cid!=edit.Cid?"返回其他视频编号":
            read.Parts>1&&read.PartCids!=edit.PartCids?"分 P 编号或顺序未匹配":
            row.WebOrigin is {} web&&!web.Matches(read)?"原稿投稿类型、声明或来源已变化":
            read.State==0&&read.Pending||read.State is -2 or -4&&read.ReviewPending?"新视频仍在审核":
            !read.PendingTargetsMatch(edit)?"稿件状态或分 P 证据未核实":null;
        if(mismatch!=null){
            string prefix=$"{row.Collection} E{row.Episode} · AID {row.Aid} · 待核 CID {edit.Cid} · ";
            string detail=prefix+mismatch+"，保留回执并继续回查";
            // Retain changes of state but suppress identical polls across restarts.
            using(var prior=Cmd("SELECT detail FROM events WHERE kind='NATIVE_EDIT_READBACK' AND detail LIKE $0 ORDER BY id DESC LIMIT 1",prefix+"%"))
            using(var reader=prior.ExecuteReader())
                if(reader.Read()&&reader.GetString(0)==detail)return false;
            Event("NATIVE_EDIT_READBACK",detail);
            return false;
        }
        var stamp=DateTimeOffset.UtcNow;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_edit_history(
               uid INTEGER,aid INTEGER,cid INTEGER,season INTEGER,ep INTEGER,prior TEXT,record TEXT,at TEXT,
               PRIMARY KEY(uid,aid,cid))
            """);
        using(var insert=Cmd("""
            INSERT INTO native_edit_history(uid,aid,cid,season,ep,prior,record,at)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7) ON CONFLICT(uid,aid,cid) DO NOTHING
            """,row.Uid,row.Aid,edit.Cid,row.Collection,row.Episode,post.Sha256,
            System.Text.Json.JsonSerializer.Serialize(row),stamp.ToString("O")))
            if(insert.ExecuteNonQuery()!=1)return false;
        if(row.Restricted&&row.Edit is {} traffic){
            if(read.Title!=post.Title)Exec("UPDATE native_posts SET title=$0 WHERE uid=$1 AND aid=$2",read.Title,row.Uid,row.Aid);
            WriteReview(row with{Title=read.Title,PendingEdit=null,Edit=traffic with{Phase=NativeTrafficEdit.Waiting,Accepted=edit.Sent}});
        }else{
            if(parts!=null)SaveEditedPartManifest(post,row,parts,targets);
            Exec("UPDATE native_posts SET digest=$0,stage='已受理',updated=$1,title=$4 WHERE uid=$2 AND aid=$3",
                row.Digest,stamp.ToString("O"),row.Uid,row.Aid,read.Title);
            // An edit after a series was resumed is a new submission for the
            // hold watermark, but still only one active episode.
            SeriesHoldTable();
            Exec($"UPDATE native_reviews SET seq={NextReviewSequence} WHERE uid=$0 AND aid=$1",
                row.Uid,row.Aid);
            var accepted=post with{Title=read.Title,Sha256=row.Digest,Updated=stamp,Stage="已受理"};
            var series=AcceptedSeriesRound(accepted,row);
            WriteReview(row with{Title=read.Title,OutputCaption=null,Action="编辑已受理",Passed=false,
                SeriesRound=series,Attempt=series?.Level??row.NextAttempt,
                Reviewed=row.Reviewed?.BindAccepted(row,accepted),
                ManualSource=null,BeforeRestart=row.ManualSource==null&&!row.ReviewedRestart?row.BeforeRestart:null,
                RestartAid=row.ManualSource==null&&!row.ReviewedRestart?row.RestartAid:0,
                PreviouslyPublic=row.HadPublicReceipt,PendingEdit=null,Output="",Digest="",Input=null,Reason="",Edit=null});
        }
        Event("NATIVE_EDIT_CONFIRMED",$"{row.Collection} E{row.Episode} · 已回读同稿新视频"+
            (parts==null?"":$" · 已核实 {parts.Length} 个分 P 及顺序"));
        return true;
    });

    // The live post retains its original short digest during a traffic edit.
    // Only the latest independently confirmed edit of that exact AID can
    // establish which CID is now being moderated. Never infer it from length.
    internal sealed record ConfirmedTrafficPart(NativePost Post,long Cid,long Seconds,DateTimeOffset Verified){
        internal NativeWebOrigin? WebOrigin{get;init;}
    }
    ConfirmedTrafficPart? TrafficReceipt(NativeReview row,NativePost post,DateTimeOffset now){
        if(row.Edit?.FirstDigest==post.Sha256&&HistoricalTrafficReceipt(row,post,now) is {} historical)return historical;
        if(row.Edit is not {Phase:NativeTrafficEdit.Waiting,Accepted:{} sent} edit||row.PendingEdit!=null||
           post.Stage!="已公开入集并核序"||!EditIdentity(row,post))return null;
        int invalid=0;
        var proof=EditProofs(row.Uid,row.Aid,null,now,ref invalid).FirstOrDefault();
        return invalid==0&&proof!=null&&proof.Prior==post.Sha256&&proof.Receipt.Cid!=edit.BeforeCid&&
            proof.Receipt.Sent==sent&&proof.Review.Edit is {Phase:NativeTrafficEdit.Editing} original&&
            original with{Phase=NativeTrafficEdit.Waiting,Accepted=sent}==edit&&
            proof.Review with{Title=proof.Review.SubmittedTitle,Reason=row.Reason,Edit=edit,PendingEdit=null}==row?
            new(post,proof.Receipt.Cid,edit.ExpectedSeconds,proof.Verified){WebOrigin=row.WebOrigin}:null;
    }
    // Snapshot only the small set selected for this round. A live monitoring
    // row, a successful POST or a matching duration alone is not a CID proof.
    internal IReadOnlyDictionary<long,ConfirmedTrafficPart> ConfirmedTrafficParts(long uid,
        IEnumerable<NativePost> selected,IReadOnlyDictionary<long,NativeReview> reviews){
        var result=new Dictionary<long,ConfirmedTrafficPart>();
        var targets=selected.ToArray();
        if(uid<=0||targets.Length==0)return result;
        var current=NativePosts(uid);
        var now=DateTimeOffset.UtcNow;
        foreach(var target in targets){
            if(target.Uid!=uid||!reviews.TryGetValue(target.Aid,out var row)||!row.Restricted||
               row.Replaces?.Kind==NativeTrafficEdit.Linked||NativeTrafficEdit.RestrictedReason(row.Reason)||
               NativeReview.SexualReason(row.Reason,true)||
               current.Where(p=>p.Aid==target.Aid||p.Bvid==target.Bvid).Take(2).ToArray() is not [var post]||
               post!=target||TrafficReceipt(row,post,now) is not {} part)continue;
            result[target.Aid]=part;
        }
        return result.AsReadOnly();
    }
    bool ConfirmedTrafficRead(NativeReview row,NativeArchiveReadback detail,DateTimeOffset now){
        if(detail.Uid!=row.Uid||detail.Aid!=row.Aid||detail.Bvid!=row.Bvid||detail.Title!=row.Title||
           detail.Parts!=1||detail.Cid is not >0||detail.ReviewPending||
           NativePosts(row.Uid).Where(p=>p.Aid==row.Aid||p.Bvid==row.Bvid).Take(2).ToArray() is not [var post])return false;
        return TrafficReceipt(row,post,now) is {} receipt&&receipt.Cid==detail.Cid&&receipt.WebOrigin==row.WebOrigin&&
            (receipt.WebOrigin==null||receipt.WebOrigin.Matches(detail));
    }

    // An accepted replacement keeps the AID. Its previous digest and the
    // submitted render belong to this exact, independently read-back CID.
    // Never use the order of CID numbers to infer edit order.
    sealed record ConfirmedEdit(NativeReview Review,string Prior);
    List<ConfirmedEdit>? OriginalEdits(NativeReview row){
        List<ConfirmedEdit> edits=[];
        if(!MigrationTable("native_edit_history"))return edits;
        using var query=Cmd("""
            SELECT aid,cid,prior,record FROM native_edit_history
            WHERE uid=$0 AND season=$1 AND ep=$2 ORDER BY rowid DESC
            """,row.Uid,row.Collection,row.Episode);
        using var reader=query.ExecuteReader();
        while(reader.Read()){
            if(reader.IsDBNull(0)||reader.IsDBNull(1)||reader.IsDBNull(2)||reader.IsDBNull(3))return null;
            NativeReview? review;
            try{review=System.Text.Json.JsonSerializer.Deserialize<NativeReview>(reader.GetString(3));}
            catch(System.Text.Json.JsonException){return null;}
            var prior=reader.GetString(2);
            if(review?.PendingEdit is not {Cid:>0} receipt||receipt.Cid!=reader.GetInt64(1)||
               review.Uid!=row.Uid||review.Collection!=row.Collection||review.Episode!=row.Episode||
               review.Aid!=reader.GetInt64(0)||string.IsNullOrWhiteSpace(review.Title)||!ValidRevisionDigest(prior)||
               !ValidRevisionDigest(review.Digest)||!ValidRevisionDigest(review.Input?.Digest))return null;
            // Traffic edits retain their original short receipt while the
            // independent traffic watcher tracks the replacement.
            if(review.Restricted&&review.Edit!=null)continue;
            edits.Add(new(review with{PendingEdit=null},prior));
        }
        return edits;
    }

    // Walk backwards through edits of this AID before following Replaces
    // across AIDs. Each confirmed edit or previous post can be consumed once.
    static (NativeReview Review,NativePost Post)? PreviousRevision(NativePost post,NativeReplacementOrigin? link,
        List<ConfirmedEdit> edits,NativeReview[] records,Dictionary<long,NativePost> history){
        int index=edits.FindIndex(x=>x.Review.Aid==post.Aid);
        if(index>=0){
            var (edit,prior)=edits[index];
            if(edit.Bvid!=post.Bvid||edit.SubmittedTitle!=post.Title||edit.Digest!=post.Sha256||edit.Replaces!=link)return null;
            edits.RemoveAt(index);
            return (edit,post with{Title=edit.Title,Sha256=prior});
        }
        var possible=records.Where(r=>r.Uid==post.Uid&&r.Collection==post.Collection&&r.Episode==post.Episode&&
            r.SubmittedTitle==post.Title&&(link!=null||r.Title==post.Title)&&r.Digest==post.Sha256&&history.ContainsKey(r.Aid)&&
            (link==null||r.Aid==link.OriginalAid&&r.Bvid==link.OriginalBvid));
        if(possible.Take(2).ToArray() is not [var previous]||!history.Remove(previous.Aid,out var old)||
           old.Uid!=post.Uid||old.Bvid!=previous.Bvid||old.Title!=previous.Title||
           old.Collection!=post.Collection||old.Episode!=post.Episode)return null;
        return (previous,old);
    }
}
