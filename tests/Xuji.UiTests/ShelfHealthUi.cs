#if !PRE_HEALTH41
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ShelfHealthUi(string fixture){
        void Test(bool ok,string label)=>Check(ok,"观察日报 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-health-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var folder=Directory.CreateDirectory(Path.Combine(home,"weekly")).FullName;
        foreach(var path in Directory.GetFiles(fixture,"*.json"))File.Copy(path,Path.Combine(folder,Path.GetFileName(path)));
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        db.UpsertLibraryShow("WeekA40","星港","星港",[],"");
        db.UpsertLibraryShow("WeekB40","云帆","云帆",[],"");
        foreach(var id in new[]{"WeekA40","WeekB40"})db.SetPermission(id,"tracking",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(folder,"calendar.json"))));
        var first=db.ReadWeek(1);
        db.BindWeek(first,first.Rows);
        WeekPreview Preview(){
            var sheet=db.ReadWeek(1);
            return db.PreviewWeek(sheet,sheet.Filter(0,"","可联搜"),folder);
        }
        db.ApplyWeek(Preview());
        db.StartDrill();
        db.ArmWeek(Preview(),19,35);
        var generation=db.Control().Generation;
        var wed=UpdateWindow.Next(DateTimeOffset.UtcNow,3,19,35);
        void Poll(DateTimeOffset at){
            int n=0;
            while(n<7&&db.PollShelf(at,generation))n++;
            if(n!=3)throw new InvalidDataException("演练周三应检查星港三个来源");
        }
        var detail=Path.Combine(folder,"400001-fsdm-detail.json");
        File.Copy(Path.Combine(folder,"400001-fsdm-update.json"),detail,true);
        Poll(wed);
        File.WriteAllText(detail,"{");
        Poll(wed.AddDays(7));
        db.Stop();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Idle(Window w,Func<bool> done){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(done())return;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<20000);
            throw new TimeoutException(w.Title+" 未就绪");
        }
        static void Click(Button b){
            if(!b.IsEnabled||!b.IsVisible||b.ActualWidth<=0)throw new InvalidOperationException(b.Name+" 未就绪");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        int visits=0;
        Exception? failed=null;
        void Inspect(HealthWindow w){
            visits++;
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("Health"+key);
            Button Btn(string key)=>Get<Button>(key);
            var grid=Get<DataGrid>("Rows");
            var combo=Get<ComboBox>("Group");
            var search=Get<TextBox>("Search");
            string Text(string key)=>Get<TextBlock>(key).Text;
            ShelfHealth[] Rows()=>grid.Items.Cast<ShelfHealth>().ToArray();
            void Ready()=>Idle(w,()=>Btn("Refresh").IsEnabled&&grid.IsEnabled);
            bool Clear()=>grid.SelectedItem==null&&!Btn("Repair").IsEnabled;
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            Ready();
            if(w.Owner is ShelfScheduleWindow){
                Test(visits==2&&Rows().Length==6&&Clear()&&combo.SelectedIndex==0&&Text("Summary").Contains("已停止"),
                    "计划记录入口重新读取六条历史，不继承上个窗口的选择");
                return;
            }
            Test(w.Owner is WeekWindow&&Rows().Length==6&&grid.IsReadOnly&&grid.FrozenColumnCount==2&&
                grid.ActualHeight>60&&Clear()&&Btn("Export").IsEnabled,"整周入口在最小窗口显示只读日报，固定前两列");
            Test(Text("Summary").Contains("待复核 1")&&Text("Summary").Contains("未检查 3")&&
                Text("Summary").Contains("无新增 2"),"坏页、未到更新日和确实无新增分别计数");
            combo.SelectedItem="未检查";search.Text="雲帆";Ready();
            Test(Rows().Length==3&&Rows().All(x=>x.Show=="WeekB40"&&x.Current=="未知"&&x.Checked==null),
                "繁体关键词与未检查交叉筛选，仅显示周日三条");
            grid.SelectedIndex=0;
            Test(!Btn("Repair").IsEnabled,"未检查记录不开放修复");
            combo.SelectedItem="待复核";Ready();
            Test(Clear()&&Rows().Length==0&&!Btn("Export").IsEnabled&&Text("Status").Contains("没有匹配"),
                "空筛选提示无匹配，清除选择并禁导出");
            search.Text="FSDM";Ready();
            var bad=Rows().Single();
            Test(bad.Show=="WeekA40"&&bad.Source=="FSDM"&&bad.Current=="未知"&&bad.Trusted==wed&&
                bad.Checked==wed.AddDays(7)&&bad.Episodes.SequenceEqual([2,3,6])&&bad.Added.Length==0,
                "失败行保留上周的三集及可信时钟，本周检查不虚报新增");
            grid.SelectedIndex=0;
            Test(Btn("Repair").IsEnabled&&Text("Detail").Contains("2、3、6")&&Text("Detail").Contains("未知")&&
                Text("Detail").Contains(bad.TrustedText)&&Text("Detail").Contains(bad.Advice)&&!Text("Detail").Contains(home),
                "停机后选中待核行可修复，详情列出历史、建议而不显示本机路径");
            Click(Btn("Refresh"));Ready();
            Test(Clear()&&Rows().Single().Id==bad.Id&&Btn("Export").IsEnabled,
                "刷新保留关键词与状态，撤销上次选择");
            grid.SelectedIndex=0;
            Click(Btn("Clear"));Ready();
            Test(Clear()&&Rows().Length==6&&search.Text==""&&combo.SelectedIndex==0,
                "清除筛选后不得沿用原修复资格");
            combo.SelectedItem="无新增";Ready();grid.SelectedIndex=0;
            Test(Rows().Length==2&&Rows().All(x=>x.Current!="未知")&&!Btn("Repair").IsEnabled,
                "两条成功观察允许查看实际集数而不开放修复");
            combo.SelectedItem="待复核";Ready();grid.SelectedIndex=0;
            db.StartDrill();
            Click(Btn("Repair"));Idle(w,()=>Btn("Refresh").IsEnabled);
            Test(Clear()&&!grid.IsEnabled&&!Btn("Export").IsEnabled&&Text("Status").Contains("已变化"),
                "打开前代次变化，拦截旧选择并要求刷新");
            Click(Btn("Refresh"));Ready();grid.SelectedIndex=0;
            Test(!Btn("Repair").IsEnabled&&Text("Detail").Contains("全部停止")&&Text("Summary").Contains("离线运行"),
                "运行中仍能查阅历史，仅提示停机复核");
            db.Stop();
        }
        foreach(var type in new[]{typeof(HealthWindow),typeof(HealthRepairWindow)}){
            var hidden=new Style(type);
            hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
            hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
            hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
            app.Resources[type]=hidden;
            EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
                var child=(Window)sender;
                child.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    try{
                        if(child is not HealthWindow report)throw new InvalidOperationException("已失效的选择不应打开修复窗口");
                        Inspect(report);
                    }catch(Exception ex){failed??=ex;}
                    finally{child.Close();}
                }));
            }));
        }
        void Open(Window owner,string key){
            owner.Opacity=0;owner.ShowActivated=false;owner.ShowInTaskbar=false;
            owner.Width=owner.MinWidth;owner.Height=owner.MinHeight;
            var entry=(Button)owner.FindName(key);
            owner.Show();
            try{
                Idle(owner,()=>entry.IsEnabled&&entry.IsVisible);
                Click(entry);
                Idle(owner,()=>entry.IsEnabled);
                if(failed!=null)throw failed;
            }finally{owner.Close();}
        }
        try{
            Open(new WeekWindow(),"WeekHealth");
            Open(new ShelfScheduleWindow(null),"ShelfHealth");
            Test(visits==2&&db.Control().Intent=="stopped"&&db.ShelfSchedules().All(x=>x.State!="等待")&&
                db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0&&db.Jobs().Count==0,
                "两个实际入口均返回，计划未重开且无接收、渲染或投稿");
        }finally{app.Shutdown();}
    }
}
#endif
