using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// One persistent, empty lock file per database. Binary uploads share a read
// handle. Recovery must open the same file exclusively, including across
// Windows sessions, and keeps that handle through the SQLite commit.
internal sealed class NativeTransferLease:IDisposable {
    internal static readonly Guid Session=Guid.NewGuid();
    internal static readonly Guid Build=typeof(NativeTransferLease).Module.ModuleVersionId;
    readonly FileStream handle;
    readonly long owner;
    readonly string database;
    NativeTransferLease(string path,long uid,bool exclusive){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        owner=uid;
        database=Path.GetFullPath(path);
        var file=database+".native-transfer.lock";
        MediaEngine.RejectLinks(file);
        handle=new FileStream(file,exclusive?FileMode.Open:FileMode.OpenOrCreate,
            FileAccess.Read,exclusive?FileShare.None:FileShare.Read);
    }
    internal static NativeTransferLease Begin(string path,long uid)=>new(path,uid,false);
    internal static NativeTransferLease? Exclusive(string path,long uid){
        if(!OperatingSystem.IsWindows())return null;
        try{return new(path,uid,true);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException){return null;}
    }
    internal bool Matches(string path,long uid)=>handle.CanRead&&owner==uid&&
        string.Equals(Path.GetFullPath(path),database,StringComparison.OrdinalIgnoreCase);
    public void Dispose()=>handle.Dispose();
}

