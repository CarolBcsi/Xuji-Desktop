# src/Xuji.Desktop/PostCheckPanel.cs

- PostCheckPanel · class · L14-L387 — public sealed class PostCheckPanel : UserControl
- Item · class · L15-L15 — sealed record Item(long Id,string Name,string Show,int Season,int Episode,string Collection,string SiteId,string SuggestedTitle="");
- PostCheckPanel · method · L58-L179 — public PostCheckPanel()
- Number · method · L181-L189 — static TextBox Number(string name,int limit)
- InvalidateResult · method · L190-L197 — void InvalidateResult(string reason="内容已变化，请重新预检。")
- Observe · method · L198-L207 — public void Observe(Store db)
- ClearIdentity · method · L208-L213 — void ClearIdentity(bool exit)
- ExtractCover · method · L214-L245 — async Task ExtractCover()
- SelectJob · method · L246-L251 — public void SelectJob(long renderId)
- RefreshRenders · method · L252-L278 — void RefreshRenders()
- SelectRender · method · L279-L290 — void SelectRender(string uid="")
- ManageDraft · method · L291-L329 — async Task ManageDraft(Button action)
- ChooseCover · method · L330-L341 — void ChooseCover()
- Draft · method · L342-L346 — PostDraft Draft(Item item)
- RunCheck · method · L347-L386 — async Task RunCheck()
