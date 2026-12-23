namespace Xuji.Core;

public sealed partial class Store {
    public HashSet<(long Collection,long Aid)> ManualSeasonExclusions(long uid){
        using(var exists=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name='manual_season_removals'"))
            if(exists.ExecuteScalar()==null)return [];
        using var query=Cmd("SELECT season,aid FROM manual_season_removals WHERE uid=$0",uid);
        using var rows=query.ExecuteReader();
        HashSet<(long,long)> result=[];
        while(rows.Read())result.Add((rows.GetInt64(0),rows.GetInt64(1)));
        return result;
    }
    internal void RecordSeasonRemoval(long uid,ExistingDuplicate target,long keeper,long section,long member,bool verified)=>Atomic(()=>{
        NativeTable();
        Exec("""
            CREATE TABLE IF NOT EXISTS manual_season_removals(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,aid INTEGER NOT NULL,bvid TEXT NOT NULL,
                keeper INTEGER NOT NULL,section INTEGER NOT NULL,member INTEGER NOT NULL,verified INTEGER NOT NULL,
                updated TEXT NOT NULL,PRIMARY KEY(uid,season,aid))
            """);
        var now=DateTimeOffset.UtcNow.ToString("O");
        using(var c=Cmd(verified?"""
            UPDATE manual_season_removals SET verified=1,updated=$7
            WHERE uid=$0 AND season=$1 AND aid=$2 AND bvid=$3 AND keeper=$4 AND section=$5 AND member=$6 AND verified=0
            """:"""
            INSERT OR IGNORE INTO manual_season_removals VALUES($0,$1,$2,$3,$4,$5,$6,0,$7)
            """,uid,target.Collection,target.Aid,target.Bvid,keeper,section,member,now))
            if(c.ExecuteNonQuery()!=1)throw new InvalidDataException("已有移出记录或回读与记录不符，禁止重复提交。");
        using(var check=Cmd("""
            SELECT 1 FROM native_posts WHERE uid=$0 AND aid=$1 AND
             (season<>$2 OR bvid<>$3 OR title<>$4 OR ep<>$5)
            """,uid,target.Aid,target.Collection,target.Bvid,target.Title,target.Episode))
            if(check.ExecuteScalar()!=null)throw new InvalidDataException("本机回执与选中稿件不一致。");
        var stage=verified?"已手动移出":"手动移出待核";
        Exec("""
            UPDATE native_posts SET stage=$0,updated=$1
            WHERE uid=$2 AND season=$3 AND aid=$4 AND bvid=$5 AND title=$6 AND ep=$7
            """,stage,now,uid,target.Collection,target.Aid,target.Bvid,target.Title,target.Episode);
        Event("MANUAL_SEASON_REMOVAL",$"{uid} · {target.Collection} · av{target.Aid} · {stage}");
        return true;
    });
}