public sealed partial class Store {
    // An exact witness of an automatic first submission, NOT a grant.
    // Never manufacture one retroactively from age, events or absence online.
    string? TransferWitness(NativePost post,NativeAutoSlot? grant){
        if(post is not {Stage:"传输中",Aid:0,Bvid:"",Episode:>0,Collection:>0,Uid:>0}||
           post.Updated==default||!ValidRevisionDigest(post.Sha256)||string.IsNullOrWhiteSpace(post.Title)||
           Shows().Where(x=>x.Season==post.Collection.ToString()).ToArray() is not [{Tracking:true,Download:true} owner]||
           !NativeSubjectsFor(post.Uid).TryGetValue(owner.Id,out var subject)||subject<=0||
           BangumiEntries().SingleOrDefault(e=>e.Id==subject) is not {} entry)return null;
        int season=LocalOrdinal(owner,entry);
        if(season<=0||IsReviewBlocked(owner.Id,season,post.Episode)||!ReceptionRule(owner.Id,season).Includes(post.Episode)||
           ManualUploadQueue(post.Uid).Any(x=>x.Removed&&x.Collection==owner.Season&&x.Episode==post.Episode))return null;
        var single=FreshSplitRows(post.Uid).SingleOrDefault(x=>x.Collection==owner.Season&&x.Raw.Episode==post.Episode);
        if(single!=null){
            if(grant!=null&&!grant.TracksFresh(single))return null;
        }else if(!owner.Upload||HasSeriesStop(post.Uid,post.Collection)||
            grant!=null&&!grant.Approved.Contains((owner.Id,subject,owner.Season)))return null;
        if(UnsubmittedEpisodes(post,single?.Digest) is not [var head]||head!=post.Episode)return null;
        var manifest=PartMembershipManifest(post);
        var series=SeriesPartPurpose(post);
        if(manifest==""||manifest==null&&(single!=null||HasSeriesReservation(post))||
           manifest!=null&&(single==null)==(series==null)||
           single==null&&series==null&&EffectiveEpisodeSplit(post.Uid,owner.Id,subject,season,post.Collection,post.Episode)!=null)return null;
        // The only permitted mutation before the send fence is attaching
        // the complete set of CIDs to the previously sealed manifest.
        EpisodePart[]? parts=null;
        if(manifest!=null){
            parts=JsonSerializer.Deserialize<EpisodePart[]>(manifest);
            if(parts==null||parts.Any(p=>p.UploadedCid!=0)&&
                (parts.Any(p=>p.UploadedCid<=0)||parts.DistinctBy(p=>p.UploadedCid).Count()!=parts.Length))return null;
            parts=parts.Select(p=>p with{UploadedCid=0}).ToArray();
        }
        var proof=new{database=Path.GetFullPath(db.DataSource),post,owner.Id,owner.Site,subject,season,
            single=single?.Token,series,parts};
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(proof)));
    }

    void RegisterTransferOwner(NativeTransferLease lease,NativePost post){
        if(!lease.Matches(db.DataSource,post.Uid))throw new InvalidDataException("传输账号或资料库已变更。");
        if(TransferWitness(post,null) is not {} proof)return;
        SaveTransferOwner(post,proof);
    }
    void SaveTransferOwner(NativePost post,string proof){
        Exec("""
            CREATE TABLE IF NOT EXISTS native_transfer_owner(
                uid INTEGER,season INTEGER,ep INTEGER,claimed TEXT NOT NULL,session TEXT NOT NULL,
                build TEXT NOT NULL,proof TEXT NOT NULL,PRIMARY KEY(uid,season,ep))
            """);
        Exec("INSERT OR REPLACE INTO native_transfer_owner VALUES($0,$1,$2,$3,$4,$5,$6)",
            post.Uid,post.Collection,post.Episode,post.Updated.ToString("O"),NativeTransferLease.Session.ToString("N"),
            NativeTransferLease.Build.ToString("N"),proof);
    }
    void EndTransferOwner(NativePost post){
        if(post.Stage=="传输中"&&MigrationTable("native_transfer_owner"))
            Exec("DELETE FROM native_transfer_owner WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3",
                post.Uid,post.Collection,post.Episode,post.Updated.ToString("O"));
    }

    internal int MarkInterruptedTransfers(NativeCreator active,NativeIdentity account,NativeAutoSlot grant,
        Func<bool> ownsDesktopLogin,CancellationToken ct){
        long uid=account.Uid;
        bool Current()=>!ct.IsCancellationRequested&&ReferenceEquals(active.Account,account)&&
            ownsDesktopLogin()&&grant.Continuous&&grant.ValidAt(DateTimeOffset.UtcNow);
        if(uid<=0||!Current()||!MigrationTable("native_transfer_owner")||!MigrationTable("native_posts"))return 0;
        using var exclusive=NativeTransferLease.Exclusive(db.DataSource,uid);
        if(exclusive==null)return 0;
        return Atomic(()=>{
            if(!Current()||!grant.SameScope(this,uid,DateTimeOffset.UtcNow))return 0;
            var posts=NativePosts(uid);
            var pending=posts.Where(p=>p.Stage=="传输中"&&p.Aid==0&&p.Bvid=="").ToArray();
            if(pending.Length==0)return 0;
            var reviews=NativeReviews(uid);
            var history=PreviousForCleanup(uid);
            var edits=PendingHistoricalEdits(uid).Select(e=>e.Target)
                .Concat(PendingHistoricalReposts(uid).Select(e=>e.Target)).ToArray();
            int marked=0;
            foreach(var p in pending){
                var split=SplitPredecessor(p);
                if(p.Updated>=DateTimeOffset.UtcNow||!grant.CoversEpisode(p.Collection,p.Episode)||
                   grant.IsClaiming(p.Collection,p.Episode)||
                   posts.Any(x=>x!=p&&(x.Sha256==p.Sha256||x.Title==p.Title))||
                   split==null&&(reviews.Any(x=>x.Collection==p.Collection&&x.Episode==p.Episode||x.Title==p.Title)||
                       history.Any(x=>x.Collection==p.Collection&&x.Episode==p.Episode||x.Sha256==p.Sha256))||
                   split is {} priorSplit&&(!grant.AllowsReview(priorSplit.Row)||
                       reviews.Any(x=>x.Collection==p.Collection&&x.Episode==p.Episode&&x.PendingEdit!=null))||
                   edits.Any(x=>x.Collection==p.Collection&&x.Episode==p.Episode||x.Original.Title==p.Title))continue;
                using var q=Cmd("""
                    SELECT session,proof FROM native_transfer_owner
                    WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3 AND build=$4
                    """,uid,p.Collection,p.Episode,p.Updated.ToString("O"),NativeTransferLease.Build.ToString("N"));
                using var row=q.ExecuteReader();
                if(!row.Read()||!Guid.TryParseExact(row.GetString(0),"N",out var prior)||
                   prior==Guid.Empty||prior==NativeTransferLease.Session)continue;
                string saved=row.GetString(1);
                row.Close();
                if(saved!=(split?.Key??TransferWitness(p,grant)))continue;
                string stamp=DateTimeOffset.UtcNow.ToString("O");
                using var update=Cmd("""
                    UPDATE native_posts SET stage='未提交，待复核',updated=$6
                    WHERE uid=$0 AND season=$1 AND ep=$2 AND title=$3 AND digest=$4 AND updated=$5
                      AND stage='传输中' AND aid=0 AND bvid=''
                    """,uid,p.Collection,p.Episode,p.Title,p.Sha256,p.Updated.ToString("O"),stamp);
                if(update.ExecuteNonQuery()!=1)continue;
                InterruptPartJournal(p,stamp);
                EndTransferOwner(p);
                Event("NATIVE_TRANSFER_RECOVERY",$"{p.Collection} E{p.Episode} · 上次传输中断，尚未提交，等待重新核对完整目录");
                marked++;
            }
            if(marked>0&&(!Current()||!grant.SameScope(this,uid,DateTimeOffset.UtcNow)))
                throw new InvalidDataException("恢复期间登录或授权已变化，保留传输占位。");
            return marked;
        });
    }
}
