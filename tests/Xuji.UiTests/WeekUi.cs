#if !PRE_WEEK40
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WeekUi(string fixture){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-week-ui-").FullName;
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        db.UpsertLibraryShow("WeekA40","星港","星港",[],"");
        db.UpsertLibraryShow("WeekB40","云帆","云帆",[],"");
        foreach(var id in new[]{"WeekA40","WeekB40"})db.SetPermission(id,"tracking",true);
        db.UpsertLibraryShow("Twin40","朝霞","朝霞",[],"");
        db.UpsertLibraryShow("West40","暖风","暖风",[],"");
        db.UpsertLibraryShow("East40","春日","春日",["暖風"],"");
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(fixture,"calendar.json"))));
        db.SaveBangumiCalendar([new(400010,"","朝霞",2,2025),new(400011,"","朝霞",6,2026),
            new(400012,"","暖风",5,2026),new(400013,"","山川",0,0)]);
        var original=db.Shows().ToArray();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var shelf=new MultiSourceWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        void Test(bool ok,string label)=>Check(ok,"整周名单 WPF · "+label);
        static void Click(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualWidth<=0)
                throw new InvalidOperationException("按钮未就绪："+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static void Idle(Window window,Func<bool> ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(ready())return;
                Thread.Sleep(10);
            }while(timer.ElapsedMilliseconds<25000);
            throw new TimeoutException(window.Title+" 未就绪");
        }
        Exception? failure=null;
        int visits=0,desks=0,sweeps=0;
        void Exercise(WeekWindow board){
            visits++;
            T Get<T>(string name) where T:FrameworkElement=>(T)board.FindName("Week"+name);
            Button Btn(string name)=>Get<Button>(name);
            var consent=Get<CheckBox>("Consent");
            var grid=Get<DataGrid>("Rows");
            var search=Get<TextBox>("Search");
            var day=Get<ComboBox>("Day");
            var group=Get<ComboBox>("Group");
            string Status()=>Get<TextBlock>("Status").Text;
            WeekRow[] Rows()=>grid.Items.Cast<WeekRow>().ToArray();
            void Ready(){
                Idle(board,()=>Btn("Refresh").IsEnabled);
                if(failure!=null)throw failure;
                if(!grid.IsEnabled||grid.ItemsSource==null)throw new InvalidOperationException(Status());
            }
            bool Reset()=>grid.SelectedItems.Count==0&&consent.IsChecked!=true&&
                !Btn("Bind").IsEnabled&&!Btn("Cancel").IsEnabled&&!Btn("Sweep").IsEnabled;
            board.Width=board.MinWidth;board.Height=board.MinHeight;Ready();
            Test(board.Owner==shelf&&grid.IsReadOnly&&grid.ActualHeight>60&&Rows().Length==7&&
                Rows().Count(x=>x.CanBind)==2&&Reset(),"日历入口在最小周表显示番库与日历，默认不选择");
            day.SelectedIndex=2;Ready();grid.SelectAll();
            Test(Rows().Single().Show=="Twin40"&&!consent.IsEnabled&&!Btn("Bind").IsEnabled,
                "按星期筛掉另一年份不使重名变为唯一");
            day.SelectedIndex=5;search.Text="West40";Ready();grid.SelectAll();
            Test(Rows().Single().Subject==400012&&!consent.IsEnabled&&!Btn("Bind").IsEnabled,
                "按番库 ID 隐藏同名别名不能抢占同一日历条目");
            search.Clear();day.SelectedIndex=8;Ready();grid.SelectAll();
            Test(Rows().Single().Show==""&&!Btn("Desk").IsEnabled&&!Btn("Sweep").IsEnabled,
                "未定更新日的纯日历条目不能打开空番季或执行联搜");
            Click(Btn("Clear"));Ready();grid.SelectAll();
            Test(!consent.IsEnabled&&!Btn("Bind").IsEnabled,"混入未核准条目整批禁关联");
            group.SelectedItem="可关联";Ready();
            Test(Reset()&&Rows().Select(r=>r.Subject).SequenceEqual([400001,400002]),
                "筛选只留双向唯一候选并清除原选择");
            grid.SelectedIndex=0;consent.IsChecked=true;
            Test(Btn("Bind").IsEnabled&&!Btn("Sweep").IsEnabled,"关联许可不代替联搜资格");
            grid.SelectedItems.Add(grid.Items[1]);
            Test(grid.SelectedItems.Count==2&&consent.IsChecked==false&&!Btn("Bind").IsEnabled,
                "追加第二部番后必须重新确认授权");
            consent.IsChecked=true;search.Text="雲帆";Ready();
            Test(Reset()&&Rows().Single().Show=="WeekB40","繁体关键词命中简体标题且清除旧授权");
            search.Clear();Ready();grid.SelectAll();consent.IsChecked=true;
            var season=Get<TextBox>("Season");
            season.Text="0";Click(Btn("Refresh"));
            Test(Reset()&&!grid.IsEnabled&&Status().Contains("季号"),"非法季号不允许提交旧选择");
            season.Text="1";Click(Btn("Refresh"));Ready();
            grid.SelectAll();consent.IsChecked=true;
            db.SaveBangumiCalendar([new(400001,"Star Harbor","星港",4,2026)]);
            Click(Btn("Bind"));Idle(board,()=>Btn("Refresh").IsEnabled);
            Test(!grid.IsEnabled&&Reset()&&db.BangumiFor("WeekA40")==null&&db.BangumiFor("WeekB40")==null,
                "确认前改期，两部均不写入并要求刷新");
            db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(fixture,"calendar.json"))));
            Click(Btn("Refresh"));Ready();grid.SelectAll();consent.IsChecked=true;
            Click(Btn("Bind"));Ready();
            Test(Reset()&&Rows().Length==0&&Status().Contains("已关联 2")&&
                db.BangumiFor("WeekA40")==400001&&db.BangumiFor("WeekB40")==400002&&db.Shows().SequenceEqual(original),
                "一次关联两部，保留番库权限并从可关联列表移除");
            group.SelectedItem="可联搜";Ready();grid.SelectedIndex=0;
            Click(Btn("Desk"));Ready();
            Test(desks==1&&Reset(),"关闭单番工作台后重新读表并清选");
            grid.SelectAll();
            Test(grid.SelectedItems.Count==2&&!Btn("Desk").IsEnabled&&!Btn("Cancel").IsEnabled&&
                Btn("Sweep").IsEnabled,"多选不打开单番工作台，未排期不能撤销");
            Click(Btn("Sweep"));Ready();
            Test(sweeps==1&&Reset()&&db.SweepHistory("WeekA40",1).Length==0&&db.SweepHistory("WeekB40",1).Length==0,
                "关闭整周联搜不留下映射历史或旧选择");
        }
        foreach(var type in new[]{typeof(WeekWindow),typeof(WeekSweepWindow),typeof(SeasonDeskWindow)}){
            var hidden=new Style(type);
            hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
            hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
            hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
            app.Resources[type]=hidden;
            EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
                var window=(Window)sender;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    try{
                        if(window is WeekWindow week)Exercise(week);
                        else if(window is SeasonDeskWindow desk){
                            desks++;
                            Idle(desk,()=>((Button)desk.FindName("DeskRefresh")).IsEnabled);
                            Test(desk.Owner is WeekWindow&&((TextBlock)desk.FindName("DeskHeading")).Text.Contains("星港")&&
                                ((DataGrid)desk.FindName("DeskRows")).Items.Count==0,
                                "按季工作台沿用所选番剧，不从日历推断分集");
                        }else{
                            sweeps++;
                            var caption=((TextBlock)window.FindName("WeekSweepSummary")).Text;
                            Test(window.Owner is WeekWindow&&caption.Contains("400001.json")&&caption.Contains("400002.json")&&
                                !((Button)window.FindName("WeekSweepApply")).IsEnabled&&
                                !((Button)window.FindName("WeekSweepArm")).IsEnabled,
                                "联搜弹窗带入两部清单，不自动写入或登记");
                        }
                    }catch(Exception ex){failure??=ex;}
                    finally{window.Close();}
                }));
            }));
        }
        try{
            shelf.Show();shelf.UpdateLayout();
            var tabs=Find<TabControl>(shelf).Single();
            tabs.SelectedItem=tabs.Items.Cast<TabItem>().Single(t=>t.Header as string=="Bangumi 名单");
            shelf.UpdateLayout();
            var panel=Find<BangumiPanel>(shelf).Single();
            var more=Find<Expander>(panel).Single(e=>e.Header as string=="名单管理与整周追番");
            more.IsExpanded=true;shelf.UpdateLayout();
            Click((Button)panel.FindName("BgmWeek"));
            if(failure!=null)throw failure;
            Test(visits==1&&db.Control().Intent=="stopped"&&db.ShelfSchedules().Length==0&&
                db.Intakes().Count==0&&db.Submissions().Count==0,"从名单返回保持停机，无观察、接收或投稿");
        }finally{shelf.Close();app.Shutdown();}
    }
}
#endif
