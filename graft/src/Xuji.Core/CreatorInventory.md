# src/Xuji.Core/CreatorInventory.cs

- CreatorCandidate · class · L6-L6 — public sealed record CreatorCandidate(string Path,string Title,string Show,string Collection,int Episode,string Status,bool CanChoose);
- CreatorInventory · class · L8-L130 — public static class CreatorInventory
- Stem · method · L12-L12 — static string Stem(string title)=>InvalidChars.Replace(title.Trim(),"_");
- ScanMedia · method · L17-L55 — internal static CreatorCandidate[] ScanMedia(string folder,CancellationToken token)
- Scan · method · L57-L129 — public static CreatorCandidate[] Scan(string folder,CreatorTitleCatalog catalog,CancellationToken token=default)
