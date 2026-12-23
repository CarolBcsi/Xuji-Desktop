# src/Xuji.Core/SourceCover.cs

- Store · class · L6-L142 — public sealed partial class Store
- CoverOrigin · class · L7-L7 — sealed record CoverOrigin(RenderJob Job,IntakeJob Intake,string Proof,string OutputHash,string Encoder,string Probe);
- CoverLocalPath · method · L9-L18 — static void CoverLocalPath(string path)
- ReadCoverOrigin · method · L20-L46 — CoverOrigin ReadCoverOrigin(long renderId,int season,int episode)
- PrepareSeasonCover · method · L48-L66 — public async Task<(string Path,SeasonRepairMedia Media)> PrepareSeasonCover(long renderId,int season,int episode,CancellationToken token=default)
- CreateSourceCover · method · L67-L141 — public async Task<string> CreateSourceCover(long renderId,int season,int episode,CancellationToken token=default)
