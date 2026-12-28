using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A revision pins one work and one offset. Two releases of the same work
    // often update at different times, so the preferred line can vary by episode.
    Dictionary<int,string> EpisodeLines(string revision){
        var result=new Dictionary<int,string>();
        if(revision==""||!MigrationTable("online_episode_line"))return result;
        using var cmd=Cmd("SELECT episode,line FROM online_episode_line WHERE revision=$0",revision);
        using var rows=cmd.ExecuteReader();
        while(rows.Read())result.Add(rows.GetInt32(0),rows.GetString(1));
        return result;
    }
    void SaveEpisodeLines(string revision,string anchor,Dictionary<int,string> chosen){
        if(chosen.Values.All(line=>line==anchor)&&!MigrationTable("online_episode_line"))return;
        Exec("""
            CREATE TABLE IF NOT EXISTS online_episode_line(
              revision TEXT NOT NULL,episode INTEGER NOT NULL,line TEXT NOT NULL,
              PRIMARY KEY(revision,episode))
            """);
        Exec("DELETE FROM online_episode_line WHERE revision=$0",revision);
        foreach(var (ep,line) in chosen)
            if(line!=anchor)Exec("INSERT INTO online_episode_line VALUES($0,$1,$2)",revision,ep,line);
    }
    Dictionary<int,string> PinnedEpisodeLines(SourceCandidate hit,string revision){
        var pinned=new Dictionary<int,string>();
        if(revision=="")return pinned;
        if(MigrationTable("shelf_receipt")){
            using var cmd=Cmd("SELECT route FROM shelf_receipt WHERE instr(route,$0)>0",revision);
            using var rows=cmd.ExecuteReader();
            while(rows.Read())
                if(JsonSerializer.Deserialize<SourceRoute>(rows.GetString(0)) is {} r&&r.Revision==revision)
                    pinned[r.Episode]=r.Line;
        }
        if(MigrationTable("watch_play")){
            using var cmd=Cmd("SELECT receipt FROM watch_play WHERE show=$0 AND season=$1",hit.Show,hit.Season);
            using var rows=cmd.ExecuteReader();
            while(rows.Read())
                if(JsonSerializer.Deserialize<WatchReceipt>(rows.GetString(0)) is {} w&&w.Route.Revision==revision)
                    pinned[w.Route.Episode]=w.Route.Line;
        }
        return pinned;
    }
    // Episodes already handed to the media queue retain the route they were
    // received on. Only the not-yet-received episodes follow a better release.
    (FeedReport Report,Dictionary<int,string> Lines) SelectOnlineEpisodes(SourceCandidate hit,EpisodePack pack,
        string anchor,int offset,string revision,EditionRule rule){
        var candidates=PlaybackLineBlocklist.Filter(pack).Lines
            .Select(line=>(Line:line,Mark:PlaybackMark(hit,line.Name)))
            .Where(x=>CanStageLine(hit.Source,x.Mark)&&rule.Accepts(x.Mark))
            .OrderBy(x=>InspectionRank(x.Mark)).ThenByDescending(x=>x.Line.Name==anchor)
            .ThenByDescending(x=>x.Line.Episodes.Length).ToArray();
        var pinned=PinnedEpisodeLines(hit,revision);
        var chosen=new Dictionary<int,string>();
        var entries=new Dictionary<int,FeedEntry>();
        foreach(var name in candidates.Select(x=>x.Line.Name).Append(anchor).Distinct()){
            if(!pack.Lines.Any(x=>x.Name==name))continue;
            var report=pack.Select(hit,name,offset);
            foreach(var entry in report.Entries){
                int ep=entry.Episode;
                if(pinned.TryGetValue(ep,out var prior)&&prior!=name)continue;
                if(chosen.TryAdd(ep,name))entries.Add(ep,entry);
            }
        }
        if(entries.Count==0)throw new InvalidDataException("没有可核实的已选分集。");
        var detail=string.Join("、",chosen.Values.GroupBy(x=>x).Select(g=>$"{g.Key} {g.Count()} 集"));
        return (new("ok",$"{detail}，偏移 {offset}。仅观察，不含媒体附件。",hit.Title,0,
            entries.Values.OrderBy(e=>e.Episode).ToArray()),chosen);
    }
}
