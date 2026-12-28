#if !PRE_SOURCES
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ShelfUi(string? encoder=null){
        var home=Directory.CreateTempSubdirectory("xuji-shelf-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        void Settle(Window w){
            w.UpdateLayout();
            w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            w.UpdateLayout();
        }
        void Open(Window w){
            w.ShowActivated=w.ShowInTaskbar=false;
            w.Opacity=0;
            w.Show();
            Settle(w);
        }
        T View<T>(Window w,string name) where T:FrameworkElement =>
            Find<T>(w).Single(x=>x.Name==name&&x.IsVisible&&x.ActualHeight>0);
        void Press(Window w,string name){
            var button=View<Button>(w,name);
            if(!button.IsEnabled)throw new InvalidOperationException(name+" 未启用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(w);
        }
        try{
            using var db=new Store(RuntimePaths.Database);
            const string id="Shelf01";
            db.UpsertLibraryShow(id,"星空","星空",[],"");
            db.SetPermission(id,"tracking",true);
            db.SaveBangumiCalendar([new(401,"Hoshi","星空",2,2025),new(402,"Umi","海洋",3,2025)]);
            db.ImportSourcePage("FSDM",id,1,"""[{"title":"星空","link":"https://example.invalid/details/1"}]""");
            db.BindSource(db.SourceCandidates(id,1).Single(),true);
            var snapshot=db.ImportSourceEpisodes(db.SourceCandidates(id,1).Single(),
                """<h1>星空</h1><a href="/vodplay/Shelf01-1-1.html">第1集</a>""",false);
            Check(snapshot.Status=="ok"&&db.SourceRoutes(id,1).Single().Episode==1,"多源 WPF 隔离库只观察首集");

            var shelf=new MultiSourceWindow();
            Open(shelf);
            var tabs=Find<TabControl>(shelf).Single();
            tabs.SelectedIndex=0;Settle(shelf);
            var order=View<DataGrid>(shelf,"SourceOrder");
            var initial=db.SourceProviders();
            Check(order.Items.Cast<SourceProvider>().Select(x=>x.Id).SequenceEqual(initial.Select(x=>x.Id))&&
                initial.Length>=6&&initial[0].Id=="FSDM"&&initial[1].Name=="xfdmnext"&&
                initial[2].Id=="AniCh"&&initial[3..].Where(x=>x.SupportsDownload).All(x=>x.Family=="AnimeFlow")&&
                initial.Single(x=>x.Id=="Mikan") is {Enabled:true,SupportsDownload:false,DownloadAllowed:false},
                "多源 WPF 离线目录与存储顺序一致，番薯、稀饭、AniCh、其余 AnimeFlow");
            // Keep the isolated FSDM episode fixture enabled throughout the calendar checks.
            order.SelectedIndex=1;Settle(shelf);
            Press(shelf,"SourceDown");
            var expected=initial.Select(p=>p.Id).ToArray();
            (expected[1],expected[2])=(expected[2],expected[1]);
            Check(db.SourceProviders().Select(p=>p.Id).SequenceEqual(expected)&&
                order.Items.Cast<SourceProvider>().Select(p=>p.Id).SequenceEqual(expected),"多源 WPF 下移只交换相邻来源");
            order.SelectedIndex=2;Settle(shelf);
            Press(shelf,"SourceToggle");
            using(var reopened=new Store(RuntimePaths.Database)){
                var saved=reopened.SourceProviders();
                Check(saved.Select(p=>p.Id).SequenceEqual(expected)&&initial[1].Enabled&&!saved[2].Enabled&&
                    saved.Where(p=>p.Id!=initial[1].Id).All(p=>p.Enabled==initial.Single(x=>x.Id==p.Id).Enabled),
                    "多源 WPF 顺序与停用状态在重开数据库后保留");
            }
            tabs.SelectedIndex=1;Settle(shelf);
            var library=View<ComboBox>(shelf,"BgmLibrary");
            library.SelectedIndex=0;Settle(shelf);
            var calendar=View<DataGrid>(shelf,"BgmRows");
            Check(library.Items.Count==1&&calendar.Items.Count==2,"多源 WPF 番库与更新表分列");
            var day=View<ComboBox>(shelf,"BgmWeekday");
            day.SelectedItem="周二";Settle(shelf);
            Check(calendar.Items.Count==1,"多源 WPF 日期筛选");
            var keyword=View<TextBox>(shelf,"BgmKeyword");
            keyword.Text="海洋";Settle(shelf);
            Check(calendar.Items.Count==0,"多源 WPF 星期与名称取交集");
            keyword.Text="星空";Settle(shelf);
            calendar.SelectedIndex=0;Settle(shelf);
            Check(View<Button>(shelf,"BgmBind").IsEnabled&&db.BangumiFor(id)==null,"多源 WPF 命中仅提示，不自动关联");
            Press(shelf,"BgmSearch");
            Check(tabs.SelectedIndex==2&&View<DataGrid>(shelf,"SourceHits").Items.Count==1,"多源 WPF 从日历转到原番的已导入搜索结果");
            tabs.SelectedIndex=3;Settle(shelf);
            Check(View<DataGrid>(shelf,"SourceEpisodes").Items.Count==1,"多源 WPF 首集观察进入按集追踪");
            shelf.Close();
            Check(db.Control().Intent=="stopped"&&db.Intakes().Count==0&&!db.Shows().Single().Download,"多源 WPF 浏览未启动队列或提升下载权限");

            var backup=OfflineBackup.Create(RuntimePaths.Database,Path.Combine(home,"before"));
            var restored=OfflineBackup.Restore(backup.Directory,Path.Combine(home,"after"));
            var copy=Path.Combine(home,"isolated-copy.db");
            File.Copy(Path.Combine(restored.Directory,"offline.db"),copy);
            using(var roundTrip=new Store(copy)){
                Check(roundTrip.SourceProviders().SequenceEqual(db.SourceProviders())&&roundTrip.BangumiEntries().Length==2&&
                    roundTrip.SourceRoutes(id,1).SequenceEqual(db.SourceRoutes(id,1))&&roundTrip.SourceCandidates(id,1).Single().Bound,
                    "多源 WPF 备份恢复副本保留日历、顺序、停用与分集选择");
            }
            var sample=Path.Combine(home,"bad.mp4");
            File.WriteAllText(sample,"not an mp4 sample");
            var preview=new LocalPreviewWindow(sample);
            Open(preview);
            var video=(MediaElement)preview.FindName("PreviewVideo");
            var play=View<Button>(preview,"PreviewPlay");
            var consent=View<CheckBox>(preview,"PreviewConsent");
            Check(consent.IsChecked!=true&&!play.IsEnabled&&video.Source==null,"预览 WPF 默认不打开样片");
            consent.IsChecked=true;Settle(preview);
            Check(play.IsEnabled&&video.Source==null,"预览 WPF 勾选授权不自动播放");
            Press(preview,"PreviewPlay");
            Check(video.Source==null&&View<TextBlock>(preview,"PreviewStatus").Text.Contains("无法预览"),"预览 WPF 拒绝伪装 MP4");
            consent.IsChecked=false;Settle(preview);
            Check(!play.IsEnabled&&!View<Slider>(preview,"PreviewSeek").IsEnabled,"预览 WPF 撤销授权禁用播放和定位");
            preview.Close();

            if(encoder!=null){
                var good=Path.Combine(home,"synthetic.mp4");
                Task.Run(()=>MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=320x240:rate=24",
                    "-t","6","-c:v","libx264","-pix_fmt","yuv420p",good])).GetAwaiter().GetResult();
                var viewer=new LocalPreviewWindow(good);
                Open(viewer);
                var clip=(MediaElement)viewer.FindName("PreviewVideo");
                var seek=View<Slider>(viewer,"PreviewSeek");
                View<CheckBox>(viewer,"PreviewConsent").IsChecked=true;
                Press(viewer,"PreviewPlay");
                var watch=System.Diagnostics.Stopwatch.StartNew();
                while(watch.ElapsedMilliseconds<12000&&(!seek.IsEnabled||clip.Position.TotalMilliseconds<150)){
                    Thread.Sleep(40);Settle(viewer);
                }
                Check(clip.HasVideo&&seek.IsEnabled&&clip.Position.TotalMilliseconds>=150,"预览 WPF 实际解码合成无声 MP4 并推进播放时间");
                Press(viewer,"PreviewPlay");
                seek.Value=2;Settle(viewer);
                Check(View<Button>(viewer,"PreviewPlay").Content as string=="播放"&&Math.Abs(clip.Position.TotalSeconds-2)<0.5,
                    "预览 WPF 暂停定位到 2 秒");
                Press(viewer,"PreviewStop");
                viewer.Close();
                using var exclusive=File.Open(good,FileMode.Open,FileAccess.Read,FileShare.None);
                Check(exclusive.Length>0,"预览 WPF 停止关闭后释放文件");
            }
            var show=db.EnsureMediaFixture();
            db.SetPermission(show,"upload",true);
            db.StartDrill();
            var platform=new MemoryPlatform();
            var accepted=new OfflineSubmissionFlow(db,platform).Execute("abc",show,1,1,"v",db.Control().Generation).GetAwaiter().GetResult();
            db.Stop();
            var trace=new SubmissionTraceWindow(accepted);
            Open(trace);
            var grid=Find<DataGrid>(trace).Single();
            Check(grid.IsReadOnly&&grid.Items.OfType<SubmissionStep>().Select(s=>s.Stage)
                .SequenceEqual(["已记意图","准备提交","收到响应","模拟受理"]),"提交轨迹 WPF 显示指定尝试的四个模拟节点");
            Find<Button>(trace).Single(x=>x.Content as string=="重新读取本机记录").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(trace);
            Check(grid.Items.Count==4&&platform.SubmitCalls==1&&db.Control().Intent=="stopped","提交轨迹 WPF 停机刷新不重投");
            trace.Close();
        }finally{app.Shutdown();}
    }
}
#endif
