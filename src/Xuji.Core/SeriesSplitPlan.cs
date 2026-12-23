using System.Globalization;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Snapshot the current backlog, never a blanket instruction for future episodes.
    internal void SaveSeriesSplit(long uid,long collection,string show,int subject,EpisodeSplit? split,IEnumerable<int> episodes){
        split?.Validate();
        if(split==null&&!MigrationTable("native_series_split"))return;
        Exec("""
            CREATE TABLE IF NOT EXISTS native_series_split(
                uid INTEGER NOT NULL,season INTEGER NOT NULL,show_id TEXT NOT NULL,
                subject INTEGER NOT NULL,ep INTEGER NOT NULL,recipe TEXT NOT NULL,
                PRIMARY KEY(uid,season,ep))
            """);
        Exec("DELETE FROM native_series_split WHERE uid=$0 AND season=$1",uid,collection);
        if(split==null)return;
        string recipe=JsonSerializer.Serialize(split);
        foreach(var ep in episodes.Distinct().Where(n=>n>0))
            Exec("INSERT INTO native_series_split VALUES($0,$1,$2,$3,$4,$5)",uid,collection,show,subject,ep,recipe);
    }
    internal EpisodeSplit? SeriesSplitFor(long uid,CreatorQueueItem item){
        if(uid<=0||item.Fresh is not {} proof||item.Revision!=null||item.Episode<=0||
           !long.TryParse(item.Collection,out var collection)||!MigrationTable("native_series_split"))return null;
        using var query=Cmd("""
            SELECT recipe FROM native_series_split
            WHERE uid=$0 AND season=$1 AND show_id=$2 AND subject=$3 AND ep=$4
            """,uid,collection,proof.ShowId,proof.Subject,item.Episode);
        if(query.ExecuteScalar() is not string saved)return null;
        var split=JsonSerializer.Deserialize<EpisodeSplit>(saved)??throw new InvalidDataException("分 P 设置不完整，请重新核对。");
        split.Validate();
        return split;
    }

    int[] UnpostedEpisodes(NativeSeriesHold hold,CreatorDirectory directory,NativePost[] posts,int ordinal,CancellationToken ct){
        var episodes=Intakes().Where(j=>j.Show==hold.Show&&j.Season==ordinal).Select(j=>j.Episode).ToHashSet();
        if(MediaLibraryPaths.Enabled){
            var files=LocalEpisodeIndex.Read(MediaLibraryPaths.Read().Download,Shows(),ct);
            episodes.UnionWith(files.Where(f=>f.Show==hold.Show).Select(f=>f.Episode));
        }
        var today=DateOnly.FromDateTime(DateTime.UtcNow.AddHours(9));
        if(Proof(hold.Show) is {} proof&&proof.Season==ordinal&&proof.Subject==hold.Subject&&proof.Title==hold.Title)
            episodes.UnionWith(proof.Air.Where(a=>DateOnly.TryParseExact(a.Airdate,"yyyy-MM-dd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var date)&&date<=today).Select(a=>a.Episode));
        episodes.ExceptWith(posts.Where(p=>p.Collection==hold.Collection).Select(p=>p.Episode));
        episodes.ExceptWith(PartCoverage(hold.Uid).Where(p=>p.Collection==hold.Collection).Select(p=>p.Episode));
        var members=directory.Seasons.Single(s=>s.Id==hold.Collection).Members.ToHashSet();
        episodes.ExceptWith(directory.Videos.Where(v=>members.Contains(v.Aid)).Select(v=>ExistingOrder.Episode(v.Title)));
        var rule=ReceptionRule(hold.Show,ordinal);
        return episodes.Where(ep=>ep>0&&rule.Includes(ep)&&!IsReviewBlocked(hold.Show,ordinal,ep)).Order().ToArray();
    }
}
