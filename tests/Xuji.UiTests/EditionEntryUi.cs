#if !PRE_EDITION47
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void EditionEntryUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"版本入口 WPF · "+label);
        var temp=Directory.CreateTempSubdirectory("xuji-ed-entry-").FullName;
        using var s=new EditionSandbox(temp,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var other=s.Db.SourceRoutes("WeekB40",1);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Idle(Window w,Func<bool> ready){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(ready())return;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<30000);
            throw new TimeoutException(w.Title+" 未就绪");
        }
        static void Click(Button b){
            if(!b.IsVisible||!b.IsEnabled||b.ActualWidth<=0)
                throw new InvalidOperationException(b.Name+" 不可用");
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        int visits=0;
        Exception? failure=null;
        void Inspect(EditionWindow w){
            visits++;
            T Get<T>(string name) where T:FrameworkElement=>(T)w.FindName("Edition47"+name);
            Button Btn(string name)=>Get<Button>(name);
            var mode=Get<ComboBox>("Mode");
            var consent=Get<CheckBox>("Consent");
            var grid=Get<DataGrid>("Rows");
            EditionRow[] Third()=>grid.Items.Cast<EditionRow>().Where(x=>x.Episode==s.Episode).ToArray();
            void Ready()=>Idle(w,()=>Btn("Refresh").IsEnabled&&grid.IsEnabled);
            Ready();
            if(visits==1){
                Test(w.Owner is SeasonDeskWindow&&Get<TextBlock>("Heading").Text.Contains("星港")&&
                    Equals(mode.SelectedItem,"不限")&&Third().Length==2&&Third().Single(x=>x.Winner).Source==s.First,
                    "由工作台打开本季偏好，第三集两个候选且繁中在先");
                mode.SelectedItem="简中优先";
                Click(Btn("Preview"));Ready();
                Test(Third().Single(x=>x.Winner).Source==s.Second&&Third().All(x=>x.Changed)&&
                    consent.IsEnabled&&!Btn("Apply").IsEnabled&&s.Db.ReadEdition(s.Show,s.Season).Mode=="不限",
                    "工作台入口预览调换第三集优先级，另一个连接仍见原设置");
            }else if(visits==2){
                Test(w.Owner is RouteReviewWindow&&Equals(mode.SelectedItem,"简中优先")&&
                    !consent.IsEnabled&&!Btn("Apply").IsEnabled&&Third().Single() is {Winner:true,Language:"繁中"},
                    "逐集选源入口保留偏好但不继承确认，固定后仍只选繁中");
                mode.SelectedItem="仅简中";
                Click(Btn("Preview"));Ready();
                Test(Third().Single() is {Winner:false,Eligible:false,Changed:true}&&
                    s.Db.SourceRoutes(s.Show,s.Season).Single(r=>r.Episode==s.Episode).Source==s.First,
                    "严格预览只排除固定线路，不自动解除固定或提前切换");
            }else{
                Test(w.Owner is RouteReviewWindow&&Equals(mode.SelectedItem,"仅简中")&&Third().Length==2&&
                    Third().Single(x=>x.Winner).Source==s.Second&&!consent.IsEnabled,
                    "解除固定后重开看到两个候选，严格模式只选第二来源");
                Click(Btn("Reset"));Ready();Click(Btn("Preview"));Ready();
                Test(Third().Single(x=>x.Winner).Source==s.First&&consent.IsEnabled,
                    "恢复不限的草稿允许重新选第一来源");
                consent.IsChecked=true;
                Click(Btn("Close"));
                return;
            }
            consent.IsChecked=true;
            Click(Btn("Apply"));Ready();
            if(!Get<TextBlock>("Status").Text.StartsWith("已保存")||consent.IsEnabled||Btn("Apply").IsEnabled)
                throw new InvalidOperationException(Get<TextBlock>("Status").Text);
            Click(Btn("Close"));
        }
        var type=typeof(EditionWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var editor=(EditionWindow)sender;
            editor.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(editor);}
                catch(Exception ex){failure??=ex;}
                finally{if(editor.IsVisible)editor.Close();}
            }));
        }));
        void Open(Window owner,bool pinned){
            owner.Opacity=0;owner.ShowActivated=false;owner.ShowInTaskbar=false;
            bool desk=owner is SeasonDeskWindow;
            string prefix=desk?"Desk":"RouteReview";
            var grid=(DataGrid)owner.FindName(prefix+"Rows");
            var entry=(Button)owner.FindName(prefix+"Edition");
            var refresh=(Button)owner.FindName(prefix+"Refresh");
            DeskRow Desk()=>grid.Items.Cast<DeskRow>().Single(r=>r.Episode==s.Episode);
            RouteEpisode Route()=>grid.Items.Cast<RouteEpisode>().Single(r=>r.Episode==s.Episode);
            bool Ready()=>refresh.IsEnabled&&grid.IsEnabled&&grid.Items.Count>0;
            try{
                owner.Show();Idle(owner,Ready);
                if(desk){
                    Test(entry.IsEnabled&&Desk().Route?.Source==s.First&&Desk().Options==2,
                        "工作台显示第三集双来源，无须选中行即可编辑本季版本");
                    grid.SelectedItem=Desk();
                }else{
                    var expected=pinned?s.First:s.Second;
                    if(Route().Source!=expected)throw new InvalidOperationException("进入前第三集来源不符");
                    grid.SelectedItem=Route();
                }
                var prior=grid.ItemsSource;
                int before=visits;
                Click(entry);Idle(owner,()=>failure!=null||Ready());
                if(failure!=null)throw failure;
                bool fresh=visits==before+1&&!ReferenceEquals(prior,grid.ItemsSource)&&grid.SelectedItems.Count==0;
                if(desk){
                    Test(fresh&&Desk().Route is {Source:"FSDM",Line:"简中"}&&Desk().Options==2&&
                        grid.Items.Cast<DeskRow>().Single(r=>r.Episode==1).Route?.Source==s.First,
                        "工作台返回即重读并清空旧选择，第三集简中优先而第一集仍沿用繁中");
                }else if(pinned){
                    Test(fresh&&Route() is {Source:"",CanReceive:false,CanMirror:false,Review:true}&&
                        s.Db.PinnedSource(s.Show,s.Season)==s.First&&s.Db.SourceRoutes(s.Show,s.Season).Length==0,
                        "逐集选源刷新后第三集待核对，固定繁中与严格规则冲突时不跨源接收或镜像");
                    var group=(ComboBox)owner.FindName("RouteReviewGroup");
                    group.SelectedItem="无来源";
                    Test(Equals(group.SelectedItem,"无来源")&&Route().Source==""&&grid.Items.Cast<RouteEpisode>().All(r=>r.Source==""),
                        "无来源筛选仍列出被排除的已映射第三集");
                }else{
                    Test(fresh&&Route().Source==s.Second&&s.Db.ReadEdition(s.Show,s.Season).Mode=="仅简中"&&
                        s.Db.PinnedSource(s.Show,s.Season)=="",
                        "只勾选确认即关闭不保存，父窗口重读后仍按严格规则选简中");
                }
            }finally{owner.Close();}
        }
        try{
            Open(new SeasonDeskWindow(s.Show,s.Season),false);
            s.Db.PinSource(s.Show,s.Season,s.First);
            Open(new RouteReviewWindow(s.Show,s.Season),true);
            s.Db.PinSource(s.Show,s.Season,"");
            Open(new RouteReviewWindow(s.Show,s.Season),false);
            Test(visits==3&&s.Db.Control().Intent=="stopped"&&other.SequenceEqual(s.Db.SourceRoutes("WeekB40",1))&&
                s.Db.Inbox().Count==0&&s.Db.Intakes().Count==0&&s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,
                "两个入口三次打开均未影响云帆、启动队列、接收、渲染或模拟投稿");
        }finally{app.Shutdown();}
    }
}
#endif
