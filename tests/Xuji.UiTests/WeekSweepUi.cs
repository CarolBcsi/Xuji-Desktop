#if !PRE_WEEK40
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WeekSweepUi(string fixture){
        const string a="WeekA40",b="WeekB40";
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-week-ui-").FullName;
        var folder=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory,"周表 清单")).FullName;
        var partialFolder=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory,"缺一份清单")).FullName;
        foreach(var file in Directory.GetFiles(fixture,"*.json")){
            var leaf=Path.GetFileName(file);
            File.Copy(file,Path.Combine(folder,leaf));
            if(leaf!="400002.json")File.Copy(file,Path.Combine(partialFolder,leaf));
        }
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(folder,"calendar.json"))));
        foreach(var (id,title,subject) in new[]{(a,"星港",400001),(b,"云帆",400002)}){
            db.UpsertLibraryShow(id,title,title,[],"");
            db.SetPermission(id,"tracking",true);
            db.BindBangumi(id,subject);
        }
        var af=RouteSandbox.PreferRice(db);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var week=new WeekWindow(1){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        void Test(bool ok,string label)=>Check(ok,"整周联搜 WPF · "+label);
        void Press(Button button){
            if(!button.IsEnabled||!button.IsVisible||button.ActualHeight<=0)
                throw new InvalidOperationException("按钮未就绪："+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Idle(Window window,string prefix,string ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(((Button)window.FindName(prefix+ready)).IsEnabled)return;
                Thread.Sleep(10);
            }while(timer.ElapsedMilliseconds<30000);
            throw new TimeoutException(((TextBlock)window.FindName(prefix+"Status")).Text);
        }
        void Exercise(WeekSweepWindow dialog,bool schedule){
            T Ui<T>(string key) where T:FrameworkElement=>(T)dialog.FindName("WeekSweep"+key);
            Button Btn(string key)=>Ui<Button>(key);
            void Ready()=>Idle(dialog,"WeekSweep","Browse");
            void Click(string key){Press(Btn(key));Ready();}
            var path=Ui<TextBox>("Path");
            var items=Ui<DataGrid>("Items");
            var rows=Ui<DataGrid>("Rows");
            var routes=Ui<DataGrid>("Routes");
            var confirm=Ui<CheckBox>("Confirm");
            var authorize=Ui<CheckBox>("ScheduleConsent");
            var time=Ui<TextBox>("Time");
            var status=Ui<TextBlock>("Status");
            bool Cleared()=>!items.HasItems&&!rows.HasItems&&!routes.HasItems&&confirm.IsChecked==false&&
                authorize.IsChecked==false&&!Btn("Apply").IsEnabled&&!Btn("Arm").IsEnabled;
            dialog.Width=dialog.MinWidth;dialog.Height=dialog.MinHeight;Ready();
            if(!schedule){
                Test(dialog.Owner==week&&Cleared()&&!Btn("Preview").IsEnabled&&Btn("Apply").IsVisible&&
                    !Btn("Arm").IsVisible,"停机从已关联两番进入，未选目录不能预检或批量确认");
                path.Text=partialFolder;Click("Preview");
                Test(items.Items.Count==2&&items.Items.Cast<WeekItem>().Count(i=>i.Sweep==null)==1&&
                    !confirm.IsEnabled&&!Btn("Apply").IsEnabled&&db.SourceRoutes(a,1).Length==0,
                    "第二番清单缺失时保留诊断，不允许只写入第一番");
                path.Text=folder;Click("Preview");
                Test(items.Items.Cast<WeekItem>().Select(x=>x.Episodes).SequenceEqual([5,4])&&
                    confirm.IsEnabled&&!Btn("Apply").IsEnabled&&items.ActualHeight>40&&rows.ActualHeight>40,
                    "最小窗口可见两番及来源详情，预检五集与四集不代替授权");
                var tabs=Ui<TabControl>("Tabs");
                Test(rows.Items.Count==3&&rows.Items.Cast<SweepRow>().All(r=>r.Write&&
                        r.SearchFile.StartsWith("400001-")&&r.DetailFile.StartsWith("400001-"))&&
                    rows.Items.Cast<SweepRow>().First() is {Line:"简中",Provider:"xfdmnext"},
                    "首部显示三份来源及对应搜索和详情文件，简中优先");
                tabs.SelectedIndex=1;Ready();
                SweepRoute[] Choices()=>routes.Items.Cast<SweepRoute>().ToArray();
                Test(routes.IsVisible&&Choices().Select(x=>x.Source).SequenceEqual([af,af,"FSDM",af,"AniCh"])&&
                    Choices().Single(x=>x.Alternatives>0).Episode==2,
                    "逐集首选依来源顺序而非清单顺序，第二集有候补");
                items.SelectedIndex=1;Ready();
                Test(Choices().Select(x=>x.Source).SequenceEqual([af,"FSDM",af,"AniCh"])&&
                    Choices().Single(x=>x.Alternatives>0).Episode==1&&
                    Ui<TextBlock>("Detail").Text.Contains("400002.json"),
                    "切至周日番刷新候补、来源和清单身份");
                confirm.IsChecked=true;
                Test(Btn("Apply").IsEnabled&&confirm.Content.ToString()!.Contains("6"),
                    "高亮一部不缩小整批六条来源的确认范围");
                path.Text=partialFolder;Ready();
                Test(Cleared(),"已授权后改目录立即丢弃详情、授权和写入权限");
                path.Text=folder;Click("Preview");confirm.IsChecked=true;Click("Apply");
                Test(Cleared()&&status.Text.Contains("已写入 6")&&
                    db.SourceRoutes(a,1).Length==5&&db.SourceRoutes(b,1).Length==4&&db.ShelfSchedules().Length==0,
                    "整批写入六个来源、九个番集，不自动排期");
                return;
            }
            path.Text=folder;Click("Preview");
            Test(!Btn("Apply").IsVisible&&Btn("Arm").IsVisible&&!Btn("Arm").IsEnabled&&authorize.IsEnabled&&
                items.Items.Cast<WeekItem>().Select(i=>(i.Day,i.Schedules)).SequenceEqual([("周三",3),("周日",3)]),
                "离线启动后重新预检，两部按各自更新日排期且须单独同意");
            authorize.IsChecked=true;time.Text="24:00";
            Test(!authorize.IsEnabled&&authorize.IsChecked==false&&!Btn("Arm").IsEnabled,
                "无效上海时刻清空并禁止确认");
            time.Text="12:00";authorize.IsChecked=true;time.Text="09:17";
            Test(authorize.IsEnabled&&authorize.IsChecked==false&&!Btn("Arm").IsEnabled,
                "有效时刻改动也必须重新授权");
            authorize.IsChecked=true;Click("Arm");
            var plans=db.ShelfSchedules();
            Test(Cleared()&&status.Text.Contains("已登记 6")&&plans.Length==6&&
                 plans.Count(p=>p.Hit.Show==a&&p.Weekday==3)==3&&plans.Count(p=>p.Hit.Show==b&&p.Weekday==7)==3&&
                 plans.All(p=>p.State=="等待"&&p.Hour==9&&p.Minute==17&&p.Last==null),
                 "按上海 09:17 分别保存周三与周日三条计划，不自动执行");
        }
        int dialogs=0;
        Exception? failure=null;
        var hidden=new Style(typeof(WeekSweepWindow));
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        app.Resources[typeof(WeekSweepWindow)]=hidden;
        EventManager.RegisterClassHandler(typeof(WeekSweepWindow),FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender,_)=>{
                var dialog=(WeekSweepWindow)sender;
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    try{Exercise(dialog,++dialogs==2);}
                    catch(Exception ex){failure??=ex;}
                    finally{dialog.Close();}
                }));
            }));
        try{
            var grid=(DataGrid)week.FindName("WeekRows");
            var consent=(CheckBox)week.FindName("WeekConsent");
            Button Btn(string key)=>(Button)week.FindName("Week"+key);
            void Ready()=>Idle(week,"Week","Refresh");
            void Open(){
                grid.SelectAll();Ready();Press(Btn("Sweep"));Ready();
                if(failure!=null)throw failure;
            }
            week.Show();Ready();Open();
            db.StartDrill();Press(Btn("Refresh"));Ready();Open();
            Test(dialogs==2&&grid.SelectedItems.Count==0&&grid.Items.Count==2&&
                grid.Items.Cast<WeekRow>().All(r=>r.Waiting==3)&&!Btn("Cancel").IsEnabled,
                "返回周表更新等待数并清除整批选择");
            grid.SelectAll();Ready();consent.IsChecked=true;
            grid.SelectedItems.Remove(grid.Items[0]);Ready();
            Test(consent.IsChecked==false&&!Btn("Cancel").IsEnabled&&grid.SelectedItems.Count==1,
                "撤销范围从两部变更为一部时原授权作废");
            consent.IsChecked=true;Press(Btn("Cancel"));Ready();
            Test(db.ShelfSchedules().Count(p=>p.State=="已撤销"&&p.Hit.Show==b)==3&&
                db.ShelfSchedules().Count(p=>p.State=="等待"&&p.Hit.Show==a)==3&&db.SourceRoutes(b,1).Length==4,
                "撤销周日三条只停观察，不影响周三或删除映射");
            grid.SelectedIndex=0;Ready();consent.IsChecked=true;Press(Btn("Cancel"));Ready();
            db.Stop();
            Test(db.ShelfSchedules().All(p=>p.State=="已撤销")&&db.SweepHistory(a,1).Length==2&&
                db.SweepHistory(b,1).Length==2&&db.Shows().All(s=>s.Tracking&&!s.Download&&!s.Upload)&&
                db.Intakes().Count==0&&db.Submissions().Count==0&&db.Control().Intent=="stopped",
                "撤销余下观察保留历史，全程未提升权限、接收或投稿");
        }finally{
            if(db.Control().Intent!="stopped")db.Stop();
            week.Close();app.Shutdown();
        }
    }
}
#endif
