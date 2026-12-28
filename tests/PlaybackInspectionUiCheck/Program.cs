using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    static IEnumerable<DependencyObject> Tree(DependencyObject root){
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var item in Tree(child))yield return item;
    }
    static void Check(bool pass,string what){
        if(!pass)throw new InvalidOperationException(what);
        Console.WriteLine("PASS "+what);
    }
    [STAThread] static void Main(){
        var dir=Directory.CreateTempSubdirectory("Xuji-LineResults-").FullName;
        RuntimePaths.TestDirectory=dir;
        Console.WriteLine(dir);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        using var db=new Store(RuntimePaths.Database);
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        var w=new PlaybackInspectionWindow(db,SourceWorkspace.Friendly);
        T Get<T>(string name)where T:FrameworkElement=>Tree(w).OfType<T>().Single(c=>c.Name==name);
        var grid=Get<DataGrid>("Inspections");
        var note=Get<TextBlock>("InspectionDetail");
        Check(grid.Items.Count==0&&note.Text.Contains("尚未"),"无记录不假定已检测");
        var ad=new ProgrammeAdReport(ProgrammeAdState.Detected,"占位",450,[new(149,"博彩","广告")],TimeSpan.Zero){Caption="简中"};
        var source=Store.FlowId("MX动漫");
        const string title="你好，我是受心上人所托来做恋爱药的魔女。";
        db.RecordInspection("AniCh","子源 星港 · 线路一","苍蓝回响",1,new string('1',64),ad with{State=ProgrammeAdState.NoEvidence,Hits=[]});
        db.RecordInspection("AniCh","子源 星空 · 线路二","星际假期",7,new string('2',64),ad with{State=ProgrammeAdState.Suspected,Caption="未知"});
        db.RecordInspection(source,"测试备用线",title,9,new string('3',64),ad with{Caption="繁中"});
        db.RecordInspection(source,"测试备用线",title,9,new string('3',64),ad with{Caption="繁中"});
        Get<Button>("InspectionRefresh").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==3&&db.PlaybackInspectionCount()==3&&db.PlaybackInspections(1,1).Count==1,"重复检测按同文件与线路去重，分页正常");
        Check(note.Text.Contains("02:29")&&note.Text.Contains("已屏蔽")&&note.Text.Contains(title)&&note.Text.Contains("繁中"),"首个广告位置、作品全称、字幕与屏蔽一致 "+note.Text);
        var p=(FrameworkElement)w.Content;
        foreach(var size in new[]{new Size(645,345),new Size(900,480),new Size(1500,890),new Size(1650,1000)}){
            p.Measure(size);p.Arrange(new Rect(size));p.UpdateLayout();
            p.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            p.UpdateLayout();
            Check(grid.ActualHeight>=95&&p.ActualWidth<=size.Width&&grid.Columns.Sum(c=>c.ActualWidth)<=grid.ActualWidth+2,
                $"{size} 表格可读、无多余横滚");
            var target=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,System.Windows.Media.PixelFormats.Pbgra32);
            target.Render(p);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(target));
            using var output=File.Create(Path.Combine(dir,$"lines-{size.Width}.png"));png.Save(output);
        }
        var filter=Get<ComboBox>("InspectionFilter");
        var query=Get<TextBox>("InspectionSearch");
        query.Text="星际";Check(grid.Items.Count==1&&note.Text.Contains("疑似")&&note.Text.Contains("未屏蔽"),"查找番名、疑似证据不永久屏蔽");
        query.Text="";filter.SelectedIndex=4;Check(grid.Items.Count==1&&note.Text.Contains(title),"按当前已屏蔽筛选");
        var original=PlaybackLineBlocklist.Read();
        PlaybackLineBlocklist.Save(original,original.Where(x=>x.Line!="测试备用线").ToArray());
        Get<Button>("InspectionRefresh").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==0,"解除后当前状态同步");
        filter.SelectedIndex=1;
        Check(grid.Items.Count==1&&note.Text.Contains("未屏蔽"),"解除屏蔽保留旧检测结果");
        w.Close();app.Shutdown();
    }
}
