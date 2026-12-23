# src/Xuji.Desktop/MigrationAuditWindow.cs

- MigrationAuditWindow · class · L10-L168 — public sealed class MigrationAuditWindow : Window
- Text · method · L20-L20 — static TextBlock Text(string message="")=>new(){Text=message,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
- ActionButton · method · L21-L21 — static Button ActionButton(string content)=>new(){Content=content,Padding=new Thickness(10,5,10,5)};
- Row · method · L22-L26 — static WrapPanel Row(params FrameworkElement[] controls)
- MigrationAuditWindow · method · L28-L28 — public MigrationAuditWindow():this(null){}
- MigrationAuditWindow · method · L29-L69 — public MigrationAuditWindow(string? path)
- Configure · method · L71-L106 — void Configure()
- Display · method · L107-L126 — void Display()
- Run · method · L128-L167 — async Task Run(bool export)
