global using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void Check(bool ok,string label){
        if(!ok)throw new Exception(label);
        Console.WriteLine("PASS "+label);
    }
    static IEnumerable<T> Find<T>(DependencyObject root) where T:DependencyObject{
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T typed)yield return typed;
            foreach(var other in Find<T>(child))yield return other;
        }
    }
#if !PRE_BRIDGE
    static void ResolveConsent(string encoder){
        var home=Directory.CreateTempSubdirectory("xuji-bridge-ui-").FullName;
        RuntimePaths.TestDirectory=home;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var store=new Store(RuntimePaths.Database);
        var show=store.EnsureMediaFixture();
        store.SetRenderPreferences(new(){Route=RenderRoute.Resolve});
        var source=Path.Combine(home,"input","样片第1集.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        var tail=Path.Combine(home,"input","tail.mp4");
        File.WriteAllText(source,"isolated-ui-fixture");
        File.WriteAllText(tail,"tail");
        var output=Path.Combine(home,"out","result.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var id=store.EnqueueRender(show,source,tail,output,encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
        RenderDetails Details(){
            var w=new RenderDetails(store.RenderJobs().Single(x=>x.Id==id)){Opacity=0,ShowInTaskbar=false,ShowActivated=false,Width=520,Height=450};
            w.Show();w.UpdateLayout();
            return w;
        }
        var win=Details();
        Button Get(string text)=>Find<Button>(win).Single(b=>b.Content as string==text);
        void Press(string text){
            var b=Get(text);
            if(!b.IsEnabled)throw new InvalidOperationException(text);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            win.UpdateLayout();
        }
        Check(!Get("一次授权").IsEnabled&&!Get("撤销授权").IsEnabled&&store.ResolveProjectName(id)==null,"04-25.02 WPF 选路不授权");
        Find<CheckBox>(win).Single().IsChecked=true;
        Press("一次授权");
        var name=store.ResolveProjectName(id);
        Check(name?.StartsWith("XujiScratch_")==true&&!Get("一次授权").IsEnabled&&Get("撤销授权").IsEnabled,"04-25.02 WPF 授权仅指定任务");
        win.Close();
        win=Details();
        Check(Find<TextBox>(win).Any(x=>x.Text==name&&x.IsReadOnly)&&Get("撤销授权").IsEnabled,"04-25.02 WPF 重开详情保留只读工程名");
        Press("撤销授权");
        Check(!Get("一次授权").IsEnabled&&!Get("撤销授权").IsEnabled&&store.ResolveProjectName(id)==null,"04-25.02 WPF 已撤销须重新确认");
        Check(!File.Exists(output)&&store.Control().Intent=="stopped"&&store.RenderJobs().Single().State=="queued","04-25.02 WPF 授权测试不启动任何渲染");
        win.Close();app.Shutdown();
    }
#endif
    static void RenderPreferencesUi(){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-preferences-ui-").FullName;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        using var db=new Store(RuntimePaths.Database);
        var panel=new RenderPreferencesPanel();
        var expand=(Expander)panel.FindName("RenderSettings");
        expand.IsExpanded=true;
        var route=(ComboBox)panel.FindName("RenderRouteChoice");
        var fast=(CheckBox)panel.FindName("RenderPreferCopy");
        var quality=(TextBlock)panel.FindName("RenderQualityLabel");
        var factor=(TextBox)panel.FindName("RenderFactor");
        var cq=(ComboBox)panel.FindName("RenderCqChoice");
        var speed=(ComboBox)panel.FindName("RenderSpeedChoice");
        void Press(string name)=>((Button)panel.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(route.SelectedIndex==3&&fast.IsChecked==true&&fast.IsEnabled&&factor.Text=="26"&&
            quality.Text.Contains("自动 CQ 24–26")&&expand.Header.ToString()!.Contains("NVENC"),"默认显卡、流拷贝和自动 CQ");
        Check(speed.SelectedIndex==(int)RenderSpeed.Balanced&&cq.SelectedIndex==0,"默认均衡 P4 和自动 CQ");
        foreach(var (index,value) in new[]{(1,29),(2,30),(3,31),(0,26)}){
            cq.SelectedIndex=index;
            Check(factor.Text==value.ToString()&&quality.Text.Contains(RenderRoutes.NvencLabel(value)),"常用 CQ 档沿用旧参数 "+value);
        }
        speed.SelectedIndex=(int)RenderSpeed.Fast;cq.SelectedIndex=2;
        Press("SaveRenderPreferences");
        Check(db.GetRenderPreferences()==(RenderPreferences.Default with{Factor=30,Speed=RenderSpeed.Fast})&&
            expand.Header.ToString()!.Contains("快速 P3"),"保存快速 P3 和固定 CQ 25");
        speed.SelectedIndex=(int)RenderSpeed.Quality;cq.SelectedIndex=3;
        Press("SaveRenderPreferences");
        var reopened=new RenderPreferencesPanel();
        ((Expander)reopened.FindName("RenderSettings")).IsExpanded=true;
        Check(((ComboBox)reopened.FindName("RenderSpeedChoice")).SelectedIndex==(int)RenderSpeed.Quality&&
            ((ComboBox)reopened.FindName("RenderCqChoice")).SelectedIndex==3,"重开恢复精细 P5 和固定 CQ 26");
        panel.Background=Brushes.White;
        panel.VerticalAlignment=VerticalAlignment.Top;
        var shell=new Window{Width=372,Height=480,WindowStyle=WindowStyle.None,ShowActivated=false,
            ShowInTaskbar=false,Opacity=0,Content=panel};
        shell.Show();
        void Capture(string label){
            shell.UpdateLayout();
            foreach(var control in new FrameworkElement[]{route,speed,cq,factor,fast,(Button)panel.FindName("SaveRenderPreferences")}){
                if(!control.IsVisible)continue;
                var p=control.TranslatePoint(new Point(),panel);
                if(p.X<0||p.X+control.ActualWidth>panel.ActualWidth+1||p.Y+control.ActualHeight>panel.ActualHeight+1)
                    throw new Exception("出片面板控件越界 "+control.Name);
            }
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)panel.ActualWidth,(int)panel.ActualHeight,96,96,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(RuntimePaths.TestDirectory!,label+".png"));
            encoder.Save(stream);
        }
        Console.WriteLine(RuntimePaths.TestDirectory);
        Capture("render-narrow");
        Check(speed.IsVisible&&cq.IsVisible&&!factor.IsVisible,"窄窗只显示常用 CQ 与显卡速度");
        Press("ResetRenderPreferences");
        cq.SelectedIndex=4;
        factor.Text="29";factor.Text="2";
        Check(cq.SelectedIndex==4,"手动输入时保持高级编辑器展开");
        factor.Text="23";fast.IsChecked=false;
        Capture("render-advanced");
        Check(expand.Header.ToString()!.Contains("已保存")&&((TextBlock)panel.FindName("RenderSettingsStatus")).Text.Contains("尚未保存")&&
            db.GetRenderPreferences().Speed==RenderSpeed.Quality,"明确区分本次改动与已保存速度");
        Check(factor.IsVisible&&quality.Text.Contains("CQ 18"),"窄窗展开高级参数并显示换算后的 CQ");
        shell.Width=780;Capture("render-wide");
        Press("SaveRenderPreferences");
        Check(quality.Text.Contains("CQ 18")&&db.GetRenderPreferences()==new RenderPreferences(false,23){Route=RenderRoute.Nvenc},
            "关闭流拷贝后单独保存显卡质量");
        route.SelectedIndex=1;
        shell.UpdateLayout();
        Check(!speed.IsVisible&&!cq.IsVisible&&factor.IsVisible,"切换非显卡编码隐藏速度和 CQ，保留 CRF 输入");
        Check(!fast.IsEnabled&&quality.Text.Contains("CRF"),"Vulkan 仍为解码路线");
        route.SelectedIndex=0;
        Press("SaveRenderPreferences");
        Check(fast.IsEnabled&&db.GetRenderPreferences()==new RenderPreferences(false,23),"手选 CPU 保存");
        Press("ResetRenderPreferences");
        Check(route.SelectedIndex==3&&fast.IsChecked==true&&db.GetRenderPreferences().Route==RenderRoute.Standard,
            "恢复默认需明确保存");
        Press("SaveRenderPreferences");
        Check(db.GetRenderPreferences()==RenderPreferences.Default&&db.RenderJobs().Count==0&&db.Control().Intent=="stopped",
            "恢复显卡默认不创建任务、不启动队列");
        shell.Close();app.Shutdown();
    }
    [STAThread]
    static void Main(string[] args){
        if(args is ["--measure-shell"]){MeasureShell();return;}
        if(args is ["--render-prefs-ui"]){RenderPreferencesUi();return;}
        if(args is ["--anich-timing-ui"]){AniChTimingUi();return;}
        if(args is ["--player-timing-ui",var sampleRoot]){PlayerTimingUi(sampleRoot);return;}
        if(args is ["--creator-preview",var root21,var db21,var report21]){
            using var db21copy=new Store(Path.GetFullPath(db21));
            using var capture=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(report21));
            var snapshot=System.Text.Json.JsonSerializer.Deserialize<CreatorDirectory>(capture.RootElement.GetProperty("Snapshot"))!;
            var currentUid=capture.RootElement.GetProperty("Uid").GetInt64();
            var savedPosts=db21copy.NativePosts(currentUid);
            var shows21=db21copy.Shows().Where(s=>!db21copy.MigrationExcluded(s.Id)&&!db21copy.IsShowRemoved(s.Id)).ToArray();
            var names21=NativeAlias.Index(db21copy);
            var rows21=NativeRepairAudit.Build(snapshot,shows21,names21,currentUid,savedPosts);
            foreach(var entry in rows21.Where(r=>r.Status=="目录未见"))Console.WriteLine($"{entry.Title} {entry.OldBvid} {entry.Action}");
            Check(!NativeRepairAudit.Build(snapshot,shows21,names21,currentUid+1,savedPosts).Any(r=>r.Status=="目录未见"),"跨账号回执隔离");
            Check(!NativeRepairAudit.Build(snapshot with {Pages=0},shows21,names21,currentUid,savedPosts).Any(r=>r.Status=="目录未见"),"不完整目录不判定缺稿");
            var queue=CreatorAutoSnapshot.Load(Path.GetFullPath(root21)).WithFresh(db21copy).ApplyLibrary(db21copy);
            var pick=CreatorSelection.Pick(queue.Queue,queue.Titles.Plans,queue.Titles.History,
                DateTimeOffset.Now,false,snapshot,default,null,NativeAlias.Index(db21copy),
                db21copy.NativePosts(capture.RootElement.GetProperty("Uid").GetInt64()));
            Console.WriteLine($"目录 {snapshot.Captured} 排片 {queue.Queue.Items.Length} 候选 {pick.Eligible} {pick.Next?.Title} · {pick.Basis}");
            if(pick.Next is {} row){
                Console.WriteLine($"合集 {snapshot.Seasons.Single(s=>s.Id.ToString()==row.Collection).Title} · {row.Collection}");
                if(db21copy.ConfiguredEncoder() is {} encoder){
                    var samples=VideoCoverFrames.SampleAsync(encoder,row.File).GetAwaiter().GetResult();
                    File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db21))!,"candidate.jpg"),samples[0].Jpeg);
                    Console.WriteLine($"候选视频 {samples.Count()} 张预览");
                }
            }
            return;
        }
        if(args is ["--creator-batch"]){CreatorBatch();return;}
        if(args is ["--flow-live",var keyword]){FlowLive(keyword);return;}
        if(args is ["--animeflow-directory-ui",var cachedRoot]){AnimeFlowDirectoryUi(Path.GetFullPath(cachedRoot));return;}
        if(args is ["--anich-ui",var fixtures,var database,var previewDb543]){
            AniChUi(fixtures,database,previewDb543);return;
        }
#if !PRE_EDITION47
        if(args is ["--edition47-ui" or "--edition47-entry",var fixture47,var encoder47]){
            Console.WriteLine("Edition47 runtime: "+(Store.InstalledVersion??"development"));
            if(args[0]=="--edition47-ui")EditionUi(Path.GetFullPath(fixture47),encoder47);
            else EditionEntryUi(Path.GetFullPath(fixture47),encoder47);
            return;
        }
