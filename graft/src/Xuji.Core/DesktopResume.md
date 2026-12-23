# src/Xuji.Core/DesktopResume.cs

- ResumeItem · class · L8-L8 — public sealed record ResumeItem(string Kind,string Id,string Label,string Key,string State,string Receipt="");
- ResumeDiff · class · L9-L9 — public sealed record ResumeDiff(string Kind,string Id,string Label,string Before,string Now,string Change);
- ResumeView · class · L10-L13 — public sealed record ResumeView(long Generation,long Revision,int Pid,string Session,string Status,bool CanRecord,bool SameWorker,
- Warnings · variable · L12-L12 — public int Warnings=>Rows.Count(x=>x.Change=="需复核");
- Store · class · L14-L151 — public sealed partial class Store
- ResumePoint · class · L15-L15 — sealed record ResumePoint(long Time,long Generation,int Pid,long Started,string Build,long Event,string Anchor,ResumeItem[] Rows);
- ResumeHash · method · L16-L16 — static string ResumeHash<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
- ReadPoint · method · L17-L26 — (long Revision,ResumePoint? Point) ReadPoint()
- EventAnchor · method · L27-L32 — string EventAnchor(long id)
- ResumeRows · method · L33-L81 — ResumeItem[] ResumeRows()
- CompareResume · method · L82-L93 — internal static ResumeDiff[] CompareResume(ResumeItem[] previous,ResumeItem[] current,bool baseline)
- DesktopResume · method · L95-L99 — public ResumeView DesktopResume(string worker)
- BuildResume · method · L100-L140 — (ResumeView View,ResumePoint Current) BuildResume(string worker)
- RecordDesktopResume · method · L141-L150 — public void RecordDesktopResume(string worker,ResumeView shown)=>Atomic(()=>
