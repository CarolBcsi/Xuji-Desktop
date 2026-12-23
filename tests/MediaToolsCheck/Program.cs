using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

internal static class Program {
    static int passed;
    static void Check(bool result,string label){
        if(!result)throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {++passed} {label}");
    }
    static T Field<T>(object target,string name)=>(T)target.GetType()
        .GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(target)!;
    static async Task Capture(Window window,string name,int width,int height){
        window.Width=width;window.Height=height;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var body=(FrameworkElement)window.Content;body.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth+body.Margin.Left+body.Margin.Right),
            (int)Math.Ceiling(body.ActualHeight+body.Margin.Top+body.Margin.Bottom),96,96,PixelFormats.Pbgra32);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){
            var frame=new Rect(0,0,bitmap.PixelWidth,bitmap.PixelHeight);
            dc.DrawRectangle(window.Background,null,frame);
            dc.DrawRectangle(new VisualBrush(body){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=frame},null,frame);
        }
        bitmap.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"CutScreens"));
        using var file=File.Create(Path.Combine(folder.FullName,$"{name}-{width}.png"));
        png.Save(file);
    }
    [STAThread] static int Main(string[] args){
        var temp=new DirectoryInfo(Path.GetTempPath());
        if(temp.Root.FullName.Equals(@"C:\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("临时目录请使用非系统盘。");
        var root=Directory.CreateTempSubdirectory("Xuji-LocalMedia-");
        RuntimePaths.TestDirectory=root.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Startup+=async (_,_)=>{
            try{await Verify(args.Single(),root.FullName);app.Shutdown(0);}
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Refresh();
            if(string.Equals(root.Parent?.FullName,Path.TrimEndingDirectorySeparator(temp.FullName),StringComparison.OrdinalIgnoreCase)&&
               root.Name.StartsWith("Xuji-LocalMedia-",StringComparison.Ordinal)&&root.LinkTarget==null)
                root.Delete(true);
        }
    }
    static async Task Verify(string ff,string home){
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var ct=timeout.Token;
        using var db=new Store(RuntimePaths.Database);
        MediaFolders dirs=new(Path.Combine(home,"原片"),Path.Combine(home,"出片"));
        MediaLibraryPaths.Commit(MediaLibraryPaths.ReadForEdit(),dirs);
        string independent=Directory.CreateDirectory(Path.Combine(home,"手动批量")).FullName;
        async Task Video(string path,int duration){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await MediaEngine.Run(ff,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24",
                "-f","lavfi","-i","sine=frequency=333:sample_rate=48000","-t",duration.ToString(),
                ..NvencPipeline.Encode(24),"-c:a","aac","-ac","2",path],ct);
        }
        const string title="星港假期";
        var entry=new BangumiEntry(401,title,title,1,2026);
        db.SaveBangumiCalendar([entry]);
        string id=db.TrackBangumi(entry);
        db.UpsertLibraryShow(id,title,title,[],"721");
        db.ConfigureEncoder(ff);
        string source=MediaLibraryPaths.EpisodePath(dirs.Download,title,1);
        string output=MediaLibraryPaths.EpisodePath(dirs.Output,title,1);
        string tail=Path.Combine(home,"附加","尾段.mp4");
        await Video(source,4);await Video(tail,2);
        var missing=await db.AuditMaterials(id,ct);
        Check(missing.Lines.Any(x=>x.Path==source&&x.Manual&&!x.Added),"原片在库但未有回执只提示待核");
        var rendered=await LocalEpisodeRender.PrepareAsync(source,output,ff,tail,null,ct,()=>{});
        Check(rendered.Route==RenderRoute.Nvenc&&rendered.Media.Height==1080,"在独立出片目录 NVENC 验片");
        var found=CreatorInventory.ScanMedia(dirs.Output,ct).Single();
        Check(found is {Show:title,Collection:"721",Episode:1,CanChoose:true}&&found.Path==output,"根目录按番剧子目录找到可核验成片");
        Check(CreatorInventory.ScanMedia(Path.GetDirectoryName(output)!,ct).Single()==found,"直接选番剧目录与根目录一致");
        var audit=await db.AuditMaterials(id,ct);
        Check(audit.Lines.Count(x=>x.Status=="核验一致"&&x.Episode==1)==2,"素材对账按有效回执核对原片和成片");
        var plan=await db.PreviewShortBatch([source],tail,independent,"",ct);
        Check(plan.Lines.Single().Info is {Season:1,Episode:1,Series:title},"无季号规范原片根据唯一 Bangumi 关联预览");
        var key=(await db.QueueShortBatch(plan,true,ct)).Single();
        var offline=db.Shows().Single(Store.IsOfflineSample);
        Check(db.ShortBatchItem(key)?.Episode==1&&offline.Local!=title&&!offline.Upload,"离线任务与真实番剧隔离");
        Check(Store.IsOfflineSample(offline with{Local=title})&&!Store.IsOfflineSample(offline with{Id="XujiShort"+new string('0',48)}),
            "识别旧演练行，不误判同名或同前缀用户记录");
        Check(db.BangumiWatchlist(true).Single().Show==id&&db.ReadLiveEpisodes(0,null,ct).Shows.Single().Key==id,
            "演练行不进入当前 Bangumi 名单、精确关联与逐集进度");
        Check(CreatorInventory.ScanMedia(dirs.Output,ct).Single()==found,"排入离线任务后仍能精确解析原片");
        var owner=new Window{Width=750,Height=560,ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        owner.Show();
        try{
            T Open<T>(T w) where T:Window{
                w.Owner=owner;w.Opacity=0;w.ShowInTaskbar=false;w.ShowActivated=false;
                w.Width=w.MinWidth;w.Height=w.MinHeight;w.Show();w.UpdateLayout();return w;
            }
            var window=Open(new CreatorCutWindow(source));
            async Task Ready(){
                while(Field<CancellationTokenSource?>(window,"checking")!=null)await Task.Delay(30,ct);
            }
            void Click(string name){
                var button=Field<Button>(window,name);
                if(!button.IsEnabled)throw new InvalidOperationException("当前操作不可用 "+name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            await Ready();
            Check(Field<Button>(window,"use").Visibility==Visibility.Collapsed&&Field<TextBox>(window,"tool").Text==ff&&
                MediaToolDefaults.Folder(true)==dirs.Output,"独立精剪带入 FFmpeg 和出片目录，无空回填入口");
            var expected=Field<TextBlock>(window,"expected");
            var sourceText=Field<TextBlock>(window,"inputInfo");
            var cutStart=Field<TextBox>(window,"start");var cutEnd=Field<TextBox>(window,"end");
            Check(sourceText.Text.Contains("1920 × 1080")&&sourceText.Text.Contains("AAC")&&sourceText.Text.Contains("fps")&&
                expected.Text.Contains("00:00:04"),"自动核对选中原片画幅、音轨、帧率与时长");
            var cutSource=Field<TextBox>(window,"input");
            cutSource.Text=tail;
            Check(expected.Visibility==Visibility.Collapsed&&!Field<Button>(window,"run").IsEnabled,"更换素材立即隐藏旧时长和撤销出片条件");
            await Task.Delay(230,ct);cutSource.Text=source;await Ready();
            Check(expected.Text.Contains("00:00:04")&&Field<MediaCutInfo>(window,"sourceInfo").FileName==source,
                "连续改选不同视频后只接受最后一个原片结果");
            Click("inspect");Click("inspect");
            Check(expected.Visibility==Visibility.Collapsed&&Field<TextBlock>(window,"status").Text.Contains("取消读取"),
                "可取消媒体探测，旧结果不再回填");
            Click("inspect");await Ready();
            cutEnd.Text="01:60";
            Check(expected.Visibility==Visibility.Collapsed&&Field<TextBlock>(window,"status").Text.Contains("分:秒"),
                "拒绝秒位越界的时间码");
            cutStart.Text="00:00:00.5";cutEnd.Text="00:02.5";
            Check(expected.Text.Contains("00:00:02"),"起点和终点可输入小数时间码");
            Field<ComboBox>(window,"mode").SelectedIndex=1;
            Check(cutEnd.Text.StartsWith("1.5")&&expected.Text.Contains("00:00:02"),"切换去头尾模式保留同一时间区间");
            Field<TextBox>(window,"output").Text=Path.Combine(independent,"手动剪辑.mp4");
            Field<TextBox>(window,"tail").Text=tail;
            await Ready();
            Check(expected.Text.Contains("00:00:04")&&expected.Text.Contains("尾段"),"预计时长包含完整尾段");
            await Capture(window,"剪辑",880,805);
            await Capture(window,"剪辑",580,530);
            cutEnd.Text="00:03.6";
            Check(!Field<CheckBox>(window,"consent").IsEnabled&&expected.Visibility==Visibility.Collapsed,
                "去掉头尾后不剩正片则禁用确认");
            Click("resetRange");
            Check(cutStart.Text=="0"&&cutEnd.Text==""&&expected.Text.Contains("00:00:06"),"完整正片预设恢复区间且保留尾段");
            Field<ComboBox>(window,"mode").SelectedIndex=1;
            cutStart.Text="00:00:00.5";cutEnd.Text="00:01.5";
            Field<CheckBox>(window,"consent").IsChecked=true;
            Click("run");
            while(Field<Button>(window,"cancel").IsEnabled)await Task.Delay(60,ct);
            Check(Field<Button>(window,"folder").IsEnabled&&File.Exists(Field<TextBox>(window,"output").Text),
                "WPF 手动剪辑与拼接真实生成独立视频");
            Check(expected.Text.Contains("实际成片")&&expected.Text.Contains("00:00:04"),"实际出片为正片四秒去头尾两秒后追加两秒");
            await Capture(window,"完成",880,805);
            window.Close();
            var picker=Open(new CreatorCutWindow(source){ReturnToPicker=true});
            Check(Field<Button>(picker,"use").Visibility==Visibility.Visible,"仅带选片调用方时允许回传");
            picker.Close();
            var inventory=Open(new CreatorInventoryWindow());
            for(int i=0;i<80&&!Field<Button>(inventory,"browse").IsEnabled;i++)await Task.Delay(50,ct);
            var grid=Field<DataGrid>(inventory,"grid");
            grid.SelectedIndex=0;
            Check(grid.Items.Count==1&&Field<Button>(inventory,"choose").Visibility==Visibility.Collapsed&&
                Field<Button>(inventory,"open").IsEnabled&&Field<Button>(inventory,"path").IsEnabled,"独立成片检索可打开文件夹和复制路径，无空回填");
            inventory.Close();
            var media=new CreatorMediaPanel();
            var item=new CreatorQueueItem(1,"721",title,1,title,output,"done","pending",false,false,false,false,null,true,[]);
            bool verified=false;
            media.CandidateChanged+=_=>verified=media.Verified(item)!=null;
            await media.PrepareQueueItem(item);
            Check(verified,"排片核验后提交条件刷新");
            Field<Button>(media,"check").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100&&!verified;i++)await Task.Delay(30,ct);
            Check(verified,"手动重新核验后也刷新当前排片条件");
            media.Reset();
        }finally{owner.Close();}
        Check(db.NativePosts(99).Length==0&&db.Control().Intent=="stopped","全程隔离，未启动真实队列");
    }
}
