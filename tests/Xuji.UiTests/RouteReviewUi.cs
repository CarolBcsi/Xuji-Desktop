#if !PRE_ROUTE44
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void RouteReviewUi(string fixture,string ffmpeg){
        void Test(bool ok,string label)=>Check(ok,"逐集选源 WPF · "+label);
        var home=Directory.CreateTempSubdirectory("xuji-route-ui-").FullName;
        using var s=new RouteSandbox(home,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Idle(Window w,Func<bool> done){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(done())return;
                Thread.Sleep(10);
            }while(timer.ElapsedMilliseconds<20000);
            throw new TimeoutException(w.Title+" 未就绪");
        }
        static void Click(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualWidth<=0)
                throw new InvalidOperationException(button.Name+" 未就绪");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var owner=new SeasonDeskWindow("WeekA40",1){Opacity=0,ShowActivated=false,ShowInTaskbar=false};
        var entry=(Button)owner.FindName("DeskRoutes");
        var desk=(DataGrid)owner.FindName("DeskRows");
        Exception? failed=null;
        bool visited=false;
        void Inspect(RouteReviewWindow w){
            visited=true;
            T Get<T>(string key) where T:FrameworkElement=>(T)w.FindName("RouteReview"+key);
            Button Btn(string key)=>Get<Button>(key);
            string Text(string key)=>Get<TextBlock>(key).Text;
            var grid=Get<DataGrid>("Rows");
            var sources=Get<DataGrid>("Sources");
            var choices=Get<DataGrid>("Choices");
            var group=Get<ComboBox>("Group");
            var episode=Get<TextBox>("Episode");
            RouteEpisode[] Rows()=>grid.Items.Cast<RouteEpisode>().ToArray();
            RouteChoice[] Choices()=>choices.Items.Cast<RouteChoice>().ToArray();
            void Ready()=>Idle(w,()=>Btn("Refresh").IsEnabled&&grid.IsEnabled);
            void Explained()=>Idle(w,()=>choices.Items.Count>0||Text("Detail").Contains("无法核对"));
            w.Width=w.MinWidth;w.Height=w.MinHeight;
            Ready();
            Test(w.Owner==owner&&new[]{sources,grid,choices}.All(g=>g.IsReadOnly&&g.FrozenColumnCount==1&&g.ActualHeight>40)
                &&Text("Summary").Contains("已停止")&&Text("Summary").Contains("星港")&&Text("Summary").Contains("到期")
                &&Btn("Order").IsEnabled&&Btn("Export").IsEnabled,"最小窗口三表只读，摘要列出番名、时效和停止状态");
            Test(sources.Items.Cast<RouteSource>().Count(x=>x.Bound)==3&&
                Rows().Select(x=>x.Source).SequenceEqual([s.FlowId,s.FlowId,"FSDM",s.FlowId,"AniCh"])&&
                !Rows().Any(x=>x.CanReceive||x.CanMirror),"三源五集分别按简中、原站和备选取舍，停机不授予收件");
            grid.SelectedIndex=1;Explained();
            Test(Choices().Length==sources.Items.Count&&Choices().Single(x=>x.Winner).Source==s.FlowId&&
                Choices().Any(x=>x.Source=="FSDM"&&!x.Winner&&x.Reason.Length>0)&&!Choices().Any(x=>x.Mirror),
                "第二集两路命中时列出未选原因，映射不能直接镜像");
            grid.SelectedIndex=2;grid.SelectedIndex=4;Explained();
            Test(Text("Detail").Contains("第 5 集")&&Choices().Single(x=>x.Winner).Source=="AniCh",
                "快速切换取消过期解释，最终选择第五集备选线路");
            group.SelectedItem="回落";episode.Text="3";
            Test(Rows().Single() is {Episode:3,Source:"FSDM",Alternative:true}&&grid.SelectedItem==null&&
                choices.Items.Count==0&&Text("Count").Contains("1 / 5"),"按回落与集号交叉筛选，移除先前选中行和解释");
            episode.Text="100000";
            Test(grid.Items.Count==0&&Text("Status").Contains("99999")&&Text("Count")=="",
                "越界集号不残留可选结果，提示有效范围");
            episode.Clear();group.SelectedItem="有附件";
            Test(grid.Items.Count==0&&Text("Status").Contains("没有匹配")&&Btn("Export").IsEnabled,
                "无附件时提示空筛选，仍允许全季导出");
            Click(Btn("Clear"));
            Test(group.SelectedIndex==0&&episode.Text==""&&grid.Items.Count==5&&choices.Items.Count==0,
                "清除条件恢复完整清单，不自动选中分集");
            s.Db.PinSource("WeekA40",1,"FSDM");
            grid.SelectedIndex=1;Explained();
            Test(choices.Items.Count==0&&Text("Detail").Contains("刷新"),"另一连接固定来源后拒绝展示旧策略解释");
            Click(Btn("Refresh"));Ready();
            group.SelectedItem="无来源";
            Test(sources.Items.Cast<RouteSource>().Single(x=>x.Pinned).Id=="FSDM"&&
                Rows().Select(x=>x.Episode).SequenceEqual([1,4,5])&&Rows().All(x=>!x.Alternative),
                "固定原站后其余三集显示无来源，禁止跨源回落");
            grid.SelectedIndex=0;Explained();
            Test(Choices().Length>0&&Choices().All(x=>!x.Winner&&!x.Mirror),"指定来源缺集仍能核对各源原因，不推举其他优选");
            group.SelectedItem="待核对";
            Test(Rows().All(x=>x.Review)&&Rows().Count(x=>x.Source=="")==3&&choices.Items.Count==0,
                "待核对覆盖全部无来源分集，并撤销上一行的解释");
            group.SelectedItem="无来源";
            s.Start();
            Click(Btn("Refresh"));Ready();
            Test(group.SelectedItem as string=="无来源"&&grid.SelectedItem==null&&choices.Items.Count==0&&
                !Btn("Order").IsEnabled&&Text("Summary").Contains("离线运行"),"运行后刷新保留筛选但清空解释，关闭顺序修改入口");
            group.SelectedItem="可投递";
            Test(Rows().Single() is {Episode:3,Source:"FSDM",CanReceive:true,CanMirror:false},
                "独立缺集仅开放第三集的本机投递，不把观察线路当附件");
            group.SelectedItem="可镜像";
            Test(grid.Items.Count==0&&Text("Status").Contains("没有匹配"),"可镜像筛选不混入可投递行");
            Click(Btn("Close"));
        }
        var type=typeof(RouteReviewWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var w=(RouteReviewWindow)sender;
            w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(w);}
                catch(Exception ex){failed??=ex;}
                finally{if(w.IsVisible)w.Close();}
            }));
        }));
        try{
            owner.Show();
            Idle(owner,()=>entry.IsEnabled&&desk.Items.Count==5);
            Test(desk.SelectedItems.Count==0&&entry.IsEnabled,"未选集也可从按季工作台核对全季线路");
            Click(entry);
            Idle(owner,()=>entry.IsEnabled);
            if(failed!=null)throw failed;
            Test(visited&&desk.Items.Cast<DeskRow>().Single(x=>x.Episode==2).Route?.Source=="FSDM"&&
                desk.Items.Cast<DeskRow>().Single(x=>x.CanReceive).Episode==3&&desk.SelectedItems.Count==0,
                "返回工作台重读本季固定来源及收件资格，不复用选择");
            Test(s.Db.Intakes().Count==0&&s.Db.Inbox().Count==0&&s.Db.Jobs().Count==0&&
                s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,"全程核对未创建收件、后台、拼接或投稿记录");
        }finally{
            if(s.Db.Control().Intent!="stopped")s.Db.Stop();
            owner.Close();app.Shutdown();
        }
    }
}
#endif
