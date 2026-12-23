#if !PRE_BATCH36
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void BatchUi(string ffmpeg){
        const string show="ShelfUi36";
        var home=Directory.CreateTempSubdirectory("xuji-batch-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        static void Test(bool ok,string label)=>Check(ok,"批量镜像 WPF · "+label);
        static T UI<T>(Window w,string name) where T:FrameworkElement=>
            w.FindName("Batch"+name) is T ctrl&&ctrl.IsVisible&&ctrl.ActualHeight>0
                ?ctrl:throw new InvalidOperationException("未显示 Batch"+name);
        static void Settle(Window w){
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                w.UpdateLayout();
                w.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                w.UpdateLayout();
                if(w is not MirrorBatchWindow||UI<Button>(w,"Refresh").IsEnabled)return;
                Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<20000);
            throw new TimeoutException("批量镜像未完成："+UI<TextBlock>(w,"Status").Text);
        }
        static void Open(Window w){
            w.ShowActivated=w.ShowInTaskbar=false;w.Opacity=0;
            w.Show();Settle(w);
        }
        static void Press(Window w,string field){
            var b=UI<Button>(w,field);
            if(!b.IsEnabled)throw new InvalidOperationException("未启用 "+field+"："+UI<TextBlock>(w,"Status").Text);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(w);
        }
        try{
            var media=Directory.CreateDirectory(Path.Combine(home,"fixtures")).FullName;
            string Sample(string stem,string color,int hz){
                var file=Path.Combine(media,stem+".mp4");
                Task.Run(()=>MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                    "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                    "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
                    "-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file])).GetAwaiter().GetResult();
                return file;
            }
            var third=Sample(show+"-S01E03-FSDM","red",330);
            var fifth=Sample(show+"-S01E05-AniCh","green",550);
            var ending=Sample("片尾","blue",660);
            var manifest=Path.Combine(media,"授权副本.json");
            static BatchFile Row(string file,string source,int n)=>new(source,n,Path.GetFileName(file),MediaEngine.Hash(file),new FileInfo(file).Length);
            BatchManifest.SaveNew(manifest,new(show,1,[Row(fifth,"AniCh",5),Row(third,"FSDM",3)]));
            var original=new[]{third,fifth,ending,manifest}.ToDictionary(x=>x,MediaEngine.Hash);
            using var db=new Store(RuntimePaths.Database);
            var now=DateTimeOffset.UtcNow.AddMinutes(-1);
            var detail=new SiteDetail(show,"星河",1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
            db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
            db.ConfirmDiscovery("FSDM",show,1,now);
            db.ConfigureEncoder(ffmpeg);
            db.SetPermission(show,"tracking",true);db.SetPermission(show,"download",true);
            db.ImportSourcePage("FSDM",show,1,"""[{"title":"星河","link":"https://fixture.invalid/show/36"}]""");
            db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":36,"title":"星河"}]}""");
            foreach(var hit in db.SourceCandidates(show,1))db.BindSource(hit,true);
            foreach(var hit in db.SourceCandidates(show,1)){
                var result=db.ImportSourceEpisodes(hit,$"""
                    <rss version="2.0"><channel><title>星河</title>
                      <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/3.mp4"/></item>
                      <item><title>第5话</title><enclosure type="video/mp4" url="https://fixture.invalid/{hit.Source}/5.mp4"/></item>
                    </channel></rss>
                    """,true);
                if(result.Status!="ok")throw new InvalidDataException(result.Reason);
            }
            var shelf=new MultiSourceWindow();Open(shelf);
            Find<TabControl>(shelf).Single().SelectedIndex=3;Settle(shelf);
            var grid=Find<DataGrid>(shelf).Single(x=>x.Name=="SourceEpisodes");
            grid.SelectAll();Settle(shelf);
            var episodes=grid.SelectedItems.Cast<SourceRoute>().Select(x=>x.Episode).ToArray();
            var entry=Find<Button>(shelf).Single(x=>x.Name=="MirrorBatchOpen");
            Test(entry.IsVisible&&entry.IsEnabled&&entry.ActualWidth>0&&episodes.Order().SequenceEqual([3,5]),
                "按集追踪可多选中间缺口和新增集，批量入口可用");
            shelf.Close();

            var w=new MirrorBatchWindow(show,1,episodes);Open(w);
            var file=UI<TextBox>(w,"Manifest");var tail=UI<TextBox>(w,"Tail");
            var consent=UI<CheckBox>(w,"Consent");var bind=UI<CheckBox>(w,"Bind");
            var lines=UI<DataGrid>(w,"Lines");var queue=UI<Button>(w,"Queue");
            Test(!UI<CheckBox>(w,"Full").IsEnabled&&bind.IsChecked==false&&!consent.IsEnabled&&
                !queue.IsEnabled&&!UI<Button>(w,"Preview").IsEnabled,"手选不能扩大为整部，默认仅准备且没有授权");
            file.Text=manifest;tail.Text=ending;
            Press(w,"Preview");
            Test(!consent.IsEnabled&&lines.Items.Count==0&&db.MirrorJobs().Length==0,"停止时不能预检入队");
            db.StartOffline(db.Control().Generation,false);
            Press(w,"Preview");
            var rows=lines.Items.Cast<BatchLine>().OrderBy(x=>x.Offer.Route.Episode).ToArray();
            Test(lines.IsReadOnly&&rows.Length==2&&rows[0].Offer.Route.Source=="FSDM"&&rows[0].Offer.Digest==original[third]&&
                rows[1].Offer.Route.Source=="AniCh"&&rows[1].Offer.Digest==original[fifth]&&!string.IsNullOrWhiteSpace(rows[1].Reason)&&
                UI<TextBlock>(w,"Summary").Text.Contains("2 集")&&consent.IsEnabled&&!queue.IsEnabled&&db.BatchHistoryRows().Length==0,
                "预检逐集显示主源与回退、匹配指纹，未自动登记："+UI<TextBlock>(w,"Status").Text);
            consent.IsChecked=true;
            Test(queue.IsEnabled,"勾选确认才可提交整批");
            bind.IsChecked=true;
            Test(consent.IsChecked==false&&!queue.IsEnabled,"修改模拟投递选择清空授权");
            bind.IsChecked=false;consent.IsChecked=true;
            tail.Text=third;
            Test(!queue.IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false&&lines.Items.Count==0,"更换片尾使全部预检失效");
            tail.Text=ending;Press(w,"Preview");consent.IsChecked=true;
            file.Text="";
            Test(!queue.IsEnabled&&!consent.IsEnabled&&consent.IsChecked==false&&lines.Items.Count==0,"修改清单使预检失效");
            file.Text=manifest;Press(w,"Preview");consent.IsChecked=true;
            db.Stop();Press(w,"Refresh");
            Test(!queue.IsEnabled&&!consent.IsEnabled&&lines.Items.Count==0&&db.MirrorJobs().Length==0,
                "停止后刷新不能复用授权或镜像预检");
            db.StartOffline(db.Control().Generation,false);
            Press(w,"Preview");consent.IsChecked=true;Press(w,"Queue");
            Test(UI<TabControl>(w,"Tabs").SelectedIndex==1&&db.BatchHistoryRows().Length==1,
                "登记后切换至批次记录："+UI<TextBlock>(w,"Status").Text);
            var history=UI<DataGrid>(w,"History");var jobs=UI<DataGrid>(w,"Jobs");
            var batch=db.BatchHistoryRows().Single();
            Test(history.IsReadOnly&&jobs.IsReadOnly&&history.SelectedItem is BatchHistory selected&&selected.Id==batch.Id&&
                jobs.Items.Count==2&&batch.Jobs.All(x=>x.State=="等待"&&!x.Bind&&x.IntakeId==0)&&!batch.Full&&
                UI<Button>(w,"Export").IsEnabled&&UI<Button>(w,"Cancel").IsEnabled,
                "当前批次选中，两条可追溯等待记录，未绑定投递");
            jobs.SelectedItem=jobs.Items.Cast<MirrorJob>().Single(x=>x.Offer.Gap.Episode==3);Settle(w);
            Press(w,"StopOne");
            var partialRows=db.BatchHistoryRows().Single().Jobs;
            Test(partialRows.Single(x=>x.Offer.Gap.Episode==3).State=="已撤销"&&partialRows.Single(x=>x.Offer.Gap.Episode==5).State=="等待"&&
                UI<Button>(w,"Cancel").IsEnabled,"单集撤销仅影响勾选集，剩余任务仍可整批撤销");
            w.Close();

            var manage=new MirrorBatchWindow(show,1,[]);Open(manage);
            var full=UI<CheckBox>(manage,"Full");var simulate=UI<CheckBox>(manage,"Bind");
            UI<TextBox>(manage,"Manifest").Text=manifest;UI<TextBox>(manage,"Tail").Text=ending;
            Test(full.IsEnabled&&!UI<Button>(manage,"Preview").IsEnabled,"未选集时只能显式选择整部模式或管理历史");
            simulate.IsChecked=true;full.IsChecked=true;
            Test(!simulate.IsEnabled&&simulate.IsChecked==false&&UI<Button>(manage,"Preview").IsEnabled,"整部模式取消并锁定模拟投递");
            Press(manage,"Preview");
            Test(!UI<CheckBox>(manage,"Consent").IsEnabled&&db.BatchHistoryRows().Length==1,"未在追番库加入整部时不能扩大缺集");
            UI<TabControl>(manage,"Tabs").SelectedIndex=1;Settle(manage);
            var list=UI<DataGrid>(manage,"History");
            Test(list.Items.Count==1&&!UI<Button>(manage,"Cancel").IsEnabled,"关闭不自动撤销，重开未选批次时禁止整批撤销");
            list.SelectedIndex=0;Settle(manage);
            Test(UI<DataGrid>(manage,"Jobs").Items.OfType<MirrorJob>().Count(x=>x.State=="等待")==1,
                "重新打开的记录中只有另一集仍等待");
            Press(manage,"Cancel");Press(manage,"Refresh");
            Test(!UI<Button>(manage,"Cancel").IsEnabled&&!UI<Button>(manage,"StopOne").IsEnabled&&
                UI<DataGrid>(manage,"Jobs").Items.OfType<MirrorJob>().Count(x=>x.State=="已撤销")==2,
                "撤销剩余任务后刷新，不再提供重复撤销");
            manage.Close();db.Stop();
            using var reopened=new Store(RuntimePaths.Database);
            Test(reopened.BatchHistoryRows().Single().Jobs.Count(x=>x.State=="已撤销"&&x.IntakeId==0)==2&&
                reopened.Intakes().Count==0&&reopened.Submissions().Count==0&&reopened.Jobs().Count==0&&
                original.All(x=>MediaEngine.Hash(x.Key)==x.Value),"重新开库仍保留撤销状态，清单、片尾与两份输入均未改变");
        }finally{app.Shutdown();}
    }
}
#endif
