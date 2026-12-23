#if !PRE_SWEEP38
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void SweepUi(string fixture){
        const string show="SweepUi38";
        var home=Directory.CreateTempSubdirectory("xuji-sweep-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var folder=Directory.CreateDirectory(Path.Combine(home,"联搜 样例")).FullName;
        foreach(var file in Directory.GetFiles(fixture,"*.json"))
            File.Copy(file,Path.Combine(folder,Path.GetFileName(file)),false);
        var fileName=Path.Combine(folder,"sweep.json");
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        RouteSandbox.PreferRice(db);
        db.UpsertLibraryShow(show,"本地别名","",[],"");
        db.SetPermission(show,"tracking",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(folder,"calendar.json"))));
        db.BindBangumi(show,380001);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new SweepWindow(show,1,fileName){ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        T Ui<T>(string key) where T:FrameworkElement=>window.FindName("Sweep"+key) as T
            ??throw new InvalidOperationException("缺少联搜控件："+key);
        Button Btn(string key)=>Ui<Button>(key);
        string Status()=>Ui<TextBlock>("Status").Text;
        void Test(bool ok,string label){
            if(!ok)throw new InvalidOperationException(label+" · "+Status());
            Check(ok,"本机联搜 WPF · "+label);
        }
        void Idle(){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(Btn("Browse").IsEnabled)return;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<30000);
            throw new TimeoutException("联搜超时："+Status());
        }
        void Click(string key,bool wait=true){
            var btn=Btn(key);
            if(!btn.IsEnabled||!btn.IsVisible||btn.ActualHeight<=0)
                throw new InvalidOperationException("联搜按钮未就绪："+key+" · "+Status());
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(wait)Idle();
        }
        try{
            window.Show();Idle();
            var path=Ui<TextBox>("Path");
            var consent=Ui<CheckBox>("Confirm");
            var tabs=Ui<TabControl>("Tabs");
            var rows=Ui<DataGrid>("Rows");
            var routes=Ui<DataGrid>("Routes");
            var day=Ui<ComboBox>("Day");
            var time=Ui<TextBox>("Time");
            bool Inactive()=>!Btn("Apply").IsEnabled&&!Btn("Arm").IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false;
            Test(path.Text==fileName&&Inactive()&&rows.Items.Count==0&&routes.Items.Count==0&&Btn("Author").IsEnabled,
                "带清单打开不自动写入或登记，制作入口可用");
            Click("Preview",false);
            Test(!path.IsEnabled&&!Btn("Preview").IsEnabled&&!Btn("Author").IsEnabled&&Btn("Cancel").IsEnabled,
                "预检忙态锁定输入和重复入口");
            Click("Cancel");
            Test(Status().Contains("已取消")&&Inactive()&&rows.Items.Count==0&&db.SourceCandidates(show,1).Length==0,
                "取消预检不产生候选和确认权限");
            Click("Preview");
            var summary=Ui<TextBlock>("Summary").Text;
            Test(Status().StartsWith("预检完成")&&summary.Contains("380001")&&summary.Contains("周三")&&
                rows.IsReadOnly&&rows.IsVisible&&rows.Items.Cast<SweepRow>().Select(x=>x.Added).SequenceEqual([3,2,1])&&
                consent.IsEnabled&&consent.IsChecked==false&&!Btn("Apply").IsEnabled&&!day.IsEnabled,
                "按已关联的周三名单核对三个来源，停止时仍需单独同意");
            tabs.SelectedIndex=1;Idle();
            var seen=routes.Items.Cast<SweepRoute>().ToArray();
            Test(routes.IsReadOnly&&routes.IsVisible&&seen.Select(x=>x.Episode).SequenceEqual([1,2,3,4,5])&&
                seen[0] is {Provider:"xfdmnext",Line:"简中"}&&seen[1].Alternatives==1&&
                seen[2].Source=="FSDM"&&seen[4].Source=="AniCh","逐集页可见主源简中线、同集备选和两次缺口补位");
            consent.IsChecked=true;
            Test(Btn("Apply").IsEnabled&&!Btn("Arm").IsEnabled,"确认写入不同时授予观察许可");
            path.Text="";
            Test(Inactive()&&!Btn("Preview").IsEnabled&&rows.Items.Count==0&&routes.Items.Count==0&&tabs.SelectedIndex==0,
                "清空路径立即作废两页结果和旧同意");
            path.Text=fileName;Click("Preview");consent.IsChecked=true;
            File.AppendAllText(Path.Combine(folder,"fsdm-search.json")," ");
            Click("Apply");
            Test(Status().Contains("未完成")&&Inactive()&&db.SourceCandidates(show,1).Length==0,
                "确认前搜索页字节改变，整批拒绝且必须重新预检");
            Click("Preview");consent.IsChecked=true;Click("Apply");
            Test(Status().Contains("已写入 3")&&Inactive()&&db.SourceRoutes(show,1).Select(x=>x.Source)
                .SequenceEqual(seen.Select(x=>x.Source))&&db.ShelfSchedules().Length==0,
                "确认后真实映射与预检一致，尚无后台观察计划");
            Click("Preview");
            Test(Inactive()&&rows.Items.Cast<SweepRow>().All(x=>!x.Write&&x.Added==0),"重复预检不允许重复写入");
            db.StartDrill();Click("Preview");
            Test(day.IsEnabled&&time.IsEnabled&&day.SelectedIndex==0&&rows.Items.Count==3&&
                rows.Items.Cast<SweepRow>().All(x=>x.Schedule)&&!Btn("Arm").IsEnabled,
                "新代次须另行确认三条本机观察计划");
            consent.IsChecked=true;day.SelectedIndex=1;
            Test(Inactive()&&Ui<TextBlock>("Timing").Text.Contains("Bangumi"),"星期改变撤销同意，错开原更新日禁止登记");
            day.SelectedIndex=3;consent.IsChecked=true;time.Text="25:80";
            Test(Inactive(),"更改时间撤销同意，无效时分禁止登记");
            time.Text="19:45";consent.IsChecked=true;
            Test(Btn("Arm").IsEnabled&&!Btn("Apply").IsEnabled&&Ui<TextBlock>("Timing").Text.Contains("19:45"),
                "上海时间与更新日匹配后只能登记，不能改写映射");
            db.Stop();Click("Arm");
            Test(Status().Contains("未完成")&&Inactive()&&db.ShelfSchedules().Length==0,"预检后停机截断旧代次登记");
            db.StartDrill();Click("Preview");consent.IsChecked=true;Click("Arm");
            var plans=db.ShelfSchedules();
            Test(Status().Contains("已登记 3")&&Inactive()&&plans.Length==3&&plans.All(p=>
                p is {State:"等待",Weekday:3,Hour:19,Minute:45}&&Path.GetDirectoryName(p.File)==folder)&&
                plans.Select(p=>p.Hit.Source).Distinct().Count()==3,"登记三条独立计划且分别绑定本机详情与上海时刻");
            Click("Preview");
            Test(Inactive()&&rows.Items.Cast<SweepRow>().All(r=>!r.Schedule)&&db.ShelfSchedules().Length==3,
                "等待中的来源不重复登记");
            Click("Recent");
            var history=Ui<DataGrid>("History");
            Test(tabs.SelectedIndex==2&&history.Items.Count==2&&history.Items[0] is SweepRecord {Action:"登记观察",Sources:3,Episodes:5}
                &&history.Items[1] is SweepRecord {Action:"写入联搜",Mapped:3}&&!Btn("Reuse").IsEnabled,
                "历史只保留成功的整批写入与登记，按集去重");
            history.SelectedIndex=1;Idle();Click("Reuse");
            Test(Ui<TextBox>("Path").Text==fileName&&Inactive()&&tabs.SelectedIndex==0&&rows.Items.Count==0,
                "使用历史仅填路径，不复用同意或自动执行");
            db.Stop();
            Test(db.ShelfSchedules().All(p=>p.State=="已失效")&&db.Intakes().Count==0&&db.Submissions().Count==0&&
                db.Shows().Single() is {Tracking:true,Download:false,Upload:false},"停机后观察失效，未自动授权、接收或投稿");
        }finally{
            if(db.Control().Intent!="stopped")db.Stop();
            window.Close();app.Shutdown();
        }
    }
}
#endif
