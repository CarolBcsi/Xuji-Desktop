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
    static T Read<T>(object o,string field)=>(T)o.GetType().GetField(field,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(o)!;
    static void Check(bool ok,string name){
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
    static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject{
        if(root is T element)yield return element;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Children<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static bool Exercise(Window dialog,Action action){
        Exception? error=null;
        dialog.Opacity=0;dialog.ShowActivated=false;dialog.ShowInTaskbar=false;
        dialog.ContentRendered+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
            try{action();}
            catch(Exception e){error=e;}
            finally{if(dialog.IsVisible)dialog.Close();}
        }));
        var result=dialog.ShowDialog();
        if(error!=null)throw error;
        return result==true;
    }
    [STAThread]
    static void Main(string[] args){
        var root=Directory.CreateTempSubdirectory("Xuji-JapanSeason-").FullName;
        RuntimePaths.TestDirectory=root;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        void Capture(Window window,string name){
            if(args is not ["--capture"])return;
            window.UpdateLayout();
            var content=(FrameworkElement)window.Content;
            var margin=content.Margin;
            var image=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth+margin.Left+margin.Right),
                (int)Math.Ceiling(content.ActualHeight+margin.Top+margin.Bottom),96,96,PixelFormats.Pbgra32);
            var bg=new DrawingVisual();
            using(var dc=bg.RenderOpen())dc.DrawRectangle(window.Background,null,new Rect(0,0,image.Width,image.Height));
            image.Render(bg);image.Render(content);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var output=File.Create(Path.Combine(root,name+".png"));
            encoder.Save(output);Console.WriteLine(output.Name);
        }
        using var db=new Store(RuntimePaths.Database);
        var now=JapanSeason.Quarter(DateTimeOffset.UtcNow);
        string date=$"{now.Year}-{now.Quarter*3-2:00}-01";
        JapanSeasonCandidate Make(int id,string title,string format,JapanOrigin origin=JapanOrigin.Japan)=>
            new(new(id,"",title,3,now.Year),format.StartsWith("动画")?2:6,date,format,origin==JapanOrigin.Japan?"日本":"未知","测试依据",origin);
        var existing=Make(88,"已关联番剧","动画 · TV",JapanOrigin.Other);
        db.SaveBangumiCalendar([existing.Entry]);
        string old=db.TrackBangumi(existing.Entry);
        db.SetPermission(old,"download",true);db.SetPermission(old,"upload",true);
        var pristine=db.Shows().Single();
        JapanSeasonCandidate[] data=[Make(91,"短篇","动画 · TV"),Make(92,"动画电影","动画 · 剧场版"),
            Make(93,"特摄电影","特摄 · 电影"),Make(94,"不确定","动画 · WEB",JapanOrigin.Unknown),existing,
            Make(95,"海外作品","动画 · TV",JapanOrigin.Other)];
        try{
            foreach(var panel in new UserControl[]{new BangumiPanel(),new BangumiWatchPanel()}){
                var window=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=980,Height=720,Content=panel};
                window.Show();window.UpdateLayout();
                Check(Children<Button>(window).Any(x=>x.Name is "BgmJapanSeason" or "WatchJapanSeason"&&x.IsVisible),panel.GetType().Name+" 入口");
                Check(Children<Button>(window).Any(x=>x.Name is "BgmSubjectSearch" or "WatchSubjectSearch"&&x.IsVisible&&
                    x.Content.ToString()!.Contains("备选追踪")),panel.GetType().Name+" 备选追踪入口");
                window.Close();
            }
            int calls=0;
            var dialog=new JapanSeasonWindow((y,q,progress,ct)=>{
                Check(y==now.Year&&q==now.Quarter,"北京时间当季");
                calls++;return Task.FromResult(data);
            }){Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=900,Height=620};
            var result=Exercise(dialog,()=>{
                var grid=Read<DataGrid>(dialog,"list");
                var location=Read<ComboBox>(dialog,"origin");
                var filter=Read<ComboBox>(dialog,"format");
                var search=Read<TextBox>(dialog,"search");
                var track=Read<Button>(dialog,"track");
                Check(grid.Items.Count==3&&!track.IsEnabled&&calls==1,"默认日本名单，无预选");
                Check(Children<Button>(dialog).Any(x=>x.Name=="SeasonManualSearch"&&x.IsEnabled&&x.IsVisible),"当季中的备选追踪入口");
                location.SelectedIndex=1;grid.SelectAll();
                Check(grid.Items.Count==1&&track.IsEnabled&&track.Content.ToString()!.StartsWith("手动"),"产地待核可手动添加");
                location.SelectedIndex=2;grid.SelectedItem=existing;
                Check(grid.Items.Count==2&&!track.IsEnabled&&db.Shows().Single()==pristine,"非日本保留旧名单");
                location.SelectedIndex=0;filter.SelectedIndex=4;
                Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[2]),"特摄分组");
                filter.SelectedIndex=2;
                Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[1]),"剧场版分组");
                filter.SelectedIndex=0;search.Text="#92";
                Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[1]),"编号搜索");
                search.Text="https://bangumi.tv/subject/92?from=share";
                Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[1]),"条目网址搜索");
                search.Text="电影";grid.SelectAll();
                Check(grid.SelectedItems.Count==2&&track.IsEnabled,"按名称多选");
                track.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(dialog.IsVisible)throw new Exception(Read<TextBlock>(dialog,"status").Text);
            });
            Check(result==true&&db.Shows().Count==3&&db.Shows().Single(x=>x.Id==old)==pristine,"保存并保留原有名单与权限");
            Check(db.Shows().Where(x=>x.Id!=old).All(x=>x.Tracking&&!x.Download&&!x.Upload&&db.BangumiFor(x.Id) is 92 or 93)&&
                db.Control().Intent=="stopped"&&db.Jobs().Count==0,"只开追踪，下载和投稿保持关闭，零任务");
            foreach(var candidate in new[]{data[1],data[3],existing,data[0] with{Date="1900-01-01"}}){
                try{db.TrackJapanSeason(candidate,now.Year,now.Quarter);throw new Exception("unexpected add");}
                catch(InvalidOperationException){}
            }
            db.StartDrill();
            try{db.TrackJapanSeason(data[0],now.Year,now.Quarter);throw new Exception("running");}
            catch(InvalidOperationException){}
            finally{db.Stop();}
            Check(db.Shows().Count==3&&db.BangumiEntries().Length==3,"严格季度路径仍阻断重复、未知、非日、跨季及运行中新增");
            foreach(var (index,subject) in new[]{(1,94),(2,95)}){
                var manual=new JapanSeasonWindow((_,_,_,_)=>Task.FromResult(data)){Width=680,Height=555};
                var added=Exercise(manual,()=>{
                    Read<ComboBox>(manual,"origin").SelectedIndex=index;
                    var grid=Read<DataGrid>(manual,"list");
                    grid.SelectAll();manual.UpdateLayout();
                    Check(Children<ScrollViewer>(grid).First().ScrollableWidth<1&&grid.Columns.Take(6).All(c=>c.Visibility==Visibility.Visible)&&
                        Read<TextBlock>(manual,"detail").Text.Contains("测试依据"),"小窗显示产地、编号和所选依据");
                    var track=Read<Button>(manual,"track");
                    Check(track.IsEnabled&&track.Content.ToString()!.Contains("1 部"),"手选跳过已绑定 #"+subject);
                    if(subject==95)Capture(manual,"manual");
                    track.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Check(added&&manual.SavedId==subject&&db.BangumiFor(manual.SavedShow!)==subject,"保存备选追踪 #"+subject);
            }
            var other=Make(96,"未知日期作品","动画",JapanOrigin.Other) with{Entry=new(96,"","未知日期作品",0,0),Date=""};
            int lookups=0;
            var direct=new SubjectSearchWindow("https://chii.in/subject/96?from=test",null,(text,_,q,page,_)=>{
                if(JapanSeason.TrySubjectId(text,out var id)&&id==96&&q==0&&page==0)lookups++;
                return Task.FromResult(new SubjectPage([new(other.Entry,"未定"){Candidate=other,Format=other.Format}],1,0));
            }){Width=665,Height=505};
            var accepted=Exercise(direct,()=>{
                var grid=Children<DataGrid>(direct).Single(x=>x.Name=="SubjectResults");
                var add=Children<Button>(direct).Single(x=>x.Name=="SubjectAdd");
                Check(lookups==1&&grid.Items.Count==1&&!add.IsEnabled&&db.Shows().Count==5,"网址直接查找，未选择前不写入");
                grid.SelectedIndex=0;
                Check(add.IsEnabled,"无首播日期的海外作品可手动追踪");
                Capture(direct,"direct");
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            Check(accepted&&direct.SavedId==96&&db.BangumiFor(direct.SavedShow!)==96&&db.Shows().Count==6&&
                db.Shows().Single(x=>x.Id==old)==pristine&&db.Shows().Where(x=>x.Id!=old).All(x=>x.Tracking&&!x.Download&&!x.Upload)&&
                db.Jobs().Count==0,"备选追踪仅开启追踪，无重复、无自动投稿");
        }finally{app.Shutdown();}
    }
}
