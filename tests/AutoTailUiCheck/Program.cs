using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    static int checks;
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {++checks} {message}");
    }
    static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T item)yield return item;
            foreach(var nested in Children<T>(child))yield return nested;
        }
    }
    [STAThread]
    static int Main(string[] args){
        try{Run(args);return 0;}
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    static void Run(string[] args){
        if(args.Length!=1||!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请指定 FFmpeg 并将 TEMP 设置到 E 盘的测试目录。");
        string root=Directory.CreateTempSubdirectory("Xuji-Tails-").FullName;
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        RuntimePaths.TestDirectory=Folder("资料");
        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",Folder("app")+Path.DirectorySeparatorChar);
        using var db=new Store(RuntimePaths.Database);
        Check(RuntimePaths.Database.StartsWith(root)&&!CreatorProfile.Exists,"仅使用隔离测试库");
        db.ConfigureEncoder(args[0]);
        MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),new(Folder("原片"),Folder("成片")));
        string[] paths=Enumerable.Range(1,16).Select(i=>Path.Combine(Folder("拼接素材"),$"片尾 {i:00}.mp4")).ToArray();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        MediaEngine.Run(args[0],["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=teal:s=640x360:r=24",
            "-f","lavfi","-i","anullsrc=cl=stereo:r=48000","-t","0.5","-c:v","libx264","-threads","1",
            "-preset","ultrafast","-c:a","aac",paths[0]],timeout.Token).GetAwaiter().GetResult();
        foreach(string path in paths.Skip(1))File.Copy(paths[0],path);
        File.Copy(paths[0],Path.Combine(root,"审核.mp4"));
        File.Copy(paths[0],Path.Combine(root,"新长审核.mp4"));
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        AutoTailWindow Open(){
            var window=new AutoTailWindow{Opacity=0,ShowActivated=false,ShowInTaskbar=false};
            window.Show();window.UpdateLayout();return window;
        }
        var win=Open();
        void Settle(){
            win.UpdateLayout();win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));win.UpdateLayout();
        }
        T Find<T>(string id) where T:FrameworkElement=>Children<T>(win).Single(x=>x.Name=="AutoTail"+id);
        Button Btn(string id)=>Find<Button>(id);
        DataGrid Table()=>Find<DataGrid>("Files");
        string Status()=>Find<TextBlock>("Status").Text;
        void Click(string id,bool wait=true){
            var button=Btn(id);
            if(!button.IsEnabled)throw new InvalidOperationException($"禁用 {id}。{Status()}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));if(wait)Settle();
        }
        void Finish(){
            var until=DateTime.UtcNow.AddSeconds(25);
            while((string)Btn("Close").Content=="取消保存"){
                if(DateTime.UtcNow>until)throw new TimeoutException(Status());
                Thread.Sleep(10);Settle();
            }
            Console.WriteLine(Status());Settle();
        }
        void Capture(string page,int width,int height){
            win.Width=width;win.Height=height;Settle();
            var board=(FrameworkElement)win.Content;
            var surface=new RenderTargetBitmap((int)board.ActualWidth,(int)board.ActualHeight,96,96,PixelFormats.Pbgra32);
            surface.Render(board);
            var image=new PngBitmapEncoder();image.Frames.Add(BitmapFrame.Create(surface));
            using var file=File.Create(Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"SourceUiCheck")).FullName,page+"-"+width+".png"));
            image.Save(file);
            Check(Table().ActualHeight>=115&&Btn("Save").ActualWidth>60&&Btn("Default").ActualWidth>70,"窗口控件可见 "+width);
        }
        Settle();
        Check(Table().Items.Count==0&&!Btn("Save").IsEnabled&&Find<TextBlock>("Info").Text.Contains("未找到"),"空配置显示默认素材缺失");
        win.AddFiles([paths[0],Path.Combine(root,"缺失.mp4")]);
        Check(Table().Items.Count==0&&Status().Contains("未添加"),"多选中存在缺失文件时整批不加入");
        win.AddFiles(Enumerable.Repeat(paths[0],AutoTailSettings.MaxSegments+1).ToArray());
        Check(Table().Items.Count==0&&Status().Contains("还可添加"),"超过每版上限时整批拒绝");
        win.AcceptDrop(new DataObject(DataFormats.FileDrop,paths));Settle();
        Check(Table().Items.Count==16&&Table().SelectedItems.Count==16,"读取一次拖入的 16 段，自动选中新增部分");
        Table().UnselectAll();
        foreach(int i in new[]{1,2,4})Table().SelectedItems.Add(Table().Items[i]);
        Click("Up");Click("Bottom");Click("Top");Click("Down");
        var expected=new[]{paths[0],paths[1],paths[2],paths[4],paths[3]}.Concat(paths[5..]).ToArray();
        Capture("tail",1040,830);Capture("tail",720,520);
        Click("First");win.AddFiles([paths[7],paths[7],paths[8]]);
        Click("Second");win.AddFiles([paths[11],paths[12]]);Click("Remove");
        Check(!Btn("Save").IsEnabled&&Status().Contains("清空"),"最后一段移除后要求显式恢复默认或添加");
        Click("Default");Check(Btn("Save").IsEnabled,"恢复本阶段默认不丢失其他草稿");
        win.AddFiles([paths[11],paths[12]]);
        Click("Save",false);Click("Close",false);Finish();
        Check(AutoTailSettings.Read().Quick.Length==0&&Btn("Save").IsEnabled,"取消保存不写配置且保留编辑");
        Click("Save");Finish();
        var saved=AutoTailSettings.Read();
        Check(saved.Quick.SequenceEqual(expected),"连续及非连续多选上移、置底、置顶、下移保持相对顺序");
        Check(saved.First.SequenceEqual(new[]{paths[7],paths[7],paths[8]})&&saved.Second.SequenceEqual(paths[11..13]),"三方案独立，允许重复同一文件");
        Check(AutomaticTail.Available()&&!Btn("Save").IsEnabled&&AutoTailOverview.Summary().Contains("16 段"),"编辑器与自动下载就绪和主界面摘要一致");
        win.Close();File.Move(paths[3],paths[3]+".moved");
        win=Open();Settle();
        Check(!AutomaticTail.Available()&&Table().Items.Count==16&&Find<TextBlock>("Info").Text.Contains("第 5 段"),"重开列明缺失段，保留方案，暂停自动快速版");
        Capture("tail-missing",920,625);
        Table().SelectedItem=Table().Items[4];Click("Remove");Click("Save");Finish();
        Check(AutomaticTail.Available()&&AutoTailSettings.Read().Quick.Length==15,"移除丢失项并核验保存后恢复就绪");
        Click("First");Click("Default");Click("Save");Finish();
        var final=AutoTailSettings.Read();
        Check(final.First.Length==0&&final.Quick.Length==15&&final.Second.SequenceEqual(paths[11..13]),"恢复单版默认，其他两版顺序不变");
        var invalid=Path.Combine(root,"伪视频.mp4");File.WriteAllText(invalid,"not a video");
        win.AddFiles([invalid]);Click("Save");Finish();
        Check(Status().Contains("未保存")&&AutoTailSettings.Read().Version==final.Version,"无效媒体保存失败，旧版本不变");
        Click("Default");
        win.AddFiles([paths[6]]);
        var newer=AutoTailSettings.SaveAsync(final,final with{Second=[]}).GetAwaiter().GetResult();
        Click("Save");Finish();
        Check(Status().Contains("其他窗口")&&AutoTailSettings.Read().Version==newer.Version,"不同窗口的草稿冲突时不覆盖较新配置");
        Click("Default");win.Close();
        Console.WriteLine($"PASS AutoTailUiCheck {checks}");
    }
}
