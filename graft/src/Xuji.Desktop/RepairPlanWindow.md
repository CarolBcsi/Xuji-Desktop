# src/Xuji.Desktop/RepairPlanWindow.cs

- RepairPlanPanel · class · L9-L131 — internal sealed class RepairPlanPanel:UserControl
- Row · class · L10-L20 — internal sealed record Row(NativeRepairItem Item,string File,string FolderIssue)
- Status · variable · L11-L11 — public string Status=>!Item.Ready||FolderIssue!=""?"暂缓":File==""?"缺片":"已备原片";
- Episode · variable · L12-L12 — public string Episode=>Item.Episode>0?Item.Episode.ToString():"待核";
- Prior · variable · L13-L13 — public string Prior=>Item.OriginalCollection>0?Item.OriginalCollection.ToString():"待核";
- Current · variable · L14-L14 — public string Current=>Item.Collection>0?Item.Collection.ToString():"待核";
- Evidence · variable · L15-L15 — public string Evidence=>Item.Evidence==""?"未核实曾公开":Item.Evidence;
- Platform · variable · L16-L16 — public string Platform=>string.IsNullOrWhiteSpace(Item.Original.Reason)?"平台未提供原因":Item.Original.Reason;
- Hold · variable · L17-L17 — public string Hold=>Item.Blocked!=""?Item.Blocked:FolderIssue;
- Source · variable · L18-L19 — public string Source=>File!=""?File:FolderIssue!=""?FolderIssue:
- RepairPlanPanel · method · L37-L54 — internal RepairPlanPanel()
- Reset · method · L56-L62 — internal void Reset()
- Matches · method · L63-L63 — internal bool Matches(long uid,CreatorDirectory current)=>owner==uid&&ReferenceEquals(directory,current);
- LoadAsync · method · L65-L92 — internal Task<NativeRepairItem[]> LoadAsync(long uid,CreatorDirectory current,CancellationToken ct)
- Read · method · L93-L112 — static (NativeRepairItem[] Plan,Row[] Rows,string Paths) Read(long uid,CreatorDirectory current,CancellationToken ct)
- Apply · method · L113-L124 — void Apply()
- Describe · method · L125-L130 — void Describe()
