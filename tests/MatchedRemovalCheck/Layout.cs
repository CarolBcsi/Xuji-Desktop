using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;
using Xuji.Desktop;

static class Layout {
    static IEnumerable<DependencyObject> Children(DependencyObject element){
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++){
            var child=VisualTreeHelper.GetChild(element,i);
            yield return child;
            foreach(var x in Children(child))yield return x;
        }
    }

    internal static void Run(){
        Exception? failure=null;
        var thread=new Thread(()=>{
            var id="XujiManagerLayout-"+Guid.NewGuid().ToString("N");
            var folder=Directory.CreateDirectory(Path.Combine(@"E:\",id));
            RuntimePaths.TestDirectory=folder.FullName;
            try{
                using var db=new Store(RuntimePaths.Database);
                if(CreatorProfile.Exists||db.Shows().Count!=0)throw new InvalidOperationException("需要全新离线环境");
                var pane=new CreatorWorkspace();
                try{
                    foreach(var size in new[]{new Size(880,610),new Size(760,560),new Size(1250,830)}){
                        pane.Measure(size);pane.Arrange(new Rect(size));pane.UpdateLayout();
                        var login=Children(pane).OfType<Button>().Single(b=>(string?)b.Content=="查看我的稿件");
                        var row=(WrapPanel)VisualTreeHelper.GetParent(login);
                        foreach(UIElement child in row.Children)child.Visibility=Visibility.Visible;
                        pane.Measure(size);pane.Arrange(new Rect(size));pane.UpdateLayout();
                        var origin=login.TranslatePoint(new Point(),pane);
                        var bounds=new Rect(origin,login.RenderSize);
                        if(login.ActualWidth<65||login.ActualHeight<15||!new Rect(size).Contains(bounds)||
                            row.Children.OfType<FrameworkElement>().Any(x=>x!=login&&bounds.IntersectsWith(
                                new Rect(x.TranslatePoint(new Point(),pane),x.RenderSize))))
                            throw new InvalidOperationException($"原生稿件入口尺寸异常或重叠 {size} · {bounds}");
                        Console.WriteLine($"PASS 未联网 WPF 稿件管理入口可见、无重叠 {size.Width}×{size.Height}");
                    }
                }finally{pane.EndSession();}
            }catch(Exception e){failure=e;}
            finally{
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                RuntimePaths.TestDirectory=null;
                if(folder.Parent?.FullName==@"E:\"&&folder.Name==id&&!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    folder.Delete(true);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if(failure!=null)throw new InvalidOperationException("离线布局测试失败",failure);
    }
}
