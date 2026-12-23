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
    static int count;
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {++count} {message}");
    }
    static async Task Wait(Func<bool> done){
        for(int i=0;i<160&&!done();i++)await Task.Delay(50);
        if(!done())throw new TimeoutException("窗口加载超时");
    }
    [STAThread] static int Main(string[] args){
        if(args.Length!=2||new DirectoryInfo(Path.GetTempPath()).Root.Name!=@"E:\"||
           new DirectoryInfo(AppContext.BaseDirectory).Root.Name!=@"E:\")return 2;
        var root=Directory.CreateTempSubdirectory("Xuji-MediaUI-");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,"Data")).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{await Run(root.FullName,args[0],args[1]);app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            for(int i=0;;i++){
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                root.Refresh();
                if(!root.Exists||!string.Equals(root.Parent?.FullName,Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||
                   !root.Name.StartsWith("Xuji-MediaUI-",StringComparison.Ordinal)||root.LinkTarget!=null)break;
                try{root.Delete(true);break;}
                catch(IOException)when(i<30){Thread.Sleep(50);}
            }
        }
    }
    static void Open(Window win){
        win.ShowActivated=false;win.ShowInTaskbar=false;win.Opacity=0;win.Show();
    }
    static async Task Capture(Window win,string name,int width,int height){
        win.Width=width;win.Height=height;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var body=(FrameworkElement)win.Content;
        body.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth+body.Margin.Left+body.Margin.Right),
            (int)Math.Ceiling(body.ActualHeight+body.Margin.Top+body.Margin.Bottom),96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            // A VisualBrush in absolute coordinates includes the root margin.
            // Use the full viewport once, preserving clipping and text scale.
            var frame=new Rect(0,0,bitmap.PixelWidth,bitmap.PixelHeight);
            dc.DrawRectangle(win.Background,null,frame);
            dc.DrawRectangle(new VisualBrush(body){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=frame},null,frame);
        }
        bitmap.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var docs=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"screens"));
        using var file=File.Create(Path.Combine(docs.FullName,$"{name}-{width}.png"));
        png.Save(file);
        Check(file.Length>4096,$"{name} · {width}×{height} 截图");
    }
    static async Task Run(string root,string ff,string worker){
        string source=Directory.CreateDirectory(Path.Combine(root,"盘点")).FullName;
        var files=new[]{"星港 S01E01.mp4","星港 S01E01 (1).mp4","星港 S01E02.mp4"};
        foreach(var name in files)File.WriteAllText(Path.Combine(source,name),"合成盘点样本");
        using var db=new Store(RuntimePaths.Database);
        Check(db.Shows().Count==0&&!CreatorProfile.Exists&&db.Control().Intent=="stopped","全新隔离库，未读取账号");
        string old=await db.CopyAssets(source,[files[2]]);
        var folders=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"出片"));
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        db.ConfigureEncoder(ff);
        var work=Path.Combine(folders.Output,".序集工作区");
        var current=await db.CopyAssets(source,files);
        Check(old.StartsWith(RuntimePaths.Data+"\\asset-copies\\")&&current.StartsWith(work+"\\asset-copies\\")&&
            db.LastAssetBatch(old)==null&&db.LastAssetBatch(current)==null,"副本写到出片盘，旧项目仍可读取");
        var fixture=await db.GenerateFixtureOutput(ff,Path.Combine(Path.GetDirectoryName(ff)!,"ffprobe.exe"));
        var job=db.RenderJobs().Single(x=>x.Id==fixture);
        Check(new[]{job.Source,job.Tail,job.Output}.All(p=>p.StartsWith(work+"\\media-tests\\")),"自制样片和渲染目标均在出片盘");
        db.StartDrill();
        try{await RenderQueueRunner.RunOne(RuntimePaths.Database,default);}
        finally{db.Stop();}
        Check(db.RenderJobs().Single().State=="completed"&&File.Exists(job.Output),"实际生成诊断样片成片");
        var other=folders with{Output=Path.Combine(root,"新出片")};
        MediaLibraryPaths.Save(db,folders,other);
        Check(db.LastAssetBatch(current)==null&&db.LastAssetBatch(old)==null&&db.GeneratedOutputs().Single().Bytes>0,
            "改目录后能回读原副本和旧出片凭据");
        var plan=await db.PreviewAssets(current,[files[2]],false);
        Check(plan.Rows.Single().Target=="星港 S1 第02集.mp4","换盘后能在原工作副本预览改名");
        MediaLibraryPaths.Save(db,other,folders);
        var entry=new BangumiEntry(401,"星港假期","星港假期",1,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.UpsertLibraryShow(show,entry.Name,entry.Chinese,[],"721");
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.SaveProof(db.Shows().Single(x=>x.Id==show),1,401,
            Enumerable.Range(1,12).Select(n=>new CalendarEpisode(n,n,$"2024-01-{n:D2}")).ToArray(),
            [new SourceCheck("番薯","精确","成功",10){Numbers=Enumerable.Range(1,10).ToArray()}]);
        foreach(string dir in new[]{folders.Download,folders.Output}){
            var title=Directory.CreateDirectory(Path.Combine(dir,entry.Chinese)).FullName;
            for(int n=1;n<=(dir==folders.Download?6:4);n++){
                using var f=File.Create(Path.Combine(title,$"《星港假期》第{n}集.mp4"));f.SetLength(1048576);
            }
        }
        var host=new MainWindow();
        foreach(string method in new[]{"StartCreatorCommands","RestoreStudioLogin"})
            host.Loaded-=typeof(MainWindow).GetMethod(method,Members)!.CreateDelegate<RoutedEventHandler>(host);
        try{
            Open(host);
            host.ShowCurrentEpisodes();
            var grid=(DataGrid)typeof(LiveEpisodesPanel).GetField("grid",Members)!.GetValue(host.LiveEpisodes)!;
            await Wait(()=>grid.Items.Count==12);
            await Capture(host,"episodes",1240,810);await Capture(host,"episodes",900,600);
            void Go(string page)=>typeof(MainWindow).GetMethod("NavigatePage",Members)!.Invoke(host,[page]);
            Go("环境与路径");await Wait(()=>host.HealthRows.Items.Count>0);
            var rows=host.HealthRows.Items.OfType<HealthItem>().ToArray();
            Check(rows.Any(x=>x.Detail==folders.Download&&x.Action.Contains("GiB"))&&
                rows.Any(x=>x.Detail==folders.Output&&x.Action.Contains("GiB"))&&!rows.Any(x=>x.Name=="Node"),
                "环境页列出实际原片和出片路径、容量，默认不列旧脚本工具");
            await Capture(host,"environment",1240,810);await Capture(host,"environment",900,600);
            Go("素材盘点");
            await host.ScanAssetFolder(source);
            host.OnlyIssues.IsChecked=true;
            typeof(MainWindow).GetMethod("FilterAssets",Members)!.Invoke(host,[host.OnlyIssues,new RoutedEventArgs()]);
            host.AssetRows.SelectAll();
            Check(host.AssetRows.Items.Count==2&&host.AssetCopy.IsEnabled,"问题列表同时显示保留项和重复副本，可完整选组");
            await Capture(host,"inventory",1240,810);await Capture(host,"inventory",900,600);
            Check(typeof(MainWindow).GetField("exportAssets",Members)!.GetValue(host) is Button {IsVisible:true,IsEnabled:true},
                "首次切页即开始盘点，完成后可以导出完整清单");
            Go("每日投稿统计");
            await Wait(()=>host.Pages.SelectedContent is ReceiptSummaryPanel sheet&&
                typeof(ReceiptSummaryPanel).GetField("current",Members)!.GetValue(sheet)!=null);
            await Capture(host,"receipts",1240,810);await Capture(host,"receipts",900,600);
            async Task Dialog(Window dialog,string key,int width,int height){
                try{
                    dialog.Owner=host;Open(dialog);
                    if(dialog is MaterialAuditWindow audit)await audit.InitialCheck;
                    if(dialog is CreatorInventoryWindow inventory)
                        await Wait(()=>typeof(CreatorInventoryWindow).GetField("active",Members)!.GetValue(inventory)==null);
                    await Capture(dialog,key,width,height);
                    await Capture(dialog,key,(int)dialog.MinWidth,(int)dialog.MinHeight);
                    if(dialog is MaterialAuditWindow narrow)
                        Check(narrow.Rows.FrozenColumnCount==2&&narrow.Rows.Columns[0].ActualWidth>=46&&
                            narrow.Rows.Columns[1].ActualWidth>=52,"窄窗仍可完整查看季集两列，并可横向浏览其他列");
                }finally{dialog.Close();}
            }
            await Dialog(new CreatorCutWindow(job.Source,ff),"cut",780,566);
            await Dialog(new CreatorInventoryWindow(),"output",920,710);
            await Dialog(new CreatorTitleWindow("721",entry.Chinese,3),"title",750,472);
            await Dialog(new MediaFoldersWindow(db),"folders",700,410);
            await Dialog(new MaterialAuditWindow(show),"audit",1060,690);
            await Dialog(new ShortBatchWindow(),"batch",980,660);
        }finally{host.AllowSessionExit();host.Close();}
        var lab=await WeekLab.RunAsync(worker,ff,false,new Progress<WeekLabStep>(s=>Console.WriteLine("演练 "+s.Stage)),default);
        Check(lab.Root.StartsWith(work+"\\演练\\")&&lab.Clips.Length==2&&lab.Clips.All(x=>File.Exists(x.Output)&&x.Output.StartsWith(lab.Root+"\\")),
            "独立 Worker 完成两份合成片的收件和拼接，全部保存在设置的出片盘");
        Check(!CreatorProfile.Exists&&!db.NativePosts(99).Any()&&!db.Submissions().Any()&&db.Control().Intent=="stopped",
            "现场测试库仍停机，没有账号或投稿");
    }
}
