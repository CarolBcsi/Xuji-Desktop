# src/Xuji.Desktop/VideoCoverPanel.cs

- VideoCoverPanel · class · L10-L135 — internal sealed class VideoCoverPanel:UserControl
- Prefer · method · L21-L28 — internal void Prefer(PostingCoverMode mode)
- VideoCoverPanel · method · L31-L40 — public VideoCoverPanel()
- Resize · method · L41-L47 — void Resize()
- Reset · method · L48-L55 — public void Reset()
- Selected · method · L56-L56 — public byte[]? Selected(string file,string digest)=>path==file&&proof==digest?selected:null;
- SelectedAsync · method · L57-L62 — public async Task<byte[]?> SelectedAsync(string file,string digest,CancellationToken ct)
- LoadVideo · method · L63-L69 — public void LoadVideo(string file,string digest,string? source=null)
- StartSampling · method · L72-L76 — void StartSampling()
- Thumbnail · method · L77-L92 — static Image Thumbnail(byte[] jpeg)
- SampleAsync · method · L93-L134 — async Task SampleAsync(string file,string digest,string? source)
