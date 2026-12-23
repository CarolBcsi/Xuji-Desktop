# src/Xuji.Core/MaterialAudit.cs

- MaterialLine · class · L7-L8 — public sealed record MaterialLine(int Season,int Episode,string Kind,string Origin,string Path,long? Bytes,
- MaterialAudit · class · L9-L9 — public sealed record MaterialAudit(string Show,bool Tracking,bool Download,bool Upload,MaterialLine[] Lines,string Advice);
- Store · class · L11-L313 — public sealed partial class Store
- PauseMaterials · method · L12-L23 — public void PauseMaterials(string show,ShowRow? expected=null)=>Atomic(()=>
- MaterialProof · class · L25-L26 — sealed record MaterialProof(int Season,int Episode,string Kind,string Origin,string Path,string Digest,
- LocalMaterial · method · L27-L33 — static bool LocalMaterial(string path)
- MaterialError · method · L34-L35 — static bool MaterialError(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException
- AuditMaterials · method · L39-L312 — public async Task<MaterialAudit> AuditMaterials(string show,CancellationToken token=default)
