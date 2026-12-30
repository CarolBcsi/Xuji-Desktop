using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// Evidence belongs to a single claim, not a reusable upload ticket. Keep it
// after ReleaseParts so a later directory refresh cannot erase an interruption.
internal sealed class NativePartJournal(Store db,NativePost claim,EpisodePart[] parts){
    readonly List<(long Cid,string Media)> completed=[];
    DateTimeOffset started=DateTimeOffset.UtcNow;
    internal int Restore(List<long> ids,string[] files){
        if(completed.Count!=0||ids.Count!=0||files.Length!=parts.Length)throw new InvalidDataException("分 P 接续顺序不符。");
        var prior=db.TakeMergedPrefix(claim,parts);
        if(prior==null)return 0;
        started=prior.Started;
        foreach(var part in prior.Items){
            files[ids.Count]=part.Media;
            ids.Add(part.Cid);
            completed.Add((part.Cid,part.Media));
        }
        CheckPrefix(ids.Count,ids,files);
        // TakeMergedPrefix already moved the protected ticket and its journal atomically.
        return ids.Count;
    }
    // Persist each confirmed prefix before a sibling can stop the next GET.
    // This still requires the exact unsent claim to pass independent recovery.
    void SaveConfirmed(){
        if(completed.Count>0&&completed.Count<=parts.Length)
            db.SaveMergedPrefix(claim,parts,new(started,completed.Select(x=>new MergedItem(x.Cid,x.Media)).ToArray()));
    }
    internal void Refused(int index,DateTimeOffset? platformDue){
        if(index==completed.Count&&index<parts.Length&&db.CurrentPartClaim(claim,parts)){
            if(db.PreuploadUntil(claim.Uid,DateTimeOffset.UtcNow) is {} shared&&!(platformDue>=shared))
                platformDue=shared;
            db.RememberPartRefusal(claim,index+1,parts.Length,platformDue);
        }
    }
    internal void RecordTiming(int index,NativePartTiming timing){
        if(completed.Count==index+1)db.RecordPartTimings(claim.Collection,claim.Episode,index+1,parts.Length,timing.Summary());
    }
    internal void CheckFirstClaim(){
        if(completed.Count!=0||!db.CurrentPartClaim(claim,parts))
            throw new InvalidDataException("分 P 首段的传输占位已变化，未发起预上传。");
    }
    internal void Merge(int index,long cid,string filename,bool confirmed){
        if(index!=completed.Count||index>=parts.Length||parts[index].Number!=index+1||
           cid is <=0 or >9007199254740991||string.IsNullOrWhiteSpace(filename)||
           completed.Any(p=>p.Cid==cid||p.Media==filename))
            throw new InvalidDataException("分 P 顺序或媒体编号不符，未提交。");
        var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filename)));
        db.JournalMerge(claim,parts,index,cid,fingerprint,confirmed);
        if(confirmed){
            completed.Add((cid,filename));
            SaveConfirmed();
        }
    }
    internal void CheckPrefix(int count,List<long> ids,string[] files){
        if(count<1||count!=completed.Count||count!=ids.Count||
           completed.Where((p,i)=>p.Cid!=ids[i]||p.Media!=files[i]).Any()||
           !db.CurrentPartClaim(claim,parts))
            throw new InvalidDataException("分 P 已传记录或当前占位发生变化，未继续传输。");
    }
}

