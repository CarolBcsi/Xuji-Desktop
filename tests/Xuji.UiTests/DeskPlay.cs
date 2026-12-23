#if !PRE_DESK39
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void DeskPlay(string ffmpeg){
        const string show="DeskPlay39";
        var home=Directory.CreateTempSubdirectory("xuji-desk-play-").FullName;
        RuntimePaths.TestDirectory=home;
        using var db=new Store(RuntimePaths.Database);
        if(Store.InstalledVersion is {} version)db.ActivateRelease(version);
        void Test(bool ok,string label)=>Check(ok,"按季预览 WPF · "+label);
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"白昼",1,"日本",2,"ok",[1,2],[1],[],[],[]);
        db.RecordScan(new("FSDM","main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery("FSDM",show,1,now);
        db.ConfigureEncoder(ffmpeg);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token=timeout.Token;
        async Task<string> Clip(string name,string color,int seconds){
            var dir=Directory.CreateDirectory(Path.Combine(home,name));
            var path=Path.Combine(dir.FullName,name+".mp4");
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n",
                "-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
                "-f","lavfi","-i","anullsrc=r=48000:cl=stereo","-t",seconds.ToString(),
                "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",path],token);
            return path;
        }
        Task.Run(async ()=>{
            var main=await Clip("测试正片","green",4);
            var tail=await Clip("测试片尾","blue",2);
            db.StartOffline(null,false);
            try{
                db.AddIntake(db.DiscoveryQueue(DateTimeOffset.UtcNow).Single(),main,tail,false);
                if(!await db.ProcessIntake(token)||!await RenderQueueRunner.RunOne(RuntimePaths.Database,token))
                    throw new InvalidOperationException("未领取拼接任务");
            }finally{db.Stop();}
        }).GetAwaiter().GetResult();
        var intake=db.Intakes().Single();
        Test(intake.State=="ready"&&intake.Episode==2&&intake.Local!=intake.Source&&
            db.RenderJobs().Single().State=="completed"&&MediaEngine.Hash(intake.Local)==intake.Digest,
            "独立临时库完成合成素材接收与实际拼接，保持停机");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        var desk=new SeasonDeskWindow(show,1){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        T Ui<T>(string key) where T:FrameworkElement=>(T)desk.FindName("Desk"+key);
        var rows=Ui<DataGrid>("Rows");
        var approve=Ui<CheckBox>("Consent");
        var preview=Ui<Button>("Preview");
        var output=Ui<Button>("Output");
        var status=Ui<TextBlock>("Status");
        void Pump(Func<bool> ready){
            var timer=System.Diagnostics.Stopwatch.StartNew();
            do{
                desk.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                desk.UpdateLayout();
                if(ready())return;
                Thread.Sleep(20);
            }while(timer.ElapsedMilliseconds<20000);
            throw new TimeoutException("按季预览等待超时："+status.Text);
        }
        void Press(Button button){
            if(!button.IsVisible||!button.IsEnabled||button.ActualHeight<=0)
                throw new InvalidOperationException("按钮未就绪："+button.Name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        int opened=0;
        bool rendered=false;
        Exception? failure=null;
        void Observe(LocalPreviewWindow viewer){
            var name=rendered?"成片":"副本";
            var target=rendered?intake.Output:intake.Local;
            var media=(MediaElement)viewer.FindName("PreviewVideo");
            var consent=(CheckBox)viewer.FindName("PreviewConsent");
            var play=(Button)viewer.FindName("PreviewPlay");
            var stop=(Button)viewer.FindName("PreviewStop");
            var seek=(Slider)viewer.FindName("PreviewSeek");
            Test(viewer.Owner==desk&&consent.IsChecked!=true&&!play.IsEnabled&&media.Source==null,
                name+"通过指纹核验后仍须单独授权，不自动播放");
            consent.IsChecked=true;
            Press(play);
            Pump(()=>media.HasVideo&&seek.IsEnabled&&media.Position.TotalMilliseconds>=150);
            Test(media.Source?.LocalPath==target&&Math.Abs(seek.Maximum-(rendered?6:4))<0.5&&
                 media.Position.TotalMilliseconds>=150,name+"实际解码、时钟前进且文件与时长匹配");
            if(rendered)consent.IsChecked=false;
            else Press(stop);
            Test(media.Source==null&&!stop.IsEnabled&&!seek.IsEnabled&&play.IsEnabled!=rendered,
                name+(rendered?"撤销授权立即释放播放器":"停止后清空播放器"));
        }
        var hidden=new Style(typeof(LocalPreviewWindow));
        hidden.Setters.Add(new Setter(UIElement.OpacityProperty,0d));
        hidden.Setters.Add(new Setter(Window.ShowInTaskbarProperty,false));
        hidden.Setters.Add(new Setter(Window.ShowActivatedProperty,false));
        app.Resources[typeof(LocalPreviewWindow)]=hidden;
        EventManager.RegisterClassHandler(typeof(LocalPreviewWindow),FrameworkElement.LoadedEvent,new RoutedEventHandler((sender,_)=>{
            var viewer=(LocalPreviewWindow)sender;
            viewer.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                opened++;
                try{Observe(viewer);}
                catch(Exception ex){failure??=ex;}
                finally{viewer.Close();}
            }));
        }));
        try{
            desk.Show();
            Pump(()=>rows.IsEnabled&&rows.Items.Count==2);
            foreach(bool finished in new[]{false,true}){
                rendered=finished;
                rows.SelectedIndex=1;
                Test(approve.IsEnabled&&approve.IsChecked!=true&&!preview.IsEnabled&&!output.IsEnabled,
                    (finished?"成片":"副本")+"选择受管分集后默认不授权");
                approve.IsChecked=true;
                rows.SelectedIndex=0;
                Test(approve.IsChecked!=true&&!approve.IsEnabled&&!preview.IsEnabled&&!output.IsEnabled,
                    (finished?"成片":"副本")+"切至仅有站点库存的集号后撤销授权");
                rows.SelectedIndex=1;approve.IsChecked=true;
                Press(finished?output:preview);
                Pump(()=>Ui<Button>("Refresh").IsEnabled);
                if(failure!=null)throw new InvalidOperationException("播放器验证失败",failure);
                if(opened!=(finished?2:1))throw new InvalidDataException(status.Text);
                using var released=File.Open(finished?intake.Output:intake.Local,FileMode.Open,FileAccess.Read,FileShare.None);
                Test(rows.SelectedItems.Count==0&&approve.IsChecked!=true&&released.Length>0,
                    (finished?"成片":"副本")+"关闭预览后清选、撤销授权并释放指纹锁");
            }
            // Exercise rejection through the UI, not only via the core hash API.
            var data=File.ReadAllBytes(intake.Output);
            var changed=(byte[])data.Clone();
            changed[changed.Length/2]^=1;
            try{
                File.WriteAllBytes(intake.Output,changed);
                rows.SelectedIndex=1;approve.IsChecked=true;
                Press(output);
                Pump(()=>Ui<Button>("Refresh").IsEnabled);
                Test(status.Text.Contains("指纹已变化")&&opened==2&&approve.IsChecked!=true&&!output.IsEnabled,
                    "同长度成片被替换时拒绝打开播放器并清除授权");
            }finally{File.WriteAllBytes(intake.Output,data);}
            Test(db.Control().Intent=="stopped"&&db.Submissions().Count==0&&db.Deliveries().Count==0&&
                MediaEngine.Hash(intake.Source)==intake.Digest&&MediaEngine.Hash(intake.Tail)==intake.TailHash,
                "未启动队列、未投递且原始合成片与尾段保持不变");
        }finally{desk.Close();app.Shutdown();}
    }
}
#endif
