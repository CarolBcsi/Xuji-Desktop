using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    [STAThread] static void Main(){
        var dir=Directory.CreateTempSubdirectory("Xuji-PlaybackLineUi-").FullName;
        RuntimePaths.TestDirectory=dir;
        Console.WriteLine(dir);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        using var db=new Store(RuntimePaths.Database);
        db.RefreshAnimeFlowDirectory(AnimeFlowUpstreamTracker.BundledSources());
        var initial=db.SourceProviders();
        string mx=initial.Single(p=>p.Name=="MX动漫").Id;
        string other=initial.Single(p=>p.Name=="动漫巴士").Id;
        var path=Path.Combine(dir,"playback-blocklist.json");
        var defaults=PlaybackLineBlocklist.Defaults();
        Check(PlaybackLineBlocklist.Read().SequenceEqual(defaults)&&!File.Exists(path),"默认只读，不预建个人文件");
        var entry=Find<Button>(new SourceWorkspace(),"EditPlaybackLines");
        Check(entry.Content?.ToString()=="线路黑名单…","多源追番入口");
        var editor=new PlaybackLineWindow(db,mx,SourceWorkspace.Friendly);
        T Control<T>(string name)where T:FrameworkElement=>Find<T>(editor,name);
        void Click(string name){
            var button=Control<Button>(name);
            CheckEnabled(button);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Fill(string id,string line,string reason){
            Control<ComboBox>("RuleSource").SelectedValue=id;
            Control<TextBox>("RuleLine").Text=line;
            Control<TextBox>("RuleReason").Text=reason;
        }
        void Select(int index)=>Control<DataGrid>("BlockedLines").SelectedIndex=index;
        int Count()=>Control<DataGrid>("BlockedLines").Items.Count;
        string Message()=>Control<TextBlock>("RuleStatus").Text;
        Check(Count()==defaults.Length&&Control<TextBox>("RuleLine").Text=="高清","回显当前来源与默认规则");
        Snapshot(editor,dir,"defaults.png");
        Fill(other,"高清","同名但不同来源");Click("SaveRules");
        Check(!editor.Saved&&!File.Exists(path)&&Message().Contains("尚未加入列表"),"编辑框未应用时不虚报已保存");
        Click("AddRule");
        Check(Count()==defaults.Length+1&&!File.Exists(path),"添加只修改草稿，不影响其他来源");
        Click("DismissRules");
        Check(!File.Exists(path)&&PlaybackLineBlocklist.Read().SequenceEqual(defaults),"关闭不保存");
        var unavailable=new PlaybackLineRule("FormerProvider","旧线","已下架");
        File.WriteAllText(path,JsonSerializer.Serialize(defaults.Append(unavailable)));
        editor=new PlaybackLineWindow(db,mx);
        var concurrent=new PlaybackLineWindow(db,mx);
        Fill(other,"高清","同名但不同来源");Click("AddRule");
        Fill(other,"高清","重复");Click("AddRule");
        Check(Count()==defaults.Length+2&&Message().Contains("已有同名"),"拒绝重复");
        Fill(mx,"高 清 线路3","不允许重复别名");Click("AddRule");
        Check(Count()==defaults.Length+2&&Message().Contains("已有同名"),"拒绝同源线路等价写法");
        Fill(other,"备用线路","当天无法播放");Click("UpdateRule");Click("SaveRules");
        var saved=PlaybackLineBlocklist.Read();
        Check(editor.Saved&&Message().Contains("已保存")&&saved.Contains(unavailable)&&
            saved.Contains(new(other,"备用线路","当天无法播放"))&&saved.Contains(defaults[0]),"保存回读，保留下架来源");
        Check(PlaybackLineBlocklist.Listed(other,"备用线路")&&!PlaybackLineBlocklist.Listed(mx,"备用线路"),"仅指定来源生效");
        Snapshot(editor,dir);
        var original=editor;editor=concurrent;
        Click("RemoveRule");Click("SaveRules");
        Check(Message().Contains("另一窗口")&&PlaybackLineBlocklist.Read().SequenceEqual(saved),"旧窗口不能覆盖更新");
        editor.Close();editor=original;
        Select(0);Click("RemoveRule");Click("SaveRules");
        Check(!PlaybackLineBlocklist.Listed(mx,"高清")&&PlaybackLineBlocklist.Listed(other,"备用线路"),"移除一条，其他规则不变");
        Click("DefaultRules");Click("SaveRules");
        Check(PlaybackLineBlocklist.Listed(mx,"高清")&&PlaybackLineBlocklist.Read().Contains(unavailable)&&
            PlaybackLineBlocklist.Listed(other,"备用线路"),"恢复默认并保留自定义规则");
        var snapshot=PlaybackLineBlocklist.Read();
        Fill(other,"暂停测试","队列运行时禁止保存");Click("AddRule");
        db.StartDrill();Click("SaveRules");
        Check(Message().Contains("停止队列")&&PlaybackLineBlocklist.Read().SequenceEqual(snapshot),"运行中拒绝保存");
        db.Stop();editor.Close();
        var final=new PlaybackLineWindow(db,other);
        Check(Find<TextBox>(final,"RuleLine").Text=="线路1","同一来源有多条时，先定位该来源首条默认规则");
        Find<DataGrid>(final,"BlockedLines").SelectedIndex=Array.FindIndex(snapshot,x=>x.Source==other&&x.Line=="备用线路");
        Check(Find<TextBox>(final,"RuleLine").Text=="备用线路"&&Find<TextBox>(final,"RuleReason").Text=="当天无法播放","重新打开准确回显");
        final.Close();
        Check(JsonSerializer.Serialize(initial)==JsonSerializer.Serialize(db.SourceProviders()),"来源目录、排序和授权不变");
        var primary=initial.Take(2).Select(p=>p.Id).ToArray();
        Check(initial[0].Id=="FSDM"&&initial[1].Name=="xfdmnext"&&
            initial.Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(primary),"默认仅番薯、稀饭可下载");
        db.EnableSource(mx,true);
        db.SetSourceDownload(mx,true);
        db.SetSourceDownload("AniCh",true);
        db.MoveSource(primary[0],1);
        db.SetSourceDownload(primary[1],false);
        db.EnableSource(primary[1],false);
        var before=db.SourceProviders();
        var screen=new MultiSourceWindow(false,true);
        var button=Find<Button>(screen,"OnlyPrimaryDownloads");
        var banner=Find<TextBlock>(screen,"ActiveDownloads");
        Check(Tree(screen).OfType<TabControl>().First().SelectedIndex==0&&banner.Text.Contains("MX动漫"),"来源快捷方式直接展示当前实际下载范围");
        db.SetSourceDownload("AniCh",false);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourceDownloadAllowed(mx)&&!db.SourceDownloadAllowed("AniCh"),"旧页面不覆盖其他窗口刚改的授权");
        screen.Close();
        db.SetSourceDownload("AniCh",true);
        screen=new MultiSourceWindow(false,true);
        button=Find<Button>(screen,"OnlyPrimaryDownloads");
        banner=Find<TextBlock>(screen,"ActiveDownloads");
        db.StartDrill();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourceDownloadAllowed(mx)&&db.SourceDownloadAllowed("AniCh"),"运行时禁止切换双源");
        db.Stop();
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!db.SourceDownloadAllowed(primary[1])&&!db.SourceProviders().Single(p=>p.Id==primary[1]).Enabled,
            "双源按钮不恢复人工关闭的稀饭");
        screen.Close();
        db.EnableSource(primary[1],true);
        db.SetSourceDownload(primary[1],true);
        screen=new MultiSourceWindow(false,true);
        button=Find<Button>(screen,"OnlyPrimaryDownloads");
        banner=Find<TextBlock>(screen,"ActiveDownloads");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var after=db.SourceProviders();
        Check(after.Where(p=>p.Enabled&&p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(primary)&&
            after.Take(2).Select(p=>p.Id).SequenceEqual(primary)&&after.All(p=>p.DownloadAllowed==primary.Contains(p.Id))&&
            banner.Text.Contains("番薯")&&banner.Text.Contains("稀饭")&&!banner.Text.Contains("MX动漫"),"一键恢复双源顺序和权限，实时显示");
        Check(after.Skip(2).SequenceEqual(before.Skip(2).Select(p=>p with{DownloadAllowed=false}))&&
            PlaybackLineBlocklist.Read().SequenceEqual(snapshot),"保留其他站点的搜索、顺序、规则和广告黑名单");
        Check(!db.UsePrimaryDownloads(after),"再次应用无变化");
        using(var verify=new Store(RuntimePaths.Database))
            Check(verify.SourceProviders().SequenceEqual(after)&&!verify.SourceDownloadAllowed("AniCh"),"重开只允许两站");
        CaptureOrder(screen,dir,1030,650);
        CaptureOrder(screen,dir,760,520);
        screen.Close();
        db.EnableSource("AniCh",false);
        screen=new MultiSourceWindow(false,true);
        var three=Find<Button>(screen,"PrimaryAndAniChDownloads");
        db.SetSourceDownload(mx,true);
        three.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourceDownloadAllowed(mx)&&!db.SourceDownloadAllowed("AniCh"),"三源按钮拒绝覆盖另一窗口的新设置");
        screen.Close();
        screen=new MultiSourceWindow(false,true);
        three=Find<Button>(screen,"PrimaryAndAniChDownloads");
        db.StartDrill();
        three.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourceDownloadAllowed(mx)&&!db.SourceDownloadAllowed("AniCh"),"运行中不切换到三源");
        db.Stop();
        three.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!db.SourceDownloadAllowed("AniCh")&&!db.SourceProviders().Single(p=>p.Id=="AniCh").Enabled,
            "三源按钮不恢复人工关闭的 AniCh");
        screen.Close();
        db.EnableSource("AniCh",true);
        screen=new MultiSourceWindow(false,true);
        three=Find<Button>(screen,"PrimaryAndAniChDownloads");
        three.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string[] triple=[..primary,"AniCh"];
        var configured=db.SourceProviders();
        Check(configured.Take(3).Select(p=>p.Id).SequenceEqual(triple)&&
            configured.Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(triple)&&
            triple.All(db.SourceDownloadAllowed)&&PlaybackLineBlocklist.Read().SequenceEqual(snapshot),
            "三源按钮启用并仅授权番薯、稀饭和 AniCh，保留黑名单");
        Check(Find<TextBlock>(screen,"SourceStatus").Text.Contains("简中"),"应用三源时说明 AniCh 简中优先");
        screen.Close();
        screen=new MultiSourceWindow(false,true);
        var active=Find<TextBlock>(screen,"ActiveDownloads").Text;
        Check(active.Contains("番薯 → 稀饭 → AniCh")&&!active.Contains("MX动漫")&&
            ((SourceProvider[])Find<DataGrid>(screen,"SourceOrder").ItemsSource).SequenceEqual(configured),
            "重开后从保存设置回显三源顺序和授权");
        CaptureOrder(screen,dir,1030,650,"triple");
        CaptureOrder(screen,dir,760,520,"triple");
        Find<Button>(screen,"OnlyPrimaryDownloads").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourceProviders().Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(primary)&&
            !Find<TextBlock>(screen,"ActiveDownloads").Text.Contains("AniCh"),"可从三源一键切回原双源");
        var all=Find<Button>(screen,"UseAllAdaptedSources");
        Check(all.IsVisible&&all.Content is "启用全部适配来源（简中优先）","在来源顺序页直接选择全部适配来源");
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(db.SourcePoolActive()&&Find<TextBlock>(screen,"ActiveDownloads").Text.Contains("全源")&&
            db.SourceProviders().Where(p=>p.Enabled&&p.DownloadAllowed).Take(3).Select(x=>x.Id).SequenceEqual(triple)&&
            PlaybackLineBlocklist.Read().SequenceEqual(snapshot),"全源开关优先三站并保留用户的黑名单");
        CaptureOrder(screen,dir,760,520,"all");
        Check(Find<Button>(screen,"InspectPlaybackLines") is {IsVisible:true,Content:"线路检测…"}&&
            Find<Button>(screen,"EditPlaybackLines").IsVisible,"窄窗保留线路检测和黑名单入口");
        var savedPool=db.SourceProviders();
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!db.SourcePoolActive()&&db.SourceProviders().SequenceEqual(savedPool),"停止自动扩展不撤授权");
        all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Find<Button>(screen,"OnlyPrimaryDownloads").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!db.SourcePoolActive()&&db.SourceProviders().Where(p=>p.DownloadAllowed).Select(p=>p.Id).SequenceEqual(primary),
            "双源按钮关闭全源模式");
        screen.Close();
        app.Shutdown();
    }
    static void CaptureOrder(Window window,string dir,int width,int height,string prefix="sources"){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("缺少隔离资料目录");
        window.Width=width;window.Height=height;
        if(!window.IsVisible){
            window.Opacity=0;window.ShowActivated=false;window.ShowInTaskbar=false;window.Show();
        }
        var root=(FrameworkElement)window.Content;
        root.UpdateLayout();
        root.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();
        var grid=Find<DataGrid>(root,"SourceOrder");
        Check(grid.IsVisible&&grid.ActualHeight>=90&&grid.ActualHeight<height&&root.ActualWidth<=width+1,
            $"来源表格 {width}×{height} 在实际窗口内显示，高度 {grid.ActualHeight:F0}");
        // Render at the measured size. Scaling a VisualBrush to the requested
        // rectangle can hide overflowing controls and distort text.
        var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(dir,$"{prefix}-{width}.png"));
        png.Save(output);
    }
    static void Snapshot(Window window,string dir,string filename="editor.png"){
        var root=(FrameworkElement)window.Content;
        var size=new Size(812,480);
        root.Measure(size);root.Arrange(new Rect(size));root.UpdateLayout();
        root.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        root.UpdateLayout();
        Check(Find<DataGrid>(root,"BlockedLines").Columns.All(c=>c.ActualWidth>=130),"三列宽度足够显示来源和线路");
        var image=new RenderTargetBitmap(812,480,96,96,PixelFormats.Pbgra32);
        image.Render(root);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Path.Combine(dir,filename));
        png.Save(output);
    }
    static IEnumerable<DependencyObject> Tree(DependencyObject root){
        yield return root;
        foreach(var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach(var part in Tree(child))yield return part;
    }
    static T Find<T>(DependencyObject root,string name)where T:FrameworkElement=>
        Tree(root).OfType<T>().Single(c=>c.Name==name);
    static void CheckEnabled(Button button){
        if(!button.IsEnabled)throw new InvalidOperationException("按钮不可用 "+button.Name);
    }
    static void Check(bool ok,string label){
        if(!ok)throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
    }
}
