using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static T Get<T>(object owner,string name)=>(T)owner.GetType().GetField(name,Flags)!.GetValue(owner)!;
    static void Set(object owner,string name,object value)=>owner.GetType().GetField(name,Flags)!.SetValue(owner,value);
    static void Click(Button button){
        Require(button.IsEnabled&&button.IsVisible,"Inaccessible control: "+button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
    }
    static void Require(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void Check(bool ok,string label){Require(ok,label);Console.WriteLine("PASS "+label);}
    static IEnumerable<T> All<T>(DependencyObject parent) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
            var item=VisualTreeHelper.GetChild(parent,i);
            if(item is T next)yield return next;
            foreach(var child in All<T>(item))yield return child;
        }
    }
    static async Task Wait(Func<bool> finished,Func<string> error){
        var end=Stopwatch.StartNew();
        while(!finished()){
            if(end.Elapsed.TotalSeconds>9)throw new Exception(error());
            await Task.Delay(20);
        }
    }
    sealed class Never:HttpMessageHandler {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            Requests++;
            throw new Exception("No remote calls permitted");
        }
    }
    [STAThread] static int Main(string[] args){
        if(args.Length!=2)return 2;
        var root=Directory.CreateTempSubdirectory("Xuji-SingleSplitUi-");
        RuntimePaths.TestDirectory=root.CreateSubdirectory("data").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        app.Startup+=async(_,_)=>{
            try{await Exercise(root,Directory.CreateDirectory(args[0]).FullName,Path.GetFullPath(args[1]));app.Shutdown(0);}
            catch(Exception ex){Console.Error.WriteLine(ex);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            SqliteConnection.ClearAllPools();
            if(root.Parent!.FullName==Path.TrimEndingDirectorySeparator(Path.GetTempPath())&&root.Name.StartsWith("Xuji-SingleSplitUi-"))
                root.Delete(true);
        }
    }
    static async Task Exercise(DirectoryInfo root,string output,string ff){
        const long uid=9011;
        const string show="星港",key="90312";
        using var db=new Store(RuntimePaths.Database);
        Require(!CreatorProfile.Exists&&db.Control().Intent=="stopped","not isolated");
        db.ConfigureEncoder(ff);
        db.UpsertLibraryShow(key,show,show,[],"72");
        db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
        db.BindBangumi(key,100);
        foreach(string permission in new[]{"tracking","download"})db.SetPermission(key,permission,true);
        var folders=new MediaFolders(root.CreateSubdirectory("原片").FullName,root.CreateSubdirectory("成片").FullName);
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
        var file=MediaLibraryPaths.EpisodePath(folders.Download,show,4);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var start=new ProcessStartInfo(ff){UseShellExecute=false,CreateNoWindow=true};
        foreach(string arg in new[]{"-v","error","-f","lavfi","-i","testsrc2=size=1920x1080:rate=1","-f","lavfi","-i",
            "anullsrc=channel_layout=stereo:sample_rate=44100","-t","253","-c:v","libx264","-threads","2","-preset","ultrafast",
            "-crf","36","-c:a","aac","-movflags","+faststart",file})start.ArgumentList.Add(arg);
        using(var process=Process.Start(start)!){await process.WaitForExitAsync();Require(process.ExitCode==0,"fixture");}
        var hold=new NativeSeriesHold(uid,72,key,100,show,"测试整部停投",DateTimeOffset.UtcNow,1);
        _=db.NativeSeriesHolds(uid);
        using(var local=new SqliteConnection($"Data Source={RuntimePaths.Database};Pooling=False")){
            local.Open();
            using var write=local.CreateCommand();
            write.CommandText="INSERT INTO native_series_holds VALUES(9011,72,'90312',1,0,$record)";
            write.Parameters.AddWithValue("$record",JsonSerializer.Serialize(hold));
            write.ExecuteNonQuery();
        }
        var series=db.PostingHolds(uid).Single();
        var historical=new PostingHold(key,show,72,8,7008,"退回"){Subject=100,
            Review=new(uid,72,8,7008,"BV0000007008","第8话『星港』",2,false,NativeReview.Stop,"审核退回")};
        var combined=SingleEpisodeSplitPane.Options(series,[series,historical,historical with{Collection=73}],[0,4,4,8]);
        Check(combined is [{Episode:4,Returned:null},{Episode:8,Returned:{} row}]&&row==historical,
            "独立区分本地未投和有回执的单集，排除跨合集与重复项");
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(72,"全12集【星港】【简中字幕】周三更新",0,0,[],true)],1);
        Check(db.FreshSingleSplitEpisodes(uid,series,data,default) is [4],"仅列出目录已确认无稿的本地原片");
        using var noNetwork=new Never();
        using var account=new NativeCreator(noNetwork,noNetwork);
        typeof(NativeCreator).GetProperty("Account")!.SetValue(account,new NativeIdentity(uid,"本地测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(account,data);
        var panel=new CreatorWorkspace();
        var host=new Window{Content=panel,Width=690,Height=490,ShowInTaskbar=false,ShowActivated=false,
            Opacity=0,Left=-12000,Top=-12000,WindowStartupLocation=WindowStartupLocation.Manual,WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize};
        host.Show();
        Task Settle()=>host.Dispatcher.InvokeAsync(()=>host.UpdateLayout(),DispatcherPriority.ApplicationIdle).Task;
        try{
            await Settle();
            var oldReceiptPicker=new SingleEpisodeSplitPane(show,combined,(choice,_)=>{
                Require(choice.Returned==historical&&choice.Episode==8,"wrong receipt");
                return Task.FromResult(("模拟已核对原稿。","known"));
            });
            host.Content=oldReceiptPicker;
            await Settle();
            var oldDecision=oldReceiptPicker.Choose(CancellationToken.None);
            Get<ComboBox>(oldReceiptPicker,"episodes").SelectedIndex=1;
            Click(Get<Button>(oldReceiptPicker,"check"));
            Click(Get<Button>(oldReceiptPicker,"save"));
            Check(await oldDecision is {Choice:{Episode:8,Returned:{} review},Version:"known"}&&review==historical,
                "选择已退回的集传递原稿回执，不能落到无稿入口");
            host.Content=panel;
            await Settle();
            Set(panel,"client",account);
            Set(panel,"displayUid",uid);
            Set(panel,"displayDirectory",data);
            Get<TextBlock>(panel,"account").Text="模拟账号";
            await Get<AutoQueuePanel>(panel,"queue").UseDirectory(data,uid);
            Get<TabControl>(panel,"tabs").SelectedIndex=5;
            typeof(CreatorWorkspace).GetMethod("SetPostingHolds",Flags)!.Invoke(panel,[uid,new[]{series}]);
            panel.OpenPostingHolds();
            var table=Get<DataGrid>(panel,"holdTable");
            var choose=Get<Button>(panel,"chooseSingleHold");
            var status=Get<TextBlock>(panel,"status");
            var holdMessage=Get<TextBlock>(panel,"holdMessage");
            status.Text="本地验收 · 已读取模拟目录";
            string Error()=>status.Text+" / "+holdMessage.Text;
            async Task Capture(string name){
                await Settle();
                int w=(int)panel.ActualWidth,h=(int)panel.ActualHeight;
                var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                bmp.Render(panel);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using var target=File.Create(Path.Combine(output,name+".png"));png.Save(target);
            }
            async Task<SingleEpisodeSplitPane> Open(){
                table.SelectedIndex=0;await Settle();
                Require(choose.IsVisible&&choose.IsEnabled&&choose.Content as string=="只投指定集",Error());
                Click(choose);
                SingleEpisodeSplitPane? picker=null;
                await Wait(()=>(picker=All<SingleEpisodeSplitPane>(panel).SingleOrDefault())!=null,Error);
                await Settle();
                return picker!;
            }
            table.SelectedIndex=0;await Settle();await Capture("01-entry");
            var first=await Open();
            Check(Get<ComboBox>(first,"episodes").SelectedIndex<0&&!Get<Button>(first,"check").IsEnabled&&
                !Get<Button>(panel,"resumeHold").IsVisible,"整部行可进指定单集，默认不选集，不显示整部恢复");
            await Capture("02-select");
            Click(Get<Button>(first,"back"));
            await Wait(()=>!Get<bool>(panel,"holdBusy"),Error);
            Check(db.PostingHolds(uid).Contains(series)&&db.FreshSplitRows(uid).Length==0,"取消保持停投，不写入任何单集授权");
            var view=await Open();
            var choice=Get<ComboBox>(view,"episodes");
            choice.SelectedIndex=0;
            var editor=Get<EpisodeSplitEditor>(view,"recipe");
            Get<TextBox>(editor,"minutes").Text="0";
            Check(!Get<Button>(view,"check").IsEnabled,"无效分段长度不能进入确认");
            Get<TextBox>(editor,"minutes").Text="2";
            Get<TextBox>(editor,"seconds").Text="0";
            Get<TextBox>(editor,"jitter").Text="5";
            Get<ComboBox>(editor,"tail").SelectedIndex=3;
            editor.SetEndings([new(2,AutoTailKind.First)]);
            Check(editor.TryRead(out var recipe,out _)&&recipe is {TargetSeconds:120,JitterSeconds:5,NoTail:true,PartTails:[{Number:2,Tail:AutoTailKind.First}]},
                "每段 120 秒 ±5 秒，默认不拼接，第 2 P 单独设置第一档");
            Click(Get<Button>(view,"check"));
            var save=Get<Button>(view,"save");
            await Wait(()=>save.IsVisible,()=>Get<TextBlock>(view,"note").Text);
            Click(Get<Button>(view,"change"));
            Check(!save.IsVisible&&choice.IsEnabled&&editor.IsEnabled&&db.FreshSplitRows(uid).Length==0,
                "返回调整撤销旧确认，尚未解除任何停投");
            Click(Get<Button>(view,"check"));
            await Wait(()=>save.IsVisible,()=>Get<TextBlock>(view,"note").Text);
            Check(save.Content as string=="确认仅投第 4 集"&&Get<TextBlock>(view,"note").Text.Contains("只试投一次")&&
                !editor.IsEnabled&&!choice.IsEnabled&&db.FreshSplitRows(uid).Length==0,
                "核实后只允许确认指定集，待确认时未写库且配方不可悄悄更改");
            foreach(var (w,h) in new[]{(690,490),(1000,660),(1440,850),(1500,920)}){
                host.Width=w;host.Height=h;await Settle();
                await Capture($"03-confirm-{w}x{h}");
                Check(save.ActualWidth>100&&save.ActualHeight>21&&All<ScrollViewer>(view).All(s=>s.ScrollableWidth<1),
                    $"{w}×{h} 单集确认可见且无横向溢出");
            }
            Click(save);
            await Wait(()=>!Get<bool>(panel,"holdBusy"),Error);
            Require(db.FreshSplitRows(uid) is [{Raw.Episode:4}],Error());
            Check(db.FreshSplitRows(uid).Single().Recipe==recipe,"再次读库保留 120 秒、浮动、默认不拼接和逐 P 覆盖");
            Check(db.PostingHolds(uid).Contains(series)&&!db.Shows().Single().Upload&&db.Control().Intent=="stopped"&&
                db.NativePosts(uid).Count()==0&&noNetwork.Requests==0,"实际保存仅第 4 集，整部仍停投，未触发上传或平台网络");
            await Capture("04-saved");
            var pages=Get<TabControl>(panel,"tabs");
            pages.SelectedIndex=3;
            await Settle();
            All<TabControl>(panel).Single(x=>x.Name=="RepairViews").SelectedIndex=2;
            await Settle();
            var cleanup=All<Button>(panel).Single(x=>x.Name=="ChangeReplacementCleanup");
            Check(cleanup.IsVisible&&!cleanup.IsEnabled,"停止态显示原稿清理记录，未运行时不能授权");
            foreach(var (w,h) in new[]{(690,490),(1000,660),(1440,850),(1500,920)}){
                host.Width=w;host.Height=h;await Settle();
                await Capture($"05-replacement-{w}x{h}");
                var pairs=All<DataGrid>(panel).Single(x=>x.Name=="ReplacementPairs");
                Check(pairs.ActualWidth>520&&pairs.ActualHeight>125&&cleanup.ActualWidth>102&&cleanup.ActualHeight>21,
                    $"{w}×{h} 原稿、新稿和状态列表可用");
            }
            Set(panel,"splitRendering","星港 第4集 · 核验第 1 P");
            var stages=panel.CaptureWorkflowRuntime().Stages;
            Check(stages.Any(x=>x.Stage=="upload"&&x.State=="preparingParts")&&
                stages.Any(x=>x.Stage=="render"&&x.Message.Contains("第 1 P")),"没有其他出片任务时，分 P 状态可单独读取");
            Set(panel,"splitRendering","");
            Check(noNetwork.Requests==0,"原稿清理查看不触发平台写入");
        }finally{host.Close();}
    }
}
