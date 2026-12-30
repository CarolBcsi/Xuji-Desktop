using System.Text.Json;

namespace Xuji.Core;

// This is a hint for locating old files, never upload authority. Only a
// ready, unexpired checkpoint can authenticate their complete ordered list.
internal sealed record SeriesContinuation(string Origin,DateTimeOffset Claimed,string Head,string? Manifest){
    internal DateTimeOffset Expires {get;init;}
    internal bool Due(DateTimeOffset now,IEnumerable<NativePost> accepted,SeriesPartRequest request)=>
        Claimed<=now&&Expires>now&&(Expires-now<=TimeSpan.FromMinutes(30)||
            accepted.Where(p=>p.Uid==request.Uid&&p.Stage=="已受理"&&p.Aid>0&&p.Updated>Claimed&&p.Updated<=now&&
                (p.Collection!=request.Collection||p.Episode!=request.Item.Episode))
                .DistinctBy(p=>p.Aid).Take(2).Count()==2);
}

public sealed partial class Store {
    bool HasSeriesReservation(NativePost post){
        if(!MigrationTable("native_series_part_claim"))return false;
        using var query=Cmd("""
            SELECT 1 FROM native_series_part_claim WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3
            """,post.Uid,post.Collection,post.Episode,post.Sha256);
        return query.ExecuteScalar()!=null;
    }

