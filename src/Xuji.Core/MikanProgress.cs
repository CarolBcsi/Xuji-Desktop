using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal const string MikanId="Mikan";
    internal const string MikanName="蜜柑计划";
    void InitMikanCatalog(){
        Exec("""
            CREATE TABLE IF NOT EXISTS mikan_observation(
                show TEXT NOT NULL,season INTEGER NOT NULL,subject INTEGER NOT NULL,title TEXT NOT NULL,
                site_id INTEGER NOT NULL DEFAULT 0,episodes TEXT NOT NULL DEFAULT '[]',
                observed INTEGER NOT NULL DEFAULT 0,due INTEGER NOT NULL DEFAULT 0,failures INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY(show,season,subject));
            """);
        Exec("""
            INSERT OR IGNORE INTO source_list(id,name,family,rank,enabled,profile)
            SELECT $0,$1,'Animeko',COALESCE(MAX(rank),0)+1,1,'' FROM source_list
            """,MikanId,MikanName);
    }
    internal sealed record CatalogTarget(ShowRow Show,int Subject,int Season,int Previous,bool NeedTitle,bool NeedMikan);
    bool MikanEnabled(){
        using var test=Cmd("SELECT 1 FROM source_list WHERE id=$0 AND family='Animeko' AND enabled=1",MikanId);
        return test.ExecuteScalar()!=null;
    }
    internal CatalogTarget[] CatalogTargets(DateTimeOffset now){
        InitShelf();
        var schedule=BangumiEntries().ToDictionary(x=>x.Id);
        var ids=BoundSubjects();
        var targets=new List<CatalogTarget>();
        var enabled=MikanEnabled();
        var watch=WatchStatuses().ToDictionary(x=>(x.Show,x.Subject,x.Season));
        foreach(var row in Shows().Where(s=>s.Tracking&&!IsOfflineSample(s))){
            if(!ids.TryGetValue(row.Id,out int subject)||!schedule.TryGetValue(subject,out var calendar))continue;
            int season=Ordinal(row,calendar);
            if(season<=0||!WatchAllowed(row,subject,season))continue;
            bool mikan=enabled&&PinnedSource(row.Id,season)=="";
            int prior=0;
            if(mikan){
                using var cmd=Cmd("""
                    SELECT site_id,due FROM mikan_observation WHERE show=$0 AND season=$1 AND subject=$2 AND title=$3
                    """,row.Id,season,subject,row.Site);
                using var r=cmd.ExecuteReader();
                if(r.Read()){
                    prior=r.GetInt32(0);
                    if(r.GetInt64(1)>now.ToUnixTimeSeconds())mikan=false;
                }
            }
            // The normal watch loop already requests episode metadata while
            // checking due titles. Fill the gaps left by long source backoffs.
            bool title=watch.TryGetValue((row.Id,subject,season),out var active)&&active.Due>now.AddMinutes(3)&&
                !active.Status.StartsWith("查询中",StringComparison.Ordinal)&&EpisodeMetadataDue(subject);
            if(title||mikan)targets.Add(new(row,subject,season,prior,title,mikan));
        }
        return targets.OrderByDescending(c=>c.NeedTitle).ThenBy(c=>c.Subject).ToArray();
    }
    bool CurrentCatalog(CatalogTarget x,long generation,bool mikan){
        if(Control()!=("simulation",generation)||Dispatch().Mode!=WorkMode.Prepare||
           Shows().SingleOrDefault(s=>s.Id==x.Show.Id)!=x.Show||!WatchAllowed(x.Show,x.Subject,x.Season)||
           Ordinal(x.Show,BangumiEntries().SingleOrDefault(e=>e.Id==x.Subject))!=x.Season)return false;
        return !mikan||MikanEnabled()&&PinnedSource(x.Show.Id,x.Season)=="";
    }
    internal bool SaveMikanCatalog(CatalogTarget x,long generation,MikanCatalog.Result? data,DateTimeOffset now)=>Atomic(()=>{
        if(!CurrentCatalog(x,generation,true)||!x.NeedMikan)return false;
        long at=now.ToUnixTimeSeconds();
        if(data is {SiteId:>0,Episodes.Length:>0 and <=2048}&&data.Episodes.All(n=>n is >0 and <=99999)&&
           data.Episodes.SequenceEqual(data.Episodes.Distinct().Order())){
            Exec("""
                INSERT OR REPLACE INTO mikan_observation(show,season,subject,title,site_id,episodes,observed,due,failures)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,0)
                """,x.Show.Id,x.Season,x.Subject,x.Show.Site,data.SiteId,JsonSerializer.Serialize(data.Episodes),at,at+21600);
            return true;
        }
        // Never refresh the observation timestamp on an error or a title miss.
        Exec("""
            INSERT INTO mikan_observation(show,season,subject,title,due,failures) VALUES($0,$1,$2,$3,$4,1)
            ON CONFLICT(show,season,subject) DO UPDATE SET
                site_id=CASE WHEN title<>excluded.title OR $5 THEN 0 ELSE site_id END,
                episodes=CASE WHEN title<>excluded.title THEN '[]' ELSE episodes END,
                observed=CASE WHEN title<>excluded.title THEN 0 ELSE observed END,
                title=excluded.title,due=excluded.due,failures=MIN(failures+1,1000)
            """,x.Show.Id,x.Season,x.Subject,x.Show.Site,at+(data==null?3600:21600),data?.SiteId==0?1:0);
        return false;
    });
    internal object MikanStatus(){
        InitShelf();
        using var cmd=Cmd("""
            SELECT COUNT(*),COALESCE(SUM(CASE WHEN observed>=$0 AND observed<=$1 THEN 1 ELSE 0 END),0),
               MAX(observed),MIN(due),COALESCE(SUM(CASE WHEN failures>0 THEN 1 ELSE 0 END),0)
            FROM mikan_observation
            """,DateTimeOffset.UtcNow.AddHours(-8).ToUnixTimeSeconds(),DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        using var r=cmd.ExecuteReader();
        r.Read();
        DateTimeOffset? Time(int col)=>r.IsDBNull(col)||r.GetInt64(col)<=0?null:DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(col));
        return new{metadataOnly=true,recorded=r.GetInt32(0),recent=r.GetInt32(1),lastObservation=Time(2),firstDue=Time(3),lastCheckMisses=r.GetInt32(4)};
    }
    // A public catalogue observation can contribute a number, never a playable
    // attachment, download grant, media route, or source binding.
    internal int[] ReadMikanCatalog(ShowRow row,int season,int subject,DateTimeOffset now){
        if(!row.Tracking||season<=0||subject<=0||!MigrationTable("mikan_observation")||
           !MigrationTable("source_list")||BangumiFor(row.Id)!=subject)return [];
        string pin=PinnedSource(row.Id,season);
        if(pin!=""&&pin!=MikanId)return [];
        using var cmd=Cmd("""
            SELECT o.episodes FROM mikan_observation o
            JOIN source_list p ON p.id=$0 AND p.family='Animeko' AND p.enabled=1
            WHERE o.show=$1 AND o.season=$2 AND o.subject=$3 AND o.title=$4 AND o.site_id>0
                AND o.observed BETWEEN $5 AND $6
            """,MikanId,row.Id,season,subject,row.Site,now.AddHours(-8).ToUnixTimeSeconds(),now.ToUnixTimeSeconds());
        if(cmd.ExecuteScalar() is not string {Length:>0 and <=32768} text)return [];
        try{
            var ids=JsonSerializer.Deserialize<int[]>(text);
            return ids is {Length:>0 and <=2048}&&ids.All(x=>x is >0 and <=99999)&&
                ids.SequenceEqual(ids.Distinct().Order())?ids:[];
        }catch(JsonException){return [];}
    }
}
