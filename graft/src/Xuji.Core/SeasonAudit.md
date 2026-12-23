# src/Xuji.Core/SeasonAudit.cs

- SeasonAudit · class · L2-L7 — public sealed record SeasonAudit(long RenderId,string Show,int Season,int Phase,DateTimeOffset Due,
- Next · variable · L4-L4 — public string Next=>Due.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
- Last · variable · L5-L5 — public string Last=>Checked?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")??"—";
- Display · variable · L6-L6 — public string Display=>Checked is {} at&&DateTimeOffset.UtcNow-at>TimeSpan.FromMinutes(40)?"待刷新 · "+Status:Status;
- Store · class · L8-L97 — public sealed partial class Store
- InitSeasonAudits · method · L9-L17 — void InitSeasonAudits()=>Exec("""
- ScheduleSeason · method · L18-L26 — void ScheduleSeason(Delivery d,bool reset=true)
- BackfillSeasonAudits · method · L27-L31 — public void BackfillSeasonAudits()=>Atomic(()=>
- SeasonAudits · method · L32-L42 — public List<SeasonAudit> SeasonAudits()
- RequestSeasonAudit · method · L43-L51 — public void RequestSeasonAudit(long id)=>Atomic(()=>
- AuditNextSeason · method · L52-L96 — public bool AuditNextSeason(DateTimeOffset now,long? expectedGeneration=null)
