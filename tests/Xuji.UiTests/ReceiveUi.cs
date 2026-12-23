#if !PRE_RECEIVE42
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ReceiveUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"周收件 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-receive-ui-").FullName;
        using var s=new ReceiveSandbox(home,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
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
        var owner=new WeekWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var week=(DataGrid)owner.FindName("WeekRows");
        var entry=(Button)owner.FindName("WeekReceive");
        Exception? failed=null;
        int visits=0;
        void Inspect(WeekReceiveWindow w){
            visits++;
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("WeekReceive"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var grid=Get<DataGrid>("Rows");
            var filter=Get<ComboBox>("Filter");
            var search=Get<TextBox>("Search");
            WeekReceiptLine[] Rows()=>grid.Items.Cast<WeekReceiptLine>().ToArray();
            WeekReceiptLine[] Picks()=>grid.SelectedItems.Cast<WeekReceiptLine>().ToArray();
            bool Allowed(bool enabled)=>Btn("Export").IsEnabled==enabled&&Btn("Enroll").IsEnabled==enabled;
            bool Empty()=>Picks().Length==0&&!Btn("Desk").IsEnabled&&!Btn("Unselect").IsEnabled&&Allowed(false);
            void Ready()=>Idle(w,()=>Btn("Refresh").IsEnabled&&grid.IsEnabled);
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            Ready();
            var all=Rows();
            Test(w.Owner==owner&&grid.IsReadOnly&&grid.FrozenColumnCount==2&&grid.ActualHeight>60&&
                Empty()&&filter.SelectedIndex==0&&Text("Summary").Contains("2 部"),
                visits==1?"两部入口在最小窗口显示只读分集，未选时禁登记、导出及工作台":"停止后重开两部入口不继承已选集和筛选条件");
            if(visits==2){
                Test(Text("Summary").Contains("已停止")&&Text("Status").Contains("仅可查看")&&
                    !Btn("Select").IsEnabled&&all.Length>0&&all.All(x=>!x.Eligible),"停机后重开入口只读，不沿用原投递资格");
                grid.SelectedIndex=0;
                Test(Btn("Desk").IsEnabled&&Allowed(false),"停止时可查单番工作台，不开放登记与导出");
                return;
            }
            Test(all.Count(x=>x.Eligible)==2&&all.Any(x=>!x.Eligible)&&Text("Summary").Contains("可投递 2 集")&&
                Text("Summary").Contains("离线运行"),"跨番缺集独立核算，已收录集未计入可投递总数");
            Click(Btn("Select"));
            Test(Picks().Select(x=>x.FileName).Order().SequenceEqual(["WeekA40-S01E03.mp4","WeekB40-S01E03.mp4"])&&
                Allowed(true)&&!Btn("Desk").IsEnabled&&Text("Selection").Contains("已选 2 部"),"全选仅含两部第三集，允许导出和登记，不开放跨番工作台");
            Click(Btn("Unselect"));
            Test(Empty()&&Rows().Length==all.Length&&Text("Selection").Contains("未选分集"),"取消选择只撤销权限，不改变列表");
            filter.SelectedItem="可投递";search.Text="雲帆";Ready();
            Test(Rows().Single() is {Show:"WeekB40",Episode:3,Eligible:true,CanBind:false}&&Empty(),"繁体番名与资格交叉筛选，收件不等于允许后续投递");
            Click(Btn("Select"));
            Test(Picks().Length==1&&Allowed(true)&&Btn("Desk").IsEnabled&&Text("Selection").Contains("WeekB40"),"单番全选只包含当前可见行，可进入工作台");
            search.Text="WeekA40-S01E03.mp4";Ready();
            Test(Empty()&&Rows().Single() is {Show:"WeekA40",Episode:3,CanBind:true},"文件名查找切换番剧时撤销旧选择");
            grid.SelectedIndex=0;
            Click(Btn("Refresh"));Ready();
            Test(Empty()&&Rows().Length==1&&filter.SelectedIndex==1&&search.Text=="WeekA40-S01E03.mp4","刷新资格保留两层筛选而不复用旧选择");
            filter.SelectedItem="不可投递";Ready();
            Test(Empty()&&Rows().Length==0&&!Btn("Select").IsEnabled&&Text("Status").Contains("没有匹配"),"零命中提示清除筛选，禁用全选");
            search.Clear();Ready();
            Test(Rows().Length==all.Count(x=>!x.Eligible)&&Rows().All(x=>!x.Eligible)&&!Btn("Select").IsEnabled,"不可投递筛选排除两条独立缺集");
            grid.SelectedIndex=0;
            Test(Allowed(false)&&Btn("Desk").IsEnabled&&Text("Selection").Contains("不可投递"),"受阻单行保留按季排查入口");
            filter.SelectedItem="待核对";Ready();
            Test(Empty()&&Rows().Length==all.Count(x=>x.Review)&&Rows().All(x=>x.Review),"待核对仅列出需复核项且清理上次选择");
            search.Text="星港";Click(Btn("Clear"));Ready();
            Test(Empty()&&Rows().Length==all.Length&&filter.SelectedIndex==0&&search.Text=="","清除筛选还原两部完整列表");
            grid.SelectedItems.Add(all.First(x=>x.Show=="WeekA40"&&x.Eligible));
            grid.SelectedItems.Add(all.First(x=>x.Show=="WeekA40"&&!x.Eligible));
            Test(Picks().Length==2&&Allowed(false)&&Btn("Desk").IsEnabled&&Text("Selection").Contains("含 1 行不可投递"),
                "同番混选仍可查工作台，但整批禁止导出或登记");
            Click(Btn("Select"));
            Test(Allowed(true)&&Picks().Length==2&&Picks().All(x=>x.Eligible),"重新全选替换受阻行，恢复整批操作");
            s.Db.Stop();
            Click(Btn("Refresh"));Idle(w,()=>Btn("Refresh").IsEnabled);
            Test(Empty()&&!grid.IsEnabled&&!Btn("Select").IsEnabled&&Text("Status").Contains("重新选择"),"代次变化阻断过期周表并提示返回重选");
        }
        var type=typeof(WeekReceiveWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var w=(WeekReceiveWindow)sender;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(w);}
                catch(Exception ex){failed??=ex;}
                finally{w.Close();}
            }));
        }));
        try{
            owner.Show();
            for(int i=0;i<2;i++){
                Idle(owner,()=>week.IsEnabled&&week.Items.Count>=2);
                Test(!entry.IsEnabled&&week.SelectedItems.Count==0,i==0?"周表未选择时不可进入收件":"返回周表刷新后必须重选");
                foreach(var row in week.Items.Cast<WeekRow>().Where(x=>x.Show is "WeekA40" or "WeekB40"))
                    week.SelectedItems.Add(row);
                Click(entry);
                if(failed!=null)throw failed;
            }
            Idle(owner,()=>week.IsEnabled);
            Test(visits==2&&s.Db.Control().Intent=="stopped"&&s.Db.Intakes().Count==0&&s.Db.Jobs().Count==0&&
                s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,"两次实际打开返回均未登记、调度、渲染或投稿");
        }finally{
            if(s.Db.Control().Intent!="stopped")s.Db.Stop();
            owner.Close();app.Shutdown();
        }
    }
}
#endif
