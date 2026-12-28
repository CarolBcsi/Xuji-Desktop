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
        string guide=Get<TextBlock>("InspectionGuide").Text;
        Check(guide.Contains($"每 {ProgrammeAd.Step} 秒")&&guide.Contains("漏检")&&guide.Contains("简繁未知不等于无字幕")&&
            guide.Contains("只跳过当前候选")&&guide.Contains("其他源"),"明确本机抽检范围和换源条件");
        Check(grid.Columns.Select(c=>c.Header as string).Intersect(new[]{"字幕","广告检查","当前线路"}).Count()==3,
            "分列显示字幕、抽帧结论和当前线路状态");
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
        var clear=ad with{State=ProgrammeAdState.NoEvidence,Hits=[]};
        const string line="子源 星空 · 备用线";
        db.RecordInspection("AniCh",line,"星河旅行",2,new string('4',64),clear with{Caption="非中文"});
        db.RecordInspection("AniCh",line,"星河旅行",3,new string('5',64),clear with{Caption="无字幕"});
        db.RecordInspection("AniCh",line,"星河旅行",4,new string('6',64),clear with{Caption="简繁"});
        db.RecordInspection("AniCh",line,"星河旅行",5,new string('7',64),clear with{Caption="繁中"});
        db.RecordInspection("AniCh",line,"星河旅行",6,new string('8',64),
            clear with{State=ProgrammeAdState.Unknown,Samples=0,Caption="未知"});
        Get<Button>("InspectionRefresh").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        filter.SelectedIndex=0;
        Check(grid.Items.Count==8&&note.Text.Contains("第 6 话")&&note.Text.Contains("查验不完整"),"刷新后最新检查在前，未完成不当作未检出");
        filter.SelectedIndex=5;
        Check(grid.Items.Count==1&&note.Text.Contains("非中文")&&note.Text.Contains("抽检未见广告")&&
            note.Text.Contains("未屏蔽")&&note.Text.Contains("其他可用来源"),"非中文提示换源，未误判广告或屏蔽线路");
        filter.SelectedIndex=6;
        Check(grid.Items.Count==1&&note.Text.Contains("无字幕")&&note.Text.Contains("第 3 话"),"明确无字幕与非中文单独筛选");
        filter.SelectedIndex=7;
        Check(grid.Items.Count==2&&note.Text.Contains("简繁未知")&&!note.Text.Contains("本候选不作原片"),
            "简繁未知不能推断当前片源没有中文字幕");
        filter.SelectedIndex=8;
        Check(grid.Items.Count==2&&note.Text.Contains("第 4 话"),"简中与简繁双字同组");
        filter.SelectedIndex=9;
        Check(grid.Items.Count==2&&note.Text.Contains("第 5 话"),"繁中可独立查看");
        filter.SelectedIndex=3;
        Check(grid.Items.Count==5,"广告未检出与字幕合格是两个独立结果");
        query.Text="非中文";
        Check(grid.Items.Count==1&&note.Text.Contains("第 2 话"),"字幕关键字可叠加广告筛选");
        query.Clear();filter.SelectedIndex=4;
        Check(grid.Items.Count==0,"换源、未知、未完成均不新增屏蔽");
        var watch=new BangumiWatchPanel();
        Check(Tree(watch).OfType<Button>().Single(b=>b.Name=="WatchInspections") is {Content:"广告与字幕检查…",IsEnabled:true},
            "我的追番可直接进入实片检查，无需先选番或登录");
        w.Close();app.Shutdown();
    }
}
