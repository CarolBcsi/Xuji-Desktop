using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A previously public episode can legitimately return to the first
    // recipe. Identical bytes at that level are not a new receipt. Preserve
    // each old server manifest by AID before reserving the same file again.
    bool RetainRepeatedSplit(NativeReview row,NativePost live,NativePost next,NativePost archived,
        NativeAutoSlot? grant,NativeReview[] records,NativePost[] history){
        if(!row.NewSplitSubmission||!row.HadPublicReceipt||row.ManualSource!=null||row.ReviewedRestart||
           row.SeriesRound is not {} basis||row.PartList==null||row.Split!=row.ProposedRound!.Recipe(row.NextAttempt)||
           row.NextAttempt<0||row.Input?.File!=basis.Source||row.Input.Digest!=basis.SourceHash||
           next is not {Stage:"传输中",Aid:0,Bvid:""}||next.Sha256!=archived.Sha256||archived.Aid<=0||
           archived!=live&&(archived.Aid==live.Aid||archived.Bvid==live.Bvid)||archived.Title!=next.Title||
           (archived.Uid,archived.Collection,archived.Episode)!=(row.Uid,row.Collection,row.Episode)||
           grant==null||!grant.IsClaiming(row.Collection,row.Episode)||grant.SplitApproval(row)?.Post!=live||
           !grant.SameScope(this,row.Uid,DateTimeOffset.UtcNow)||!HasCorrectableSplitProof(live,row)||
           !AuthorizedSeriesRevision(row)||RemovedCopyrightProtected(live))return false;
        if(archived==live)return row.RestartPublishedSplit&&basis.Level==0&&row.Split==basis.Recipe(0)&&
            PriorSeriesParts(live,row) is {} originalParts&&Preserve(originalParts);
        var previous=history.Where(p=>p.Collection==live.Collection&&p.Episode==live.Episode).ToDictionary(p=>p.Aid);
        var reviews=records.Where(r=>r.Collection==live.Collection&&r.Episode==live.Episode).ToDictionary(r=>r.Aid);
        var child=row;
        var post=live;
        HashSet<long> seen=[post.Aid];
        bool crossed=row.RestartPublishedSplit||basis.Level==3&&row.NextAttempt==basis.FirstLevel;
        while(child.Replaces is {Kind:null} link&&child.SeriesRound is {} accepted&&
            link.ShowId==basis.Show&&link.Subject==basis.Subject&&link.Season==basis.Season&&
            seen.Add(link.OriginalAid)&&previous.TryGetValue(link.OriginalAid,out var prior)&&
            reviews.TryGetValue(prior.Aid,out var parent)&&RefersTo(link,parent)&&
            parent.NewSplitSubmission&&parent.ManualSource==null&&!parent.ReviewedRestart&&
            parent.SubmittedTitle==post.Title&&parent.SeriesRound is {} round&&
            round==(basis with{Digest=prior.Sha256,Level=round.Level,Cids=round.Cids,PlainCycle=round.PlainCycle})&&
            prior.Stage is "已受理" or "已公开入集并核序" or "等待排序" or "排序待核" or "入集待核"&&
            PriorSeriesParts(prior,parent) is {} original&&SeriesHistoryStep(accepted,post,parent,prior)){
            crossed|=parent.RestartPublishedSplit||round.Level==3&&accepted.Level==round.FirstLevel&&parent.HadPublicReceipt;
            if(prior==archived){
                if(!crossed||round.Level!=row.NextAttempt||round.Recipe(round.Level)!=row.Split)return false;
                return Preserve(original);
            }
            child=parent;
            post=prior;
        }
        return false;

        bool Preserve(EpisodePart[] original){
            try{
                if(JsonSerializer.Deserialize<EpisodePart[]>(row.PartList) is not {} planned||
                   planned.Length!=original.Length||planned.Where((p,i)=>p==null||p.UploadedCid!=0||
                    p!=(original[i] with{File=p.File,UploadedCid=0})).Any())return false;
            }catch(JsonException){return false;}
            Exec("""
                CREATE TABLE IF NOT EXISTS native_prior_split_parts(
                    uid INTEGER NOT NULL,aid INTEGER NOT NULL,stamp TEXT NOT NULL,parts TEXT NOT NULL,
                    PRIMARY KEY(uid,aid))
                """);
            Exec("INSERT OR IGNORE INTO native_prior_split_parts VALUES($0,$1,$2,$3)",
                archived.Uid,archived.Aid,RemovalPostKey(archived),JsonSerializer.Serialize(original));
            return ArchivedSplitManifest(archived)==JsonSerializer.Serialize(original);
        }
    }

    string? ArchivedSplitManifest(NativePost post){
        if(post.Aid<=0||!MigrationTable("native_prior_split_parts"))return null;
        using var read=Cmd("SELECT stamp,parts FROM native_prior_split_parts WHERE uid=$0 AND aid=$1",post.Uid,post.Aid);
        using var record=read.ExecuteReader();
        if(!record.Read())return null;
        if(record.GetString(0)!=RemovalPostKey(post))return "";
        var value=record.GetString(1);
        return value.Length is >0 and <=16777216?value:"";
    }
}
