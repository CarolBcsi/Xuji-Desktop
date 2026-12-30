using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A -100 response can retain only the former reject_reason, without the
    // original state label. Reuse the explicit rejection vocabulary, including
    // its negatives. The test never manufactures an episode-counting vote.
    internal static bool RemovedCopyrightReason(string? reason){
        if(string.IsNullOrWhiteSpace(reason))return false;
        if(reason==NativeReview.OriginalCopyrightRestriction||NativeReview.RightsComplaint(reason))return true;
        var compact=string.Concat(reason.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c)&&
            CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.Format));
        return compact.Split(['。','，',',','；',';','·','！','!'],StringSplitOptions.RemoveEmptyEntries)
            .Any(s=>ExplicitCopyrightReturn(-2,"退回仅自见 · "+s)||s.Contains("获取版权方授权")||s.Contains("取得版权方授权"));
    }

    // A vote can be retired when the user changes the routing mode. That
    // changes counting only, never the restriction on this particular file.
    Dictionary<long,(long Collection,int Episode,string Digest,DateTimeOffset At,bool Complaint)> RecordedCopyright(long uid){
        var result=new Dictionary<long,(long,int,string,DateTimeOffset,bool)>();
        if(uid<=0||!MigrationTable("native_copyright_returns")||!MigrationTable("native_posts")||
           !MigrationTable("native_reviews"))return result;
        using var q=Cmd("""
            SELECT p.aid,p.season,p.ep,p.digest,p.bvid,p.title,p.updated,r.record,c.observed
            FROM native_copyright_returns c
            JOIN native_posts p ON p.uid=c.uid AND p.season=c.season AND p.ep=c.ep AND p.aid=c.aid AND p.digest=c.digest
            JOIN native_reviews r ON r.uid=p.uid AND r.season=p.season AND r.ep=p.ep AND r.aid=p.aid
            WHERE c.uid=$0 AND c.subject>0 AND c.ordinal>0 AND c.show_id<>'' AND c.aid>0 AND c.observed>0
            ORDER BY c.observed
            """,uid);
        using var rows=q.ExecuteReader();
        while(rows.Read()){
            long aid=rows.GetInt64(0),collection=rows.GetInt64(1),ticks=rows.GetInt64(8);
            int episode=rows.GetInt32(2);
            if(!ParseReceiptTime(rows.GetString(6),out var when)||ticks<=when.UtcTicks||ticks>DateTimeOffset.UtcNow.UtcTicks||
               !ValidRevisionDigest(rows.GetString(3)))continue;
            var review=JsonSerializer.Deserialize<NativeReview>(rows.GetString(7));
            if(review==null||(review.Uid,review.Collection,review.Episode,review.Aid,review.Bvid,review.Title)!=
               (uid,collection,episode,aid,rows.GetString(4),rows.GetString(5)))continue;
            result[aid]=(collection,episode,rows.GetString(3),new DateTimeOffset(ticks,TimeSpan.Zero),
                NativeReview.RightsComplaint(review.Reason));
        }
        return result;
    }

    const string RemovalComplaintMessage="原稿收到权利投诉。请在创作中心核对投诉与申诉结果，删除后也不自动重投。";
    const string RemovalRightsMessage="本稿曾因版权退回。请核对版权方授权或更换题材，删除和切换分 P 不解除限制，不自动重投。";
    static string RemovalPostKey(NativePost post)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
        new{post.Uid,post.Aid,post.Bvid,post.Collection,post.Episode,post.Title,post.Sha256})));
    internal bool RemovedCopyrightProtected(NativePost post){
        if(post.Aid<=0||post.Uid<=0||!MigrationTable("native_reviews")||!MigrationTable("native_posts"))return false;
        using var q=Cmd("""
            SELECT r.record FROM native_reviews r JOIN native_posts p ON p.uid=r.uid AND p.season=r.season
              AND p.ep=r.ep AND p.aid=r.aid
            WHERE p.uid=$0 AND p.aid=$1 AND p.season=$2 AND p.ep=$3 AND p.bvid=$4 AND p.title=$5 AND p.digest=$6
            """,post.Uid,post.Aid,post.Collection,post.Episode,post.Bvid,post.Title,post.Sha256);
        if(q.ExecuteScalar() is not string json||JsonSerializer.Deserialize<NativeReview>(json) is not {} row||
           !ReceiptIdentityMatches(post,row))return false;
        if(RemovedCopyrightReason(row.Reason)||RecordedCopyright(post.Uid).ContainsKey(post.Aid))return true;
        if(!MigrationTable("native_missing_receipts")||!HasRemovalColumn("diagnostic"))return false;
        using var saved=Cmd("""
            SELECT stamp FROM native_missing_receipts WHERE uid=$0 AND aid=$1 AND result='Protected'
             AND diagnostic IN ('CopyrightReturn','RightsComplaint')
            """,post.Uid,post.Aid);
        return saved.ExecuteScalar() is string key&&key.StartsWith("retained/"+RemovalPostKey(post)+"/",StringComparison.Ordinal);
    }

    // A split return may have a partially rendered next version. Only the
    // accepted round and its complete ordered server IDs describe the old file.
    string? RetainRemovalParts(NativePost post,NativeReview row,string show,int subject){
        if(row.SeriesRound is not {Level:>=0 and <=3} accepted||accepted.Show!=show||accepted.Subject!=subject||
           accepted.Token==Guid.Empty||!SeriesReceiptOwner(row,show,subject,accepted.Season)||
           PriorSeriesParts(post,row) is not {Length:>1} parts)return null;
        return $"retained/{RemovalPostKey(post)}/{accepted.Level}/{parts.Length}";
    }
    static string RetainedRemovalLabel(string stamp){
        if(stamp.Split('/') is not ["retained",_,var level,var count]||
           !int.TryParse(level,out int step)||step is <0 or >3||!int.TryParse(count,out int size)||size is <2 or >10000)return "";
        return $"分 P 原稿待核，保留已受理的{NativeSeriesRound.LevelName(step)}和 {size} 段回执，不从基础档重投。";
    }
}
