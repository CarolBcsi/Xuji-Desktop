using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // Render actual workspace controls, without starting the app session,
    // restoring a login, exposing a command pipe or creating a Worker.
    sealed class IsolatedApp:App {protected override void OnStartup(StartupEventArgs e){}}
    static void ShellCheck(string root){
        var app=new IsolatedApp{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        typeof(App).GetProperty("LocalStart",access)!.SetValue(app,true);
        Check(app.LocalStart&&RuntimePaths.Database.StartsWith(root)&&!CreatorProfile.Exists,"禁用登录和会话恢复，使用独立资料");
        using var db=new Store(RuntimePaths.Database);
        for(int i=1;i<=14;i++){
            var entry=new BangumiEntry(125030+i,"Star Harbor "+i,i==1?"星港假期":"星港特别篇 · 第 "+i+" 季",2,2026);
            db.SaveBangumiCalendar([entry]);
            string key=db.TrackBangumi(entry);
            db.SetPermission(key,"download",true);db.SetPermission(key,"upload",true);
            db.UpsertLibraryShow(key,entry.Chinese,entry.Chinese,["别名"+i],(120300+i).ToString());
            if(i==1){
                db.SaveProof(db.Shows().Single(s=>s.Id==key),1,entry.Id,
                    Enumerable.Range(1,12).Select(n=>new CalendarEpisode(n,n,$"2026-10-{n:00}")).ToArray(),
                    [new SourceCheck("稀饭","精确","已读取",10){Numbers=Enumerable.Range(1,10).ToArray()}]);
            }
        }
        db.OnlineWatchHolds();
        using(var cx=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            cx.Open();using var cmd=cx.CreateCommand();
            cmd.CommandText="INSERT INTO online_watch_hold VALUES('www.fsdm03.com',1),('api.xifanacg.com',2)";
            cmd.ExecuteNonQuery();
        }
        var shell=new MainWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        Console.WriteLine("CAPTURE "+root);
        CheckDetails();
        void Settle(Window w){
            w.UpdateLayout();w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));w.UpdateLayout();
        }
        var layoutIssues=new List<string>();
        void Capture(Window w,string page,int width){
            Settle(w);
            var body=(FrameworkElement)w.Content;
            var margin=body.Margin;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth+margin.Left+margin.Right),
                (int)Math.Ceiling(body.ActualHeight+margin.Top+margin.Bottom),96,96,PixelFormats.Pbgra32);
            var bg=new DrawingVisual();
            using(var dc=bg.RenderOpen())dc.DrawRectangle(w.Background,null,new Rect(0,0,bitmap.Width,bitmap.Height));
            bitmap.Render(bg);
            bitmap.Render(body);
            var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file=File.Create(Path.Combine(root,$"{page}-{width}.png"));png.Save(file);
            var grid=Children<DataGrid>(body).First(g=>g.IsVisible);
            var columns=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).ToArray();
            var inner=Children<ScrollViewer>(grid).First();
            Check(grid.ActualHeight>=85,$"{page}-{width} 可见列表高度 {grid.ActualHeight:F0}，{columns.Length} 列");
            if(inner.ScrollableWidth>1)layoutIssues.Add($"{page} {width} 表格水平溢出 {inner.ScrollableWidth:F1}");
            if(grid.Name=="WatchLibrary"&&grid.Columns[8].Visibility!=Visibility.Visible)layoutIssues.Add("缺失更新集数列");
            DependencyObject scope=grid.Name switch{
                "Shows"=>grid.Parent is FrameworkElement p?p.Parent:body,
                "LiveRows"=>shell.LiveEpisodes,
                "DownloadWaitRows"=>Children<DownloadWaitPanel>(body).Single(),
                "SubjectResults"=>body,
                _=>(SourceWorkspace)shell.SourceHost.Content
            };
            foreach(var b in Children<Button>(scope).Where(b=>b.IsVisible&&b.Content is string)){
                foreach(var block in Children<TextBlock>(b)){
                    if(block.DesiredSize.Width>block.ActualWidth+1)
                        layoutIssues.Add($"{page} {width} 按钮「{b.Content}」文字截断");
                }
            }
        }
        var lookup=new SubjectSearchWindow("星港",null,(_,_,_,_,_)=>Task.FromResult(new SubjectPage(
            Enumerable.Range(1,14).Select(i=>new SubjectHit(new(135060+i,"Stars "+i,"星港太空站 第 "+i+" 季",2,2026),"2026-10-01"){Format="动画 · TV"}).ToArray(),14,0))){
            ShowActivated=false,ShowInTaskbar=false,Opacity=0
        };
        void Page(string key){
            typeof(MainWindow).GetMethod("NavigatePage",access)!.Invoke(shell,[key]);Settle(shell);
        }
        try{
            shell.Show();
            lookup.Show();Settle(lookup);
            Children<Button>(lookup).Single(b=>b.Name=="SubjectFind").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(lookup);
            var results=Children<DataGrid>(lookup).Single(g=>g.Name=="SubjectResults");
            Check(results.Items.Count==14,"备选追踪使用离线查询结果");
            results.SelectedIndex=0;
            foreach(var (width,height) in new[]{(900,600),(1240,810),(1707,1019),(1707,1067)}){
                shell.WindowStyle=width>=1707?WindowStyle.None:WindowStyle.SingleBorderWindow;
                shell.Width=width;shell.Height=height;Settle(shell);
                var suffix=height==1067?"-full":"";
                lookup.WindowStyle=shell.WindowStyle;lookup.Width=width;lookup.Height=height;
                Capture(lookup,"manual"+suffix,width);
                Page("追番库");Capture(shell,"library"+suffix,width);
                Check(shell.Shows.Columns[2].Visibility==Visibility.Collapsed&&shell.Shows.Columns[5].Visibility==Visibility.Visible,
                    "本地名重复时折叠，保留有值的别名");
                Page("多源追番与自动下载");
                var sources=(SourceWorkspace)shell.SourceHost.Content;
                var tabs=Children<TabControl>(sources).Single();
                foreach(var (index,page) in new[]{(4,"watch"),(1,"calendar"),(0,"order"),(2,"search"),(3,"episodes")}){
                    tabs.SelectedIndex=index;
                    Capture(shell,page+suffix,width);
                    if(index==4&&width==900){
                        var hosts=Children<ComboBox>(sources).Single(c=>c.Name=="WatchHeldHosts");
                        Check(hosts.Items.Contains("api.xifanacg.com")&&hosts.Items.Contains("www.fsdm03.com"),
                            "两条受限目录均可选择，不依赖来源排序");
                        hosts.SelectedItem="api.xifanacg.com";Settle(shell);
                        Check(hosts.SelectedItem is "api.xifanacg.com"&&hosts.ToolTip is string caption&&
                            caption.Contains("稀饭动漫")&&caption.Contains("api.xifanacg.com")&&
                            Children<TextBlock>(hosts).Any(t=>t.Text==caption),"暂停选择显示来源中文名，复核身份仍为原始主机");
                    }
                    if(index==3&&width==900){
                        var all=Children<CheckBox>(sources).Single(c=>c.Name=="AllRouteDetails");
                        var routes=Children<DataGrid>(sources).Single(g=>g.Name=="SourceEpisodes");
                        Check(all.IsVisible&&routes.Columns.Any(c=>c.Visibility==Visibility.Collapsed),"小窗默认显示关键列");
                        all.IsChecked=true;all.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Settle(shell);
                        Check(routes.Columns.All(c=>c.Visibility==Visibility.Visible),"小窗可展开全部分集来源列");
                        all.IsChecked=false;all.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Settle(shell);
                    }
                }
                Page("实际逐集进度");
                var rows=Children<DataGrid>(shell.LiveEpisodes).Single(g=>g.Name=="LiveRows");
                for(int i=0;i<150&&rows.Items.Count==0;i++){
                    var frame=new DispatcherFrame();
                    var tick=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(25)};
                    tick.Tick+=(_,_)=>{tick.Stop();frame.Continue=false;};tick.Start();Dispatcher.PushFrame(frame);
                }
                Check(rows.Items.Count==12,"隔离逐集页载入排期");
                Check(new[]{3,4,5,7}.All(i=>rows.Columns[i].Visibility==Visibility.Collapsed)&&
                    rows.Columns[2].Visibility==Visibility.Visible,"没有原片、成片、回执和入集记录时保留有效来源与进度");
                Capture(shell,"live"+suffix,width);
                Page("下载等待");
                var waiting=Children<DownloadWaitPanel>(shell).Single(x=>x.IsVisible);
                var jobs=Children<DataGrid>(waiting).Single(x=>x.Name=="DownloadWaitRows");
                var limit=DateTime.UtcNow.AddSeconds(4);
                while(jobs.ItemsSource==null&&DateTime.UtcNow<limit){Thread.Sleep(10);Settle(shell);}
                var now=DateTimeOffset.Now;
                var local=db.Shows().First(x=>x.Site=="星港假期");
                var delayed=Enumerable.Range(1,10).Select(n=>new DownloadWaitRow("FSDM",local.Id,local.Id,1,n,
                    "缺集","等待查集",now.AddMinutes(-n),TimeSpan.FromMinutes(n),0,"—",null)).ToArray();
                waiting.Display(new(delayed,new Dictionary<string,int>()),WorkNames.Read(db));
                Settle(shell);
                Check(jobs.Columns[4].Visibility==Visibility.Collapsed&&jobs.Columns[5].Visibility==Visibility.Collapsed&&
                    Children<TextBlock>(jobs).Any(t=>t.Text=="星港假期"),"下载等待首次加载显示番名，空原因与无重试列隐藏");
                jobs.SelectedIndex=1;
                var original=delayed[1];
                var retry=delayed.Select(x=>x==original?x with{Reason="来源有频率限制，按服务端时间等待",RetryAt=now.AddMinutes(5)}:x).ToArray();
                waiting.Display(new(retry,new Dictionary<string,int>()),WorkNames.Read(db));
                Settle(shell);
                Check(jobs.Columns[4].Visibility==Visibility.Visible&&jobs.SelectedIndex==1,
                    "下载等待刷新恢复原因列并保留选中集");
                var detail=Children<TextBlock>(waiting).Single(x=>x.Name=="DownloadWaitDetail");
                Check(detail.Text.Contains(retry[1].Retry)&&detail.Text.Contains(retry[1].Reason)&&detail.Text.Contains("星港假期"),
                    "窄窗隐藏重试时间列时，选中分集仍可读到完整原因和时间");
                Capture(shell,"download"+suffix,width);
            }
            Check(db.Control().Intent=="stopped"&&db.Jobs().Count==0&&!CreatorProfile.Exists,"仅核对布局，未启动主队列");
            Check(layoutIssues.Count==0,"主表可见且按钮完整 "+string.Join("、",layoutIssues));
        }finally{lookup.Close();shell.AllowSessionExit();shell.Close();app.Shutdown();}
    }
}
