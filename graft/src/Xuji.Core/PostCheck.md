# src/Xuji.Core/PostCheck.cs

- PostDraft · class · L4-L5 — public sealed record PostDraft(long RenderId,int Season,int Episode,string Title,string Category,string Description,
- PostFinding · class · L6-L6 — public sealed record PostFinding(string Field,string Status,string Reason);
- Store · class · L7-L78 — public sealed partial class Store
- CheckEpisodeDescription · method · L8-L13 — internal static PostFinding CheckEpisodeDescription(string? value)
- CheckPost · method · L15-L77 — public async Task<IReadOnlyList<PostFinding>> CheckPost(PostDraft d,CancellationToken token=default)
