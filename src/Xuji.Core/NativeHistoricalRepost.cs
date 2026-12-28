using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xuji.Core;

internal sealed class HistoricalRepostUnconfirmedException(Exception? cause=null):
    IOException("历史补档的新稿回执尚未核实，等待按视频编号独立回读，不重复提交。",cause);

// The original is an account directory observation, never a synthetic
// NativePost. Only a new publication or a CID-matched recovery owns a slot.
internal sealed record NativeHistoricalRepost(NativeRepairItem Target,string Digest,string InputDigest,int Category,
    long BeforeCid,long Cid,DateTimeOffset Sent,long Aid=0,string Bvid="",DateTimeOffset? ConfirmedAt=null,
    bool Accepted=false){
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    internal string? Caption{get;init;}
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    internal bool ExactCaptionTitle{get;init;}
    [JsonIgnore] internal string SubmittedTitle=>Caption==null?Target.Original.Title:ExactCaptionTitle?
        CreatorFreshProof.FormatTitle(Target.Original.Title,Caption):CreatorFreshProof.LegacySubmittedTitle(Target.Original.Title,Caption);
    internal NativePost? ReadTarget(CreatorDirectory? directory){
        if(ConfirmedAt!=null)return null;
        long aid=Aid;
        string bv=Bvid;
        if(aid==0){
            // A title can only locate a possible read. It never proves a new
            // submission: MatchHistoricalRepost also requires this exact CID.
            if(directory==null||directory.Captured<=Sent||!NativeRepairPlan.Complete(directory)||
                directory.Videos.Where(v=>v.Aid!=Target.Original.Aid&&v.Bvid!=Target.Original.Bvid&&v.Title==SubmittedTitle)
                    .Take(2).ToArray() is not [var candidate]||
                directory.Seasons.Any(s=>s.Id!=Target.Collection&&s.Members.Contains(candidate.Aid)))return null;
            aid=candidate.Aid;
            bv=candidate.Bvid;
        }
        return new(Target.Uid,Target.Collection,Target.Episode,SubmittedTitle,Digest,aid,bv,"补档回查",Sent);
    }
}

public sealed partial class Store {
    internal NativeHistoricalRepost[] PendingHistoricalReposts(long uid)=>HistoricalReposts(uid,false);

