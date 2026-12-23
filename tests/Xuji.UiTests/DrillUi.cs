#if !PRE_DRILL37
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void DrillUi(){
        var home=Directory.CreateTempSubdirectory("xuji-drill-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        using var current=new Store(RuntimePaths.Database);
        var original=current.Control();
        using var source=new Store(Path.Combine(home,"sample.db"));
        const string show="DrillUi37";
        source.UpsertLibraryShow(show,"演练样例","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})source.SetPermission(show,key,true);
        source.StartDrill();
        var started=source.Control();
        var platform=new DurableOfflinePlatform(Path.Combine(home,"sample.db.simulated-platform.db")){LoseNextResponse=true};
        var pending=new SubmissionCoordinator(source,platform)
            .Execute("offline-demo",show,1,1,"v1",started.Generation).GetAwaiter().GetResult();
        var snapshot=OfflineBackup.Create(Path.Combine(home,"sample.db"),Path.Combine(home,"snapshots")).Directory;
        var root=Path.Combine(home,"restore-drills");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        RestoreDrillWindow WindowFor(string? path)=>new(path){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var window=WindowFor(snapshot);
        T Ui<T>(string name) where T:FrameworkElement=>window.FindName("Drill"+name) as T??
            throw new InvalidOperationException("缺少演练控件："+name);
        Button ButtonFor(string name)=>Ui<Button>(name);
        string Note(string name)=>Ui<TextBlock>(name).Text;
        void Test(bool ok,string message){
            if(!ok)throw new InvalidOperationException(message+" · "+Note("Status"));
            Check(ok,"隔离恢复 WPF · "+message);
        }
        void Idle(){
            var watch=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(ButtonFor("Refresh").IsEnabled)return;
                Thread.Sleep(10);
            }while(watch.ElapsedMilliseconds<30000);
            throw new TimeoutException("隔离恢复超时："+Note("Status"));
        }
        void Press(string name,bool wait=true){
            var button=ButtonFor(name);
            if(!button.IsEnabled||!button.IsVisible||button.ActualHeight<=0)
                throw new InvalidOperationException("演练按钮未就绪："+name+" · "+Note("Status"));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(wait)Idle();
        }
        try{
            window.Show();Idle();
            var path=Ui<TextBox>("Path");
            var confirm=Ui<CheckBox>("Confirm");
            var history=Ui<ComboBox>("History");
            var inventory=Ui<DataGrid>("Inventory");
            var receipts=Ui<DataGrid>("Receipts");
            Test(path.Text==snapshot&&!confirm.IsEnabled&&!ButtonFor("Run").IsEnabled&&
                !ButtonFor("Export").IsEnabled&&!ButtonFor("Verify").IsEnabled&&!Directory.Exists(root),
                "打开指定快照不自动授权、不产生演练目录");
            Press("Inspect");
            Test(Note("Status").StartsWith("预检通过")&&Note("Summary").Contains("2 库")&&
                Note("Summary").Contains(Store.InstalledVersion??"开发版")&&Note("Summary").Contains("快照指纹")&&
                confirm.IsEnabled&&confirm.IsChecked==false&&!ButtonFor("Run").IsEnabled&&
                ButtonFor("Export").IsEnabled&&!Directory.Exists(root),"只读预检显示版本、双库和指纹，须另行确认");
            Test(inventory.IsReadOnly&&inventory.IsVisible&&inventory.Items.OfType<RestoreInventoryRow>()
                .Any(r=>r.Kind=="运行控制"&&r.Review),"首屏盘点提示原运行意图需核实");
            var tabs=Find<TabControl>(window).Single();
            tabs.SelectedIndex=1;Idle();
            Test(pending.State=="unknown"&&receipts.IsVisible&&receipts.IsReadOnly&&
                receipts.Items.OfType<RestoreReceiptRow>().Any(r=>r.Code=="未决有回执"&&r.Count==1&&r.Review),
                "切换回执页识别丢响应，不自动补账");
            confirm.IsChecked=true;
            Test(ButtonFor("Run").IsEnabled,"确认后允许创建停机副本");
            path.Text="";
            Test(!ButtonFor("Inspect").IsEnabled&&!ButtonFor("Run").IsEnabled&&!ButtonFor("Export").IsEnabled&&
                !confirm.IsEnabled&&confirm.IsChecked==false&&inventory.Items.Count==0&&receipts.Items.Count==0,
                "编辑路径立即作废旧预检和同意状态");
            path.Text=snapshot;
            Press("Inspect");confirm.IsChecked=true;
            var updates=new List<string>();
            var status=Ui<TextBlock>("Status");
            var descriptor=DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock))!;
            EventHandler watch=(_,_)=>updates.Add(status.Text);
            descriptor.AddValueChanged(status,watch);
            try{
                Press("Run",false);
                Test(!path.IsEnabled&&!ButtonFor("Refresh").IsEnabled&&!ButtonFor("Inspect").IsEnabled&&
                    !ButtonFor("Run").IsEnabled&&ButtonFor("Cancel").IsEnabled,"运行期间禁止换源和重复执行，提供取消入口");
                Idle();
            }finally{descriptor.RemoveValueChanged(status,watch);}
            Test(updates.Any(s=>s.Contains("基线"))&&Note("Status").StartsWith("演练完成")&&
                confirm.IsChecked==false&&!ButtonFor("Run").IsEnabled&&history.Items.Count==1&&history.SelectedItem is string,
                "界面接收实际基线进度，完成后选中唯一历史且重置确认");
            var directory=(string)history.SelectedItem;
            var result=RestoreDrill.Verify(directory).GetAwaiter().GetResult();
            Test(result.RestoredGeneration==started.Generation+1&&
                result.TrialGeneration==started.Generation+(Store.InstalledVersion==null?1:2)&&
                result.NeedsReview&&Note("Outcome").Contains("仍有待核记录")&&
                ButtonFor("Export").Content as string=="导出演练摘要…","真实分支代次正确，演练成功仍保留待核提示");
            Test(current.Control()==original&&original.Intent=="stopped"&&source.Control()==started&&
                source.Submissions().Single().State=="unknown"&&platform.SubmitCalls==1,
                "未切换当前库、未改源库控制和在途记录、未重发");
            File.AppendAllText(Path.Combine(snapshot,"offline.db"),"changed fixture");
            confirm.IsChecked=true;
            Press("Run");
            Test(!ButtonFor("Run").IsEnabled&&!ButtonFor("Export").IsEnabled&&!confirm.IsEnabled&&
                Note("Outcome")==""&&RestoreDrill.List(root).SequenceEqual([directory]),
                "预检后快照被篡改，拒绝执行并撤销旧结果");
            window.Close();
            window=WindowFor(null);
            window.Show();Idle();
            Test(Ui<ComboBox>("History").SelectedItem as string==directory&&ButtonFor("Verify").IsEnabled&&
                !ButtonFor("Inspect").IsEnabled,"重开窗口无需选择原快照即可定位历史");
            Press("Verify");
            Test(Note("Status").StartsWith("历史复核通过")&&Note("Outcome").Contains(directory)&&
                !ButtonFor("Export").IsEnabled,"源快照已坏仍能复核独立副本，禁止混用预检导出");
            File.AppendAllText(Path.Combine(result.Trial,"offline.db"),"changed trial");
            Press("Verify");
            Test(!Note("Status").StartsWith("历史复核通过")&&Note("Outcome")==""&&
                !ButtonFor("Export").IsEnabled&&current.Control()==original,"试开副本损坏时清除成功信息，不触碰当前库");
        }finally{window.Close();app.Shutdown();}
    }
}
#endif