#endif
#if !PRE_PROOF46
        if(args is ["--proof46-ui" or "--proof46-entry",var fixture46,var worker46,var encoder46]){
            Console.WriteLine("Proof46 runtime: "+(Store.InstalledVersion??"development"));
            if(args[0]=="--proof46-ui")ProofReviewUi(Path.GetFullPath(fixture46),Path.GetFullPath(worker46),encoder46);
            else ProofEntryUi(Path.GetFullPath(fixture46),Path.GetFullPath(worker46),encoder46);
            return;
        }
#endif
#if !PRE_SUB45
        if(args is ["--sub45-ui" or "--sub45-entry",var fixture45,var encoder45]){
            Console.WriteLine("Sub45 runtime: "+(Store.InstalledVersion??"development"));
            if(args[0]=="--sub45-ui")SubEditorUi(Path.GetFullPath(fixture45),encoder45);
            else SubEntryUi(Path.GetFullPath(fixture45),encoder45);
            return;
        }
#endif
#if !PRE_ROUTE44
        if(args is ["--route44-ui" or "--route44-order",var fixture44,var encoder44]){
            Console.WriteLine("Route44 runtime: "+(Store.InstalledVersion??"development"));
            if(args[0]=="--route44-ui")RouteReviewUi(Path.GetFullPath(fixture44),encoder44);
            else RouteOrderUi(Path.GetFullPath(fixture44),encoder44);
            return;
        }
#endif
#if !PRE_LAB43
        if(args is ["--lab43-ui" or "--lab43-ui-run" or "--lab43-ui-cancel",var labHost43,var labEncoder43]){
            Console.WriteLine("Lab43 runtime: "+(Store.InstalledVersion??"development"));
            if(args[0]=="--lab43-ui-cancel")WeekLabCancelUi(Path.GetFullPath(labHost43),labEncoder43);
            else if(args[0]=="--lab43-ui-run")WeekLabRunUi(Path.GetFullPath(labHost43),labEncoder43);
            else WeekLabUi(Path.GetFullPath(labHost43),labEncoder43);
            return;
        }
#endif
#if !PRE_RECEIVE42
        if(args is ["--receive42-ui" or "--receive42-enroll" or "--receive42-history",var weekExamples42,var encoder42]){
            Console.WriteLine("Receive42 runtime: "+(Store.InstalledVersion??"development"));
            var samples=Path.GetFullPath(weekExamples42);
            if(args[0]=="--receive42-ui")ReceiveUi(samples,encoder42);
            else if(args[0]=="--receive42-enroll")EnrollUi(samples,encoder42);
            else ReceiveHistoryUi(samples,encoder42);
            return;
        }
#endif
#if !PRE_HEALTH41
        if(args is ["--health41-ui",var healthUi]){
            Console.WriteLine("Health41 runtime: "+(Store.InstalledVersion??"development"));
            ShelfHealthUi(Path.GetFullPath(healthUi));return;
        }
        if(args is ["--health41-repair",var healthRepair]){
            Console.WriteLine("Health41 runtime: "+(Store.InstalledVersion??"development"));
            RepairHealthUi(Path.GetFullPath(healthRepair));return;
        }
#endif
#if !PRE_WEEK40
        if(args is ["--week40-ui",var ui40]){Console.WriteLine("Week40 runtime: "+(Store.InstalledVersion??"development"));WeekUi(Path.GetFullPath(ui40));return;}
        if(args is ["--week40-sweep",var sweep40]){Console.WriteLine("Week40 runtime: "+(Store.InstalledVersion??"development"));WeekSweepUi(Path.GetFullPath(sweep40));return;}
#endif
#if !PRE_DESK39
        if(args is ["--desk39-play",var play39]){Console.WriteLine("Desk39 runtime: "+(Store.InstalledVersion??"development"));DeskPlay(Path.GetFullPath(play39));return;}
        if(args is ["--desk39-ui",var ui39]){Console.WriteLine("Desk39 runtime: "+(Store.InstalledVersion??"development"));DeskUi(Path.GetFullPath(ui39));return;}
#endif
#if !PRE_SWEEP38
        if(args is ["--sweep38-ui",var ui38]){SweepUi(Path.GetFullPath(ui38));return;}
        if(args is ["--sweep38-author",var author38]){SweepEditorUi(Path.GetFullPath(author38));return;}
#endif
#if !PRE_DRILL37
        if(args is ["--drill37-ui"]){DrillUi();return;}
#endif
#if !PRE_BATCH36
        if(args is ["--batch36-author"]){AuthorUi();return;}
        if(args is ["--batch36-ui",var ff36]){BatchUi(ff36);return;}
#endif
#if !PRE_MIRROR
        if(args is ["--mirror-ui",var mirrorFF]){MirrorUi(mirrorFF);return;}
#endif
#if !PRE_WATCH
        if(args is ["--watch-ui"]){WatchUi();return;}
#endif
#if !PRE_SOURCES
        if(args is ["--shelf-ui"]){ShelfUi();return;}
        if(args is ["--shelf-play",var playEncoder41]){ShelfUi(playEncoder41);return;}
#endif
#if !PRE_BRIDGE
        if(args is ["--resolve-consent",var ff41]){ResolveConsent(ff41);return;}
