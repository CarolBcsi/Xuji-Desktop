# src/Xuji.Core/NativeSeasonManagement.cs

- NativeCreator · class · L5-L192 — public sealed partial class NativeCreator
- ManualSeasonState · class · L6-L16 — sealed record ManualSeasonState(long[] Members,ManualSection[] Sections)
- SectionOf · method · L7-L15 — internal long? SectionOf(long aid)
- ReadManualSeason · method · L19-L53 — async Task<ManualSeasonState> ReadManualSeason(long id,long uid,string title,CancellationToken ct)
- CheckManualVideo · method · L55-L65 — async Task<long> CheckManualVideo(DirectoryVideo video,long uid,CancellationToken ct)
- ManageSeasonAsync · method · L68-L70 — internal Task<string> ManageSeasonAsync(string database,CreatorDirectory snapshot,long uid,long id,
- ManageSeasonInteractiveAsync · method · L71-L76 — internal async Task<string> ManageSeasonInteractiveAsync(string database,CreatorDirectory snapshot,long uid,long id,
- ManageSeasonCore · method · L77-L191 — async Task<string> ManageSeasonCore(string database,CreatorDirectory snapshot,long uid,long id,
