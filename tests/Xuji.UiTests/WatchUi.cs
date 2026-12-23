#if !PRE_WATCH
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void WatchUi(){
        var home=Directory.CreateTempSubdirectory("xuji-watch-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static T View<T>(Window w,string name) where T:FrameworkElement =>
            Find<T>(w).Single(x=>x.Name==name&&x.IsVisible&&x.ActualHeight>0);
        static void Settle(Window w){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            while(true){
                w.UpdateLayout();
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(w is not ShelfScheduleWindow||View<TabControl>(w,"ShelfTabs").IsEnabled)return;
                if(clock.ElapsedMilliseconds>12000)throw new TimeoutException("分集窗口未完成："+View<TextBlock>(w,"ShelfStatus").Text);
                Thread.Sleep(10);
            }
        }
        static void Open(Window w){
            w.ShowActivated=w.ShowInTaskbar=false;
            w.Opacity=0;
            w.Show();
            Settle(w);
        }
        static void Press(Window w,string name){
            var button=View<Button>(w,name);
            if(!button.IsEnabled)throw new InvalidOperationException(name+" 未启用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(w);
        }
        static void Assert(bool ok,string label)=>Check(ok,"追踪计划 WPF · "+label);
        try{
            using var db=new Store(RuntimePaths.Database);
            const string id="Harbor41";
            db.UpsertLibraryShow(id,"星港","星港",[],"");
            db.SetPermission(id,"tracking",true);
            db.SaveBangumiCalendar([new(41001,"Star Harbor","星港",5,2026)]);
            db.BindBangumi(id,41001);
            db.ImportSourcePage("FSDM",id,1,"""[{"title":"星港","link":"https://example.invalid/detail/41"}]""");
            db.BindSource(db.SourceCandidates(id,1).Single(),true);
            var hit=db.SourceCandidates(id,1).Single();
            var file=Path.Combine(home,"双线路.json");
            File.WriteAllText(file,"""
                {"source":"FSDM","work":"https://example.invalid/detail/41","title":"星港","season":1,
                 "lines":[{"name":"原声","episodes":[1]},{"name":"简中","episodes":[13,14]}]}
                """);
            var w=new ShelfScheduleWindow(hit);
            Open(w);
            View<TextBox>(w,"ShelfFile").Text=file;
            Press(w,"ShelfRead");
            var lines=View<ComboBox>(w,"ShelfLine");
            var days=View<ComboBox>(w,"ShelfFrequency");
            var map=View<DataGrid>(w,"ShelfMap");
            var offset=View<TextBox>(w,"ShelfOffset");
            var time=View<TextBox>(w,"ShelfTime");
            var consent=View<CheckBox>(w,"ShelfConsent");
            var arm=View<Button>(w,"ShelfArm");
            var apply=View<Button>(w,"ShelfApply");
            Assert(lines.Items.Count==2&&days.Items.Count==2&&days.Items[1].ToString()!.Contains("周五"),
                "分集双线路与 Bangumi 更新日可选");
            lines.SelectedItem="简中";offset.Text="-12";days.SelectedIndex=1;
            Press(w,"ShelfPreview");
            var row=map.Items[0];
            int Field(string key)=>(int)row.GetType().GetProperty(key)!.GetValue(row)!;
            Assert(map.IsReadOnly&&map.Items.Count==2&&Field("Original")==13&&Field("Episode")==1,
                "指定简中线路后上游 13 集映射为本地 1 集");
            Assert(apply.IsEnabled&&!arm.IsEnabled&&!consent.IsEnabled&&db.SourceRoutes(id,1).Length==0,
                "停止期间可预览不写入，不能启动计划");
            offset.Text="-13";
            Assert(!apply.IsEnabled&&map.Items.Count==0,"改偏移撤销已有预览");
            Press(w,"ShelfPreview");
            Assert(!apply.IsEnabled&&map.Items.Count==0&&View<TextBlock>(w,"ShelfStatus").Text.Contains("操作未完成"),
                "拒绝映射至第 0 集");
            offset.Text="-12";
            var report=db.PreviewPack(hit,file,"简中",-12);
            db.ApplyPack(hit,file,"简中",-12,Store.PackDigest(report));
            var routes=db.SourceRoutes(id,1);
            Assert(routes.Length==2&&routes.All(r=>r.Line=="简中"&&!r.Attachment),"只导入分集证据，无媒体附件");
            db.StartOffline(db.Control().Generation,false);
            Press(w,"ShelfPreview");
            Assert(!apply.IsEnabled&&consent.IsEnabled&&consent.IsChecked!=true&&!arm.IsEnabled,"运行中预览不授权计划");
            consent.IsChecked=true;
            Assert(arm.IsEnabled,"授权后允许登记");
            time.Text="16:30";
            Assert(!arm.IsEnabled&&consent.IsChecked!=true&&map.Items.Count==0,"修改计划时间清空授权及预览");
            Press(w,"ShelfPreview");
            consent.IsChecked=true;
            Press(w,"ShelfArm");
            var plan=db.ShelfSchedules().Single();
            Assert(plan is {State:"等待",Weekday:5,Hour:16,Minute:30,Line:"简中",Offset:-12}&&
                View<DataGrid>(w,"ShelfSchedules").Items.Count==1,"登记后转到记录页并保留周五、时间及偏移");
            w.Close();
            var records=new ShelfScheduleWindow(null);
            Open(records);
            Assert(View<TabControl>(records,"ShelfTabs").Items.Count==1&&!View<Button>(records,"ShelfCancel").IsEnabled,
                "仅管理模式无编辑页，未选中不能撤销");
            Press(records,"ShelfRefresh");
            var grid=View<DataGrid>(records,"ShelfSchedules");
            grid.SelectedIndex=0;
            Settle(records);
            Press(records,"ShelfCancel");
            Assert(grid.Items.Count==1&&db.ShelfSchedules().Single().State=="已撤销"&&
                !View<Button>(records,"ShelfCancel").IsEnabled&&db.SourceRoutes(id,1).SequenceEqual(routes),
                "重开窗口撤销指定计划，保留观察记录");
            records.Close();

            var inbox=new RouteInboxWindow(routes);
            Open(inbox);
            var arrival=View<CheckBox>(inbox,"RouteConsent");
            var bind=View<CheckBox>(inbox,"RouteBind");
            var enroll=View<Button>(inbox,"RouteArm");
            Assert(View<DataGrid>(inbox,"RouteRows").Items.Count==2&&arrival.IsChecked!=true&&
                bind.IsChecked!=true&&!bind.IsEnabled&&!enroll.IsEnabled,"两集投递默认未授权，模拟投稿独立关闭");
            var drop=Directory.CreateDirectory(Path.Combine(home,"drop")).FullName;
#if !PRE_LAYOUT401
            View<TextBox>(inbox,"RouteFolder").Text=Path.GetDirectoryName(RuntimePaths.Database)!;
            View<TextBox>(inbox,"RouteTail").Text=Path.Combine(drop,"合成尾段.mp4");
            Assert(!arrival.IsEnabled&&!enroll.IsEnabled&&View<TextBlock>(inbox,"RouteStatus").Text.Contains("收件目录与受管输出"),
                "收件目录覆盖工作区时禁用授权并说明原因");
            View<TextBox>(inbox,"RouteTail").Text=Path.Combine(Path.GetDirectoryName(RuntimePaths.Database)!,"合成尾段.mp4");
            View<TextBox>(inbox,"RouteFolder").Text=drop;
            Assert(!arrival.IsEnabled&&!enroll.IsEnabled&&View<TextBlock>(inbox,"RouteStatus").Text.Contains("尾段所在目录"),
                "尾段覆盖工作区时禁止登记且提示更换目录");
#endif
            View<TextBox>(inbox,"RouteFolder").Text=drop;
            View<TextBox>(inbox,"RouteTail").Text=Path.Combine(drop,"合成尾段.mp4");
            Assert(arrival.IsEnabled&&!enroll.IsEnabled,"仅填写路径仍需明确授权");
            arrival.IsChecked=true;
            Assert(enroll.IsEnabled&&!bind.IsEnabled,"授权收件不能自动提升模拟投稿权限");
            View<TextBox>(inbox,"RouteTail").Text=Path.Combine(drop,"替代尾段.mp4");
            Assert(!enroll.IsEnabled&&arrival.IsChecked!=true,"改动尾段立即撤回授权");
            inbox.Close();
            db.Stop();
            var stopped=new RouteInboxWindow(routes);
            Open(stopped);
            Assert(!View<Button>(stopped,"RouteChooseFolder").IsEnabled&&!View<Button>(stopped,"RouteArm").IsEnabled,
                "停机后不可登记投递");
            stopped.Close();
            Assert(db.Control().Intent=="stopped"&&db.Inbox().Count==0&&db.Intakes().Count==0&&
                db.RenderJobs().Count==0&&db.Submissions().Count==0&&File.Exists(file),"未交接文件、未出片投稿，保留输入快照");
        }finally{app.Shutdown();}
    }
}
#endif