#endif
        if(args is ["--setup-window",var root40,var current40,var old40,var ff40]){InstallSmoke.Run(root40,current40,old40,ff40);return;}
        if(args is ["--review-window"]){ReviewSmoke.Run();return;}
        if(args is ["--rejoin-window",var file39,var worker39,var stage39,var pid39]){
            ReopenWindow(file39,worker39,int.Parse(stage39),int.Parse(pid39));return;
        }
        if(args is ["--rejoin",var w39,var encoder39]){
            Rejoin(Path.GetFullPath(w39),Path.GetFullPath(encoder39)).GetAwaiter().GetResult();return;
        }
        var sandbox=Path.Combine(Path.GetTempPath(),"xuji-ui-"+Guid.NewGuid().ToString("N"));
        RuntimePaths.TestDirectory=sandbox;
        Check(RuntimePaths.Database==Path.Combine(sandbox,"offline.db"),"isolated WPF data directory");
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        using var store=new Store(RuntimePaths.Database);
        store.EnsureMediaFixture();
        System.Diagnostics.Process? child=null;
        var window=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
        try{
            window.Show();
            var tabs=Find<TabControl>(window).Single();
            void Select(string title){
                tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>t.Header.ToString()==title);
                window.UpdateLayout();
            }
            void Click(string title){
                var b=Find<Button>(window).Single(x=>x.Content?.ToString()==title);
                Check(b.IsEnabled&&b.ActualHeight>0,"enabled "+title);
                b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            }
            Check(store.Control().Intent=="stopped"&&store.Submissions().Count==0,"opening desktop keeps simulation stopped");
            void Capture(string name,Window? surface=null){
                if(!args.Contains("--capture"))return;
                (surface??window).UpdateLayout();
                var screen=(FrameworkElement)(surface??window).Content;
                var offset=VisualTreeHelper.GetOffset(screen);
                var width=(int)Math.Ceiling(screen.ActualWidth+Math.Max(0,offset.X)+screen.Margin.Right);
                var height=(int)Math.Ceiling(screen.ActualHeight+Math.Max(0,offset.Y)+screen.Margin.Bottom);
                var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                // The client area of a dialog inherits the Window background.
                // A standalone RenderTargetBitmap does not paint that ancestor.
                if(surface!=null){
                    var backing=new DrawingVisual();
                    using(var dc=backing.RenderOpen())
                        dc.DrawRectangle(surface.Background??SystemColors.WindowBrush,null,new Rect(0,0,bmp.Width,bmp.Height));
                    bmp.Render(backing);
                }
                bmp.Render(screen);
                var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var output=File.Create(Path.Combine("evidence",name+".png"));png.Save(output);
            }
            var nav=(StackPanel)window.FindName("Navigation");
            var query=(TextBox)window.FindName("PageFilter");
            Console.WriteLine($"Selected {tabs.SelectedIndex}, nav {nav.Children.OfType<Button>().Count()}/{tabs.Items.Count}");
            Check(tabs.SelectedIndex==0&&nav.Children.OfType<Button>().Count()==tabs.Items.Count,"every page has a sidebar destination");
            Check(tabs.Items.OfType<TabItem>().Count(x=>x.Tag is Type&&x.Content==null)>=10,
                "maintenance panels stay unloaded on initial dashboard");
            Check(nav.Children.OfType<Button>().Count(b=>b.Visibility==Visibility.Visible)==7,"only seven everyday destinations before expanding tools");
            Check(nav.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Count()==3,"tools grouped separately from daily operations");
            Check(!Find<TextBlock>(window).Any(t=>t.Text.Contains("模拟受理")||t.Text.Contains("投稿和回执仅供演练")),"home excludes offline submissions and obsolete release notices");
            Capture("workspace-home");
            if(args.Contains("--audit-layout")){
                void PressDesk(string id){
                    var button=(Button)window.FindName(id);
                    Check(button.IsEnabled,"外观与导航控件可用 "+id);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
                }
                void EditDesk(Action<DeskStyleWindow> edit){
                    Exception? issue=null;
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                        var dialog=Application.Current.Windows.OfType<DeskStyleWindow>().Single();
                        try{edit(dialog);}
                        catch(Exception ex){issue=ex;}
                        finally{if(dialog.IsVisible)dialog.DialogResult=false;}
                    }));
                    PressDesk("OpenDeskStyle");
                    if(issue!=null)throw issue;
                }
                void DialogButton(Window dialog,string name)=>Find<Button>(dialog).Single(b=>b.Name==name)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(store.DeskLayout()==new DeskOptions(),"初装外观无额外默认授权");
                PressDesk("PinPage");Select("剪辑与投稿工具");PressDesk("PinPage");
                PressDesk("BackPage");
                Check(tabs.SelectedIndex==0,"后退返回概览");
                PressDesk("ForwardPage");
                Check((tabs.SelectedItem as TabItem)?.Header.ToString()=="剪辑与投稿工具","前进恢复剪辑页");
                Select("工作台");
                EditDesk(dialog=>{
                    Find<RadioButton>(dialog).Single(x=>x.Name=="DeskColor1").IsChecked=true;
                    Find<ComboBox>(dialog).Single(x=>x.Name=="DeskSpacing").SelectedIndex=1;
                    Find<ComboBox>(dialog).Single(x=>x.Name=="DeskStartup").SelectedIndex=4;
                    foreach(var cb in Find<CheckBox>(dialog).Where(c=>c.Name is "DeskFocus" or "DeskOpaque"))cb.IsChecked=true;
                    Find<CheckBox>(dialog).Single(x=>x.Name=="DeskNews").IsChecked=false;
                    DialogButton(dialog,"MovePinDown");
                    dialog.UpdateLayout();
                    Capture("desk-customize",dialog);
                    dialog.Width=450;dialog.Height=510;dialog.UpdateLayout();
                    Capture("desk-customize-compact",dialog);
                    DialogButton(dialog,"SaveDeskLayout");
                });
                using(var read=new Store(RuntimePaths.Database)){
                    var prefs=read.DeskLayout();
                    Check(prefs is {Accent:1,Spacing:1,Opaque:true,Focus:true,ShowNews:false,Startup:"剪辑与投稿工具"}&&
                        prefs.Pins.SequenceEqual(["剪辑与投稿工具","工作台"]),"跨连接持久化配色、密度、固定次序和启动页");
                    Check(store.Control().Intent=="stopped"&&store.Submissions().Count==0,"切换布局不启动任务");
                }
                Check(nav.Children.OfType<Button>().Count()<tabs.Items.Count,"精简导航确实隐藏不常用项");
                Capture("workspace-customized");
                query.Text="备份";Check(nav.Children.OfType<Button>().Count()==1,"精简模式也可搜索维护页");query.Clear();
                EditDesk(dialog=>DialogButton(dialog,"ResetDeskLayout"));
                Check(store.DeskLayout().Accent==1,"取消不保存外观草稿");
                EditDesk(dialog=>{DialogButton(dialog,"ResetDeskLayout");DialogButton(dialog,"SaveDeskLayout");});
                Check(store.DeskLayout()==new DeskOptions()&&nav.Children.OfType<Button>().Count()==tabs.Items.Count,
                    "恢复默认后 39 个原始入口齐全且无重复");
                foreach(var (available,enabled,consent) in new[]{(false,false,true),(true,false,true),(true,true,false),(true,true,true)}){
                    var prompt=new FlowStartWindow("测试账号 · 综合动画",51,50,1,8,"只核对已确认的合集。",available,["本机样片 · Bangumi 401"]){
                        Owner=window,ShowActivated=false,ShowInTaskbar=false,Opacity=0,Height=525};
                    prompt.ContentRendered+=(_,_)=>{
                        var toggle=Find<CheckBox>(prompt).Single(x=>x.Name=="CleanupReplacedDraft");
                        Check(Find<CheckBox>(prompt).Single(x=>x.Name=="ResumeInterruptedFlow")!=toggle,"接续全流程和旧稿清理单独授权");
                        Check(toggle.IsEnabled==available,"cleanup offered only with a manager profile");
                        if(available)toggle.IsChecked=enabled;
                        if(!available)Capture("flow-start",prompt);
                        if(consent)Find<Button>(prompt).Single(x=>Equals(x.Content,"确认并启动")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        else prompt.DialogResult=false;
                    };
                    var start=prompt.ShowDialog();
                    Check(start==consent&&prompt.AllowCleanup==(available&&enabled&&consent),"deletion requires independent consent for this run");
                }
            }
            var home=(HomePanel)window.FindName("Home");
            var guide=Find<Button>(home).First(x=>x.Tag as string=="环境与路径");
            guide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            Check((tabs.SelectedItem as TabItem)?.Header.ToString()=="环境与路径","new user setup opens the tools page");
            query.Text="备份";
            nav.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            Check((tabs.SelectedItem as TabItem)?.Header.ToString()=="备份恢复"&&query.Text=="","search selects the matching destination then resets");
            int layoutFailures=0;
            foreach(var t in tabs.Items.OfType<TabItem>()){
                Select((string)t.Header);
                Check(((FrameworkElement)t.Content).ActualHeight>0,"layout "+t.Header);
                if(args.Contains("--audit-layout")){
                    foreach(var w in new[]{1240,900}){
                        window.Width=w;window.Height=w==900?600:810;window.UpdateLayout();
                        // Grid columns complete their width negotiation on a deferred WPF layout pass.
                        window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                        window.UpdateLayout();
                        string key=$"page-{tabs.SelectedIndex:00}-{w}";
                        var navScroll=(ScrollViewer)window.FindName("NavScroll");
                        var title=(TextBlock)window.FindName("PageTitle");
                        var link=nav.Children.OfType<Button>().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==title.Text);
                        var top=link.TranslatePoint(new Point(),navScroll).Y;
                        if(!link.IsVisible||top< -1||top+link.ActualHeight>navScroll.ActualHeight+1){
                            layoutFailures++;
                            Console.WriteLine($"SIDEBAR {key} {title.Text} {top:F0}+{link.ActualHeight:F0} of {navScroll.ActualHeight:F0}");
                        }
                        var controls=Find<FrameworkElement>(tabs).Where(x=>x is Button or ComboBox or TextBox or DataGrid or CheckBox)
                            .Where(x=>x.IsVisible&&x.TemplatedParent is not ScrollViewer).ToArray();
                        Console.WriteLine($"LAYOUT {key} {t.Header} | {controls.Length} controls, {controls.Count(x=>x.ActualWidth<1||x.ActualHeight<1)} empty");
                        layoutFailures+=controls.Count(x=>x.ActualWidth<1||x.ActualHeight<1);
                        foreach(var item in controls.Where(x=>x.ActualWidth<1||x.ActualHeight<1))
                            Console.WriteLine($"EMPTY {key} {item.GetType().Name} {item.Name} {item.TemplatedParent?.GetType().Name} {(item as ContentControl)?.Content}");
                        foreach(var table in controls.OfType<DataGrid>())
                            foreach(var col in table.Columns.Where(x=>x.Visibility==Visibility.Visible&&x.Header is string)){
                                var text=new TextBlock{Text=(string)col.Header,FontFamily=table.FontFamily,FontSize=table.FontSize,FontWeight=FontWeights.SemiBold};
                                text.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                                if(col.ActualWidth+1<text.DesiredSize.Width+14){
                                    layoutFailures++;
                                    Console.WriteLine($"HEADER {key} {table.Name} {col.Header} {col.ActualWidth:F0} expected {text.DesiredSize.Width+14:F0}");
                                }
                            }
                        foreach(var toggle in nav.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>()){
                            if(toggle.IsChecked!=true)continue;
                            var background=toggle.Template.FindName("Fill",toggle) as Border;
                            if(background?.Background is not SolidColorBrush brush||toggle.Foreground is not SolidColorBrush ink||Math.Abs(brush.Color.G-ink.Color.G)<110)
                                layoutFailures++;
                        }
                        Capture(key);
                    }
                    window.Width=1240;window.Height=810;window.UpdateLayout();
                }
            }
            if(args.Contains("--audit-layout"))Check(layoutFailures==0,$"all sidebar group states, page controls and visible table headers fit ({layoutFailures} problems)");
            Select("队列调度");
            var mode=(ComboBox)window.FindName("ModeChoice");
            var priority=(ComboBox)window.FindName("PriorityChoice");
            mode.SelectedIndex=1;priority.SelectedIndex=2;
            Click("只看计划");Check(store.Dispatch().Mode==WorkMode.Auto&&store.Control().Intent=="stopped","UI preview leaves applied mode intact");
            Check(((TextBlock)window.FindName("RepairSummary")).Text.Contains("缺少受理回执"),"04-21 WPF explicitly distinguishes empty from cleared");
            Capture("workspace-priority");
            var shortBatch=new ShortBatchWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0,Width=720,Height=560};
            try{
                shortBatch.Show();shortBatch.UpdateLayout();
                Check(!((Button)shortBatch.FindName("QueueButton")).IsEnabled&&((CheckBox)shortBatch.FindName("Rights")).IsChecked!=true,"04-24 WPF empty batch never authorizes render");
                Capture("workspace-short",shortBatch);
            }finally{shortBatch.Close();}
            Click("保存模式");Check(store.Dispatch()==new DispatchSettings(WorkMode.Stock,PriorityMode.Gaps)&&store.Control().Intent=="stopped","UI saves mode without launching");
            mode.SelectedIndex=0;priority.SelectedIndex=0;Click("保存模式");
            Select("运行记录");
            var log=(EventLogPanel)window.FindName("LogPanel");
            var filter=(TextBox)log.FindName("LogSearch");var grid=(DataGrid)log.FindName("LogGrid");
            filter.Text="DISPATCH_SETTING";
            Check(grid.Items.Count==2,"event view filters exact task type");
            Click("暂停刷新");
            var latest=new EventRow(99999,DateTimeOffset.UtcNow.ToString("O"),"ENCODER_SETTING",@"C:\demo\file.mp4");
            log.Refresh([latest]);
            Check(grid.Items.Count==2,"paused log keeps visible entries");
            Click("回到最新");
            var detail=(TextBox)log.FindName("LogDetail");
            Check(grid.Items.Count==1&&filter.Text==""&&!detail.Text.Contains("file.mp4")&&detail.Text.Contains("路径已隐藏"),"latest clears event filters and conceals local paths");
            log.Refresh(store.Events());Capture("workspace-events");
            Check(grid.Columns[^1].ActualWidth>=180,"log summary fits a readable column");
            Select("传输进度");Click("仅传输，暂缓新提交");
            Check(store.IsTransferOnly(),"transfer-only button writes durable hold");
            Click("暂停上传");
            Check(store.Pauses().Any(x=>x.Scope=="upload"&&x.Paused),"pause button persists");
            Click("恢复上传");
            Check(store.Control().Intent=="stopped"&&!store.Pauses().Any(x=>x.Paused),"resume scope cannot start queue");
            Select("追番库");var search=(TextBox)window.FindName("Search");
            var shows=(DataGrid)window.FindName("Shows");
            Check(shows.Columns[0].Header.ToString()=="Bangumi ID"&&!shows.Columns.Any(x=>Equals(x.Header,"站点ID")),"Bangumi is the visible identifier");
            Check(!Find<Button>(tabs).Any(x=>Equals(x.Content,"切换上传")||Equals(x.Content,"切换追踪")),"legacy editor does not duplicate watch permissions");
            Click("管理追踪、下载和投稿");
            Check(Find<BangumiWatchPanel>(tabs).Any(),"permission shortcut opens shared watchlist");
            Select("追番库");Click("从 Bangumi 添加");
            Check(Find<BangumiPanel>(tabs).Any(),"adding from the editor opens the Bangumi picker");
            Select("追番库");
            search.Text="no such fixture";Check(shows.Items.Count==0,"library filters missing title");
            search.Text="自制";
            Check(shows.Items.Count==0&&store.Shows().Any(Store.IsOfflineSample)&&
                store.BangumiWatchlist().All(x=>x.Show!="__xuji_media_fixture__"),
                "offline media fixture remains available for tests but does not enter real tracking or account bindings");
            Select("工作台");
            window.Width=900;window.Height=600;window.UpdateLayout();
            Capture("workspace-compact");
            Select("后台渲染");
            var settings=(RenderPreferencesPanel)window.FindName("OutputSettings");
            var expand=(Expander)settings.FindName("RenderSettings");expand.IsExpanded=true;window.UpdateLayout();
            var route=(ComboBox)settings.FindName("RenderRouteChoice");
            route.SelectedIndex=1;Click("保存出片设置");
            Check(store.GetRenderPreferences().Route==RenderRoute.Vulkan,"WPF 04-25 Vulkan selection persisted");
            route.SelectedIndex=2;Click("保存出片设置");
#if PRE_BRIDGE
            const string routeLabel="未连接";
#else
            const string routeLabel="逐条授权";