    // Called in the same transaction as the exact, independently cleared
    // pre-POST reservation. Preserve no file paths for unrelated claims.
    void KeepSeriesManifest(NativePost post,bool purgeExpired=true){
        if(post.Stage!="未提交，待复核"||!MigrationTable("native_part_checkpoint")||
           !MigrationTable("native_part_manifest"))return;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_series_resume_manifest(
                uid INTEGER,season INTEGER,ep INTEGER,origin TEXT,expires INTEGER,parts TEXT,
                PRIMARY KEY(uid,season,ep))
            """);
        if(purgeExpired)Exec("DELETE FROM native_series_resume_manifest WHERE expires<=$0",DateTimeOffset.UtcNow.UtcTicks);
        using var keep=Cmd("""
            INSERT OR REPLACE INTO native_series_resume_manifest
            SELECT c.uid,c.season,c.ep,c.origin,c.expires,m.parts FROM native_part_checkpoint c
            JOIN native_part_manifest m ON m.uid=c.uid AND m.season=c.season AND m.head=c.ep
            JOIN native_series_part_claim s ON s.uid=c.uid AND s.season=c.season AND s.ep=c.ep
            WHERE c.uid=$0 AND c.season=$1 AND c.ep=$2 AND c.slot=$3 AND c.expires>$4
                AND m.digest=$5 AND s.digest=m.digest AND s.origin=m.original
            """,post.Uid,post.Collection,post.Episode,"pending:"+post.Updated.ToString("O"),
            DateTimeOffset.UtcNow.UtcTicks,post.Sha256);
        // A failure during the final directory check can leave every server
        // CID in the local manifest. Reconstruct only the pre-transfer file
        // descriptors. The ticket and journal must independently prove each CID.
        if(keep.ExecuteNonQuery()!=1||!MigrationTable("native_part_transfers"))return;
        using var prior=Cmd("""
            SELECT origin,parts FROM native_series_resume_manifest WHERE uid=$0 AND season=$1 AND ep=$2
              AND length(parts)<=16777216
            """,post.Uid,post.Collection,post.Episode);
        using var stored=prior.ExecuteReader();
        if(!stored.Read())return;
        var origin=stored.GetString(0);
        var json=stored.GetString(1);
        stored.Close();
        EpisodePart[]? parts;
        try{parts=JsonSerializer.Deserialize<EpisodePart[]>(json);}
        catch(JsonException){return;}
        if(parts is not {Length:>1 and <=10000}||parts.Any(p=>p==null||p.UploadedCid<=0)||
           parts[0].Sha256!=post.Sha256||parts.DistinctBy(p=>p.UploadedCid).Count()!=parts.Length)return;
        using var q=Cmd("""
            SELECT part,digest,cid FROM native_part_transfers WHERE uid=$0 AND season=$1 AND ep=$2
              AND claimed=$3 AND head_digest=$4 AND merged IS NOT NULL ORDER BY part
            """,post.Uid,post.Collection,post.Episode,origin,post.Sha256);
        using var read=q.ExecuteReader();
        for(int i=0;i<parts.Length;i++)
            if(!read.Read()||read.GetInt32(0)!=i+1||parts[i].Number!=i+1||
                read.GetString(1)!=parts[i].Sha256||read.GetInt64(2)!=parts[i].UploadedCid)return;
        if(read.Read())return;
        read.Close();
        Exec("""
            UPDATE native_series_resume_manifest SET parts=$4
            WHERE uid=$0 AND season=$1 AND ep=$2 AND origin=$3 AND parts=$5
            """,post.Uid,post.Collection,post.Episode,origin,JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=0})),json);
    }

    // Rank only ready hints. The actual encrypted prefix must still be
    // verified against all prepared parts before it may win a transfer turn.
    internal HashSet<(long Collection,int Episode)> ReadySeriesContinuations(long uid){
        HashSet<(long,int)> keys=[];
        if(!OperatingSystem.IsWindows()||!MigrationTable("native_part_checkpoint"))return keys;
        using var query=Cmd("SELECT season,ep FROM native_part_checkpoint WHERE uid=$0 AND slot='ready' AND expires>$1",
            uid,DateTimeOffset.UtcNow.UtcTicks);
        using var rows=query.ExecuteReader();
        while(rows.Read())keys.Add((rows.GetInt64(0),rows.GetInt32(1)));
        return keys;
    }

    // Membership changes update native_posts.updated. For advanced rows use
    // only the immutable receipt captured by this grant. After a restart
    // count only still-accepted rows; expiry remains an independent backstop.
    internal NativePost[] OrdinaryAcceptances(long uid,NativePost[] thisRun){
        var reviews=NativeReviews(uid).ToLookup(x=>x.Aid);
        var original=thisRun.Where(x=>x.Uid==uid&&x.Stage=="已受理").ToLookup(x=>x.Aid);
        HashSet<(long,int,string)> multi=[];
        if(MigrationTable("native_part_manifest")){
            using var cmd=Cmd("SELECT season,head,digest FROM native_part_manifest WHERE uid=$0",uid);
            using var rows=cmd.ExecuteReader();
            while(rows.Read())multi.Add((rows.GetInt64(0),rows.GetInt32(1),rows.GetString(2)));
        }
        var accepted=new List<NativePost>();
        foreach(var post in NativePosts(uid)){
            if(post.Aid<=0||multi.Contains((post.Collection,post.Episode,post.Sha256))||
               reviews[post.Aid].ToArray() is not [{Attempt:0,RestartAid:0,Replaces:null,SeriesRound:null,
                   SeriesChoice:false,Split:null,SingleSplit:null,PendingEdit:null,Edit:null,WebOrigin:null,
                   PreviouslyPublic:false} row]||!ReceiptIdentityMatches(post,row))continue;
            if(original[post.Aid].FirstOrDefault(x=>NativeAutoSlot.SameReceiptOrMembership(x,post)) is {} receipt)
                accepted.Add(receipt);
            else if(post.Stage=="已受理")accepted.Add(post);
        }
        return [..accepted];
    }

    internal SeriesContinuation? FindSeriesContinuation(SeriesPartRequest request){
        if(!OperatingSystem.IsWindows()||!MigrationTable("native_part_checkpoint")||
            !MigrationTable("native_part_transfers")||request.Item.Fresh==null)return null;
        using var query=Cmd("""
            SELECT c.origin,t.head_digest,c.expires FROM native_part_checkpoint c
            JOIN native_part_transfers t ON t.uid=c.uid AND t.season=c.season AND t.ep=c.ep AND t.claimed=c.origin
            WHERE c.uid=$0 AND c.season=$1 AND c.ep=$2 AND c.slot='ready' AND c.expires>$3
              AND t.part=1 AND t.merged IS NOT NULL AND t.digest=t.head_digest
              AND NOT EXISTS(SELECT 1 FROM native_posts p WHERE p.uid=c.uid AND p.season=c.season AND p.ep=c.ep)
            """,request.Uid,request.Collection,request.Item.Episode,DateTimeOffset.UtcNow.UtcTicks);
        using var row=query.ExecuteReader();
        if(!row.Read()||!ParseReceiptTime(row.GetString(0),out var claimed)||!ValidRevisionDigest(row.GetString(1)))return null;
        long ticks=row.GetInt64(2);
        if(ticks>DateTimeOffset.MaxValue.UtcTicks||claimed>DateTimeOffset.UtcNow)return null;
        var hint=new SeriesContinuation(row.GetString(0),claimed,row.GetString(1),null){Expires=new(ticks,TimeSpan.Zero)};
        row.Close();
        if(!MigrationTable("native_series_resume_manifest"))return hint;
        using var saved=Cmd("""
            SELECT parts FROM native_series_resume_manifest WHERE uid=$0 AND season=$1 AND ep=$2 AND origin=$3 AND expires>$4
            """,request.Uid,request.Collection,request.Item.Episode,hint.Origin,DateTimeOffset.UtcNow.UtcTicks);
        return hint with{Manifest=saved.ExecuteScalar() as string};
    }

    // Verify without consuming. NativePartJournal.Restore still has to claim
    // exactly once and repeat all of these checks on the actual upload path.
    internal bool MatchesSeriesContinuation(SeriesPartRequest request,SeriesContinuation hint,EpisodePart[] parts){
        var item=request.Item;
        if(parts.Length<2||parts[0].Sha256!=hint.Head||item.Fresh is not {} proof||
           SeriesPartRequest.For(this,request.Uid,item) is not {} active||!request.Same(active)||
           FindSeriesContinuation(request)!=hint||PartPolicyTable(request.Uid,request.Collection,item.Episode) is not {} table)return false;
        var now=DateTimeOffset.UtcNow;
        using var query=Cmd($"""
            SELECT p.recipe,c.data FROM native_part_checkpoint c JOIN {table} p
              ON p.uid=c.uid AND p.season=c.season AND p.enabled=1
                {(table=="native_episode_posting_mode"?"AND p.ep=c.ep":"")}
            WHERE c.uid=$0 AND c.season=$1 AND c.ep=$2 AND c.origin=$3 AND c.slot='ready' AND c.expires>$4
              AND p.token=$5 AND p.show_id=$6 AND p.subject=$7
            """,request.Uid,request.Collection,item.Episode,hint.Origin,now.UtcTicks,request.Token.ToString("N"),
            proof.ShowId,proof.Subject);
        using var row=query.ExecuteReader();
        if(!row.Read()||row[1] is not byte[] cipher)return false;
        var record=SeriesRecord(request.Token.ToString("N"),proof.ShowId,proof.Subject,row.GetString(0),proof.Digest);
        row.Close();
        var claim=new NativePost(request.Uid,request.Collection,item.Episode,item.Title,hint.Head,0,"","传输中",hint.Claimed);
        return VerifiedPrefix(claim,parts,MergedPurpose(claim,parts,record),hint.Origin,cipher,now)!=null;
    }
}
