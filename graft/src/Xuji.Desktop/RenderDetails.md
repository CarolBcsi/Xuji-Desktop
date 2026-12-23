# src/Xuji.Desktop/RenderDetails.cs

- RenderDetails · class · L11-L260 — public sealed class RenderDetails : Window
- Label · method · L21-L24 — static TextBlock Label(string text,int size=14,Brush? brush=null,bool bold=false)=>new()
- Command · method · L25-L27 — static Button Command(string text)=>new()
- Known · method · L28-L28 — static string Known(string? value)=>string.IsNullOrWhiteSpace(value)?"未记录":value;
- State · method · L29-L32 — static string State(string state)=>state switch
- Error · method · L33-L40 — static string Error(string error)=>error switch
- Duration · method · L41-L45 — static string Duration(double seconds)
- Section · method · L46-L64 — void Section(string title,params (string Caption,string Value)[] fields)
- Message · method · L65-L65 — void Message(string text,Brush? color=null){feedback.Foreground=color??Muted;feedback.Text=text;}
- BridgePanel · method · L67-L108 — void BridgePanel(RenderJob job)
- RenderDetails · method · L110-L226 — public RenderDetails(RenderJob job)
- ValidHash · method · L227-L227 — static bool ValidHash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
- HashLocal · method · L228-L244 — static async Task<string> HashLocal(string path,CancellationToken token)
- Verify · method · L245-L259 — async Task Verify(string path,string expected)
