using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void DialogCheck(string root,string[] options){
        var app=new IsolatedApp{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        typeof(App).GetProperty("LocalStart",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(app,true);
        Check(app.LocalStart&&RuntimePaths.Database.StartsWith(root)&&!CreatorProfile.Exists,"独立临时资料，无账号、会话和命令管道");
        Console.WriteLine("CAPTURE "+root);
        using var db=new Store(RuntimePaths.Database);
        var folders=new MediaFolders(Path.Combine(root,"素材"),Path.Combine(root,"成片"));
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        Directory.CreateDirectory(folders.Download);
        Check(TrackedLocalFiles.Locate()==folders.Download&&db.Control().Intent=="stopped","测试素材目录与用户资料隔离");
        const string title="星港假期与巡航纪行特别篇 海岛上的夏日回忆和再次相遇的朋友们";
        var subjects=Enumerable.Range(1,10).Select(i=>new BangumiEntry(125030+i,"Stars "+i,title+" · "+i,i%7+1,2026)).ToArray();
        db.SaveBangumiCalendar(subjects);
        var shows=subjects.Select(e=>db.TrackBangumi(e)).ToArray();
        foreach(var key in shows)db.SetPermission(key,"download",true);
        string show=shows[0];
        int id=subjects[0].Id;
        db.UpsertLibraryShow("legacy01",title,title,[],"");
        int[] episodes=Enumerable.Range(1,12).ToArray();
        var sources=db.SourceProviders();
        var observed=DateTimeOffset.UtcNow.AddMinutes(-2);
        var detail=new SiteDetail(show,subjects[0].Chinese,1,"日本",2,"ok",episodes,[1,2],[],[],[]);
        db.RecordScan(new("FSDM","main",observed,[1,2,3,4,5,6,7],[detail]),observed);
        db.ConfirmDiscovery("FSDM",show,1,observed);
        db.ImportSourcePage("FSDM",show,1,$$"""[{"title":"{{subjects[0].Chinese}}","link":"https://fixture.invalid/watch/1"}]""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var feed=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),
            $"<rss version=\"2.0\"><channel><title>{subjects[0].Chinese}</title>"+
            string.Join("",episodes.Select(n=>$"<item><title>第{n}话</title><enclosure type=\"video/mp4\" url=\"https://fixture.invalid/{n}.mp4\"/></item>"))+
            "</channel></rss>",true);
        Check(feed.Status=="ok"&&db.ReadRouteReview(show,1).Rows.Length==12,"仅用本地 XML 载入 12 集路线与附件元数据");
        db.SaveProof(db.Shows().Single(s=>s.Id==show),1,id,
            episodes.Select(n=>new CalendarEpisode(n,n,$"2026-10-{n:00}")).ToArray(),
            [new SourceCheck("稀饭","精确","已读取",10){Numbers=episodes[..10]}]);
        var sheet=db.ReadWeek(1);
        var selected=sheet.Rows.Where(r=>r.Bound).Take(4).ToArray();
        Check(selected.Length>1,"整周名单已载入长番名与多集测试数据");
        var lines=episodes.Select(n=>new WeekReceiptLine(show,1,title,n,"稀饭","第一线路 · 高清简中","缺集",$"StarHarbor_S1_E{n:00}.mp4",true,false,false,"本机未见附件")).ToArray();
        var receiving=new WeekReceiving(sheet,selected,lines,"local");
        var route=episodes.Select(n=>new SourceRoute(show,1,n,"FSDM","番薯动漫",title,"local",3,true){Original=n,Line="正片 · 简体字幕"}).ToArray();
        var candidate=new SourceCandidate(show,1,"FSDM","番薯动漫",title,"https://www.fsdm03.com/bangumi/1.html","精确",false);
        var target=new FsdmFeedTarget(candidate,id,true,"www.fsdm03.com",true,"已订阅 · 等待更新","local");
        var plan=new ShelfHealth(1,show,1,title,"FSDM","番薯动漫","正片 · 简体字幕","待复核","待复核","观察目录发生变化",
            observed,observed,episodes,[10,11,12],null,true);
        var watch=db.BangumiWatchlist().First(row=>row.Show==show);
        Window VerifySite(bool read){
            var shell=new Window();
            // Exercise the native shell only. Never instantiate a WebView,
            // request a page or open a sign-in profile from the test.
            var viewport=new Border{Name="OfflineSiteViewport",Background=Brushes.WhiteSmoke};
            var button=SiteVerifyWindow.ArrangeSiteWindow(shell,title,viewport,read);
            if(button.IsEnabled||read!=(shell.Content is DockPanel))throw new Exception("站点检查初始状态错误");
            return shell;
        }
        using var poster=new MemoryStream();
        var jpg=new JpegBitmapEncoder();
        jpg.Frames.Add(BitmapFrame.Create(BitmapSource.Create(400,600,96,96,PixelFormats.Gray8,null,new byte[400*600],400)));
        jpg.Save(poster);
        var report=new SourceInspectionSnapshot(show,title,1,"系统代理",DateTimeOffset.Now,
            sources.Select(p=>new SourceCheck(p.Name,"精确","已读取当前站点最新的分集目录，存在简中线路和多个片源",12){
                ExactTitle=title,Numbers=episodes,Simplified=episodes[..8]}).ToArray());
        var windows=new Dictionary<string,Func<Window>>{
            ["AniCh"]=()=>new AniChWindow((_,_,_)=>throw new Exception("禁止登录"),(_,_,_)=>throw new Exception("禁止搜索"),
                (_,_,_)=>throw new Exception("禁止请求"),(_,_,_,_)=>throw new Exception("禁止请求")),
            ["AutoFeed"]=()=>new AutoFeedWindow(show,1),
            ["AutoSubscription"]=()=>BangumiWatchPanel.SubscriptionDialog(db,watch),
            ["BangumiCover"]=()=>BangumiWatchPanel.CoverPreview(watch,poster.ToArray()),
            ["BangumiReview"]=()=>new BangumiReviewWindow(),
            ["BatchAuthor"]=()=>new BatchAuthorWindow(show,1,sources,subjects[0].Chinese),
            ["DeliveryProof"]=()=>new DeliveryProofWindow(show,1,episodes),
            ["Edition"]=()=>new EditionWindow(show,1),
            ["EpisodeSubscription"]=()=>new EpisodeSubscriptionWindow(show,1),
            ["FeedPause"]=()=>new FeedPauseWindow(),
            ["FeedMonitor"]=()=>new Window{Content=new FeedMonitorPanel(),MinWidth=650,MinHeight=435,Width=1010,Height=680},
            ["Inbox"]=()=>new Window{Content=new InboxPanel(),MinWidth=720,MinHeight=520,Width=1010,Height=680},
            ["FsdmChannels"]=()=>new FsdmChannelsWindow(db,db.BangumiWatchlist()),
            ["FsdmSubscription"]=()=>new FsdmSubscriptionWindow(db,target),
            ["Health"]=()=>new HealthWindow(),
            ["HealthRepair"]=()=>new HealthRepairWindow(plan),
            ["JapanSeason"]=()=>new JapanSeasonWindow((_,_,_,_)=>Task.FromResult(subjects.Select(s=>
                new JapanSeasonCandidate(s,2,"2026-10-01","TV","日本","产地",JapanOrigin.Japan)).ToArray())),
            ["LibraryEditor"]=()=>MainWindow.LibraryEditor(db.Shows().Single(s=>s.Id==show),id),
            ["ManualTracking"]=()=>new ManualTrackingWindow(title),
            ["MirrorBatch"]=()=>new MirrorBatchWindow(show,1,episodes),
            ["MirrorQueue"]=()=>new MirrorQueueWindow(route[0]),
            ["MirrorHistory"]=()=>new MirrorQueueWindow(null),
            ["MissingSeason"]=()=>new MissingSeasonWindow([new MissingSeasonPlan(show,id,title,12345,0,
                episodes.Select(n=>new ReturnMember(10000+n,"BVfixture"+n,title+" 第 "+n+" 话",n,n%2==0)).ToArray(),"",[])],"离线资料"),
            ["MultiSource"]=()=>new MultiSourceWindow(false),
            ["PlaybackLine"]=()=>new PlaybackLineWindow(db),
            ["RouteInbox"]=()=>new RouteInboxWindow(route),
            ["RouteOrder"]=()=>new RouteOrderWindow(db.ReadRouteReview(show,1)),
            ["RouteReview"]=()=>new RouteReviewWindow(show,1),
            ["SeasonDesk"]=()=>new SeasonDeskWindow(show,1),
            ["SevenAddress"]=()=>SourceWorkspace.SevenAddressDialog(title+" · 仅发现地址，未验证视频内容。",
                "https://fixture.invalid/"+new string('a',200)+".mp4"),
            ["ShelfSchedule"]=()=>new ShelfScheduleWindow(candidate with{Bound=true}),
            ["SiteVerifyOnly"]=()=>VerifySite(false),
            ["SiteVerifyRead"]=()=>VerifySite(true),
            ["SourceInspection"]=()=>new SourceInspectionWindow(report),
            ["SubjectSearch"]=()=>new SubjectSearchWindow("#"+id,null,(_,_,_,_,_)=>Task.FromResult(
                new SubjectPage(subjects.Select(s=>new SubjectHit(s,"2026-10-01"){Format="动画 · TV"}).ToArray(),subjects.Length,0))),
            ["SweepAuthor"]=()=>new SweepAuthorWindow(sources,id,1,subjects[0].Chinese),
            ["Sweep"]=()=>new SweepWindow(show,1),
            ["TrackingDifference"]=()=>new TrackingDifferenceWindow(),
            ["WeekEnroll"]=()=>new WeekEnrollWindow(receiving,lines),
            ["WeekIntakeHistory"]=()=>new WeekIntakeHistoryWindow(),
            ["WeekLab"]=()=>new WeekLabWindow(),
            ["WeekReceive"]=()=>new WeekReceiveWindow(sheet,selected),
            ["WeekSweep"]=()=>new WeekSweepWindow(sheet,selected),
            ["Week"]=()=>new WeekWindow()
        };
        int views=0,tested=0;
        var failures=new List<string>();
        bool capture=options.Contains("--capture");
        bool allSizes=options.Contains("--all-sizes");
        var filter=options.Where(o=>!o.StartsWith("--",StringComparison.Ordinal)).ToArray();
        using var log=new StreamWriter(Path.Combine(root,"report.txt")){AutoFlush=true};
        void Settle(Window w){
            w.UpdateLayout();
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            w.UpdateLayout();
        }
        try{
            foreach(var (name,create) in windows){
                if(filter.Length>0&&!filter.Contains(name))continue;
                var w=create();
                w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;
                try{
                    w.Show();
                    Settle(w);
                    if(w is TrackingDifferenceWindow){
                        var table=Children<DataGrid>(w).Single(t=>t.Name=="CompareRows");
                        var deadline=DateTime.UtcNow.AddSeconds(8);
                        while(table.ItemsSource==null&&DateTime.UtcNow<deadline){Thread.Sleep(12);Settle(w);}
                        var rows=table.ItemsSource as WatchDifference[]??[];
                        Check(rows.Length>=10&&rows.Any(x=>x.Name==subjects[0].Chinese)&&
                            table.Columns[8].Visibility==Visibility.Visible,"全名单对照在读完本地数据后验收，保留作品名和状态");
                        Check(rows.Any(x=>x.PlanOnly!="—")||table.Columns[7].Visibility==Visibility.Collapsed,
                            "没有仅排期缺集时不占用整列");
                    }
                    if(w is MirrorBatchWindow or SweepWindow or SweepAuthorWindow or BatchAuthorWindow){
                        var deadline=DateTime.UtcNow.AddSeconds(5);
                        while(!w.Title.Contains(title)&&DateTime.UtcNow<deadline){
                            Thread.Sleep(10);Settle(w);
                        }
                        Check(w.Title.Contains(title)&&!w.Title.Contains(show),name+" 窗口标题显示作品名并保留季号");
                        Check(Children<TextBlock>(w).Any(t=>t.IsVisible&&t.Text==w.Title&&t.ToolTip as string==w.Title),
                            name+" 主标题在窗口内可读，长标题有完整提示");
                    }
                    if(w is RouteInboxWindow or ShelfScheduleWindow){
                        Check(Children<TextBlock>(w).Any(t=>t.Text.Contains(title)&&t.Text.Contains("第 1 季")&&!t.Text.Contains(show)),
                            name+" 首屏可见季号与作品名");
                    }
                    if(w is WeekLabWindow){
                        var table=Children<DataGrid>(w).Single(t=>t.Name=="WeekLabRows");
                        table.ItemsSource=new[]{new WeekLabStep("交接","testKey","星港 · 第 3 集 · 已核对")};
                        Settle(w);
                        Check(Children<TextBlock>(table).Any(t=>t.Text=="星港")&&!Children<TextBlock>(table).Any(t=>t.Text=="testKey"),
                            "演练使用隔离数据的番名，保留原始记录");
                    }
                    if(name=="FeedMonitor"){
                        var table=Children<DataGrid>(w).Single(t=>t.Name=="FeedRows");
                        var deadline=DateTime.UtcNow.AddSeconds(5);
                        while(table.Items.Count==0&&DateTime.UtcNow<deadline){Thread.Sleep(10);Settle(w);}
                        Check(table.Items.Count==12&&Children<DataGridCell>(table).Any(c=>c.Column.Header as string=="番库对应"&&
                            c.Content is TextBlock t&&t.Text==subjects[0].Chinese&&t.ToolTip as string==t.Text)&&
                            Children<DataGridCell>(table).Any(c=>c.Column.Header as string=="来源"&&c.Content is TextBlock t&&
                            t.Text.Contains("番薯动漫")),"观察记录显示本地番名、来源名与独立条目标题");
                    }
                    if(w is WeekIntakeHistoryWindow||name=="Inbox"){
                        var table=Children<DataGrid>(w).Single(t=>t.Name==(name=="Inbox"?"InboxRows":"WeekIntakeHistoryParts"));
                        if(w is WeekIntakeHistoryWindow){
                            var deadline=DateTime.UtcNow.AddSeconds(5);
                            var batches=Children<DataGrid>(w).Single(t=>t.Name=="WeekIntakeHistoryBatches");
                            while(batches.ItemsSource==null&&DateTime.UtcNow<deadline){Thread.Sleep(10);Settle(w);}
                            var part=new WeekIntakePart(5,show,1,4,"稀饭","test.mp4",false,"等待","本地隔离测试",0);
                            batches.ItemsSource=new[]{new WeekIntakeBatch(1,observed,1,[part],"test")};
                            batches.SelectedIndex=0;
                            Children<TextBlock>(w).Single(t=>t.Name=="WeekIntakeHistorySummary").Text="隔离演示 · 1 批 1 集";
                            Children<TextBlock>(w).Single(t=>t.Name=="WeekIntakeHistoryStatus").Text="隔离演示，未建立正式收件记录。";
                        }else table.ItemsSource=new[]{new InboxItem(5,new("FSDM",show,1,4,"缺集",default),"样片","","",false,1,"等待","本地隔离测试",0,0,"")};
                        Settle(w);
                        Check(Children<DataGridCell>(table).Any(c=>c.Column.Header as string=="番名"&&c.Content is TextBlock t&&
                            t.Text==subjects[0].Chinese&&t.ToolTip as string==t.Text),name+" 有完整番名，长文案可展开");
                    }
                    if(w is AniChWindow){
                        TextBlock Field(string key)=>(TextBlock)typeof(AniChWindow).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
                        Field("accountState").Text="账号 · "+new string('名',92);
                        Field("status").Text="未能保存到所选目录。请检查目录权限与剩余空间。"+Path.Combine(folders.Download,title,title,title+".mp4");
                        Settle(w);
                    }
                    int normalW=(int)w.ActualWidth,normalH=(int)w.ActualHeight;
                    int smallW=(int)w.MinWidth,smallH=(int)w.MinHeight;
                    var sizes=new[]{(normalW,normalH),(smallW,smallH),(900,600),(1240,810),(1707,1019),(1707,1067)};
                    int count=0;
                    foreach(var (width,height) in sizes.Distinct()){
                        if(width<1||height<1)continue;
                        w.WindowStyle=width>=1707?WindowStyle.None:WindowStyle.SingleBorderWindow;
                        w.Width=width;w.Height=height;
                        Settle(w);
                        if(Math.Abs(w.ActualWidth-width)>1.5||Math.Abs(w.ActualHeight-height)>1.5)
                            throw new Exception($"{name} 请求 {width}×{height}，实际 {w.ActualWidth:F1}×{w.ActualHeight:F1}");
                        var container=Children<TabControl>(w).FirstOrDefault(t=>t.IsVisible);
                        int n=container?.Items.Count??1;
                        for(int i=0;i<n;i++){
                            if(container!=null){
                                if(container.Items[i] is TabItem {Visibility:not Visibility.Visible})continue;
                                container.SelectedIndex=i;Settle(w);
                            }
                            string page=name+(n<=1?"":"-"+i)+$"-{width}x{height}";
                            var body=(FrameworkElement)w.Content;
                            if(name=="Inbox"&&Children<DataGrid>(w).Single(t=>t.Name=="InboxRows")
                                .Columns.Single(c=>c.Header as string=="番名").ActualWidth<150)
                                throw new Exception("收件长标题被挤压");
                            string[] problems=DialogIssues(body).Distinct().ToArray();
                            if(name.StartsWith("SiteVerify",StringComparison.Ordinal)){
                                var surface=Children<Border>(w).Single(x=>x.Name=="OfflineSiteViewport");
                                if(surface.ActualHeight<200||surface.ActualWidth<330)throw new Exception("验证页可视面积过小");
                            }
                            var metrics=Children<ItemsControl>(body).Where(e=>e.IsVisible&&e is DataGrid or ListBox)
                                .Select(e=>$"{e.Name}:{e.ActualWidth:F0}x{e.ActualHeight:F0}[{e.Items.Count}]");
                            log.WriteLine(page+"   "+string.Join(' ',metrics));
                            if(problems.Length>0){
                                log.WriteLine("  "+string.Join("\n  ",problems));
                                failures.Add(page+" "+string.Join("、",problems));
                            }
                            if(capture&&(allSizes||width==smallW||width==normalW||problems.Length>0))
                                CaptureDialog(w,body,Path.Combine(root,page+".png"));
                            count++;views++;
                        }
                    }
                    Console.WriteLine($"{name}   {count} 组   {smallW}×{smallH} ~ {normalW}×{normalH}");
                    tested++;
                }finally{
                    w.Close();Settle(w);
                    if(w.IsVisible)throw new Exception(name+" 未退出隔离界面");
                }
            }
            Check(tested==(filter.Length>0?filter.Length:windows.Count)&&views>=tested*5,$"{tested} 个独立窗口，{views} 个布局状态");
            Check(db.Control().Intent=="stopped"&&!db.Jobs().Any()&&!db.Submissions().Any()&&!CreatorProfile.Exists,
                "未触发登录、下载或投稿");
            foreach(var issue in failures.Take(10))Console.WriteLine("FAIL "+issue);
            Check(failures.Count==0,"未裁切按钮与列表，问题视图 "+failures.Count);
        }finally{app.Shutdown();}
    }
    static void CaptureDialog(Window w,FrameworkElement body,string file){
        var m=body.Margin;
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth+m.Left+m.Right),
            (int)Math.Ceiling(body.ActualHeight+m.Top+m.Bottom),96,96,PixelFormats.Pbgra32);
        var bg=new DrawingVisual();
        using(var dc=bg.RenderOpen())dc.DrawRectangle(w.Background,null,new Rect(0,0,bitmap.Width,bitmap.Height));
        bitmap.Render(bg);bitmap.Render(body);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(file);png.Save(stream);
    }
    static IEnumerable<string> DialogIssues(FrameworkElement root){
        foreach(var action in Children<ButtonBase>(root).Where(b=>b.IsVisible&&b is not DataGridColumnHeader and not RepeatButton)){
            if(action.Content is not string and not TextBlock)continue;
            string text=action.Content is TextBlock note?note.Text:(string)action.Content;
            if(string.IsNullOrWhiteSpace(text))continue;
            if(action.ActualHeight<13||action.ActualWidth<10)yield return $"按钮无空间 {text}";
            foreach(var label in Children<TextBlock>(action).Where(t=>t.IsVisible&&t.Text.Length>0)){
                if(label.TextWrapping==TextWrapping.NoWrap){
                    var measure=new FormattedText(label.Text,CultureInfo.CurrentCulture,label.FlowDirection,
                        new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),
                        label.FontSize,Brushes.Black,VisualTreeHelper.GetDpi(label).PixelsPerDip);
                    if(measure.Width>label.ActualWidth+3)yield return $"按钮文字过宽 {text} {measure.Width:F0}>{label.ActualWidth:F0}";
                }
                for(DependencyObject? node=label;node is FrameworkElement el&&node!=root;node=VisualTreeHelper.GetParent(node)){
                    if(el is ScrollContentPresenter)break;
                    var clip=LayoutInformation.GetLayoutClip(el);
                    if(clip==null)continue;
                    var bounds=label.TransformToAncestor(el).TransformBounds(new Rect(label.RenderSize));
                    var visible=Rect.Intersect(clip.Bounds,bounds);
                    if(visible.IsEmpty||visible.Width+2<bounds.Width||visible.Height+2<bounds.Height){
                        yield return $"父容器裁切 {text} ({el.GetType().Name})";break;
                    }
                }
            }
        }
        foreach(var panel in Children<ItemsControl>(root).Where(p=>p.IsVisible&&p is DataGrid or ListBox)){
            double minimum=panel is DataGrid?53:Window.GetWindow(root) is AniChWindow?58:26;
            if(panel.ActualHeight<minimum)yield return $"列表过矮 {panel.Name} {panel.ActualHeight:F0}<{minimum}";
            if(panel is not DataGrid data)continue;
            foreach(var cell in Children<DataGridCell>(data).Where(c=>c.IsVisible)){
                if(cell.Content is not TextBlock label||label.Text.Length<7||label.TextWrapping!=TextWrapping.NoWrap)continue;
                var measure=new FormattedText(label.Text,CultureInfo.CurrentCulture,label.FlowDirection,
                    new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),
                    label.FontSize,Brushes.Black,VisualTreeHelper.GetDpi(label).PixelsPerDip);
                if(measure.Width>cell.ActualWidth+3&&label.ToolTip==null&&cell.ToolTip==null)
                    yield return $"长字段无完整提示 {data.Name} {cell.Column.Header}";
            }
        }
    }
}
