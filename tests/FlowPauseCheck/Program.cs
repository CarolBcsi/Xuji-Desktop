using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    static int count;
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {++count} {message}");
    }
    static T Get<T>(object host,string field)=>(T)host.GetType().GetField(field,Members)!.GetValue(host)!;
    static void Set(object host,string field,object? value)=>host.GetType().GetField(field,Members)!.SetValue(host,value);
    static void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    [STAThread] static int Main(){
        var temp=new DirectoryInfo(Path.GetTempPath());
        if(temp.Root.FullName.Equals(@"C:\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请在非系统盘设置临时目录。");
        var root=Directory.CreateTempSubdirectory("Xuji-FlowPause-");
        RuntimePaths.TestDirectory=root.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{VerifyEvents();await VerifyDesktop();app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            // A just-finished shell refresh can still be disposing its read connection.
            for(int i=0;;i++){
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                root.Refresh();
                if(!root.Exists||!string.Equals(root.Parent?.FullName,Path.TrimEndingDirectorySeparator(temp.FullName),StringComparison.OrdinalIgnoreCase)||
                   !root.Name.StartsWith("Xuji-FlowPause-",StringComparison.Ordinal)||root.LinkTarget!=null)break;
                try{root.Delete(true);break;}
                catch(IOException)when(i<30){Thread.Sleep(50);}
            }
        }
    }
    static void VerifyEvents(){
        foreach(var mode in Enum.GetValues<PriorityMode>()){
            Check(new[]{"新增","补档","缺口"}.All(kind=>!CreatorWorkspace.ShouldPrepareTraffic(mode,kind)),
                $"{mode} 有可投稿件时，限流修订不抢占已排定的任务");
            Check(CreatorWorkspace.ShouldPrepareTraffic(mode,null),$"{mode} 无可投稿件时仍可处理修订");
        }
        var log=new EventLogPanel();
        T Find<T>(string id)=>(T)log.FindName("Log"+id);
        var grid=Find<DataGrid>("Grid");
        var detail=Find<TextBox>("Detail");
        var empty=Find<TextBlock>("Empty");
        var filter=Find<TextBox>("Search");
        var category=Find<ComboBox>("Category");
        var kind=Find<ComboBox>("Kind");
        var copy=Find<Button>("Copy");
        Check(empty.Visibility==Visibility.Visible&&!copy.IsEnabled&&grid.Items.Count==0,"尚无事件时显示空状态且不能复制");
        Click(Find<Button>("Pause"));
        var stamp=DateTimeOffset.UtcNow.ToString("O");
        EventRow Row(long id,string code,string text)=>new(id,stamp,code,text);
        EventRow[] entries=[
            Row(1,"WATCH_DOWNLOADED","同名番 / E3"),
            Row(2,"NATIVE_STATE","待核"),
            Row(3,"ONLINE_WATCH_REVIEW","来源待核"),
            Row(4,"SEASON_BOUND","绑定新合集"),
            Row(5,"SAMPLE_ORDER_VERIFIED","样例"),
            Row(6,"CREATOR_PAUSE","网络中断 / TimeoutException"),
            Row(7,"WORKER_RECOVERED","第 1 次"),
            Row(8,"ENCODER_SETTING",@"E:\草稿\demo.mp4")
        ];
        log.Refresh(entries);
        Check(grid.Items.Count==0&&empty.Text.Contains("继续刷新")&&Find<TextBlock>("Summary").Text.Contains("新到 8 条"),"暂停刷新时保留空表并提示新增记录");
        Click(Find<Button>("Latest"));
        Check(grid.Items.Count==8&&detail.Text.Contains("路径已隐藏")&&!detail.Text.Contains("demo.mp4"),"回到最新恢复刷新并隐藏路径");
        category.SelectedItem="追番与下载";
        Check(grid.Items.Count==2&&kind.Items.Count==3,"追番仅列出本类别事件类型");
        kind.SelectedValue="WATCH_DOWNLOADED";
        Check(grid.Items.Count==1&&detail.Text.Contains("分集原片下载完成")&&detail.Text.Contains("/ E3"),"中文下载结果保留集号");
        category.SelectedItem="B 站投稿";
        Check(kind.SelectedIndex==0&&grid.Items.Count==2&&detail.Text.Contains("TimeoutException"),"切换类别清除互斥筛选并保留诊断原因");
        filter.Text="投稿回执更新";
        Check(grid.Items.Count==1&&detail.Text.Contains("NATIVE_STATE"),"中文检索真实投稿回执");
        filter.Text="不存在的事件";
        Check(grid.Items.Count==0&&detail.Text==""&&!copy.IsEnabled&&empty.Text.Contains("清空筛选"),"无匹配时清除详情和选择");
        Click(Find<Button>("Clear"));
        Check(grid.Items.Count==8&&kind.Items.Count==9&&category.SelectedIndex==0,"清空后恢复所有类别与事件类型");
        category.SelectedItem="合集管理";
        Check(grid.Items.Count==1&&detail.Text.Contains("SEASON_BOUND"),"实际合集绑定与模拟核序分开显示");
        category.SelectedItem="模拟投稿";
        Check(grid.Items.Count==1&&detail.Text.Contains("SAMPLE_ORDER_VERIFIED"),"模拟核序仅在模拟投稿中显示");
        category.SelectedItem="队列运行";
        Check(grid.Items.Count==1&&detail.Text.Contains("本机后台已恢复"),"后台恢复归入队列运行");
        var scope=EventLogPanel.Summarize(Row(9,"SCOPE_PAUSE","upload: paused=False"));
        Check(scope.Contains("上传已解除暂停")&&!scope.Contains("False"),"首页和运行记录共用暂停摘要");
        Click(Find<Button>("Clear"));
        log.Refresh(Enumerable.Range(1,520).Select(i=>Row(i,"NATIVE_STATE","动态"+i)).ToArray());
        Check(grid.Items.Count==500&&detail.Text.Contains("#520"),"事件按新到旧显示且限制为最近 500 条");
    }
    static async Task VerifyHiddenPanels(){
        var stats=new ReceiptSummaryPanel{Visibility=Visibility.Collapsed};
        var resume=new ResumePanel{Visibility=Visibility.Collapsed};
        var continuity=new ContinuityPanel{Visibility=Visibility.Collapsed};
        var child=new Window{ShowActivated=false,ShowInTaskbar=false,Opacity=0,
            Content=new Grid{Children={stats,resume,continuity}}};
        try{
            child.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            Check(stats.IsLoaded&&Get<TextBlock>(stats,"status").Text==""&&!Get<bool>(stats,"reading")
                &&Get<TextBlock>(resume,"status").Text==""&&Get<TextBlock>(continuity,"heading").Text=="",
                "隐藏统计、接续与交接页已挂载，但不读取离线库");
            stats.Visibility=Visibility.Visible;
            for(int i=0;i<100&&Get<ReceiptOverview?>(stats,"current")==null;i++)await Task.Delay(30);
            Check(Get<ReceiptOverview?>(stats,"current")!=null&&Get<TextBlock>(stats,"empty").Text.Contains("暂无回执"),
                "打开统计页后读取真实的空库并展示空状态");
            stats.Visibility=Visibility.Collapsed;
            resume.Visibility=Visibility.Visible;
            for(int i=0;i<100&&resume.View==null;i++)await Task.Delay(30);
            Check(resume.View is {CanRecord:false}&&!resume.Busy,"进入接续页后才刷新本地进度");
            resume.Visibility=Visibility.Collapsed;
            continuity.Visibility=Visibility.Visible;
            Check(Get<TextBlock>(continuity,"heading").Text.Contains("本机离线队列"),"交接页面仅展示本地运行时长");
            continuity.Visibility=Visibility.Collapsed;
            stats.Visibility=Visibility.Visible;
            Check(Get<bool>(stats,"reading"),"重新打开统计页时重新核验数据");
            for(int i=0;i<100&&Get<bool>(stats,"reading");i++)await Task.Delay(30);
            Check(Get<ReceiptOverview?>(stats,"current")!=null&&!Get<bool>(stats,"reading"),"统计页完成刷新并释放数据库");
        }finally{child.Close();}
    }
    static async Task VerifyDesktop(){
        using var db=new Store(RuntimePaths.Database);
        Check(db.Control().Intent=="stopped"&&!CreatorProfile.Exists&&db.Shows().Count==0,"新建隔离库，无账号与真实任务");
        await VerifyHiddenPanels();
        var entry=new BangumiEntry(401,"星港假期","星港假期",1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.UpsertLibraryShow(show,entry.Name,entry.Chinese,[],"721");
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.UpsertLibraryShow("Outside","另一部","另一部",[],"");
        var host=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        // This test drives local buttons only. The command listener and login
        // restoration must not start, even when another desktop is open.
        foreach(string method in new[]{"StartCreatorCommands","RestoreStudioLogin"})
            host.Loaded-=typeof(MainWindow).GetMethod(method,Members)!.CreateDelegate<RoutedEventHandler>(host);
        try{
            host.Show();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var timer=Get<DispatcherTimer>(host,"timer");
            var recovery=Get<DispatcherTimer>(host,"recoveryTimer");
            var upload=host.UploadPauseButton;
            var prepare=host.PreparationPauseButton;
            Check(timer.IsEnabled&&!recovery.IsEnabled,"初始只启用显示刷新");
            db.SetScopePaused("upload","",true);
            Click(upload);
            Check(upload.Tag is true&&db.Pauses().Single().Paused&&host.Status.Text.Contains("未更改"),"按钮显示过期时不能意外解除暂停");
            Click(upload);
            Check(upload.Tag is false&&db.Control().Intent=="stopped"&&host.Status.Text.Contains("重新确认"),"解除暂停不会启动本地队列或全流程");
            host.ShowCreator();
            var pane=(CreatorWorkspace)host.StudioHost.Content;
            Set(pane,"waitingForFlow",true);
            Click(prepare);
            Check(!Get<bool>(pane,"waitingForFlow")&&prepare.Tag is true&&host.Status.Text.Contains("自动任务已停止"),"暂停准备立即撤销尚未完成的启动请求");
            Click(prepare);
            var previous=db.Dispatch();
            db.SetDispatch(previous with{Mode=WorkMode.Prepare});
            db.StartDrill();
            var slot=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
            Set(pane,"slot",slot);
            Set(pane,"flowAttached",true);
            Set(host,"ownedPreparation",db.Control().Generation);
            Set(host,"previousDispatch",previous);
            Check(pane.ContinuousRunning&&!pane.CancelForScopePause("其他番剧暂停","Outside"),"暂停不在投稿范围内的番剧不终止本次授权");
            var active=db.Control();
            Click(upload);
            Check(upload.Tag is true&&pane.ContinuousRunning&&slot.SameWorkflow(db,99,DateTimeOffset.UtcNow)&&
                !slot.SameScope(db,99,DateTimeOffset.UtcNow)&&db.Control()==active&&db.Dispatch().Mode==WorkMode.Prepare,
                "单独暂停上传拒绝新投稿，保留本轮准备和回查");
            Check(host.Status.Text.Contains("已暂停新投稿")&&host.PauseSummary.Text.Contains("上传"),"主窗提示仅暂停新投稿");
            Click(upload);
            Check(upload.Tag is false&&pane.ContinuousRunning&&slot.SameScope(db,99,DateTimeOffset.UtcNow)&&
                db.Control()==active&&db.Dispatch().Mode==WorkMode.Prepare&&host.Status.Text.Contains("已恢复投稿"),
                "解除上传暂停继续同一轮次和原范围");
            Click(prepare);
            Check(prepare.Tag is true&&!pane.ContinuousRunning&&!slot.ValidAt(DateTimeOffset.UtcNow)&&
                db.Control().Intent=="stopped"&&db.Dispatch()==previous&&host.Status.Text.Contains("重新确认"),
                "暂停准备立即撤销授权并停止自有准备队列");
            Click(prepare);
            Check(!pane.ContinuousRunning&&!db.Pauses().Any(x=>x.Paused)&&db.Control().Intent=="stopped","恢复准备后不自动重启或重新授权");
            await (Task)typeof(MainWindow).GetMethod("StopDesktop",Members)!.Invoke(host,[false])!;
            Check(timer.IsEnabled&&!recovery.IsEnabled&&db.Control().Intent=="stopped"&&host.StudioHost.Content==null,"全部停止后保留显示刷新、停止后台监督和投稿工作台");
            db.SetScopePaused("preparation","",true);
            for(int i=0;i<70&&prepare.Tag is not true;i++)await Task.Delay(50);
            Check(prepare.Tag is true&&host.PauseSummary.Text.Contains("准备"),"停机后通过真实定时刷新读取其他本地更改");
            Check(!CreatorProfile.Exists&&!db.NativePosts(99).Any()&&!db.Submissions().Any()&&!db.RenderJobs().Any(),"未创建登录、真实或模拟投稿及渲染任务");
        }finally{
            host.AllowSessionExit();host.Close();
        }
    }
}
