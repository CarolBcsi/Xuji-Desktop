using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Cache only. A receipt, CID list and input file remain available for
    // membership, a later return or a same-AID edit after the cache is gone.
    sealed record ApprovedParts(NativePost Post,NativeReview Review,string Folder,string Token,string Manifest);

    bool ConfirmedPartOrigin(NativePost post,NativeReview row,EpisodePart[] parts,long renderer){
        var round=row.SeriesRound!;
        int invalid=0;
        var last=EditProofs(post.Uid,post.Aid,null,DateTimeOffset.UtcNow,ref invalid).FirstOrDefault();
        if(invalid!=0)return false;
        if(last!=null){
            var sent=last.Review;
            return renderer==post.Aid&&last.Receipt.PartCids==round.Cids&&last.Receipt.Cid==parts[0].UploadedCid&&
                sent.Collection==post.Collection&&sent.Episode==post.Episode&&sent.Bvid==post.Bvid&&
                sent.SubmittedTitle==post.Title&&sent.Input?.File==round.Source&&sent.Input.Digest==round.SourceHash&&
                sent.Digest==post.Sha256&&sent.Output==parts[0].File&&
                sent.PartList==JsonSerializer.Serialize(parts.Select(p=>p with{UploadedCid=0}));
        }
        if(PublicSeriesKnown(post.Uid,post.Aid,post.Bvid)){
            using var q=Cmd("""
                SELECT record,fingerprint,confirmed FROM native_public_series_edit
                WHERE uid=$0 AND aid=$1 AND bvid=$2 AND season=$3 AND ep=$4 AND title=$5 AND digest=$6
                """,post.Uid,post.Aid,post.Bvid,post.Collection,post.Episode,post.Title,post.Sha256);
            using var r=q.ExecuteReader();
            if(!r.Read()||r.GetInt64(2)<=0||r.GetInt64(2)>DateTime.UtcNow.Ticks)return false;
            string json=r.GetString(0);
            return NativePublicSeriesEdit.Hash(json)==r.GetString(1)&&
                JsonSerializer.Deserialize<NativePublicSeriesEdit>(json,WatchJson) is {} edit&&
                edit.Round==round&&ReceiptIdentityMatches(edit.Identity,row)&&edit.VerifiedParts().SequenceEqual(parts);
        }
        if(renderer!=0||SubmittedSeriesToken(post)!=round.Token)return false;
        var original=PostedParts(post).Original;
        using var claim=Cmd("""
            SELECT origin FROM native_series_part_claim
            WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND token=$4
            """,post.Uid,post.Collection,post.Episode,post.Sha256,round.Token.ToString("N"));
        return ValidRevisionDigest(original)&&claim.ExecuteScalar() as string==original;
    }

    ApprovedParts? ApprovedPartEvidence(NativePost post,string root){
        if(post.Uid<=0||post.Collection<=0||post.Episode<=0||post.Aid<=0||post.Updated==default||
           post.Updated>DateTimeOffset.UtcNow||post.Stage is not ("已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核")||
           ProtectedForCleanup(post.Uid).Contains(post.Aid))return null;
        using var q=Cmd("""
            SELECT r.record FROM native_reviews r JOIN native_posts p
              ON r.uid=p.uid AND r.season=p.season AND r.ep=p.ep AND r.aid=p.aid
            WHERE p.uid=$0 AND p.season=$1 AND p.ep=$2 AND p.aid=$3 AND p.bvid=$4 AND p.stage=$5
              AND p.title=$6 AND p.digest=$7 AND p.updated=$8
              AND NOT EXISTS(SELECT 1 FROM native_posts s WHERE s.uid=p.uid AND (s.aid=p.aid OR s.bvid=p.bvid)
                 AND (s.season<>p.season OR s.ep<>p.ep))
            """,post.Uid,post.Collection,post.Episode,post.Aid,post.Bvid,post.Stage,post.Title,post.Sha256,post.Updated.ToString("O"));
        if(q.ExecuteScalar() is not string json||JsonSerializer.Deserialize<NativeReview>(json,WatchJson) is not
            {Action:NativeReview.Public,Passed:true,SeriesRound:{} round,PendingEdit:null,Edit:null,SingleSplit:null,
                ManualSource:null,BeforeRestart:null,Split:null,PartList:null,Input:null,Output:"",Digest:""} row||
           !ReceiptIdentityMatches(post,row)||row.Attempt!=round.Level||round.Level is <0 or >3||
           round.Token==Guid.Empty||round.Base==null||round.Recipe(round.Level)==null||
           round.Subject<=0||round.Season<=0||string.IsNullOrWhiteSpace(round.Show)||
           !ValidRevisionDigest(round.SourceHash)||!Path.IsPathFullyQualified(round.Source)||
           row.Reason==null||NativeReview.TrafficAffected(0,row.Reason)||NativeReview.SubmissionForbidden(row.Reason)||
           NativeReview.SexualReason(row.Reason,true)||NativeTrafficEdit.StillProcessing(row.Reason)||
           PriorSeriesParts(post,row) is not {} parts)return null;
        round.Base.Validate();
        var folder=Path.GetDirectoryName(parts[0].File);
        var location=PartDestination(post.Uid,post.Collection,post.Episode);
        if(location.Show!=round.Show||folder==null||
           Path.GetDirectoryName(folder)!=root&&Path.GetDirectoryName(folder)!=location.Root)return null;
        string name=Path.GetFileName(folder);
        var fields=name.Split('-');
        if(fields.Length!=3||!long.TryParse(fields[0],out long renderer)||renderer!=0&&renderer!=post.Aid||
           !Guid.TryParseExact(fields[2],"N",out var token)||token==Guid.Empty||name!=$"{renderer}-分P-{token:N}"||
           parts.DistinctBy(p=>p.Sha256,StringComparer.OrdinalIgnoreCase).Count()!=parts.Length)return null;
        double end=0;
        foreach(var part in parts){
            if(part.Title!=$"第 {part.Number} 部分"||part.File!=Path.Combine(folder,$"P{part.Number:D3}.mp4")||
               part.Sha256==round.SourceHash||part.EncodedSeconds<=0||!double.IsFinite(part.EncodedSeconds)||
               part.Duration<=0||!double.IsFinite(part.Duration)||!double.IsFinite(part.Start)||
               Math.Abs(part.Start-end)>.001)return null;
            end=part.Start+part.Duration;
        }
        if(!ConfirmedPartOrigin(post,row,parts,renderer))return null;
        var group=new ApprovedParts(post,row,folder,fields[2],JsonSerializer.Serialize(parts));
        return NeedsPartCache(group)?null:group;
    }

    // The random run directory is unique to this render. Reject references to
    // any part in any account, including nested JSON and selected custom tails.
    bool NeedsPartCache(ApprovedParts group){
        var p=group.Post;
        bool Found(string table,string filter,params object[] args){
            if(!MigrationTable(table))return false;
            using var q=Cmd("SELECT 1 FROM "+table+" WHERE "+filter+" LIMIT 1",args);
            return q.ExecuteScalar()!=null;
        }
        bool Pending(string table,string filter)=>Found(table,"uid=$0 AND season=$1 AND ep=$2 AND "+filter,p.Uid,p.Collection,p.Episode);
        if(PublicSeriesConflict(p)||Pending("native_edit_attempts","outcome='registered'")||
           Pending("native_historical_edit","confirmed=0")||Pending("native_historical_repost","confirmed=0")||
           Found("native_part_checkpoint","uid=$0 AND season=$1 AND ep=$2 AND expires>$3",
               p.Uid,p.Collection,p.Episode,DateTimeOffset.UtcNow.UtcTicks)||
           Found("native_series_resume_manifest","expires>$0 AND (uid=$1 AND season=$2 AND ep=$3 OR parts LIKE $4)",
               DateTimeOffset.UtcNow.UtcTicks,p.Uid,p.Collection,p.Episode,"%"+group.Token+"%"))return true;
        var like="%"+group.Token+"%";
        if(Found("native_part_manifest","NOT(uid=$0 AND season=$1 AND head=$2 AND digest=$3) AND parts LIKE $4",
            p.Uid,p.Collection,p.Episode,p.Sha256,like))return true;
        return Found("native_reviews","record LIKE $0",like)||
            Found("native_public_series_edit","confirmed=0 AND record LIKE $0",like)||
            Found("native_historical_edit","confirmed=0 AND record LIKE $0",like)||
            Found("native_historical_repost","confirmed=0 AND record LIKE $0",like)||
            Found("native_series_split_policy","recipe LIKE $0",like)||
            Found("native_episode_posting_mode","recipe LIKE $0",like)||
            Found("native_pending_series_split","recipe LIKE $0",like)||
            Found("native_series_split_backlog","review LIKE $0",like)||
            Found("native_held_episode_split","record LIKE $0",like)||
            Found("watch_play","receipt LIKE $0",like)||Found("asset_origin","source LIKE $0",like)||
            Found("feed_library","final_path LIKE $0",like)||
            Found("local_intake","source LIKE $0 OR local_file LIKE $0 OR tail LIKE $0 OR output LIKE $0",like)||
            Found("render_jobs","source LIKE $0 OR tail LIKE $0 OR output LIKE $0",like);
    }
}
