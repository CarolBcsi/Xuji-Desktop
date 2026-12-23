# src/Xuji.Desktop/DeskStyleWindow.cs

- DeskStyleWindow · class · L10-L125 — internal sealed class DeskStyleWindow:Window
- Result · variable · L11-L11 — internal DeskOptions Result{get;private set;}
- Pin · class · L21-L21 — sealed record Pin(string Key,string Name);
- Choice · method · L22-L22 — static CheckBox Choice(string text,string name)=>new(){Content=text,Name=name,Margin=new Thickness(0,5,20,6),VerticalContentAlignment=VerticalAlignment.Center};
- Text · method · L23-L25 — static TextBlock Text(string content,bool title=false)=>new(){Text=content,TextWrapping=TextWrapping.Wrap,
- DeskStyleWindow · method · L26-L124 — internal DeskStyleWindow(DeskOptions value,(string Key,string Label)[] pages,string[] currentPins)
