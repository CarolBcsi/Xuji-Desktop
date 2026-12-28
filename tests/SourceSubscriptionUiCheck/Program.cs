using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    static int checks,photos;
    static string output="";
    static readonly List<string> metrics=[],issues=[];
    static void Check(bool ok,string note){
        if(!ok)throw new InvalidOperationException(note);
        checks++;
    }

    sealed class Catalogue(string dir):HttpMessageHandler{
        public int Reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            string group=AnimekoRule.Groups.Single(x=>request.RequestUri==AnimekoRule.Origin(x));
            if(request.Method!=HttpMethod.Get||group is not ("css1" or "bt1"))throw new InvalidOperationException("仅允许两份本地订阅测试夹具");
            string path=Path.Combine(dir,group+".json");
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new InvalidOperationException("跳过链接");
            Reads++;
            var payload=new ByteArrayContent(File.ReadAllBytes(path));
            payload.Headers.ContentType=new("application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=payload});
        }
    }
    sealed class SampleFeed:HttpMessageHandler{
        public int Reads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get||request.RequestUri?.Scheme!="https")throw new Exception("只允许模拟订阅");
            Reads++;
            string items=string.Concat(Enumerable.Range(1,12).Reverse().Select(i=>$"<item><title>星港假期 - {i:00} [1080p]</title></item>"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,
                Content=new StringContent("<rss><channel>"+items+"</channel></rss>",Encoding.UTF8,"application/rss+xml")});
        }
    }
    [STAThread] static void Main(string[] args){
        if(args.Length!=2||!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("请在 E 盘隔离运行，传入测试订阅目录和截图目录");
        var source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
        output=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[1]));
        if(!Directory.Exists(source)||!output.StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase)||
           (output+"\\").StartsWith(source+"\\",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("输入与输出目录须分开");
        Directory.CreateDirectory(output);
        var root=Directory.CreateTempSubdirectory("Xuji-SubscriptionUi-");
        RuntimePaths.TestDirectory=root.FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        try{
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var run=Run(source);
            var frame=new DispatcherFrame();
            run.ContinueWith(_=>app.Dispatcher.BeginInvoke(new Action(()=>frame.Continue=false)),TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            run.GetAwaiter().GetResult();
            Console.WriteLine($"{checks} 项通过，{photos} 张截图，{issues.Count} 项布局提醒。未接入实际账号或网络。");
        }finally{
            File.WriteAllLines(Path.Combine(output,"metrics.txt"),metrics.Concat(issues),Encoding.UTF8);
            app.Shutdown();
            RuntimePaths.TestDirectory=null;
            SqliteConnection.ClearAllPools();
            if(root.Parent?.FullName.TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\')&&
               root.Name.StartsWith("Xuji-SubscriptionUi-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
                root.Delete(true);
        }
    }

    static T Read<T>(object owner,string key)=>(T)owner.GetType().GetField(key,BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(owner)!;
    static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T node)yield return node;
            foreach(var match in All<T>(child))yield return match;
        }
    }
    static Task Settle(FrameworkElement root)=>root.Dispatcher.InvokeAsync(root.UpdateLayout,DispatcherPriority.ApplicationIdle).Task;
    static async Task Click(FrameworkElement root,Button b){
        Check(b.Visibility==Visibility.Visible&&b.IsEnabled,"操作按钮未启用 "+b.Name);
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Settle(root);
        for(int i=0;i<200&&!b.IsEnabled;i++)await Task.Delay(20);
        Check(b.IsEnabled,"离线操作没有结束 "+b.Name);
        await Settle(root);
    }

    static async Task Run(string dir){
        using var db=new Store(RuntimePaths.Database);
        Check(!CreatorProfile.Exists&&RuntimePaths.TestDirectory!=null&&db.Control().Intent=="stopped","需要空白登录和隔离队列");
        var before=db.SourceProviders().Where(x=>x.DownloadAllowed).Select(x=>x.Id).Order().ToArray();
        using var fixture=new Catalogue(dir);
        var initial=await AnimekoUpstreamSync.RunAsync(true,default,fixture);
        Check(initial is {Ok:true,Total:27,Web:23,Api:2,Rss:2}&&fixture.Reads==2,"双订阅目录导入不完整");
        var list=db.SourceProviders().Where(x=>x.IsAnimekoRule).ToArray();
        Check(list.Length==27&&list.Count(x=>x.CanLookup)==initial.Ready&&list.All(x=>!x.Enabled&&!x.DownloadAllowed),"新增来源默认关闭，不授予下载或投稿权限");
        var source=list.First(x=>x.CanLookup&&x.Subscription?.Type=="rss");
        var subject=db.TrackManualSubject(new(new(402913,"星港假期","星港假期",0,2026),2,"","TV","中国","",JapanOrigin.Other));
        db.EnableSource(source.Id,true);
        using var episodes=new SampleFeed();
        var observed=await db.ProbeAnimekoAsync(subject,1,source.Id,default,episodes);
        Check(observed.Episodes.SequenceEqual(Enumerable.Range(1,12))&&episodes.Reads==1,"模拟查集没有得到 12 个不同集号");
        var cached=await AnimekoUpstreamSync.RunAsync(false,default,fixture);
        Check(cached.State=="cached"&&fixture.Reads==2,"近期更新有缓存，不重复读取订阅目录");
        Console.WriteLine($"官方目录 {initial.Total} 条，{initial.Ready} 项可查集，模拟查询 {observed.Episodes.Length} 集。");
        var win=new MultiSourceWindow(false,true){
            WindowStartupLocation=WindowStartupLocation.Manual,Top=-20000,Left=-20000,
            ShowActivated=false,ShowInTaskbar=false,Opacity=0
        };
        try{
            win.Show();
            await Settle(win);
            var board=(SourceWorkspace)win.Content;
            var order=Read<DataGrid>(board,"order");
            var tabs=Read<TabControl>(board,"tabs");
            var scope=Read<ComboBox>(board,"sourceScope");
            var provider=Read<ComboBox>(board,"provider");
            var status=Read<TextBlock>(board,"status");
            Check(!Read<DispatcherTimer>(board,"upstreamTimer").IsEnabled&&!board.DownloadsRunning,"离屏检查不能启动上游轮询和真实工作流");
            Button Button(string name)=>All<Button>(board).Single(b=>b.Name==name);
            foreach(var (w,h) in new[]{(760,520),(900,600),(1050,700),(1240,810),(1707,1019),(1707,1067)}){
                string prefix=$"{w}x{h}-";
                win.WindowStyle=w>=1707?WindowStyle.None:WindowStyle.SingleBorderWindow;
                win.Width=w;win.Height=h;board.ShowSourceOrder();
                scope.SelectedIndex=0;
                await Settle(win);
                Check(Math.Abs(win.ActualWidth-w)<2&&Math.Abs(win.ActualHeight-h)<2,"实际尺寸有变化");
                Check(tabs.SelectedIndex==0&&order.Items.Count>=27,"来源顺序页缺少新增源");
                var options=All<Expander>(board).Single(x=>x.Header?.ToString()=="网络和规则设置");
                var scroll=All<ScrollViewer>(board).Single(x=>x.Content is Border&&All<Expander>(x).Contains(options));
                scroll.ScrollToTop();
                order.ScrollIntoView(order.Items[0]);
                await Settle(win);
                Capture(board,prefix+"01-order");
                options.IsExpanded=true;
                await Settle(win);
                Capture(board,prefix+"02-rules");
                scroll.ScrollToBottom();
                await Settle(win);
                var network=All<ComboBox>(board).Single(x=>x.Name=="SourceNetworkMode");
                var segments=All<ComboBox>(board).Single(x=>x.Name=="SourceParallelSegments");
                var update=Button("SyncAnimekoUpstream");
                var flow=Button("SyncAnimeFlowUpstream");
                Check(network.IsVisible&&network.Items.Count==3&&flow.IsVisible&&update.IsVisible,"网络与更新入口缺失");
                Check(segments.IsVisible&&segments.Items.Cast<int>().SequenceEqual(new[]{1,2,3,4})&&
                    (int)segments.SelectedItem==4,"下载并行选项应为 1 至 4，默认 4");
                Capture(board,prefix+"03-updates");
                if(photos==3){
                    if(RuntimePaths.Data!=RuntimePaths.TestDirectory)throw new InvalidOperationException("设置路径不在隔离目录");
                    var initialNetwork=SourceNetwork.Mode;
                    foreach(string mode in new[]{"直连","系统代理",initialNetwork}){
                        network.SelectedItem=mode;
                        Check(SourceNetwork.Mode==mode,"来源网络选项未保存到隔离资料");
                    }
                    foreach(int parallel in new[]{1,2,3,4}){
                        segments.SelectedItem=parallel;
                        Check(SourceNetwork.SegmentParallelism==parallel,"接收并发选项未保存到隔离资料");
                    }
                    await Click(win,flow);
                    Check(status.Text.Contains("隔离"),"AnimeFlow 未按隔离规则处理");
                    await Click(win,update);
                    Check(status.Text.Contains("隔离")&&db.AnimekoSyncStatus().Total==27,"检查更新不得影响已导入目录");
                }
                options.IsExpanded=false;
                scroll.ScrollToTop();
                scope.SelectedIndex=6;
                await Settle(win);
                Check(order.Items.Count==27&&order.Items.Cast<SourceProvider>().All(x=>x.IsAnimekoRule),"订阅筛选结果异常");
                Check(!Button("SourceUp").IsEnabled&&!Button("SourceDown").IsEnabled,"筛选后不能改变全局顺序");
                Capture(board,prefix+"04-animeko");
                scope.SelectedIndex=7;
                await Settle(win);
                Check(order.Items.Count==initial.Ready&&order.Items.Cast<SourceProvider>().All(x=>x.CanLookup),"可查集筛选结果不一致");
                var entry=order.Items.Cast<SourceProvider>().Single(p=>p.Id==source.Id);
                order.SelectedItem=entry;
                order.ScrollIntoView(entry);
                await Settle(win);
                Capture(board,prefix+"05-ready");
                await Click(win,All<Button>(board).Single(b=>b.Content?.ToString()=="用此源搜索"));
                Check(tabs.SelectedIndex==2&&(string?)provider.SelectedValue==source.Id,"切换搜索后来源选择丢失");
                var probe=Button("CheckAnimekoCatalog");
                Check(probe.IsVisible&&probe.IsEnabled,"查集按钮不可用");
                Capture(board,prefix+"06-search");
                await Click(win,probe);
                Check(status.Text.Contains("最近记录")&&status.Text.Contains("11、12")&&status.Text.Contains("订阅")&&
                    Read<TextBlock>(board,"policy").Text.Contains("可选线路 0 集"),"订阅查集进度与可选线路数必须分开显示");
                Capture(board,prefix+"07-episodes");
                foreach(var (usable,file) in new[]{(true,"08-disabled"),(false,"09-not-supported")}){
                    var selected=provider.Items.Cast<SourceProvider>().First(p=>p.IsAnimekoRule&&p.CanLookup==usable&&!p.Enabled);
                    if(usable){
                        probe.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Check(!probe.IsEnabled&&Read<bool>(board,"busy"),"运行中的订阅查集应避免重复点击");
                    }
                    provider.SelectedItem=selected;
                    for(int i=0;i<200&&Read<bool>(board,"busy");i++)await Task.Delay(20);
                    await Settle(win);
                    Check(!Read<bool>(board,"busy")&&probe.IsVisible&&!probe.IsEnabled&&ToolTipService.GetShowOnDisabled(probe)&&
                        probe.ToolTip?.ToString()?.Contains(usable?"启用":"未适配")==true,"切换来源后按新来源的授权及适配状态提示原因");
                    if(usable&&status.Text.Contains("正在核对"))issues.Add(prefix+file+" 查询已结束但换源后仍显示正在核对");
                    Check(!status.Text.Contains("11、12")&&episodes.Reads==1,"切换订阅后不采用旧源结果");
                    Check(db.SourceProviders().Single(p=>p.Id==selected.Id) is {Enabled:false,DownloadAllowed:false},
                        "切换来源或查看状态不会开启订阅");
                    Capture(board,prefix+file);
                }
                provider.SelectedValue=source.Id;
                await Settle(win);
                Check(probe.IsEnabled&&probe.IsVisible,"切回可用的订阅后查集按钮恢复");
                provider.SelectedItem=provider.Items.Cast<SourceProvider>().First(x=>!x.IsAnimekoRule);
                await Settle(win);
                Check(probe.Visibility==Visibility.Collapsed,"非订阅来源仍显示订阅查集按钮");
            }
            Check(db.Control().Intent=="stopped"&&!board.DownloadsRunning&&!db.Shows().Single().Upload&&
                db.SourceProviders().Where(p=>p.DownloadAllowed).Select(p=>p.Id).Order().SequenceEqual(before)&&
                !CreatorProfile.Exists&&episodes.Reads==1&&fixture.Reads==2,"隔离检查更改了队列、授权或重复检索");
        }finally{win.Close();}
    }

    static void Capture(FrameworkElement item,string name){
        item.UpdateLayout();
        int width=(int)Math.Ceiling(item.ActualWidth),height=(int)Math.Ceiling(item.ActualHeight);
        var bounds=new Rect(0,0,width,height);
        var all=All<Button>(item).Where(b=>b.IsVisible&&b.Content is string).ToArray();
        foreach(var button in all){
            var pos=button.TransformToAncestor(item).TransformBounds(new Rect(button.RenderSize));
            var label=All<TextBlock>(button).FirstOrDefault();
            if(pos.Left< -1||pos.Right>width+1||pos.Height<15)issues.Add(name+" 按钮横向越界 "+button.Name);
            if(label!=null){
                var text=new FormattedText(label.Text,CultureInfo.CurrentCulture,label.FlowDirection,
                    new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),label.FontSize,Brushes.Black,
                    VisualTreeHelper.GetDpi(label).PixelsPerDip);
                if(text.Width>label.ActualWidth+2)issues.Add(name+" 按钮文字裁切 "+button.Name);
            }
        }
        string sizes=string.Join(" ",All<DataGrid>(item).Where(x=>x.IsVisible).Select(x=>
            $"{x.Name} {x.ActualWidth:F0}×{x.ActualHeight:F0} / {x.Items.Count}"));
        string hidden=string.Join(" ",All<ScrollViewer>(item).Where(s=>s.IsVisible&&s.Content is Border&&s.ScrollableHeight>0)
            .Select(s=>$"工具区可卷动 {s.VerticalOffset:F0}/{s.ScrollableHeight:F0}"));
        var check=all.FirstOrDefault(x=>x.Name=="CheckAnimekoCatalog");
        if(item is SourceWorkspace board&&check!=null){
            var provider=Read<ComboBox>(board,"provider");
            foreach(var label in All<TextBlock>(provider).Where(x=>x.IsVisible&&!string.IsNullOrWhiteSpace(x.Text))){
                var size=new FormattedText(label.Text,CultureInfo.CurrentCulture,label.FlowDirection,
                    new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch),label.FontSize,Brushes.Black,
                    VisualTreeHelper.GetDpi(label).PixelsPerDip);
                if(size.Width>label.ActualWidth+1.5&&label.TextTrimming==TextTrimming.None)
                    issues.Add($"{name} 选中的操作来源名称可能裁切，文字宽 {size.Width:F1} 宽度 {label.ActualWidth:F1}");
            }
        }
        string probe=check!=null?$"查集按钮 {check.ActualWidth:F0}×{check.ActualHeight:F0}":"";
        metrics.Add($"{name} {width}×{height} {sizes} {hidden} {probe}".Trim());
        using var stream=File.Create(Path.Combine(output,name+".png"));
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen()){dc.DrawRectangle(Brushes.White,null,bounds);dc.DrawRectangle(new VisualBrush(item),null,bounds);}
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));png.Save(stream);
        photos++;
    }
}
