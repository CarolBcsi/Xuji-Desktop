# src/Xuji.Desktop/SourceInspectionWindow.cs

- SourceInspectionSnapshot · class · L10-L11 — internal sealed record SourceInspectionSnapshot(string Show,string Title,int Season,string Network,
- SourceInspectionWindow · class · L13-L87 — internal sealed class SourceInspectionWindow : Window
- Item · class · L14-L20 — sealed record Item(int Rank,SourceCheck Data)
- Provider · variable · L15-L15 — public string Provider=>SourceWorkspace.Friendly(Data.Provider);
- Result · variable · L16-L17 — public string Result=>Data.NeedsVerification?"需要验证":Data.Episodes>0?"已读分集":
- Episodes · variable · L18-L18 — public string Episodes=>Data.Episodes>0?Data.Episodes.ToString():"—";
- Simplified · variable · L19-L19 — public string Simplified=>Data.Simplified.Length>0?Data.Simplified.Length.ToString():"—";
- SourceInspectionWindow · method · L21-L86 — internal SourceInspectionWindow(SourceInspectionSnapshot report)
