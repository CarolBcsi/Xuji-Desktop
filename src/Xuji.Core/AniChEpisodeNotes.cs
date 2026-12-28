using System.Text.Json;

namespace Xuji.Core;

internal sealed record AniChCatalogSummary(DateTimeOffset ObservedAt,int Works,int Available,
    int Upcoming,int Unavailable,int Ambiguous,int Extra,int ChineseDescriptions);

public sealed partial class Store {
    // Store one bounded metadata record per binding. No playback links, raw
    // provider payload, cookie, login name, token or translated text.
    void ClearAniChNotes(){
        if(MigrationTable("anich_episode_notes"))Exec("DELETE FROM anich_episode_notes");
        // A login change cannot shorten the site-wide request cooldown.
        if(MigrationTable("anich_latest_check"))Exec("UPDATE anich_latest_check SET observed=NULL,advanced=NULL");
    }

    internal static string CleanAniChOverview(string? value){
        if(value is not {Length:>0 and <=BangumiSynopsis.EpisodeLimit}||
           !ChineseMachineTranslation.Accepts(value)||value.Contains("//")||value.Contains("://"))return "";
        return BangumiSynopsis.ChineseEpisodeText(value);
    }
    internal static async Task<string> CachedAniChOverview(int subject,int episode,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(subject<=0||episode is <1 or >99999||!File.Exists(RuntimePaths.Database))return "";
        // A busy, missing or uninitialised optional cache must not consume the
        // entire upload budget. Never start a provider request in this path.
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(300));
        var token=timeout.Token;
        try{
            return await Task.Run(()=>{
                try{
                    using var db=new Store(RuntimePaths.Database);
                    token.ThrowIfCancellationRequested();
                    return db.AniChOverview(subject,episode,DateTimeOffset.UtcNow);
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or
                    InvalidDataException or ArgumentException or JsonException or Microsoft.Data.Sqlite.SqliteException){return "";}
            },token).WaitAsync(token).ConfigureAwait(false);
        }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return "";}
    }
    void RecordAniChNotes(SourceCandidate hit,AniChWatchWork work,int offset,CalendarEpisode[] air){
        if(work.Catalog is not {} catalog||work.ObservedAt is not {} at||
           !catalog.Numbers.SequenceEqual(work.Episodes)||BangumiFor(hit.Show) is not int subject||subject<=0||
           !MigrationTable("anich_account"))return;
        using(var check=Cmd("SELECT 1 FROM anich_account WHERE id=1"))
            if(check.ExecuteScalar()==null)return;
        var now=DateTimeOffset.UtcNow;
        if(at>now||now-at>TimeSpan.FromHours(8))return;
        var window=new EpisodeWindow(air,DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime));
        var allowed=catalog.Numbers.Where(n=>window.Allows(n+offset)).ToHashSet();
        var descriptions=new Dictionary<int,string>();
        foreach(var row in catalog.Rows.Reverse()){
            if(!allowed.Contains((int)row.Number)||row.Issue(at)!=""||row.HasResource!=true||
               CleanAniChOverview(row.Overview) is not {Length:>0} value)continue;
            descriptions[(int)row.Number]=value;
            if(descriptions.Count==96)break;
        }
        Exec("""
            CREATE TABLE IF NOT EXISTS anich_episode_notes(
              show_id TEXT NOT NULL,subject INTEGER NOT NULL,season INTEGER NOT NULL,work TEXT NOT NULL,
              observed INTEGER NOT NULL,shift INTEGER NOT NULL,available INTEGER NOT NULL,
              upcoming INTEGER NOT NULL,unavailable INTEGER NOT NULL,ambiguous INTEGER NOT NULL,extra INTEGER NOT NULL,
              chinese INTEGER NOT NULL,notes TEXT NOT NULL,PRIMARY KEY(show_id,season))
            """);
        Exec("DELETE FROM anich_episode_notes WHERE observed<$0 OR observed>$1",now.AddHours(-8).UtcTicks,now.UtcTicks);
        Exec("""
            INSERT OR REPLACE INTO anich_episode_notes VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
            """,hit.Show,subject,hit.Season,CatalogWorkKey(work.Link),at.UtcTicks,offset,allowed.Count,
            catalog.Upcoming+catalog.Numbers.Length-allowed.Count,catalog.Unavailable,catalog.Ambiguous,catalog.Extra,
            descriptions.Count,JsonSerializer.Serialize(descriptions));
    }

    internal AniChCatalogSummary? AniChCatalogStatus(){
        if(!MigrationTable("anich_episode_notes"))return null;
        var now=DateTimeOffset.UtcNow;
        using var q=Cmd("""
            SELECT MAX(n.observed),COUNT(*),SUM(n.available),SUM(n.upcoming),SUM(n.unavailable),
              SUM(n.ambiguous),SUM(n.extra),SUM(n.chinese)
            FROM anich_episode_notes n JOIN bangumi_binding b ON n.subject=b.subject AND n.show_id=b.show_id
            JOIN shows s ON n.show_id=s.id AND s.tracking=1
            WHERE n.observed BETWEEN $0 AND $1
            """,now.AddHours(-8).UtcTicks,now.UtcTicks);
        using var r=q.ExecuteReader();
        if(!r.Read()||r.IsDBNull(0))return null;
        return new(new DateTimeOffset(r.GetInt64(0),TimeSpan.Zero),r.GetInt32(1),r.GetInt32(2),r.GetInt32(3),
            r.GetInt32(4),r.GetInt32(5),r.GetInt32(6),r.GetInt32(7));
    }

    internal string AniChOverview(int subject,int episode,DateTimeOffset now){
        if(subject<=0||episode is <1 or >99999||!MigrationTable("anich_episode_notes"))return "";
        string show,work,body;int season,shift;long observed;
        using(var q=Cmd("""
            SELECT b.show_id,n.season,n.work,n.observed,n.shift,n.notes FROM bangumi_binding b
            LEFT JOIN anich_episode_notes n ON b.subject=n.subject AND b.show_id=n.show_id
            WHERE b.subject=$0 LIMIT 2
            """,subject))
        using(var r=q.ExecuteReader()){
            if(!r.Read()||r.IsDBNull(1))return "";
            show=r.GetString(0);season=r.GetInt32(1);work=r.GetString(2);observed=r.GetInt64(3);shift=r.GetInt32(4);
            body=r.GetString(5);
            if(r.Read()||body.Length is <=2 or >1300000||shift is < -10000 or >10000)return "";
        }
        var source=episode-shift;
        if(source is <1 or >99999||RecentAniChCatalog(show,season,now) is not {} current||
           CatalogWorkKey(current.Link)!=work||current.ObservedAt?.UtcTicks!=observed||!current.Episodes.Contains(source)||
           Proof(show) is not {} proof||proof.Subject!=subject||proof.Season!=season||
           !WatchEpisodeDue(proof.Air,episode,DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime))||
           SourceOptions(show,season).Count(route=>route.Source=="AniCh"&&route.Title==current.Title&&!route.Attachment&&
               route.Episode==episode&&route.Original==source&&ProofHasRoute(proof,route))!=1)return "";
        var notes=JsonSerializer.Deserialize<Dictionary<int,string>>(body,new JsonSerializerOptions{MaxDepth=2,AllowDuplicateProperties=false});
        return notes is {Count:<=96}?CleanAniChOverview(notes.GetValueOrDefault(source)):"";
    }
}
