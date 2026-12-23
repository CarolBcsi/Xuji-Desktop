# src/Xuji.Core/DeskMedia.cs

- DeskClip · class · L7-L10 — public sealed record DeskClip(string File,string Sha256,long Bytes,long IntakeId,bool Rendered):IDisposable
- Pin · variable · L8-L8 — internal FileStream? Pin {get;init;}
- Dispose · method · L9-L9 — public void Dispose()=>Pin?.Dispose();
- Store · class · L12-L89 — public sealed partial class Store
- SingleLocalMedia · method · L13-L18 — static bool SingleLocalMedia(FileStream file)
- DeskClipIdentity · method · L19-L46 — (string Path,string Hash,long Size) DeskClipIdentity(string show,int season,int episode,long intakeId,bool rendered)
- CheckDeskCompletion · method · L48-L54 — void CheckDeskCompletion(RenderJob render)
- VerifyDeskClip · method · L56-L88 — public async Task<DeskClip> VerifyDeskClip(string show,int season,int episode,long intakeId,bool rendered,CancellationToken token=default)
