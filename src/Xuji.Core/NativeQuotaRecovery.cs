using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // The caller supplies the exact refusal for this reservation, never a timeout,
    // a missing response, an unrelated sync failure or a later review result.
    internal DateTimeOffset ReleaseQuotaReservation(NativePost pending,NativeReview? prior,Exception refusal,DateTimeOffset now)=>
        RestoreRefusedReservation(pending,prior,refusal,now,frequencyRevision:false);

    // The daily limit and frequency limit remain separate gates. A refused
    // revision must restore the exact predecessor under either gate, so that
    // later directory checks see its actual AID and the unchanged review chain.
    DateTimeOffset RestoreRefusedReservation(NativePost pending,NativeReview? prior,Exception refusal,DateTimeOffset now,
        bool frequencyRevision){
        static InvalidDataException Changed()=>new("平台拒绝与本次占位或原稿审核链不符，保留回执待核。");
        bool confirmed=frequencyRevision?
            prior!=null&&pending.Stage=="提交待核"&&NativeCreator.SubmissionFrequencyRestricted(refusal)&&
                NativeCreator.ResponseEndpoint(refusal)=="/x/vu/web/add/v3":
            NativeCreator.DailyQuotaReached(refusal);
        if(!confirmed||pending.Uid<=0||pending.Collection<=0||pending.Episode<=0||
           pending.Stage is not ("传输中" or "提交待核")||pending.Aid!=0||pending.Bvid!=""||pending.Updated==default||
           string.IsNullOrWhiteSpace(pending.Title)||string.IsNullOrWhiteSpace(pending.Sha256)||!MigrationTable("native_posts"))throw Changed();
        const string match="""
            WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4
              AND stage=$5 AND updated=$6 AND aid=0 AND bvid=''
            """;
        object[] key=[pending.Uid,pending.Collection,pending.Episode,pending.Title,pending.Sha256,pending.Stage,pending.Updated.ToString("O")];
        using(var current=Cmd("SELECT 1 FROM native_posts "+match,key))
            if(current.ExecuteScalar()==null)throw Changed();
        // Persist the gate first. A crash or a conflicting review can leave a
        // reservation pending, but can never release it ahead of the cooldown.
        var until=frequencyRevision?StartSubmissionFrequencyHold(pending.Uid,now):StartUploadQuota(pending.Uid,now,refusal);
        return Atomic(()=>{
            NativeReview? latest=null;
            if(MigrationTable("native_reviews")){
                using var query=Cmd("""
                    SELECT aid,record FROM native_reviews WHERE uid=$0 AND season=$1 AND ep=$2
                    ORDER BY seq DESC LIMIT 1
                    """,pending.Uid,pending.Collection,pending.Episode);
                using var reader=query.ExecuteReader();
                if(reader.Read()){
                    latest=JsonSerializer.Deserialize<NativeReview>(reader.GetString(1));
                    if(latest==null||latest.Aid!=reader.GetInt64(0))throw Changed();
                }
            }
            if(prior!=latest)throw Changed();
            var history=PreviousForCleanup(pending.Uid);
            NativePost? old=null;
            if(prior==null){
                if(history.Any(p=>p.Collection==pending.Collection&&p.Episode==pending.Episode))throw Changed();
            }else{
                old=history.SingleOrDefault(p=>p.Aid==prior.Aid);
                if(old==null||prior.Uid!=pending.Uid||prior.Collection!=pending.Collection||prior.Episode!=pending.Episode||
                   prior.Aid<=0||prior.SubmittedTitle!=pending.Title||prior.Digest!=pending.Sha256||string.IsNullOrWhiteSpace(prior.Output)||
                   !(prior.CanSubmitRevision||prior.CanSubmitLinked||prior.LegacyFinalReceipt)||old.Collection!=pending.Collection||old.Episode!=pending.Episode||
                   old.Title!=prior.Title||old.Bvid!=prior.Bvid||old.Bvid is not {Length:12}||old.Updated==default||
                   !old.Bvid.StartsWith("BV",StringComparison.Ordinal)||!old.Bvid.All(char.IsAsciiLetterOrDigit)||
                   old.Stage is "传输中" or "提交待核" or "未提交，待复核"||
                   string.IsNullOrWhiteSpace(old.Sha256)||string.IsNullOrWhiteSpace(old.Stage)||
                   (old.Sha256==pending.Sha256)!=prior.FinalSubmission)throw Changed();
            }
            // A second callback, changed stage or concurrently accepted receipt
            // must not affect the row, including during restoration of a revision.
            using(var remove=Cmd("DELETE FROM native_posts "+match,key))
                if(remove.ExecuteNonQuery()!=1)throw Changed();
            ReleaseParts(pending);
            if(old!=null){
                Exec("""
                    INSERT INTO native_posts(uid,season,ep,title,digest,aid,bvid,stage,updated)
                    VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
                    """,old.Uid,old.Collection,old.Episode,old.Title,old.Sha256,old.Aid,old.Bvid,old.Stage,old.Updated.ToString("O"));
                using var consumed=Cmd("DELETE FROM native_previous WHERE uid=$0 AND aid=$1",old.Uid,old.Aid);
                if(consumed.ExecuteNonQuery()!=1)throw Changed();
            }
            if(frequencyRevision)
                Event("NATIVE_FREQUENCY_REVISION_RESTORED",$"{pending.Collection} E{pending.Episode} · 投稿频率受限，已恢复原稿回执，暂停投稿至 {until:O}");
            else
                Event("NATIVE_UPLOAD_QUOTA",$"{pending.Uid} · {pending.Collection} E{pending.Episode} · 今日投稿额度已满，"+
                    (old==null?"已释放首投占位":"已恢复原稿回执")+$"，暂停投稿至 {until:O}");
            return until;
        });
    }
}
