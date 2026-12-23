# src/Xuji.Desktop/BackupCompareWindow.cs

- BackupCompareWindow · class · L10-L87 — public sealed class BackupCompareWindow : Window
- Btn · method · L22-L22 — static Button Btn(string name)=>new(){Content=name,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,3,9,3)};
- BackupCompareWindow · method · L23-L59 — public BackupCompareWindow()
- ShowRows · method · L60-L61 — void ShowRows()=>grid.ItemsSource=differences.IsChecked==true?
- Refresh · method · L62-L66 — void Refresh()
- Reset · method · L67-L70 — void Reset()
- Run · method · L71-L86 — async void Run(string? output)
