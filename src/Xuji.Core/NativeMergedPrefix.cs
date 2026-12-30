using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

internal sealed record MergedItem(long Cid,string Media);
internal sealed record MergedPrefix(DateTimeOffset Started,MergedItem[] Items);

public sealed partial class Store {
    // An encrypted checkpoint is not a publication grant. It can move to a
    // new claim only after the full directory cleared its exact unsent parent.
    string? PrefixPurpose(NativePost claim,EpisodePart[] parts){
        if(!CurrentPartClaim(claim,parts))return null;
        return RecordedPrefixPurpose(claim,parts);
    }
    // The caller must first match the entire active or newly interrupted reservation.
    string? RecordedPrefixPurpose(NativePost claim,EpisodePart[] parts){
        string? record=null;
        if(MigrationTable("native_held_episode_split")){
            using var cmd=Cmd("""
                SELECT record FROM native_held_episode_split
                WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3
                """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256);
            record=cmd.ExecuteScalar() as string;
        }
        record??=SplitPredecessor(claim)?.Key??SeriesPartPurpose(claim);
        if(record==null)return null;
        return MergedPurpose(claim,parts,record);
    }
    static string MergedPurpose(NativePost claim,EpisodePart[] parts,string record){
        var scope=JsonSerializer.SerializeToUtf8Bytes(new{claim.Uid,claim.Collection,claim.Episode,claim.Title,record,
            parts=parts.Select(p=>p with{File=""})});
        return "Xuji.Studio.Merged.v1/"+Convert.ToHexString(SHA256.HashData(scope));
    }
    // Only actual automatic, one-episode splits are eligible. A list row
    // alone cannot authorize a manual batch, an edit, or a pending post.
    void RegisterSeriesPartClaim(NativePost claim,CreatorFreshProof proof,SeriesSplitSetting policy){
        if(!ValidRevisionDigest(proof.Digest)||proof.ShowId!=policy.Show||proof.Subject!=policy.Subject||
           policy.Collection!=claim.Collection||proof.Item.Episode!=claim.Episode)
            throw new InvalidDataException("分 P 授权与本集原片身份不符。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_series_part_claim(
                uid INTEGER,season INTEGER,ep INTEGER,digest TEXT,token TEXT,origin TEXT,
                PRIMARY KEY(uid,season,ep))
            """);
        Exec("INSERT OR REPLACE INTO native_series_part_claim VALUES($0,$1,$2,$3,$4,$5)",
            claim.Uid,claim.Collection,claim.Episode,claim.Sha256,policy.Token.ToString("N"),proof.Digest);
        BindMergedPrefix(claim);
    }
    // Evidence of which claim was sent. This lookup intentionally grants
    // no continuation right, even when the stored token parses correctly.
    Guid? SubmittedSeriesToken(NativePost claim){
        if(!MigrationTable("native_series_part_claim"))return null;
        using var query=Cmd("""
            SELECT token FROM native_series_part_claim WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256);
        return Guid.TryParseExact(query.ExecuteScalar() as string,"N",out var token)&&token!=Guid.Empty?token:null;
    }
    // Preserve the original serialization of the recipe: it is part of the
    // protected checkpoint's purpose. A revoked token cannot match by recipe.
    string? PartPolicyTable(long uid,long collection,int episode){
        if(MigrationTable("native_episode_posting_mode")){
            using var selected=Cmd("SELECT 1 FROM native_episode_posting_mode WHERE uid=$0 AND season=$1 AND ep=$2 AND enabled=1",
                uid,collection,episode);
            if(selected.ExecuteScalar()!=null)return CurrentEpisodeSetting(uid,collection,episode)!=null?"native_episode_posting_mode":null;
        }
        return MigrationTable("native_series_split_policy")?"native_series_split_policy":null;
    }
    string? SeriesPartPurpose(NativePost claim){
        if(!MigrationTable("native_series_part_claim")||PartPolicyTable(claim.Uid,claim.Collection,claim.Episode) is not {} table)return null;
        using var cmd=Cmd($"""
            SELECT p.token,p.show_id,p.subject,p.recipe,c.origin FROM native_series_part_claim c
            JOIN {table} p ON c.uid=p.uid AND c.season=p.season AND c.token=p.token AND p.enabled=1
                {(table=="native_episode_posting_mode"?"AND c.ep=p.ep":"")}
            WHERE c.uid=$0 AND c.season=$1 AND c.ep=$2 AND c.digest=$3
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256);
        using var row=cmd.ExecuteReader();
        if(!row.Read()||!ValidRevisionDigest(row.GetString(4)))return null;
        return SeriesRecord(row.GetString(0),row.GetString(1),row.GetInt32(2),row.GetString(3),row.GetString(4));
    }
    static string SeriesRecord(string policy,string show,int subject,string recipe,string origin)=>
        JsonSerializer.Serialize(new{policy,show,subject,recipe,origin});
    internal void SaveMergedPrefix(NativePost claim,EpisodePart[] parts,MergedPrefix prefix){
        if(!OperatingSystem.IsWindows()||PrefixPurpose(claim,parts) is not {} purpose||
           SharesSplitPredecessorCid(claim,prefix.Items.Select(p=>p.Cid)))return;
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(prefix);
        byte[] cipher;
        try{
            if(data.Length>20000)return;
            cipher=CurrentUserData.Transform(data,purpose,true,"无法保存本机分段凭据");
        }catch(InvalidDataException){return;}
        finally{CryptographicOperations.ZeroMemory(data);}
        Atomic(()=>{
            if(PrefixPurpose(claim,parts)!=purpose)return false;
            Exec("""
                CREATE TABLE IF NOT EXISTS native_part_checkpoint(
                  uid INTEGER,season INTEGER,ep INTEGER,origin TEXT,slot TEXT,expires INTEGER,data BLOB,
                  PRIMARY KEY(uid,season,ep))
                """);
            Exec("DELETE FROM native_part_checkpoint WHERE expires<=$0",DateTimeOffset.UtcNow.UtcTicks);
            Exec("INSERT OR REPLACE INTO native_part_checkpoint VALUES($0,$1,$2,$3,'held',$4,$5)",
                claim.Uid,claim.Collection,claim.Episode,claim.Updated.ToString("O"),prefix.Started.AddHours(2).UtcTicks,cipher);
            return true;
        });
    }
    void AuthorizeMergedPrefix(NativePost prior){
        if(MigrationTable("native_part_checkpoint"))
            Exec("UPDATE native_part_checkpoint SET slot='ready' WHERE uid=$0 AND season=$1 AND ep=$2 AND slot=$3",
                prior.Uid,prior.Collection,prior.Episode,"pending:"+prior.Updated.ToString("O"));
    }
    void BindMergedPrefix(NativePost claim){
        if(MigrationTable("native_part_checkpoint"))
            Exec("UPDATE native_part_checkpoint SET slot=$3 WHERE uid=$0 AND season=$1 AND ep=$2 AND slot='ready'",
                claim.Uid,claim.Collection,claim.Episode,claim.Updated.ToString("O"));
    }
    internal MergedPrefix? TakeMergedPrefix(NativePost claim,EpisodePart[] parts){
        if(!OperatingSystem.IsWindows()||!MigrationTable("native_part_checkpoint"))return null;
        return Atomic<MergedPrefix?>(()=>{
            if(PrefixPurpose(claim,parts) is not {} purpose||!MigrationTable("native_part_transfers"))return null;
            var prior=AdoptBoundPrefix(claim,parts,purpose,"held");
            if(prior==null)return null;
            Event("NATIVE_PART_RESUMED",$"{claim.Collection} E{claim.Episode} · "+(prior.Items.Length==parts.Length?
                $"已核对全部 {parts.Length} 段合并记录，等待核对目录及提交":
                $"复核前 {prior.Items.Length} 段合并记录，从 P{prior.Items.Length+1} 继续"));
            return prior;
        });
    }
    // Both the live take and cancellation before Restore run inside their caller's write transaction.
    // Move the existing encrypted ticket together with its exact journal. No delete/re-encrypt gap,
    // no change to the original expiry and no second take by the same claim.
    MergedPrefix? AdoptBoundPrefix(NativePost claim,EpisodePart[] parts,string purpose,string slot){
        string current=claim.Updated.ToString("O");
        using var query=Cmd("""
            SELECT origin,expires,data FROM native_part_checkpoint c
            WHERE uid=$0 AND season=$1 AND ep=$2 AND slot=$3
              AND NOT EXISTS(SELECT 1 FROM native_part_transfers t
                 WHERE t.uid=c.uid AND t.season=c.season AND t.ep=c.ep AND t.claimed=$3)
            """,claim.Uid,claim.Collection,claim.Episode,current);
        using var row=query.ExecuteReader();
        var now=DateTimeOffset.UtcNow;
        if(!row.Read()||row[0] is not string origin||!ParseReceiptTime(origin,out var previous)||
           previous==default||previous>=claim.Updated||row[1] is not long expires||expires<=now.UtcTicks||
           row[2] is not byte[] cipher)return null;
        row.Close();
        var prior=VerifiedPrefix(claim,parts,purpose,origin,cipher,now);
        if(prior==null||expires!=prior.Started.AddHours(2).UtcTicks)return null;
        using var update=Cmd("""
            UPDATE native_part_checkpoint SET origin=$3,slot=$5
            WHERE uid=$0 AND season=$1 AND ep=$2 AND slot=$3 AND origin=$4 AND expires>$6
            """,claim.Uid,claim.Collection,claim.Episode,current,origin,slot,DateTimeOffset.UtcNow.UtcTicks);
        if(update.ExecuteNonQuery()!=1)return null;
        using var copy=Cmd("""
            INSERT INTO native_part_transfers SELECT uid,season,ep,$4,head_digest,part,digest,cid,media_hash,started,merged
            FROM native_part_transfers WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3 AND part<=$5
            """,claim.Uid,claim.Collection,claim.Episode,origin,current,prior.Items.Length);
        if(copy.ExecuteNonQuery()!=prior.Items.Length)throw new InvalidDataException("分 P 合并回执移交不完整。");
        return prior;
    }
    MergedPrefix? VerifiedPrefix(NativePost claim,EpisodePart[] parts,string purpose,string origin,byte[] cipher,DateTimeOffset now){
            MergedPrefix? prior;
            try{
                byte[] raw=CurrentUserData.Transform(cipher,purpose,false,"分段凭据不可用");
                try{prior=JsonSerializer.Deserialize<MergedPrefix>(raw);}
                finally{CryptographicOperations.ZeroMemory(raw);}
            }catch(Exception e)when(e is InvalidDataException or JsonException){return null;}
            if(prior?.Items is not {Length:>0} items||items.Length>parts.Length||
               prior.Started>now||now-prior.Started>=TimeSpan.FromHours(2)||
               items.Any(x=>x==null||x.Cid is <=0 or >9007199254740991||string.IsNullOrWhiteSpace(x.Media))||
               items.DistinctBy(x=>x.Cid).Count()!=items.Length||items.DistinctBy(x=>x.Media).Count()!=items.Length)return null;
            using var history=Cmd("""
                SELECT part,digest,cid,media_hash,merged,head_digest FROM native_part_transfers
                WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3 ORDER BY part
                """,claim.Uid,claim.Collection,claim.Episode,origin);
            using var rows=history.ExecuteReader();
            for(int i=0;i<items.Length;i++){
                var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(items[i].Media)));
                if(!rows.Read()||rows.GetInt32(0)!=i+1||rows.GetString(1)!=parts[i].Sha256||
                   rows.GetInt64(2)!=items[i].Cid||rows.GetString(3)!=fingerprint||rows.IsDBNull(4)||
                   rows.GetString(5)!=claim.Sha256)return null;
            }
            // Earlier versions stopped saving encrypted media references at N-1.
            // A confirmed final journal row alone cannot recover that media.
            // Validate its identity, keep the old journal and resend only N.
            if(rows.Read()){
                if(items.Length!=parts.Length-1||rows[0] is not long last||last!=parts.Length||
                   rows[1] is not string digest||digest!=parts[^1].Sha256||
                   rows[2] is not long cid||cid is <=0 or >9007199254740991||
                   rows[3] is not string hash||!ValidRevisionDigest(hash)||
                   rows[4] is not string when||!ParseReceiptTime(when,out var merged)||merged<prior.Started||merged>now||
                   rows[5] is not string head||head!=claim.Sha256||items.Any(item=>item.Cid==cid||
                    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Media)))==hash)||rows.Read())return null;
            }
            rows.Close();
            return prior;
    }
}
