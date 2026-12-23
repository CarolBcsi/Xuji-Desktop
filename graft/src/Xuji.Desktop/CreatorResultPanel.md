# src/Xuji.Desktop/CreatorResultPanel.cs

- CreatorResultPanel · class · L12-L140 — public sealed class CreatorResultPanel : UserControl
- Note · class · L15-L19 — sealed record Note(string Uid,string Aid,string Bvid,int Episode,string State,DateTimeOffset Recorded)
- Label · variable · L16-L17 — [JsonIgnore] public string Label=>$"{Recorded.ToLocalTime():yyyy-MM-dd HH:mm}  ·  第 {Episode} 集  ·  {State}\n"+
- Show · method · L18-L18 — static string Show(string id)=>id==""?"未取得":id;
- Field · method · L24-L24 — static TextBox Field()=>new(){IsUndoEnabled=false,Padding=new Thickness(4)};
- Hint · method · L25-L26 — static TextBlock Hint(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,6),
- CreatorResultPanel · method · L28-L62 — public CreatorResultPanel()
- BindAccount · method · L65-L71 — internal void BindAccount(long account)
- ClearInput · method · L72-L75 — void ClearInput()
- Id · method · L76-L77 — static bool Id(string? value)=>value is {Length:>0 and <=16}&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&
- Bv · method · L78-L78 — static bool Bv(string? value)=>value is {Length:12}&&value.StartsWith("BV",StringComparison.Ordinal)&&value.All(char.IsAsciiLetterOrDigit);
- Valid · method · L79-L81 — static bool Valid(Note n)=>Id(n.Uid)&&n.Episode is >=1 and <=99999&&States.Contains(n.State)&&
- OpenWork · method · L82-L86 — void OpenWork()
- Access · method · L87-L135 — void Access(bool save)
- ShowNotes · method · L136-L139 — void ShowNotes(List<Note> rows,string message)
