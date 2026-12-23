# src/Xuji.Core/LegacyLocalMedia.cs

- LegacyLocalMedia · class · L7-L70 — public sealed class LegacyLocalMedia
- Summary · variable · L15-L15 — public string Summary=>string.Join(" · ",notes);
- Render · method · L16-L18 — public string Render(LegacyReceipt item)=>item.RenderSuffix==null?"未记录旧成片":
- Find · method · L19-L23 — public string[] Find(int episode,string[] names)
- Scan · method · L25-L69 — public static LegacyLocalMedia Scan(string? root,CancellationToken token=default)
