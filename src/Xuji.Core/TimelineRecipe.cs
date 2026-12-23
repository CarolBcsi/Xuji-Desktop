using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// These are explicit single-tail recipes. No duration target, looping or automatic escalation.
public enum TimelineRecipe { Short=0, Long=1, HistoryShort=2, HistoryExtended=3, HistoryMax=4 }

public static class TimelineRecipes {
    public static string Name(this TimelineRecipe value)=>value switch{
        TimelineRecipe.Short=>"常规短版",
        TimelineRecipe.Long=>"显式长版",
        TimelineRecipe.HistoryShort=>"历史补档短版",
        TimelineRecipe.HistoryExtended=>"历史补档较长",
        TimelineRecipe.HistoryMax=>"历史补档最长",
        _=>throw new InvalidDataException("出片配方未知，请重新选择。")
    };
    internal static string Version(this TimelineRecipe value)=>value switch{
        TimelineRecipe.Short=>Store.ShortRecipeVersion,
        TimelineRecipe.Long=>"long-avc-aac/v1",
        TimelineRecipe.HistoryShort=>"history-short-avc-aac/v1",
        TimelineRecipe.HistoryExtended=>"history-extended-avc-aac/v1",
        TimelineRecipe.HistoryMax=>"history-max-avc-aac/v1",
        _=>throw new InvalidDataException("出片配方版本无效。")
    };
    internal static string FileName(this TimelineRecipe value,string ordinary)=>value==TimelineRecipe.Short?ordinary:
        $"{Path.GetFileNameWithoutExtension(ordinary)} [{value.Name()}].mp4";
    internal static void CheckName(this TimelineRecipe value,string output){
        if(!Enum.IsDefined(value))throw new InvalidDataException("配方未知。");
        var reserved=Enum.GetValues<TimelineRecipe>().FirstOrDefault(x=>x!=TimelineRecipe.Short&&
            Path.GetFileName(output).EndsWith($" [{x.Name()}].mp4",StringComparison.OrdinalIgnoreCase));
        if(value!=reserved)throw new InvalidDataException("特殊时间线须使用对应配方的独立文件名。");
    }
}

public sealed partial class Store {
    // Old jobs absent from this table keep the original short timeline.
    void InitTimelines()=>Exec("""
        CREATE TABLE IF NOT EXISTS batch_timelines(
          render_id INTEGER PRIMARY KEY REFERENCES render_jobs(id),
          kind INTEGER NOT NULL CHECK(kind BETWEEN 0 AND 4),
          version TEXT NOT NULL, stamp TEXT NOT NULL);
        """);
    static string TimelineStamp(RenderJob job,RenderPreferences prefs,ShortBatchInfo info)=>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
            recipe=prefs.Timeline.Version()+(prefs.Route==RenderRoute.Standard?"":"/"+prefs.Route),prefs.PreferCopy,prefs.Factor,
            job.Show,info.Series,info.Season,info.Episode,job.SourceHash,job.TailHash,job.Source,job.Tail,
            job.Output,job.Ffmpeg,job.Ffprobe
        })));
    void SaveTimeline(RenderJob job,RenderPreferences prefs,ShortBatchInfo info){
        var id=job.Id;
        prefs.Timeline.CheckName(job.Output);
        Exec("INSERT INTO batch_timelines VALUES($0,$1,$2,$3)",id,(int)prefs.Timeline,
            prefs.Timeline.Version(),TimelineStamp(job,prefs,info));
    }
    public string? BatchFingerprint(long id){
        if(!MigrationTable("batch_timelines"))return null;
        using var c=Cmd("SELECT stamp FROM batch_timelines WHERE render_id=$0",id);
        return c.ExecuteScalar() as string;
    }
    TimelineRecipe BatchTimeline(long id){
        if(!MigrationTable("batch_timelines"))return TimelineRecipe.Short;
        using var c=Cmd("SELECT kind,version FROM batch_timelines WHERE render_id=$0",id);
        using var r=c.ExecuteReader();
        if(!r.Read())return TimelineRecipe.Short;
        var kind=(TimelineRecipe)r.GetInt32(0);
        if(kind.Version()!=r.GetString(1))throw new InvalidDataException("配方版本变化，请核实原任务。");
        return kind;
    }
    string? TimelineHold(RenderJob job){
        try{
            var stamp=BatchFingerprint(job.Id);
            if(stamp==null){
                TimelineRecipe.Short.CheckName(job.Output);
                return null;
            }
            var prefs=PreferencesForRender(job.Id);
            prefs.Timeline.CheckName(job.Output);
            if(ShortBatchItem(job.Id) is not {} item||TimelineStamp(job,prefs,item)!=stamp)
                return "时间线、来源或冻结配方变化，待核实";
            return null;
        }catch(InvalidDataException e){return e.Message;}
    }
}