#endif
            Check(store.GetRenderPreferences().Route==RenderRoute.Resolve&&route.Text.Contains(routeLabel),"WPF 04-25 Resolve not presented as connected");
            Click("填入默认值");Click("保存出片设置");
            Check(route.SelectedIndex==3&&store.GetRenderPreferences()==RenderPreferences.Default&&expand.Header.ToString()!.Contains("自动 CQ 24–26"),
                "WPF 04-25 reset returns to NVENC with adaptive CQ 24–26");
            var crf=(TextBox)settings.FindName("RenderFactor");
            crf.Text="0";Click("保存出片设置");
            Check(store.GetRenderPreferences()==RenderPreferences.Default,"invalid quality ignored");
            crf.Text="23";Click("保存出片设置");
            Check(store.GetRenderPreferences().Factor==23,"user selected quality saved");
            Click("填入默认值");Click("保存出片设置");
            Check(store.GetRenderPreferences().Factor==26,"default quality restored");
            expand.IsExpanded=false;window.UpdateLayout();
            var render=(DataGrid)window.FindName("RenderRows");
            Console.WriteLine("render grid height="+render.ActualHeight);
            var scroll=(ScrollViewer)window.FindName("RenderScroll");
            scroll.ScrollToBottom();window.UpdateLayout();
            Check(scroll.ViewportHeight>70&&(scroll.ScrollableHeight==0||scroll.VerticalOffset>0),"render section scrolls at minimum size");
            Check(render.ActualHeight>=70,"render grid accessible at minimum size");
            void Pump(Func<bool> condition,int seconds=7){
                var until=DateTime.UtcNow.AddSeconds(seconds);
                while(!condition()&&DateTime.UtcNow<until){
                    window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                    Thread.Sleep(15);
                }
            }
            Select("后台接续");
            var resume=(ResumePanel)window.FindName("ResumeBoard");
            Pump(()=>!resume.Busy&&resume.View!=null);
            Check(resume.View is {SameWorker:false,CanRecord:false,Revision:0}&&store.Control().Intent=="stopped","39 WPF stopped process never treated as online");
            Select("投稿准备");Click("刷新成片");
            var post=(PostCheckPanel)window.FindName("PostPanel");
            Check(!((Button)post.FindName("PostCheck")).IsEnabled,"no preflight for missing media");
            Select("迁移预检");
            bool Enabled(string text)=>Find<Button>(window).Single(x=>x.Content?.ToString()==text).IsEnabled;
            Check(!Enabled("合并无冲突项")&&!Enabled("保存核对报告"),"migration requires preview before commit and report");
            {
                var panel=Find<MigrationPanel>(window).Single();
                var sample=Directory.CreateDirectory(Path.Combine(sandbox,"migration-test")).FullName;
                var map=Directory.CreateDirectory(Path.Combine(sample,"02-追番监控")).FullName;
                var pipe=Directory.CreateDirectory(Path.Combine(sample,"01-B站投稿流水线")).FullName;
                File.WriteAllText(Path.Combine(map,"monitor_map.json"),"""{"items":[{"site":"晨风","id":"day","seasonId":101}]}""");
                File.WriteAllText(Path.Combine(pipe,"plan.json"),"""{"plan":[{"seasonId":101,"ep":1},{"seasonId":202,"ep":2}]}""");
                File.WriteAllText(Path.Combine(pipe,"upload_throttle.json"),"""{"consecutive":2}""");
                Check(Enabled("迁移对账"),"40 WPF migration audit accessible");
                Check(Enabled("孤儿复核"),"39 WPF orphan review entry accessible");
                Check(Enabled("本机历史语义"),"WPF 08-47 separate history entry");
                var preview=panel.PreviewFolder(sample);
                Pump(()=>preview.IsCompleted);
                var migrationGrid=Find<DataGrid>(panel).Single();
                var choices=Find<ComboBox>(panel).ToArray();
                Check(preview.IsCompletedSuccessfully&&migrationGrid.Items.Count==2&&Enabled("合并无冲突项")&&store.MigrationLedger().Count==0,"ledger preview summarizes two categories without writing");
                Capture("workspace-ledger");
                choices[0].SelectedIndex=5;choices[1].SelectedItem="权限依据";
                Check(migrationGrid.Items.Count==1&&((MigrationDiff)migrationGrid.Items[0]).Group=="权限依据"&&store.MigrationSemantics().Count==0,"WPF 08-47 semantic preview filtered without migration");
                Capture("workspace-semantic");
                choices[1].SelectedIndex=0;
                choices[0].SelectedIndex=2;
                Check(migrationGrid.Items.Count==1&&((MigrationDiff)migrationGrid.Items[0]).Result=="孤儿","ledger orphan view isolates unknown season");
                choices[0].SelectedIndex=1;choices[1].SelectedItem="计划";
                Check(migrationGrid.Items.Count==3,"ledger category includes orphan warning and both entries");
                var queryBox=Find<TextBox>(panel).First(x=>x.ToolTip!=null);
                queryBox.Text="101";
                Check(migrationGrid.Items.Count==1&&((MigrationDiff)migrationGrid.Items[0]).Group=="计划","ledger search by season at minimum width");
                queryBox.Clear();choices[0].SelectedIndex=4;
                Check(!choices[1].IsEnabled&&migrationGrid.Items.Count==7,"ledger source view independent of category");
                Click("保存核对报告");
                Check(Directory.GetFiles(Path.Combine(RuntimePaths.Data,"reports"),"migration-*.json").Length==1,"ledger saves full report in isolated profile");
            }
            {
                Select("素材盘点");
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                var assetGrid=(DataGrid)window.FindName("AssetRows");
                var mappings=(DataGrid)window.FindName("AssetPlanRows");
                var confirmation=(CheckBox)window.FindName("AssetConfirm");
                var modeText=(TextBlock)window.FindName("AssetMode");
                var outcome=(TextBlock)window.FindName("AssetSummary");
                bool AssetIdle()=>!((Button)window.FindName("AssetStop")).IsEnabled;
                var sourceDir=Directory.CreateDirectory(Path.Combine(sandbox,"素材工作区测试")).FullName;
                const string one="桥北 第三话.mp4",two="桥北 第四话.mkv",keep="轻舟 第01集 IQ.mp4",
                    duplicate="轻舟 第1话 iq (1).mp4",ignore="不处理 第五集.mp4";
                string[] included=[one,two,keep,duplicate];
                foreach(var name in included.Append(ignore))File.WriteAllText(Path.Combine(sourceDir,name),name==duplicate?keep:name);
                var baseline=Directory.GetFiles(sourceDir).ToDictionary(x=>x,x=>MediaEngine.Hash(x));
                void ChooseAssets(params string[] names){
                    assetGrid.UnselectAll();
                    foreach(var name in names)assetGrid.SelectedItems.Add(assetGrid.Items.OfType<AssetPreview>().Single(x=>x.Name==name));
                    window.UpdateLayout();
                }
                void AssetClick(string button){
                    Click(button);Pump(AssetIdle,15);window.UpdateLayout();
                    Check(AssetIdle(),"asset UI completed "+button);
                }
                void ConfirmMove(){
                    Check(!Enabled("确认执行")&&confirmation.IsChecked==false,"WPF asset preview always requires fresh confirmation");
                    confirmation.IsChecked=true;AssetClick("确认执行");
                }
                var loadingFiles=window.ScanAssetFolder(sourceDir);
                Pump(()=>loadingFiles.IsCompleted);
                Check(assetGrid.Items.Count==5&&!Enabled("预览批量改名")&&!Enabled("撤销上一批"),"WPF initial read-only scan");
                var reports=Path.Combine(RuntimePaths.Data,"reports","assets");
                string ExportList(){
                    var prior=Directory.Exists(reports)?Directory.GetFiles(reports,"*.csv"):[];
                    AssetClick("导出操作清单");
                    return File.ReadAllText(Directory.GetFiles(reports,"*.csv").Except(prior).Single());
                }
                ChooseAssets(included);
                var rawReport=ExportList();
                Check(rawReport.Contains(ignore)&&rawReport.Contains("未选保留")&&baseline.All(x=>MediaEngine.Hash(x.Key)==x.Value),"39 WPF read-only report includes unselected file without moving it");
                AssetClick("建立工作副本");
                Check(modeText.Text=="工作副本"&&assetGrid.Items.Count==4,"WPF asset workspace copy: "+outcome.Text);
                var workFolder=store.AssetWorkspaces().Single();
                string Moved(string name)=>Path.Combine(workFolder,name);
                Check(!File.Exists(Moved(ignore))&&!Enabled("建立工作副本"),"WPF unselected material is absent from copy");
                ChooseAssets(one,two);
                Capture("workspace-assets-small");
                AssetClick("预览批量改名");
                Check(mappings.Items.Count==2&&mappings.Items.OfType<AssetMove>().All(x=>x.Digest.Length==64)&&!Enabled("确认执行"),"WPF selected rename preview includes full hashes");
                AssetClick("取消预览");
                Check(store.LastAssetBatch(workFolder)==null&&included.All(x=>File.Exists(Moved(x))),"WPF cancelling rename preview has no file effect");
                ChooseAssets(one,two);AssetClick("预览批量改名");
                var oldW=window.Width;var oldH=window.Height;
                window.Width=1240;window.Height=810;window.UpdateLayout();
                Capture("workspace-asset-rename");
                confirmation.IsChecked=true;
                var plannedReport=ExportList();
                Check(plannedReport.Contains("操作预览")&&plannedReport.Contains(ignore)&&plannedReport.Contains("恢复原名")&&confirmation.IsChecked==false&&File.Exists(Moved(one)),"39 WPF report retains undo map and retires confirmation");
                Capture("workspace-asset-report");ConfirmMove();
                Check(store.LastAssetBatch(workFolder)?.State=="已完成"&&File.Exists(Moved("桥北 第03集.mp4"))&&File.Exists(Moved("桥北 第04集.mkv")),"WPF confirmed batch renamed both copies");
                ChooseAssets(duplicate);AssetClick("预览隔离重复");
                Check(mappings.Items.OfType<AssetMove>().Single().Keeper==keep,"WPF duplicate preview identifies keeper");
                Capture("workspace-asset-isolate");ConfirmMove();
                Check(File.Exists(Moved(keep))&&!File.Exists(Moved(duplicate))&&assetGrid.Items.Count==3,"WPF isolation keeps one verified original");
                AssetClick("打开工作副本");AssetClick("撤销上一批");ConfirmMove();
                Check(File.Exists(Moved(duplicate))&&MediaEngine.Hash(Moved(duplicate))==MediaEngine.Hash(Moved(keep)),"WPF reopen and undo isolation");
                AssetClick("撤销上一批");Capture("workspace-asset-undo");ConfirmMove();
                Check(!Enabled("撤销上一批")&&included.All(n=>MediaEngine.Hash(Moved(n))==baseline[Path.Combine(sourceDir,n)])&&
                    baseline.All(x=>MediaEngine.Hash(x.Key)==x.Value),"WPF undo restores all hashes; source and unselected files unchanged");
                var restoredReport=ExportList();
                Check(restoredReport.Contains("批次记录")&&restoredReport.Contains(ignore)&&baseline.All(x=>MediaEngine.Hash(x.Key)==x.Value),"39 WPF restored report includes prior batches and original exclusions");
                window.Width=oldW;window.Height=oldH;window.UpdateLayout();
            }
            Select("合集修复");
            Check(!Enabled("锁内复查并写入模拟库"),"season write blocked before preview");
            Click("预检");Click("锁内复查并写入模拟库");
            Check(Find<Image>(window).Any(x=>x.Source!=null)&&!Enabled("锁内复查并写入模拟库"),"synthetic season cover decoded after readback");
            Click("预检");Click("确认加入修复队列");Click("刷新修复进度");
            Check(store.Control().Intent=="stopped"&&store.SeasonRepairs().Single() is {State:"待复查",Verified:0}&&!Enabled("确认加入修复队列"),"37 WPF confirmed repair held while stopped");
            Capture("workspace-repair-queue");
            Select("合集核对");Click("刷新排序任务");Click("取消待排序");
            Check(store.PendingOrders().Count==0,"37 WPF empty order history never mutates");
            Select("审核中心");Click("预览");
            Check(Find<TextBlock>(window).Any(x=>x.Text.Contains("先选择受理稿"))&&store.ReviewHistory().Count==0,"review without receipt cannot register");
            var cleanupWindow=new RevisionCleanupWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
            try{
                cleanupWindow.Show();cleanupWindow.UpdateLayout();
                var readOnlyCheck=Find<Button>(cleanupWindow).Single(x=>x.Content?.ToString()=="核对新旧稿");
                readOnlyCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(Find<TextBlock>(cleanupWindow).Any(x=>x.Text.Contains("请选择修订记录"))&&store.CleanupTasks().Count==0,"37 WPF retirement requires a verified revision");
                Capture("workspace-retirement",cleanupWindow);
            }finally{cleanupWindow.Close();}
            Select("清理演练");Click("生成自制样本");Click("刷新预览");
            Check(Enabled("收件分片"),"WPF 08-46 chunk plan reachable");
            var chunkDialog=new ChunkPanel{ShowActivated=false,ShowInTaskbar=false,Opacity=0,Width=600,Height=460};
            try{
                chunkDialog.Show();chunkDialog.UpdateLayout();
                var mins=Find<TextBox>(chunkDialog).Single(x=>!x.IsReadOnly);
                void Do(string title)=>Find<Button>(chunkDialog).Single(x=>x.Content?.ToString()==title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(mins.Text=="360"&&!store.ChunkSettings().Enabled,"WPF 08-46 disabled by default");
                mins.Text="0";Do("启用或更新计划");
                Check(!store.ChunkSettings().Enabled&&Find<TextBox>(chunkDialog).Any(x=>x.Text.Contains("1440")),"WPF 08-46 invalid period rejected before confirmation");
                store.ConfigureChunkPlan(true,9);Do("刷新分片记录");
                Check(mins.Text=="9"&&store.ChunkSettings().Enabled,"WPF 08-46 persisted schedule reloaded");
                Do("取消计划");
                Check(!store.ChunkSettings().Enabled&&store.Control().Intent=="stopped","WPF 08-46 cancel does not start Worker");
                Capture("workspace-chunks",chunkDialog);
            }finally{chunkDialog.Close();}
            var cases=Find<ListBox>(window).Single(x=>x.Items.Count==9);
            cases.SelectedItem=cases.Items.OfType<CleanupItem>().Single(x=>x.Id=="source");
            Check(!Enabled("隔离选中样本")&&!Enabled("恢复选中样本"),"cleanup UI protects source");
            cases.SelectedItem=cases.Items.OfType<CleanupItem>().Single(x=>x.Id=="published");
            Check(Enabled("隔离选中样本")&&!Enabled("恢复选中样本"),"cleanup UI permits verified synthetic case only");
            Select("连续证据");Click("刷新证据");Click("交接历史");
            Check(Find<TextBlock>(window).Any(x=>x.Text.Contains("已确认的交接点")),"08-47.04 WPF history distinguishes handed-off pages");
            Capture("workspace-history");Click("返回待交接");
            Check(Find<TextBlock>(window).Any(x=>x.Text.StartsWith("本机离线队列连续运行")&&x.Text.Contains("不含账号运行时长"))&&
                  !Find<TextBlock>(window).Any(x=>x.Text.Contains("实盘验收通过")),"offline timeline never claims live acceptance");
            Select("备份恢复");Check(Enabled("比较备份与还原"),"40 WPF database compare accessible");
            Click("创建在线备份");
            Pump(()=>Enabled("核验选中快照"));
            Click("核验选中快照");
            Pump(()=>Enabled("核验选中快照"));
            Check(Find<TextBox>(window).Any(x=>x.Text.Contains("核验通过"))&&store.Control().Intent=="stopped","snapshot verified while UI remains stopped");
            Select("发现与差集");Click("载入演示目录");Click("刷新差集");
            var discovered=(DataGrid)window.FindName("DiscoveryGrid");
            Check(discovered.Items.Count==3&&store.Shows().Count==1&&store.Submissions().Count==0,"discovery UI preview has no enrollment or submission side effects");
            Check(discovered.Items.OfType<DiscoveryRow>().Single(x=>x.Id=="DemoDaylight") is {Gaps:"3",Tail:"5",Eligible:0},"discovery UI shows actual gap and tail gated by permissions");
            discovered.SelectedItem=discovered.Items.OfType<DiscoveryRow>().Single(x=>x.Id=="DemoDaylight");
            Click("逐集核对");
            var episodePanel=(EpisodePanel)window.FindName("Episodes");
            var episodes=(DataGrid)episodePanel.FindName("EpisodeRows");
            var scope=(ComboBox)episodePanel.FindName("EpisodeFilter");
            var accountField=(TextBox)episodePanel.FindName("EpisodeAccount");
            Pump(()=>episodes.Items.Count==5);
            Check(!Enabled("去收件（仅准备）")&&episodes.Items.OfType<EpisodePanel.Line>().All(x=>!x.Ready),"WPF stopped episode view cannot enqueue");
            scope.SelectedItem="缺口";
            Check(episodes.Items.OfType<EpisodePanel.Line>().Single().Cell.Episode==3,"WPF real gap excludes tail");
            scope.SelectedItem="新增";
            Check(episodes.Items.OfType<EpisodePanel.Line>().Single().Cell.Episode==5,"WPF real tail excludes internal gap");
            scope.SelectedIndex=0;
            Select("环境与路径");Check(Enabled("媒体工具诊断")&&Enabled("安装核对"),"40 WPF setup actions accessible");
            Click("只读检查");
            var rows=(DataGrid)window.FindName("HealthRows");
            Pump(()=>rows.Items.Count>0);
            Check(rows.Items.Count==8&&store.Control().Intent=="stopped","passive diagnostics do not start queue");
#if !PRE_LAB43
            Select("总览 / 演练任务");
            var labBefore=store.Control();
            bool labOpened=false;
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                var popup=window.OwnedWindows.OfType<WeekLabWindow>().SingleOrDefault();
                if(popup==null)return;
                labOpened=popup.IsVisible&&popup.FindName("WeekLabStart") is Button{IsEnabled:false};
                popup.Close();
            }));
            Click("离线实训…");
            Check(labOpened&&labBefore==store.Control()&&Enabled("离线演练"),"实训快捷入口 · 与模拟队列分开，关闭后保留停机代次");
