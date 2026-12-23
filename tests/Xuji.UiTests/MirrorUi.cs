#if !PRE_MIRROR
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void MirrorUi(string ffmpeg){
        var home=Directory.CreateTempSubdirectory("xuji-mirror-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Test(bool ok,string label)=>Check(ok,"附件镜像 WPF · "+label);
        static T Control<T>(Window w,string name) where T:FrameworkElement=>
            w.FindName("Mirror"+name) is T el&&el.IsVisible&&el.ActualHeight>0
                ?el:throw new InvalidOperationException("未显示 Mirror"+name);
        static void Settle(Window w){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.UpdateLayout();
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(w is not MirrorQueueWindow||Control<Button>(w,"Refresh").IsEnabled)return;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<15000);
            throw new TimeoutException("附件窗口未完成："+Control<TextBlock>(w,"Status").Text);
        }
        static void Open(Window w){
            w.ShowActivated=w.ShowInTaskbar=false;w.Opacity=0;
            w.Show();Settle(w);
        }
        static void Press(Window w,string name){
            var b=Control<Button>(w,name);
            if(!b.IsEnabled)throw new InvalidOperationException(name+" 未启用："+Control<TextBlock>(w,"Status").Text);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(w);
        }
        try{
            string Sample(string name,string color,int hz){
                var path=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"fixture")).FullName,name+".mp4");
                Task.Run(()=>MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                    "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                    "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
                    "-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path])).GetAwaiter().GetResult();
                return path;
            }
            var source=Sample("星海 第3集","red",440);
            var ending=Sample("片尾","blue",660);
            var digest=MediaEngine.Hash(source);var endDigest=MediaEngine.Hash(ending);
            using var db=new Store(RuntimePaths.Database);
            const string show="MirrorUi35";
            var now=DateTimeOffset.UtcNow.AddMinutes(-1);
            var detail=new SiteDetail(show,"星海",1,"日本",2,"ok",[1,2,3],[1,2],[],[],[]);
            db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
            db.ConfirmDiscovery("FSDM",show,1,now);
            db.ConfigureEncoder(ffmpeg);
            db.SetPermission(show,"tracking",true);db.SetPermission(show,"download",true);
            db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":35,"title":"星海"}]}""");
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var report=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),"""
                <rss version="2.0"><channel><title>星海</title>
                  <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/3.mp4"/></item>
                </channel></rss>
                """,true);
            var shelf=new MultiSourceWindow();Open(shelf);
            Find<TabControl>(shelf).Single().SelectedIndex=3;Settle(shelf);
            var route=Find<DataGrid>(shelf).Single(x=>x.Name=="SourceEpisodes").Items.OfType<SourceRoute>().Single();
            Test(report.Status=="ok"&&route is {Attachment:true,Episode:3}&&
                Find<Button>(shelf).Count(x=>x.IsVisible&&x.Name is "MirrorOpen" or "MirrorHistory")==2,
                "按集追踪显示附件及传输记录入口");
            shelf.Close();

            var w=new MirrorQueueWindow(route);Open(w);
            var file=Control<TextBox>(w,"File");var tail=Control<TextBox>(w,"Tail");
            var bind=Control<CheckBox>(w,"Bind");var consent=Control<CheckBox>(w,"Consent");
            var queue=Control<Button>(w,"Queue");var plan=Control<TextBlock>(w,"Plan");
            Test(!Control<Button>(w,"Preview").IsEnabled&&!consent.IsEnabled&&!queue.IsEnabled&&bind.IsChecked==false,
                "未选择双文件时不能预检、授权或入队，默认不模拟投递");
            file.Text=source;tail.Text=ending;
            Press(w,"Preview");
            Test(!consent.IsEnabled&&!queue.IsEnabled&&db.MirrorJobs().Length==0,"停机不能通过预检");
            db.StartOffline(db.Control().Generation,false);
            Press(w,"Preview");
            Test(plan.Text.Contains(digest[..12])&&plan.Text.Contains("FSDM")&&consent.IsEnabled&&
                consent.IsChecked==false&&!queue.IsEnabled&&db.MirrorJobs().Length==0,
                "显示样片指纹和缺集来源，预检通过不自动授权："+Control<TextBlock>(w,"Status").Text);
            consent.IsChecked=true;
            Test(queue.IsEnabled,"明确授权后才能入队");
            bind.IsChecked=true;
            Test(!queue.IsEnabled&&consent.IsChecked==false,"改变模拟投递选择须重新确认");
            bind.IsChecked=false;consent.IsChecked=true;
            tail.Text=source;
            Test(!queue.IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false&&!plan.Text.Contains(digest[..12]),
                "改动片尾清空预检与授权");
            Press(w,"Preview");
            Test(!consent.IsEnabled&&!queue.IsEnabled,"拒绝正片与片尾同文件");
            tail.Text=ending;Press(w,"Preview");consent.IsChecked=true;
            db.Stop();Press(w,"Refresh");
            Test(!consent.IsEnabled&&!queue.IsEnabled&&consent.IsChecked==false,"停止后刷新使旧授权失效");
            db.StartOffline(db.Control().Generation,false);
            Press(w,"Preview");consent.IsChecked=true;Press(w,"Queue");
            var job=db.MirrorJobs().Single();
            Test(job is {State:"等待",Bind:false}&&job.Offer.Route==route&&job.Offer.Digest==digest&&
                job.Offer.TailDigest==endDigest&&job.Offer.Generation==db.Control().Generation&&
                Control<DataGrid>(w,"Jobs").SelectedIndex==0&&!consent.IsEnabled&&!queue.IsEnabled,
                "入队后选中对应任务，固定本代次和双指纹，授权不能重复使用");
            w.Close();

            var history=new MirrorQueueWindow(null);Open(history);
            var jobs=Control<DataGrid>(history,"Jobs");
            Test(jobs.IsReadOnly&&jobs.Items.Count==1&&history.FindName("MirrorFile")==null&&
                history.FindName("MirrorQueue")==null&&!Control<Button>(history,"Cancel").IsEnabled,
                "关闭不撤销，重开历史只能管理记录，未选择时不能撤销");
            jobs.SelectedIndex=0;Settle(history);
            Test(Control<Button>(history,"Cancel").IsEnabled&&!Control<Button>(history,"Retry").IsEnabled,
                "等待任务可撤销，不可抢跑重试");
            Press(history,"Cancel");Press(history,"Refresh");
            Test(!Control<Button>(history,"Cancel").IsEnabled&&!Control<Button>(history,"Retry").IsEnabled&&
                Control<TextBlock>(history,"Detail").Text.Contains("撤销"),"已撤销任务刷新后仍不可重试或再次撤销");
            history.Close();db.Stop();
            using var reopened=new Store(RuntimePaths.Database);
            Test(reopened.MirrorJobs().Single() is {State:"已撤销",IntakeId:0} saved&&saved.Id==job.Id&&
                reopened.Intakes().Count==0&&reopened.Submissions().Count==0&&reopened.Jobs().Count==0&&
                MediaEngine.Hash(source)==digest&&MediaEngine.Hash(ending)==endDigest,
                "重开数据库保留撤销状态，无交接、投稿或标签任务，双文件未变");
        }finally{app.Shutdown();}
    }
}
#endif
