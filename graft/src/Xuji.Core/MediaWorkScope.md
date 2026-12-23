# src/Xuji.Core/MediaWorkScope.cs

- MediaWorkScope · class · L5-L41 — public static class MediaWorkScope
- Binding · class · L9-L13 — sealed class Binding(string path,CancellationToken token,Binding? parent):IDisposable
- Dispose · method · L12-L12 — public void Dispose(){if(ambient.Value==this)ambient.Value=parent;}
- Enter · method · L14-L20 — public static IDisposable Enter(string database)
- Epoch · method · L21-L24 — static CancellationToken Epoch(string path)
- Link · method · L25-L30 — public static CancellationTokenSource Link(CancellationToken external=default)
- Interrupt · method · L31-L40 — public static void Interrupt(string database)
- Store · class · L43-L63 — public sealed partial class Store
- FencePendingSubmissions · method · L44-L49 — internal void FencePendingSubmissions()
- Stop · method · L50-L62 — public void Stop()
