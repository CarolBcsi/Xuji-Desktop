using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static (AnimeMosaicResult Copy,MosaicTimeIndex Index) CheckMosaicMarkers(string work){
        var root=Directory.CreateDirectory(Path.Combine(work,"单集打码",Guid.NewGuid().ToString("N"))).FullName;
        var csv=Path.Combine(root,"区域记录.csv");
        const int frames=8000;
        const double secondsPerFrame=1001d/24000;
        const double seconds=frames*secondsPerFrame;
        var copy=new AnimeMosaicResult("","",Path.Combine(root,"打码预览.mp4"),"",133,
            "已检查 8000 帧，遮挡 132 帧，共 132 段。精确判定 · 原始 137（主 133、辅 4、分块 0），保留 133，弱证据 4，补帧区域 0。\n前 12 段  00:00:04.1–00:00:04.3。"){
            Style="马赛克 · 双模型 · 减少误遮"};
        var raw=new List<string>{"stage,frame,scene,model,score,x,y,right,bottom,width,height"};
        var masks=new List<string>();
        for(int i=0;i<132;i++){
            int frame=100+50*i;
            raw.Add($"0,{frame},0,0,0.90000,10,20,30,40,640,360");
            masks.Add($"1,{frame},0,0,0.90000,8,18,32,42,640,360");
            if(i==0){
                raw.Add("0,100,0,0,0.90000,34,20,54,40,640,360");
                masks.Add("1,100,0,0,0.90000,32,18,56,42,640,360");
                // This weak detection is covered by the union of two masks.
                raw.Add("0,100,0,1,0.30000,10,20,54,40,640,360");
            }
            if(i==1){
                raw.Add("0,150,0,1,0.30000,180,120,220,160,640,360");
                raw.Add("0,151,0,1,0.30000,180,120,220,160,640,360");
            }
            if(i==2)raw.Add("0,203,0,1,0.30000,180,120,220,160,640,360");
        }
        var valid=string.Join("\r\n",raw.Concat(masks))+"\r\n";
        MosaicTimeIndex? Read()=>MosaicTimeIndex.Read(copy,seconds,CancellationToken.None);
        Check(Read()==null,"缺少定位记录只保留原摘要");
        File.WriteAllText(csv,valid);
        var index=Read()??throw new InvalidOperationException("模拟区域记录应当可读");
        var signedCopy=copy with{TraceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(csv)))};
        Check(MosaicTimeIndex.Read(signedCopy,seconds,default)!=null,"可读取摘要一致的检测记录");
        File.WriteAllText(csv,valid.Replace("0,203,","0,204,"));
        bool rejected=MosaicTimeIndex.Read(signedCopy,seconds,default)==null;
        var nested=copy with{Regions=2,Summary="已检查 100 帧，遮挡 1 帧，共 1 段。精确判定 · 原始 2（主 2、辅 0、分块 0），保留 2，弱证据 0，补帧区域 0。"};
        File.WriteAllLines(csv,[raw[0],"0,10,0,0,0.90000,110,110,120,120,640,360",
            "0,10,0,0,0.90000,100,100,150,150,640,360","1,10,0,0,0.90000,95,95,155,155,640,360",
            "1,10,0,0,0.90000,108,108,122,122,640,360"]);
        bool matched=MosaicTimeIndex.Read(nested,4.2,default) is {Masked.Length:1,PossibleMisses.Length:0};
        File.WriteAllText(csv,valid);
        Check(rejected&&matched,$"索引校验文件摘要和同分嵌套框，拒绝被改记录={rejected}，嵌套识别={matched}");
        Check(index.Masked.Length==132&&Math.Abs(index.Masked[^1].Start-6650*secondsPerFrame)<1e-6,
            "132 个片段不截断，使用实际时长和总帧数推算非整数帧率");
        Check(index.PossibleMisses.Length==2&&Math.Abs(index.PossibleMisses[0].Start-150*secondsPerFrame)<1e-6&&
            Math.Abs(index.PossibleMisses[0].End-152*secondsPerFrame)<1e-6,
            "排除多个遮挡共同覆盖的区域，保留同帧其他位置的线索，连续帧合并");
        Check(MosaicTimeIndex.Read(copy with{Style="马赛克 · 动漫检测"},seconds,default)==null&&
            MosaicTimeIndex.Read(copy with{Summary="旧版摘要"},seconds,default)==null&&
            MosaicTimeIndex.Read(copy,double.NaN,default)==null&&MosaicTimeIndex.Read(copy,1,default)==null,
            "旧版或无可靠时长时忽略附加记录");
        foreach(string invalid in new[]{valid.Replace("stage,","bad,"),valid.Replace("0.30000","NaN"),
            valid.Replace("0,203,","0,8000,"),valid.Replace("220,160","700,160"),valid.Replace("1,100,","1,99,"),
            valid.Replace("0,151,","0,149,"),valid+"0,1\n",valid[..valid.LastIndexOf("1,6650,",StringComparison.Ordinal)]}){
            File.WriteAllText(csv,invalid);
            Check(Read()==null,"记录格式、帧序、几何或数量异常时整份忽略");
        }
        var bridge=copy with{Regions=2,Summary="已检查 100 帧，遮挡 3 帧，共 1 段。精确判定 · 原始 2（主 2、辅 0、分块 0），保留 2，弱证据 0，补帧区域 1。"};
        File.WriteAllLines(csv,[raw[0],"0,10,0,0,0.80000,10,20,30,40,640,360","0,12,0,0,0.85000,10,20,30,40,640,360",
            "1,10,0,0,0.80000,8,18,32,42,640,360","1,11,0,3,0.00000,8,18,32,42,640,360","1,12,0,0,0.85000,8,18,32,42,640,360"]);
        Check(MosaicTimeIndex.Read(bridge,4.2,default) is {Masked.Length:1,PossibleMisses.Length:0},
            "同镜头插入的遮挡帧归入同一段，零线索不虚报");
        var detail=bridge with{Regions=1,Summary="已检查 100 帧，遮挡 1 帧，共 1 段。精确判定 · 原始 2（主 0、辅 0、分块 0、复查 2），保留 1，弱证据 1，补帧区域 0。"};
        File.WriteAllLines(csv,[raw[0],"0,10,0,4,0.48000,10,20,30,40,640,360","0,12,0,4,0.45000,10,20,30,40,640,360",
            "1,10,0,4,0.48000,8,18,32,42,640,360"]);
        Check(MosaicTimeIndex.Read(detail,4.2,default) is {Masked.Length:1,PossibleMisses.Length:1}&&
            MosaicTimeIndex.Read(detail with{Summary=detail.Summary.Replace("复查 2","复查 1")},4.2,default)==null,
            "独立复查能分别跳到遮挡与分歧，拒收计数不符的记录");
        File.AppendAllLines(csv,["2,10,0,4,0.80000,16,20,36,40,640,360","2,10,0,5,0.80000,0,10,68,63,640,360"]);
        var marked=detail with{HintRows=2,TraceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(csv)))};
        var marks=MosaicTimeIndex.Read(marked,4.2,default);
        Check(marks is {Masked.Length:1,PossibleMisses.Length:2,FaceContacts.Length:1}&&
            marks.PossibleMisses[0].Location.Contains("左上")&&MosaicTimeIndex.Read(detail,4.2,default)==null,
            "部分遮挡和脸部邻近单独定位，未登记的线索不能混入");
        Check(MosaicTimeIndex.Describe(copy).Contains("132 段")&&!MosaicTimeIndex.Describe(copy).Contains("133 段"),
            "审阅清单按时间段显示，不把 133 个框误标为 133 段");
        using(var large=File.OpenWrite(csv))large.SetLength(MosaicTimeIndex.MaxBytes+1L);
        Check(Read()==null,"超大定位表不载入");
        File.Delete(csv);
        var target=Path.Combine(root,"模拟区域记录.txt");
        File.WriteAllText(target,valid);
        bool linked=false;
        try{File.CreateSymbolicLink(csv,target);linked=true;}
        catch(Exception error)when(error is UnauthorizedAccessException or IOException){
            Console.WriteLine("SKIP 当前环境不支持模拟符号链接");
        }
        if(linked){
            Check(Read()==null,"忽略符号链接指向的定位表");
            File.Delete(csv);
        }
        File.Delete(target);
        return (copy,index);
    }

    // Keep the app, SQLite, settings and synthetic files under one fresh root.
    // Production media validation requires a local fixed drive other than C:.
    static void NavigationCheck(){
        var parent=new[]{Path.GetTempPath(),AppContext.BaseDirectory,Environment.CurrentDirectory}
            .FirstOrDefault(p=>Path.IsPathFullyQualified(p)&&p[0] is not ('C' or 'c')&&
                char.IsAsciiLetter(p[0])&&new DriveInfo(Path.GetPathRoot(p)!).DriveType==DriveType.Fixed)
            ??throw new InvalidOperationException("请从 C 盘以外的本机固定磁盘运行隔离界面验收。");
        var root=Path.Combine(parent,"Xuji-Navigation-"+Guid.NewGuid().ToString("N"));
        if(Directory.Exists(root))throw new IOException("验收目录已存在");
        RuntimePaths.TestDirectory=Directory.CreateDirectory(root).FullName;
        var folders=MediaLibraryPaths.ReadForEdit();
        var work=MediaLibraryPaths.MediaWorkRoot;
        Check(!RuntimePaths.IsInstalled&&!CreatorProfile.Exists&&RuntimePaths.Database.StartsWith(root+Path.DirectorySeparatorChar)&&
            folders.Download==Path.Combine(root,"下载")&&folders.Output==Path.Combine(root,"出片")&&
            work==Path.Combine(folders.Output,".序集工作区"),"资料、设置和媒体全部位于新建模拟库 "+root);
        using var db=new Store(RuntimePaths.Database);
        var download=Fixture(folders.Download,1);
        var output=Fixture(folders.Output,2);
        var cache=Fixture(Path.Combine(work,"模拟缓存"),4);
        var staged=Fixture(Path.Combine(folders.Output,"番剧","投稿修订","10"),5);
        var passed=Fixture(Path.Combine(folders.Output,"番剧","已通过","10"),6);
        static string Fixture(string directory,int mib){
            Directory.CreateDirectory(directory);
            string path=Path.Combine(directory,"占用测试.bin");
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            file.SetLength(mib*1048576L);
            return path;
        }
        var app=new IsolatedApp{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/Xuji.Desktop;component/WorkspaceTheme.xaml",UriKind.Relative)});
        typeof(App).GetProperty("LocalStart",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(app,true);
        Check(app.LocalStart&&db.Control().Intent=="stopped","本地启动，不恢复账号或启动队列");
        var shell=new MainWindow{Width=900,Height=600,Opacity=0,ShowInTaskbar=false,ShowActivated=false};
        void Settle(){
            shell.UpdateLayout();
            shell.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            shell.UpdateLayout();
        }
        void Press(ButtonBase button){
            button.BringIntoView();Settle();
            if(!button.IsVisible||!button.IsEnabled||button.ActualHeight<=0||button.ActualWidth<=0)
                throw new InvalidOperationException("控件不可用 "+button.Name+" "+AutomationProperties.GetName(button));
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
            Settle();
        }
        static T Named<T>(DependencyObject scope,string name) where T:FrameworkElement=>
            Children<T>(scope).SingleOrDefault(x=>x.Name==name)??throw new InvalidOperationException("找不到 "+name);
        void Click(DependencyObject scope,string name)=>Press(Named<Button>(scope,name));
        void Pick(Button button,int index){
            Press(button);
            var menu=button.ContextMenu??PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(s=>s.Dispatcher.CheckAccess()&&s.RootVisual!=null)
                .SelectMany(s=>Children<ContextMenu>(s.RootVisual))
                .Single(m=>m.IsOpen&&m.PlacementTarget==button);
            var item=menu.Items.OfType<MenuItem>().Where(m=>m.IsHitTestVisible).ElementAt(index);
            Check(menu.IsOpen&&item.IsEnabled&&item.ToolTip is string {Length:>0},"选择菜单项 "+item.Header);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
            menu.IsOpen=false;Settle();
        }
        Window Open(DependencyObject scope,string name,string title){
            Click(scope,name);
            var dialog=shell.OwnedWindows.OfType<Window>().Single(w=>w.Title==title&&w.IsVisible);
            dialog.Opacity=0;dialog.ShowInTaskbar=false;dialog.UpdateLayout();
            return dialog;
        }
        Button[] Links()=>shell.Navigation.Children.OfType<Button>().Where(b=>b.IsVisible).ToArray();
        void Go(string title)=>Press(Links().Single(b=>AutomationProperties.GetName(b)==title));
        string Key()=>((TabItem)shell.Pages.SelectedItem).Header.ToString()!;
        static bool Current(TabControl tabs,int index)=>tabs.SelectedIndex==index&&
            tabs.SelectedContent is FrameworkElement {IsVisible:true,ActualWidth:>0,ActualHeight:>0};
        try{
            shell.Show();Settle();
            void Customize(Action<Window> modify){
                Exception? failure=null;
                var trigger=Named<Button>(shell,"OpenCustomization");
                trigger.BringIntoView();Settle();
                Check(trigger.IsEnabled&&trigger.IsVisible&&trigger.ActualWidth>0,"侧栏可见并能打开自定义设置");
                shell.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    Window? dialog=null;
                    try{
                        dialog=app.Windows.OfType<Window>().Single(w=>w.Name=="CustomizationCenter");
                        dialog.Opacity=0;
                        if(Environment.GetEnvironmentVariable("XUJI_UI_CAPTURE") is {Length:>0} outputPath){
                            dialog.UpdateLayout();
                            var view=(FrameworkElement)dialog.Content;
                            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,System.Windows.Media.PixelFormats.Pbgra32);
                            bitmap.Render(view);
                            var png=new PngBitmapEncoder();
                            png.Frames.Add(BitmapFrame.Create(bitmap));
                            using var file=File.Create(Path.Combine(Directory.CreateDirectory(outputPath).FullName,"customization.png"));
                            png.Save(file);
                        }
                        dialog.Width=688;dialog.Height=530;dialog.UpdateLayout();
                        modify(dialog);
                    }catch(Exception ex){failure=ex;}
                    finally{dialog?.Close();}
                }));
                trigger.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,trigger));
                Settle();
                if(failure!=null)throw failure;
            }
            var original=db.GetPostingPreferences();
            Customize(dialog=>{
                Check(Named<Button>(dialog,"CustomizeTails").IsEnabled&&Named<Button>(dialog,"Custom_ordering").IsEnabled&&
                    Named<Button>(dialog,"Custom_preview").IsEnabled&&Named<Button>(dialog,"Custom_parts").IsEnabled,
                    "自定义中心直达片尾、手排、分 P 和审阅");
                Named<ComboBox>(dialog,"OrderPriority").SelectedIndex=1;
                Named<ComboBox>(dialog,"WithinShow").SelectedIndex=1;
                Named<ComboBox>(dialog,"CoverPreference").SelectedIndex=2;
                Named<TextBox>(dialog,"PresetName").Text="按集补齐";
                Click(dialog,"SaveOrderPreset");
                Check(db.GetPostingPreferences()==original&&db.PostingPresets()["按集补齐"]==
                    new PostingPreferences(PriorityMode.Gaps,true,PostingCoverMode.Middle),"保存方案不改当前默认和投稿权限");
            });
            Customize(dialog=>{
                Named<ComboBox>(dialog,"OrderTemplates").SelectedItem="按集补齐";
                Check(Named<ComboBox>(dialog,"WithinShow").SelectedIndex==1&&Named<ComboBox>(dialog,"OrderPriority").SelectedIndex==1,
                    "重开设置按名称载入集号和优先级");
                Click(dialog,"ApplyOrder");
                Check(db.GetPostingPreferences()==db.PostingPresets()["按集补齐"]&&db.Control().Intent=="stopped",
                    "应用方案同步偏好，不启动任务");
            });
            db.EditPostingPreset("按集补齐",db.PostingPresets()["按集补齐"],null);
            db.SetPostingPreferences(original);
            Check(db.PostingPresets().Count==0,"删除自定义方案保留原始选项");
            Check(Links().Length==7&&Key()=="工作台","小窗默认显示日常工作和任务排查");
            foreach(string group in new[]{"工具与文件","设置与维护","离线演练"}){
                int count=Links().Length;
                Press(shell.Navigation.Children.OfType<ToggleButton>().Single(t=>AutomationProperties.GetName(t)==group));
                Check(Links().Length>count,"展开 "+group);
            }
            var titles=Links().Select(AutomationProperties.GetName).ToArray();
            Check(titles.Length==39&&titles.All(t=>!t.Contains("打码")),"全部页面可见，打码审阅保留在投稿内");
            var seen=new HashSet<string>();
            foreach(string title in titles){
                Go(title);
                Check(seen.Add(Key())&&shell.PageTitle.Text==title&&Current(shell.Pages,shell.Pages.SelectedIndex)&&
                    AutomationProperties.GetHelpText(shell.RelatedPages).Length>0&&shell.RelatedPages.IsVisible,
                    "主导航打开 "+title+" · "+Key());
            }
            Check(seen.SetEquals(shell.Pages.Items.OfType<TabItem>().Select(t=>(string)t.Header)),"主导航逐页核对，无遗漏或重复");
            shell.PageFilter.Text="没有此功能42";Settle();
            Check(Links().Length==0&&Children<TextBlock>(shell.Navigation).Any(t=>t.Text.Contains("没有匹配")),"无结果提示");
            foreach(var (query,key) in new[]{("备份","备份恢复"),("anich","环境与路径"),("文件盘点","素材盘点"),("分P","B站投稿与扫码登录")}){
                shell.PageFilter.Text=query;Settle();
                Press(Links().Single());
                Check(Key()==key&&shell.PageFilter.Text==""&&Links().Length==39,"按关键词查找并清空搜索 "+query);
            }
            Go("概览");
            Pick(shell.RelatedPages,0);
            Check(Key()!="工作台","从本页说明跳转到关联页面");
            Go("我的追番");
            var source=(SourceWorkspace)shell.SourceHost.Content;
            var sourceTabs=Children<TabControl>(source).Single();
            Check(Current(sourceTabs,4)&&Named<Button>(source,"WatchSeriesSplit").IsVisible,"我的追番直达名单和分 P 入口");
            foreach(int index in new[]{1,2,3,4,0}){
                Click(source,"SourcePage"+index);
                Check(Current(sourceTabs,index),"追番导航 "+((TabItem)sourceTabs.SelectedItem).Header);
            }
            foreach(var (name,index) in new[]{("ShowRestrictedSources",10),("ShowBlockedSources",5),("SourceReset",0)}){
                Click(source,name);
                Check(Named<ComboBox>(source,"SourceScope").SelectedIndex==index,"临时受限与屏蔽线路分开筛选 "+name);
            }
            Go("B 站投稿与回查");
            var creator=(CreatorWorkspace)shell.StudioHost.Content;
            var picker=Named<ComboBox>(creator,"CreatorPagePicker");
            var tabs=Children<TabControl>(creator).Single(t=>t.Items.Count==11);
            Check(picker.IsVisible&&picker.Items.Count==11,"窄窗投稿页面选择器");
            void Verify(int index)=>Check(Current(tabs,index)&&picker.SelectedIndex==index,
                "投稿页面 "+index+" · "+((TabItem)tabs.Items[index]).Header);
            for(int i=0;i<11;i++){
                picker.SetCurrentValue(Selector.SelectedIndexProperty,i);Settle();Verify(i);
            }
            Click(creator,"CreatorReviewShortcut");Verify(5);
            Click(creator,"CreatorPostShortcut");Verify(0);
            Pick(Named<Button>(creator,"CreatorMoreActions"),0);Verify(5);
            Click(creator,"CreatorPostShortcut");
            Click(creator,"OpenBatchPost");Verify(10);
            Click(creator,"CreatorPostShortcut");
            var space=Open(creator,"ManageDiskSpace","空间管理");
            var refresh=Named<Button>(space,"RefreshStorage");
            void Sizes(int raw){
                var timer=Stopwatch.StartNew();
                while(!refresh.IsEnabled&&timer.Elapsed<TimeSpan.FromSeconds(8)){Thread.Sleep(10);Settle();}
                space.UpdateLayout();
                foreach(var (title,size) in new[]{("下载原片",raw),("普通出片",2),("模拟缓存",4),("正式修订与整组分 P",5),("已通过的修订成片",6)})
                    Check(refresh.IsEnabled&&Children<DockPanel>(space).Any(row=>
                        row.Children.OfType<TextBlock>().Any(t=>t.Text==title)&&
                        row.Children.OfType<TextBlock>().Any(t=>t.Text==$"{size:N1} MiB")),"分目录统计 "+title+" "+size+" MiB");
            }
            Sizes(1);
            Check(!Named<Button>(space,"SweepStorage").IsEnabled,"未登录禁止实际清理");
            using(var resize=File.OpenWrite(download))resize.SetLength(3*1048576L);
            Press(refresh);Sizes(3);
            void StorageChecks(){
                const long mib=1048576;
                var dashboard=Children<CreatorWorkspace.StorageDashboard>(space).Single();
                string Info(string key)=>Named<TextBlock>(space,key).Text;
                void CaptureStorage(string fileName,bool top=true){
                    if(Environment.GetEnvironmentVariable("XUJI_UI_CAPTURE") is not {Length:>0} path)return;
                    var view=(ScrollViewer)space.Content;
                    if(top)view.ScrollToTop();
                    Settle();space.UpdateLayout();
                    var bitmap=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),
                        96,96,System.Windows.Media.PixelFormats.Pbgra32);
                    var paper=new System.Windows.Media.DrawingVisual();
                    using(var draw=paper.RenderOpen())draw.DrawRectangle(space.Background,null,new Rect(view.RenderSize));
                    bitmap.Render(paper);bitmap.Render(view);
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file=File.Create(Path.Combine(Directory.CreateDirectory(path).FullName,fileName+".png"));
                    png.Save(file);
                }
                Check(Info("StorageTotal").Contains($"{20:N1} MiB")&&Info("StorageStatus").Contains("不等于可回收量"),
                    "两处目录和工作区只统计一次，文件大小不当作可回收量");
                CaptureStorage("storage-usage");
                Click(space,"StorageByTitle");
                var shows=Named<DataGrid>(space,"StorageTitles");
                var episodes=Named<DataGrid>(space,"StorageEpisodes");
                var query=Named<TextBox>(space,"StorageSearch");
                Check(shows.Items.Count==1&&Info("StorageWork").Contains("未确认归属")&&
                    Info("StorageReason").Contains("暂不归入作品")&&episodes.Items.Count==5,
                    "无归属文件合并后只按用途显示，不虚构番名与集号");
                const string longest="星河巡礼 第三季 · 作品名很长时应保留完整的选中项说明";
                var rows=Enumerable.Range(1,54).Select(n=>new StorageSlice(n.ToString(),n switch{
                    1 or 2=>"同名隔离剧",54=>longest,_=>$"分页样例 {n}"},1,"下载原片",(n+10)*mib,1)).ToList();
                rows.Add(new("54",longest,1,"普通出片",2*mib,1));
                rows.AddRange(Enumerable.Range(2,22).Select(n=>new StorageSlice("54",longest,n,"下载原片",(64-n)*mib,1)));
                rows.Add(new("",StorageSummary.Shared,0,"普通出片",1792,1));
                rows.Add(new("",StorageSummary.Unknown,0,"其他工作文件",1000,1));
                var simulated=new StorageSummary(rows.ToArray(),3,4,2,"隔离清理记录");
                var projected=CreatorWorkspace.StorageDisplay.Build(simulated,default);
                Check(projected.Works.Sum(w=>w.Bytes)==projected.Categories.Sum(c=>c.Bytes)&&
                    projected.Works.Sum(w=>w.Files)==rows.Count&&projected.Titles==54,
                    "作品与用途两个维度的大小、文件数匹配，共享和未知不计作作品");
                bool stopped=false;
                try{_ =CreatorWorkspace.StorageDisplay.Build(simulated,new CancellationToken(true));}
                catch(OperationCanceledException){stopped=true;}
                Check(stopped,"关闭窗口可取消未完成的用量汇总");
                dashboard.Display(projected);Settle();space.UpdateLayout();
                CaptureStorage("storage-titles");
                Check(Info("StorageWarnings").Contains("跳过 3")&&Info("StorageWarnings").Contains("已合并 4")&&
                    Info("StorageWarnings").Contains("2 处")&&Info("StorageLastSweep").Contains("隔离清理记录"),
                    "跳过、重复路径与归属缺证分开提示，并保留最近清理记录");
                Check(shows.Items.Count==20&&Info("StorageWork").Contains(longest)&&
                    Info("StorageTitlesCount").Contains("1 / 3")&&episodes.Items.Count==20&&
                    Info("StorageDetail").Contains("第 1 集")&&Info("StorageDetail").Contains("普通出片")&&
                    Info("StorageDetail").Contains("下载原片"),"超过五十部按大小分页，选中作品同集原片与成片合并并展示明细");
                Check(AutomationProperties.GetName(query).Contains("作品")&&
                    AutomationProperties.GetName(episodes).Contains(longest)&&
                    AutomationProperties.GetName(Named<Button>(space,"StorageTitlesNext")).Contains("作品"),
                    "搜索、明细表与翻页按钮可通过辅助名称区分");
                Click(space,"StorageEpisodesNext");
                Check(episodes.Items.Count==3&&Info("StorageDetail").Contains("第 21 集"),"独立翻页查看较小的单集");
                Click(space,"StorageTitlesNext");Click(space,"StorageTitlesNext");
                Check(shows.Items.Count==16&&Info("StorageTitlesCount").Contains("3 / 3")&&
                    !Named<Button>(space,"StorageTitlesNext").IsEnabled,"末页准确且不能超页");
                Click(space,"StorageByUse");Click(space,"StorageByTitle");
                Check(Info("StorageTitlesCount").Contains("3 / 3"),"切换统计视图保留所在页");
                query.Text="同名隔离剧";Settle();
                Check(shows.Items.Count==2&&Info("StorageTitlesCount").Contains("2 项")&&
                    shows.Items.Cast<CreatorWorkspace.StorageLine>().Select(row=>row.Label).Distinct().Count()==2,
                    "筛选从第一页开始，同名不同本地编号分列");
                query.Text="不存在的检索词";Settle();
                Check(shows.Items.Count==0&&episodes.Items.Count==0&&Info("StorageWork").Contains("没有匹配")&&
                    Info("StorageDetail").Length==0,"搜索无结果时清除旧选中项与集数");
                query.Text=StorageSummary.Shared;Settle();
                Check(shows.Items.Count==1&&Info("StorageReason").Contains("硬链接")&&
                    episodes.Columns[0].Header.ToString()=="用途","共享文件说明计数原因，改按用途查看");
                space.Width=374;space.Height=435;
                Click(space,"StorageClearSearch");space.UpdateLayout();
                var titlesAt=shows.TranslatePoint(new Point(0,0),dashboard);
                var detailAt=episodes.TranslatePoint(new Point(0,0),dashboard);
                Check(query.Text==""&&shows.Items.Count==20&&shows.ActualWidth>=245&&episodes.ActualWidth>=245&&
                    detailAt.Y>=titlesAt.Y+shows.ActualHeight&&Info("StorageWork").Contains(longest),
                    "窄屏清空搜索后恢复全部，作品与逐集表上下排列，选中长名仍可读");
                episodes.BringIntoView();CaptureStorage("storage-compact",false);
                Click(space,"StorageByUse");
                Check(Children<DockPanel>(space).Any(p=>p.Children.OfType<TextBlock>().Any(t=>t.Text=="下载原片")),
                    "切回用途视图仍可查看分类");
            }
            StorageChecks();
            refresh.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,refresh));
            space.Close();Settle();
            space=Open(creator,"ManageDiskSpace","空间管理");
            refresh=Named<Button>(space,"RefreshStorage");
            Sizes(3);
            Check(!Named<Button>(space,"SweepStorage").IsEnabled&&InfoUnchanged()&&
                !Named<TextBlock>(space,"StorageLastSweep").Text.Contains("隔离清理记录"),
                "刷新期间关闭后可重新打开，旧统计与清理状态不串窗，未登录仅查看");
            bool InfoUnchanged()=>new[]{download,output,cache,staged,passed}.Select(p=>new FileInfo(p).Length/1048576L)
                .SequenceEqual([3L,2L,4L,5L,6L]);
            space.Close();Settle();
            var review=Open(creator,"MosaicReviewHome","打码审阅");
            static ComboBox Option(Window w,string choice)=>Children<ComboBox>(w).Single(c=>c.Items.Contains(choice));
            const BindingFlags privateMember=BindingFlags.Instance|BindingFlags.NonPublic;
            MosaicOptions ActiveOptions()=>(MosaicOptions)typeof(CreatorWorkspace).GetMethod("ActiveMosaicOptions",privateMember)!.Invoke(creator,null)!;
            void ClearStyleCache()=>typeof(CreatorWorkspace).GetField("currentStyle",privateMember)!.SetValue(creator,null);
            var style=Option(review,"马赛克");
            var detector=Option(review,"动漫检测");
            var precision=Named<CheckBox>(review,"MosaicPrecision");
            string file=Path.Combine(work,"单集打码","遮挡设置.json");
            Check(style.SelectedIndex==0&&detector.SelectedIndex==1&&Named<Button>(review,"ChooseSticker").IsVisible,
                "默认马赛克和双模型，手动选图入口可见");
            Check(precision is {IsVisible:true,IsEnabled:true,IsChecked:true}&&
                AutomationProperties.GetAutomationId(precision)=="MosaicPrecision"&&AutomationProperties.GetName(precision)=="减少误遮"&&
                AutomationProperties.GetAutomationId(review)=="MosaicReviewWindow"&&
                ActiveOptions() is {Precision:true,Tiled:false,Secondary:true,Sticker:null},"首次使用默认减少误遮，检测与贴纸设置独立");
            Check(Children<TextBlock>(review).Any(t=>t.Text.Contains("误判")&&t.Text.Contains("漏遮")),"说明模型局限和复核要求");
            string Plan()=>Named<TextBlock>(review,"MosaicModelPlan").Text;
            var strength=Named<ComboBox>(review,"MosaicReviewMode");
            Check(strength.IsVisible&&strength.SelectedIndex==0&&ActiveOptions() is
                {ReviewMode:MosaicReviewMode.Balanced,UseIndependent:true},"首次默认均衡复核，保留独立抽查");
            strength.SelectedIndex=1;Settle();ClearStyleCache();
            Check(ActiveOptions() is {ReviewMode:MosaicReviewMode.Light,UseIndependent:false}&&
                CreatorWorkspace.MosaicDetectionPlan(1,true,true,true,MosaicReviewMode.Light).Contains("最多 5 个模型"),
                "轻量保存后不调用独立抽查");
            strength.SelectedIndex=2;Settle();ClearStyleCache();
            Check(ActiveOptions() is {ReviewMode:MosaicReviewMode.Full,UseIndependent:true}&&
                CreatorWorkspace.MosaicDetectionPlan(1,true,true,true,MosaicReviewMode.Full).Contains("显卡负载较高"),
                "深度复核可选且告知负载");
            strength.SelectedIndex=0;Settle();ClearStyleCache();
            Check(Plan().Contains("2 个")&&Plan().Contains("人脸"),"双模型标明基础检测和复核模型的区别");
            var inventory=Named<TextBlock>(review,"MosaicModelInventory");
            var independent=AnimeMosaic.IndependentFile;
            Check(Plan()=="下次重做 · 仅显卡推理 · "+CreatorWorkspace.MosaicDetectionPlan(1,true,AnimeMosaic.HighResolutionFile!=null,independent!=null)&&
                (independent==null?!inventory.Text.Contains("独立抽查"):
                 inventory.Text.Contains("独立抽查")&&inventory.Text.Contains("MiB")&&
                 inventory.ToolTip is string locations&&locations.Contains(independent)),
                "模型目录标明本机独立模型大小及路径，下次重做按已装模型说明");
            string FullPlan(int mode)=>CreatorWorkspace.MosaicDetectionPlan(mode,true,true,true);
            Check(new[]{1,2}.All(mode=>FullPlan(mode).Contains("按需高清复核")&&FullPlan(mode).Contains("16:9 横片")&&
                FullPlan(mode).Contains("独立抽查")&&FullPlan(mode).Contains("最多 6 个模型")),
                "双模型和分块模式都说明第六个仅适合 16:9 横片独立抽查");
            Check(CreatorWorkspace.MosaicDetectionPlan(1,true,true,false).Contains("最多 5 个模型")&&
                new[]{true,false}.All(installed=>CreatorWorkspace.MosaicDetectionPlan(1,true,false,installed).EndsWith("共 4 个模型"))&&
                FullPlan(0)=="1 个动漫检测模型"&&CreatorWorkspace.MosaicDetectionPlan(2,false,true,true)=="2 个基础检测模型",
                "缺高清、缺独立、单模型或关闭减少误遮时不承诺独立抽查");
            var savedBeforeSticker=File.ReadAllBytes(file);
            style.SelectedIndex=2;Settle();
            Check(File.ReadAllBytes(file).SequenceEqual(savedBeforeSticker)&&Children<TextBlock>(review).Any(t=>t.Text.Contains("请先选择 PNG")),
                "没有 PNG 时保留已保存的复核档位，拒绝覆盖设置");
            style.SelectedIndex=1;detector.SelectedIndex=2;Settle();
            precision.IsChecked=false;Settle();
            Check(Plan().Contains("2 个")&&!Plan().Contains("人脸")&&!strength.IsEnabled&&!ActiveOptions().UseIndependent,
                "关闭复核后只显示基础检测");
            using(var json=JsonDocument.Parse(File.ReadAllBytes(file))){
                Check(json.RootElement.GetProperty("Mode").GetInt32()==1&&json.RootElement.GetProperty("Detector").GetInt32()==2&&
                    !json.RootElement.GetProperty("Precision").GetBoolean()&&
                    ActiveOptions() is {Precision:false,Tiled:true,Secondary:true,Sticker.Length:262144}&&
                    Children<Image>(review).Any(i=>i.IsVisible&&i.Source is BitmapSource {PixelWidth:256,PixelHeight:256}),
                    "关闭减少误遮与双模型分块、笑脸贴纸同时保存并传入新任务");
            }
            review.Close();Settle();ClearStyleCache();
            Click(creator,"OpenPostingHolds");Verify(5);
            Check(!Named<Button>(creator,"ResumePostingHold").IsEnabled,"没有可恢复的退回单集时禁止解除停投");
            review=Open(creator,"MosaicReviewHolds","打码审阅");
            precision=Named<CheckBox>(review,"MosaicPrecision");
            Check(Option(review,"马赛克").SelectedIndex==1&&Option(review,"动漫检测").SelectedIndex==2&&precision.IsChecked==false,
                "从停投名单重开审阅，读取已保存的关闭选择");
            precision.IsChecked=true;Settle();
            using(var json=JsonDocument.Parse(File.ReadAllBytes(file)))
                Check(json.RootElement.GetProperty("Precision").GetBoolean()&&ActiveOptions() is {Precision:true,Tiled:true,Secondary:true},
                    "重新开启减少误遮不会重置分块和双模型");
            review.Close();Settle();ClearStyleCache();
            const string legacy="""{"Mode":1,"Detector":0,"Custom":null}""";
            File.WriteAllText(file,legacy);
            review=Open(creator,"MosaicReviewHolds","打码审阅");
            Check(Plan().Contains("1 个")&&!Plan().Contains("人脸"),"单模型模式不承诺额外复核");
            Check(Named<CheckBox>(review,"MosaicPrecision").IsChecked==true&&Option(review,"马赛克").SelectedIndex==1&&
                Option(review,"动漫检测").SelectedIndex==0&&ActiveOptions() is {Precision:true,Tiled:false,Secondary:false}&&
                File.ReadAllText(file)==legacy,"旧设置缺少减少误遮时默认勾选，保留模型和贴纸且不主动改写原设置");
            // Exercise seek controls with a capture callback and no media player.
            var (sample,indexData)=CheckMosaicMarkers(work);
            Check(!MosaicGpuSafety.Blocked,"隔离工作区初始不拦截打码");
            using(var active=MosaicGpuSafety.Begin()){
                Check(MosaicGpuSafety.Blocked&&!MosaicGpuSafety.Acknowledge(),"活动中的显卡保护不可手动移除");
                active.Completed();
            }
            Check(!MosaicGpuSafety.Blocked,"正常退出清除本次保护");
            using(MosaicGpuSafety.Begin()){}
            Check(MosaicGpuSafety.Blocked,"异常退出后再次启动不会自动重跑打码");
            void RefreshProtection(){
                typeof(CreatorWorkspace).GetMethod("RefreshMosaicList",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(creator,null);
                Settle();
            }
            RefreshProtection();
            Check(Named<Button>(review,"ReviewMosaicGpuProtection").IsVisible&&
                  !Named<Button>(review,"RedoAllMosaicPreviews").IsEnabled&&
                  Named<TextBlock>(review,"MosaicRedoProgress").Text.Contains("显卡保护"),
                "打码审阅明确显示保护原因，锁定重做入口");
            bool denied=false;
            try{using var nested=MosaicGpuSafety.Begin();}catch(IOException){denied=true;}
            Check(denied&&MosaicGpuSafety.Acknowledge()&&!MosaicGpuSafety.Blocked,"仅显式确认可清除中断标记");
            RefreshProtection();
            Check(!Named<Button>(review,"ReviewMosaicGpuProtection").IsVisible,"解除后隐藏保护按钮");
            var resume=new MosaicRedoCheckpoint(123456);
            var options=ActiveOptions();
            var sampleRound=new NativeSeriesRound(Guid.NewGuid(),"show",3,1,"原片",new string('D',64),
                EpisodeSplit.DefaultSeries,0,new string('A',64),"10,20");
            var held=new PostingHold("show","测试作品",200,5,1234,"仅此集"){
                Subject=3,SeriesEnabled=true,Policy=new("show",3,200,EpisodeSplit.DefaultSeries),
                Review=new NativeReview(123456,200,5,1234,"BV-example","原稿",1,false,NativeReview.SexualHold,"退回"){
                    SeriesRound=sampleRound
                },
                Receipt=new NativePost(123456,200,5,"原稿","abc",1234,"BV-example","退回",DateTimeOffset.UtcNow)
            };
            string Stamp(PostingHold h,AnimeMosaicResult c,MosaicOptions o)=>MosaicRedoCheckpoint.Stamp(h,c,o);
            var initialStamp=Stamp(held,sample,options);
            Check(options.ReviewMode==MosaicReviewMode.Balanced&&
                initialStamp!=Stamp(held,sample,options with{ReviewMode=MosaicReviewMode.Full}),
                "旧设置迁移为均衡，改档后不能续做旧任务");
            var later=Stamp(held with{Episode=8},sample,options);
            resume.Save([initialStamp,later]);
            var afterCrash=new MosaicRedoCheckpoint(123456);
            var checkpointPath=Directory.GetFiles(Path.Combine(work,"单集打码"),"待重做-*.json").Single();
            var savedText=File.ReadAllText(checkpointPath);
            Check(savedText.Length<160&&!savedText.Contains("BV-example")&&
                Stamp(held with{Policy=held.Policy! with{Token=Guid.NewGuid()}},sample,options)!=initialStamp&&
                Stamp(held with{Review=held.Review! with{SeriesRound=sampleRound with{Token=Guid.NewGuid()}}},sample,options)!=initialStamp,
                "只存摘要，回执文字不落盘，原分 P 轮次变化不接续");
            File.WriteAllText(checkpointPath,"[\"broken\"]");
            bool broken=false;
            try{afterCrash.Load();}catch(InvalidDataException){broken=true;}
            Check(broken,"损坏的中断记录不会用于接续");
            resume.Save([initialStamp,later]);
            Check(afterCrash.Load().SequenceEqual([initialStamp,later])&&new MosaicRedoCheckpoint(123457).Load().Length==0,
                "异常退出可按原顺序找回本账号的两集，其他账号不可见");
            Check(Stamp(held with{Receipt=held.Receipt! with{Aid=555}},sample,options)!=initialStamp&&
                Stamp(held,sample with{File="新副本"},options)!=initialStamp&&
                Stamp(held,sample with{SourceHash="新原片"},options)!=initialStamp&&
                Stamp(held,sample,options with{Precision=!options.Precision})!=initialStamp&&
                Stamp(held,sample,options with{Sticker=[42]})!=initialStamp,
                "换稿、已完成、换原片、改精度或更换贴纸不继承旧重做请求");
            Check(MosaicRedoCheckpoint.Match(afterCrash.Load(),new[]{(later,8),("changed",5)}).SequenceEqual([8])&&
                MosaicRedoCheckpoint.Match(afterCrash.Load(),new[]{(later,8),(later,9)}).Length==0,
                "逐集核对，只续做未变的唯一目标，回执冲突时跳过");
            afterCrash.FinishOne(initialStamp);
            Check(resume.Load().SequenceEqual([later]),"完成或取消单集后不因意外退出再次重做");
            afterCrash.Clear();
            Check(resume.Load().Length==0,"手动取消整批后不再接续");
            var positions=new List<double>();
            var markers=new MosaicSegmentList(indexData with{FaceContacts=[indexData.Masked[2]]},positions.Add);
            var markerWindow=new Window{Owner=review,Width=270,Height=380,Opacity=0,ShowActivated=false,ShowInTaskbar=false,Content=markers};
            markerWindow.Show();Settle();markerWindow.UpdateLayout();
            var times=Named<ComboBox>(markers,"MosaicSegmentPicker");
            Check(times.Items.Count==132&&positions.Count==0&&!Named<Button>(markers,"MosaicPreviousSegment").IsEnabled,
                "载入完整定位表不播放、不跳转，首段不可再往前");
            Click(markers,"MosaicNextSegment");
            Check(positions.Count==1&&Math.Abs(positions[0]-indexData.Masked[1].Start+1)<1e-6,"下一段从目标前一秒播放");
            times.SelectedIndex=131;Settle();
            Check(!Named<Button>(markers,"MosaicNextSegment").IsEnabled&&positions.Count==2,"可以直达最后一段，不能越界");
            Click(markers,"MosaicPossibleMisses");
            Check(times.Items.Count==2&&times.SelectedIndex==0&&positions.Count==2&&
                Named<TextBlock>(markers,"MosaicSegmentGuide").Text.Contains("线索"),"切换疑似漏遮只展示线索，不自动播放");
            Click(markers,"MosaicPlaySegment");Click(markers,"MosaicNextSegment");Click(markers,"MosaicPreviousSegment");
            Check(positions.Count==5&&Math.Abs(positions[^1]-indexData.PossibleMisses[0].Start+1)<1e-6,"漏遮线索可回放与前后跳转");
            Click(markers,"MosaicFaceContacts");
            Check(times.Items.Count==1&&positions.Count==5&&Named<TextBlock>(markers,"MosaicSegmentGuide").Text.Contains("下巴"),
                "人脸附近独立定位不自动播放");
            Click(markers,"MosaicPlaySegment");
            Check(positions.Count==6&&Math.Abs(positions[^1]-indexData.Masked[2].Start+1)<1e-6,"人脸定位从目标前一秒播放");
            Click(markers,"MosaicMasked");
            Check(times.SelectedIndex==131&&positions.Count==6,"三份清单分别保留选段位置");
            markerWindow.Close();Settle();
            // No media is opened. Check the previous-copy player before playback.
            var compare=MosaicPlayer.CompareAsync(review,"模拟单集","原片 00:00:06.0–00:00:09.5",sample,CancellationToken.None);
            Settle();
            var player=review.OwnedWindows.OfType<Window>().Single(w=>AutomationProperties.GetAutomationId(w)=="MosaicComparisonWindow");
            player.Opacity=0;player.ShowInTaskbar=false;player.UpdateLayout();
            Check(Named<Button>(player,"MosaicFeedback0").Content.ToString()!.Contains("00:00:06.0")&&
                Named<Button>(player,"MosaicRange0").Content.ToString()!.Contains("00:00:04.1")&&
                Named<TextBlock>(player,"MosaicIndexHint").Text.Contains("播放后"),"打开前保留平台定位及摘要，不假定固定帧率");
            Check(!Children<Button>(player).Any(b=>b.Name=="ApplyMosaic")&&!Children<CheckBox>(player).Any(b=>b.Name=="ReviewedMosaic")&&
                Named<Button>(player,"KeepMosaicHold").Content is "关闭对照","上次副本仅供对照，不显示确认和替换入口");
            Click(player,"KeepMosaicHold");
            var compareWait=Stopwatch.StartNew();
            while(!compare.IsCompleted&&compareWait.Elapsed<TimeSpan.FromSeconds(3)){Thread.Sleep(10);Settle();}
            Check(compare.IsCompletedSuccessfully&&!player.IsVisible,"关闭对照不会触发替换或恢复流程");
            review.Close();Settle();
            shell.Width=1510;shell.Height=900;Settle();
            Check(!picker.IsVisible&&Named<StackPanel>(creator,"CreatorPostPages").IsVisible,"宽窗显示投稿分组按钮");
            foreach(int index in new[]{0,1,4,5,10}){Click(creator,"CreatorPage"+index);Verify(index);}
            foreach(var (first,second) in new[]{(9,8),(2,3),(7,6)}){
                var button=Named<Button>(creator,"CreatorPage"+first);
                Pick(button,0);Verify(first);
                Pick(button,1);Verify(second);
            }
            Check(db.Control().Intent=="stopped"&&!db.Jobs().Any()&&!db.Submissions().Any()&&!CreatorProfile.Exists&&
                !creator.ContinuousRunning,"未登录、未启动队列或投稿");
        }finally{
            foreach(var owned in shell.OwnedWindows.OfType<Window>().ToArray())owned.Close();
            shell.AllowSessionExit();shell.Close();app.Shutdown();
            foreach(var path in new[]{download,output,cache,staged,passed})File.Delete(path);
        }
    }
}
