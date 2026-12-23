# src/Xuji.Core/NativeTrafficEdit.cs

- NativeTrafficEdit · class · L5-L53 — internal sealed record NativeTrafficEdit(long Owner,long Aid,string Bvid,long Collection,int Episode,
- Monitoring · variable · L11-L11 — internal bool Monitoring=>Phase is Editing or Waiting or Held;
- Label · variable · L12-L19 — internal string Label=>Phase switch
- Matches · method · L20-L22 — internal bool Matches(NativeReview row)=>Owner>0&&Owner==row.Uid&&Aid==row.Aid&&Bvid==row.Bvid&&
- Normal · method · L23-L24 — internal static bool Normal(DirectoryVideo video)=>video.State==0&&
- Allowed · method · L25-L27 — internal static bool Allowed(DirectoryVideo v)=>NativeReview.TrafficAffected(v.State,v.Reason)&&
- Outcome · method · L29-L37 — internal NativeTrafficEdit Outcome(NativeEditOutcome outcome,DateTimeOffset now)
- Observe · method · L39-L52 — internal NativeTrafficEdit Observe(DirectoryVideo video,NativeArchiveReadback detail,DateTimeOffset captured,DateTimeOffset now)
