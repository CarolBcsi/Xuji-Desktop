# src/Xuji.Desktop/EventLogPanel.cs

- EventLogPanel · class · L10-L251 — public sealed class EventLogPanel : UserControl
- Entry · class · L11-L11 — sealed record Entry(EventRow Event,string Time,string Category,string Label,string Summary);
- Choice · class · L12-L12 — sealed record Choice(string Code,string Label);
- EventLogPanel · method · L41-L90 — public EventLogPanel()
- Refresh · method · L92-L97 — public void Refresh(IReadOnlyList<EventRow> rows)
- Load · method · L98-L106 — void Load(bool first=false)
- RefreshKinds · method · L107-L118 — void RefreshKinds()
- ResetFilters · method · L119-L122 — void ResetFilters()
- Filter · method · L123-L136 — void Filter(bool first=false)
- Counts · method · L137-L143 — void Counts()
- ShowDetail · method · L144-L150 — void ShowDetail()
- Summary · method · L152-L164 — static string Summary(EventRow row)
- Summarize · method · L165-L165 — internal static string Summarize(EventRow row)=>Describe(row.Kind).Item2+"    "+Summary(row);
- Describe · method · L166-L250 — static (string,string) Describe(string code)
