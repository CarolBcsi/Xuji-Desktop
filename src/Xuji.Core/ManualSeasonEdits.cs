namespace Xuji.Core;

internal enum ManualSeasonAction { Add, Dissolve, Release }
internal sealed record ManualSeasonEdit(long Uid,long Collection,string Title,long Aid,string Bvid,long Section,bool Verified,string Stamp){
    public string Label=>Aid!=0?$"加入待核 · {Title} · {Collection} · 小节 {Section} · {Bvid}":
        $"{(Verified?"已手动解散":"解散待核")} · {Title} · {Collection} · 暂停自动恢复";
}
internal sealed record ManualSection(long Id,string Title,int Count){
    public string Label=>$"{Title} · 小节 {Id} · 共 {Count} 条";
}
internal sealed record ManualSeasonPrompt(ManualSeasonAction Action,string Text,ManualSection[] Sections);

public sealed partial class Store {
    internal ManualSeasonEdit[] ManualSeasonEdits(long uid){
        if(!MigrationTable("manual_season_edits"))return [];
        using var query=Cmd("SELECT season,title,aid,bvid,section,verified,stamp FROM manual_season_edits WHERE uid=$0 ORDER BY stamp DESC",uid);
        using var rows=query.ExecuteReader();
        var result=new List<ManualSeasonEdit>();
        while(rows.Read())result.Add(new(uid,rows.GetInt64(0),rows.GetString(1),rows.GetInt64(2),
            rows.GetString(3),rows.GetInt64(4),rows.GetBoolean(5),rows.GetString(6)));
        return result.ToArray();
    }

    // A pending dissolution blocks restoration even if the client stops before the reply.
    internal void ReserveManualEdit(ManualSeasonEdit edit)=>Atomic(()=>{
        Exec("""
          CREATE TABLE IF NOT EXISTS manual_season_edits(
            uid INTEGER NOT NULL,season INTEGER NOT NULL,title TEXT NOT NULL,aid INTEGER NOT NULL,
            bvid TEXT NOT NULL,section INTEGER NOT NULL,verified INTEGER NOT NULL,stamp TEXT NOT NULL,PRIMARY KEY(uid,season))
          """);
        using var insert=Cmd("INSERT OR IGNORE INTO manual_season_edits VALUES($0,$1,$2,$3,$4,$5,0,$6)",
            edit.Uid,edit.Collection,edit.Title,edit.Aid,edit.Bvid,edit.Section,edit.Stamp);
        if(insert.ExecuteNonQuery()!=1)throw new InvalidDataException("合集已有待核操作，请先同步并核对，未重复提交。");
        Event("MANUAL_SEASON_PENDING",edit.Label);
        return true;
    });

    internal void CompleteManualEdit(ManualSeasonEdit edit,bool release,bool added=false)=>Atomic(()=>{
        if(!ManualSeasonEdits(edit.Uid).Contains(edit))throw new InvalidDataException("手动操作记录已变化，请重新核对。");
        if(!release&&edit.Aid==0){
            Exec("UPDATE manual_season_edits SET verified=1 WHERE uid=$0 AND season=$1",edit.Uid,edit.Collection);
        }else{
            Exec("DELETE FROM manual_season_edits WHERE uid=$0 AND season=$1",edit.Uid,edit.Collection);
        }
        if(added&&edit.Aid>0&&MigrationTable("manual_season_removals")){
            Exec("DELETE FROM manual_season_removals WHERE uid=$0 AND season=$1 AND aid=$2 AND bvid=$3",
                edit.Uid,edit.Collection,edit.Aid,edit.Bvid);
            if(MigrationTable("native_posts"))
                Exec("UPDATE native_posts SET stage='已手动加入',updated=$0 WHERE uid=$1 AND season=$2 AND aid=$3 AND bvid=$4 AND stage IN ('已手动移出','手动移出待核')",
                    DateTimeOffset.UtcNow.ToString("O"),edit.Uid,edit.Collection,edit.Aid,edit.Bvid);
        }
        Event(release?"MANUAL_SEASON_RELEASE":added?"MANUAL_SEASON_ADDED":"MANUAL_SEASON_DISSOLVED",
            $"{edit.Uid} · {edit.Collection} · {edit.Bvid}");
        return true;
    });
}
