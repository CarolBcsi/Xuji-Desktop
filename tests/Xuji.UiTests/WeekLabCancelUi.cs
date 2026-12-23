#if !PRE_LAB43
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WeekLabCancelUi(string worker,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"实训取消 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-ui-lab-cancel-").FullName;
        RuntimePaths.TestDirectory=home;
        using var original=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)original.ActivateRelease(version);
        var before=original.Control();
        var log=original.Events().ToArray();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new WeekLabWindow{WorkerPath=Path.GetFullPath(worker),Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        T View<T>(string name) where T:FrameworkElement=>(T)window.FindName("WeekLab"+name);
        Button Btn(string name)=>View<Button>(name);
        string Status()=>View<TextBlock>("Status").Text;
        void Click(string name)=>Btn(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var encoder=View<TextBox>("Encoder");
        var consent=View<CheckBox>("Consent");
        var simulate=View<CheckBox>("Simulate");
        var rows=View<DataGrid>("Rows");
        void Until(Func<bool> done){
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!done()){
                if(watch.Elapsed.TotalSeconds>45)throw new TimeoutException("实训窗口未就绪："+Status());
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                Thread.Sleep(10);
            }
        }
        try{
            window.Show();window.UpdateLayout();
            encoder.Text=Path.GetFullPath(ffmpeg);
            consent.IsChecked=true;
            Test(Btn("Start").IsEnabled&&simulate.IsChecked!=true,"确认后默认仅准备，无模拟授权");
            Click("Start");
            Click("Cancel");
            Test(!Btn("Cancel").IsEnabled&&!Btn("Start").IsEnabled&&!Btn("Close").IsEnabled&&Status().Contains("正在取消"),
                "启动后立即取消，等待退出期间不得重入");
            Until(()=>Btn("Close").IsEnabled);
            Test(Status().Contains("已取消")&&consent.IsEnabled&&consent.IsChecked!=true&&
                simulate.IsChecked!=true&&!simulate.IsEnabled&&!Btn("Start").IsEnabled&&
                !Btn("Open").IsEnabled&&!Btn("Export").IsEnabled&&encoder.IsEnabled,
                "取消完成即撤权，不能把未完成的演练当成结果");
            Click("Start");
            Test(Status().Contains("已取消")&&!Btn("Cancel").IsEnabled,"过期启动事件不重放");
            consent.IsChecked=true;
            Test(Btn("Start").IsEnabled&&simulate.IsChecked!=true,"同窗重新确认只出片，允许再次启动");
            bool requested=false,deferred=false,closed=false;
            string root="";
            window.Closed+=(_,_)=>closed=true;
            ((INotifyCollectionChanged)rows.ItemsSource).CollectionChanged+=(_,e)=>{
                if(e.NewItems==null)return;
                foreach(WeekLabStep step in e.NewItems){
                    if(step.Stage=="准备")root=step.Detail;
                    if(step.Stage!="登记"||requested)continue;
                    requested=true;
                    // Close via the window chrome while collection notifications unwind.
                    window.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
                        window.Close();
                        deferred=!closed&&window.IsVisible&&!Btn("Cancel").IsEnabled&&
                            !Btn("Close").IsEnabled&&Status().Contains("正在取消");
                    }));
                }
            };
            Click("Start");
            Until(()=>closed||Btn("Close").IsEnabled);
            Test(requested&&deferred&&closed&&!window.IsVisible&&Status().Contains("已取消"),
                "登记后关窗先取消，待演练后台退出才真正关闭");
            var file=Path.Combine(root,"queue","offline.db");
            Test(Path.GetDirectoryName(root)==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
                Path.GetFileName(root).StartsWith("xuji-week-lab-",StringComparison.Ordinal)&&File.Exists(file),
                "再次启动只在新建的独立临时库登记两集");
            using var db=new Store(file);
            var batch=db.WeekIntakeHistory().Single();
            Test(db.Control().Intent=="stopped"&&db.Dispatch().Mode==WorkMode.Prepare&&
                batch is {Bound:0,Pending:0,Shows:2}&&batch.Items.Length==2&&
                batch.Items.All(i=>!i.Bind&&i.Status is "已失效" or "已交接")&&!db.StartOffline(batch.Generation,false),
                "重开已停机，登记等待不再有效，旧代次无法重新运行");
            Test(!db.Submissions().Any()&&!db.Deliveries().Any()&&!db.Transfers().Any()&&
                db.Shows().All(x=>!x.Upload),"仅准备演练关闭后无上传权限、模拟传输、投稿或回执");
            Test(RuntimePaths.TestDirectory==home&&original.Control()==before&&original.Events().SequenceEqual(log)&&
                !original.Inbox().Any()&&!original.Intakes().Any()&&!original.Submissions().Any(),
                "两种取消均未改变原库停机代次、事件和队列");
        }finally{
            if(window.IsVisible){
                window.Close();
                Until(()=>!window.IsVisible);
            }
            app.Shutdown();
        }
    }
}
#endif
