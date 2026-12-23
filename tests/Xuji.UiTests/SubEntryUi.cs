#if !PRE_SUB45
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void SubEntryUi(string fixture,string ffmpeg){
        const string show="WeekA40";
        void Test(bool ok,string label)=>Check(ok,"分集入口 WPF · "+label);
        var temp=Directory.CreateTempSubdirectory("xuji-sub-entry-").FullName;
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        RuntimePaths.TestDirectory=Path.GetDirectoryName(s.Database)!;
        s.Db.ApplySubscription(s.Db.PreviewSubscription(s.Db.ReadSubscription(show,1),"只追","1,3,5"));
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void SE45Idle(Window window,Func<bool> ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                window.UpdateLayout();
                if(ready())return;
                Thread.Sleep(10);
            }while(timer.ElapsedMilliseconds<25000);
            throw new TimeoutException(window.Title+" 未就绪");
        }
        static void SE45Click(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualWidth<=0)
                throw new InvalidOperationException(button.Name+" 未就绪");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Exception? failure=null;
        int visits=0;
        var type=typeof(EpisodeSubscriptionWindow);
        var hidden=new Style(type);
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        app.Resources[type]=hidden;
        void Inspect(EpisodeSubscriptionWindow editor){
            visits++;
            T Get<T>(string suffix) where T:FrameworkElement=>(T)editor.FindName("Sub45"+suffix);
            Button Btn(string name)=>Get<Button>(name);
            var rows=Get<DataGrid>("Rows");
            var mode=Get<ComboBox>("Mode");
            var expression=Get<TextBox>("Expression");
            var consent=Get<CheckBox>("Consent");
            void Ready()=>SE45Idle(editor,()=>Btn("Refresh").IsEnabled&&rows.IsEnabled);
            int[] Included()=>rows.Items.Cast<SubscriptionRow>().Where(r=>r.Included).Select(r=>r.Episode).ToArray();
            Ready();
            var heading=Get<TextBlock>("Heading").Text;
            if(editor.Owner is WeekWindow){
                Test(heading.Contains("星港")&&heading.Contains("第 1 季")&&heading.Contains("已停止")&&
                    mode.SelectedItem as string=="只追"&&expression.Text=="1,3,5"&&Included().SequenceEqual([1,3,5])&&
                    rows.Items.Count==5,"整周单选进入对应番季，准确回读多集只追规则及全季五行");
                Test(!consent.IsEnabled&&!Btn("Apply").IsEnabled&&Btn("Preview").IsEnabled&&mode.IsEnabled,
                    "从周表进入不沿用确认，停机时可编辑");
            }else if(editor.Owner is SeasonDeskWindow){
                Test(heading.Contains("星港")&&Included().SequenceEqual([1,3,5])&&rows.SelectedItems.Count==0,
                    "工作台选中行不覆盖已保存的多集订阅");
                expression.Text="1,5";
                SE45Click(Btn("Preview"));Ready();
                var changedRows=rows.Items.Cast<SubscriptionRow>().Where(r=>r.Changed).ToArray();
                if(changedRows.Length!=1)throw new InvalidOperationException($"分集预览变化行 {changedRows.Length}，预期 1 行。"+Get<TextBlock>("Status").Text);
                Test(changedRows[0] is {Episode:3,Included:false}&&
                    consent.IsEnabled&&s.Db.Subscription(show,1).Includes(3),"工作台入口预览只移出第三集，确认前未写库");
                consent.IsChecked=true;
                SE45Click(Btn("Apply"));Ready();
                Test(Get<TextBlock>("Status").Text.Contains("已保存")&&Included().SequenceEqual([1,5])&&
                    !consent.IsEnabled&&!Btn("Apply").IsEnabled,"确认后刷新本季规则，保存许可已撤销");
            }else if(editor.Owner is RouteReviewWindow){
                rows.SelectedIndex=2;
                Test(heading.Contains("运行中")&&heading.Contains("只读")&&expression.Text=="1,5"&&
                    Included().SequenceEqual([1,5])&&rows.Items.Count==5,"从逐集选源进入读到工作台新规则，运行中仍能核对全部分集");
                Test(!mode.IsEnabled&&!expression.IsEnabled&&!Btn("Only").IsEnabled&&!Btn("Skip").IsEnabled&&
                    !Btn("Preview").IsEnabled&&!Btn("Apply").IsEnabled&&!consent.IsEnabled,
                    "运行中即使选中分集也不能编辑、预览或保存");
                Test(rows.Items.Cast<SubscriptionRow>().Single(r=>r.Episode==3) is {Included:false,CanReceive:false}&&
                    Btn("Refresh").IsEnabled,"被跳过的缺集只供核对，刷新可用但没有收件资格");
            }else throw new InvalidOperationException("分集订阅窗口未关联正确入口");
            SE45Click(Btn("Close"));
        }
        EventManager.RegisterClassHandler(type,FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var editor=(EpisodeSubscriptionWindow)sender;
            editor.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{Inspect(editor);}
                catch(Exception ex){failure??=ex;}
                finally{if(editor.IsVisible)editor.Close();}
            }));
        }));
        void Open(Window owner,string prefix,int count){
            owner.Opacity=0;owner.ShowActivated=false;owner.ShowInTaskbar=false;
            var grid=(DataGrid)owner.FindName(prefix+"Rows");
            var entry=(Button)owner.FindName(prefix+"Subscribe");
            var refresh=(Button)owner.FindName(prefix+"Refresh");
            try{
                owner.Show();
                SE45Idle(owner,()=>grid.IsEnabled&&grid.Items.Count==count&&refresh.IsEnabled);
                if(owner is WeekWindow){
                    Test(!entry.IsEnabled&&grid.SelectedItems.Count==0,"周表未选番剧时不能进入分集订阅");
                    grid.SelectAll();
                    Test(grid.SelectedItems.Count==2&&!entry.IsEnabled,"多选两部番剧时禁用订阅入口，防止误改另一番");
                    grid.UnselectAll();
                    grid.SelectedItem=grid.Items.Cast<WeekRow>().Single(r=>r.Show==show);
                    Test(entry.IsEnabled,"周表只选一部番剧即可进入本季订阅");
                }else{
                    grid.SelectedIndex=2;
                }
                var prior=grid.ItemsSource;
                int before=visits;
                SE45Click(entry);
                SE45Idle(owner,()=>failure!=null||refresh.IsEnabled&&grid.IsEnabled&&grid.Items.Count==count);
                if(failure!=null)throw failure;
                bool fresh=visits==before+1&&!ReferenceEquals(grid.ItemsSource,prior)&&grid.SelectedItems.Count==0;
                if(owner is WeekWindow)
                    Test(fresh&&!entry.IsEnabled,"返回整周名单重新载入，不保留单选入口授权");
                if(owner is SeasonDeskWindow){
                    var filter=(ComboBox)owner.FindName("DeskFilter");
                    var summary=(TextBlock)owner.FindName("DeskSummary");
                    Test(fresh&&summary.Text.Contains("只追 1,5")&&s.Db.Subscription(show,1).Expression=="1,5"&&
                        s.Db.Subscription("WeekB40",1).Mode=="全季",
                        "返回工作台重读清单并清空选择，另一番仍订阅全季");
                    filter.SelectedItem="订阅范围";
                    Test(grid.Items.Cast<DeskRow>().Select(r=>r.Episode).SequenceEqual([1,5])&&
                        grid.Items.Cast<DeskRow>().All(r=>r.Subscribed&&r.SubscriptionLabel=="追踪"),
                        "订阅范围筛选立即按新规则显示第一、第五集");
                    filter.SelectedItem="未订阅";
                    Test(grid.Items.Cast<DeskRow>().Select(r=>r.Episode).SequenceEqual([2,3,4])&&
                        grid.Items.Cast<DeskRow>().All(r=>!r.Subscribed&&r.SubscriptionLabel=="仅观察"&&!r.CanReceive),
                        "未订阅筛选保留移出的第三集和其他仅观察行");
                }
                if(owner is RouteReviewWindow)
                    Test(fresh&&grid.Items.Cast<RouteEpisode>().Single(r=>r.Episode==3) is {Source:"FSDM",CanReceive:false},
                        "返回逐集选源重读路由，未订阅的原站缺集仍可观察但不再可投递");
            }finally{owner.Close();}
        }
        try{
            Open(new WeekWindow(1),"Week",2);
            Open(new SeasonDeskWindow(show,1),"Desk",5);
            s.Start();
            Open(new RouteReviewWindow(show,1),"RouteReview",5);
            Test(visits==3&&s.Db.Intakes().Count==0&&s.Db.Inbox().Count==0&&s.Db.Jobs().Count==0&&
                s.Db.RenderJobs().Count==0&&s.Db.Submissions().Count==0,"三处入口各打开一次，核对和订阅不创建收件、后台、渲染或投稿");
        }finally{
            if(s.Db.Control().Intent!="stopped")s.Db.Stop();
            app.Shutdown();
        }
    }
}
#endif
