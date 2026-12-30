using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WatchProgressCheck(MainWindow w,Store store){
        Check(RuntimePaths.TestDirectory!=null&&!CreatorProfile.Exists,"逐集进度使用隔离数据库和媒体目录");
        var before=store.Control();
        var first=new BangumiEntry(88001,"浮岛假日","浮岛假日",1,2026);
        var other=new BangumiEntry(88002,"雨城来信","雨城来信",2,2026);
        store.SaveBangumiCalendar([first,other]);
        string id=store.TrackBangumi(first),second=store.TrackBangumi(other);
        store.UpsertLibraryShow(id,first.Name,first.Name,[],"731234");
        store.SaveProof(store.Shows().Single(s=>s.Id==id),1,first.Id,[
            new(1,1,"2020-01-01"),new(2,2,"2020-01-02"),new(3,3,"2020-01-03"),new(4,4,"2020-01-04"),
            new(5,5,"2099-01-01"),new(6,6,"")
        ],[new SourceCheck("模拟","精确","成功",4){Numbers=[1,5,6,99]}]);
        store.WatchStatuses();
        using(var isolated=new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString())){
            isolated.Open();
            using var status=isolated.CreateCommand();
            status.CommandText="""
                INSERT INTO online_watch(show,subject,season,due,status,failures)
                VALUES($show,88001,2,4070908800,'第二季暂停待复核',3)
                """;
            status.Parameters.AddWithValue("$show",id);
            status.ExecuteNonQuery();
        }
        var folders=MediaLibraryPaths.Read();
        void FileFor(string folder,int ep,string type="mp4"){
            var relative=Path.GetRelativePath(RuntimePaths.TestDirectory!,folder);
            if(Path.IsPathRooted(relative)||relative.StartsWith(".."))throw new Exception("测试媒体目录未隔离");
            Directory.CreateDirectory(folder);
            using var stream=File.Open(Path.Combine(folder,$"《{first.Name}》第{ep}集.{type}"),FileMode.CreateNew);
            stream.SetLength(1048576);
        }
        FileFor(folders.Download,1);FileFor(folders.Download,3);FileFor(folders.Download,3,"mkv");
        FileFor(folders.Output,4);
        var show=store.ReadLiveEpisodes(0,null,default).Shows.Single(x=>x.Key==id);
        Check(show.Season==1&&show.Rows.Length==6&&show.Rows[0].HasRaw&&show.Rows[1].MissingOriginal&&
            show.Rows[2] is {Review:true,MissingOriginal:false}&&show.Rows[3] is {HasOutput:true,MissingOriginal:false},
            "区分原片、缺原片、重名待核和已有出片，合集号不充当季号");
        Check(show.Rows.All(x=>!x.Gap&&!x.SourceSeen)&&show.Rows.Skip(4).All(x=>!x.Aired&&!x.MissingOriginal),
            "未同步账号、未来排期、未知日期和未验证线路不制造缺集或来源");
        Check(LiveEpisodesPanel.SameRouteOwner(store,show,show.Rows[1])&&
            !LiveEpisodesPanel.SameRouteOwner(store,show with{Season=2},show.Rows[1])&&
            !LiveEpisodesPanel.SameRouteOwner(store,show with{Subject=other.Id},show.Rows[1])&&
            !LiveEpisodesPanel.SameRouteOwner(store,show,show.Rows[4])&&
            !LiveEpisodesPanel.SameRouteOwner(store,show,show.Rows[1] with{}),
            "选源只接受本地作品、本季及当前列表中有依据的单集");
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        T Field<T>(object panel,string name)=>(T)panel.GetType().GetField(name,access)!.GetValue(panel)!;
        void Drain(){
            w.UpdateLayout();w.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);w.UpdateLayout();
        }
        void CheckWidths(FrameworkElement panel,Button action,string file){
            var previous=(w.Width,w.Height);
            try{
                foreach(var (width,height) in new[]{(1240,810),(900,600)}){
                    w.Width=width;w.Height=height;Drain();
                    var edge=action.TranslatePoint(new Point(action.ActualWidth,action.ActualHeight),panel);
                    Check(action.IsVisible&&action.ActualWidth>0&&edge.X<=panel.ActualWidth+1&&edge.Y<=panel.ActualHeight+1,
                        $"{action.Content} 按钮可见且在工作区内 {width}");
                    if(panel is LiveEpisodesPanel episodes){
                        var rows=Field<DataGrid>(episodes,"grid");
                        var total=Field<TextBlock>(episodes,"summary");
                        double used=rows.Columns.Where(c=>c.Visibility==Visibility.Visible).Sum(c=>c.ActualWidth);
                        Check(rows.ActualWidth-used<=32&&rows.Columns[3].ActualWidth>=82&&rows.Columns[8].ActualWidth>=145&&
                            total.ActualHeight<=28,$"原片与提示可读，表格充分利用宽度且统计不折行 {width}");
                    }
                    CaptureTestView((FrameworkElement)w.Content,file+"-"+width);
                }
            }finally{(w.Width,w.Height)=previous;Drain();}
        }
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        typeof(MainWindow).GetMethod("ShowWatchLibrary",access)!.Invoke(w,null);
        Drain();
        var pages=(TabControl)w.FindName("Pages");
        var source=(SourceWorkspace)((ContentControl)w.FindName("SourceHost")).Content;
        var tabs=Field<TabControl>(source,"tabs");
        var watch=Field<BangumiWatchPanel>(source,"watch");
        var table=Field<DataGrid>(watch,"table");
        var open=Field<Button>(watch,"progress");
        bool Attached()=>w.IsVisible&&watch.IsLoaded&&watch.IsVisible&&Window.GetWindow(watch)==w&&
            table.IsLoaded&&table.IsVisible&&open.IsLoaded&&open.IsVisible&&table.Items.Count>0;
        string State()=>$"主窗 {w.WindowState}/{w.IsVisible}，页面 {(pages.SelectedItem as TabItem)?.Header}，"+
            $"来源页 {(tabs.SelectedItem as TabItem)?.Header}，挂载 {Window.GetWindow(watch)==w}，"+
            $"追番 {watch.IsLoaded}/{watch.IsVisible}，列表 {table.IsLoaded}/{table.IsVisible}/{table.Items.Count}，"+
            $"选中 {table.SelectedItems.Count}/{table.SelectedIndex}，按钮 {open.IsLoaded}/{open.IsVisible}/{open.IsEnabled}";
        // The shell and SourceWorkspace both swap tab presenters. Let their
        // host/Loaded work finish before interacting, never wait for a button
        // state or repeat the selection in order to pass an assertion.
        var loading=Stopwatch.StartNew();
        var firstState=State();
        while(!Attached()&&loading.Elapsed<TimeSpan.FromSeconds(8)){Thread.Sleep(10);Drain();}
        if(!Attached())throw new InvalidOperationException($"我的追番未完成挂载 · 初始 {firstState} · 当前 {State()}");
        if(loading.ElapsedMilliseconds>=10)Console.WriteLine($"我的追番加载 {loading.ElapsedMilliseconds} ms · {firstState} · 当前 {State()}");
        void NoSelection(string label){
            table.UnselectAll();
            void AssertEmpty(string when){
                if(!Attached()||table.SelectedItems.Count!=0||table.SelectedItem!=null||open.IsEnabled)
                    throw new InvalidOperationException($"{label} · {when} · {State()}");
            }
            AssertEmpty("清空后立即");
            Drain();
            AssertEmpty("界面空闲后");
            Check(true,label);
        }
        object Item(string key)=>table.Items.Cast<object>().Single(o=>
            ((BangumiWatchRow)o.GetType().GetProperty("Item")!.GetValue(o)!).Show==key);
        var chosen=Item(id);
        Check(chosen.GetType().GetProperty("Result")!.GetValue(chosen) is "排期至第 4 话"&&
            chosen.GetType().GetProperty("Due")!.GetValue(chosen) is "—","本季更新结果使用已有排期，不借用第二季状态和下次复查时间");
        NoSelection("我的追番未选中时禁用本番进度");
        table.SelectedItem=Item(id);table.SelectedItems.Add(Item(second));
        Check(table.SelectedItems.Count==2&&!open.IsEnabled,"多选不猜目标作品");
        table.UnselectAll();table.SelectedItem=Item(id);
        Check(open.IsEnabled&&open.IsVisible,"单选追踪作品提供本番进度");
        NoSelection("从单选清空后立即禁用本番进度，空闲刷新不复选");
        table.SelectedItem=Item(id);
        Check(open.IsEnabled&&open.IsVisible&&table.SelectedItems.Count==1,"再次单选时按当前追番恢复入口");
        table.ScrollIntoView(table.SelectedItem);
        CheckWidths(watch,open,"watch-selected");
        Click(open);Drain();
        var live=(LiveEpisodesPanel)w.FindName("LiveEpisodes");
        var grid=Field<DataGrid>(live,"grid");
        var shows=Field<ComboBox>(live,"shows");
        var filter=Field<ComboBox>(live,"filter");
        var all=Field<Button>(live,"allShows");
        var routes=Field<Button>(live,"sourceDetails");
        var priority=Field<Button>(live,"priority");
        var priorityNote=Field<TextBlock>(live,"priorityNote");
        void WaitForRows(){
            var timer=Stopwatch.StartNew();
            while(grid.Items.Count==0&&timer.Elapsed<TimeSpan.FromSeconds(10)){Thread.Sleep(10);Drain();}
            Drain();
        }
        WaitForRows();
        Check(live.IsVisible&&all.IsVisible&&shows.Items.Count==1&&grid.Items.Count==6&&
            grid.SelectedItem is LiveEpisodeLine{Episode:2}&&routes.IsEnabled,
            "点击直达本番并定位第一处缺口，可继续查看选源");
        var priorityTime=Stopwatch.StartNew();
        while(Field<CancellationTokenSource?>(live,"priorityRead")!=null&&priorityTime.Elapsed<TimeSpan.FromSeconds(8)){
            Thread.Sleep(10);Drain();
        }
        Check(!priority.IsEnabled&&priorityNote.Text.Contains("开启追踪和下载"),"仅追踪时提示开启下载，不改变权限");
        CheckWidths(live,routes,"watch-episodes");
        var beforeLoad=new RouteReviewWindow(id,1,2);
        try{
            Check(!((Button)beforeLoad.FindName("RouteReviewRefresh")).IsEnabled,
                "首次载入尚未开始时不能把刷新按钮当成已读完数据");
        }finally{beforeLoad.Close();}
        void Inspect(int episode,Action openDialog,bool capture=false,bool changed=false){
            var target=false;var loaded=false;
            string result="窗口未就绪";
            var previousRows=grid.ItemsSource;
            var inspection=w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                foreach(var dialog in w.OwnedWindows.OfType<RouteReviewWindow>().ToArray()){
                    try{
                        dialog.Opacity=0;dialog.ShowInTaskbar=false;
                        var refresh=(Button)dialog.FindName("RouteReviewRefresh");
                        void WaitForReport(){
                            var timer=Stopwatch.StartNew();
                            while(!refresh.IsEnabled&&timer.Elapsed<TimeSpan.FromSeconds(8)){Thread.Sleep(10);Drain();}
                            dialog.UpdateLayout();
                            loaded=refresh.IsEnabled&&((DataGrid)dialog.FindName("RouteReviewRows")).IsEnabled;
                        }
                        if(capture||changed)WaitForReport();
                        if(capture)foreach(var (width,height) in new[]{(1180,850),(795,600)}){
                            dialog.Width=width;dialog.Height=height;Drain();dialog.UpdateLayout();
                            CaptureTestView((FrameworkElement)dialog.Content,"watch-route-"+width);
                        }
                        if(changed&&loaded){
                            store.SetPermission(id,"download",true);
                            Click(refresh);WaitForReport();
                        }
                        result=$"已加载 {loaded}，进度变化 {dialog.ProgressChanged}，预期变化 {changed}";
                        target=Field<string>(dialog,"show")==id&&Field<int>(dialog,"season")==1&&
                            (Field<int?>(dialog,"focus")==episode||((TextBox)dialog.FindName("RouteReviewEpisode")).Text==episode.ToString())&&
                            dialog.ProgressChanged==changed;
                    }finally{dialog.Close();}
                }
            }));
            openDialog();
            inspection.Abort();
            WaitForRows();
            Check(target&&(!capture&&!changed||loaded)&&grid.SelectedItem is LiveEpisodeLine row&&row.Episode==episode&&routes.IsEnabled,
                $"查看选源定位第 {episode} 集并保留选择，目标 {target}，{result}，列表 {grid.Items.Count} 集，当前第 {(grid.SelectedItem as LiveEpisodeLine)?.Episode} 集");
            Check(ReferenceEquals(previousRows,grid.ItemsSource)!=changed,
                changed?"选源报告版本变化后重新核对进度":"查看选源后保留已有进度，不重复扫描媒体目录");
        }
        var third=(DataGridRow)grid.ItemContainerGenerator.ContainerFromIndex(2);
        Inspect(3,()=>grid.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){
            RoutedEvent=Control.MouseDoubleClickEvent,Source=third}));
        var beforeManual=grid.ItemsSource;
        Click(Field<Button>(live,"refresh"));WaitForRows();
        Check(!ReferenceEquals(beforeManual,grid.ItemsSource)&&grid.SelectedItem is LiveEpisodeLine{Episode:3}&&routes.IsEnabled,
            "快速关窗后立即手动刷新，读取新快照并保留第三集");
        grid.SelectedIndex=1;
        Inspect(2,()=>Click(routes),capture:true);
        Inspect(2,()=>Click(routes),changed:true);
        filter.SelectedIndex=6;
        Check(grid.Items.Count==1&&grid.SelectedItem is LiveEpisodeLine{Episode:2},"筛选未见原片排除重名、已有成片和待播");
        filter.SelectedIndex=0;grid.SelectedIndex=0;
        Check(!priority.IsEnabled&&priorityNote.Text.Contains("已有原片"),"已有原片不提升本地出片任务");
        grid.SelectedIndex=2;
        Check(!priority.IsEnabled&&priorityNote.Text.Contains("待核对"),"文件重名待核时不可优先下载");
        grid.SelectedIndex=3;
        Check(!priority.IsEnabled&&priorityNote.Text.Contains("已有出片"),"已有出片时不重复下载");
        grid.SelectedIndex=4;
        Check(!routes.IsEnabled,"未播且无有效来源的集数禁用选源");
        Click(all);
        Check(shows.Items.Count>=2&&!all.IsVisible&&grid.SelectedIndex==4,"返回全部作品保留本番及所选集数");
        live.FocusShow(new(id,first.Id,2,first.Name));
        Check(shows.Items.Count==0&&grid.Items.Count==0&&!routes.IsEnabled,"季号变化不回落到同名或首部作品");
        Click(all);
        Check(store.Control()==before,"逐集检查不改变队列授权");
    }
}
