namespace Xuji.Core;

// One bounded observation on the existing worker heartbeat. Never materialise
// output paths, encoder settings or a queue of completed evidence in the UI.
internal sealed record WorkerRenderActivity(long Generation,long Completed,long Job,string Title,int Episode,DateTimeOffset At){
    internal string Label=>"后台出片 · "+(Title==""?$"任务 #{Job}":Title)+(Episode>0?$" · 第 {Episode} 话":"");
    internal bool CompletedSince(WorkerRenderActivity? previous)=>
        previous?.Generation==Generation?Completed>previous.Completed:Completed>0;
}
public sealed partial class Store {
    internal WorkerRenderActivity? ReadWorkerRenderActivity(long generation){
        if(generation<=0||!MigrationTable("render_jobs"))return null;
        bool intake=MigrationTable("local_intake");
        // Only include the current run. An abandoned running row from a prior
        // instance, and queued or unverified output, cannot advertise readiness.
        var episode=intake?"""
            (SELECT CASE WHEN count(*)=1 THEN max(i.episode) END FROM local_intake i
              WHERE i.render_id=j.id AND i.show_id=j.show_id AND i.state='ready')
            """:"NULL";
        using var cmd=Cmd($"""
            SELECT x.finished, j.id, s.site, {episode}
            FROM (SELECT count(*) AS finished FROM render_jobs
                  WHERE generation=$0 AND state='completed') x
            LEFT JOIN render_jobs j ON j.id=(SELECT id FROM render_jobs
                  WHERE generation=$0 AND state='running' ORDER BY id DESC LIMIT 1)
            LEFT JOIN shows s ON s.id=j.show_id
            """,generation);
        using var reader=cmd.ExecuteReader();
        if(!reader.Read())return null;
        var title=reader.IsDBNull(2)?"":reader.GetString(2);
        if(title.Length>240||title.Any(char.IsControl)||title.IndexOfAny(['\\','/'])>=0)title="";
        return new(generation,reader.GetInt64(0),reader.IsDBNull(1)?0:reader.GetInt64(1),title,
            reader.IsDBNull(3)?0:reader.GetInt32(3),DateTimeOffset.UtcNow);
    }
}
