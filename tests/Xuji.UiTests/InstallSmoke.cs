using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;
using static ReviewSmoke;

static class InstallSmoke {
    static void Pass(bool ok,string name){
        if(!ok)throw new InvalidDataException(name);
        Console.WriteLine("PASS 40 WPF "+name);
    }
    static Button Btn(Window w,string label)=>Children<Button>(w).Single(b=>b.Content as string==label);
    static void Click(Button b){
        if(!b.IsEnabled)throw new InvalidOperationException(b.Content as string);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    static void Open(Window w){
        w.Opacity=0;w.ShowActivated=false;w.ShowInTaskbar=false;w.Show();w.UpdateLayout();
    }
    internal static void Run(string root,string current,string previous,string ffmpeg){
        var home=Directory.CreateTempSubdirectory("xuji-audit-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var db=new Store(RuntimePaths.Database);
        var win=new InstallAuditWindow(root,Store.InstalledVersion);
        Open(win);
        Click(Btn(win,"核对当前安装"));
        Wait(()=>!win.Busy);
        if(win.Result==null)Console.WriteLine(Children<TextBox>(win).First(x=>x.IsReadOnly).Text);
        Pass(win.Result is {Clean:true,Count:663,Matched:663},"提取目录逐一核对 663 项");
        _=win.Inspect(current);Wait(()=>!win.Busy);
        Pass(win.Result is {Clean:true,Rows.Length:0,PackageHash.Length:64},"与同版 MSI 发布清单一致");
        _=win.Inspect(previous);Wait(()=>!win.Busy);
        Pass(win.Result is {Clean:true} r&&r.Rows.Any(x=>x.Path=="Xuji.Install.json"&&x.Result==(Version.Parse(r.Package)<new Version(0,31,0)?"选定版移除":"选定版变更"))&&r.Rows.Any(x=>x.Path=="Xuji.Core.dll"&&x.Result=="选定版变更"),"区分前版清单和组件变化");
        var filter=Children<ComboBox>(win).Single();
        var grid=Children<DataGrid>(win).Single();
        filter.SelectedIndex=1;
        Pass(grid.Items.Count==0,"版本差异未误报为损坏");
        filter.SelectedIndex=2;
        var search=Children<TextBox>(win).First(x=>!x.IsReadOnly);
        search.Text="Xuji.Install";
        Pass(grid.Items.Count==1,"按名称筛选版本差异");
        search.Clear();
        win.UpdateLayout();
        Capture((FrameworkElement)win.Content);
        Click(Btn(win,"导出匿名摘要"));Wait(()=>!win.Busy);
        Pass(Directory.GetFiles(Path.Combine(home,"reports","installation"),"*.json").Length==1,"重新核验后导出摘要");
        win.Close();

        var tools=new ToolCheckWindow();Open(tools);
        var trust=Children<CheckBox>(tools).Single();
        Wait(()=>Children<TextBox>(tools).Any(x=>x.Text.Contains("未指定工具")));
        Pass(!trust.IsEnabled&&!Btn(tools,"开始离线诊断").IsEnabled,"工具未配置时不运行");
        db.ConfigureEncoder(ffmpeg);Click(Btn(tools,"重新核对"));
        Wait(()=>trust.IsEnabled);
        Pass(!Btn(tools,"开始离线诊断").IsEnabled,"核对双工具后仍需确认");
        trust.IsChecked=true;Click(Btn(tools,"开始离线诊断"));
        Wait(()=>Btn(tools,"重新核对").IsEnabled);
        Pass(db.LastToolCheck() is {State:"离线通过",Frames:24}&&!Btn(tools,"开始离线诊断").IsEnabled,"合成片解码通过后撤销单次确认");
        tools.Close();

        var source=Path.Combine(home,"source");
        var m=Directory.CreateDirectory(Path.Combine(source,"02-追番监控")).FullName;
        var p=Directory.CreateDirectory(Path.Combine(source,"01-B站投稿流水线")).FullName;
        File.WriteAllText(Path.Combine(m,"monitor_map.json"),"""{"items":[{"site":"甲","id":"a","seasonUnbound":[{"id":"1001"}]}]}""");
        File.WriteAllText(Path.Combine(p,"collection_order_maintenance.json"),"""{"collections":{"1001":{"count":0}}}""");
        db.CommitMigration(source,db.PreviewMigration(source).Fingerprint);
        var audit=new MigrationAuditWindow(source);Open(audit);
        Wait(()=>Btn(audit,"导出脱敏摘要").IsEnabled);
        var scope=Children<ComboBox>(audit).First();
        var ledger=Children<DataGrid>(audit).Single();
        Pass(ledger.Items.Count==31,"迁移核对覆盖三十一类");
        scope.SelectedIndex=1;
        Pass(ledger.Items.Count==10,"切换附账勾稽");
        scope.SelectedIndex=4;
        Pass(ledger.Items.Count>0,"切换本机任务范围");
        audit.Close();
        var first=OfflineBackup.Create(RuntimePaths.Database,Path.Combine(home,"before"));
        var second=OfflineBackup.Restore(first.Directory,Path.Combine(home,"after"));
        var compare=new BackupCompareWindow();Open(compare);
        var fields=Children<TextBox>(compare).ToArray();
        fields[0].Text=first.Directory;fields[1].Text=second.Directory;
        var mode=Children<CheckBox>(compare).First();
        mode.IsChecked=true;mode.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Click(Btn(compare,"开始核对"));
        Wait(()=>Btn(compare,"开始核对").IsEnabled);
        Pass(Children<TextBlock>(compare).Any(x=>x.Text.Contains("核对一致"))&&Btn(compare,"导出脱敏摘要").IsEnabled,"真实备份还原跨表比对一致");
        var only=Children<CheckBox>(compare).Last();only.IsChecked=true;only.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Pass(Children<DataGrid>(compare).Single().Items.Count==0,"预期代次变化未列入异常");
        compare.Close();
        Pass(db.Control().Intent=="stopped"&&db.Jobs().Count==0,"核对过程未启动队列");
        app.Shutdown();
    }
    static void Capture(FrameworkElement body){
        var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(940,620,96,96,System.Windows.Media.PixelFormats.Pbgra32);
        var backing=new System.Windows.Media.DrawingVisual();
        using(var dc=backing.RenderOpen())dc.DrawRectangle(System.Windows.Media.Brushes.White,null,new Rect(0,0,940,620));
        bitmap.Render(backing);bitmap.Render(body);
        var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var output=File.Create(Path.Combine("evidence","workspace-install.png"));png.Save(output);
    }
}
