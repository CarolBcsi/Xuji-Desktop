using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    static int failures;
    static void Check(bool pass,string item){
        Console.WriteLine((pass?"PASS ":"FAIL ")+item);
        if(!pass)failures++;
    }
    static async Task Await(Func<bool> predicate){
        for(int i=0;i<120&&!predicate();i++)await Task.Delay(50);
        if(!predicate())throw new TimeoutException("后台或调度未就绪");
    }
    [STAThread]
    static int Main(string[] args){
        var ui=new DirectoryInfo(AppContext.BaseDirectory);
        var root=ui.Parent!;
        if(args.Length!=1||ui.Name!="ui"||!root.Name.StartsWith("Xuji-FlowDesktop-",StringComparison.Ordinal)||
           !string.Equals(root.Parent!.FullName,Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||
           Directory.Exists(Path.Combine(ui.FullName,"worker")))return 2;
        MediaEngine.RejectLinks(ui.FullName);
        var temp=Directory.CreateTempSubdirectory("Xuji-FlowCheck-");
        RuntimePaths.TestDirectory=temp.FullName;
        if(RuntimePaths.Database!=Path.Combine(temp.FullName,"offline.db")||CreatorProfile.Exists||
           TrackedLocalFiles.Locate()!=Path.Combine(root.FullName,"下载")||!AutomaticTail.Available())return 3;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{await Test(args[0],root.FullName);}
            catch(Exception e){Console.Error.WriteLine(e);failures++;}
            finally{app.Shutdown(failures==0?0:1);}
        };
        return app.Run();
    }
    static void Render(MainWindow host,CreatorWorkspace pane,string root,int width,int height){
        var content=(FrameworkElement)host.Content;
        var size=new Size(width,height);
        content.Measure(size);content.Arrange(new Rect(size));content.UpdateLayout();
        var start=(Button)typeof(CreatorWorkspace).GetField("flow",Members)!.GetValue(pane)!;
        var xy=start.TranslatePoint(new Point(),content);
        var visible=start.ActualWidth>60&&start.ActualHeight>15&&xy.X>=0&&xy.Y>=0&&
            xy.X+start.ActualWidth<=width&&xy.Y+start.ActualHeight<=height;
        DependencyObject? parent=start;
        while(parent!=null&&parent!=content){
            if(parent is UIElement e&&e.Visibility!=Visibility.Visible)visible=false;
            parent=VisualTreeHelper.GetParent(parent);
        }
        Check(visible&&parent==content&&start.Name=="StartBangumiFlow"&&!start.IsEnabled,
            $"B 站页 {width}×{height} 全流程入口可见，未登录禁用 ({xy.X:F0},{xy.Y:F0}) {start.ActualWidth:F0}×{start.ActualHeight:F0}");
        var recovery=(Button)typeof(CreatorWorkspace).GetField("restoreMissing",Members)!.GetValue(pane)!;
        var more=(Button)typeof(CreatorWorkspace).GetField("more",Members)!.GetValue(pane)!;
        bool compact=pane.ActualWidth<1090||pane.ActualHeight<530;
        var entrance=compact?more:recovery;
        var menu=more.ContextMenu;
        var item=menu?.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()=="恢复消失合集…");
        item?.GetBindingExpression(UIElement.IsEnabledProperty)?.UpdateTarget();
        var pos=entrance.TranslatePoint(new Point(),content);
        var inMenu=menu?.PlacementTarget==more&&more.IsEnabled&&item is {IsEnabled:false,Visibility:Visibility.Visible}&&
            item.GetBindingExpression(UIElement.IsEnabledProperty)?.ParentBinding.Source==recovery;
        Check(entrance.Visibility==Visibility.Visible&&!recovery.IsEnabled&&entrance.ActualWidth>65&&entrance.ActualHeight>15&&
            pos.X>=0&&pos.Y>=0&&pos.X+entrance.ActualWidth<=width&&pos.Y+entrance.ActualHeight<=xy.Y&&
            (compact?inMenu&&recovery.Visibility==Visibility.Collapsed:more.Visibility==Visibility.Collapsed),
            $"B 站页 {width}×{height} {(compact?"更多操作中的":"直接显示的")}恢复消失合集入口未登录禁用，不与全流程重叠");
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(content);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var file=File.Create(Path.Combine(root,$"desktop-{width}.png"));
        png.Save(file);
    }
    static async Task Test(string encoder,string root){
        var database=RuntimePaths.Database;
        using var db=new Store(database);
        if(db.Shows().Count!=0||db.Control().Intent!="stopped"||db.Intakes().Count!=0)
            throw new InvalidOperationException("测试要求全新资料库");
        var expected=new DispatchSettings(WorkMode.Auto,PriorityMode.Gaps);
        db.SetDispatch(expected);
        db.ConfigureEncoder(encoder);
        var file=Path.Combine(root,"engine","Xuji.Worker.exe");
        MediaEngine.RejectLinks(file);
        using var worker=Process.Start(new ProcessStartInfo(file){
            CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,
            WorkingDirectory=Path.GetDirectoryName(file)!,ArgumentList={"--db",database}
        })!;
        MainWindow? host=null;
        try{
            await Await(()=>Mutex.TryOpenExisting("Local\\"+RuntimePaths.Pipe(database),out var m)&&Open(m));
            static bool Open(Mutex owned){owned.Dispose();return true;}
            if(await RuntimePaths.Send(database,"status")!="后台在线 / stopped"||worker.HasExited)
                throw new InvalidOperationException("无法确认隔离后台");
            var owner=new WorkerIdentity(worker.Id,worker.StartTime.ToUniversalTime().Ticks,file);
            var identity=WorkerIdentity.Find(worker.Id);
            if(!MainWindow.SameWorker(owner,identity))throw new InvalidOperationException("隔离后台进程身份不符");
            var beat=new WorkerBeat(7,owner,WorkerHealth.FingerprintOf(file),1,0,0,"");
            Check(MainWindow.StoppedWorkerMatches(beat,8,owner,identity)&&
                !MainWindow.StoppedWorkerMatches(beat,9,owner,identity)&&
                !MainWindow.StoppedWorkerMatches(beat,8,owner,owner with{StartTicks=owner.StartTicks+1})&&
                !MainWindow.StoppedWorkerMatches(beat,8,owner,owner with{Executable=Path.Combine(root,"Xuji.Worker.exe")})&&
                !MainWindow.StoppedWorkerMatches(beat,8,owner with{Pid=owner.Pid+1},identity)&&
                !MainWindow.StoppedWorkerMatches(beat,8,owner,null),"代次、启动时间、路径或管道身份不匹配时拒绝结束进程");
            host=new MainWindow{ShowActivated=false,ShowInTaskbar=false,IsolatedWorker=owner};
            host.ShowCreator();
            var pane=(CreatorWorkspace)host.StudioHost.Content;
            Render(host,pane,root,1240,810);
            Render(host,pane,root,900,600);
            Render(host,pane,root,1500,900);
            Check(!host.IsVisible&&!CreatorProfile.Exists&&!pane.ContinuousRunning,"无登录、隐藏主窗、不接通投稿");
            async Task Reject(Func<bool> consent){
                try{await host.StartFlowPreparation(consent);throw new Exception("未拒绝");}
                catch(InvalidOperationException e){Console.WriteLine("拒绝原因 "+e.Message);}
            }
            var before=db.Control();
            await Reject(()=>false);
            Check(!host.PreparingFlow&&db.Control()==before&&db.Dispatch()==expected,"未授权不启动或更改调度");
            host.IsolatedWorker=owner with{StartTicks=owner.StartTicks+1};
            await Reject(()=>true);
            // Entering and reverting preparation advance the generation twice.
            Check(!worker.HasExited&&db.Control()==("stopped",before.Generation+2)&&db.Dispatch()==expected&&
                !host.PreparingFlow&&!db.Events().Any(e=>e.Kind=="SIMULATION_START"),
                "复用的进程编号不能代表本次隔离后台，拒绝启动且不终止进程");
            host.IsolatedWorker=owner;
            int checks=0;
            await Reject(()=>++checks==1);
            Check(checks>1&&!host.PreparingFlow&&db.Control().Intent=="stopped"&&db.Dispatch()==expected,"后台启动期间撤回授权会还原调度");
            await RuntimePaths.Send(database,"run-queue");
            var busy=db.Control();
            await Reject(()=>true);
            Check(busy.Intent=="simulation"&&db.Dispatch()==expected&&db.Control()==busy&&!host.PreparingFlow,"已有非准备队列不被覆盖");
            db.Stop();
            var prepare=expected with{Mode=WorkMode.Prepare};
            db.SetDispatch(prepare);
            await RuntimePaths.Send(database,"run-queue");
            var previous=db.Control();
            await host.StartFlowPreparation(()=>true);
            var sources=(SourceWorkspace)host.SourceHost.Content;
            await Task.Delay(300);
            Check(host.PreparingFlow&&db.Control()==previous,"复用既有准备队列");
            host.EndFlowPreparation();
            await Await(()=>sources.CanStartDownloads);
            Check(!host.PreparingFlow&&db.Control()==previous&&db.Dispatch()==prepare,"停止接力不停止既有队列");
            db.Stop();db.SetDispatch(expected);
            async Task Begin(){
                await host.StartFlowPreparation(()=>true);
                await Task.Delay(300);
                Check(host.PreparingFlow&&db.Dispatch()==prepare&&db.Control().Intent=="simulation","主动启动查集和接收");
            }
            await Begin();
            host.EndFlowPreparation();
            await Await(()=>sources.CanStartDownloads);
            Check(!host.PreparingFlow&&db.Control().Intent=="stopped"&&db.Dispatch()==expected,"停止自有准备并恢复原模式和优先级");
            await Begin();
            // Reproduce the ownership handoff after the modal prompt, without arming any publisher.
            typeof(CreatorWorkspace).GetField("flowAttached",Members)!.SetValue(pane,true);
            await (Task)typeof(MainWindow).GetMethod("StopDesktop",Members)!.Invoke(host,[false])!;
            await Await(()=>sources.CanStartDownloads&&worker.HasExited);
            Check(!host.PreparingFlow&&db.Control().Intent=="stopped"&&db.Dispatch()==expected&&
                host.StudioHost.Content==null&&worker.HasExited,"全部停止、恢复设置、关闭工作台与隔离 Worker");
            Check(db.Intakes().Count==0&&!db.RenderJobs().Any()&&!db.Submissions().Any()&&!CreatorProfile.Exists,"无接收、编码、投稿、登录");
        }finally{
            try{host?.EndFlowPreparation();host?.AllowSessionExit();host?.Close();}
            catch(Exception e){Check(false,"关闭窗口失败 "+e.Message);}
            if(!worker.HasExited){
                try{await RuntimePaths.Send(database,"shutdown");}catch(Exception e){Console.WriteLine(e.Message);}
                if(!worker.WaitForExit(5000))worker.Kill();
            }
        }
    }
}
