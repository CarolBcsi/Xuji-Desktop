# src/Xuji.Core/BatchManifest.cs

- BatchFile · class · L8-L8 — public sealed record BatchFile(string Source,int Episode,string Name,string Sha256,long Bytes);
- BatchManifest · class · L12-L93 — public sealed record BatchManifest(string Show,int Season,BatchFile[] Files)
- ValidateIdentity · method · L23-L27 — public static void ValidateIdentity(string show,int season,string source,int episode)
- CheckName · method · L29-L40 — static void CheckName(string name,string extension)
- Validated · method · L41-L58 — static BatchManifest Validated(BatchManifest value,CancellationToken token)
- Read · method · L59-L68 — public static BatchManifest Read(string file,CancellationToken token=default)
- SaveNew · method · L69-L92 — public static void SaveNew(string file,BatchManifest manifest)
