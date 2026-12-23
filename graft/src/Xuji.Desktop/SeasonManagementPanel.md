# src/Xuji.Desktop/SeasonManagementPanel.cs

- SeasonManagementPanel · class · L9-L256 — internal sealed partial class SeasonManagementPanel:UserControl
- Command · method · L34-L34 — static Button Command(string name,string label)=>new(){Name=name,Content=label,Padding=new(10,6,10,6),Margin=new(4)};
- Table · method · L35-L57 — static DataGrid Table(string name,params (string Label,string Field,int Width)[] columns)
- SeasonManagementPanel · method · L58-L142 — internal SeasonManagementPanel()
- Buttons · method · L143-L164 — void Buttons()
- FilterSeasons · method · L165-L171 — void FilterSeasons()
- FilterVideos · method · L172-L179 — void FilterVideos()
- Reset · method · L180-L187 — internal void Reset()
- SetData · method · L188-L205 — internal void SetData(CreatorDirectory? data,long user,Store db)
- SelectForMcp · method · L206-L231 — internal bool SelectForMcp(CreatorDirectory data,long user,Store db,ManualSeasonAction action,long collection,long aid)
- Execute · method · L232-L255 — internal async Task<string> Execute(CreatorWorkspace workspace,NativeCreator client,ManualSeasonAction action,CancellationToken ct)
- CreatorWorkspace · class · L258-L279 — public sealed partial class CreatorWorkspace
- WireSeasonManagement · method · L260-L278 — void WireSeasonManagement()
