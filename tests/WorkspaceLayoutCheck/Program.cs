using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Desktop;
using Xuji.Core;

static partial class Program {
    sealed class LayoutApp:App {
        internal Action Begin=()=>{};
        protected override void OnStartup(StartupEventArgs e)=>Begin();
    }
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static readonly (int W,int H)[] Sizes=[(900,600),(1240,810),(1707,1019),(1707,1067)];
    static readonly List<string> issues=[];
    static readonly List<string> modes=[];
    static readonly List<string> interactions=[];
    static readonly HashSet<string> toggledTables=[];
    static int headerCount,toggleCount,restoreCount,statusCount;
    static void SaveOverview(string suffix,int[] pages){
        const int width=540,height=365;
        for(int offset=0;offset<pages.Length;offset+=6){
            var group=pages.Skip(offset).Take(6).ToArray();
            var canvas=new DrawingVisual();
            using(var draw=canvas.RenderOpen()){
                draw.DrawRectangle(Brushes.SlateGray,null,new Rect(0,0,width*2,height*((group.Length+1)/2)));
                for(int j=0;j<group.Length;j++){
                    string file=Path.Combine(output,$"{group[j]:00}-{suffix}.png");
                    var image=new BitmapImage();
                    image.BeginInit();
                    image.CacheOption=BitmapCacheOption.OnLoad;
                    image.UriSource=new Uri(file);
                    image.DecodePixelWidth=width-6;
                    image.EndInit();
                    var imageHeight=image.Height/image.Width*(width-6);
                    draw.DrawImage(image,new Rect(j%2*width+3,j/2*height+3,width-6,imageHeight));
                }
            }
            var frame=new RenderTargetBitmap(width*2,height*((group.Length+1)/2),96,96,PixelFormats.Pbgra32);
            frame.Render(canvas);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(frame));
            using(var file=File.Create(Path.Combine(output,$"overview-{suffix}-{group[0]:00}.png")))png.Save(file);
        }
    }
    static string output="";
    [STAThread]
    static int Main(string[] args){
        if(args.Length<1||!Path.IsPathFullyQualified(args[0]))return 2;
        output=Directory.CreateDirectory(args[0]).FullName;
        var temp=Directory.CreateTempSubdirectory("Xuji-WorkspaceLayout-");
        RuntimePaths.TestDirectory=temp.FullName;
        var app=new LayoutApp{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        typeof(App).GetProperty("LocalStart",Flags)!.SetValue(app,true);
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("pack://application:,,,/Xuji.Desktop;component/WorkspaceTheme.xaml")
        });
        app.Begin=async ()=>{
            try{
                if(args.Contains("--maintenance"))await VerifyMaintenance();
                else await Verify(args.Skip(1).ToHashSet());
                app.Shutdown(issues.Count>0?1:0);
            }
            catch(Exception e){Console.Error.WriteLine(e);app.Shutdown(1);}
        };
        try{return app.Run();}
        finally{
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if(temp.Parent?.FullName.Equals(Path.TrimEndingDirectorySeparator(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)==true&&
               temp.Name.StartsWith("Xuji-WorkspaceLayout-",StringComparison.Ordinal)&&temp.LinkTarget==null)temp.Delete(true);
        }
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject{
        if(root is T item)yield return item;
        // Layout depends on panel chrome and headers, never on row count.
        if(root is DataGridRowsPresenter or DataGridRow or DataGridCell)yield break;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var child in Find<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    static T? Owner<T>(DependencyObject node) where T:DependencyObject {
        for(var p=VisualTreeHelper.GetParent(node);p!=null;p=VisualTreeHelper.GetParent(p))
            if(p is T owner)return owner;
        return null;
    }
    static async Task Settle(MainWindow host){
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        host.UpdateLayout();
    }
    static async Task KeyPress(MainWindow host,Key key){
        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(host)!,Environment.TickCount,key){
            RoutedEvent=Keyboard.PreviewKeyDownEvent};
        host.ShellRoot.RaiseEvent(args);
        if(!args.Handled){
            args.RoutedEvent=Keyboard.KeyDownEvent;
            host.ShellRoot.RaiseEvent(args);
        }
        await Settle(host);
        if(!args.Handled)throw new InvalidOperationException("快捷键未处理 "+key);
    }
    static async Task Restore(MainWindow host,string id,WindowState expected,Rect bounds,WindowStyle style,ResizeMode resize){
        if(host is not {WindowStyle:WindowStyle.None,WindowState:WindowState.Maximized,ResizeMode:ResizeMode.NoResize}||
            AutomationProperties.GetName(host.FullScreenButton)!="退出全屏")throw new Exception(id+" F11 未进入全屏");
        await KeyPress(host,Key.Escape);
        var after=host.RestoreBounds;
        if(host.WindowState!=expected||host.WindowStyle!=style||host.ResizeMode!=resize||
           AutomationProperties.GetName(host.FullScreenButton)!="全屏"||
           Math.Abs(bounds.Width-after.Width)>2||Math.Abs(bounds.Height-after.Height)>2||
           Math.Abs(bounds.X-after.X)>2||Math.Abs(bounds.Y-after.Y)>2)
            issues.Add($"{id} Esc 恢复状态错误 {expected} {bounds} -> {host.WindowState} {after}");
        interactions.Add($"{id} F11 → Esc {expected} {after.Width:F0}×{after.Height:F0}");
        restoreCount++;
    }
    static void Capture(FrameworkElement root,string id){
        int w=(int)Math.Round(root.ActualWidth),h=(int)Math.Round(root.ActualHeight);
        var frame=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        frame.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(frame));
        using var file=File.Create(Path.Combine(output,id+".png"));png.Save(file);
    }
    static void Headers(FrameworkElement root,string id){
        foreach(var header in Find<DataGridColumnHeader>(root)){
            if(!header.IsVisible||header.Column is not {Visibility:Visibility.Visible,Header:string title}||title.Length==0)continue;
            var block=Find<TextBlock>(header).FirstOrDefault(t=>t.IsVisible&&t.Text==title);
            if(block==null||block.TextWrapping!=TextWrapping.NoWrap)continue;
            var typeface=new Typeface(block.FontFamily,block.FontStyle,block.FontWeight,block.FontStretch);
            var text=new FormattedText(title,CultureInfo.GetCultureInfo("zh-CN"),block.FlowDirection,typeface,
                block.FontSize,Brushes.Black,null,TextOptions.GetTextFormattingMode(block),VisualTreeHelper.GetDpi(block).PixelsPerDip);
            double room=Math.Min(block.ActualWidth,header.ActualWidth-header.Padding.Left-header.Padding.Right-
                header.BorderThickness.Left-header.BorderThickness.Right);
            var grid=Owner<DataGrid>(header);
            if(room+1.5<text.Width||Math.Min(block.ActualHeight,header.ActualHeight)+2<text.Height)
                issues.Add($"{id} 表头裁切 {grid?.Name} {title} {text.Width:F1}/{room:F1} 列宽 {header.ActualWidth:F1}");
            headerCount++;
        }
    }
    static async Task CheckRowArrival(MainWindow host,DataGrid grid,string id){
        // This is a view-only stress case. Nothing is imported or committed.
        var original=grid.ItemsSource;
        string totals=host.DiscoveryTotals.Text;
        try{
            host.DiscoveryTotals.Text="离线布局测试 · 2,000 条模拟记录";
            grid.ItemsSource=Enumerable.Range(1,2000).Select(n=>new DiscoveryRow("快照","ID"+n,1,
                $"本地试验 · 星港假期与海上航线的回忆 第 {n} 部","日本","已核准",DateTimeOffset.Now,
                "12","11","10","8","1","3","12",true,2)).ToArray();
            await Settle(host);
            var scroll=Find<ScrollViewer>(grid).First();
            if(!grid.EnableRowVirtualization||!scroll.CanContentScroll||grid.ItemContainerGenerator.ContainerFromIndex(999)!=null)
                issues.Add(id+" 大表行虚拟化失效");
            if(scroll.ScrollableWidth<100)issues.Add(id+" 有数据后未恢复宽列与滚动条");
            scroll.ScrollToRightEnd();await Settle(host);
            if(scroll.HorizontalOffset<scroll.ScrollableWidth-2)issues.Add(id+" 无法访问末列");
            var end=Find<DataGridColumnHeader>(grid).FirstOrDefault(h=>h.Column==grid.Columns[^1]);
            if(end==null||end.TranslatePoint(new Point(end.ActualWidth,0),grid).X>grid.ActualWidth+2)
                issues.Add(id+" 大表最右标题未完整显示");
            Headers(grid,id+"-filled");
            Capture(host.ShellRoot,id+"-filled");
            interactions.Add($"{id} 2000 行，水平偏移 {scroll.HorizontalOffset:F0} / {scroll.ScrollableWidth:F0}");
            scroll.ScrollToLeftEnd();await Settle(host);
        }finally{
            grid.ItemsSource=original;host.DiscoveryTotals.Text=totals;await Settle(host);
        }
    }
    static async Task ToggleColumns(MainWindow host,string id){
        var rules=(System.Collections.IDictionary)typeof(MainWindow).GetField("TableRules",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
        var grids=Find<DataGrid>(host.Pages).Where(g=>g.IsVisible&&rules.Contains(g.Name)).ToArray();
        var columns=grids.SelectMany(g=>g.Columns).ToArray();
        var before=columns.Select(c=>c.Visibility).ToArray();
        int hidden=before.Count(v=>v!=Visibility.Visible);
        if(hidden==0){
            if(host.TableColumns.IsVisible)issues.Add(id+" 无隐藏列仍显示全部列按钮");
            return;
        }
        if(!host.TableColumns.IsVisible||!host.TableColumns.IsEnabled||host.TableColumns.Content as string!="全部列"){
            issues.Add(id+" 存在隐藏列却无法展开");return;
        }
        foreach(var grid in grids){
            if(grid.Columns.Any(c=>c.Visibility!=Visibility.Visible))toggledTables.Add(grid.Name);
            var scroll=Find<ScrollViewer>(grid).FirstOrDefault();
            if(scroll?.ScrollableWidth>2)issues.Add($"{id} 常用列仍需水平滚动 {grid.Name} {scroll.ScrollableWidth:F1}");
        }
        host.TableColumns.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle(host);
        if(columns.Any(c=>c.Visibility!=Visibility.Visible)||!host.TableColumns.IsVisible||host.TableColumns.Content as string!="常用列")
            issues.Add(id+" 全部列展开不完整或不能切换回常用列");
        foreach(var grid in grids){
            var scroll=Find<ScrollViewer>(grid).FirstOrDefault();
            if(grid==host.DiscoveryGrid&&!grid.HasItems)await CheckRowArrival(host,grid,id);
            if(grid.Columns.Sum(c=>c.ActualWidth)>grid.ActualWidth+2&&scroll?.ScrollableWidth is not >0)
                issues.Add(id+" 全部列超宽且无法横向浏览 "+grid.Name);
        }
        Headers(host.Pages,id+"-expanded");
        Capture(host.ShellRoot,id+"-expanded");
        host.TableColumns.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Settle(host);
        if(!before.SequenceEqual(columns.Select(c=>c.Visibility))||host.TableColumns.Content as string!="全部列")
            issues.Add(id+" 未恢复原常用列");
        interactions.Add($"{id} 展开并恢复 {hidden} 列 {string.Join(',',grids.Select(g=>g.Name))}");
        toggleCount++;
    }
    static void LongState(MainWindow host,string id,bool screenshot){
        const string longText="正在核对投稿结果，当前后台任务会继续下载和准备其他剧集。稍后回查合集顺序及未归档的历史稿件。";
        var run=host.RunState;var pause=host.PauseSummary;var status=host.Status;
        var saved=(Run:run.Text,Tip:run.ToolTip,Pause:pause.Text,Visible:pause.Visibility,Status:status.Text);
        double baseline=host.ShellBody.ActualHeight;
        try{
            pause.Visibility=Visibility.Visible;
            status.Text=longText+"\n"+longText+new string('Y',122);
            run.Text=longText+"\n"+longText;run.ToolTip=run.Text+" · 代次 1";
            pause.Text="已暂停 · "+longText+longText;
            host.UpdateLayout();
            foreach(var field in new[]{status,run,pause}){
                if(!field.IsVisible||field.ActualHeight<13||field.ActualHeight>(host.ActualWidth<1040?21:44)||field.ActualWidth<80||
                   field.TextTrimming==TextTrimming.None||field.ToolTip is not string tip||!tip.Contains(field.Text))
                    issues.Add($"{id} 长状态未受限或全文不可读 {field.Name} {field.ActualWidth:F0}×{field.ActualHeight:F0}");
            }
            foreach(var grid in Find<DataGrid>(host.Pages).Where(g=>g.IsVisible&&g.ActualHeight<76))
                issues.Add($"{id} 长状态挤压表格 {grid.Name} {grid.ActualHeight:F1}");
            if(host.ActualWidth<1040&&baseline-host.ShellBody.ActualHeight>30)
                issues.Add($"{id} 窄窗长状态影响内容区 {baseline:F0}→{host.ShellBody.ActualHeight:F0}");
            interactions.Add($"{id} 长状态可用高度 {baseline:F0}→{host.ShellBody.ActualHeight:F0}");
            if(screenshot)Capture(host.ShellRoot,id+"-long-state");
            statusCount++;
        }finally{
            run.Text=saved.Run;run.ToolTip=saved.Tip;pause.Text=saved.Pause;pause.Visibility=saved.Visible;status.Text=saved.Status;
            host.UpdateLayout();
        }
    }
    static async Task Verify(HashSet<string> subset){
        using var db=new Store(RuntimePaths.Database);
        var names=new[]{"星港假期","一部片名特别长的剧集，第二季更新至第十二话","记忆回廊与永不消散的灯光","The Journal of a Very Long Adventure"};
        var calendar=names.Select((s,i)=>new BangumiEntry(12200+i,s,s,i+1,2026)).ToArray();
        db.SaveBangumiCalendar(calendar);
        foreach(var item in calendar){
            var id=db.TrackBangumi(item);
            db.UpsertLibraryShow(id,item.Name,item.Name,[],(33300+item.Id).ToString());
        }
        var host=new MainWindow{WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            ShowInTaskbar=false,ShowActivated=false,Opacity=0};
        if(Application.Current is not App{LocalStart:true}||RuntimePaths.TestDirectory==null||CreatorProfile.Exists||
           db.Control().Intent!="stopped")throw new Exception("需要空账号独立测试目录");
        var style=host.WindowStyle;var resize=host.ResizeMode;
        var items=host.Pages.Items.Cast<TabItem>().ToArray();
        int visited=0,shots=0;
        var pages=new List<int>();
        try{
            host.Show();
            host.VersionText.ToolTip="后台正在核对";
            typeof(MainWindow).GetMethod("SuspendWorkerChecks",Flags)!.Invoke(host,null);
            if(host.VersionText.ToolTip!=null||!System.Windows.Data.BindingOperations.IsDataBound(host.Status,FrameworkElement.ToolTipProperty))
                issues.Add("暂停后台检查时状态全文绑定丢失或后台提示仍存在");
            for(int i=0;i<items.Length;i++){
                string key=items[i].Header.ToString()!;
                if(subset.Count>0&&!subset.Contains(key)&&!subset.Contains(i.ToString()))continue;
                typeof(MainWindow).GetMethod("NavigatePage",Flags)!.Invoke(host,[key]);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                if(host.Pages.SelectedItem!=items[i]||items[i].Content==null)throw new InvalidOperationException("页面未加载 "+key);
                Console.WriteLine($"{i:00} {key}");visited++;
                pages.Add(i);
                Rect maximizedBounds=Rect.Empty;
                foreach(var (width,height) in Sizes){
                    if(height==1067){maximizedBounds=host.RestoreBounds;await KeyPress(host,Key.F11);}
                    else if(height==1019)host.WindowState=WindowState.Maximized;
                    else{
                        host.SetFullScreen(false);
                        host.WindowState=WindowState.Normal;
                        host.Width=width;host.Height=height;
                    }
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    host.UpdateLayout();
                    var root=host.ShellRoot;
                    int w=(int)Math.Round(root.ActualWidth),h=(int)Math.Round(root.ActualHeight);
                    string id=$"{i:00}-{width}x{height}";
                    modes.Add($"{id} {key} {host.WindowStyle} {host.WindowState} {w}x{h}");
                    if((height>=1019)!=(host.WindowState==WindowState.Maximized)||
                       (height==1067)!=(host.WindowStyle==WindowStyle.None))throw new Exception("窗口状态不符 "+id);
                    if(w<750||h<445)throw new InvalidOperationException("无效窗口大小 "+id);
                    Headers(root,id);
                    foreach(var t in Find<TextBlock>(root).Where(t=>t.IsVisible&&t.ActualHeight>0&&t.Text.Length>1&&t.TextWrapping==TextWrapping.NoWrap)){
                        var pos=t.TranslatePoint(new Point(),root);
                        if(pos.Y<0||pos.Y>=h||pos.X<0||pos.X>=w||Owner<DataGridCell>(t)!=null)continue;
                        var owner=Owner<Control>(t);
                        if(Owner<DataGridColumnHeader>(t)!=null||Owner<ScrollBar>(t)!=null)continue;
                        var size=new FormattedText(t.Text,CultureInfo.GetCultureInfo("zh-CN"),FlowDirection.LeftToRight,
                            new Typeface(t.FontFamily,t.FontStyle,t.FontWeight,t.FontStretch),t.FontSize,t.Foreground??Brushes.Black,VisualTreeHelper.GetDpi(t).PixelsPerDip);
                        if(size.Width>t.ActualWidth+5&&t.TextTrimming==TextTrimming.None&&t.ActualWidth>0)
                            issues.Add($"{id} {key} 未换行 {t.Text[..Math.Min(t.Text.Length,45)]} {size.Width:F0}/{t.ActualWidth:F0}");
                    }
                    foreach(var b in Find<ButtonBase>(root).Where(b=>b.IsVisible&&b.ActualWidth>10&&b.Content is string s&&s.Length>1)){
                        var pos=b.TranslatePoint(new Point(),root);
                        if(pos.Y>=0&&pos.Y<h&&pos.X>=0&&pos.X+b.ActualWidth>w+2&&Owner<ScrollViewer>(b)?.ScrollableWidth is not >0)
                            issues.Add($"{id} {key} 右侧越界 {b.Content} {pos.X+b.ActualWidth:F0}/{w}");
                    }
                    foreach(var grid in Find<DataGrid>(root).Where(g=>g.IsVisible&&g.ActualHeight<78))
                        issues.Add($"{id} {key} 表格过矮 {grid.Name} 高度 {grid.ActualHeight:F0}");
                    Capture(root,id);
                    shots++;
                    LongState(host,id,width==900&&i is 0 or 1 or 7 or 9);
                    if(width<=1240)await ToggleColumns(host,id);
                    if(width==900){
                        Rect normalBounds=host.RestoreBounds;
                        await KeyPress(host,Key.F11);
                        await Restore(host,id,WindowState.Normal,normalBounds,style,resize);
                    }
                }
                await Restore(host,$"{i:00}-max",WindowState.Maximized,maximizedBounds,style,resize);
                if(host.WindowState!=WindowState.Maximized)throw new Exception("未恢复最大化");
                host.WindowState=WindowState.Normal;
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                if(Math.Abs(host.Width-1240)>3||Math.Abs(host.Height-810)>3)throw new Exception($"未恢复原有尺寸 {host.Width} {host.Height}");
            }
            if(subset.Count==0&&(visited<39||toggledTables.Count<15||restoreCount!=visited*2||statusCount!=visited*4||headerCount<100))
                issues.Add("主窗口交互覆盖不足");
            if(subset.Count==0)
                foreach(var name in new[]{"InboxRows","HistoryAuditGrid"})
                    if(!toggledTables.Contains(name))issues.Add(name+" 未验证窄屏下展开全部列并返回常用列");
            if(CreatorProfile.Exists||db.Control().Intent!="stopped"||db.Jobs().Any()||db.Submissions().Any())
                issues.Add("测试期间触发了账号或队列任务");
            File.WriteAllLines(Path.Combine(output,"interactions.txt"),interactions);
            File.WriteAllLines(Path.Combine(output,"layout.txt"),issues);
            File.WriteAllLines(Path.Combine(output,"modes.txt"),modes);
            foreach(var (width,height) in Sizes)SaveOverview($"{width}x{height}",pages.ToArray());
            Console.WriteLine($"Screens={visited} / {items.Length} Captures={shots} F11Esc={restoreCount} Columns={toggleCount} Headers={headerCount} Status={statusCount} Flags={issues.Count}");
        }finally{host.AllowSessionExit();host.Close();}
    }
}
