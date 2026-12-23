using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    static T Read<T>(object o,string field)=>(T)o.GetType().GetField(field,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(o)!;
    static void Check(bool ok,string name){
        if(!ok)throw new Exception(name);
        Console.WriteLine("PASS "+name);
    }
    static IEnumerable<Button> Buttons(DependencyObject root){
        if(root is Button button)yield return button;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Buttons(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    [STAThread]
    static void Main(){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-JapanSeason-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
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
            Make(93,"特摄电影","特摄 · 电影"),Make(94,"不确定","动画 · WEB",JapanOrigin.Unknown),existing];
        try{
            foreach(var panel in new UserControl[]{new BangumiPanel(),new BangumiWatchPanel()}){
                var window=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=980,Height=720,Content=panel};
                window.Show();window.UpdateLayout();
                Check(Buttons(window).Any(x=>x.Name is "BgmJapanSeason" or "WatchJapanSeason"&&x.IsVisible),panel.GetType().Name+" 入口");
                window.Close();
            }
            int calls=0;
            var dialog=new JapanSeasonWindow((y,q,progress,ct)=>{
                Check(y==now.Year&&q==now.Quarter,"北京时间当季");
                calls++;return Task.FromResult(data);
            }){Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=900,Height=620};
            Exception? error=null;
            dialog.ContentRendered+=(_,_)=>dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                try{
                    var grid=Read<DataGrid>(dialog,"list");
                    var location=Read<ComboBox>(dialog,"origin");
                    var filter=Read<ComboBox>(dialog,"format");
                    var search=Read<TextBox>(dialog,"search");
                    var track=Read<Button>(dialog,"track");
                    Check(grid.Items.Count==3&&!track.IsEnabled&&calls==1,"默认日本名单，无预选");
                    location.SelectedIndex=1;grid.SelectAll();
                    Check(grid.Items.Count==1&&!track.IsEnabled,"产地待核不能新增");
                    location.SelectedIndex=2;grid.SelectAll();
                    Check(grid.Items.Count==1&&!track.IsEnabled&&db.Shows().Single()==pristine,"非日本保留旧名单");
                    location.SelectedIndex=0;filter.SelectedIndex=4;
                    Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[2]),"特摄分组");
                    filter.SelectedIndex=2;
                    Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[1]),"剧场版分组");
                    filter.SelectedIndex=0;search.Text="#92";
                    Check(grid.Items.Count==1&&ReferenceEquals(grid.Items[0],data[1]),"编号搜索");
                    search.Text="电影";grid.SelectAll();
                    Check(grid.SelectedItems.Count==2&&track.IsEnabled,"按名称多选");
                    track.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if(dialog.IsVisible)throw new Exception(Read<TextBlock>(dialog,"status").Text);
                }catch(Exception e){error=e;dialog.Close();}
            }));
            var result=dialog.ShowDialog();
            if(error!=null)throw error;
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
            Check(db.Shows().Count==3&&db.BangumiEntries().Length==3,"重复、未知、非日、跨季及运行中新增均阻断");
        }finally{app.Shutdown();}
    }
}
