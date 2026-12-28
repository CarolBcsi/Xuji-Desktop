using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    sealed class EpisodePage(string body):HttpMessageHandler{
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,System.Text.Encoding.UTF8,
                request.Method==HttpMethod.Post?"application/json":"text/html")});
    }
    static int checks;
    static void Check(bool value,string name){
        if(!value)throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {++checks} {name}");
    }
    static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T item)yield return item;
            foreach(var nested in Children<T>(child))yield return nested;
        }
    }
    [STAThread]
    static void Main(string[] args){
        if(args is ["--navigation"]){NavigationCheck();return;}
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-WatchLibrary-").FullName;
        if(args is ["--dialogs",..]){DialogCheck(RuntimePaths.TestDirectory,args.Skip(1).ToArray());return;}
        if(args is ["--shell"]){ShellCheck(RuntimePaths.TestDirectory);return;}
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var db=new Store(RuntimePaths.Database);
        Check(RuntimePaths.Database.StartsWith(RuntimePaths.TestDirectory)&&!CreatorProfile.Exists,"隔离资料目录、空白登录");
        const string first="legacy012",third="legacy123",pending="manual01";
        db.UpsertLibraryShow(first,"星港","星港",[],"");
        db.UpsertLibraryShow(third,"七星 第三季","七星 第三季",[],"");
        db.UpsertLibraryShow(pending,"青山","青山",[],"");
        db.SaveBangumiCalendar([new(401,"StarPort","星港",1,2026),new(402,"Seven S3","七星 第三季",2,2026),new(403,"Sky","青空",3,2026)]);
        db.BindBangumi(first,401);
        db.BindBangumi(third,402);
        db.SetPermission(first,"tracking",true);
        db.SetPermission(first,"download",true);
        db.SetPermission(first,"upload",true);
        db.SetPermission(pending,"tracking",true);
        var board=new SourceWorkspace();
        var win=new Window{Width=960,Height=630,Content=board,Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        void Settle(){
            win.UpdateLayout();win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));win.UpdateLayout();
        }
        void Memory(string state){
            if(args is not ["--memory"])return;
            using var process=System.Diagnostics.Process.GetCurrentProcess();
            Console.WriteLine($"MEMORY {state} working={process.WorkingSet64/1048576.0:F1} MiB private={process.PrivateMemorySize64/1048576.0:F1} MiB managed={GC.GetTotalMemory(false)/1048576.0:F1} MiB");
        }
        void Screenshot(string page){
            if(args is not ["--capture"])return;
            var directory=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"SourceUiCheck")).FullName;
            foreach(var size in new[]{(760,520),(1120,730),(1620,912)}){
                win.Width=size.Item1;win.Height=size.Item2;Settle();
                var surface=new RenderTargetBitmap((int)board.ActualWidth,(int)board.ActualHeight,96,96,PixelFormats.Pbgra32);
                surface.Render(board);
                var image=new PngBitmapEncoder();image.Frames.Add(BitmapFrame.Create(surface));
                using var file=File.Create(Path.Combine(directory,page+"-"+size.Item1+".png"));
                image.Save(file);
            }
            win.Width=960;win.Height=630;Settle();
        }
        T Find<T>(string name) where T:FrameworkElement=>Children<T>(win).Single(x=>x.Name==name);
        void Press(string label){
            var b=Children<Button>(win).Single(b=>b.Content as string==label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
        }
        try{
            win.Show();Settle();
            var grid=Find<DataGrid>("WatchLibrary");
            var tabs=Children<TabControl>(win).Single();
            Memory("watch");
            Screenshot("watch");
            Check(grid.Items.Count==3&&db.BangumiWatchlist().Length==4,"只列三部本地番剧，保留未关联手填项，日历候选不重复");
            var splitButton=Find<Button>("WatchSeriesSplit");
            var mode=Children<Button>(grid.Columns[2].GetCellContent(grid.Items[0])).Single();
            Check(splitButton.IsVisible&&mode.IsVisible&&mode.ActualWidth>=56&&grid.FrozenColumnCount>=3,
                "追番页直接显示分 P 名单及投稿开关旁的模式按钮");
            mode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
            var modeMenu=mode.ContextMenu!;
            Check(modeMenu.IsOpen&&modeMenu.Items.OfType<MenuItem>().Where(m=>m.Name is "PostingSplit" or "PostingNormal")
                .Count(m=>!m.IsEnabled)==2,"独立追番窗口没有已验证账号，菜单不允许扩大授权");
            modeMenu.IsOpen=false;
            splitButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
            Check(!Application.Current.Windows.OfType<SeriesSplitWindow>().Any()&&db.SeriesSplitSettings(99).Length==0,
                "独立追番窗口未核实投稿账号，拒绝设置分 P 名单");
            Check(grid.Columns.Any(c=>c.Header as string=="Bangumi ID")&&!grid.Columns.Any(c=>c.Header as string=="原名单 ID"),"主表不暴露历史来源键");
            Check(!Find<WrapPanel>("SourceContext").IsVisible,"追番页隐藏无关操作来源和季号");
            Check(Find<TextBlock>("WatchCounts").Text.Contains("追踪 2 · 下载 1 · 投稿 1")&&Find<TextBlock>("WatchCounts").Text.Contains("待关联 1"),"统计全库开关，待关联单独显示");
            var downloadState=db.DownloadSummary();
            Check(downloadState is {Tracked:2,Downloads:1,Uploads:1,Bound:1,Unbound:0},"下载状态只统计已开启下载的条目，待关联按开关计算");
            var comparison=db.TrackingComparison(null);
            Check(comparison.Length==2&&comparison.Single(x=>x.Id==first).SubjectLabel=="401"&&
                comparison.Single(x=>x.Id==pending).SubjectLabel=="待关联","全名单更新对照按 Bangumi 编号与库内未关联记录分列");
            var filter=Find<TextBox>("WatchFilter");
            var scope=Find<ComboBox>("WatchScope");
            int[] expectedCounts=[3,2,1,1,1,1,1,0,1];
            for(int i=0;i<expectedCounts.Length;i++){
                scope.SelectedIndex=i;Settle();
                Check(grid.Items.Count==expectedCounts[i],"名单筛选 "+scope.SelectedItem);
            }
            scope.SelectedIndex=1;Settle();
            var batch=Find<Expander>("WatchExtras");
            batch.IsExpanded=true;Settle();Press("选中筛选结果");
            Check(grid.SelectedItems.Count==2&&Find<TextBlock>("WatchSelection").Text.Contains("2 / 2"),"选中全部筛选结果，排除未追踪作品");
            Screenshot("watch-batch");
            scope.SelectedIndex=2;Settle();
            Check(grid.SelectedItems.Count==1&&!Children<Button>(batch).Single(b=>b.Content as string=="开启投稿").IsEnabled,
                "缩小筛选移除隐藏选择且不允许越级开启投稿");
            Press("开启下载");
            Check(db.Shows().Single(s=>s.Id==pending).Download&&db.Shows().Single(s=>s.Id==first).Upload&&
                !db.Shows().Single(s=>s.Id==third).Download&&grid.Items.Count==0,"批量开关只写选中的可见作品，移出已不符合条件的行");
            db.SetPermission(pending,"download",false);board.OpenLibrary();Settle();
            Press("清除筛选");batch.IsExpanded=false;Settle();
            var originalAccent=Find<Button>("WatchSubjectSearch").Background;
            win.Resources["Workspace.Teal"]=Brushes.Teal;Settle();
            Check(Find<Button>("WatchSubjectSearch").Background==Brushes.Teal,"主色变更实时应用到追番入口");
            win.Resources.Remove("Workspace.Teal");Settle();
            Check(Find<Button>("WatchSubjectSearch").Background==originalAccent,"移除局部主题后回到全局主色");
            filter.Text="StarPort";Settle();
            Check(grid.Items.Count==1,"按 Bangumi 原名检索");
            filter.Text="#401";Settle();
            Check(grid.Items.Count==1,"按 Bangumi 编号检索");
            void Toggle(int index,bool value){
                var cell=grid.Columns[index].GetCellContent(grid.Items[0]);
                var box=Children<CheckBox>(cell).Single();
                Check(box.IsEnabled&&box.IsChecked!=value,"开关可操作 "+index);
                box.SetCurrentValue(CheckBox.IsCheckedProperty,value);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Settle();
            }
            UntrackPrompt.Answer(win,false,()=>Toggle(0,false));
            Check(db.Shows().Single(x=>x.Id==first) is {Tracking:true,Download:true,Upload:true}&&
                db.BangumiFor(first)==401,"取消清理保留原追踪、下载、投稿和绑定");
            UntrackPrompt.Answer(win,true,()=>Toggle(0,false));
            var saved=db.Shows().Single(x=>x.Id==first);
            Check(!saved.Tracking&&saved.Download&&!saved.Upload&&db.BangumiFor(first)==401,"关闭追踪保留下载偏好和关联、停止投稿");
            Toggle(0,true);
            Check(db.Shows().Single(x=>x.Id==first) is {Tracking:true,Download:true,Upload:false},"恢复追踪不会恢复投稿");
            db.SetPermission(first,"download",false);
            board.OpenLibrary();Settle();
            Check(Find<TextBlock>("WatchCounts").Text.Contains("下载 0 · 投稿 0"),"再次进入追番页读取最新开关");
            var settings=new DownloadReadiness(2,1,0,1,1,1,0,0,0,true,true,false,false,false,false);
            Check(settings.Next(true,false,false).Contains("本地队列设置")&&settings.Next(true,false,false).Contains("启动已保存的离线队列")&&
                settings.Next(true,false,false).Contains("不投稿")&&(settings with{Paused=true}).Next(true,false,false).Contains("恢复准备"),
                "独立附件接收指引区分离线队列和投稿授权");
            filter.Text="#402";Settle();grid.SelectedIndex=0;
            Press("来源与分集");
            var selector=Find<ComboBox>("SourceShow");
            var season=Find<TextBox>("SourceSeason");
            Check(tabs.SelectedIndex==2&&selector.SelectedValue as string==third&&season.Text=="3","从第三季跳到来源时使用本番核定季号");
            Check(selector.Text.Contains("#402")&&!selector.Text.Contains(third),"选择器使用 Bangumi 编号");
            selector.SelectedValue=first;Settle();
            Check(season.Text=="1","切换番剧不继承上部季号");
            var rice=db.SourceProviders().Single(s=>s.Name=="xfdmnext").Id;
            void Observe(string id,string results,string body){
                db.ImportSourcePage(id,first,1,results);
                db.BindSource(db.SourceCandidates(first,1).Single(h=>h.Source==id),true);
                var hit=db.SourceCandidates(first,1).Single(h=>h.Source==id);
                db.RefreshOnlineEpisodesCoreAsync(hit,true,new EpisodePage(body)).GetAwaiter().GetResult();
            }
            Observe("FSDM","""[{"title":"星港","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""",
                """<html><body><h1>星港</h1><a href="/vodplay/Guard36-1-9.html">第2话</a></body></html>""");
            Observe(rice,"""[{"title":"星港","id":35}]""",
                """{"id":35,"title":"星港","sources":[{"name":"简中","episodes":[{"title":"第2话","id":58}]}]}""");
            Check(db.PreviewDownloads(first,1).Single() is {Status:"本番未开下载",Candidate:""},"关闭本番下载时仍保留可查分集");
            db.SetPermission(first,"download",true);
            tabs.SelectedIndex=0;Settle();
            var sourceTable=Find<DataGrid>("SourceOrder");
            void Grant(string source,bool allow){
                var row=sourceTable.Items.OfType<SourceProvider>().Single(x=>x.Id==source);
                sourceTable.ScrollIntoView(row);Settle();
                var cell=sourceTable.Columns[1].GetCellContent(row);
                var box=Children<CheckBox>(cell).Single();
                box.IsChecked=allow;box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));Settle();
                Check(db.SourceDownloadAllowed(source)==allow&&db.SourceProviders().Single(s=>s.Id==source).Enabled,
                    "只改授权，保留搜索 "+source+" "+allow);
            }
            Grant("FSDM",false);
            Screenshot("order");
            var sourceScope=Find<ComboBox>("SourceScope");
            var sourceSearch=Find<TextBox>("SourceFilter");
            var allSources=db.SourceProviders();
            sourceScope.SelectedIndex=2;Settle();
            Check(sourceTable.Items.Cast<SourceProvider>().SequenceEqual(allSources.Where(p=>p.Enabled&&!p.DownloadAllowed))
                &&!Find<Button>("SourceUp").IsEnabled,"仅搜索筛选与开关一致，不允许在过滤结果中错位调整顺序");
            sourceSearch.Text="番薯";Settle();
            Check(sourceTable.Items.Count==1&&((SourceProvider)sourceTable.Items[0]).Id=="FSDM","中文别名与授权范围组合筛选");
            sourceSearch.Clear();sourceScope.SelectedIndex=5;Settle();
            var excluded=PlaybackLineBlocklist.Read().Select(x=>x.Source).ToHashSet();
            Check(sourceTable.Items.Count>0&&sourceTable.Items.Cast<SourceProvider>().SequenceEqual(allSources.Where(p=>excluded.Contains(p.Id))),
                "黑名单筛选显示具有被屏蔽线路的来源");
            Screenshot("order-blocked");
            sourceScope.SelectedIndex=1;Settle();
            Check(sourceTable.Items.Cast<SourceProvider>().SequenceEqual(allSources.Where(p=>db.DownloadRestriction(p)=="")),
                "已授权待核验排除停用、待适配和暂停的来源");
            Find<Button>("SourceReset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Settle();
            Check(sourceTable.Items.Count==allSources.Length&&db.SourceProviders().SequenceEqual(allSources),
                "清除筛选恢复全局顺序和授权，不更改数据库");
            tabs.SelectedIndex=2;Settle();Screenshot("search");
            tabs.SelectedIndex=3;Settle();
            Screenshot("episodes");
            var episodes=Find<DataGrid>("SourceEpisodes");
            string Cell(int index)=>((TextBlock)episodes.Columns[index].GetCellContent(episodes.Items[0])).Text;
            Check(Find<TextBlock>("SourcePolicy").Text.Contains("检索首选 番薯")&&
                Cell(1).Contains("番薯")&&Cell(2)=="仅搜索"&&Cell(3).Contains("稀饭"),"保留番薯检索首选，允许稀饭自动下载");
            Check(episodes.Items.OfType<SourceRoute>().SequenceEqual(db.SourceRoutes(first,1)),"权限投影不改手动线路和回执身份");
            db.PinSource(first,1,"FSDM");
            tabs.SelectedIndex=2;Settle();tabs.SelectedIndex=3;Settle();
            Check(Cell(2)=="仅搜索"&&Cell(3)=="暂无"&&Find<TextBlock>("SourcePolicy").Text.Contains("仅搜索"),"固定到仅搜索的来源时无自动候选");
            db.PinSource(first,1,"");
            tabs.SelectedIndex=0;Settle();Grant("FSDM",true);tabs.SelectedIndex=3;Settle();
            Check(Cell(2).Contains("待验片")&&Cell(3).Contains("番薯"),"恢复授权后番薯重回自动候选，未声称已下载");
            using(var isolated=new SqliteConnection("Data Source="+RuntimePaths.Database+";Pooling=False")){
                isolated.Open();
                using var hold=isolated.CreateCommand();
                hold.CommandText="INSERT INTO online_watch_hold(host,since) VALUES('www.fsdm03.com',0)";
                hold.ExecuteNonQuery();
                tabs.SelectedIndex=2;Settle();tabs.SelectedIndex=3;Settle();
                Check(db.OnlineWatchHolds().Contains("www.fsdm03.com")&&Cell(2).Contains("暂不可用")&&Cell(3).Contains("稀饭"),
                    "保留暂停站点的已查分集，原因缺失显示暂不可用，自动候选跳过待复核来源");
                hold.CommandText="DELETE FROM online_watch_hold WHERE host='www.fsdm03.com'";
                hold.ExecuteNonQuery();
            }
            db.SetSourceDownload("FSDM",false);
            tabs.SelectedIndex=2;Settle();
            var originalHit=Find<DataGrid>("SourceHits");
            Check(((TextBlock)originalHit.Columns[1].GetCellContent(originalHit.Items[0])).Text=="仅搜索","重进搜索读取另一窗口更新的下载授权");
            db.SetSourceDownload("FSDM",true);
            tabs.SelectedIndex=3;Settle();
            foreach(var size in new[]{(760,520),(1024,650)}){
                win.Width=size.Item1;win.Height=size.Item2;Settle();
                Check(episodes.ActualHeight>=90&&episodes.ActualWidth>540&&Cell(3).Contains("番薯"),
                    $"{size} 来源追踪表可见 {episodes.ActualWidth:F0} × {episodes.ActualHeight:F0}");
                Check(episodes.Columns[0].ActualWidth>=46&&episodes.Columns[2].ActualWidth>=120&&
                    episodes.Columns[3].ActualWidth>=148&&Cell(0)=="2",$"{size} 集号、权限、候选保持可读");
            }
            db.SetPermission(first,"download",false);
            board.OpenBangumi();Settle();
            Screenshot("calendar");
            Check(Find<DataGrid>("BgmRows").Items.Count==3&&!Find<WrapPanel>("SourceContext").IsVisible,"日历展示全部条目并隐藏无关控件");
            db.SaveBangumiCalendar([new(404,"Tofu","豆腐",5,2026)]);
            board.OpenBangumi();Settle();
            Check(Find<DataGrid>("BgmRows").Items.Count==4,"重新访问日历读取新增条目");
            var diff=new TrackingDifferenceWindow{Owner=win,Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            try{
                // Exercise only the Loaded handler. Do not show the dialog or
                // start its ContentRendered handler that scans local files.
                diff.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                var audit=(Button)typeof(TrackingDifferenceWindow).GetField("audit",System.Reflection.BindingFlags.NonPublic|
                    System.Reflection.BindingFlags.Instance)!.GetValue(diff)!;
                Check(audit.Visibility==Visibility.Collapsed&&audit.Content as string=="查看逐集进度","独立窗口不提供旧快照统计入口");
            }finally{diff.Close();}
            board.OpenLibrary();Settle();filter.Clear();
            Memory("five-pages");
            if(args is ["--memory"]){
                for(int round=1;round<=5;round++){
                    for(int tab=0;tab<5;tab++){tabs.SelectedIndex=tab;Settle();}
                    Memory("round-"+round);
                }
            }
            foreach(var size in new[]{(760,520),(1024,650),(1600,890)}){
                win.Width=size.Item1;win.Height=size.Item2;Settle();
                Check(grid.IsVisible&&grid.ActualHeight>=80&&grid.ActualWidth>520,$"{size} 保留表格 {grid.ActualWidth:F0} × {grid.ActualHeight:F0}");
                Check(grid.Columns.Take(3).All(c=>c.ActualWidth>=50)&&grid.Columns[4].ActualWidth>=100,"三项权限和编号不被其他列挤窄");
            }
            Check(db.Control().Intent=="stopped"&&db.Intakes().Count==0&&!db.Submissions().Any()&&!CreatorProfile.Exists,"未启动下载、登录或投稿，未访问正式资料库");
            var report=new SourceInspectionWindow(new(first,"星港 · #401",1,"直连",DateTimeOffset.Now,[
                new("原站 FSDM","唯一精确匹配","线路 2 已读到 3 集，简中。",3){Simplified=[1,2,3]},
                new("xfdmnext","唯一精确匹配","主线路 2 集，简繁。",2){Simplified=[2]},
                new("AniCh","同名匹配","季号待核对，3 条分集记录。",3){ExactTitle="星港"},
                new("七色动漫","站点要求验证","请按站点提示完成验证。"),
                new("AGE动漫","超时","分集获取超时。"),new("MX动漫","已停用","未发起请求。")
            ])){Opacity=0,ShowInTaskbar=false,ShowActivated=false,Width=800,Height=522};
            report.Show();report.UpdateLayout();Settle();
            var results=Children<DataGrid>(report).Single();
            var resultFilter=Children<ComboBox>(report).Single();
            var stats=Children<TextBlock>(report).Single(b=>b.Name=="InspectionSummary").Text;
            Check(results.Items.Count==6&&stats.Contains("已读分集 3")&&stats.Contains("含简中 2")&&stats.Contains("需要验证 1"),
                "来源检测报告按实际反馈分类，不将分集信息标作已下载");
            if(args is ["--capture"]){
                var frame=(FrameworkElement)report.Content;
                var output=new RenderTargetBitmap((int)frame.ActualWidth,(int)frame.ActualHeight,96,96,PixelFormats.Pbgra32);
                output.Render(frame);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(output));
                using var file=File.Create(Path.Combine(Path.GetTempPath(),"SourceUiCheck","inspection-800.png"));
                encoder.Save(file);
            }
            resultFilter.SelectedIndex=2;Settle();Check(results.Items.Count==2,"检测结果筛选含简中");
            resultFilter.SelectedIndex=3;Settle();Check(results.Items.Count==1&&Children<TextBlock>(report)
                .Single(t=>t.Name=="InspectionDetail").Text.Contains("七色动漫"),"验证提示和对应的来源一致");
            resultFilter.SelectedIndex=0;Children<TextBox>(report).Single(t=>t.Name=="InspectionFilter").Text="AniCh";Settle();
            Check(results.Items.Count==1&&Children<Button>(report).Single(b=>b.Name=="InspectionAniCh").IsVisible,"AniCh 线路入口保留");
            report.Close();
        }finally{win.Close();}
    }
}
