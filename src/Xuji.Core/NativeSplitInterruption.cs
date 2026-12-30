using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // The pending post owns the slot. The old receipt remains in native_previous
    // until we either accept a new AID or prove the POST was never started.
    static string SplitTransferKey(NativePost original,NativeReview row)=>"split-v1/"+
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{original,row})));

    (NativePost Old,NativeReview Row,string Key)? SplitPredecessor(NativePost claim){
        if(claim is not {Stage:"传输中" or "未提交，待复核",Aid:0,Bvid:""}||
           !MigrationTable("native_split_claim"))return null;
        using var q=Cmd("""
            SELECT aid,proof FROM native_split_claim
            WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND
                ((claimed=$4 AND $5='传输中') OR (interrupted=$4 AND $5='未提交，待复核'))
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,claim.Updated.ToString("O"),claim.Stage);
        using var found=q.ExecuteReader();
        if(!found.Read())return null;
        var aid=found.GetInt64(0);
        string proof=found.GetString(1);
        found.Close();
        var prior=NativeReviews(claim.Uid).SingleOrDefault(r=>r.Aid==aid);
        var old=PreviousForCleanup(claim.Uid).SingleOrDefault(p=>p.Aid==aid);
        if(prior is not {NewSplitSubmission:true,PartList:not null}||old==null||
           old.Uid!=claim.Uid||old.Episode!=claim.Episode||old.Collection!=claim.Collection||
           prior.SubmittedTitle!=claim.Title||prior.Digest!=claim.Sha256||
           old.Sha256==claim.Sha256&&(!prior.RestartPublishedSplit||string.IsNullOrEmpty(ArchivedSplitManifest(old)))||
           proof!=SplitTransferKey(old,prior)||PriorSeriesParts(old,prior)==null||
           PartMembershipManifest(claim) is not {Length:>0 and <=16777216} json)return null;
        try{
            if(JsonSerializer.Deserialize<EpisodePart[]>(json) is not {Length:>1} parts||
               parts.Any(p=>p==null)||parts[0].Sha256!=claim.Sha256||
               parts.Any(p=>p.UploadedCid!=0)&&(parts.Any(p=>p.UploadedCid<=0)||parts.DistinctBy(p=>p.UploadedCid).Count()!=parts.Length)||
               JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=0}))!=prior.PartList)return null;
        }catch(JsonException){return null;}
        return (old,prior,proof);
    }

    bool SharesSplitPredecessorCid(NativePost pending,IEnumerable<long> cids){
        if(SplitPredecessor(pending) is not (var old,var row,_))return false;
        var current=cids.ToHashSet();
        if(PriorSeriesParts(old,row) is not {} previous||previous.Any(p=>current.Contains(p.UploadedCid)))return true;
        if(!MigrationTable("native_prior_split_parts"))return false;
        foreach(var archived in PreviousForCleanup(pending.Uid).Where(p=>p.Collection==pending.Collection&&
                p.Episode==pending.Episode&&p.Sha256==pending.Sha256))
            if(SeriesManifest(archived) is not {} earlier||earlier.Any(p=>current.Contains(p.UploadedCid)))return true;
        return false;
    }

    void RegisterSplitRevisionOwner(NativeTransferLease lease,NativePost post,NativeReview row){
        if(!lease.Matches(db.DataSource,post.Uid)||!row.NewSplitSubmission||
           PreviousForCleanup(post.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} old||
           PriorSeriesParts(old,row)==null||!NativeReviews(post.Uid).Contains(row))
            throw new InvalidDataException("原分 P 回执或账号已变化，未占用新稿位置。");
        var proof=SplitTransferKey(old,row);
        Exec("""
            CREATE TABLE IF NOT EXISTS native_split_claim(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,aid INTEGER NOT NULL,
                digest TEXT NOT NULL,proof TEXT NOT NULL,claimed TEXT NOT NULL,interrupted TEXT NOT NULL,decision TEXT NOT NULL,
                PRIMARY KEY(uid,season,ep))
            """);
        Exec("INSERT OR REPLACE INTO native_split_claim VALUES($0,$1,$2,$3,$4,$5,$6,'','')",
            post.Uid,post.Collection,post.Episode,old.Aid,post.Sha256,proof,post.Updated.ToString("O"));
        if(SplitPredecessor(post)?.Row!=row)throw new InvalidDataException("新分 P 清单与本轮登记不一致。");
        SaveTransferOwner(post,proof);
        BindMergedPrefix(post);
    }

    // The current slot contains the outgoing upload, so a late owner-side
    // restriction must be kept with its reservation until rollback. Never
    // change the immutable old review while it is part of the transfer key.
    internal void ObserveChangedSplit(NativePost old,NativeReview row,CreatorDirectory directory,NativeArchiveReadback detail){
        Atomic(()=>{
            if(!row.NewSplitSubmission||!MigrationTable("native_split_claim")||
               NativePosts(row.Uid).SingleOrDefault(p=>p.Collection==row.Collection&&p.Episode==row.Episode) is not {} active||
               SplitPredecessor(active) is not (var prior,var oldRow,var key)||prior!=old||oldRow!=row)return false;
            ForgetSplitDecision(row);
            if(!SameReturnedFile(old,row,detail)||directory.Videos.SingleOrDefault(v=>v.Aid==old.Aid) is not {} listed||
               listed.Bvid!=old.Bvid||listed.Title!=old.Title||listed.State!=detail.State)return false;
            var code=NativeCreator.ReturnHoldCode(row,detail);
            if(code=="")return false;
            Exec("""
                UPDATE native_split_claim SET decision=$4
                WHERE uid=$0 AND season=$1 AND ep=$2 AND proof=$3 AND decision=''
                """,row.Uid,row.Collection,row.Episode,key,code);
            if(code=="copyright_restricted"&&ExplicitCopyrightReturn(detail.State,NativeCreator.ArchiveReason(detail.Status,detail.Explanation)))
                SaveCopyrightReturn(old,row,directory,listed,directory.Captured);
            return true;
        });
    }
    // This can change after rendering or after the last part has merged.
    // Tie a new restriction to the exact predecessor in either state.
    internal void ProtectRemovedSplit(NativePost old,NativeReview row,CreatorDirectory directory,RemovalObservation observed){
        bool reviewedMissing=row.Reviewed is {State:-100,Accepted:null,Deletion:{} proof}&&proof.Post==old;
        if(!observed.ChangedSplitProtection||!row.NewSplitSubmission||row.SeriesRound is not {} round||
           !NativeRepairPlan.Complete(directory)||directory.Captured<=old.Updated||
           !reviewedMissing&&!MigrationTable("native_missing_receipts"))return;
        Atomic(()=>{
            if(!NativeReviews(row.Uid).Contains(row)||!ReceiptIdentityMatches(old,row)||
               RetainRemovalParts(old,row,round.Show,round.Subject) is not {} stamp||
               NativePosts(row.Uid).SingleOrDefault(p=>p.Collection==row.Collection&&p.Episode==row.Episode) is not {} active)
                return false;
            var key=active==old?null:SplitPredecessor(active);
            if(active!=old&&(!key.HasValue||key.Value.Old!=old||key.Value.Row!=row))return false;
            // The original was already gone when its replacement was reviewed.
            // There need not be a prior entry in the missing-receipts table.
            if(reviewedMissing){
                MissingReceiptTables(row.Uid);
                using var hold=Cmd("""
                    INSERT INTO native_missing_receipts(uid,aid,stamp,first_missing,snapshot,checked,result,diagnostic,evidence)
                    VALUES($0,$1,$2,'',$3,$4,'Protected',$5,$6)
                    ON CONFLICT(uid,aid) DO UPDATE SET stamp=excluded.stamp,snapshot=excluded.snapshot,
                        checked=excluded.checked,result=excluded.result,diagnostic=excluded.diagnostic,evidence=excluded.evidence
                    WHERE result<>'Protected' OR diagnostic IN ('Sexual','RemovedSplitReturn','RetainedParts')
                    """,row.Uid,row.Aid,stamp,directory.Captured.ToString("O"),DateTimeOffset.UtcNow.ToString("O"),
                    observed.Code.ToString(),JsonSerializer.Serialize(observed));
                if(hold.ExecuteNonQuery()!=1)return false;
            }else{
                using var update=Cmd("""
                    UPDATE native_missing_receipts SET diagnostic=$3,evidence=$4,checked=$5,snapshot=$6
                    WHERE uid=$0 AND aid=$1 AND stamp=$2 AND result='Protected' AND diagnostic='RemovedSplitReturn'
                    """,row.Uid,row.Aid,stamp,observed.Code.ToString(),JsonSerializer.Serialize(observed),
                    DateTimeOffset.UtcNow.ToString("O"),directory.Captured.ToString("O"));
                if(update.ExecuteNonQuery()!=1)return false;
            }
            ForgetSplitDecision(row);
            string code=observed.Code switch{
                RemovalCode.RightsComplaint=>"rights_complaint",
                RemovalCode.CopyrightReturn or RemovalCode.Copyright=>"copyright_restricted",
                RemovalCode.Sexual=>"sexual_hold",
                _=>""
            };
            if(code!=""&&key.HasValue)
                Exec("""
                    UPDATE native_split_claim SET decision=$4
                    WHERE uid=$0 AND season=$1 AND ep=$2 AND proof=$3 AND decision=''
                    """,row.Uid,row.Collection,row.Episode,key.Value.Key,code);
            else if(code!="")ApplyReviewHold(row,code);
            Event("NATIVE_REMOVAL_READ",$"{row.Collection} E{row.Episode} · 已删除原稿的审核详情变化，{observed.Evidence.Summary}");
            return true;
        });
    }
    void MarkSplitInterruption(NativePost claim,string stamp){
        if(!MigrationTable("native_split_claim"))return;
        Exec("""
            UPDATE native_split_claim SET interrupted=$5
            WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND claimed=$4 AND interrupted=''
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,claim.Updated.ToString("O"),stamp);
    }
    void EndSplitClaim(NativePost post){
        if(MigrationTable("native_split_claim"))
            Exec("DELETE FROM native_split_claim WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3",
                post.Uid,post.Collection,post.Episode,post.Sha256);
    }
    internal NativePost InterruptSplitRevision(NativePost post,NativeReview row){
        if(post.Stage!="传输中"||SplitPredecessor(post)?.Row!=row)
            throw new InvalidDataException("分 P 已提交或原记录变化，保持待核。");
        return AdvancePost(post,"未提交，待复核");
    }
    internal bool InterruptedSplitMatch(NativePost post,NativeReview row)=>
        post is {Stage:"未提交，待复核",Aid:0,Bvid:""}&&SplitPredecessor(post)?.Row==row;

    // Inside RecoverUnsubmitted's transaction, after an independent full
    // catalogue read. A pending add (even one with no AID) has no route here.
    bool RecoverSplitInterruption(NativePost pending,NativeAutoSlot grant,CreatorDirectory directory){
        if(pending.Stage!="未提交，待复核"||!grant.Continuous||!grant.HasCollection(pending.Collection)||
           grant.IsClaiming(pending.Collection,pending.Episode)||pending.Updated>=directory.Captured||
           SplitPredecessor(pending) is not (var old,var row,_)||
           !grant.AllowsReview(row)||!NativeRepairPlan.Complete(directory)||
           directory.Seasons.Count(s=>s.Id==pending.Collection&&s.State==0)!=1||
           directory.Seasons.Any(s=>s.Id!=pending.Collection&&s.Members.Contains(old.Aid))||
           directory.Videos.Any(v=>(v.Aid==old.Aid||v.Bvid==old.Bvid)&&
               (v.Aid!=old.Aid||v.Bvid!=old.Bvid||v.Title!=old.Title))||
           NativePosts(pending.Uid).Any(p=>p!=pending&&(p.Title==pending.Title||p.Aid==old.Aid||
               p.Bvid==old.Bvid||p.Sha256==pending.Sha256||p.Collection==pending.Collection&&p.Episode==pending.Episode)))return false;
        // Restore the occupied original, never an empty slot. Re-reading the
        // old AID, all CIDs, the review and duplicates is still mandatory.
        using var restore=Cmd("""
            UPDATE native_posts SET digest=$0,aid=$1,bvid=$2,stage=$3,updated=$4,title=$5
            WHERE uid=$6 AND season=$7 AND ep=$8 AND digest=$9 AND stage='未提交，待复核'
                AND title=$10 AND aid=0 AND bvid='' AND updated=$11
            """,old.Sha256,old.Aid,old.Bvid,old.Stage,old.Updated.ToString("O"),old.Title,pending.Uid,
            pending.Collection,pending.Episode,pending.Sha256,pending.Title,pending.Updated.ToString("O"));
        if(restore.ExecuteNonQuery()!=1)return false;
        Exec("DELETE FROM native_previous WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
        using var decision=Cmd("SELECT decision FROM native_split_claim WHERE uid=$0 AND season=$1 AND ep=$2",
            pending.Uid,pending.Collection,pending.Episode);
        if(decision.ExecuteScalar() is string code&&code is "rights_complaint" or "copyright_restricted" or "sexual_hold"){
            ApplyReviewHold(row,code);
            Event("NATIVE_EDIT_CHECK",$"{row.Collection} E{row.Episode} · {code}");
        }else AuthorizeMergedPrefix(pending);
        ReleaseParts(pending);
        Event("NATIVE_SPLIT_RESTORED",$"{pending.Collection} E{pending.Episode} · 新稿传输中断，未提交，恢复原稿回执和原审核档位");
        return true;
    }
}
