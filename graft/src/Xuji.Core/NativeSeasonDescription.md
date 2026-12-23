# src/Xuji.Core/NativeSeasonDescription.cs

- NativeCreator · class · L5-L117 — public sealed partial class NativeCreator
- SeasonDescriptionProgress · variable · L9-L9 — internal Action<string>? SeasonDescriptionProgress {get;set;}
- DescriptionState · class · L10-L10 — sealed class DescriptionState(string name,long state):Exception($"{name}状态 state={state}");
- DescriptionSection · class · L11-L11 — sealed record DescriptionSection(long Id,long Order,string Title,long? Type,int Count);
- DescriptionSnapshot · class · L12-L13 — sealed record DescriptionSnapshot(NativeSeasonInfo Info,string Cover,long End,long? Tid,
- ReadDescription · method · L15-L60 — async Task<DescriptionSnapshot> ReadDescription(long id,NativeIdentity owner,string title,CancellationToken ct)
- UpdateSeasonDescriptionAsync · method · L62-L116 — internal async Task<NativeSeasonInfo> UpdateSeasonDescriptionAsync(long id,string expectedTitle,
