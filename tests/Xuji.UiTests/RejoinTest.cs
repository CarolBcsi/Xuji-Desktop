using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;
using Microsoft.Data.Sqlite;

partial class Program {
    static void ResumeCheck(bool ok,string text)=>Check(ok,"01-03 接续 "+text);
    static void ReopenWindow(string file,string worker,int stage,int pid){
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var home=Path.GetDirectoryName(file)!;
        if(Path.GetFileName(file)!="offline.db"||!home.StartsWith(Path.Combine(Path.GetTempPath(),"xuji-rejoin-"),StringComparison.OrdinalIgnoreCase)
            ||!File.Exists(file)||!Guid.TryParseExact(Path.GetFileName(home)["xuji-rejoin-".Length..],"N",out _))
            throw new InvalidOperationException("isolated test only");
        RuntimePaths.TestDirectory=home;
        using var instance=new DesktopInstance(file,()=>{});
        ResumeCheck(instance.IsPrimary,$"窗口 {stage} 独立实例");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var store=new Store(file);
        if(Store.InstalledVersion is {} release)ResumeCheck(!store.ActivateRelease(release),$"窗口 {stage} 重开不触发版本切换");
        var control=store.Control();
        var window=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0,Width=900,Height=600};
        var panel=(ResumePanel)window.FindName("ResumeBoard");
        panel.WorkerPath=worker;
        void Wait(Func<bool> done){
            var watch=Stopwatch.StartNew();
            do{
                app.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                if(done())return;
                Thread.Sleep(12);
            }while(watch.Elapsed<TimeSpan.FromSeconds(12));
            throw new TimeoutException(string.Join(" / ",Find<TextBlock>(panel).Select(x=>x.Text)));
        }
        try{
            window.Show();window.UpdateLayout();
            var tabs=(TabControl)window.FindName("Pages");
            tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(x=>x.Header.ToString()=="后台接续");
            Wait(()=>!panel.Busy&&panel.View!=null);
            var first=panel.View!;
            ResumeCheck(first.Pid==pid&&first.CanRecord&&first.Generation==control.Generation,$"窗口 {stage} 核验真实后台、程序和代次");
            if(stage==0){
                ResumeCheck(first.Revision==0&&!first.SameWorker&&first.Rows.Single().Kind=="接收","首次仅有已暂停准备的接收单，无伪造交接");
                Find<Button>(panel).Single(b=>b.Content?.ToString()=="记录接续点").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Wait(()=>!panel.Busy&&panel.View?.Revision==1);
                ResumeCheck(panel.View!.SameWorker&&panel.View.Rows.Single().Change=="未变化","界面记录并立即复核任务基线");
                window.WindowState=WindowState.Minimized;
                Wait(()=>window.WindowState==WindowState.Minimized);
                ResumeCheck(store.Control()==control&&!window.TrayActive,"最小化不改变运行意图");
            }else{
                ResumeCheck(first.Revision==1&&first.SameWorker&&first.Warnings==0&&first.Events>0,$"窗口 {stage} 接回同一进程和接续点");
                ResumeCheck(first.Rows.Single(x=>x.Kind=="接收").Change=="已变化"&&
                    first.Rows.Single(x=>x.Kind=="渲染").Now=="已出片"&&first.Rows.Single(x=>x.Kind=="模拟受理").Now.StartsWith("模拟已受理")&&
                    first.Rows.Single(x=>x.Kind=="回读").Now=="回读一致",$"窗口 {stage} 接收、出片、受理、回读对应");
                var keyword=Find<TextBox>(panel).Single(x=>x.IsEnabled&&!x.IsReadOnly);
                keyword.Text="模拟受理";
                var grid=Find<DataGrid>(panel).Single();
                ResumeCheck(grid.Items.Count==1&&((ResumeDiff)grid.Items[0]).Id==store.Submissions().Single().Attempt,$"窗口 {stage} 过滤定位原尝试");
                keyword.Clear();Find<CheckBox>(panel).Single().IsChecked=true;
                ResumeCheck(grid.Items.Count==5,$"窗口 {stage} 五段进度差异完整");
                if(stage==3){
                    window.UpdateLayout();
                    var content=(FrameworkElement)window.Content;
                    var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap((int)content.ActualWidth,(int)content.ActualHeight,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(content);
                    var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var output=File.Create(Path.Combine("evidence",Store.InstalledVersion==null?"rejoin-source.png":"workspace-rejoin.png"));
                    png.Save(output);
                }
            }
            ResumeCheck(store.Control()==control,$"窗口 {stage} 核对未重启队列");
        }finally{window.AllowSessionExit();window.Close();app.Shutdown();}
    }
    static async Task Rejoin(string worker,string encoder){
        var home=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"xuji-rejoin-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(home,"offline.db");
        var source=Directory.CreateDirectory(Path.Combine(home,"clips")).FullName;
        var main=Path.Combine(source,"episode.mp4");var ending=Path.Combine(source,"ending.mp4");
        foreach(var clip in new[]{main,ending})await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24","-f","lavfi","-i","sine=frequency=470:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",clip]);
        using var s=new Store(file);
        if(Store.InstalledVersion is {} release)s.ActivateRelease(release);
        const string show="Cloud";
        var now=DateTimeOffset.UtcNow.AddMinutes(-2);
        s.RecordScan(new("offline","main",now,[1,2,3,4,5,6,7],[new SiteDetail(show,"云上",2,"日本",2,"ok",[1,2,3,4,5,6],[1,2,4],[],[],[])]),now);
        s.ConfirmDiscovery("offline",show,2,now);
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission(show,key,true);
        s.ConfigureEncoder(encoder);s.StartDrill();
        var control=s.Control();
        var intake=s.AddIntake(s.DiscoveryQueue(DateTimeOffset.UtcNow).Single(x=>x.Episode==3),main,ending,true);
        s.SetScopePaused("preparation","",true);
        Process Open(string exe,params string[] args){
            var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
            if(exe==Environment.ProcessPath){
                start.RedirectStandardOutput=start.RedirectStandardError=true;
                start.StandardOutputEncoding=start.StandardErrorEncoding=System.Text.Encoding.UTF8;
            }
            foreach(var arg in args)start.ArgumentList.Add(arg);
            return Process.Start(start)!;
        }
        using var proc=Open(worker,"--db",file);
        async Task Desktop(int n){
            using var child=Open(Environment.ProcessPath!,"--rejoin-window",file,worker,n.ToString(),proc.Id.ToString());
            var output=child.StandardOutput.ReadToEndAsync();var error=child.StandardError.ReadToEndAsync();
            try{await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(32));}
            finally{if(!child.HasExited){child.Kill();child.WaitForExit();}}
            Console.Write(await output);Console.Write(await error);
            ResumeCheck(child.ExitCode==0&&!proc.HasExited&&s.Control()==control,$"隔离观察窗口 {n} 释放，后台独立存活");
        }
        try{
            await RuntimePaths.Send(file,"status");
            for(int i=0;i<100&&s.ReadWorkerBeat()==null;i++)await Task.Delay(100);
            await Desktop(0);
            var before=s.DesktopResume(worker);
            ResumeCheck(!s.DesktopResume(Path.Combine(home,"wrong.exe")).CanRecord,"错误应用位置不能建点");
            s.SetScopePaused("preparation","",false);
            for(int i=0;i<300&&!s.Deliveries().Any(x=>x.State=="回读一致");i++)await Task.Delay(150);
            var task=s.Intakes().Single();var product=s.RenderJobs().Single();var delivery=s.Deliveries().Single();var receipt=s.Submissions().Single();
            ResumeCheck(task.Id==intake&&task.RenderId==product.Id&&product.Id==delivery.RenderId&&delivery.Attempt==receipt.Attempt&&
                delivery.Aid==receipt.Aid&&delivery.State=="回读一致"&&File.Exists(product.Output),"无 UI 期间真实媒体出片与独立平台回读闭环");
            for(int i=1;i<=3;i++)await Desktop(i);
            ResumeCheck(s.Intakes().Single()==task&&s.RenderJobs().Single()==product&&s.Submissions().Single()==receipt&&
                s.Deliveries().Single()==delivery,"三次重开任务、成片、尝试和回读均不重复");
            var live=s.DesktopResume(worker);
            s.RecordDesktopResume(worker,live);
            bool Reject(ResumeView v){
                try{s.RecordDesktopResume(worker,v);return false;}catch(InvalidOperationException){return true;}
            }
            ResumeCheck(Reject(before)&&s.DesktopResume(worker).Revision==2,"拒绝迟到的窗口覆盖新版接续点");
            var saved=s.DesktopResume(worker);
            await RuntimePaths.Send(file,"shutdown");ResumeCheck(proc.WaitForExit(6500),"后台明确停止并退出");
            var stopped=s.DesktopResume(worker);
            ResumeCheck(!stopped.SameWorker&&!stopped.CanRecord&&Reject(saved)&&stopped.Rows.All(x=>x.Change=="未变化"),"停机保留对照，不冒充进程在线");
            using var conn=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());
            conn.Open();
            void Alter(string sql){using var cmd=conn.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();}
            Alter("UPDATE offline_submissions SET aid=aid+1");
            ResumeCheck(s.DesktopResume(worker).Warnings==1,"已受理数字编号替换必须核实");
            Alter("UPDATE desktop_resume SET digest='bad'");
            bool refused=false;try{s.DesktopResume(worker);}catch(InvalidDataException){refused=true;}
            ResumeCheck(refused&&s.Control().Intent=="stopped","接续点损坏不自动替换或启动后台");
        }finally{
            if(!proc.HasExited){
                try{await RuntimePaths.Send(file,"shutdown");}catch{}
                if(!proc.WaitForExit(5000)){proc.Kill();proc.WaitForExit();}
            }
        }
    }
}
