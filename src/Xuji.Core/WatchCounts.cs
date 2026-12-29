using System.Text.Json;

namespace Xuji.Core;

public sealed record WatchCount(int Episodes,int Latest,int Attachments,int Received,int Rendered,int Gaps){
    internal int SeasonOrdinal {get;init;}
    internal int? AiredLatest {get;init;}
    public int? UpdatedThrough {get;init;}
    public int? TotalEpisodes {get;init;}
    public bool TotalEstimated {get;init;}
    public int? SourceLatest {get;init;}
}

public sealed partial class Store {
    // Last observation, not an authorization or proof of a published video.
    // Key every set by season AND episode. A source change must not count the same episode twice.
    sealed class WatchTotals {
        public readonly HashSet<(int Season,int Episode)> Seen=[],Files=[],Ready=[],Done=[],Missing=[];
        public EpisodeCoverage? Coverage;
        public int SeasonOrdinal;
        public WatchCount Summary()=>new(Seen.Count,Seen.Select(x=>x.Episode).DefaultIfEmpty().Max(),
            Files.Count,Ready.Count,Done.Count,Missing.Count(ep=>!Ready.Contains(ep))){
            UpdatedThrough=Coverage?.UpdatedThrough,TotalEpisodes=Coverage?.TotalEpisodes,SourceLatest=Coverage?.SourceLatest,
            SeasonOrdinal=SeasonOrdinal,AiredLatest=Coverage is {Aired.Length:>0}?Coverage.Aired[^1]:null,
            TotalEstimated=Coverage?.TotalEstimated==true
        };
    }

    public Dictionary<string,WatchCount> WatchCounts(){
        var totals=new Dictionary<string,WatchTotals>(StringComparer.Ordinal);
        ReadHome(()=>{
            var owners=Shows();
            foreach(var row in owners)totals.Add(row.Id,new());
            if(MigrationTable("bangumi_binding")&&MigrationTable("bangumi_calendar")){
                var tables=ReadProgressTables();
                var subjects=BoundSubjects();
                var flags=MigrationTable("library_flags")?LibraryFlags():[];
                var entries=BangumiEntries().ToDictionary(e=>e.Id);
                var now=DateTimeOffset.UtcNow;
                foreach(var row in owners.Where(s=>s.Tracking&&!IsOfflineSample(s)&&!flags.GetValueOrDefault(s.Id).Removed)){
                    int subject=subjects.GetValueOrDefault(row.Id);
                    if(!entries.TryGetValue(subject,out var entry))continue;
                    TrackProof? proof;
                    try{proof=tables.Proof?Proof(row.Id):null;}
                    catch(JsonException){proof=null;}
                    int season=ReadWatchSeason(row,entry,tables.Catalog);
                    var count=totals[row.Id];
                    count.SeasonOrdinal=season;
                    count.Coverage=ReadBoundProgress(tables,row,season,subject,proof,now);
                    foreach(var n in count.Coverage.Available)count.Seen.Add((season,n));
                }
            }
            if(MigrationTable("source_page")&&MigrationTable("source_list")){
                var attachments=new HashSet<(string Provider,string Show,int Season,int Episode)>();
                if(MigrationTable("feed_observation")){
                    using var query=Cmd("SELECT source,show_id,season,episode FROM feed_observation WHERE mp4<>''");
                    using var reader=query.ExecuteReader();
                    while(reader.Read())attachments.Add((reader.GetString(0),reader.GetString(1),reader.GetInt32(2),reader.GetInt32(3)));
                }
                using var pages=Cmd("""
                    SELECT p.provider,p.show,p.season,p.episodes,p.revision
                    FROM source_page p JOIN source_list s ON s.id=p.provider
                    LEFT JOIN source_pin b ON b.show=p.show AND b.season=p.season
                    WHERE p.chosen<>'' AND p.revision<>'' AND s.enabled=1
                    AND (coalesce(b.provider,'')='' OR b.provider=p.provider)
                    """);
                using var r=pages.ExecuteReader();
                while(r.Read()){
                    var provider=r.GetString(0);var show=r.GetString(1);int season=r.GetInt32(2);
                    if(!totals.TryGetValue(show,out var t))continue;
                    // A mapped episode pack is observation-only. Never resurrect an older feed URL.
                    bool feed=!r.GetString(4).StartsWith("map:",StringComparison.Ordinal);
                    foreach(int ep in JsonSerializer.Deserialize<int[]>(r.GetString(3))??[]){
                        if(ep is <1 or >99999)continue;
                        t.Seen.Add((season,ep));
                        if(feed&&attachments.Contains((provider,show,season,ep)))t.Files.Add((season,ep));
                    }
                }
            }
            if(MigrationTable("discovery")){
                using var query=Cmd("SELECT id,season,trusted FROM discovery WHERE bound=1 AND trusted IS NOT NULL");
                using var reader=query.ExecuteReader();
                while(reader.Read()){
                    if(!totals.TryGetValue(reader.GetString(0),out var t))continue;
                    var detail=JsonSerializer.Deserialize<SiteDetail>(reader.GetString(2));
                    if(detail!=null&&detail.Season==reader.GetInt32(1)&&detail.Id==reader.GetString(0)&&ValidEpisodes(detail))
                        foreach(int ep in detail.Episodes)t.Seen.Add((detail.Season,ep));
                }
            }
            if(MigrationTable("watch_play")){
                using var query=Cmd("SELECT show,season,episode FROM watch_play");
                using var reader=query.ExecuteReader();
                while(reader.Read())
                    if(totals.TryGetValue(reader.GetString(0),out var t))
                        t.Ready.Add((reader.GetInt32(1),reader.GetInt32(2)));
            }
            if(MigrationTable("local_intake")){
                var rendered=MigrationTable("render_jobs");
                using var query=Cmd(rendered?"""
                    SELECT i.show_id,i.season,i.episode,r.id
                    FROM local_intake i LEFT JOIN render_jobs r
                    ON r.id=i.render_id AND r.state='completed' AND r.show_id=i.show_id
                      AND r.source=i.local_file AND r.output=i.output AND r.tail=i.tail
                      AND r.source_hash=i.digest AND r.tail_hash=i.tail_hash
                    WHERE i.state='ready'
                    """:"SELECT show_id,season,episode,NULL FROM local_intake WHERE state='ready'");
                using var reader=query.ExecuteReader();
                while(reader.Read()){
                    if(!totals.TryGetValue(reader.GetString(0),out var t))continue;
                    var key=(reader.GetInt32(1),reader.GetInt32(2));
                    t.Ready.Add(key);
                    if(!reader.IsDBNull(3))t.Done.Add(key);
                }
            }
            if(MigrationTable("discovery")&&MigrationTable("discovery_gap")){
                using var query=Cmd("""
                    SELECT g.id,g.season,g.episode FROM discovery_gap g
                    JOIN discovery d ON d.id=g.id AND d.site=g.site AND d.season=g.season
                    WHERE d.bound=1 AND g.kind='缺口'
                    """);
                using var reader=query.ExecuteReader();
                while(reader.Read())
                    if(totals.TryGetValue(reader.GetString(0),out var t))
                        t.Missing.Add((reader.GetInt32(1),reader.GetInt32(2)));
            }
        });
        return totals.ToDictionary(pair=>pair.Key,pair=>pair.Value.Summary(),StringComparer.Ordinal);
    }
}
