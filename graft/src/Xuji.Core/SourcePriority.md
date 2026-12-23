# src/Xuji.Core/SourcePriority.cs

- Store · class · L3-L95 — public sealed partial class Store
- PrimaryDownloadProvider · method · L5-L6 — static bool PrimaryDownloadProvider(SourceProvider p)=>p.Id=="FSDM"||
- UsePrimaryDownloads · method · L8-L8 — public bool UsePrimaryDownloads(IReadOnlyList<SourceProvider> displayed)=>ApplyDownloadPreset(displayed,false);
- UsePrimaryAndAniChDownloads · method · L9-L9 — public bool UsePrimaryAndAniChDownloads(IReadOnlyList<SourceProvider> displayed)=>ApplyDownloadPreset(displayed,true);
- ApplyDownloadPreset · method · L10-L37 — bool ApplyDownloadPreset(IReadOnlyList<SourceProvider> displayed,bool includeAniCh)=>Atomic(()=>
- AutomaticEdition · method · L38-L42 — internal static EditionMark AutomaticEdition(string source,EditionMark mark)
- AutomaticEligible · method · L43-L43 — internal static bool AutomaticEligible(EditionMark mark)=>!mark.Extra&&mark.Language=="简中";
- AllowedMediaHost · method · L44-L54 — internal bool AllowedMediaHost(string source,Uri media)
- LegacyFactoryOrder · method · L60-L69 — bool LegacyFactoryOrder(SourceProvider[] rows)
- Preferred · method · L70-L71 — static SourceProvider[] Preferred(SourceProvider[] rows)=>rows
- SourceProviders · method · L75-L78 — public SourceProvider[] SourceProviders()
- MigrateSourcePriority · method · L79-L82 — public bool MigrateSourcePriority()
- ApplyPreferredSourceOrder · method · L83-L83 — public bool ApplyPreferredSourceOrder()=>SavePreferredOrder(false);
- SavePreferredOrder · method · L84-L94 — bool SavePreferredOrder(bool automatic)=>Atomic(()=>
