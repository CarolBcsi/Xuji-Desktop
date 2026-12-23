# src/Xuji.Core/ContinuityHandoff.cs

- ContinuitySampler · class · L8-L25 — public static class ContinuitySampler
- Run · method · L9-L24 — public static async Task Run(string database,CancellationToken token)
- HandoffEntry · class · L27-L28 — public sealed record HandoffEntry(long Id,long At,long Revision,long FromEvent,long ThroughEvent,long FromSample,long ThroughSample,
- Store · class · L30-L124 — public sealed partial class Store
- InitHandoff · method · L31-L39 — void InitHandoff()
- HandoffHistory · method · L41-L49 — public IReadOnlyList<HandoffEntry> HandoffHistory(long before=long.MaxValue,int size=100)
- HandoffDigest · method · L51-L52 — static string HandoffDigest(ContinuityPage page)=>Convert.ToHexString(SHA256.HashData(
- ContinuityHandoff · method · L54-L79 — public ContinuityPage ContinuityHandoff(int size=150)
- HandoffEvents · method · L80-L86 — List<EventRow> HandoffEvents(long after,long through,int size)
- HandoffSamples · method · L87-L93 — List<ContinuitySample> HandoffSamples(long after,long through,int size)
- ConfirmContinuityPage · method · L94-L123 — public void ConfirmContinuityPage(ContinuityPage page)
