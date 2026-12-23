# src/Xuji.Desktop/InboxPanel.cs

- InboxPanel · class · L11-L146 — public sealed class InboxPanel:UserControl
- Option · class · L12-L15 — sealed record Option(DiscoveryEpisode Gap,string Title)
- Filename · variable · L13-L13 — public string Filename=>InboxItem.NameFor(Gap);
- Part · variable · L14-L14 — public string Part=>$"S{Gap.Season} · 第 {Gap.Episode} 集";
- Preselect · method · L24-L24 — public void Preselect(EpisodePick pick)=>ticket=pick;
- Table · method · L25-L26 — static DataGrid Table(string name)=>new(){Name=name,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
- Columns · method · L27-L31 — static void Columns(DataGrid table,params (string Label,string Key,int Size)[] cols)
- InboxPanel · method · L32-L69 — public InboxPanel()
- Buttons · method · L70-L77 — void Buttons()
- Refresh · method · L78-L118 — void Refresh(bool all)
- Enroll · method · L119-L145 — async Task Enroll()
