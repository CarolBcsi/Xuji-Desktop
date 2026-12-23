# src/Xuji.Desktop/EpisodePanel.cs

- EpisodePanel · class · L11-L214 — public sealed class EpisodePanel:UserControl
- Choice · class · L12-L14 — sealed record Choice(DiscoveryRow Row)
- ToString · method · L13-L13 — public override string ToString()=>$"{Row.Title} · S{Row.Season} · {Row.Site}/{Row.Id}";
- Line · class · L15-L15 — public sealed record Line(EpisodeCell Cell,bool Ready,string Intake,string Plan);
- EpisodePanel · method · L34-L93 — public EpisodePanel()
- SelectDiscovery · method · L94-L97 — public void SelectDiscovery(DiscoveryRow row)
- Clear · method · L98-L101 — void Clear(string text)
- Buttons · method · L102-L109 — void Buttons()
- Apply · method · L110-L122 — void Apply()
- LoadData · method · L123-L148 — async Task LoadData(bool refresh)
- Display · method · L149-L162 — void Display(EpisodeWork latest)
- UpdateVisible · method · L164-L180 — async Task UpdateVisible()
- Error · method · L181-L181 — static string Error(Exception e)=>e is InvalidOperationException or InvalidDataException?e.Message:"读取或写入失败，请核实本机记录、目录与权限。";
- Forward · method · L182-L192 — async Task Forward(bool full=false)
- Export · method · L193-L213 — async Task Export()