#endif
            using var primary=new DesktopInstance(RuntimePaths.Database,()=>window.Dispatcher.BeginInvoke(window.RestoreDesktop));
            Check(primary.IsPrimary,"desktop owns session");
            if(args.Length>0&&!args[0].StartsWith("--",StringComparison.Ordinal)){
                var info=new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(args[0])){UseShellExecute=false,CreateNoWindow=true};
                info.ArgumentList.Add("--db");info.ArgumentList.Add(RuntimePaths.Database);
                child=System.Diagnostics.Process.Start(info)!;
                Task.Run(()=>RuntimePaths.Send(RuntimePaths.Database,"status")).GetAwaiter().GetResult();
                Select("总览 / 演练任务");Click("离线演练");
                Pump(()=>store.Control().Intent=="simulation");
                Check(store.Control().Intent=="simulation","UI starts isolated Worker by versioned request");
            }else store.StartDrill();
            var version=store.Control();
            window.WindowState=WindowState.Minimized;
            Pump(()=>window.WindowState==WindowState.Minimized);
            Check(window.WindowState==WindowState.Minimized&&!window.TrayActive&&store.Control()==version,
                "minimize preserves simulation without moving the desktop to a tray");
            if(child!=null){
                var before=store.Events().Count;
                Pump(()=>store.Events().Count>before);
                Check(!child.HasExited&&store.Events().Count>before,"independent Worker continues drill while minimized");
            }
            using(var secondary=new DesktopInstance(RuntimePaths.Database,()=>{})){
                Check(!secondary.IsPrimary,"second instance requests restore");
                Pump(()=>window.IsVisible&&window.WindowState==WindowState.Normal);
            }
            Check(window.IsVisible&&window.WindowState==WindowState.Normal&&!window.TrayActive&&store.Control()==version,
                "reopen restores the minimized original window and generation");
            var packaged=Array.IndexOf(args,"--package-test");
            if(packaged>=0||args.Contains("--media-ui")){
                if(packaged>=0)Check(Store.InstalledVersion==args[packaged+1],"using release assemblies extracted from the MSI");
                Select("目录监测");
                var watcher=(CatalogWatchPanel)window.FindName("CatalogBoard");
                var watchRows=(DataGrid)watcher.FindName("CatalogRows");
                var folder=Directory.CreateDirectory(Path.Combine(sandbox,"订阅目录")).FullName;
                void WriteSnapshot(int last){
                    var captured=DateTimeOffset.UtcNow.AddSeconds(last-15);
                    var weekday=((int)captured.ToOffset(TimeSpan.FromHours(8)).DayOfWeek+6)%7+1;
                    var entry=new SiteDetail("NewsA","演练 · 夜班",1,"日本",weekday,"ok",Enumerable.Range(1,last).ToArray(),[1],[],[],[]);
                    var catalog=new SiteScan("Night","main",captured,[1,2,3,4,5,6,7],[entry]);
                    File.WriteAllText(Path.Combine(folder,"detail-NewsA-1.json"),System.Text.Json.JsonSerializer.Serialize(entry));
                    File.WriteAllText(Path.Combine(folder,"catalog.json"),System.Text.Json.JsonSerializer.Serialize(catalog));
                }
                WriteSnapshot(3);
                watcher.SetFolder(folder);
                ((TextBox)watcher.FindName("CatalogSite")).Text="Night";
                ((TextBox)watcher.FindName("CatalogInterval")).Text="10";
                var agreement=(CheckBox)watcher.FindName("CatalogConsent");
                Check(!Enabled("开始监测"),"catalog monitoring requires explicit local selection");
                agreement.IsChecked=true;
                Pump(()=>Enabled("开始监测"));
                Click("开始监测");
                Pump(()=>watchRows.Items.OfType<CatalogWatch>().Any(x=>x.State=="已更新"),12);
                Check(watchRows.Items.OfType<CatalogWatch>().Single().LastGood!=null&&!store.Shows().Any(x=>x.Id=="NewsA")&&
                    !store.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Id=="NewsA"),"worker reads full catalog and fast lane, new show gets no permissions");
                Capture("workspace-catalog");
                var beforeUpdate=store.CatalogWatches().Single().LastGood;
                window.WindowState=WindowState.Minimized;WriteSnapshot(5);
                Pump(()=>store.CatalogWatches().Single().LastGood>beforeUpdate,17);
                Check(window.WindowState==WindowState.Minimized&&!window.TrayActive&&store.Control()==version&&
                    store.Discoveries(DateTimeOffset.UtcNow).Single(x=>x.Id=="NewsA").Tail=="2,3,4,5",
                    "independent worker ingests changed episodes on interval while minimized");
                window.RestoreDesktop();Pump(()=>window.WindowState==WindowState.Normal);window.UpdateLayout();
                Click("查看差集");
                Check(discovered.Items.OfType<DiscoveryRow>().Single(x=>x.Id=="NewsA").Source=="5 / 5","catalog navigation refreshes discovery rows");
                Select("目录监测");
                Pump(()=>Enabled("停止监测"));Click("停止监测");
                Pump(()=>watchRows.Items.OfType<CatalogWatch>().Any(x=>x.State=="已停止"));
                Check(!store.CatalogWatches().Single().Active&&store.Discoveries(DateTimeOffset.UtcNow).Any(x=>x.Id=="NewsA"),"catalog stop keeps prior discovery and prevents new polls");
                var titleTime=DateTimeOffset.UtcNow.AddMinutes(-3);
                var baseName=new SiteDetail("Translate","暗机",1,"日本",3,"ok",[1,2],[1,2],[],[],[]);
                void RenameFromSite(int seconds,string title){
                    var change=new SiteScan("Names","main",titleTime.AddSeconds(seconds),[1,2,3,4,5,6,7],[baseName with{Title=title}]);
                    store.RecordScan(change,DateTimeOffset.UtcNow);
                }
                RenameFromSite(0,"暗机");
                store.ConfirmDiscovery("Names","Translate",1,DateTimeOffset.UtcNow);
                store.UpsertLibraryShow("Translate","暗机","自定片名",["原译名"],"801");
                foreach(var fieldKey in new[]{"tracking","download","upload"})store.SetPermission("Translate",fieldKey,true);
                RenameFromSite(20,"黑暗机器");RenameFromSite(60,"黑暗机器");
                Select("名称记录");
                var titleBoard=(TitleHistoryPanel)window.FindName("TitleBoard");
                var titleGrid=(DataGrid)titleBoard.FindName("TitleHistoryGrid");
                Pump(()=>titleGrid.Items.Count>=2);
                var renamed=titleGrid.Items.OfType<TitleEvidence>().Single(x=>x.Id=="Translate"&&x.State=="已学习");
                titleGrid.SelectedItem=renamed;
                Pump(()=>((TextBlock)titleBoard.FindName("ProtectedTitleList")).Text.Contains("原译名"));
                Check(((TextBlock)titleBoard.FindName("ProtectedTitleList")).Text.Contains("自定片名")&&renamed.Before=="暗机","WPF rename history and local aliases preserved");
                window.Width=1240;window.Height=810;window.UpdateLayout();
                Capture("workspace-titles");Click("核对名称与绑定");
                Check(((DataGrid)window.FindName("Shows")).SelectedItem is ShowRow {Id:"Translate",Season:"801",Site:"黑暗机器",Local:"自定片名"},"WPF exact ID returns to same library row, collection preserved");
                Click("查看名称记录");Pump(()=>titleGrid.Items.Count==2);
                Check(titleGrid.Items.OfType<TitleEvidence>().All(x=>x.Id=="Translate"),"WPF library to exact history");
                RenameFromSite(90,"黑暗机器 第二季");
                var protectedFiles=store.ProtectInventory([
                    new AssetPreview("暗机 第1集.mp4",3,"改名","改名预览"),
                    new AssetPreview("黑暗机器 第二季 第1集.mp4",3,"改名","改名预览"),
                    new AssetPreview("自定片名 第2集.mp4",3,"改名","改名预览"),
                    new AssetPreview("其他 第2集.mp4",3,"正常","名称一致")]);
                Check(protectedFiles.Take(3).All(x=>x.Protection!=""&&x.Target=="")&&protectedFiles.Last().Protection==""&&
                    store.Shows().Single(x=>x.Id=="Translate").Site=="黑暗机器","pending season and aliases protected against mistaken relabel");
                store.SetPermission("Translate","tracking",false);
                var encoder=packaged>=0?args[packaged+2]:args[Array.IndexOf(args,"--media-ui")+1];
                store.ConfigureEncoder(encoder);
                Select("后台渲染");Click("生成样片并入队");
                Pump(()=>store.RenderJobs().Count==1);
                Check(store.RenderJobs().Count==1,"desktop button generates media and schedules one job");
                Pump(()=>store.RenderJobs().Single().State=="completed");
                var product=store.RenderJobs().Single();
                Check(product.State=="completed"&&File.Exists(product.Output),"packaged Worker renders a playable local sample");
                var media=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
                var info=Task.Run(()=>media.Probe(product.Output)).GetAwaiter().GetResult();
                Check(product.SourceHash!=product.TailHash&&info.Audio&&info.Duration>=1.9&&info.Width>0,"packaged output has audio, video and both segments");
                Console.WriteLine($"OUTPUT {info.Width}x{info.Height} {info.Duration:F3}s audio={info.Audio}");
                File.Copy(product.Output,Path.Combine("evidence","workspace-verified.mp4"),true);
                Check(store.Submissions().Count==0,"rendering alone does not submit");
                var details=new RenderDetails(product){ShowActivated=false,ShowInTaskbar=false,Opacity=0};
                try{
                    details.Show();details.UpdateLayout();
                    var verify=Find<Button>(details).Single(x=>x.Content?.ToString()=="验证本机成片");
                    verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    bool Verified()=>Find<TextBlock>(details).Any(x=>x.Text.Contains("验证通过：成片"));
                    Pump(Verified);
                    Check(Verified(),"render details verifies actual file asynchronously");
                    var reuse=Find<Button>(details).Single(x=>x.Content?.ToString()=="复核复用条件");
                    reuse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    bool Reused()=>Find<TextBlock>(details).Any(x=>x.Text.Contains("复核通过：可复用"));
                    Pump(Reused);Check(Reused(),"04-23 render details verifies recipe and source bytes");
                    Capture("workspace-reuse",details);
                    var inspectDeep=Find<Button>(details).Single(x=>x.Content?.ToString()=="深度验片");
                    inspectDeep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    bool Deep()=>Find<TextBlock>(details).Any(x=>x.Text.StartsWith("验片通过："));
                    Pump(Deep,22);Check(Deep()&&store.Submissions().Count==0,"39 WPF deep verification checks real media without posting");
                    Capture("workspace-deep",details);
                    var toggleLock=Find<Button>(details).Single(x=>x.Content?.ToString()=="锁定渲染");
                    toggleLock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(store.RenderLocked(product.Id),"04-23 WPF persistent lock");
                    toggleLock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(!store.RenderLocked(product.Id),"04-23 WPF explicit unlock");
                }finally{details.Close();}
                Pump(()=>render.Items.OfType<RenderJob>().Any(x=>x.Id==product.Id&&x.State=="completed"));
                render.SelectedItem=render.Items.OfType<RenderJob>().Single(x=>x.Id==product.Id);
                Click("投稿前检查");
                Check((tabs.SelectedItem as TabItem)?.Header.ToString()=="投稿准备","completed render opens selected draft");
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                Click("刷新成片");Click("本机预检");
                var findings=(DataGrid)post.FindName("PostFindings");
                Pump(()=>findings.Items.Count>=14);
                Console.WriteLine("POST "+((TextBlock)post.FindName("PostStatus")).Text+" rows="+findings.Items.Count);
                Check(findings.Items.OfType<PostFinding>().Any(x=>x.Field=="三项权限"&&x.Status=="阻止")&&
                    findings.Items.OfType<PostFinding>().Any(x=>x.Status=="未接通")&&!store.Submissions().Any(),"UI preflight exposes missing permission and disconnected platform");
                Capture("workspace-preflight");
                Check(((Button)post.FindName("PostPreview")).IsEnabled,"browser preview available after preflight");
                ((TextBox)post.FindName("PostTitle")).Text="合成样片";
                Check(!((Button)post.FindName("PostPreview")).IsEnabled,"browser preview invalidated by editing");
                foreach(var unexpected in new[]{false,true}){
                    var browser=new CreatorPreview(new PostDraft(12,1,2,unexpected?"A\nB":"合成 <标题> & 示例","16",
                        "文本\r\n</textarea>","甲,乙","自制","","16","15",true)){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
                    try{
                        browser.Show();
                        Pump(()=>browser.InitialCheck?.IsCompleted==true,35);
                        var read=browser.InitialCheck;
                        if(read?.IsFaulted==true)throw read.Exception!;
                        Check(read?.IsCompletedSuccessfully==true&&read.Result.SequenceEqual(unexpected?new[]{"标题"}:Array.Empty<string>()),
                            unexpected?"browser catches title normalization mismatch":"browser reads nine fields including literal markup and CRLF");
                    }finally{browser.Close();}
                }
                Check(findings.Items.Count==0,"editing the form immediately retires prior results");
                TextBox Field(string key)=>(TextBox)post.FindName("Post"+key);
                Field("Account").Text="789";Field("Title").Text="合成样片";
                Field("Season").Text="1";Field("Episode").Text="1";Field("Collection").Text="55";
                Field("Category").Text="16";Field("Tags").Text="演示,样片";Field("Description").Text="本机自制样片";
                var consent=(CheckBox)post.FindName("PostRights");
                consent.IsChecked=true;
                Click("保存本机草稿");
                Pump(()=>post.IsEnabled);
                Check(store.LoadDraft(product.Id,"789") is {Title:"合成样片",Account:"789",Rights:false},"WPF draft saved without publishing consent");
                Field("Title").Text="临时编辑";
                Click("恢复草稿");Pump(()=>post.IsEnabled);
                Check(Field("Title").Text=="合成样片"&&consent.IsChecked==false&&!store.Submissions().Any(),"WPF restore clears rights and never submits");
                window.Width=1240;window.Height=810;window.UpdateLayout();
                Capture("workspace-draft");
                Field("Account").Text="790";
                Check(Field("Title").Text==""&&!Field("Title").CanUndo&&Field("Tags").Text==""&&!Enabled("表单回读演练"),"WPF UID change removes old form and undo buffer");
                Click("恢复草稿");Pump(()=>post.IsEnabled);
                Check(Field("Title").Text=="","WPF other UID cannot restore old form");
                Field("Title").Text="第二份样片";Click("保存本机草稿");Pump(()=>post.IsEnabled);
                Check(store.LoadDraft(product.Id,"790")?.Title=="第二份样片"&&store.LoadDraft(product.Id)==null,"WPF second UID and anonymous draft isolated");
                Click("退出当前身份");
                Check(Field("Title").Text==""&&Field("Account").Text==""&&findings.Items.Count==0,"WPF sign out clears draft and findings");
                Field("Account").Text="789";Click("恢复草稿");Pump(()=>post.IsEnabled);
                Check(Field("Title").Text=="合成样片","WPF original UID retained own draft");
                Click("本机预检");Click("取消预检");Pump(()=>Enabled("本机预检"));
                Check(findings.Items.Count==0&&!Enabled("表单回读演练"),"WPF cancelled check cannot bring back preview");
                using(var close=new CancellationTokenSource()){
                    var sample=store.LoadDraft(product.Id,"789")!;
                    var browser=new CreatorPreview(sample,close.Token){Opacity=0,ShowInTaskbar=false,ShowActivated=false};
                    browser.Show();close.Cancel();Pump(()=>!browser.IsVisible);
                    Check(!browser.IsVisible&&browser.InitialCheck?.IsCompletedSuccessfully!=true,"WPF cancelled preview closes without late approval");
                }
                Click("去档案查重");
                var gate=(ArchiveGatePanel)window.FindName("ArchiveGateView");
                Check(((TabItem)tabs.SelectedItem).Header.ToString()=="档案查重"&&
                    ((TextBox)gate.FindName("ArchiveGateAccount")).Text=="789"&&((TextBox)gate.FindName("ArchiveGateSite")).Text==product.Show&&
                    ((TextBox)gate.FindName("ArchiveGateSeason")).Text=="1"&&((TextBox)gate.FindName("ArchiveGateEpisode")).Text=="1"&&
                    ((TextBox)gate.FindName("ArchiveGateCollection")).Text=="55"&&!((Button)gate.FindName("ArchiveGateCheck")).IsEnabled,
                    "WPF archive prefill uses public identity, requires evidence before lookup");
                Capture("workspace-gate");
                Click("去汇总分页");
                var collector=(CapturePanel)window.FindName("CaptureViewPanel");
                var collectorUid=(TextBox)collector.FindName("CaptureUid");
                var collected=(DataGrid)collector.FindName("CaptureTable");
                Check(collectorUid.Text=="789"&&!Enabled("查重选中集"),"WPF carries account from draft to collection desk");
                ((TextBox)collector.FindName("CaptureCount")).Text="1";
                Click("新建轮次");Pump(()=>Enabled("导入稿件页"));
                var atPage=DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
                string Csv(string file,string content){
                    string path=Path.Combine(sandbox,file+".csv");
                    File.WriteAllText(path,content);return path;
                }
                var file1=Csv("page1",CaptureImport.PageHeader+$"\n789,{atPage},1,2,3,101,BV0000000101,{product.Show},1,1,55,0");
                var file2=Csv("page2",CaptureImport.PageHeader+$"\n789,{atPage},2,2,3,102,BV0000000102,{product.Show},1,2,55,-30\n789,{atPage},2,2,3,107,BV0000000107,{product.Show},1,7,55,0");
                var setFile=Csv("members",CaptureImport.CollectionHeader+$"\n789,{atPage},55,{product.Show},1,2,1,107\n789,{atPage},55,{product.Show},1,2,2,101");
                var reading=collector.ImportFiles([file2,file1],false,false);
                Pump(()=>reading.IsCompleted);
                Check(!Enabled("导出核对清单")&&collected.Items.Count==0,"WPF incomplete collection evidence blocks summary export");
                reading=collector.ImportFiles([setFile],true,false);Pump(()=>reading.IsCompleted);
                Check(Enabled("导出核对清单")&&collected.Items.Count==3,"WPF complete evidence shows all rows: "+((TextBlock)collector.FindName("CaptureHint")).Text);
                var onlyIssues=Find<CheckBox>(collector).Single(x=>x.Content?.ToString()=="只看未入集或错序");
                onlyIssues.IsChecked=true;
                Check(collected.Items.Count==2&&collected.Items.OfType<CapturePosition>().All(x=>x.Action=="位置不符"),"WPF filters only misordered public episodes");
                onlyIssues.IsChecked=false;
                Capture("workspace-archive-pages");
                collectorUid.Text="790";
                Check(!Enabled("导出核对清单")&&collected.Items.Count==0,"WPF account change clears archive evidence");
                collectorUid.Text="789";Click("载入本轮");Pump(()=>Enabled("导出核对清单"));
                collected.SelectedIndex=0;Click("查重选中集");
                Pump(()=>((DataGrid)gate.FindName("ArchiveGateRows")).Items.Count>0);
                Check(((TextBox)gate.FindName("ArchiveGateEpisode")).Text=="1"&&Enabled("用本轮查重"),"WPF row drilldown populates and checks target");
                Click("用本轮查重");
                Pump(()=>((DataGrid)gate.FindName("ArchiveGateRows")).Items.Count>0);
                Check(((TextBlock)gate.FindName("ArchiveGateStatus")).Text.Contains("已有公开稿")&&!store.Submissions().Any(),"WPF direct lookup detects published duplicate without submission");
                Capture("workspace-archive-checked");
                Select("投稿准备");post.SelectJob(product.Id);
                Field("Account").Text="789";Click("恢复草稿");Pump(()=>post.IsEnabled);
                Click("本机预检");Pump(()=>Enabled("本机预检"));
                Check(findings.Items.OfType<PostFinding>().Any(x=>x.Field=="本轮档案查重"&&x.Status=="阻止"&&x.Reason.Contains("已有公开稿")),"WPF draft checks current archive for identical episode");
                var archived=Path.Combine(sandbox,"public-records.json");
                var checkedSession=store.CurrentCapture("789")!;
                store.ExportCapture(checkedSession,archived);
                var round=store.BeginCapture("789",1);
                Pump(()=>findings.Items.Count==0);
                Check(findings.Items.Count==0&&!Enabled("表单回读演练"),"WPF new round invalidates preflight");
                var time2=DateTimeOffset.UtcNow;
                round=store.SaveCapturePage(round,new("789",time2,1,1,2,[new(101,"BV0000000101",product.Show,1,1,"55","public"),new(107,"BV0000000107",product.Show,1,7,"55","public")]));
                store.SaveCaptureCollection(round,new("789",time2,"55",product.Show,1,1,[107]));
                Select("档案汇总");collectorUid.Text="789";Click("载入本轮");Pump(()=>Enabled("导出核对清单"));
                var differences=(DataGrid)collector.FindName("CaptureChanges");
                Check(differences.Items.OfType<CaptureDelta>().Any(x=>x.Kind=="移出合集"&&x.Aid==101)&&differences.Items.OfType<CaptureDelta>().Any(x=>x.Manual&&x.Aid==102),"WPF removed member is not a missing archive");
                Capture("workspace-changes");
                Select("投稿准备");window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                Field("Description").Text="password=DEMO_MARKER_NEVER_RECORD";
                Click("保存本机草稿");Pump(()=>post.IsEnabled);Click("本机预检");
                store.ExportCapture(store.CurrentCapture("789")!,Path.Combine(sandbox,"clean.json"));
                Check(!Enabled("表单回读演练")&&!store.Events().Any(x=>x.Detail.Contains("DEMO_MARKER"))&&
                    !File.ReadAllText(Path.Combine(sandbox,"clean.json")).Contains("DEMO_MARKER")&&
                    !store.LoadDraft(product.Id,"789")!.Description.Contains("DEMO_MARKER"),"WPF sensitive fixture absent from persisted draft, logs and archive export");
                Click("退出当前身份");
                Check(collectorUid.Text==""&&((TextBox)gate.FindName("ArchiveGateAccount")).Text==""&&differences.Items.Count==0,"WPF identity exit clears both archive workspaces");
                Select("后台渲染");
                store.SetTransferOnly(false);store.SetPermission(product.Show,"upload",true);
                store.BindDelivery(product.Id,1,1);
                Pump(()=>store.Deliveries().Single().State=="回读一致");
                Check(store.Deliveries().Single().State=="回读一致"&&store.Submissions().Count==1,"package isolated submit and readback once");
                var table=(DataGrid)window.FindName("DeliveryRows");
                Pump(()=>table.Items.OfType<Delivery>().Any(x=>x.State=="回读一致"));
                table.SelectedIndex=0;Click("预览选中稿件所在季");
                Check(((TabItem)tabs.SelectedItem).Header.ToString()=="合集核对","cross-page workflow opens season review");
                Select("工作台");window.Width=1240;window.Height=810;window.UpdateLayout();
                Capture("workspace-result");
                Select("每日投稿统计");
                var stats=Find<DataGrid>(window).Single();
                Pump(()=>stats.Items.Count==1);
                Check(stats.Items.OfType<ReceiptLine>().Single() is {Accepted:true,Published:false},"WPF daily summary distinguishes acceptance and publication");
                Click("公开\n0");Check(stats.Items.Count==0,"published filter excludes unverified");
                Click("受理\n1");Check(stats.Items.Count==1,"accepted filter restores receipt");
                Capture("workspace-receipts");
                Pump(()=>store.SeasonRepairs().Single().State=="回读一致",15);
                Select("合集修复");Click("刷新修复进度");
                Check(Find<TextBlock>(window).Any(x=>x.Text.Contains("回读一致")&&x.Text.Contains("已核 4/4")),"37 WPF background repair four confirmed members");
                Check(Find<TextBlock>(window).Any(x=>x.Text.Contains("最终回读一致"))&&!Find<TextBlock>(window).Any(x=>x.Text.Contains("尚未完成回读")),"37 WPF obsolete registration message cleared at final confirmation");
                Capture("workspace-repair-complete");
                Select("清理演练");Click("核对自制成片");
                var outputs=Find<ListBox>(window).Single(x=>x.DisplayMemberPath=="Label");
                Pump(()=>outputs.Items.Count==1);
                outputs.SelectedIndex=0;
                Check(outputs.SelectedItem is CleanupItem {CanHold:false,CanRestore:false}&&!Enabled("隔离选中样本"),"37 WPF independent receipt alone cannot isolate a render");
                store.PublishSample(product.Id);
                var samplePreview=store.SampleSnapshot(product.Id);
                store.QueueSampleOrder(product.Id,samplePreview,store.Control().Generation);
                Pump(()=>store.PendingOrders().First().Status=="回读一致",12);
                Select("合集核对");Click("刷新排序任务");
                Check(((ComboBox)window.FindName("OrderHistory")).SelectedItem is PendingOrder {Status:"回读一致"},"37 WPF persistent order readback from Worker");
                var verifiedText=((TextBlock)window.FindName("CollectionSummary")).Text;
                Check(verifiedText.Contains("回读一致")&&!verifiedText.Contains("重新核对")&&((DataGrid)window.FindName("CollectionRows")).Items.OfType<MembershipPreview>().Single().Current==1,"37 WPF refresh uses exact saved order preview rather than a stale screen");
                Capture("workspace-order-verified");
                store.RequestSeasonAudit(product.Id);
                Pump(()=>store.SeasonAudits().Any(x=>x.Status=="全序一致"),10);
                Select("清理演练");Click("核对自制成片");
                Pump(()=>outputs.Items.Count==1);outputs.SelectedIndex=0;
                Check(outputs.SelectedItem is CleanupItem {CanHold:true}&&Enabled("隔离选中样本"),"37 WPF verified published sorted render enables reversible hold: "+(outputs.SelectedItem as CleanupItem)?.Reason);
                Capture("workspace-output-hold");
                var held=store.MoveGeneratedOutput((CleanupItem)outputs.SelectedItem,false);
                Click("核对自制成片");Pump(()=>outputs.Items.Count==1);outputs.SelectedIndex=0;
                Check(held.ReleasedBytes==0&&!Enabled("隔离选中样本")&&Enabled("恢复选中样本"),"37 WPF held render restores only, zero reclaimed bytes");
                store.MoveGeneratedOutput((CleanupItem)outputs.SelectedItem,true);
                Check(File.Exists(product.Output)&&MediaEngine.Hash(product.Output)==held.Hash,"37 WPF restored output hash matches");
                var now=DateTimeOffset.UtcNow;
                store.ConfirmDiscovery("Sample","DemoDaylight",2,now);
                store.SetPermission("DemoDaylight","tracking",true);store.SetPermission("DemoDaylight","download",true);
                Select("下载等待");
                var waiting=Find<DataGrid>(window).Single();
                Pump(()=>waiting.Items.Count==2);
                Check(waiting.Items.Count==2,"WPF download wait lists two current gaps");
                Capture("workspace-waiting");
                var selected=store.DiscoveryQueue(now).Where(g=>g.Id=="DemoDaylight").ToArray();
                var drop=Directory.CreateDirectory(Path.Combine(sandbox,"inbox")).FullName;
                store.SetFullCompletion("DemoDaylight",true);
                var batch=store.BeginCapture("988",1);
                batch=store.SaveCapturePage(batch,new("988",now,1,1,3,[
                    new(401,"BV0000000401","DemoDaylight",2,1,"58","0"),
                    new(402,"BV0000000402","DemoDaylight",2,2,"58","review"),
                    new(404,"BV0000000404","DemoDaylight",2,4,"58","0")]));
                batch=store.SaveCaptureCollection(batch,new("988",now,"58","DemoDaylight",2,1,[401]));
                Select("逐集进度");Pump(()=>accountField.IsEnabled&&episodes.Items.Count==5);
                accountField.Text="988";
                Check(!Enabled("导出所示集")&&episodes.Items.Count==0,"WPF account change removes prior episode evidence");
                Click("刷新逐集表");Pump(()=>episodes.Items.Count==5);
                Check(episodes.Items.OfType<EpisodePanel.Line>().Single(x=>x.Cell.Episode==4) is {Cell.Membership:"公开未入集",Plan:"本地复用"},"WPF joins current archive and full completion without inventing membership");
                Capture("workspace-episodes");
                Click("整部缺集去收件");
                Pump(()=>((TabItem)tabs.SelectedItem).Header.ToString()=="批量收件");
                var fullOptions=Find<DataGrid>(window).Single(x=>x.Name=="InboxOptions");
                Check(fullOptions.SelectedItems.Count==2&&store.Inbox().Count==0&&!Find<CheckBox>(window).Single(x=>x.Content?.ToString()=="出片后绑定模拟投稿").IsEnabled,"WPF full season selects exactly missing materials without enrolling");
                Capture("workspace-full-handoff");
                Select("逐集进度");Pump(()=>accountField.IsEnabled&&episodes.Items.Count==5);
                if(accountField.Text!="988"){accountField.Text="988";Click("刷新逐集表");Pump(()=>episodes.Items.Count==5);}
                scope.SelectedItem="未入集或错序";
                Check(episodes.Items.Count==1,"WPF collection issue filter");
                scope.SelectedItem="可收件";episodes.SelectAll();
                Check(episodes.SelectedItems.Count==2&&Enabled("去收件（仅准备）"),"WPF only current uncovered episodes selectable");
                var key=new EpisodeTarget("Sample","DemoDaylight",2,"988");
                var ticket=store.PrepareEpisodePick(store.ReadEpisodeWork(key).Stamp,[3,5]);
                Click("去收件（仅准备）");
                Pump(()=>((TabItem)tabs.SelectedItem).Header.ToString()=="批量收件");
                var preset=Find<DataGrid>(window).Single(x=>x.Name=="InboxOptions");
                Check(preset.SelectedItems.Count==2&&store.Inbox().Count==0&&Enabled("选择收件目录与尾段")&&
                    !Find<CheckBox>(window).Single(x=>x.Content?.ToString()=="出片后绑定模拟投稿").IsEnabled,"WPF batch handoff is preselection only, posting disabled");
                Capture("workspace-handoff");
                store.SaveCaptureCollection(batch,new("988",now,"58","DemoDaylight",2,2,[401,404]),true);
                bool refused=false;
                try{store.WatchInbox(selected,drop,product.Tail,false,store.Control().Generation,ticket);}
                catch(InvalidOperationException ex){refused=ex.Message.Contains("档案");}
                Check(refused&&!store.Inbox().Any(),"episode handoff rechecks archive inside final transaction");
                var confirmed=store.PrepareEpisodePick(store.ReadEpisodeWork(key).Stamp,[3,5]);
                var identifiers=store.WatchInbox(selected,drop,product.Tail,false,store.Control().Generation,confirmed);
                Select("批量收件");Click("刷新可接收集");
                var inbox=Find<DataGrid>(window).Single(x=>x.Name=="InboxRows");
                Check(inbox.Items.Count==2&&Find<DataGrid>(window).Single(x=>x.Name=="InboxOptions").Items.Count==0,"inbox current watches not duplicated in options");
                inbox.SelectedItem=inbox.Items.OfType<InboxItem>().Single(i=>i.Gap.Episode==5);
                Click("撤销选中等待");
                var options=Find<DataGrid>(window).Single(x=>x.Name=="InboxOptions");
                Check(options.Items.Count==1&&store.Inbox().Count(i=>i.Status=="已取消")==1,"inbox cancellation releases only chosen episode");
                options.SelectedIndex=0;
                Check(Enabled("选择收件目录与尾段"),"inbox selection enables local file picker");
                Capture("workspace-inbox");
                var next=store.Inbox().Single(x=>x.Gap.Episode==3);
                Select("逐集进度");Pump(()=>episodes.Items.Count>0&&accountField.IsEnabled);
                scope.SelectedIndex=0;
                Check(episodes.Items.OfType<EpisodePanel.Line>().Single(x=>x.Cell.Episode==3) is {Ready:false,Cell.Rendered:false,Intake:"已有任务"},"WPF sees pending intake before material arrives");
                File.Copy(product.Source,next.ExpectedPath);
                Pump(()=>store.RenderJobs().Any(x=>x.Show=="DemoDaylight"&&x.State=="completed"),30);
                Check(store.Intakes().SingleOrDefault() is {State:"ready",Episode:3,Bind:false}&&store.RenderJobs().Count(x=>x.State=="completed")==2&&store.Submissions().Count==1,
                    "inbox drop to real rendered second episode without automatic post");
                Pump(()=>episodes.Items.OfType<EpisodePanel.Line>().Any(x=>x.Cell.Episode==3&&x.Cell.Rendered),15);
                Check(episodes.Items.OfType<EpisodePanel.Line>().Single(x=>x.Cell.Episode==3) is {Cell.Local:true,Cell.Rendered:true,Ready:false},"WPF real render is reflected on same-season episode table");
                Capture("workspace-episode-render");
                Select("投稿准备");post.SelectJob(store.RenderJobs().Single(x=>x.Show=="DemoDaylight"&&x.State=="completed").Id);
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                Click("从正片取封面");Pump(()=>Enabled("本机预检"),25);
                Check(File.Exists(Field("Cover").Text)&&Field("Cover").Text.EndsWith(".jpg"),"WPF source frame assigned to draft: "+((TextBlock)post.FindName("PostStatus")).Text);
                Check(((Image)post.FindName("PostStill")).Source!=null,"WPF source cover thumbnail is decoded");
                Capture("workspace-cover");
                Select("追番库");search.Text="";
                Pump(()=>shows.Items.OfType<ShowRow>().Any(x=>x.Id=="DemoDaylight"));
                search.Text="DemoDaylight";
                Check(shows.Items.Count==1,"library resolves a local key for imported files");
                shows.UnselectAll();shows.SelectedItem=shows.Items.OfType<ShowRow>().Single(x=>x.Id=="DemoDaylight");
                Click("素材对账");
                var audit=window.OwnedWindows.OfType<MaterialAuditWindow>().Single();
                try{
                    void AuditClick(string caption){
                        var button=Find<Button>(audit).Single(x=>x.Content?.ToString()==caption);
                        Check(button.IsEnabled&&button.IsVisible,"audit action available: "+caption);
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));audit.UpdateLayout();
                    }
                    Pump(()=>audit.InitialCheck.IsCompleted&&!audit.IsBusy,15);
                    Check(audit.Result?.Lines.Any(x=>x.Added&&x.Episode==3)==true&&audit.Result.Lines.Any(x=>!x.Added&&x.Kind=="原有素材"),"WPF distinguishes verified working files and prior material");
                    audit.Rows.SelectedItem=audit.Rows.Items.OfType<MaterialLine>().First(x=>x.Added);
                    Capture("workspace-materials",audit);
                    var listFilter=(ComboBox)audit.FindName("Filter");
                    listFilter.SelectedIndex=2;
                    Check(audit.Rows.Items.Count>0&&audit.Rows.Items.OfType<MaterialLine>().All(x=>x.Added),"WPF audited additions only");
                    listFilter.SelectedIndex=0;
                    AuditClick("关闭本番三项权限");AuditClick("取消关闭");
                    Check(store.Shows().Single(x=>x.Id=="DemoDaylight").Download,"WPF cancellation preserves permissions");
                    var mediaCopy=store.Intakes().Single().Local;
                    var beforePause=MediaEngine.Hash(mediaCopy);
                    var originControl=store.Control();
                    AuditClick("关闭本番三项权限");Capture("workspace-material-pause",audit);AuditClick("确认关闭三项权限");
                    Pump(()=>!audit.IsBusy,15);
                    Check(audit.Result is {Tracking:false,Download:false,Upload:false}&&store.Control()==originControl&&
                        MediaEngine.Hash(mediaCopy)==beforePause&&store.Shows().Single(x=>x.Id==product.Show).Upload,"WPF selective pause leaves files and other shows untouched");
                    AuditClick("重新对账");Pump(()=>!audit.IsBusy,15);
                    Check(audit.Result?.Lines.Any(x=>x.Added)==true,"WPF provenance remains after pause");
                }finally{audit.Close();}
                store.SetPermission("DemoDaylight","tracking",true);store.SetPermission("DemoDaylight","download",true);
                Check(store.Intakes().Count==1&&!store.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Id=="DemoDaylight"&&x.Episode==3),"WPF re-enable cannot requeue known material");
                var changed=store.DiscoveryQueue(DateTimeOffset.UtcNow).Single(g=>g.Id=="DemoDaylight"&&g.Episode==5);
                var latestTicket=store.PrepareEpisodePick(store.ReadEpisodeWork(key).Stamp,[5]);
                var watched=store.WatchInbox([changed],drop,product.Tail,false,store.Control().Generation,latestTicket).Single();
                store.BeginCapture("988",1);
                Pump(()=>store.Inbox().Single(x=>x.Id==watched).Status=="待核实",16);
                Check(store.Inbox().Single(x=>x.Id==watched).Note.Contains("档案")&&!store.Intakes().Any(x=>x.Episode==5),"worker persisted watch suspends when archive round changes after confirmation");
                var gen=store.Control().Generation;
                var unresolved=store.BeginOfflineSubmission("fixture",product.Show,1,35,"fixture-pending",gen);
                store.MarkSubmissionUnknown(unresolved.Attempt);
                store.DeferRecovery(unresolved.Attempt,DateTimeOffset.UtcNow,"NO_EXACT_RECEIPT");
                Select("回账等待");
                var checks=(DataGrid)window.FindName("RecoveryRows");
                Pump(()=>checks.Items.Count==1);
                Check(checks.Items.OfType<ReceiptWork>().Single().Attempt==unresolved.Attempt,"WPF recovery shows unconfirmed attempt");
                checks.SelectedIndex=0;Capture("workspace-recheck");Click("仅重新回查");
                Pump(()=>store.RecoveryStatus(unresolved.Attempt)?.Failures>=2);
                Check(store.RecoveryStatus(unresolved.Attempt)?.Failures>=2&&store.Submissions().Count==2&&
                    store.Submissions().Count(x=>x.State=="accepted")==1,"WPF only asks Worker for lookup, missing result never resubmitted");
                Select("投稿准备");window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);post.SelectJob(product.Id);
                Field("Account").Text="789";Click("恢复草稿");Pump(()=>post.IsEnabled);
                Check(Field("Title").Text=="合成样片","WPF draft restored before stopping: "+((TextBlock)post.FindName("PostStatus")).Text);
                using var bound=MediaWorkScope.Link();var beforeStop=store.Control().Generation;
                Click("全部停止");Pump(()=>Field("Account").Text==""&&child?.HasExited!=false);
                Check(bound.IsCancellationRequested&&store.Control()==("stopped",beforeStop+1),"WPF 01-04 all stop retires local callbacks and exits Worker with one fence");
                Check(Field("Title").Text==""&&findings.Items.Count==0&&!Enabled("表单回读演练"),"WPF stop retires active identity and evidence");
                var origin=store.Submissions().Single(x=>x.State=="accepted");
                store.RecordReview(new(origin,-2,"标题不符","原始短版",true,true));
                var revision=new RevisionWindow("标题"){ShowActivated=false,ShowInTaskbar=false,Opacity=0};
                try{
                    revision.Show();revision.UpdateLayout();
                    var candidates=(DataGrid)revision.FindName("Rows");
                    var candidate=candidates.Items.OfType<RevisionWindow.Input>().Single();
                    candidates.SelectedItem=candidate;
                    var folderProof=Directory.CreateDirectory(Path.Combine(sandbox,"修正资料")).FullName;
                    var actual=Path.Combine(folderProof,"演练样片 S1 第01集.mp4");File.Copy(product.Output,actual);
                    candidate.File=actual;candidate.Value="修正后的离线标题";candidates.Items.Refresh();
                    candidates.SelectedItem=candidate;
                    var reviewNow=Find<Button>(revision).Single(x=>x.Content?.ToString()=="核对选中项");
                    var approved=(Button)revision.FindName("Confirm");
                    var revisionConsent=(CheckBox)revision.FindName("Rights");
                    void InspectOne(){
                        reviewNow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Pump(()=>reviewNow.IsEnabled,20);
                        Check(((ListBox)revision.FindName("Log")).Items.Count==1&&!approved.IsEnabled,"07-39 WPF verifies corrected clip before confirmation: "+((TextBlock)revision.FindName("Status")).Text);
                    }
                    InspectOne();revisionConsent.IsChecked=true;
                    Check(approved.IsEnabled,"07-39 WPF explicit confirmation enables commit");
                    candidate.Value="离线样片 · 修正标题";
                    Check(!approved.IsEnabled&&revisionConsent.IsChecked==false,"07-39 WPF changes retire stale revisionConsent");
                    candidates.Items.Refresh();candidates.SelectedItem=candidate;
                    InspectOne();revisionConsent.IsChecked=true;
                    Capture("workspace-revision",revision);
                    approved.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>reviewNow.IsEnabled,20);
                    Check(store.RevisionRows().Single().State=="已确认"&&store.Submissions().Count==2&&store.Control().Intent=="stopped","07-39 WPF confirmed revision remains stopped");
                }finally{revision.Close();}
                var batchInput=Directory.CreateDirectory(Path.Combine(sandbox,"短版正片")).FullName;
                var batchOutput=Directory.CreateDirectory(Path.Combine(sandbox,"短版成片")).FullName;
                var clip=Path.Combine(batchInput,"样片测试 S01E02.mp4");
                File.Copy(product.Source,clip);
                var panel=new ShortBatchWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
                try{
                    panel.Show();panel.SetBatchFiles([clip],product.Tail,batchOutput);
                    var previewShort=(Button)panel.FindName("PreviewButton");
                    var enqueueShort=(Button)panel.FindName("QueueButton");
                    var authorized=(CheckBox)panel.FindName("Rights");
                    var batchPrefix=(TextBox)panel.FindName("Prefix");
                    var gridShort=(DataGrid)panel.FindName("Lines");
                    void PreviewShort(){
                        previewShort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Pump(()=>previewShort.IsEnabled,15);
                        Check(gridShort.Items.Count==1&&!enqueueShort.IsEnabled,"04-24 WPF preview requires explicit confirmation: "+((TextBlock)panel.FindName("Notice")).Text);
                    }
                    PreviewShort();
                    authorized.IsChecked=true;
                    Check(enqueueShort.IsEnabled,"04-24 WPF authorization enables confirmation");
                    batchPrefix.Text="独立演练标题";
                    Check(!enqueueShort.IsEnabled&&gridShort.Items.Count==0&&authorized.IsChecked==false,"04-24 WPF title edit revokes old confirmation");
                    PreviewShort();
                    authorized.IsChecked=true;
                    Capture("workspace-short-preview",panel);
                    var baseline=store.RenderJobs().Count;
                    enqueueShort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump(()=>previewShort.IsEnabled,20);
                    var queued=store.RenderJobs().Last();
                    Check(store.Control().Intent=="stopped"&&store.RenderJobs().Count==baseline+1&&queued.State=="queued"&&
                        store.ShortBatchItem(queued.Id)?.Title=="独立演练标题 第1季 第2集"&&!enqueueShort.IsEnabled,
                        "04-24 WPF single confirmation queues exactly once without starting Worker");
                    var timeline=(ComboBox)panel.FindName("Timeline");
                    Check(timeline.SelectedIndex==0,"04-25 WPF short default");
                    timeline.SelectedIndex=1;
                    Check(!authorized.IsChecked.GetValueOrDefault()&&!enqueueShort.IsEnabled&&gridShort.Items.Count==0,"04-25 WPF choosing long resets consent");
                    panel.SetBatchFiles([clip],product.Tail,batchOutput);
                    PreviewShort();
                    authorized.IsChecked=true;
                    Check(!enqueueShort.IsEnabled,"04-25 WPF media rights alone cannot select long");
                    ((CheckBox)panel.FindName("ConfirmTimeline")).IsChecked=true;
                    Check(enqueueShort.IsEnabled,"04-25 WPF explicit long confirmation");
                    Capture("workspace-timeline",panel);
                }finally{panel.Close();}
                Select("工作台");
            }
            Click("退出并停止后台");
            Pump(()=>!window.IsVisible);
            Check(!window.IsVisible&&!window.TrayActive&&store.Control().Intent=="stopped","explicit exit stops the queue and closes desktop");
            if(child!=null){
                Check(child.WaitForExit(5000),"explicit UI shutdown exits worker process");
                if(args.Contains("--observe")){
                    var checkpoint=store.Control();var events=store.Events().Count;
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    Thread.Sleep(TimeSpan.FromSeconds(61));
                    using var verify=new Store(RuntimePaths.Database);
                    Check(verify.Control()==checkpoint&&verify.Events().Count==events&&elapsed.Elapsed.TotalSeconds>=60,
                        "60s after explicit shutdown: stopped generation and event count unchanged");
                }
            }else{
                var closing=new MainWindow{ShowActivated=false,ShowInTaskbar=false,Opacity=0};
                int closed=0;
                closing.Closed+=(_,_)=>closed++;
                closing.Show();closing.UpdateLayout();
                store.StartDrill();
                var running=store.Control();
                closing.Close();
                Check(running.Intent=="simulation"&&store.Control()==("stopped",running.Generation+1),
                    "window close persists stop immediately without Worker");
                Pump(()=>closed>0);
                Check(closed==1&&!closing.IsVisible&&!closing.TrayActive&&store.Control()==("stopped",running.Generation+1),
                    "window closes once after cancellation without reentrant Close or second stop");
            }
        }finally{
            if(child is {HasExited:false}){
                try{Task.Run(()=>RuntimePaths.Send(RuntimePaths.Database,"shutdown")).GetAwaiter().GetResult();}catch(IOException){}
                if(!child.WaitForExit(5000))child.Kill();
            }
            child?.Dispose();app.Shutdown();
        }
    }
}

