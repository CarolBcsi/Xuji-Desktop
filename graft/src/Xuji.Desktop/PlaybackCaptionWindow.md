# src/Xuji.Desktop/PlaybackCaptionWindow.cs

- PlaybackCaptionWindow · class · L9-L164 — internal sealed class PlaybackCaptionWindow:Window
- Choice · class · L10-L10 — sealed record Choice(SourceCandidate Hit,string Name);
- Item · class · L11-L18 — sealed record Item(PlaybackCaption Info,string Use)
- Line · variable · L12-L12 — public string Line=>Info.Line;
- Tag · variable · L13-L13 — public string Tag=>Info.Detected;
- Confirmation · variable · L14-L14 — public string Confirmation=>Info.Confirmed==""?"—":Info.Confirmed;
- Language · variable · L15-L15 — public string Language=>Info.Effective;
- Range · variable · L16-L17 — public string Range=>Info.Episodes.Length==0?"无分集":string.Join("、",Info.Episodes.Take(6))+
- Saved · variable · L34-L34 — internal bool Saved{get;private set;}
- Policy · variable · L35-L37 — internal string Policy=>providers.SelectedItem is Choice selected&&Store.RepairSource(selected.Hit.Source)?
- Button · method · L38-L38 — static Button Button(string name,string text)=>new(){Name=name,Content=text,Padding=new Thickness(13,6,13,6),Margin=new Thickness(8,0,0,0)};
- Create · method · L39-L59 — internal static PlaybackCaptionWindow Create(Store db,string show,int season,string? selected,Func<string,string> friendly)
- PlaybackCaptionWindow · method · L60-L120 — internal PlaybackCaptionWindow(SourceCandidate[] candidates,int subject,string show,int season,string? selected,
- Buttons · method · L121-L128 — void Buttons()
- Display · method · L129-L136 — void Display(SourceCandidate hit,IEnumerable<PlaybackCaption> rows,string? line)
- Run · method · L137-L163 — async Task Run(string? caption)
