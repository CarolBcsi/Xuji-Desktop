using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

internal static class Program {
    static IEnumerable<DependencyObject> Tree(DependencyObject item){
        yield return item;
        foreach(var obj in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>())
            foreach(var nested in Tree(obj))yield return nested;
    }
    static T Find<T>(DependencyObject root,string name)where T:FrameworkElement=>
        Tree(root).OfType<T>().Single(c=>c.Name==name);
    static void Verify(bool ok,string message){
        if(!ok)throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static void Capture(MediaFoldersWindow win,string name,int width,int height){
        var ui=(FrameworkElement)win.Content;
        var size=new Size(width,height);
        ui.Measure(size);ui.Arrange(new Rect(size));ui.UpdateLayout();
        var draw=new DrawingVisual();
        using(var dc=draw.RenderOpen()){
            dc.DrawRectangle(win.Background,null,new Rect(size));
            dc.DrawRectangle(new VisualBrush(ui),null,new Rect(new Point(ui.Margin.Left,ui.Margin.Top),ui.RenderSize));
        }
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bmp.Render(draw);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var file=File.Create(Path.Combine(AppContext.BaseDirectory,name+".png"));
        png.Save(file);
        Verify(Find<TextBox>(win,"OutputFolder").ActualWidth>280&&Find<Button>(win,"SaveMediaFolders").ActualWidth>=75,"布局 "+width);
    }
    [STAThread] static void Main(){
        string root=Path.Combine(@"E:\","Xuji-folder-ui-"+Guid.NewGuid().ToString("N"));
        if(!root.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new Exception("测试须在 E 盘运行");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"store")).FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try{
            using var db=new Store(RuntimePaths.Database);
            var defaults=MediaLibraryPaths.Read();
            Verify(defaults==new MediaFolders(Path.Combine(RuntimePaths.TestDirectory,"下载"),Path.Combine(RuntimePaths.TestDirectory,"出片")),"隔离默认路径");
            var entry=Find<Button>(new SourceWorkspace(),"SourceMediaFolders");
            Verify(entry.IsEnabled&&entry.Content?.ToString()=="下载与出片目录…","未挂载来源页入口");
            var win=new MediaFoldersWindow(db);
            var stale=new MediaFoldersWindow(db);
            TextBox Input(string key)=>Find<TextBox>(win,key+"Folder");
            Button Action(string name)=>Find<Button>(win,name);
            void Click(string name){
                var button=Action(name);
                if(!button.IsEnabled)throw new Exception("disabled "+name);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void Fill(MediaFolders value){
                Input("Download").Text=value.Download;
                Input("Output").Text=value.Output;
            }
            MediaFolders Values()=>new(Input("Download").Text,Input("Output").Text);
            string Message()=>Find<TextBlock>(win,"FolderNotice").Text;
            var chosen=new MediaFolders(Path.Combine(root,"原片 样例"),Path.Combine(root,"成片 样例"));
            Verify(Values()==defaults&&Action("BrowseDownload").IsEnabled&&Action("BrowseOutput").IsEnabled&&!Action("SaveMediaFolders").IsEnabled,"双目录回显、选择按钮和未改动状态");
            Capture(win,"defaults",660,350);
            Fill(chosen);
            Click("CancelMediaFolders");
            Verify(MediaLibraryPaths.Read()==defaults&&!Directory.Exists(chosen.Download),"取消不保存");
            win=new MediaFoldersWindow(db);
            foreach(var bad in new[]{chosen.Download,Path.Combine(chosen.Download,"内部"),@"C:\XujiForbidden-"+Guid.NewGuid().ToString("N")}){
                Fill(chosen with{Output=bad});
                Click("SaveMediaFolders");
                Verify(!win.Saved&&Message().Length>0&&MediaLibraryPaths.Read()==defaults,"拒绝同目录、嵌套或 C 盘，提示错误");
            }
            Capture(win,"invalid",470,320);
            Fill(chosen);
            Click("SaveMediaFolders");
            Verify(win.Saved&&MediaLibraryPaths.Read()==chosen&&Directory.Exists(chosen.Download)&&Directory.Exists(chosen.Output),"输入新路径并保存、创建两目录 "+Message());
            var work=Path.Combine(chosen.Output,".序集工作区");
            Verify(WebViewPlayResolver.Profile==Path.Combine(work,"webview")&&
                MediaLibraryPaths.TrialsOnMediaDisk==Path.Combine(work,"验收","SeasonTrials"),"播放缓存与验收资料跟随出片目录");
            var frames=MediaLibraryPaths.FrameWorkspace();
            Verify(frames.Parent?.FullName==Path.Combine(work,"封面")&&frames.Exists,"封面临时帧留在出片盘");
            frames.Delete(false);
            win=stale;
            Fill(chosen with{Output=Path.Combine(root,"过期")});
            Click("SaveMediaFolders");
            Verify(!win.Saved&&Message().Length>0&&MediaLibraryPaths.Read()==chosen,"并发修改不覆盖");
            win.Close();
            win=new MediaFoldersWindow(db);
            Verify(Values()==chosen,"重开回读");
            db.StartDrill();
            Fill(chosen with{Output=Path.Combine(root,"运行")});
            Click("SaveMediaFolders");
            Verify(!win.Saved&&Message().Length>0&&MediaLibraryPaths.Read()==chosen,"打开后队列启动，保存被拒");
            win.Close();
            win=new MediaFoldersWindow(db);
            Verify(Values()==chosen&&Input("Download").IsReadOnly&&Input("Output").IsReadOnly&&!Action("BrowseOutput").IsEnabled&&
                !Action("SaveMediaFolders").IsEnabled&&Message().Contains("全部停止"),"运行中只读且给出停机指引");
            Capture(win,"readonly",660,350);
            win.Close();
            db.Stop();
            // Emulate an old, unusable value in the isolated test configuration.
            var unavailable=chosen with{Output=@"C:\旧位置"};
            File.WriteAllText(Path.Combine(RuntimePaths.Data,"media-folders.json"),
                System.Text.Json.JsonSerializer.Serialize(unavailable));
            win=new MediaFoldersWindow(db);
            Verify(Values()==unavailable,"旧设置不可用时可打开编辑");
            Fill(chosen);
            Click("SaveMediaFolders");
            Verify(win.Saved&&MediaLibraryPaths.Read()==chosen,"重新指定可用目录");
        }finally{
            app.Shutdown();
            SqliteConnection.ClearAllPools();
            Directory.Delete(root,true);
        }
    }
}
