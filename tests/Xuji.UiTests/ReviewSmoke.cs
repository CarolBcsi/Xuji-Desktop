using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;
static class ReviewSmoke {
 static void Check(bool ok,string name) {
    if(!ok)throw new Exception(name);
    Console.WriteLine("PASS 39 迁移窗口 "+name);
 }
 internal static IEnumerable<T> Children<T>(DependencyObject parent) where T:DependencyObject{
    foreach(var x in LogicalTreeHelper.GetChildren(parent)){
       if(x is T y)yield return y;
       if(x is DependencyObject d)foreach(var z in Children<T>(d))yield return z;
    }
 }
 internal static void Wait(Func<bool> done){
    var frame=new DispatcherFrame();
    var now=DateTime.UtcNow;
    var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(15)};
    timer.Tick+=(_,_)=>{if(done()||(DateTime.UtcNow-now).TotalSeconds>60)frame.Continue=false;};
    timer.Start();Dispatcher.PushFrame(frame);timer.Stop();
    if(!done())throw new TimeoutException("review board read");
 }
 internal static void Run(){
   var home=Path.Combine(Path.GetTempPath(),"xuji-mig-review-"+Guid.NewGuid().ToString("N"));
   RuntimePaths.TestDirectory=home;
   Check(RuntimePaths.Database==Path.Combine(home,"offline.db"),"isolated path");
   var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
   SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
   var root=Path.Combine(home,"source");
   var m=Directory.CreateDirectory(Path.Combine(root,"02-追番监控")).FullName;
   var p=Directory.CreateDirectory(Path.Combine(root,"01-B站投稿流水线")).FullName;
   File.WriteAllText(Path.Combine(m,"monitor_map.json"),"""{"items":[{"site":"甲","id":"a","seasonUnbound":[{"id":"1001"}]}]}""");
   var collections=Enumerable.Range(1001,179).ToDictionary(x=>x.ToString(),x=>new {count=0});
   File.WriteAllText(Path.Combine(p,"collection_order_maintenance.json"),System.Text.Json.JsonSerializer.Serialize(new{collections}));
   using var db=new Store(RuntimePaths.Database);
   db.CommitMigration(root,db.PreviewMigration(root).Fingerprint);
   var panel=new MigrationPanel();
   Check(Children<Button>(panel).Any(x=>x.Content?.ToString()=="孤儿复核"&&x.IsEnabled),"panel entry");
   var win=new MigrationReviewWindow(root);
   var body=(FrameworkElement)win.Content;
   var grid=Children<DataGrid>(body).Single();
   Button Find(string text)=>Children<Button>(body).Single(x=>x.Content?.ToString()==text);
   win.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
   Wait(()=>grid.Items.Count==179);
   body.Measure(new Size(930,660));body.Arrange(new Rect(0,0,930,660));body.UpdateLayout();
   Check(grid.ActualHeight>120&&grid.SelectionMode==DataGridSelectionMode.Single&&!Find("保留隔离").IsEnabled,"single no preselection, usable list");
   grid.SelectedIndex=0;
   Check(Find("保留隔离").IsEnabled&&!Find("撤回复核").IsEnabled,"single confirmation");
   var search=Children<TextBox>(body).Single();
   search.Text="1001";
   Check(grid.Items.Count==1&&!Find("保留隔离").IsEnabled,"search clears previous selection");
   var row=(MigrationReviewItem)grid.Items[0];
   db.SetMigrationReview(root,row.Key,row.Fingerprint,true);
   Find("重新核对").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Wait(()=>grid.Items.Count==1);
   grid.SelectedIndex=0;
   Check(Find("撤回复核").IsEnabled&&!Find("保留隔离").IsEnabled,"undo only on confirmation");
   if(Store.InstalledVersion!=null){
       body.Measure(new Size(930,660));body.Arrange(new Rect(0,0,930,660));body.UpdateLayout();
       var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(964,704,96,96,System.Windows.Media.PixelFormats.Pbgra32);
       var backing=new System.Windows.Media.DrawingVisual();
       using(var dc=backing.RenderOpen())dc.DrawRectangle(System.Windows.Media.Brushes.White,null,new Rect(0,0,964,704));
       bitmap.Render(backing);bitmap.Render(body);
       var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
       png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
       using var output=File.Create(Path.Combine("evidence","workspace-orphan.png"));png.Save(output);
   }
   Find("只看本机").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   Wait(()=>grid.Items.Count==1);
   grid.SelectedIndex=0;
   Check(!Find("撤回复核").IsEnabled&&!Find("保留隔离").IsEnabled,"local read only");
   Check(db.Control().Intent=="stopped"&&db.Jobs().Count==0,"stays stopped");
   app.Shutdown();
 }
}
