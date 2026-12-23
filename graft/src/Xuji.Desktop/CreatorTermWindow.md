# src/Xuji.Desktop/CreatorTermWindow.cs

- CreatorTermWindow · class · L10-L127 — internal sealed class CreatorTermWindow:Window
- Draft · class · L12-L17 — internal sealed class Draft(PlotTerm term)
- Original · variable · L13-L13 — public string Original{get;set;}=term.Original;
- Machine · variable · L14-L14 — public string Machine{get;set;}=term.Machine;
- Preferred · variable · L15-L15 — public string Preferred{get;set;}=term.Preferred;
- Value · method · L16-L16 — internal PlotTerm Value()=>new(Original.Trim(),Machine.Trim(),Preferred.Trim());
- CreatorTermWindow · method · L33-L74 — internal CreatorTermWindow(int subject,string title,Func<bool> current)
- Controls · method · L75-L81 — void Controls()
- Notice · method · L82-L84 — void Notice(string message,bool error=false)
- LoadTerms · method · L85-L99 — void LoadTerms(bool defaults)
- FinishEdit · method · L100-L100 — bool FinishEdit()=>grid.CommitEdit(DataGridEditingUnit.Cell,true)&&grid.CommitEdit(DataGridEditingUnit.Row,true);
- Add · method · L101-L108 — void Add()
- Remove · method · L109-L115 — void Remove()
- Save · method · L116-L126 — void Save()
