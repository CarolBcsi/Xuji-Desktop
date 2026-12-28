using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// The old public video has no local media digest. Keep its actual identity
// and first CID, never fabricate a historical native_posts row for it.
internal sealed record NativePublicSeriesEdit(long Uid,long Collection,int Episode,long Aid,string Bvid,string Title,
    long SectionId,long MemberId,int Position,string OrderDigest,NativeWebOrigin WebOrigin,
    NativeRevisionInput Input,NativeSeriesRound Round,string Parts,NativeEditReceipt Receipt){
    internal DateTimeOffset Sent=>Receipt.Sent;
    internal NativePost Identity=>new(Uid,Collection,Episode,Title,Round.Digest,Aid,Bvid,"已受理",Sent);
    internal static string Hash(string content)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    internal EpisodePart[] VerifiedParts(){
        static InvalidDataException Bad()=>new("公开原稿分 P 编辑凭据不完整，保留待核。");
        if(Uid<=0||Collection<=0||Episode<=0||Aid<=0||SectionId<=0||MemberId<=0||Position<0||
           Bvid is not {Length:12}||!Bvid.StartsWith("BV",StringComparison.Ordinal)||!Bvid.All(char.IsAsciiLetterOrDigit)||
           string.IsNullOrWhiteSpace(Title)||!Store.ValidRevisionDigest(OrderDigest)||WebOrigin is not {Valid:true}||
           Input is not {Width:>0,Height:>0}||!Store.ValidRevisionDigest(Input.Digest)||string.IsNullOrWhiteSpace(Input.File)||
           !Path.IsPathFullyQualified(Input.File)||Round is not {Subject:>0,Season:>0,Show.Length:>0,Base:not null}||
           Round.Token==Guid.Empty||Round.SelectedForEpisode||Round.Level!=NativeSeriesRound.Start(Round.Base)||
           Round.Source!=Input.File||Round.SourceHash!=Input.Digest||Receipt is not {PayloadRevision:4,BeforeCid:>0}||
           Sent==default||Receipt.TargetCids() is not [_,_,..] ids||Round.Cids!=Receipt.PartCids||
           string.IsNullOrWhiteSpace(Parts)||JsonSerializer.Deserialize<EpisodePart[]>(Parts) is not [var head,_,..] parts||
           parts.Length!=ids.Length||head==null||head.Sha256!=Round.Digest||
           parts.Where((p,i)=>p==null||p.Number!=i+1||p.UploadedCid!=ids[i]||!Store.ValidRevisionDigest(p.Sha256)||
               !Path.IsPathFullyQualified(p.File)||p.Duration<=0||p.EncodedSeconds<=0).Any()||
           parts.Select(p=>p.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=ids.Length)throw Bad();
        Round.Base.Validate();
        return parts;
    }
}

public sealed partial class Store {
    void PublicSeriesTable()=>Exec("""
        CREATE TABLE IF NOT EXISTS native_public_series_edit(
          uid INTEGER NOT NULL,aid INTEGER NOT NULL,bvid TEXT NOT NULL,season INTEGER NOT NULL,
          ep INTEGER NOT NULL,title TEXT NOT NULL,digest TEXT NOT NULL,record TEXT NOT NULL,
          fingerprint TEXT NOT NULL,confirmed INTEGER NOT NULL DEFAULT 0,
          PRIMARY KEY(uid,aid),UNIQUE(uid,bvid));
        CREATE UNIQUE INDEX IF NOT EXISTS public_series_pending
          ON native_public_series_edit(uid,season,ep) WHERE confirmed=0;
        """);

    internal bool PublicSeriesPending(long uid,long collection,int episode){
        if(!MigrationTable("native_public_series_edit"))return false;
        using var q=Cmd("SELECT 1 FROM native_public_series_edit WHERE uid=$0 AND season=$1 AND ep=$2 AND confirmed=0",
            uid,collection,episode);
        return q.ExecuteScalar()!=null;
    }
    internal bool PublicSeriesKnown(long uid,long aid,string bvid){
        if(!MigrationTable("native_public_series_edit"))return false;
        using var q=Cmd("SELECT 1 FROM native_public_series_edit WHERE uid=$0 AND (aid=$1 OR bvid=$2)",uid,aid,bvid);
        return q.ExecuteScalar()!=null;
    }
    bool PublicSeriesConflict(NativePost post){
        if(!MigrationTable("native_public_series_edit"))return false;
        using var q=Cmd("""
            SELECT 1 FROM native_public_series_edit WHERE uid=$0 AND confirmed=0
            AND (season=$1 AND ep=$2 OR title=$3 OR digest=$4 OR aid=$5 OR bvid=$6) LIMIT 1
            """,post.Uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Aid,post.Bvid);
        return q.ExecuteScalar()!=null;
    }
    internal NativePublicSeriesEdit[] PendingPublicSeries(long uid){
        if(uid<=0||!MigrationTable("native_public_series_edit"))return [];
        using var q=Cmd("""
            SELECT aid,bvid,season,ep,title,digest,record,fingerprint FROM native_public_series_edit
            WHERE uid=$0 AND confirmed=0 ORDER BY rowid
            """,uid);
        using var rows=q.ExecuteReader();
        var result=new List<NativePublicSeriesEdit>();
        while(rows.Read()){
            var json=rows.GetString(6);
            if(NativePublicSeriesEdit.Hash(json)!=rows.GetString(7)||
               JsonSerializer.Deserialize<NativePublicSeriesEdit>(json) is not {} item||item.Uid!=uid||
               item.Aid!=rows.GetInt64(0)||item.Bvid!=rows.GetString(1)||item.Collection!=rows.GetInt64(2)||
               item.Episode!=rows.GetInt32(3)||item.Title!=rows.GetString(4)||item.Round?.Digest!=rows.GetString(5))
                throw new InvalidDataException("公开原稿分 P 编辑身份异常，保留待核。");
            item.VerifiedParts();
            result.Add(item);
        }
        return result.ToArray();
    }
    bool PublicSeriesSlotFree(NativePublicSeriesEdit edit,EpisodePart[] parts){
        var digests=parts.Select(p=>p.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Match(long aid,string bv,long collection,int ep,string title,string digest)=>
            aid==edit.Aid||bv==edit.Bvid||collection==edit.Collection&&ep==edit.Episode||
            title==edit.Title||digests.Contains(digest);
        return !NativePosts(edit.Uid).Concat(PreviousForCleanup(edit.Uid))
                .Any(p=>Match(p.Aid,p.Bvid,p.Collection,p.Episode,p.Title,p.Sha256))&&
            !NativeReviews(edit.Uid).Any(r=>Match(r.Aid,r.Bvid,r.Collection,r.Episode,r.Title,r.Digest))&&
            !PendingHistoricalEdits(edit.Uid).Select(e=>(e.Target,e.Digest))
                .Concat(PendingHistoricalReposts(edit.Uid).Select(e=>(e.Target,e.Digest)))
                .Any(e=>Match(e.Target.Original.Aid,e.Target.Original.Bvid,e.Target.Collection,e.Target.Episode,
                    e.Target.Original.Title,e.Digest));
    }

    // A crash after this commit (even before the network call) can only
    // lead to a readback. No retry deadline and no automatic release.
    internal void RegisterPublicSeries(NativePublicSeriesEdit edit,Action verify)=>Atomic(()=>{
        PublicSeriesTable();
        var parts=edit.VerifiedParts();
        CheckPartSlot(edit.Identity);
        if(PublicSeriesKnown(edit.Uid,edit.Aid,edit.Bvid)||!PublicSeriesSlotFree(edit,parts))
            throw new InvalidDataException("公开原稿已有在途或历史回执，未重复编辑。");
        var json=JsonSerializer.Serialize(edit);
        verify();
        Exec("""
            INSERT INTO native_public_series_edit(uid,aid,bvid,season,ep,title,digest,record,fingerprint)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
            """,edit.Uid,edit.Aid,edit.Bvid,edit.Collection,edit.Episode,edit.Title,edit.Round.Digest,json,
            NativePublicSeriesEdit.Hash(json));
        Event("NATIVE_PUBLIC_SERIES_PENDING",$"{edit.Collection} E{edit.Episode} · 公开原稿分 P 编辑登记待核");
        return true;
    });

    internal NativePost? MatchPublicSeries(NativePublicSeriesEdit edit,NativeArchiveReadback read,Action verify)=>
        Atomic<NativePost?>(()=>{
            if(!read.OwnerConfirmed||read.Uid!=edit.Uid||read.Aid!=edit.Aid||read.Bvid!=edit.Bvid||read.Title!=edit.Title||
               !edit.WebOrigin.Matches(read)||!read.PendingTargetsMatch(edit.Receipt)||read.Cid!=null||
               read.PartCids!=edit.Round.Cids||read.State==0&&!read.Normal&&!read.Affected||
               edit.Sent>DateTimeOffset.UtcNow||!PendingPublicSeries(edit.Uid).Contains(edit))return null;
            var parts=edit.VerifiedParts();
            if(!PublicSeriesSlotFree(edit,parts))return null;
            var now=DateTimeOffset.UtcNow;
            verify();
            using(var update=Cmd("""
                UPDATE native_public_series_edit SET confirmed=$0
                WHERE uid=$1 AND aid=$2 AND confirmed=0 AND record=$3
                """,now.UtcTicks,edit.Uid,edit.Aid,JsonSerializer.Serialize(edit)))
                if(update.ExecuteNonQuery()!=1)return null;
            var post=edit.Identity with{Updated=now};
            CheckPartSlot(post);
            Exec("""
                INSERT INTO native_posts(uid,season,ep,title,digest,aid,bvid,stage,updated)
                VALUES($0,$1,$2,$3,$4,$5,$6,'已受理',$7)
                """,post.Uid,post.Collection,post.Episode,post.Title,post.Sha256,post.Aid,post.Bvid,now.ToString("O"));
            WritePartManifest(post,[post.Episode],parts,"");
            var reason=NativeCreator.ArchiveReason(read.Status,read.Explanation);
            string action=read.State is -2 or -4&&NativeReview.SexualReason(reason,true)?NativeReview.SexualHold:
                read.Normal?NativeReview.Public:"编辑已受理";
            WriteReview(new NativeReview(post.Uid,post.Collection,post.Episode,post.Aid,post.Bvid,post.Title,
                edit.Round.Level,read.Normal,action,reason){
                    WebOrigin=edit.WebOrigin,SeriesRound=edit.Round,PreviouslyPublic=true});
            Event("NATIVE_PUBLIC_SERIES_CONFIRMED",$"{edit.Collection} E{edit.Episode} · 已逐 P 回读同稿新 CID");
            return post;
        });
}
