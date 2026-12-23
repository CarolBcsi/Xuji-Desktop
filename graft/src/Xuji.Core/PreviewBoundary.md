# src/Xuji.Core/PreviewBoundary.cs

- PreviewBoundary · class · L9-L82 — public sealed class PreviewBoundary
- DocumentUri · variable · L21-L21 — public static string DocumentUri {get;}="data:text/html;charset=utf-8;base64,"+Convert.ToBase64String(Encoding.UTF8.GetBytes(Template));
- Unsafe · method · L23-L23 — static InvalidDataException Unsafe()=>new("表单包含未知字段、异常内容或疑似登录资料，已停止核对。");
- Phase · enum · L26-L26 — enum Phase { New, Loading, Ready, Closed }
- Ready · variable · L30-L30 — public bool Ready=>phase==Phase.Ready;
- Begin · method · L31-L34 — public bool Begin(string? address,ulong id,bool redirected,bool frame=false)
- Finish · method · L35-L38 — public bool Finish(string? address,ulong id,bool success)
- AllowResource · method · L39-L39 — public bool AllowResource(string? address,bool mainDocument)=>phase==Phase.Loading&&mainDocument&&address==DocumentUri;
- BeginCheck · method · L40-L43 — public long BeginCheck()
- Current · method · L44-L44 — public bool Current(long check)=>Ready&&version==check;
- Invalidate · method · L45-L45 — public void Invalidate()=>version++;
- Close · method · L46-L46 — public void Close(){phase=Phase.Closed;Invalidate();}
- Fields · method · L48-L56 — public static Dictionary<string,string> Fields(PostDraft draft)
- Compare · method · L57-L81 — public static string[] Compare(PostDraft draft,string json)
