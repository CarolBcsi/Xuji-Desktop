# src/Xuji.Core/TimelineRecipe.cs

- TimelineRecipe · enum · L7-L7 — public enum TimelineRecipe { Short=0, Long=1, HistoryShort=2, HistoryExtended=3, HistoryMax=4 }
- TimelineRecipes · class · L9-L34 — public static class TimelineRecipes
- Name · method · L10-L17 — public static string Name(this TimelineRecipe value)=>value switch
- Version · method · L18-L25 — internal static string Version(this TimelineRecipe value)=>value switch
- FileName · method · L26-L27 — internal static string FileName(this TimelineRecipe value,string ordinary)=>value==TimelineRecipe.Short?ordinary:
- CheckName · method · L28-L33 — internal static void CheckName(this TimelineRecipe value,string output)
- Store · class · L36-L84 — public sealed partial class Store
- InitTimelines · method · L38-L43 — void InitTimelines()=>Exec("""
- TimelineStamp · method · L44-L49 — static string TimelineStamp(RenderJob job,RenderPreferences prefs,ShortBatchInfo info)=>
- SaveTimeline · method · L50-L55 — void SaveTimeline(RenderJob job,RenderPreferences prefs,ShortBatchInfo info)
- BatchFingerprint · method · L56-L60 — public string? BatchFingerprint(long id)
- BatchTimeline · method · L61-L69 — TimelineRecipe BatchTimeline(long id)
- TimelineHold · method · L70-L83 — string? TimelineHold(RenderJob job)
