using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Same transaction as the exact transfer -> interrupted transition, both
    // for a normal exception and after the prior desktop owner disappeared.
    // The journal needs an immutable claim identity even when P1 is uncertain,
    // no ticket was issued, or another upload collected an expired ticket.
    void InterruptPartJournal(NativePost claim,string receipt){
        MarkSplitInterruption(claim,receipt);
        string origin=claim.Updated.ToString("O");
        bool bound=false;
        if(MigrationTable("native_part_checkpoint")){
            using var hold=Cmd("""
                UPDATE native_part_checkpoint SET slot=$4
                WHERE uid=$0 AND season=$1 AND ep=$2 AND origin=$3 AND slot='held'
                """,claim.Uid,claim.Collection,claim.Episode,origin,"pending:"+receipt);
            bound=hold.ExecuteNonQuery()==0;
        }
        if(!MigrationTable("native_part_manifest"))return;
        using var manifest=Cmd("""
            SELECT 1 FROM native_part_manifest m JOIN native_posts p
              ON p.uid=m.uid AND p.season=m.season AND p.ep=m.head AND p.digest=m.digest
            WHERE m.uid=$0 AND m.season=$1 AND m.head=$2 AND m.digest=$3
              AND p.updated=$4 AND p.title=$5 AND p.stage='未提交，待复核' AND p.aid=0 AND p.bvid=''
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,receipt,claim.Title);
        if(manifest.ExecuteScalar()==null)return;
        if(bound&&OperatingSystem.IsWindows()&&MigrationTable("native_part_transfers"))
            PreserveBoundPrefix(claim,origin,receipt);
        // Display only. Never store a ticket, media ID or reusable upload
        // material here. One indexed row per episode, removed with the slot.
        Exec("""
            CREATE TABLE IF NOT EXISTS native_part_receipt_origin(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
                digest TEXT NOT NULL,title TEXT NOT NULL,receipt TEXT NOT NULL,origin TEXT NOT NULL,
                PRIMARY KEY(uid,season,ep))
            """);
        Exec("""
            INSERT OR REPLACE INTO native_part_receipt_origin(uid,season,ep,digest,title,receipt,origin)
            VALUES($0,$1,$2,$3,$4,$5,$6)
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,claim.Title,receipt,origin);
    }
    // Cancellation (including recovery of a terminated owner) can occur between ClaimPost and
    // the first Restore call. Only the exact interrupted reservation verified above can inherit
    // a still-bound prefix. It stays pending until a full, independent directory read clears it.
    void PreserveBoundPrefix(NativePost claim,string origin,string receipt){
        using var saved=Cmd("""
            SELECT m.parts FROM native_part_manifest m JOIN native_part_checkpoint c
              ON c.uid=m.uid AND c.season=m.season AND c.ep=m.head
            WHERE m.uid=$0 AND m.season=$1 AND m.head=$2 AND m.digest=$3 AND c.slot=$4
              AND c.expires>$5 AND length(m.parts)<=16777216
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,origin,DateTimeOffset.UtcNow.UtcTicks);
        if(saved.ExecuteScalar() is not string json||UnsubmittedEpisodes(claim) is not [_])return;
        EpisodePart[]? parts;
        try{parts=JsonSerializer.Deserialize<EpisodePart[]>(json);}
        catch(JsonException){return;}
        if(parts is not {Length:>1}||parts.Any(p=>p==null||p.UploadedCid!=0)||
           RecordedPrefixPurpose(claim,parts) is not {} purpose)return;
        AdoptBoundPrefix(claim,parts,purpose,"pending:"+receipt);
    }
    void ForgetInterruptedPartOrigin(NativePost pending){
        if(pending is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||!MigrationTable("native_part_receipt_origin"))return;
        Exec("""
            DELETE FROM native_part_receipt_origin
            WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND title=$4 AND receipt=$5
            """,pending.Uid,pending.Collection,pending.Episode,pending.Sha256,pending.Title,pending.Updated.ToString("O"));
    }

    // Only an absent binding can fall back to a legacy pending:<timestamp>
    // ticket. A contradictory binding must not revive a different claim.
    const string InterruptedOriginJoin="""
        LEFT JOIN native_part_receipt_origin o
          ON o.uid=p.uid AND o.season=p.season AND o.ep=p.ep AND p.stage='未提交，待复核'
        """;
    const string InterruptedOriginValue="""
        CASE WHEN o.uid IS NULL THEN NULL
             WHEN o.receipt=p.updated AND o.digest=p.digest AND o.title=p.title AND typeof(o.origin)='text'
             THEN o.origin ELSE '' END
        """;

    static DateTimeOffset? InterruptedRefusal(NativePost post,string? origin,object observed,object due,DateTimeOffset now){
        if(post.Stage!="未提交，待复核"||post.Updated>now||observed is not long at||at<=0||at>now.UtcTicks||
           due is not long until||until<=0||until>DateTimeOffset.MaxValue.UtcTicks)return null;
        if(origin!=null){
            if(!ParseReceiptTime(origin,out var claim)||claim==default||at<claim.UtcTicks||at>post.Updated.UtcTicks||
               until<=at)return null;
        }else if(at<post.Updated.UtcTicks)return null;
        // Single-file refusals are saved immediately AFTER the transition.
        // A past deadline for this same attempt still means "复核时间已到".
        return new DateTimeOffset(until,TimeSpan.Zero);
    }

    // Receipt labels identify why *this* attempt stopped. Scheduling still
    // uses PartRefusalUntil so a prior cooldown can never be bypassed.
    internal DateTimeOffset? ReceiptPartRefusalUntil(NativePost post){
        if(post is not {Stage:"未提交，待复核",Aid:0,Bvid:""}||!MigrationTable("native_part_refusal"))return null;
        bool link=MigrationTable("native_part_receipt_origin");
        bool ticket=MigrationTable("native_part_checkpoint");
        string checkpointJoin=ticket?"""
            LEFT JOIN native_part_checkpoint c ON c.uid=p.uid AND c.season=p.season AND c.ep=p.ep
                AND c.slot='pending:'||p.updated
            """:"";
        // A cached workflow row can outlast its reservation. Do not attach
        // a newer refusal during the gap before the new row has a binding.
        string current=MigrationTable("native_posts")?"""
            WHERE NOT EXISTS (SELECT 1 FROM native_posts active
                WHERE active.uid=p.uid AND active.season=p.season AND active.ep=p.ep AND
                (active.updated<>p.updated OR active.digest<>p.digest OR active.title<>p.title OR
                 active.stage<>p.stage OR active.aid<>0 OR active.bvid<>''))
            """:"";
        using var query=Cmd($"""
            SELECT p.observed,p.due,{(link?InterruptedOriginValue:"NULL")},{(ticket?"c.origin":"NULL")}
            FROM (SELECT uid,season,ep,digest,observed,due,$4 AS title,$5 AS updated,'未提交，待复核' AS stage
                  FROM native_part_refusal WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3) p
            {(link?InterruptedOriginJoin:"")}
            {checkpointJoin}
            {current}
            """,post.Uid,post.Collection,post.Episode,post.Sha256,post.Title,post.Updated.ToString("O"));
        using var row=query.ExecuteReader();
        if(!row.Read())return null;
        return InterruptedRefusal(post,row[2] as string??row[3] as string,row[0],row[1],DateTimeOffset.UtcNow);
    }
}
