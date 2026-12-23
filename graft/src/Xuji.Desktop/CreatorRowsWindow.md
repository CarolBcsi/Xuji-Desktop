# src/Xuji.Desktop/CreatorRowsWindow.cs

- CreatorRowsWindow · class · L12-L180 — public sealed class CreatorRowsWindow : Window
- Action · method · L34-L34 — static Button Action(string id,string text)=>new(){Name="CreatorRows"+id,Content=text,Padding=new Thickness(13,5,13,5)};
- Box · method · L35-L35 — static TextBox Box(string id,double width=78)=>new(){Name="CreatorRows"+id,Width=width,Padding=new Thickness(4,3,4,3),IsUndoEnabled=false};
- Line · method · L36-L45 — static WrapPanel Line(params object[] items)
- CreatorRowsWindow · method · L47-L95 — public CreatorRowsWindow(CaptureSession session,bool collections)
- Next · method · L96-L112 — void Next()
- Controls · method · L113-L118 — void Controls()
- InvalidateDraft · method · L119-L123 — void InvalidateDraft(string note)
- Number · method · L124-L127 — static int Number(TextBox box,string name)
- ReadRows · method · L128-L161 — async Task ReadRows()
- Save · method · L162-L179 — async Task Save()
