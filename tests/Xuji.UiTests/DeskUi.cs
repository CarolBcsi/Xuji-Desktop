#if !PRE_DESK39
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void DeskUi(string fixture){
        const string show="DeskUi39";
        var home=Directory.CreateTempSubdirectory("xuji-desk-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var folder=Directory.CreateDirectory(Path.Combine(home,"联搜 副本")).FullName;
        foreach(var file in Directory.GetFiles(fixture,"*.json"))
            File.Copy(file,Path.Combine(folder,Path.GetFileName(file)));
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        db.SaveBangumiCalendar(BangumiCalendar.Parse(File.ReadAllText(Path.Combine(folder,"calendar.json"))));
        db.BindBangumi(show,380001);
        var plan=db.PreviewSweep(show,1,Path.Combine(folder,"sweep.json"),CancellationToken.None);
        if(!plan.CanApply||db.ApplySweep(plan,CancellationToken.None)!=3)throw new InvalidDataException("联搜夹具未就绪");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var shelf=new MultiSourceWindow{Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        void Test(bool ok,string name)=>Check(ok,"按季工作台 WPF · "+name);
        void Press(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualHeight<=0)
                throw new InvalidOperationException("按钮未就绪："+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Exception? failure=null;
        int desks=0,inboxes=0;
        void Exercise(SeasonDeskWindow desk){
            desks++;
            T Ui<T>(string key) where T:FrameworkElement=>(T)desk.FindName("Desk"+key);
            Button Btn(string key)=>Ui<Button>(key);
            var rows=Ui<DataGrid>("Rows");
            var journal=Ui<DataGrid>("Journal");
            var filter=Ui<ComboBox>("Filter");
            var number=Ui<TextBox>("Episode");
            string Status()=>Ui<TextBlock>("Status").Text;
            void Idle(Func<bool>? ready=null){
                var watch=System.Diagnostics.Stopwatch.StartNew();
                do{
                    desk.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                    desk.UpdateLayout();
                    if(Btn("Refresh").IsEnabled&&(ready==null||ready()))return;
                    Thread.Sleep(10);
                }while(watch.ElapsedMilliseconds<30000);
                throw new TimeoutException(Status()+" · "+Ui<TextBlock>("Selection").Text);
            }
            int[] Episodes()=>rows.Items.Cast<DeskRow>().Select(x=>x.Episode).ToArray();
            bool Cleared()=>rows.SelectedItems.Count==0&&journal.ItemsSource==null&&
                !Btn("Inbox").IsEnabled&&!Btn("Mirror").IsEnabled&&!Ui<CheckBox>("Consent").IsEnabled;
            Idle();
            Test(desk.Owner==shelf&&rows.IsReadOnly&&journal.IsReadOnly&&Episodes().SequenceEqual([1,2,3,4,5])&&
                Ui<TextBlock>("Heading").Text.Contains("星港")&&Ui<TextBlock>("Summary").Text.Contains("已停止")&&
                rows.Items.Cast<DeskRow>().All(x=>x.Archive=="未核实"&&!x.CanReceive)&&Cleared(),
                "多源按集追踪打开同一番季，站点有库存不推断已归档，停机只读");
            rows.SelectedIndex=1;Idle(()=>journal.ItemsSource!=null);
            Test(journal.Items.Cast<DeskJournalRow>().Count(x=>x.Stage=="当前来源")==2&&
                !Btn("Preview").IsEnabled&&!Btn("Output").IsEnabled&&!Ui<CheckBox>("Consent").IsEnabled,
                "单集历史可区分优先和候补，未接收不能预览");
            filter.SelectedItem="缺口";Idle();
            Test(Episodes().SequenceEqual([3])&&Cleared(),"中间缺口筛选不夹带前集选择或历史");
            number.Text="5";Idle();
            Test(!rows.HasItems&&Status().Contains("尚无匹配"),"集号与筛选条件求交");
            filter.SelectedItem="新增";Idle();
            Test(Episodes().SequenceEqual([5]),"新增集与中间缺口分开");
            number.Text="0";Idle();
            Test(!rows.HasItems&&Status().Contains("整数")&&Cleared(),"无效集号不保留旧结果或可执行选择");
            Press(Btn("Clear"));Idle();
            Test(rows.Items.Count==5&&number.Text==""&&filter.SelectedIndex==0&&Cleared(),"清除筛选恢复全季");
            db.StartDrill();
            Press(Btn("Refresh"));Idle();
            rows.SelectedIndex=2;rows.SelectedItems.Add(rows.Items[0]);Idle();
            Test(rows.SelectedItems.Count==2&&!Btn("Inbox").IsEnabled&&journal.ItemsSource==null,
                "已有库存混选缺集整批禁投递");
            filter.SelectedItem="可投递";Idle();
            Test(Episodes().SequenceEqual([3,5])&&Cleared(),"离线运行后仅两条独立缺集可投递");
            rows.SelectedIndex=0;rows.SelectedIndex=1;
            Idle(()=>journal.ItemsSource!=null);
            Test(Ui<TextBlock>("Selection").Text.StartsWith("第 5 集")&&
                journal.Items.Cast<DeskJournalRow>().Any(x=>x.Stage=="当前来源"&&x.Detail.Contains("AniCh"))&&
                journal.Items.Cast<DeskJournalRow>().Any(x=>x.Stage=="缺集记录"&&x.State=="新增"),
                "快速换集后仅展示最后一集的备源和缺集依据");
            rows.SelectAll();Idle();
            Test(Btn("Inbox").IsEnabled&&!Btn("Mirror").IsEnabled&&journal.ItemsSource==null,
                "观察线路仅允许人工投递，不当作直接附件");
            Press(Btn("Inbox"));Idle();
            if(failure!=null)throw failure;
            Test(inboxes==1&&Cleared()&&db.Inbox().Count==0,"关闭二次确认不登记任务并清空选择");
            rows.SelectAll();db.Stop();Press(Btn("Inbox"));Idle();
            Test(inboxes==1&&Status().Contains("未完成")&&db.Inbox().Count==0,
                "选集后停机，旧预览重验失败，不打开第二个投递窗");
            Press(Btn("Refresh"));Idle();
            Test(!rows.HasItems&&Cleared()&&Ui<TextBlock>("Summary").Text.Contains("已停止"),
                "停机刷新保持原筛选并清除失效动作");
        }
        // Run child interactions in the real nested ShowDialog frame, without
        // foreground mouse/keyboard input. Always release a failed modal.
        foreach(var type in new[]{typeof(SeasonDeskWindow),typeof(RouteInboxWindow)}){
            var hidden=new Style(type);
            hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
            hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
            hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
            app.Resources[type]=hidden;
            EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
                var dialog=(Window)sender;
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    try{
                        if(dialog is SeasonDeskWindow desk)Exercise(desk);
                        else{
                            inboxes++;
                            var grid=(DataGrid)dialog.FindName("RouteRows");
                            Test(dialog.Owner is SeasonDeskWindow&&grid.IsVisible&&grid.Items.Count==2&&
                                Enumerable.Range(0,2).Select(i=>((TextBlock)grid.Columns[0].GetCellContent(grid.Items[i])).Text)
                                    .SequenceEqual(["3","5"])&&
                                !((Button)dialog.FindName("RouteArm")).IsEnabled&&
                                ((CheckBox)dialog.FindName("RouteConsent")).IsChecked==false&&
                                ((CheckBox)dialog.FindName("RouteBind")).IsChecked==false,
                                "下游确认窗仅带入第3和5集，授权及模拟投稿均默认关闭");
                        }
                    }catch(Exception ex){failure??=ex;}
                    finally{dialog.Close();}
                }));
            }));
        }
        try{
            shelf.Show();shelf.UpdateLayout();
            var tabs=Find<TabControl>(shelf).Single();
            tabs.SelectedItem=tabs.Items.Cast<TabItem>().Single(t=>t.Header as string=="按集追踪");
            shelf.UpdateLayout();
            Press(Find<Button>(shelf).Single(b=>b.Name=="OpenSeasonDesk"));
            if(failure!=null)throw failure;
            Test(desks==1&&inboxes==1&&db.Control().Intent=="stopped"&&db.Intakes().Count==0&&
                db.Submissions().Count==0&&db.ShelfSchedules().Length==0,"退出工作台，未接收、投稿或新增追踪计划");
        }finally{
            if(db.Control().Intent!="stopped")db.Stop();
            shelf.Close();app.Shutdown();
        }
    }
}
#endif