public sealed partial class Store {
    public DateTimeOffset? NextPartRecheck(long uid,DateTimeOffset captured){
        if(!MigrationTable("native_part_refusal"))return null;
        using var query=Cmd("""
            SELECT min(r.due) FROM native_part_refusal r JOIN native_posts p
              ON p.uid=r.uid AND p.season=r.season AND p.ep=r.ep AND p.digest=r.digest
            WHERE r.uid=$0 AND r.due>$1 AND p.stage='未提交，待复核' AND p.aid=0 AND p.bvid=''
            """,uid,captured.UtcTicks);
        return query.ExecuteScalar() is long due?new DateTimeOffset(due,TimeSpan.Zero):null;
    }
    internal DateTimeOffset? PartRefusalUntil(NativePost post){
        if(!MigrationTable("native_part_refusal"))return null;
        using var query=Cmd("""
            SELECT due FROM native_part_refusal WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3
            """,post.Uid,post.Collection,post.Episode,post.Sha256);
        return query.ExecuteScalar() is long due?new DateTimeOffset(due,TimeSpan.Zero):null;
    }
    internal void RememberPartRefusal(NativePost claim,int number,int count,DateTimeOffset? platformDue)=>Atomic(()=>{
        Exec("""
            CREATE TABLE IF NOT EXISTS native_part_refusal(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,digest TEXT NOT NULL,
                failures INTEGER NOT NULL,observed INTEGER NOT NULL,due INTEGER NOT NULL,PRIMARY KEY(uid,season,ep));
            """);
        var now=DateTimeOffset.UtcNow;
        using var query=Cmd("""
            SELECT failures FROM native_part_refusal WHERE uid=$0 AND season=$1 AND ep=$2 AND digest=$3 AND observed>$4
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,now.AddDays(-1).UtcTicks);
        long failures=Math.Min(5,(query.ExecuteScalar() as long? ?? 0)+1);
        var due=now.AddMinutes(failures switch{1=>10,2=>30,3=>120,4=>360,_=>720});
        if(platformDue>due)due=platformDue.Value;
        Exec("""
            INSERT OR REPLACE INTO native_part_refusal(uid,season,ep,digest,failures,observed,due)
            VALUES($0,$1,$2,$3,$4,$5,$6)
            """,claim.Uid,claim.Collection,claim.Episode,claim.Sha256,failures,now.UtcTicks,due.UtcTicks);
        var progress=count>1?$"P{number}/{count} 申请地址时已合并 {number-1} 段":"申请上传地址";
        Event("NATIVE_PART_REFUSED",$"{claim.Collection} E{claim.Episode} · {progress} · HTTP 406，本集未提交，最早复核 {due.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        return true;
    });
    internal bool CurrentPartClaim(NativePost claim,EpisodePart[] parts){
        using var query=Cmd("""
            SELECT 1 FROM native_posts p JOIN native_part_manifest m
              ON m.uid=p.uid AND m.season=p.season AND m.head=p.ep AND m.digest=p.digest
            WHERE p.uid=$0 AND p.season=$1 AND p.ep=$2 AND p.title=$3 AND p.digest=$4 AND p.updated=$5
              AND p.stage='传输中' AND p.aid=0 AND p.bvid='' AND m.parts=$6
            """,claim.Uid,claim.Collection,claim.Episode,claim.Title,claim.Sha256,
            claim.Updated.ToString("O"),JsonSerializer.Serialize(parts));
        return query.ExecuteScalar()!=null;
    }

    internal void JournalMerge(NativePost claim,EpisodePart[] parts,int index,long cid,string media,bool confirmed)=>Atomic(()=>{
        if(!CurrentPartClaim(claim,parts))throw new InvalidDataException("分 P 传输占位已变化，未提交。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_part_transfers(
              uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,claimed TEXT NOT NULL,
              head_digest TEXT NOT NULL,part INTEGER NOT NULL,digest TEXT NOT NULL,cid INTEGER NOT NULL,
              media_hash TEXT NOT NULL,started TEXT NOT NULL,merged TEXT,
              PRIMARY KEY(uid,season,ep,claimed,part))
            """);
        object[] key=[claim.Uid,claim.Collection,claim.Episode,claim.Updated.ToString("O"),claim.Sha256,
            index+1,parts[index].Sha256,cid,media,DateTimeOffset.UtcNow.ToString("O")];
        if(!confirmed){
            Exec("INSERT INTO native_part_transfers VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,NULL)",key);
            return true;
        }
        using var update=Cmd("""
            UPDATE native_part_transfers SET merged=$9
            WHERE uid=$0 AND season=$1 AND ep=$2 AND claimed=$3 AND head_digest=$4
              AND part=$5 AND digest=$6 AND cid=$7 AND media_hash=$8 AND merged IS NULL
            """,key);
        if(update.ExecuteNonQuery()!=1)throw new InvalidDataException("分 P 合并回执不匹配，未提交。");
        Event("NATIVE_PART_MERGED",$"{claim.Collection} E{claim.Episode} · P{index+1}/{parts.Length} 已合并，尚未投稿");
        return true;
    });
}
