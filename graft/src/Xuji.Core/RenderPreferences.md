# src/Xuji.Core/RenderPreferences.cs

- RenderSpeed · enum · L3-L3 — public enum RenderSpeed { Balanced=0, Fast=1, Quality=2 }
- RenderPreferences · class · L5-L15 — public sealed record RenderPreferences(bool PreferCopy=true,int Factor=26)
- Default · variable · L7-L7 — public static RenderPreferences Default {get;}=new(){Route=RenderRoute.Nvenc};
- Timeline · variable · L8-L9 — [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
- Route · variable · L10-L11 — [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
- Speed · variable · L13-L14 — [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
- Store · class · L17-L134 — public sealed partial class Store
- InitRenderPreferences · method · L18-L52 — void InitRenderPreferences()
- ValidatePreferences · method · L54-L62 — static RenderPreferences ValidatePreferences(RenderPreferences value)
- ReadRenderPreferences · method · L64-L89 — RenderPreferences ReadRenderPreferences(long? jobId)
- GetRenderPreferences · method · L90-L90 — public RenderPreferences GetRenderPreferences()=>ReadRenderPreferences(null);
- SetRenderPreferences · method · L92-L108 — public void SetRenderPreferences(RenderPreferences value)
- FreezeRenderPreferences · method · L111-L128 — internal void FreezeRenderPreferences(long jobId,RenderPreferences value)
- PreferencesForRender · method · L130-L133 — public RenderPreferences PreferencesForRender(long jobId)
