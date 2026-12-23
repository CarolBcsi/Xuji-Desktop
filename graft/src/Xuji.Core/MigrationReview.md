# src/Xuji.Core/MigrationReview.cs

- MigrationReviewEvent · class · L5-L7 — public sealed record MigrationReviewEvent(long Id,string Key,string Evidence,bool Keep,string At)
- Action · variable · L6-L6 — public string Action=>Keep?"保留隔离":"撤回复核";
- MigrationReviewItem · class · L8-L13 — public sealed record MigrationReviewItem(string Key,string Kind,string Reason,string Source,string Detail,
- Reviewed · variable · L10-L10 — public bool Reviewed=>Events.LastOrDefault() is {Keep:true} last&&last.Evidence==Evidence&&Block=="";
- State · variable · L11-L11 — public string State=>Block!=""?"依据异常":Reviewed?"保留隔离":"待复核";
- LastAction · variable · L12-L12 — public string LastAction=>Events.Length==0?"—":Events[^1].Action;
- MigrationReviewBoard · class · L14-L23 — public sealed record MigrationReviewBoard(MigrationReviewItem[] Items,string Block)
- Confirmed · variable · L15-L15 — public int Confirmed=>Items.Count(x=>x.Reviewed);
- Pending · variable · L16-L16 — public int Pending=>Items.Count(x=>!x.Reviewed&&x.Block=="");
- Invalid · variable · L17-L17 — public int Invalid=>Items.Count(x=>x.Block!="");
- Filter · method · L18-L22 — public IEnumerable<MigrationReviewItem> Filter(string reason="",string kind="",string state="",string search="")
- Store · class · L27-L111 — public sealed partial class Store
- ReviewDigest · method · L28-L28 — static string ReviewDigest<T>(T value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
- ReviewReceiptsForMigration · method · L29-L39 — List<MigrationReviewEvent> ReviewReceiptsForMigration()
- ReadMigrationBoard · method · L40-L68 — MigrationReviewBoard ReadMigrationBoard(MigrationReport? report,CancellationToken token)
- ReviewTransaction · method · L72-L89 — MigrationReviewBoard ReviewTransaction(string? directory,CancellationToken token,Action<MigrationReviewBoard>? change)
- MigrationReviews · method · L90-L91 — public MigrationReviewBoard MigrationReviews(string? directory=null,CancellationToken token=default)=>
- SetMigrationReview · method · L93-L110 — public MigrationReviewBoard SetMigrationReview(string directory,string key,string fingerprint,bool keep,CancellationToken token=default)
