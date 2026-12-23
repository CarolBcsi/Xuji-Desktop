#if !PRE_LAB43
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WeekLabRunUi(string worker,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"实训完成 WPF · "+label);
        const string a="WeekA40",b="WeekB40";
        var home=Directory.CreateTempSubdirectory("xuji-ui-lab-run-").FullName;
        RuntimePaths.TestDirectory=home;
        using var original=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is string version)original.ActivateRelease(version);
        original.UpsertLibraryShow("Keep43","保留番","保留番",[],"");
        var before=original.Control();
        var events=original.Events().ToArray();
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new WeekLabWindow{WorkerPath=Path.GetFullPath(worker),Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        T View<T>(string key) where T:FrameworkElement=>(T)window.FindName("WeekLab"+key);
        Button Btn(string key)=>View<Button>(key);
        string Text(string key)=>View<TextBlock>(key).Text;
        void Click(string key)=>Btn(key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var consent=View<CheckBox>("Consent");
        var simulate=View<CheckBox>("Simulate");
        var encoder=View<TextBox>("Encoder");
        var grid=View<DataGrid>("Rows");
        var live=new List<WeekLabStep>();
        ((INotifyCollectionChanged)grid.ItemsSource).CollectionChanged+=(_,e)=>{
            if(e.NewItems!=null&&Btn("Cancel").IsEnabled)live.AddRange(e.NewItems.Cast<WeekLabStep>());
        };
        void Pump(){
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            window.UpdateLayout();
        }
        try{
            window.Show();Pump();
            encoder.Text=Path.GetFullPath(ffmpeg);
            consent.IsChecked=true;
            simulate.IsChecked=true;
            Test(Btn("Start").IsVisible&&Btn("Start").IsEnabled&&Text("Summary").Contains("仅星港模拟投稿"),
                "选定本机工具并额外许可星港，启动前显示范围");
            Click("Start");
            Click("Start");
            Test(Btn("Cancel").IsEnabled&&!Btn("Start").IsEnabled&&!Btn("Close").IsEnabled&&
                !consent.IsEnabled&&!simulate.IsEnabled&&!encoder.IsEnabled&&!Btn("Pick").IsEnabled&&
                !Btn("Export").IsEnabled&&!Btn("Open").IsEnabled,"启动双击后锁住工具、授权和结果入口，仅允许取消");
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(!Btn("Close").IsEnabled&&clock.Elapsed.TotalSeconds<200){
                Pump();Thread.Sleep(15);
            }
            Pump();
            if(!Btn("Export").IsEnabled)throw new InvalidOperationException("演练未完成："+Text("Status"));
            var steps=grid.Items.Cast<WeekLabStep>().ToArray();
            Test(live.Count>=4&&live.SequenceEqual(steps.Take(live.Count))&&live.Any(s=>s.Stage=="登记"),
                "工作中实时追加独立库准备、联搜、缺集与整批登记进度");
            Test(steps.Select(s=>s.Stage).SequenceEqual(new[]{"准备","联搜","缺集","登记","交接","交接","成片","成片","回查","停机"})&&
                steps.Select(s=>s.Show).Skip(4).SequenceEqual(new[]{a,b,a,b,a,""}),
                "两集按序交接并各自出片，仅星港有回查，停机收尾");
            Test(grid.IsReadOnly&&grid.ActualHeight>0&&Text("Summary").Contains("2 份成片")&&
                Text("Summary").Contains("仅星港模拟投稿并回查")&&Text("Summary").Contains("演练后台已停")&&
                Btn("Open").IsEnabled&&Btn("Export").IsEnabled&&Btn("Close").IsEnabled&&!Btn("Cancel").IsEnabled,
                "完成摘要明确成片、模拟和停机范围，开放目录与报告");
            var root=steps[0].Detail;
            var file=Path.Combine(root,"queue","offline.db");
            Test(Text("Status").Contains(root)&&Path.GetDirectoryName(root)==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&
                root!=home&&Path.GetFileName(root).StartsWith("xuji-week-lab-",StringComparison.Ordinal)&&File.Exists(file),
                "完成提示与准备步骤指向同一独立临时库");
            using var db=new Store(file);
            var batch=db.WeekIntakeHistory().Single();
            Test(db.Control().Intent=="stopped"&&batch is {Pending:0,Handed:2,Bound:1,Shows:2}&&
                batch.Items.Single(x=>x.Bind).Show==a&&batch.Items.All(x=>x.Season==1&&x.Episode==3)&&db.Intakes().Count==2,
                "重开演练库核对停机和唯一批次，授权不跨番");
            var renders=db.RenderJobs();
            Test(renders.Count==2&&renders.All(r=>r.State=="completed"&&File.Exists(r.Output)&&new FileInfo(r.Output).Length>0)&&
                renders.Select(x=>MediaEngine.Hash(x.Output)).Distinct().Count()==2,
                "两份真实拼接成片均存在且指纹不同");
            var receipt=db.Submissions().Single();
            var delivery=db.Deliveries().Single();
            var transfer=db.Transfers().Single();
            var response=steps.Single(s=>s.Stage=="回查");
            Test(receipt is {Show:a,State:"accepted"}&&delivery is {Show:a,State:"回读一致"}&&
                delivery.Aid==receipt.Aid&&transfer.Percent==100&&transfer.RenderId==delivery.RenderId&&
                response.Detail.Contains(receipt.Aid.ToString())&&response.Detail.Contains(receipt.Bvid)&&
                response.Detail.Contains("非线上投稿"),"界面回查双编号与唯一星港模拟受理及传输一致");
            Click("Start");Click("Cancel");Pump();
            Test(!Btn("Start").IsEnabled&&!Btn("Cancel").IsEnabled&&!encoder.IsEnabled&&
                !consent.IsEnabled&&consent.IsChecked!=true&&!simulate.IsEnabled&&simulate.IsChecked!=true&&
                grid.Items.Cast<WeekLabStep>().SequenceEqual(steps)&&db.Submissions().Single()==receipt,
                "完成后清空许可，重复启动和取消事件不重放");
            Click("Close");
            Test(!window.IsVisible&&RuntimePaths.TestDirectory==home&&original.Control()==before&&before.Intent=="stopped"&&
                original.Shows().Single().Id=="Keep43"&&original.Events().SequenceEqual(events)&&original.ConfiguredEncoder()==null&&
                !original.Inbox().Any()&&!original.RenderJobs().Any()&&!original.Submissions().Any(),
                "关闭后原工作区名单、工具、事件、停机代次及空队列不变");
        }finally{
            if(window.IsVisible){
                window.Close();
                var limit=System.Diagnostics.Stopwatch.StartNew();
                while(window.IsVisible&&limit.Elapsed.TotalSeconds<25){Pump();Thread.Sleep(15);}
            }
            app.Shutdown();
        }
    }
}
#endif
