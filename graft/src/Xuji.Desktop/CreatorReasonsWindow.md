# src/Xuji.Desktop/CreatorReasonsWindow.cs

- CreatorReasonsWindow · class · L8-L151 — public sealed class CreatorReasonsWindow : Window
- DraftRow · class · L9-L11 — sealed record DraftRow(int Page, DateTimeOffset Captured, CaptureVideo Video, string State)
- Time · variable · L10-L10 — public string Time=>Captured.LocalDateTime.ToString("MM-dd HH:mm");
- Box · method · L36-L36 — static TextBox Box(string name,double width)=>new(){Name="CreatorReasons"+name,Width=width,IsUndoEnabled=false,Padding=new Thickness(4)};
- Btn · method · L37-L37 — static Button Btn(string name,string text)=>new(){Name="CreatorReasons"+name,Content=text,Padding=new Thickness(12,4,12,4)};
- Table · method · L38-L45 — static DataGrid Table(string name,params (string title,string path,int width)[] columns)
- Line · method · L46-L55 — static WrapPanel Line(params object[] parts)
- CreatorReasonsWindow · method · L56-L98 — public CreatorReasonsWindow(CaptureSession session)
- Number · method · L99-L99 — static bool Number(TextBox field,int value)=>string.IsNullOrWhiteSpace(field.Text)||int.TryParse(field.Text,out var n)&&n==value;
- Filter · method · L100-L107 — void Filter()
- SelectRow · method · L108-L114 — void SelectRow()
- DrawHistory · method · L115-L120 — void DrawHistory()
- Buttons · method · L121-L129 — void Buttons()
- ReadOrSave · method · L130-L150 — async Task ReadOrSave(bool write)
