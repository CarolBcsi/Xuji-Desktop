#if !PRE_PROOF46
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ProofEntryUi(string fixture,string worker,string ffmpeg){
        const string a="WeekA40",b="WeekB40";
        void Test(bool ok,string label)=>Check(ok,"交付入口 WPF · "+label);
        var temp=Directory.CreateTempSubdirectory("xuji-proof-entry-").FullName;
        using var s=ProofSandbox.Create(temp,fixture,worker,ffmpeg).GetAwaiter().GetResult();
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var control=s.Db.Control();
        var history=s.Db.WeekIntakeHistory().Single();
        var second=s.Db.RenderJobs().Single(r=>r.Show==b);
        var secondHash=MediaEngine.Hash(second.Output);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void PE46Idle(Window window,Func<bool> ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(ready())return;
                Thread.Sleep(10);
            }while(timer.ElapsedMilliseconds<30000);
            throw new TimeoutException(window.Title+" 未就绪");
        }
        static void PE46Click(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualWidth<=0)
                throw new InvalidOperationException(button.Name+" 未就绪");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var type=typeof(DeliveryProofWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        Exception? failure=null;
        int visits=0;
        void Inspect(DeliveryProofWindow child){
            visits++;
            T Get<T>(string suffix) where T:FrameworkElement=>(T)child.FindName("Proof46"+suffix);
            Button Btn(string suffix)=>Get<Button>(suffix);
            var rows=Get<DataGrid>("Rows");
            var consent=Get<CheckBox>("Consent");
            var summary=Get<TextBlock>("Summary");
            var heading=Get<TextBlock>("Heading");
            ProofRow[] Data()=>rows.Items.Cast<ProofRow>().ToArray();
            void Ready(){
                PE46Idle(child,()=>Btn("Refresh").IsEnabled);
                if(!rows.IsEnabled)throw new InvalidOperationException(Get<TextBlock>("Status").Text);
            }
            Ready();
            if(child.Owner is SeasonDeskWindow){
                Test(heading.Text.Contains("星港")&&heading.Text.Contains("第 1 季")&&
                    Data().Select(r=>r.Episode).SequenceEqual([1,3,5]),
                    "工作台逆序多选只带入指定的三集，按集号核对");
                Test(summary.Text.Contains("只读摘要")&&Data().Count(r=>r.Completed)==1&&
                    Data().All(r=>!r.Confirmed&&r.Aid==0&&r.Bvid=="")&&
                    !Btn("Verify").IsEnabled&&!Btn("Export").IsEnabled&&consent.IsChecked==false,
                    "工作台有回读记录也不替用户授权或提前显示双编号");
                consent.IsChecked=true;
                PE46Click(Btn("Verify"));Ready();
                var hit=Data().Single(r=>r.Confirmed);
                Test(hit.Episode==3&&hit.Digest==s.Submission.Version&&hit.Aid==s.Submission.Aid&&
                    hit.Bvid==s.Submission.Bvid&&hit.Day==s.Submission.AcceptedDay&&hit.State=="模拟回查一致",
                    "星港第三集成片摘要、双编号和受理日与独立后台记录一致");
                Test(Data().Where(r=>r.State=="未出片"&&!r.Confirmed&&r.Aid==0).Select(r=>r.Episode)
                    .SequenceEqual([1,5]),"同批另两集没有接收记录，不继承第三集的回执");
            }else if(child.Owner is WeekIntakeHistoryWindow){
                Test(heading.Text.Contains("云帆")&&heading.Text.Contains("第 1 季")&&
                    Data() is [{Episode:3,Completed:true,Confirmed:false,Aid:0}]&&
                    consent.IsChecked==false&&!Btn("Verify").IsEnabled&&!Btn("Export").IsEnabled,
                    "周记录仅带入云帆第三集，未沿用上一窗口的授权和核验结果");
                consent.IsChecked=true;
                PE46Click(Btn("Verify"));Ready();
                var row=Data().Single();
                Test(row is {State:"仅成片",Completed:true,Confirmed:false,Aid:0,Bvid:"",Day:""}&&
                    row.Digest==secondHash&&row.Bytes==new FileInfo(second.Output).Length,
                    "仅准备分集按云帆成片字节和摘要核验，不误标为同号星港模拟受理");
                Test(Get<DataGrid>("Steps").Items.Count>0&&summary.Text.Contains("模拟回查一致 0 集")&&
                    Btn("Export").IsEnabled&&!Btn("Verify").IsEnabled&&consent.IsChecked==false,
                    "仅成片可查看核对步骤并导出，重复核验需再次确认");
            }else throw new InvalidOperationException("交付核验未绑定入口窗口");
            PE46Click(Btn("Close"));
        }
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var child=(DeliveryProofWindow)sender;
            child.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(child);}
                catch(Exception ex){failure??=ex;}
                finally{if(child.IsVisible)child.Close();}
            }));
        }));
        void Exercise(Window owner,string prefix){
            owner.Opacity=0;owner.ShowActivated=false;owner.ShowInTaskbar=false;
            T Get<T>(string suffix) where T:FrameworkElement=>(T)owner.FindName(prefix+suffix);
            var entry=Get<Button>("Proof");
            var refresh=Get<Button>("Refresh");
            var consent=Get<CheckBox>("Consent");
            bool desk=owner is SeasonDeskWindow;
            var source=Get<DataGrid>(desk?"Rows":"Batches");
            void Ready()=>PE46Idle(owner,()=>refresh.IsEnabled&&source.IsEnabled&&source.Items.Count==(desk?5:1));
            try{
                owner.Show();Ready();
                if(desk){
                    Test(source.SelectedItems.Count==0&&!entry.IsEnabled,"工作台未选集不能打开核验");
                    source.SelectedItem=source.Items.Cast<DeskRow>().Single(r=>r.Episode==3);
                    consent.IsChecked=true;
                    Test(entry.IsEnabled&&Get<Button>("Output").IsEnabled,"工作台可独立选择已完成集查看成片或核验交付");
                    source.UnselectAll();
                    foreach(var n in new[]{5,3,1})source.SelectedItems.Add(source.Items.Cast<DeskRow>().Single(r=>r.Episode==n));
                    Test(entry.IsEnabled&&source.SelectedItems.Count==3&&consent.IsChecked==false&&
                        !Get<Button>("Output").IsEnabled,"多选可按批核验但不复用单集播放授权");
                }else{
                    var parts=Get<DataGrid>("Parts");
                    Test(!entry.IsEnabled&&parts.Items.Count==0,"周记录没有选定批次时不能核验");
                    source.SelectedIndex=0;
                    Test(parts.Items.Count==2&&parts.SelectedItems.Count==0&&!entry.IsEnabled&&
                        !Get<Button>("Cancel").IsEnabled,"同批两部均已交接，选中批次不默认选集也不能撤销");
                    parts.SelectedItem=parts.Items.Cast<WeekIntakePart>().Single(p=>p.Show==b);
                    Test(entry.IsEnabled&&parts.SelectedItem is WeekIntakePart {Episode:3,Bind:false,Status:"已交接"},
                        "选中仅准备的已交接集也允许打开只读核验");
                }
                var old=source.ItemsSource;
                int before=visits;
                PE46Click(entry);
                if(failure!=null)throw failure;
                Ready();
                var fresh=visits==before+1&&!ReferenceEquals(old,source.ItemsSource)&&
                    !entry.IsEnabled&&consent.IsChecked==false&&source.SelectedItems.Count==0;
                if(desk)
                    Test(fresh&&source.Items.Cast<DeskRow>().Single(x=>x.Episode==3).Submission=="模拟回读一致",
                        "关闭核验后工作台重读整季，保留回读事实并清空选择");
                else Test(fresh&&Get<DataGrid>("Parts").Items.Count==0&&
                    source.Items.Cast<WeekIntakeBatch>().Single() is {Handed:2,Pending:0,Bound:1},
                    "关闭核验后周记录重新读取批次并清空所选明细");
            }finally{owner.Close();}
        }
        try{
            Exercise(new SeasonDeskWindow(a,1),"Desk");
            Exercise(new WeekIntakeHistoryWindow(),"WeekIntakeHistory");
            Test(visits==2&&s.Db.Control()==control&&s.Db.WeekIntakeHistory().Single().Items.SequenceEqual(history.Items)&&
                s.Db.Intakes().Count==2&&s.Db.RenderJobs().Count==2&&s.Db.Transfers().Count==1&&
                s.Db.Submissions().Single()==s.Submission&&MediaEngine.Hash(second.Output)==secondHash,
                "两入口各核一次，保持停机、原批次、两份接收、一次传输和唯一模拟回执");
        }finally{app.Shutdown();}
    }
}
#endif
