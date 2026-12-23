#if !PRE_RECEIVE42
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ReceiveHistoryUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"周批次 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-receive-history-").FullName;
        using var s=new ReceiveSandbox(home,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var db=s.Db;
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var source=Path.Combine(home,"source.mp4");
        void Sample(string path,string color)=>MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-y",
            "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24","-f","lavfi","-i","sine=frequency=380",
            "-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path],timeout.Token).GetAwaiter().GetResult();
        Sample(source,"yellow");Sample(s.Tail,"green");
        var tailHash=MediaEngine.Hash(s.Tail);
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
        static void Click(Button button){
            if(!button.IsEnabled||!button.IsVisible||button.ActualWidth<=0)throw new InvalidOperationException(button.Name+" 未就绪");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var owner=new WeekWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var entry=(Button)owner.FindName("WeekIntakeHistory");
        Exception? failed=null;
        int visits=0;
        void Inspect(WeekIntakeHistoryWindow w){
            visits++;
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("WeekIntakeHistory"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var batches=Get<DataGrid>("Batches");
            var parts=Get<DataGrid>("Parts");
            var consent=Get<CheckBox>("Consent");
            var cancel=Btn("Cancel");
            bool Clear()=>batches.SelectedItem==null&&parts.Items.Count==0&&!consent.IsEnabled&&
                consent.IsChecked==false&&!cancel.IsEnabled;
            WeekIntakeBatch Batch()=>batches.Items.Cast<WeekIntakeBatch>().Single();
            WeekIntakePart Part(string id)=>parts.Items.Cast<WeekIntakePart>().Single(x=>x.Show==id);
            void Ready()=>Idle(w,()=>Btn("Refresh").IsEnabled&&batches.IsEnabled);
            w.Width=w.MinWidth;w.Height=w.MinHeight;Ready();
            if(visits==2){
                Test(Clear()&&Batch() is {Handed:1,Pending:0}&&Text("Summary").Contains("已交接 1 集"),
                    "停机重开保留交接统计，不保留批次选择与撤销确认");
                batches.SelectedIndex=0;
                Test(!consent.IsEnabled&&!cancel.IsEnabled&&Part("WeekB40").Status=="已取消"&&
                    Part("WeekA40").IntakeId==db.Intakes().Single().Id,"停机后仍可核对两集去向，不可再次撤销");
                return;
            }
            Test(w.Owner==owner&&batches.IsReadOnly&&parts.IsReadOnly&&batches.FrozenColumnCount==1&&
                parts.FrozenColumnCount==3&&batches.ActualHeight>30&&parts.ActualHeight>30&&Clear()&&
                Text("Status").Contains("暂无"),"周表无选择也能查看空批次，最小窗口上下表只读并固定标识列");
            var preview=s.Preview();
            db.EnrollWeek(preview,["WeekA40"]);
            Click(Btn("Refresh"));Ready();
            Test(Clear()&&Batch() is {Shows:2,Pending:2,Bound:1,Handed:0}&&Text("Summary").Contains("可撤销 2 集"),
                "刷新读到外部登记的两部两集，模拟投稿授权单独计数");
            batches.SelectedIndex=0;
            Test(Part("WeekA40") is {Action:"出片后模拟投稿",Episode:3}&&
                Part("WeekB40") is {Action:"仅准备",Episode:3}&&
                preview.Items.All(x=>Part(x.Row.Show).Provider==x.Row.Provider)&&
                consent.IsEnabled&&!cancel.IsEnabled&&Text("Detail").Contains("2 部 / 2 集"),
                "选批次逐集显示来源与授权，默认禁止撤销");
            parts.SelectedIndex=0;
            consent.IsChecked=true;
            Test(cancel.IsEnabled&&consent.Content.ToString()!.Contains("全部 2 条"),"选中单行不改变整批确认范围");
            Click(Btn("Refresh"));Ready();
            Test(Clear()&&Batch().Pending==2,"手动刷新撤销上次确认，不改变等待数");
            batches.SelectedIndex=0;consent.IsChecked=true;
            var target=db.Inbox().Single(x=>x.Gap.Id=="WeekA40").ExpectedPath;
            File.Copy(source,target);
            // A second connection takes just one episode while this window still shows two pending.
            var handoff=Task.Run(async ()=>{
                using var other=new Store(s.Database);
                while(other.WeekIntakeHistory().Single().Handed==0){
                    if(other.Inbox().Any(x=>x.Status is "待核实" or "已关闭"))throw new InvalidOperationException("投递异常");
                    if(!await other.PollInbox(timeout.Token))await Task.Delay(100,timeout.Token);
                }
            });
            Idle(w,()=>handoff.IsCompleted);handoff.GetAwaiter().GetResult();
            Click(cancel);Ready();
            Test(Clear()&&Text("Status").Contains("已变化，未撤销")&&Batch() is {Handed:1,Pending:1}&&
                db.WeekIntakeHistory().Single().Pending==1,"跨连接发生交接后拒绝过期撤销，重新载入最新进度并清除确认");
            batches.SelectedIndex=0;
            Test(Part("WeekA40").IntakeId==db.Intakes().Single().Id&&Part("WeekB40").Waiting&&
                Text("Detail").Contains("剩余可撤销 1 集")&&consent.Content.ToString()!.Contains("全部 1 条"),
                "重新选择后仅剩未到件一集可撤销，交接号可核对");
            consent.IsChecked=true;Click(cancel);Ready();
            Test(Clear()&&Text("Status").Contains("1 条未交接收件")&&Batch() is {Pending:0,Handed:1},
                "重新确认仅撤销未交接的一集，刷新后不可重放");
            batches.SelectedIndex=0;
            Test(Part("WeekA40").Status=="已交接"&&Part("WeekB40").Status=="已取消"&&!cancel.IsEnabled&&
                !consent.IsEnabled&&MediaEngine.Hash(target)==MediaEngine.Hash(source)&&MediaEngine.Hash(s.Tail)==tailHash,
                "批次撤销保留已交接任务、投递原件和尾段");
        }
        var type=typeof(WeekIntakeHistoryWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var w=(WeekIntakeHistoryWindow)sender;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(w);Click((Button)w.FindName("WeekIntakeHistoryClose"));}
                catch(Exception ex){failed??=ex;w.Close();}
            }));
        }));
        try{
            owner.Show();
            for(int i=0;i<2;i++){
                Idle(owner,()=>entry.IsEnabled&&entry.IsVisible);
                Click(entry);
                if(failed!=null)throw failed;
                Idle(owner,()=>entry.IsEnabled);
                if(i==0)db.Stop();
            }
            Test(visits==2&&db.Control().Intent=="stopped"&&db.Intakes().Count==1&&db.Submissions().Count==0,
                "两次从实际入口返回均无额外交接、投稿或自动重启");
        }finally{
            if(db.Control().Intent!="stopped")db.Stop();
            owner.Close();app.Shutdown();
        }
    }
}
#endif
