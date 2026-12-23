# src/Xuji.Desktop/MigrationReviewWindow.cs

- MigrationReviewWindow · class · L9-L160 — public sealed class MigrationReviewWindow:Window
- Label · method · L21-L21 — static TextBlock Label(string text="")=>new(){Text=text,Margin=new Thickness(4),TextWrapping=TextWrapping.Wrap};
- Button · method · L22-L22 — static Button Button(string caption)=>new(){Content=caption,Padding=new Thickness(10,5,10,5)};
- Line · method · L23-L31 — static WrapPanel Line(params FrameworkElement[] fields)
- MigrationReviewWindow · method · L32-L86 — public MigrationReviewWindow(string? directory=null)
- Chosen · method · L88-L88 — static string Chosen(ComboBox box)=>box.SelectedIndex>0?(string)box.SelectedItem:"";
- Groups · method · L89-L94 — static void Groups(ComboBox box,IEnumerable<string> values,string all)
- Filter · method · L95-L105 — void Filter(string? focus=null)
- Selection · method · L106-L118 — void Selection()
- Confirm · method · L119-L125 — async Task Confirm(bool retain)
- LoadBoard · method · L126-L159 — async Task LoadBoard(MigrationReviewItem? target=null,bool retain=false)
