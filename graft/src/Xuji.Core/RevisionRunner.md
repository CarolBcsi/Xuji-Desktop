# src/Xuji.Core/RevisionRunner.cs

- RevisionPayload · class · L7-L7 — public sealed record RevisionPayload(string Parent,string Field,string Value,string Digest,string Version);
- RevisionFixture · class · L8-L19 — sealed class RevisionFixture(Store queue,RevisionRow job,string path,long generation):IOfflinePlatform
- Find · method · L10-L10 — public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken token)=>inner.Find(account,attempt,token);
- Submit · method · L11-L18 — public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken token)
- Store · class · L21-L123 — public sealed partial class Store
- Payload · method · L22-L22 — internal static RevisionPayload Payload(RevisionProof p)=>new(p.Target.Old.Attempt,p.Target.Field,p.Target.Field=="封面"?p.CoverDigest:p.Value,p.Digest,p.Version);
- SaveRevisionPayload · method · L23-L26 — internal void SaveRevisionPayload(string attempt,RevisionPayload payload)
- ReadRevisionPayload · method · L27-L31 — public RevisionPayload? ReadRevisionPayload(string attempt)
- RevisionAllowed · method · L32-L38 — bool RevisionAllowed(RevisionRow row,long generation)
- RevisionMaySend · method · L39-L43 — internal bool RevisionMaySend(RevisionRow row,long generation,string attempt)
- GuardRevisionIntent · method · L44-L49 — void GuardRevisionIntent(string account,string show,int season,int episode,string version,long generation)
- RevisionPlan · method · L50-L60 — IEnumerable<DispatchRow> RevisionPlan(DispatchSettings settings)
- RevisionState · method · L61-L67 — void RevisionState(RevisionRow item,string state,string note,SubmissionRow? receipt=null)=>Atomic(()=>
- ExactRevisionReceipt · method · L68-L74 — bool ExactRevisionReceipt(Store remote,SubmissionRow row)
- ExecuteRevision · method · L75-L122 — async Task ExecuteRevision(DispatchRow plan,long generation,CancellationToken token)
