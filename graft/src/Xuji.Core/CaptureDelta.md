# src/Xuji.Core/CaptureDelta.cs

- CaptureDelta · class · L2-L5 — public sealed record CaptureDelta(string SiteId,int Season,int Episode,long Aid,string Bvid,string Kind,bool Manual)
- Target · variable · L3-L3 — public string Target=>$"{SiteId} · S{Season} 第 {Episode} 集";
- Action · variable · L4-L4 — public string Action=>Manual?"转人工，不得补投":Kind=="移出合集"?"原稿仍在，非删除":"仅对照";
- Store · class · L6-L54 — public sealed partial class Store
- CaptureStamp · method · L7-L16 — public string CaptureStamp(string account)
- CaptureChanges · method · L17-L53 — (CaptureDelta[],string) CaptureChanges(CaptureSession session,CapturePosition[] rows)
