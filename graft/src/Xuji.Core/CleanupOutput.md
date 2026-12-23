# src/Xuji.Core/CleanupOutput.cs

- Store · class · L5-L208 — public sealed partial class Store
- FixtureFiles · class · L6-L6 — sealed record FixtureFiles(string Source,string Tail,string Output,string Held);
- FixturePaths · method · L8-L23 — FixtureFiles FixturePaths(string folder,string? newRoot=null)
- InitFixtureOutputs · method · L25-L32 — void InitFixtureOutputs()=>Exec("""
- GenerateFixtureOutput · method · L34-L65 — public async Task<long> GenerateFixtureOutput(string ffmpeg,string probe,CancellationToken token=default)
- LastFixtureMove · method · L67-L70 — long LastFixtureMove(long id)
- InspectFixture · method · L72-L102 — (RenderJob Job,FixtureFiles Files,CleanupItem Row) InspectFixture(long id)
- CheckFixtureProof · method · L104-L142 — string CheckFixtureProof(RenderJob job,Store platform,Delivery d,CollectionSnapshot snapshot,CollectionSnapshot? before)
- GeneratedOutputs · method · L144-L169 — public CleanupItem[] GeneratedOutputs()
- MoveGeneratedOutput · method · L171-L207 — public CleanupItem MoveGeneratedOutput(CleanupItem preview,bool restore)
