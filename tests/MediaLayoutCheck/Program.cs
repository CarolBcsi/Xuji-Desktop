using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly (int Width,int Height)[] Sizes=[(900,600),(1240,810),(1707,1019),(1707,1067)];
    static readonly List<string> issues=[];
    static string output="";
    [STAThread] static int Main(string[] args){
        if(args.Length!=1||!Path.IsPathFullyQualified(args[0]))return 2;
        output=Directory.CreateDirectory(args[0]).FullName;
        var root=Directory.CreateTempSubdirectory("Xuji-MediaLayout-");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,"Data")).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("pack://application:,,,/Xuji.Desktop;component/WorkspaceTheme.xaml")
        });
        app.Startup+=async (_,_)=>{
            try{await Verify();app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
               root.Name.StartsWith("Xuji-MediaLayout-",StringComparison.Ordinal)&&root.LinkTarget==null)root.Delete(true);
        }
    }
    static void Show(Window w){
        w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-22000;w.Top=-22000;
        w.ShowActivated=false;w.ShowInTaskbar=false;w.Opacity=0;
        w.Show();
    }
    static IEnumerable<T> Visuals<T>(DependencyObject root)where T:DependencyObject{
        if(root is T item)yield return item;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static void Assert(bool ok,string meaning){
        if(!ok)throw new InvalidOperationException(meaning);
    }
    static async Task Capture(Window w,string label,int width,int height){
        w.WindowStyle=height==1067?WindowStyle.None:WindowStyle.SingleBorderWindow;
        w.Width=width;w.Height=height;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var body=(FrameworkElement)w.Content;
        body.UpdateLayout();
        var host=(FrameworkElement)VisualTreeHelper.GetParent(body);
        int x=(int)Math.Ceiling(host.ActualWidth);
        int y=(int)Math.Ceiling(host.ActualHeight);
        string key=$"{label}-{width}x{height}";
        var rows=Visuals<DataGrid>(body).Where(d=>d.IsVisible).ToArray();
        if(label.StartsWith("standalone-queue",StringComparison.Ordinal)){
            var table=rows.Single();
            void RequireColumn(string heading,int minimum){
                var column=table.Columns.Single(c=>c.Header as string==heading);
                if(column.Visibility!=Visibility.Visible||column.ActualWidth<minimum)
                    issues.Add($"{key} {heading}列不可见或过窄 {column.ActualWidth}");
            }
            RequireColumn("作品",90);
            RequireColumn("集",40);
            RequireColumn(label=="standalone-queue-plan"?"状态":"任务",76);
            if(label=="standalone-queue-ready")RequireColumn("顺位",52);
        }
        if(label.StartsWith("qr-",StringComparison.Ordinal)){
            var panel=Visuals<CreatorWorkspace>(body).Single();
            var qr=(Image)typeof(CreatorWorkspace).GetField("qr",Members)!.GetValue(panel)!;
            qr.BringIntoView();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            body.UpdateLayout();
            Assert(qr.IsVisible&&qr.Source!=null,"演示二维码不可见");
            var container=VisualTreeHelper.GetParent(qr);
            while(container!=null&&container is not ScrollViewer)container=VisualTreeHelper.GetParent(container);
            var scroll=(ScrollViewer)container!;
            var position=qr.TranslatePoint(new Point(),scroll);
            if(position.X < -1||position.Y < -1||position.X+qr.ActualWidth>scroll.ViewportWidth+1||
                position.Y+qr.ActualHeight>scroll.ViewportHeight+1||qr.ActualWidth<160)
                issues.Add($"{key} 二维码超出可见区 {position.X:0},{position.Y:0} {qr.ActualWidth:0}x{qr.ActualHeight:0} / {scroll.ViewportWidth:0}x{scroll.ViewportHeight:0}");
        }
        if(w is ChunkPanel&&Visuals<ListBox>(w).Single().ActualHeight<60)issues.Add(key+" 分片记录空间不足");
        if(w is LocalPreviewWindow preview){
            var player=(MediaElement)preview.FindName("PreviewVideo");
            Assert(player.Source==null,"未授权预览不可读取本地媒体");
            if(((FrameworkElement)VisualTreeHelper.GetParent(player)).ActualHeight<70)issues.Add(key+" 预览区域过小");
        }
        if(w is RenderDetails&&Visuals<ScrollViewer>(body).Where(el=>el.Content is StackPanel).All(e=>e.ActualHeight<80)){
            issues.Add(key+" 任务详情区域过小");
        }
        if(w is MediaFoldersWindow){
            if(Visuals<Button>(w).Any(b=>b.Name is "SaveMediaFolders" or "CancelMediaFolders"&&b.ActualHeight>54))
                issues.Add(key+" 目录按钮被长提示拉伸");
            if(Visuals<ScrollViewer>(body).Where(el=>el.Content is StackPanel).All(e=>e.ActualHeight<128))
                issues.Add(key+" 目录输入区域过小");
        }
        foreach(var button in Visuals<Button>(body).Where(b=>b.IsVisible&&b.Content is string title&&title.Length>1)){
            var p=button.TranslatePoint(new Point(),body);
            if((p.X < -2||p.X+button.ActualWidth>body.ActualWidth+2)&&p.Y>=0&&p.Y<body.ActualHeight)
                issues.Add($"{key} 控件横向越界 {button.Name} {button.Content} x={p.X:0} w={button.ActualWidth:0}");
            if(w is MaterialAuditWindow&&p.Y+button.ActualHeight>body.ActualHeight+2)
                issues.Add($"{key} 对账按钮纵向越界 {button.Content}");
        }
        foreach(var table in rows.Where(t=>t.ActualHeight<64))
            issues.Add($"{key} 列表过矮 {table.Name} {table.ActualHeight:0}");
        var canvas=new DrawingVisual();
        using(var dc=canvas.RenderOpen()){
            var frame=new Rect(0,0,x,y);
            dc.DrawRectangle(w.Background,null,frame);
            dc.DrawRectangle(new VisualBrush(body){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=frame},null,frame);
        }
        var view=new RenderTargetBitmap(x,y,96,96,PixelFormats.Pbgra32);
        view.Render(canvas);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(view));
        using var f=File.Create(Path.Combine(output,key+".png"));
        png.Save(f);
        Assert(f.Length>4096,key+" 页面未成功渲染");
        Console.WriteLine($"PASS {key} 客户区 {x}×{y} "+string.Join(" ",rows.Select(d=>$"{d.Name}={d.ActualWidth:0}x{d.ActualHeight:0}")));
    }
    static async Task Verify(){
        using var db=new Store(RuntimePaths.Database);
        Assert(!CreatorProfile.Exists&&db.Control().Intent=="stopped"&&db.Shows().Count==0,"隔离库或账户状态异常");
        var entry=new BangumiEntry(401,"星港假期","星港假期",3,2026);
        db.SaveBangumiCalendar([entry]);
        string show=db.TrackBangumi(entry);
        db.UpsertLibraryShow(show,entry.Name,entry.Name,[],"721");
        var folders=new MediaFolders(Path.Combine(RuntimePaths.TestDirectory!,"原片目录"),Path.Combine(RuntimePaths.TestDirectory!,"出片目录"));
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        var sampleNames=new[]{"星港假期 S01E01.mp4","星港 S01E01.mp4","星港 S01E01 (1).mp4","星港 S01E02.mp4"};
        foreach(var file in sampleNames)File.WriteAllText(Path.Combine(folders.Download,file),"仅盘点文件名测试");
        string example=Path.Combine(folders.Output,"《星港假期》第1集.mp4");
        File.WriteAllText(example,"仅盘点文件名测试");
        var job=new RenderJob(5,show,Path.Combine(folders.Download,sampleNames[0]),Path.Combine(folders.Download,"尾段.mp4"),
            example,"","","","","needs_review",1,"","已存在同名文件，请核实成片路径和源文件。");
        var main=new MainWindow();
        foreach(var method in new[]{"StartCreatorCommands","RestoreStudioLogin"})
            main.Loaded-=typeof(MainWindow).GetMethod(method,Members)!.CreateDelegate<RoutedEventHandler>(main);
        try{
            Show(main);
            async Task Series(Window w,string name){
                foreach(var (width,height) in Sizes)await Capture(w,name,width,height);
            }
            async Task Page(string page,string name){
                typeof(MainWindow).GetMethod("NavigatePage",Members)!.Invoke(main,[page]);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                if(page=="环境与路径"){
                    for(int i=0;i<100&&main.HealthRows.Items.Count==0;i++)await Task.Delay(35);
                    Assert(main.HealthRows.Items.Count>0,"未生成环境诊断行");
                }
                if(page=="运行记录"){
                    string[] codes=["RENDER_COMPLETED","SOURCE_BIND","NATIVE_EDIT_CONFIRMED","ONLINE_WATCH_RECHECK","NATIVE_UPLOAD_STOP"];
                    var rows=Enumerable.Range(1,40).Select(n=>new EventRow(n,DateTimeOffset.UtcNow.AddMinutes(-n).ToString("O"),
                        codes[n%codes.Length],$"星港假期 · 第 {n} 集 · 已记录本次处理结果")).ToArray();
                    Assert(rows.All(r=>!EventLogPanel.Summarize(r).Contains("其他事件")&&!EventLogPanel.Summarize(r).Contains("连续")),"记录类型显示不准确");
                    main.LogPanel.Refresh(rows);
                    ((DataGrid)main.LogPanel.FindName("LogGrid")).SelectedIndex=0;
                }
                if(page=="素材盘点"){
                    await main.ScanAssetFolder(folders.Download);
                    main.OnlyIssues.IsChecked=true;
                    typeof(MainWindow).GetMethod("FilterAssets",Members)!.Invoke(main,[main.OnlyIssues,new RoutedEventArgs()]);
                    main.AssetRows.SelectAll();
                    var protectedName=main.AssetRows.Items.OfType<AssetPreview>().Single(x=>x.Name==sampleNames[0]);
                    Assert(protectedName.Protection!=""&&!main.AssetCopy.IsEnabled,"在追番名的文件应被保护");
                    main.AssetRows.SelectedItems.Remove(protectedName);
                    Assert(main.AssetRows.SelectedItems.Count==2&&main.AssetCopy.IsEnabled,"重复组遗漏保留项或副本");
                }
                if(page=="后台渲染"){
                    Assert(!main.RenderViewSelected.IsEnabled&&!main.RenderCancelSelected.IsEnabled&&
                        !main.RenderRetrySelected.IsEnabled&&!main.RenderPreflightSelected.IsEnabled,"未选中任务时可以操作");
                    foreach(var (state,error,cancel,retry,ready) in new[]{
                        ("queued","",true,false,false),("running","",true,false,false),("running","CANCEL_REQUESTED",false,false,false),
                        ("completed","",false,false,true),("cancelled","",false,true,false),("needs_review",job.Error,false,true,false)
                    }){
                        main.RenderRows.ItemsSource=new[]{job with{State=state,Error=error}};
                        main.RenderRows.SelectedIndex=0;
                        Assert(main.RenderViewSelected.IsEnabled&&main.RenderCancelSelected.IsEnabled==cancel&&
                            main.RenderRetrySelected.IsEnabled==retry&&main.RenderPreflightSelected.IsEnabled==ready,
                            $"渲染任务操作与状态不一致 {state} {error}");
                    }
                }
                await Series(main,name);
            }
            await Page("剪辑与投稿工具","media");
            Assert(!Enum.GetValues<AutoTailKind>().Any(k=>!AutoTailSettings.DefaultAvailable(k))||
                AutoTailOverview.Summary().Contains("默认素材缺失"),"默认尾段缺失却显示为可用");
            await Page("运行记录","log");
            await Page("环境与路径","health");
            await Page("素材盘点","assets");
            await Page("后台渲染","render");
            Visuals<Expander>(main).Single(x=>x.Name=="RenderSettings").IsExpanded=true;
            await Series(main,"settings");
            string longTitle=string.Concat(Enumerable.Repeat("星港假期与遥远彼方的旅人们·第二季",5));
            string longNote=string.Concat(Enumerable.Repeat("当前无法确认此季的本地原片与追踪目录是否对应，请检查文件名、季号和集号，稍后自动复查。",6));
            var health=new ShelfHealth(8,show,1,longTitle,"FSDM","原站 FSDM","来源线路 "+longTitle,
                "待复核","待复核",longNote,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,
                Enumerable.Range(1,80).ToArray(),[76,77,78,79,80],null,true);
            async Task Dialog(Window w,string name){
                async Task CaptureDialog(string label){
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    await Capture(w,label,(int)w.MinWidth,(int)w.MinHeight);
                    await Series(w,label);
                }
                try{
                    w.Owner=main;
                    Show(w);
                    if(name=="standalone-queue"){
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        var panel=Visuals<AutoQueuePanel>(w).Single();
                        var ranking=typeof(AutoQueuePanel).GetField("ranking",Members)!;
                        for(int i=0;i<100&&ranking.GetValue(panel)!=null;i++)await Task.Delay(35);
                        Assert(ranking.GetValue(panel)==null,"未完成隔离排片");
                    }
                    if(name=="remove-from-season"){
                        var buttons=Visuals<Button>(w).Where(b=>b.Content is string).ToArray();
                        Assert(buttons.Length==2&&buttons.Single(b=>b.IsDefault) is {IsCancel:true,Content:"取消"},
                            "合集移出确认的默认项应为取消");
                    }
                    if(w is MaterialAuditWindow audit)await audit.InitialCheck;
                    if(w is CreatorInventoryWindow inventory){
                        var active=typeof(CreatorInventoryWindow).GetField("active",Members)!;
                        for(int i=0;i<100&&active.GetValue(inventory)!=null;i++)await Task.Delay(35);
                        Assert(active.GetValue(inventory)==null,"成片检索超时");
                    }
                    if(w is HealthWindow or EditionWindow or DeliveryProofWindow or PlaybackCaptionWindow){
                        string field=w switch{DeliveryProofWindow=>"pending",PlaybackCaptionWindow=>"operation",_=>"busy"};
                        var active=w.GetType().GetField(field,Members)!;
                        bool Busy()=>active.GetValue(w) is true or CancellationTokenSource;
                        for(int i=0;i<180&&Busy();i++)await Task.Delay(25);
                        Assert(!Busy(),name+" 读取隔离数据超时");
                        if(w is HealthWindow){
                            w.GetType().GetField("report",Members)!.SetValue(w,new ShelfReport("stopped",0,[health]));
                            w.GetType().GetMethod("Filter",Members)!.Invoke(w,null);
                            var grid=Visuals<DataGrid>(w).Single();
                            Assert(grid.Items.Count==1,"观察日报缺少样本行");
                            grid.SelectedIndex=0;
                        }
                        if(w is DeliveryProofWindow)Assert(Visuals<DataGrid>(w).First().Items.Count==12,"交付核验缺少样本行");
                    }
                    await CaptureDialog(name);
                    if(name=="standalone-queue"){
                        var queue=Visuals<AutoQueuePanel>(w).Single();
                        var fixtures=Enumerable.Range(0,12).Select(i=>new CreatorQueueItem(i,"721",longTitle,12-i,
                            $"第 {12-i} 集 · 星港假期",$"星港假期-{12-i}.mp4","done","pending",false,false,false,false,null,true)).ToArray();
                        var selection=new CreatorPick(fixtures[0],"常规上传",9,new()){Choices=fixtures[..9],ParkedChoices=fixtures[9..]};
                        typeof(AutoQueuePanel).GetMethod("ShowFullPlan",Members)!.Invoke(queue,[new CreatorQueueIndex(fixtures),selection]);
                        typeof(AutoQueuePanel).GetMethod("ShowManualQueue",Members)!.Invoke(queue,[selection]);
                        foreach(var (tab,suffix,size) in new[]{("ShowUploadOrder","ready",9),("ShowRemovedOrder","removed",3),("ShowFullPlan","plan",12)}){
                            var link=Visuals<Button>(w).Single(b=>b.Name==tab);
                            Assert(link.IsVisible&&link.IsEnabled,"独立排片名单入口不可用 "+tab);
                            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,link));
                            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                            Assert(Visuals<DataGrid>(w).Single(g=>g.IsVisible).Items.Count==size,"独立排片各名单记录不符");
                            await CaptureDialog(name+"-"+suffix);
                        }
                    }
                    if(w is ChunkPanel){
                        var list=Visuals<ListBox>(w).Single();
                        list.ItemsSource=Enumerable.Range(1,4).Select(i=>new ChunkEntry(i,"","","D".PadLeft(64,'0'),1_532_614_228,0,
                            "待回收","已完成校验，暂有活动引用，等待下一轮复核。",0,Path.Combine(folders.Output,longTitle+".mp4"))).ToArray();
                        list.SelectedIndex=0;
                        await CaptureDialog("chunks-selected");
                    }
                    if(w is MaterialAuditWindow materials){
                        ((TextBlock)materials.FindName("Notice")).Text=longNote;
                        ((TextBox)materials.FindName("Evidence")).Text=longNote;
                        var button=(Button)materials.FindName("PauseButton");
                        Assert(button.IsEnabled,"素材对账应可打开关闭权限确认");
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                        ((TextBlock)materials.FindName("Question")).Text=$"《{longTitle}》";
                        await CaptureDialog("audit-confirmation");
                        var back=(Button)materials.FindName("Back");
                        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,back));
                        Assert(db.Shows().Single(s=>s.Id==show).Tracking,"取消确认后不应修改权限");
                    }
                    string? fieldName=w switch{
                        LocalPreviewWindow or ToolCheckWindow or PlaybackCaptionWindow or DeliveryProofWindow or EditionWindow=>"status",
                        RenderDetails=>"feedback",MediaFoldersWindow or InstallAuditWindow=>"notice",_=>null
                    };
                    if(fieldName!=null){
                        var control=w.GetType().GetField(fieldName,Members)!.GetValue(w);
                        if(w is MediaFoldersWindow)
                            foreach(var box in Visuals<TextBox>(w))box.Text=Path.Combine(folders.Download,longTitle);
                        if(control is TextBlock text)text.Text=longNote;
                        if(control is TextBox value)value.Text=longNote;
                        await CaptureDialog(name+"-notice");
                    }
                    if(w is AutoTailWindow){
                        foreach(var kind in new[]{AutoTailKind.First,AutoTailKind.Second}){
                            var tab=Visuals<Button>(w).Single(b=>b.Name=="AutoTail"+kind);
                            tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,tab));
                            await Series(w,name+"-"+kind);
                        }
                    }
                    if(w is ShortBatchWindow batch){
                        batch.Timeline.SelectedIndex=batch.Timeline.Items.Count-1;
                        Assert(batch.ConfirmTimeline.Visibility==Visibility.Visible,"切换长配方后缺少显式确认");
                        await Series(w,name+"-long");
                    }
                }finally{w.Close();}
            }
            await Dialog(new MediaFoldersWindow(db),"directories");
            await Dialog(new CreatorCutWindow(),"cut");
            await Dialog(new CreatorTitleWindow("721",entry.Chinese,2),"title");
            await Dialog(new CreatorInventoryWindow(folders.Output),"inventory");
            await Dialog(new AutoTailWindow(),"tails");
            await Dialog(new ShortBatchWindow(),"batch");
            await Dialog(new MaterialAuditWindow(show),"audit");
            await Dialog(new RenderDetails(job),"render-detail");
            await Dialog(new ToolCheckWindow(),"tools");
            await Dialog(new InstallAuditWindow(),"install");
            await Dialog(new LocalPreviewWindow(Path.Combine(folders.Output,longTitle+".mp4")),"preview");
            await Dialog(new HealthWindow(),"health-report");
            await Dialog(new HealthRepairWindow(health),"health-repair");
            int[] episodes=Enumerable.Range(1,12).ToArray();
            var stamp=DateTimeOffset.UtcNow.AddMinutes(-2);
            db.SetPermission(show,"download",true);
            var detail=new SiteDetail(show,entry.Chinese,1,"日本",2,"ok",episodes,[1,2],[],[],[]);
            db.RecordScan(new("FSDM","main",stamp,[1,2,3,4,5,6,7],[detail]),stamp);
            db.ConfirmDiscovery("FSDM",show,1,stamp);
            db.ImportSourcePage("FSDM",show,1,$$"""[{"title":"{{entry.Chinese}}","link":"https://fixture.invalid/watch/1"}]""");
            db.BindSource(db.SourceCandidates(show,1).Single(),true);
            var feed=db.ImportSourceEpisodes(db.SourceCandidates(show,1).Single(),
                $"<rss version='2.0'><channel><title>{entry.Chinese}</title>"+
                string.Join("",episodes.Select(n=>$"<item><title>第{n}话</title><enclosure type='video/mp4' url='https://fixture.invalid/{n}.mp4'/></item>"))+
                "</channel></rss>",true);
            Assert(feed.Status=="ok","隔离分集样本导入失败");
            await Dialog(new EditionWindow(show,1),"edition");
            await Dialog(new DeliveryProofWindow(show,1,episodes),"proof");
            await Dialog(new ChunkPanel(),"chunks");
            var hit=new SourceCandidate(show,1,"FSDM","原站 FSDM",longTitle,"fixture","精确",true);
            await Dialog(new PlaybackCaptionWindow([hit],entry.Id,show,1,null,true,x=>x,
                (_,_)=>Task.FromResult<PlaybackCaption[]>([new(longTitle,"未知","","未知",Enumerable.Range(1,28).ToArray()),
                    new("简中线路","简中","","简中",[1,2,3])]),
                (_,_,_,_)=>throw new InvalidOperationException("布局测试禁止写入线路")),"captions");
            await Dialog(new RenderDetails(job with{Error=longNote,Output=Path.Combine(folders.Output,longTitle+".mp4")}),"render-detail-long");
            await Dialog(AutoQueuePanel.StandaloneWindow(),"standalone-queue");
            var note="仅从本合集移出重复条目，保留视频稿件。\n"+
                string.Join("\n",episodes.Select(n=>$"第 {n} 集 · 《{longTitle}》"));
            await Dialog(ExistingOrderPanel.RemovalDialog(note,episodes.Length),"remove-from-season");
            async Task LoginLayout(Window host,CreatorWorkspace panel,string mode){
                T Read<T>(string key)=>(T)typeof(CreatorWorkspace).GetField(key,Members)!.GetValue(panel)!;
                var hint=Read<TextBlock>("loginHint");
                var status=Read<TextBlock>("status");
                var qr=Read<Image>("qr");
                hint.Text=status.Text="请在手机上打开哔哩哔哩扫一扫 · 此为本地布局演示";
                hint.Visibility=qr.Visibility=Visibility.Visible;
                qr.Source=CreatorWorkspace.RenderQr("Xuji-layout-fixture-only-no-login");
                qr.BringIntoView();
                if(host is CreatorLiveWindow)await Capture(host,"qr-"+mode,(int)host.MinWidth,(int)host.MinHeight);
                await Series(host,"qr-"+mode);
                qr.Source=null;qr.Visibility=Visibility.Collapsed;
                hint.Text=status.Text="二维码已过期，请重新申请。";
                await Series(host,"login-expired-"+mode);
            }
            var login=new CreatorLiveWindow();
            try{
                login.Owner=main;Show(login);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                await LoginLayout(login,(CreatorWorkspace)login.Content,"standalone");
            }finally{login.Close();}
            main.ShowCreator();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            await LoginLayout(main,(CreatorWorkspace)main.StudioHost.Content,"workspace");
        }finally{main.AllowSessionExit();main.Close();}
        Assert(db.Control().Intent=="stopped"&&!CreatorProfile.Exists&&db.Intakes().Count==0&&db.Submissions().Count==0&&
            db.RenderJobs().Count==0&&!db.NativePosts(99).Any(),"隔离测试触发任务");
        File.WriteAllLines(Path.Combine(output,"layout-issues.txt"),issues);
        if(issues.Count>0)throw new InvalidDataException(string.Join(Environment.NewLine,issues));
        Console.WriteLine("PASS 运行和账号隔离，按钮未横向越界，表格可见");
    }
}
