# src/Xuji.Core/NativeChangedSource.cs

- Store · class · L5-L161 — public sealed partial class Store
- SourceAnchor · class · L8-L9 — sealed record SourceAnchor(string File,string Original,string Prior,string Output,string OutputHash,
- ResolveChangedSource · method · L11-L96 — SourceAnchor ResolveChangedSource(NativeReview row,bool resumed,CancellationToken ct,out HashSet<string> used)
- ChangedEpisodeSourceAsync · method · L98-L115 — internal async Task<(string File,string Digest,bool Changed)> ChangedEpisodeSourceAsync(NativeReview row,CancellationToken ct)
- RestartMedia · method · L117-L120 — ReviewMediaSource RestartMedia(NativeReview row,CancellationToken ct)
- VerifyRestartAsync · method · L121-L127 — async Task<bool> VerifyRestartAsync(NativeReview row,ReviewMediaSource media,string encoder,CancellationToken ct)
- CheckReplacementBytes · method · L128-L160 — async Task<string> CheckReplacementBytes(SourceAnchor evidence,FileStream pin,string encoder,CancellationToken ct)