    bool HistoricalBindingMatches(NativeRepairItem t)=>Shows()
        .Where(s=>s.Season==t.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Take(2).ToArray() is [var owner]&&owner.Id==t.ShowId&&BangumiFor(owner.Id)==t.Subject&&
        BangumiEntries().SingleOrDefault(b=>b.Id==t.Subject) is {} entry&&LocalOrdinal(owner,entry)==t.Season;

    // Count a confirmed replacement and its rejected manual predecessor as
    // a single slot only while the old identity, reason and absence from all
    // collections are unchanged. Never filter a public or renamed original.
    internal HashSet<long> HistoricalPredecessors(long uid,CreatorDirectory data,NativePost? receipt=null,
        NativeReview? review=null){
        var links=HistoricalReposts(uid,true);
        if(links.Length==0)return [];
        var posts=NativePosts(uid);
        var videos=data.Videos.ToLookup(v=>v.Aid);
        var removed=ManualSeasonExclusions(uid);
        var preserved=ProtectedForCleanup(uid);
        var parked=ManualUploadQueue(uid).Where(x=>x.Removed).Select(x=>(x.Collection,x.Episode)).ToHashSet();
        var ids=new HashSet<long>();
        foreach(var link in links){
            var t=link.Target;
            if(receipt!=null&&link.Aid!=receipt.Aid||review!=null&&link.Aid!=review.Aid||
                !HistoricalBindingMatches(t)||!NativeRepairPlan.HistoricalRepostReason(t.Original)||
                IsReviewBlocked(t.ShowId,t.Season,t.Episode)||parked.Contains((t.Collection.ToString(),t.Episode))||
                preserved.Contains(t.Original.Aid)||removed.Contains((t.Collection,t.Original.Aid))||
                removed.Contains((t.Collection,link.Aid))||videos[t.Original.Aid].ToArray() is not [var old]||
                old!=t.Original||videos[link.Aid].ToArray() is not [var next]||next.Bvid!=link.Bvid||
                next.Title!=link.SubmittedTitle||next.State!=0&&review==null||
                data.Seasons.Any(g=>!g.Complete||g.Members.Contains(old.Aid)||
                    g.Id!=t.Collection&&g.Members.Contains(next.Aid))||
                data.Seasons.Count(g=>g.State==0&&g.Id==t.Collection)!=1||
                posts.Where(p=>p.Aid==next.Aid||p.Bvid==next.Bvid).Take(2).ToArray() is not [var saved]||
                saved.Collection!=t.Collection||saved.Episode!=t.Episode||saved.Aid!=next.Aid||saved.Bvid!=link.Bvid||
                saved.Title!=next.Title||saved.Sha256!=link.Digest||
                receipt!=null&&receipt!=saved||review!=null&&!EditIdentity(review,saved))continue;
            ids.Add(old.Aid);
        }
        return ids;
    }
    NativeHistoricalRepost[] HistoricalReposts(long uid,bool confirmed){
        if(uid<=0||!MigrationTable("native_historical_repost"))return [];
        using var cmd=Cmd("""
            SELECT old_aid,season,ep,identity,record FROM native_historical_repost
            WHERE uid=$0 AND confirmed=$1 ORDER BY rowid
            """,uid,confirmed?1:0);
        using var rows=cmd.ExecuteReader();
        var result=new List<NativeHistoricalRepost>();
        while(rows.Read()){
            var item=JsonSerializer.Deserialize<NativeHistoricalRepost>(rows.GetString(4));
            if(item is not {Target:{Ready:true,Original.Aid:>0} t,Cid:>0,BeforeCid:>0,Category:>0,Aid:>=0}||
               t.Uid!=uid||t.Original.Aid!=rows.GetInt64(0)||t.Collection!=rows.GetInt64(1)||t.Episode!=rows.GetInt32(2)||
               HistoricalRepairEvidence.Key(t)!=rows.GetString(3)||!NativeRepairPlan.HistoricalRepostReason(t.Original)||
               item.Caption is not (null or "简中" or "简繁" or "繁中")||
               item.Cid==item.BeforeCid||!ValidRevisionDigest(item.Digest)||!ValidRevisionDigest(item.InputDigest)||
               item.Sent==default||item.Sent>DateTimeOffset.UtcNow||confirmed!=item.ConfirmedAt.HasValue||
               item.ConfirmedAt<item.Sent||item.ConfirmedAt>DateTimeOffset.UtcNow||
               (item.Aid==0?confirmed||item.Accepted||item.Bvid!="":!NewHistoricalIdentity(item,item.Aid,item.Bvid)))
                throw new InvalidDataException("历史补档占位或平台回执身份不一致，暂停重复操作。");
            result.Add(item);
        }
        return result.ToArray();
    }

    static bool NewHistoricalIdentity(NativeHistoricalRepost row,long aid,string bvid)=>
        aid>0&&aid!=row.Target.Original.Aid&&bvid is {Length:12}&&bvid!=row.Target.Original.Bvid&&
        bvid.StartsWith("BV",StringComparison.Ordinal)&&bvid.All(char.IsAsciiLetterOrDigit);

    void RegisterHistoricalRepost(NativeHistoricalRepost next,Action verify)=>Atomic(()=>{
        verify();
        var t=next.Target;
        if(next.Cid<=0||next.BeforeCid<=0||next.BeforeCid==next.Cid||next.Aid!=0||next.Bvid!=""||
            !ValidRevisionDigest(next.Digest)||!ValidRevisionDigest(next.InputDigest)||
            !NativeRepairPlan.HistoricalRepostReason(t.Original))throw InvalidHistoricalEdit();
        Exec("""
            CREATE TABLE IF NOT EXISTS native_historical_repost(
                uid INTEGER NOT NULL,old_aid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,
                identity TEXT NOT NULL,record TEXT NOT NULL,confirmed INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(uid,old_aid),UNIQUE(uid,season,ep))
            """);
        Exec("""
            INSERT INTO native_historical_repost(uid,old_aid,season,ep,identity,record)
            VALUES($0,$1,$2,$3,$4,$5)
            """,t.Uid,t.Original.Aid,t.Collection,t.Episode,HistoricalRepairEvidence.Key(t),JsonSerializer.Serialize(next));
        Event("NATIVE_HISTORY_REPOST_SENT",$"{t.Collection} E{t.Episode} · 另投发送前已登记，保留原稿");
        return true;
    });

    bool SetHistoricalRepost(NativeHistoricalRepost prior,NativeHistoricalRepost? next){
        var t=prior.Target;
        var condition=" WHERE uid=$0 AND old_aid=$1 AND identity=$2 AND record=$3 AND confirmed=0";
        object[] keys=[t.Uid,t.Original.Aid,HistoricalRepairEvidence.Key(t),JsonSerializer.Serialize(prior)];
        using var command=next==null?Cmd("DELETE FROM native_historical_repost"+condition,keys):
            Cmd("UPDATE native_historical_repost SET record=$4,confirmed=$5"+condition,
                [..keys,JsonSerializer.Serialize(next),next.ConfirmedAt==null?0:1]);
        return command.ExecuteNonQuery()==1;
    }

    NativePost? SaveHistoricalRepost(NativeHistoricalRepost row,long aid,string bv,bool verified)=>Atomic(()=>{
        var t=row.Target;
        if(!NewHistoricalIdentity(row,aid,bv)||!PendingHistoricalReposts(t.Uid).Contains(row)||
           !HistoricalBindingMatches(t))return null;
        var now=DateTimeOffset.UtcNow;
        var update=row with{Aid=aid,Bvid=bv,ConfirmedAt=verified?now:null,Accepted=row.Accepted||!verified};
        if(row.Aid>0){
            if(!verified||row.Aid!=aid||row.Bvid!=bv||
               NativePosts(t.Uid).Where(p=>p.Aid==aid||p.Bvid==bv).ToArray() is not [var recorded]||
               recorded.Collection!=t.Collection||recorded.Episode!=t.Episode||recorded.Title!=row.SubmittedTitle||
               recorded.Sha256!=row.Digest||recorded.Aid!=aid||recorded.Bvid!=bv||
               !NativeReviews(t.Uid).Any(r=>EditIdentity(r,recorded))||!SetHistoricalRepost(row,update))return null;
            Event("NATIVE_HISTORY_REPOST_CONFIRMED",$"{t.Collection} E{t.Episode} · 已核实新稿及目标视频");
            return recorded;
        }
        if(!HistoricalSlotFree(t,row.Digest)||NativePosts(t.Uid).Concat(PreviousForCleanup(t.Uid))
                .Any(p=>p.Aid==aid||p.Bvid==bv)||NativeReviews(t.Uid).Any(r=>r.Aid==aid||r.Bvid==bv)||
           !SetHistoricalRepost(row,update))return null;
        var saved=new NativePost(t.Uid,t.Collection,t.Episode,row.SubmittedTitle,row.Digest,aid,bv,"已受理",now);
        Exec("""
            INSERT INTO native_posts(uid,season,ep,title,digest,aid,bvid,stage,updated)
            VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
            """,saved.Uid,saved.Collection,saved.Episode,saved.Title,saved.Sha256,aid,bv,saved.Stage,now.ToString("O"));
        WriteReview(new NativeReview(t.Uid,t.Collection,t.Episode,aid,bv,saved.Title,0,false,"待回查",""){PreviouslyPublic=true});
        Event(verified?"NATIVE_HISTORY_REPOST_CONFIRMED":"NATIVE_HISTORY_REPOST_ACCEPTED",
            $"{t.Collection} E{t.Episode} · 平台受理历史补档，保留原稿");
        return saved;
    });

    internal bool MatchHistoricalRepost(NativeHistoricalRepost row,NativeArchiveReadback read){
        var t=row.Target;
        return row.ConfirmedAt==null&&read.OwnerConfirmed&&read.Uid==t.Uid&&read.Title==row.SubmittedTitle&&
            read.Parts==1&&read.Cid==row.Cid&&read.Cid!=row.BeforeCid&&read.Category==row.Category&&read.Copyright==1&&
            SaveHistoricalRepost(row,read.Aid,read.Bvid,true)!=null;
    }
}
