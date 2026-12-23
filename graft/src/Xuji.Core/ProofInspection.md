# src/Xuji.Core/ProofInspection.cs

- Store · class · L8-L226 — public sealed partial class Store
- ProofTarget · class · L9-L10 — sealed record ProofTarget(DeskRow Desk,Delivery? Delivery,TransferProgress? Transfer,
- ProofSnapshot · class · L11-L11 — sealed record ProofSnapshot(DeskReport Desk,ProofTarget[] Targets,string Stamp);
- ReportStamp · method · L12-L12 — static string ReportStamp(string snapshot,ProofSheet sheet)=>SweepHash(new{snapshot,sheet=sheet with{Stamp=""}});
- CaptureProof · method · L13-L45 — ProofSnapshot CaptureProof(string show,int season,int[] selection,CancellationToken token)
- ProofSummary · method · L46-L57 — static ProofRow ProofSummary(ProofTarget target)
- ReadDeliveryProof · method · L58-L64 — public ProofSheet ReadDeliveryProof(string show,int season,int[] episodes,CancellationToken token=default)
- MatchProofBlocks · method · L65-L79 — static async Task<bool> MatchProofBlocks(DeskClip output,ProofBlock[] blocks,CancellationToken token)
- CheckProofRow · method · L80-L187 — async Task<ProofRow> CheckProofRow(ProofSnapshot snapshot,int index,List<DeskClip> pins,
- VerifyDeliveryProof · method · L189-L190 — public Task<ProofSheet> VerifyDeliveryProof(ProofSheet preview,IProgress<ProofProgress>? progress=null,CancellationToken token=default)=>
- ExportDeliveryProof · method · L191-L194 — public async Task ExportDeliveryProof(string path,ProofSheet verified,IProgress<ProofProgress>? progress=null,CancellationToken token=default)
- InspectProof · method · L195-L225 — async Task<ProofSheet> InspectProof(ProofSheet preview,string? export,IProgress<ProofProgress>? progress,CancellationToken token)
