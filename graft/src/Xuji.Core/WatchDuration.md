# src/Xuji.Core/WatchDuration.cs

- Store · class · L3-L118 — public sealed partial class Store
- WatchOption · class · L5-L5 — sealed record WatchOption(SourceRoute Route,string Line,PlayMedia? Media=null,double? Seconds=null,DurationVerdict? Verdict=null,AniChLine? AniCh=null);
- DurationOrigin · method · L6-L6 — internal static string DurationOrigin(Uri media)=>media.GetLeftPart(UriPartial.Path);
- DurationSite · method · L9-L9 — internal static string DurationSite(SourceRoute route)=>UsesBangumiCatalog(route.Provider)?FlowId("次元城"):route.Source;
- WatchTarget · method · L10-L16 — PublicVodTarget WatchTarget(SourceRoute route,int subject)
- CompareWatchDurations · method · L17-L117 — async Task<WatchOption[]> CompareWatchDurations(IReadOnlyList<SourceRoute> routes,
