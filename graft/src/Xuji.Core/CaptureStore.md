# src/Xuji.Core/CaptureStore.cs

- CaptureSession · class · L6-L17 — public sealed record CaptureSession(string Id,string Account,int CollectionCount,long Revision,DateTimeOffset Started,
- MissingPages · variable · L9-L15 — public int[] MissingPages
- MissingCollectionCount · variable · L16-L16 — public int MissingCollectionCount=>CollectionCount-Collections.Length;
- Store · class · L19-L170 — public sealed partial class Store
- InitCaptureStore · method · L20-L28 — void InitCaptureStore()=>Exec("""
- CaptureRequire · method · L29-L31 — static void CaptureRequire(bool ok,string message)
- CaptureAccount · method · L32-L32 — static void CaptureAccount(string account)=>CaptureRequire(ArchiveCapture.Id(account),"请填写目标账号的公开数字 UID。");
- PageKey · method · L33-L33 — static string PageKey(int page)=>page.ToString(CultureInfo.InvariantCulture);
- CheckCapturePage · method · L34-L44 — static void CheckCapturePage(CapturePage p,string account)
- CheckCaptureCollection · method · L45-L50 — static void CheckCaptureCollection(CaptureCollection c,string account)
- BeginCapture · method · L51-L51 — public CaptureSession BeginCapture(string account,int collectionCount)=>WithCollectionPage(account,()=>BeginCaptureCore(account,collectionCount));
- BeginCaptureCore · method · L52-L62 — CaptureSession BeginCaptureCore(string account,int collectionCount)
- CurrentCapture · method · L63-L63 — public CaptureSession? CurrentCapture(string account)=>ReadCapture(account,0);
- ReadCapture · method · L64-L100 — CaptureSession? ReadCapture(string account,int offset)
- SaveCapturePage · method · L101-L108 — public CaptureSession SaveCapturePage(CaptureSession expected,CapturePage page,bool replace=false)
- SaveCaptureCollection · method · L109-L116 — public CaptureSession SaveCaptureCollection(CaptureSession expected,CaptureCollection collection,bool replace=false)
- SaveCapturePart · method · L117-L169 — CaptureSession SaveCapturePart(CaptureSession expected,CapturePage? page,CaptureCollection? collection,bool replace)
