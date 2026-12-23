#if !PRE_HEALTH41
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void RepairHealthUi(string fixture){
        void Test(bool ok,string label)=>Check(ok,"日报修复 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-repair-window-").FullName;
        RuntimePaths.TestDirectory=home;
        var input=Directory.CreateDirectory(Path.Combine(home,"snapshots")).FullName;
        const string show="WeekA40",file="400001-fsdm-detail.json";
        var detail=Path.Combine(input,file);
        File.Copy(Path.Combine(fixture,file),detail);
        var update=File.ReadAllText(Path.Combine(fixture,"400001-fsdm-update.json"));
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        db.UpsertLibraryShow(show,"星港","星港",[],"");
        db.SetPermission(show,"tracking",true);
        db.ImportSourcePage("FSDM",show,1,File.ReadAllText(Path.Combine(fixture,"400001-fsdm-search.json")));
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        var hit=db.SourceCandidates(show,1).Single();
        var digest=Store.PackDigest(db.PreviewPack(hit,detail,"主线",0));
        db.ApplyPack(hit,detail,"主线",0,digest);
        db.StartDrill();
        var generation=db.Control().Generation;
        var id=db.ArmShelf(hit,detail,"主线",0,0,0,0,generation,digest);
        File.WriteAllText(detail,"{");
        var at=DateTimeOffset.UtcNow;
        Test(db.PollShelf(at,generation)&&db.SourceRoutes(show,1).Length==0&&
            db.ReadHealth().Rows.Single() is {Result:"待复核",CanRepair:false},
            "损坏快照撤下可用映射，运行中不开放修复");
        db.Stop();
        var stopped=db.Control();
        var row=db.ReadHealth().Rows.Single();
        Test(row.CanRepair&&row.Id==id&&row.Episodes.SequenceEqual([2,3])&&row.Current=="未知",
            "停止后只保留上次可信集号，不把异常当作无更新");

        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var window=new HealthRepairWindow(row){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        T View<T>(string suffix) where T:FrameworkElement=>(T)window.FindName("HealthRepair"+suffix);
        var preview=View<Button>("Preview");
        var apply=View<Button>("Apply");
        var close=View<Button>("Close");
        var consent=View<CheckBox>("Consent");
        var grid=View<DataGrid>("Rows");
        string Status()=>View<TextBlock>("Status").Text;
        void Press(Button button){
            if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)
                throw new InvalidOperationException(button.Name+" 不可用："+Status());
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(close.IsEnabled)return;
                Thread.Sleep(10);
            }while(elapsed.ElapsedMilliseconds<20000);
            throw new TimeoutException("修复窗口未就绪："+Status());
        }
        bool Revoked()=>!consent.IsEnabled&&consent.IsChecked!=true&&!apply.IsEnabled&&grid.Items.Count==0;
        try{
            window.Width=window.MinWidth;window.Height=window.MinHeight;
            window.Show();window.UpdateLayout();
            Test(preview.IsEnabled&&Revoked()&&grid.IsReadOnly&&grid.ActualHeight>0,
                "最小窗口初始不读取文件、不默认同意");
            Press(preview);
            Test(Revoked()&&Status().Contains("未完成")&&preview.IsEnabled,
                "原文件仍损坏时不能确认，可重新预检");
            File.WriteAllText(detail,update);
            Press(preview);
            Test(grid.Items.Count==3&&View<TextBlock>("Summary").Text.Contains("新增 1 集")&&
                View<TextBlock>("Source").Text.EndsWith(file,StringComparison.Ordinal)&&
                !View<TextBlock>("Source").Text.Contains(home)&&consent.IsEnabled&&!apply.IsEnabled&&
                db.SourceRoutes(show,1).Length==0,"预检展示三集差异和基本文件名，未提前写入");
            grid.SelectedIndex=1;
            Test(!apply.IsEnabled,"选择差异行不授予恢复权限");
            consent.IsChecked=true;
            Test(apply.IsEnabled,"用户勾选后才允许提交整条映射");
            // Valid JSON with identical episodes must still invalidate the exact file consent.
            File.WriteAllText(detail,update+" ");
            Press(apply);
            Test(Revoked()&&Status().Contains("未完成")&&db.SourceRoutes(show,1).Length==0&&
                db.ShelfSchedules().Single().State=="待复核","同集号文件字节变化使预检失效，无部分写入");
            Press(preview);
            Test(consent.IsEnabled&&!apply.IsEnabled&&consent.IsChecked!=true&&grid.Items.Count==3,
                "重新预检需要独立确认");
            consent.IsChecked=true;
            Press(apply);
            Test(Status().Contains("已恢复")&&Status().Contains("新增 1 集")&&!preview.IsEnabled&&
                !apply.IsEnabled&&!consent.IsEnabled&&consent.IsChecked!=true,
                "成功后显示新增数并锁定同一窗口的再次授权");
            var routes=db.SourceRoutes(show,1);
            Test(routes.Select(r=>r.Episode).SequenceEqual([2,3,6])&&
                routes.All(r=>r.Source=="FSDM"&&r.Line=="主线"&&!r.Attachment),
                "按原站原线路恢复全部映射，不生成附件");
            var events=db.Events().Count(e=>e.Kind=="SHELF_REPAIR");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Test(events==1&&db.Events().Count(e=>e.Kind=="SHELF_REPAIR")==events&&
                db.ShelfSchedules().Single() is {State:"已修复",Next:null}&&db.Control()==stopped,
                "重复点击不重放，原计划仍不可领取");
            using var reopened=new Store(RuntimePaths.Database);
            Test(reopened.ReadHealth().Rows.Single() is {CanRepair:false,Result:"已修复"} repaired&&
                repaired.Added.SequenceEqual([6])&&reopened.Control()==stopped&&
                reopened.SourceRoutes(show,1).SequenceEqual(routes)&&
                reopened.Intakes().Count==0&&reopened.RenderJobs().Count==0&&reopened.Submissions().Count==0,
                "重开后仅保留修复映射，无观察重启、收件、剪辑或投稿");
        }finally{window.Close();app.Shutdown();}
    }
}
#endif
