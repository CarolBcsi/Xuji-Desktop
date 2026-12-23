# src/Xuji.Desktop/WeekEnrollWindow.cs

- WeekEnrollWindow · class · L10-L208 — public sealed class WeekEnrollWindow:Window
- PathBox · method · L30-L31 — static TextBox PathBox(string key)=>new(){Name="WeekEnroll"+key,Padding=new Thickness(6,4,6,4),
- Btn · method · L32-L33 — static Button Btn(string key,string label)=>new(){Name="WeekEnroll"+key,Content=label,
- Note · method · L34-L35 — static TextBlock Note(string key)=>new(){Name="WeekEnroll"+key,TextWrapping=TextWrapping.Wrap,
- WeekEnrollWindow · method · L37-L101 — public WeekEnrollWindow(WeekReceiving board,WeekReceiptLine[] lines)
- Choose · method · L103-L117 — void Choose(bool directory)
- Issue · method · L118-L124 — string? Issue()
- Reset · method · L125-L132 — void Reset()
- Controls · method · L133-L147 — void Controls()
- Display · method · L148-L164 — void Display(WeekEnrollment result)
- Cancel · method · L165-L168 — void Cancel()
- Run · method · L169-L207 — async void Run(WeekEnrollment? commit)
