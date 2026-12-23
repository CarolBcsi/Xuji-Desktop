# src/Xuji.Desktop/EpisodeSplitEditor.cs

- EpisodeSplitEditor · class · L12-L100 — internal sealed class EpisodeSplitEditor:WrapPanel
- Number · method · L26-L27 — static TextBox Number(string value,double width,string label)=>new()
- Group · method · L28-L32 — static StackPanel Group(params UIElement[] controls)
- EpisodeSplitEditor · method · L33-L58 — internal EpisodeSplitEditor(string prefix,bool optional)
- UpdateMode · method · L59-L62 — void UpdateMode()
- SetTailFile · method · L63-L68 — internal void SetTailFile(string? path)
- Reset · method · L69-L72 — internal void Reset()
- TryRead · method · L73-L90 — internal bool TryRead(out EpisodeSplit? recipe,out string error)
- Describe · method · L91-L99 — internal static string Describe(EpisodeSplit split,bool bySeries=false)
