using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;
using Xuji.Core;
namespace Xuji.Desktop;
// The tab strip is replaced by the sidebar. Expose the selected content to Windows
// accessibility clients even though there are no visible TabItem headers.
public sealed class WorkspacePages:TabControl {
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()=>
        new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
}
public partial class MainWindow {
    static readonly (string Group,string Key,string Label,string Icon)[] MenuPages=[
        ("日常工作","工作台","概览","\uE80F"),
        ("日常工作","多源追番与自动下载","我的追番","\uE8F1"),
        ("日常工作","B站投稿与扫码登录","B 站投稿与回查","\uE8EF"),
        ("任务排查","实际逐集进度","逐集进度","\uE9D2"),
        ("任务排查","后台渲染","本地渲染任务","\uE786"),
        ("任务排查","素材盘点","素材盘点","\uE8B7"),
        ("任务排查","运行记录","运行记录","\uE81C"),
        ("工具与文件","剪辑与投稿工具","剪辑与素材","\uE8C6"),
        ("工具与文件","追番库","名称与合集绑定","\uE8F1"),
        ("工具与文件","名称记录","改名记录","\uE8A5"),
        ("工具与文件","站点监测","订阅源监测","\uE774"),
        ("工具与文件","目录监测","目录快照","\uE895"),
        ("工具与文件","发现与差集","快照缺集对照","\uE721"),
        ("工具与文件","逐集进度","快照分集明细","\uE9D2"),
        ("工具与文件","样片接收","单集收件","\uE896"),
        ("工具与文件","批量收件","批量收件","\uE896"),
        ("工具与文件","下载等待","收件等待原因","\uE823"),
        ("设置与维护","环境与路径","环境与路径","\uE713"),
        ("设置与维护","队列调度","本地队列设置","\uE8FD"),
        ("设置与维护","后台接续","本地任务交接","\uE823"),
        ("设置与维护","连续证据","离线运行时长","\uE9D9"),
        ("设置与维护","历史稿件核对","历史稿件导入","\uE8A1"),
        ("设置与维护","档案汇总","离线档案汇总","\uE8FD"),
        ("设置与维护","档案查重","离线档案查重","\uE721"),
        ("设置与维护","备份恢复","备份与恢复","\uE74E"),
        ("设置与维护","迁移预检","旧库迁移检查","\uE8B5"),
        ("设置与维护","导入冲突","导入冲突","\uE7BA"),
        ("设置与维护","开发范围","关于序集","\uE946"),
        ("离线演练","总览 / 演练任务","流程演练","\uE768"),
        ("离线演练","投稿准备","模拟投稿准备","\uE70F"),
        ("离线演练","传输进度","模拟传输","\uE898"),
        ("离线演练","离线投稿账本","模拟投稿记录","\uE8A5"),
        ("离线演练","回账等待","模拟待核回执","\uE823"),
        ("离线演练","每日投稿统计","模拟投稿统计","\uE9D2"),
        ("离线演练","模拟复核","模拟复核","\uE8EF"),
        ("离线演练","审核中心","审核规则与恢复","\uE8D7"),
        ("离线演练","合集核对","模拟合集核对","\uE8A9"),
        ("离线演练","合集修复","合集修复演练","\uE90F"),
        ("离线演练","清理演练","清理演练","\uE74D")
    ];
    readonly Dictionary<string,Button> navButtons=[];
    // Only create the icon and label when a destination becomes visible.
    // Matching a keyword or expanding a section can reuse the same controls.
    readonly Dictionary<string,Button> linksByKey=[];
    readonly Dictionary<string,TabItem> destinations=[];
    Brush ActivePage=Brushes.Transparent;
    Brush ActiveInk=Brushes.DarkSlateBlue;
    static readonly Brush RailInk=new SolidColorBrush(Color.FromRgb(65,81,106));
    static readonly Brush RailHint=new SolidColorBrush(Color.FromRgb(94,107,140));
    static readonly Brush OnlineInk=new SolidColorBrush(Color.FromRgb(8,121,99));
    static readonly Brush OnlineFill=new SolidColorBrush(Color.FromRgb(224,244,237));
    static readonly Brush OfflineFill=new SolidColorBrush(Color.FromRgb(231,235,247));
    static readonly Brush CardLine=new SolidColorBrush(Color.FromRgb(222,228,241));
    internal void ShowCurrentEpisodes()=>NavigatePage("实际逐集进度");
    void GoLocalRender(object sender,RoutedEventArgs e)=>NavigatePage("后台渲染");
    void GoLocalAssets(object sender,RoutedEventArgs e)=>NavigatePage("素材盘点");
    void ManageAutoTails(object sender,RoutedEventArgs e){
        AutoTailOverview.Edit(this);
        ShowMediaLocations();
    }
    void ShowMediaLocations(){
        AutoTailsInfo.Text=AutoTailOverview.Summary();
        AutoTailsInfo.ToolTip=AutoTailOverview.Summary(true);
        try{
            var folders=MediaLibraryPaths.ReadForEdit();
            RawLocation.Text="原片目录    "+folders.Download;
            OutputLocation.Text="出片目录    "+folders.Output;
            using var db=new Store(RuntimePaths.Database);
            MediaMode.Text=db.GetRenderPreferences().Description();
        }catch(Exception error)when(error is System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException or Microsoft.Data.Sqlite.SqliteException){
            RawLocation.Text=OutputLocation.Text="";
            MediaMode.Text="暂时无法读取制作设置，请检查「环境与路径」。";
        }
    }
    void InspectEpisodes(object sender,RoutedEventArgs args){
        if(DiscoveryGrid.SelectedItem is not DiscoveryRow row){DiscoverySummary.Text="请先选中要核对的番季。";return;}
        Panel<EpisodePanel>("逐集进度").SelectDiscovery(row);
        NavigatePage("逐集进度");
    }
    void ViewTitleHistory(object sender,RoutedEventArgs e){
        var id=Shows.SelectedItems.Count==1&&Shows.SelectedItem is ShowRow x?x.Id:"";
        NavigatePage("名称记录");
        Panel<TitleHistoryPanel>("名称记录").FilterBy(id);
    }
    bool fullScreen;
    WindowState previousState;
    WindowStyle previousStyle;
    ResizeMode previousResize;
    internal void SetFullScreen(bool enabled){
        if(enabled==fullScreen)return;
        if(enabled){
            previousState=WindowState;
            previousStyle=WindowStyle;
            previousResize=ResizeMode;
        }
        fullScreen=enabled;
        // Change chrome only in normal state. This keeps Windows' restore
        // bounds intact when entering from a maximized or snapped window.
        WindowState=WindowState.Normal;
        WindowStyle=enabled?WindowStyle.None:previousStyle;
        ResizeMode=enabled?ResizeMode.NoResize:previousResize;
        WindowState=enabled?WindowState.Maximized:previousState;
        FullScreenButton.Content=enabled?"\uE73F":"\uE740";
        FullScreenButton.ToolTip=enabled?"退出全屏 · Esc 或 F11":"全屏 · F11";
        AutomationProperties.SetName(FullScreenButton,enabled?"退出全屏":"全屏");
    }
    void SwitchWindowMode(object sender,RoutedEventArgs e)=>SetFullScreen(!fullScreen);
    bool? compactShell;
    void FitShell(){
        bool compact=desk.Spacing==1||ActualHeight<720||ActualWidth<1040;
        if(compact==compactShell)return;
        compactShell=compact;
        bool spacious=desk.Spacing==2&&!compact;
        RailWidth.Width=new GridLength(compact?181:spacious?224:208);
        BrandSuffix.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        TrayHint.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        StudioAccount.Margin=new Thickness(0,compact?6:11,0,0);
        foreach(var item in RailBottom.Children.OfType<Button>()){
            item.Padding=compact?new Thickness(8,4,8,4):new Thickness(8,6,8,6);
            item.Margin=new Thickness(0,0,0,compact?3:6);
        }
        RailTop.Margin=compact?new Thickness(12,8,12,2):new Thickness(16,19,16,10);
        RailBottom.Margin=compact?new Thickness(10,4,10,6):new Thickness(12,10,12,12);
        ShellHeading.Padding=compact?new Thickness(10,4,10,5):new Thickness(18,14,18,11);
        ShellState.Margin=compact?new Thickness(0,2,0,0):new Thickness(0,9,0,0);
        ShellFooter.Padding=compact?new Thickness(10,3,10,3):new Thickness(16,8,16,8);
        ShellBody.Margin=compact?new Thickness(7,3,7,3):new Thickness(18,4,18,5);
        PageTitle.FontSize=compact?18:22;
        // Keep the current page stable while the worker reports changing
        // file names or a long list of paused shows. Hover reveals the full text.
        RunState.TextWrapping=Status.TextWrapping=compact?TextWrapping.NoWrap:TextWrapping.Wrap;
        RunState.MaxHeight=Status.MaxHeight=PauseSummary.MaxHeight=compact?20:42;
        foreach(var link in navButtons.Values)link.MinHeight=compact?30:spacious?42:36;
        Home.SetCompact(compact,spacious);
    }
    void SetupWorkspace(){
        LoadDesk();
        SourceInitialized+=(_,_)=>{
            material=WindowMaterials.SetMain(this,!desk.Opaque);
            ShellRoot.Background=DeskPalette.Paint(DeskPalette.All[desk.Accent].Canvas,material?(byte)167:(byte)255);
        };
        SizeChanged+=(_,_)=>FitShell();
        Loaded+=(_,_)=>ScheduleFitTables();
        NavScroll.SizeChanged+=(_,_)=>RevealDestination();
        Title="序集 "+DesktopInstance.VersionLabel+" · 桌面工作台";
        Closed+=(_,_)=>CloseCreator();
        foreach(TabItem tab in Pages.Items)destinations.Add((string)tab.Header,tab);
        VersionText.Text="序集  ·  "+DesktopInstance.VersionLabel;
        Pages.SelectedItem=destinations["工作台"];
        ActualDatabasePath.Text=RuntimePaths.Database;
        Home.PostingTools=()=>EnsureCreator();
        Home.Navigate+=key=>{
            if(key=="多源追番与自动下载")ShowWatchLibrary();
            else if(key=="Bangumi")ShowBangumi();
            else NavigatePage(key);
        };
        Pages.SelectionChanged+=(_,e)=>{if(e.OriginalSource==Pages) SyncPage();};
        PageFilter.TextChanged+=(_,_)=>{BuildMenu();if(string.IsNullOrEmpty(PageFilter.Text))RevealDestination();};
        PageFilter.KeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){PageFilter.Clear();e.Handled=true;}
            if(e.Key==Key.Enter&&navButtons.Values.FirstOrDefault(b=>b.Visibility==Visibility.Visible) is {} choice){choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));e.Handled=true;}
        };
        KeyDown+=(_,e)=>{
            if(fullScreen&&e.Key==Key.Escape&&Keyboard.Modifiers==ModifierKeys.None){SetFullScreen(false);e.Handled=true;}
        };
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers==ModifierKeys.None&&e.Key==Key.F11){
                if(!e.IsRepeat)SetFullScreen(!fullScreen);
                e.Handled=true;return;
            }
            DeskKeys(e);
            if(e.Key==Key.K&&Keyboard.Modifiers==ModifierKeys.Control){
                PageFilter.Focus();PageFilter.SelectAll();e.Handled=true;
            }
        };
        ApplyDesk(false);
        SyncPage();
    }
    void NavigatePage(string key){
        if(!destinations.TryGetValue(key,out var tab))return;
        PageFilter.Clear();
        var section=MenuPages.First(x=>x.Key==key).Group;
        if(!IsPrimary(section)&&expanded.Add(section))BuildMenu();
        var previous=ActiveKey;
        Pages.SelectedItem=tab;
        if(previous!=key&&desk.Focus)BuildMenu();
        RevealDestination();
    }
    // When the sidebar is rebuilt or the window shrinks, WPF still has the old
    // offsets during SelectionChanged. Reveal the chosen row after layout.
    bool pendingReveal;
    void RevealDestination(){
        if(pendingReveal)return;
        pendingReveal=true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>{
            pendingReveal=false;
            if(!IsVisible||PageFilter.Text.Length!=0||!navButtons.TryGetValue(ActiveKey,out var link)||
               !link.IsVisible||NavScroll.ViewportHeight<=0)return;
            var top=link.TranslatePoint(new Point(0,0),Navigation).Y;
            var height=NavScroll.ViewportHeight;
            var padding=Math.Min(height/5,32);
            if(top<NavScroll.VerticalOffset+4)
                NavScroll.ScrollToVerticalOffset(Math.Max(0,top-padding));
            else if(top+link.ActualHeight>NavScroll.VerticalOffset+height-4)
                NavScroll.ScrollToVerticalOffset(top+link.ActualHeight+padding-height);
        }));
    }
    string ActiveKey=>(Pages.SelectedItem as TabItem)?.Header as string??"工作台";
    static bool IsPrimary(string group)=>group is "日常工作" or "任务排查";
    // Changing the rail layout must never redirect a local queue action to publishing.
    static bool HasWorkflowAction(string key)=>key is "工作台" or "多源追番与自动下载" or "实际逐集进度" or
        "B站投稿与扫码登录" or "剪辑与投稿工具" or "运行记录" or "环境与路径";
    readonly HashSet<string> expanded=[];
    T Panel<T>(string key) where T:UserControl {
        var tab=destinations[key];
        if(tab.Content==null)EnsurePanel(tab);
        return tab.Content as T??throw new InvalidOperationException("页面组件与导航配置不一致："+key);
    }
    // A handoff can need the target before it becomes visible. Build each panel
    // once, connect its events, then attach it so Loaded sees a complete view.
    void EnsurePanel(TabItem tab){
        if(tab.Tag is not Type type||!typeof(UserControl).IsAssignableFrom(type))return;
        var content=(UserControl)Activator.CreateInstance(type)!;
        switch(content){
            case TitleHistoryPanel titles:
                RegisterName("TitleBoard",titles);
                titles.OpenLibrary+=SelectLibraryEntry;
                break;
            case CatalogWatchPanel catalog:
                RegisterName("CatalogBoard",catalog);
                catalog.OpenDiscovery+=()=>{
                    if(ActiveKey=="发现与差集")RefreshDiscovery(this,new RoutedEventArgs());
                    else NavigatePage("发现与差集");
                };
                break;
            case EpisodePanel episodes:
                RegisterName("Episodes",episodes);
                episodes.Handoff+=pick=>{
                    Panel<InboxPanel>("批量收件").Preselect(pick);
                    NavigatePage("批量收件");
                };
                break;
            case InboxPanel inbox:
                RegisterName("InboxBoard",inbox);
                break;
            case ArchiveGatePanel gate:
                RegisterName("ArchiveGateView",gate);
                gate.CollectRequested+=account=>{
                    NavigatePage("档案汇总");
                    Panel<CapturePanel>("档案汇总").Prefill(account);
                };
                break;
            case CapturePanel capture:
                RegisterName("CaptureViewPanel",capture);
                capture.CheckRequested+=async (account,row)=>{
                    NavigatePage("档案查重");
                    var target=Panel<ArchiveGatePanel>("档案查重");
                    target.Prefill(account,row.SiteId,row.Collection,row.Season,row.Episode);
                    await target.CheckCurrent();
                };
                break;
            case PostCheckPanel post:
                RegisterName("PostPanel",post);
                post.IdentityCleared+=()=>{
                    (destinations["档案查重"].Content as ArchiveGatePanel)?.Prefill("","","",0,0);
                    (destinations["档案汇总"].Content as CapturePanel)?.Prefill("");
                };
                post.CompareRequested+=(draft,site)=>{
                    NavigatePage("档案查重");
                    Panel<ArchiveGatePanel>("档案查重").Prefill(draft.Account,site,draft.Collection,draft.Season,draft.Episode);
                };
                break;
        }
        tab.Content=content;
    }
    void SelectLibraryEntry(string id){
        if(ActiveKey=="追番库")Refresh();else NavigatePage("追番库");
        var entry=libraryIndex.FirstOrDefault(x=>x.Row.Id==id);
        Archived.IsChecked=entry.Removed;
        if(Search.Text==id)ApplyLibraryFilter();else Search.Text=id;
        Shows.UnselectAll();
        var row=Shows.Items.OfType<ShowRow>().SingleOrDefault(x=>x.Id==id);
        if(row!=null){Shows.SelectedItem=row;Shows.ScrollIntoView(row);}
        else Status.Text="该条目不在当前名单，未改动记录。";
    }
    void SyncPage(){
        var key=ActiveKey;
        MarkVisit();
        if(Pages.SelectedItem is TabItem {Content:null,Tag:Type} tab)EnsurePanel(tab);
        ScheduleFitTables();
        var page=MenuPages.First(x=>x.Key==key);
        if(!IsPrimary(page.Group)&&expanded.Add(page.Group))BuildMenu();
        PageTitle.Text=page.Label;
        ShellBody.Background=key=="工作台"?Brushes.Transparent:Brushes.White;
        ShellBody.BorderBrush=key=="工作台"?Brushes.Transparent:CardLine;
        if(key=="多源追番与自动下载")SourceHost.Content??=new SourceWorkspace();
        if(key=="B站投稿与扫码登录")EnsureCreator();
        if(key=="环境与路径")InspectTools(this,new RoutedEventArgs());
        if(key=="剪辑与投稿工具")ShowMediaLocations();
        if(key=="发现与差集")RefreshDiscovery(this,new RoutedEventArgs());
        if(key=="队列调度")ViewDispatch(this,new RoutedEventArgs());
        DescribePage(key);
        foreach(var item in navButtons){
            item.Value.Background=item.Key==key?ActivePage:Brushes.Transparent;
            item.Value.Foreground=item.Key==key?ActiveInk:RailInk;
            item.Value.FontWeight=item.Key==key?FontWeights.SemiBold:FontWeights.Normal;
        }
        RevealDestination();
        Refresh();
    }
    void BuildMenu(){
        navButtons.Clear();Navigation.Children.Clear();
        string query=PageFilter.Text.Trim();
        var terms=query.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        string? group=null,topic=null;
        var pinned=desk.Pins;
        var entries=query.Length==0&&pinned.Length>0
            ?pinned.Select(key=>MenuPages.First(x=>x.Key==key)).Concat(MenuPages.Where(x=>!pinned.Contains(x.Key)))
            :MenuPages.AsEnumerable();
        foreach(var (category,key,label,icon) in entries){
            bool favorite=query.Length==0&&pinned.Contains(key);
            var section=favorite?"已固定":category;
            if(query.Length==0&&desk.Focus&&!favorite&&!IsPrimary(category)&&key!=ActiveKey)continue;
            var guide=GuideFor(key);
            var keywords=$"{section} {label} {key} {guide.Topic} {guide.Terms}";
            if(terms.Any(t=>!keywords.Contains(t,StringComparison.OrdinalIgnoreCase)))continue;
            bool fold=!favorite&&!IsPrimary(section)&&query.Length==0&&!desk.Focus;
            if(section!=group){
                group=section;topic=null;
                if(fold){
                    var toggle=new System.Windows.Controls.Primitives.ToggleButton{
                        Style=(Style)FindResource("NavButton"),MinHeight=compactShell==true?29:32,
                        Content=(expanded.Contains(group)?"⌄   ":"›   ")+group,
                        FontSize=13,Foreground=RailInk,FontWeight=FontWeights.SemiBold,
                        Background=expanded.Contains(group)?OfflineFill:Brushes.Transparent,
                        BorderThickness=new Thickness(0),Padding=new Thickness(11,6,4,6),
                        HorizontalContentAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,3,0),
                        IsChecked=expanded.Contains(group)
                    };
                    AutomationProperties.SetName(toggle,section);
                    toggle.ToolTip=string.Join("  ·  ",MenuPages.Where(p=>p.Group==section&&!pinned.Contains(p.Key))
                        .Select(p=>GuideFor(p.Key).Topic).Distinct());
                    toggle.Click+=(_,_)=>{
                        var offset=NavScroll.VerticalOffset;
                        if(!expanded.Remove(section))expanded.Add(section);
                        BuildMenu();
                        NavScroll.ScrollToVerticalOffset(offset);
                    };
                    Navigation.Children.Add(toggle);
                }else Navigation.Children.Add(new TextBlock{Text=group,Foreground=RailHint,FontSize=12,
                    FontWeight=FontWeights.SemiBold,Margin=new Thickness(10,7,0,3)});
            }
            if(fold&&expanded.Contains(section)&&guide.Topic!=topic){
                topic=guide.Topic;
                Navigation.Children.Add(new TextBlock{Text=topic,Foreground=RailHint,FontSize=12,Margin=new Thickness(10,8,0,2)});
            }
            bool visible=!fold||expanded.Contains(section);
            if(!linksByKey.TryGetValue(key,out var button)){
                button=new Button{Style=(Style)FindResource("NavButton")};
                AutomationProperties.SetName(button,label);
                AutomationProperties.SetHelpText(button,guide.Tip);
                button.Click+=(_,_)=>OpenPage(key);
                linksByKey.Add(key,button);
            }
            if(visible&&button.Content==null){
                var line=new StackPanel{Orientation=Orientation.Horizontal};
                line.Children.Add(new TextBlock{Text=icon,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=15,Width=23,VerticalAlignment=VerticalAlignment.Center});
                line.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
                button.Content=line;
            }
            button.MinHeight=compactShell==true?30:desk.Spacing==2?42:36;
            button.Background=ActiveKey==key?ActivePage:Brushes.Transparent;
            button.Foreground=ActiveKey==key?ActiveInk:RailInk;
            button.FontWeight=ActiveKey==key?FontWeights.SemiBold:FontWeights.Normal;
            button.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            button.ToolTip=(favorite?label+"  ·  Ctrl+"+(Array.IndexOf(pinned,key)+1):label)+"\n"+guide.Tip;
            Navigation.Children.Add(button);navButtons.Add(key,button);
        }
        if(navButtons.Count==0)Navigation.Children.Add(new TextBlock{Text="没有匹配的功能\n按 Esc 清空搜索",Foreground=RailHint,Margin=new Thickness(10)});
        if(desk.Focus&&query.Length==0){
            var tools=new Button{Content="显示全部功能",Style=(Style)FindResource("NavButton"),Foreground=ActiveInk};
            tools.Click+=(_,_)=>SaveDesk(desk with{Focus=false});
            Navigation.Children.Add(tools);
        }
        NavScroll.ScrollToTop();
    }
    void StartSaved(object sender,RoutedEventArgs args){
        if(!HasWorkflowAction(ActiveKey)){
            NavigatePage("队列调度");return;
        }
        ShowCreator();
        EnsureCreator().RequestWorkflow();
    }
    void ShowWatchLibrary(){
        ShowSources();
        ((SourceWorkspace)SourceHost.Content).OpenLibrary();
    }
    void ShowBangumi(){
        ShowSources();
        ((SourceWorkspace)SourceHost.Content).OpenBangumi();
    }
    void UpdateShell(Store store){
        var state=store.Control();
        (destinations["投稿准备"].Content as PostCheckPanel)?.Observe(store);
        var setting=store.Dispatch();
        var label="已保存："+setting.Label+" · "+setting.PriorityLabel;
        if(AppliedMode.Text!=label){
            AppliedMode.Text=label;
            if(state.Intent=="simulation"&&Selection().Priority==PriorityMode.Repairs&&setting.Priority==PriorityMode.Normal){
                PriorityChoice.SelectedIndex=(int)PriorityMode.Normal;
                if(StudioHost.Content is CreatorWorkspace pane)pane.ApplySavedPriority(PriorityMode.Normal);
                DispatchRows.ItemsSource=null;
                RepairSummary.Text="补档已核清，已切换为常规顺序。点击“只看计划”刷新。";
            }
        }
        var studio=StudioHost.Content as CreatorWorkspace;
        var live=studio?.ContinuousRunning==true;
        var requested=studio?.WorkflowStartRequested==true;
        var stage=studio?.StageLabel??"待登录";
        var group=MenuPages.First(x=>x.Key==ActiveKey).Group;
        StudioBadge.Text=group=="离线演练"?"离线工具":studio is {CurrentUid:>0}?"已登录":"未登录";
        var online=StudioBadge.Text=="已登录";
        StudioBadge.Foreground=online?OnlineInk:RailHint;
        StudioBadgePlate.Background=online?OnlineFill:OfflineFill;
        bool workflow=HasWorkflowAction(ActiveKey);
        StartQueueButton.Visibility=ActiveKey=="B站投稿与扫码登录"||!workflow&&
            ActiveKey is not ("样片接收" or "批量收件" or "下载等待" or "后台渲染" or "总览 / 演练任务")?
            Visibility.Collapsed:Visibility.Visible;
        StartQueueButton.Content=!workflow?"本地队列设置":live?"查看全流程":requested?"全流程启动中…":"启动 Bangumi 全流程…";
        StartQueueButton.ToolTip=!workflow?"查看本地计划和启动选项，不会自动启动":live?"返回当前投稿工作台，不重新启动":requested?"已收到启动请求，登录和目录核对完成后会自动开始":"核对当前账号和名单，确认后开始自动下载、出片与投稿";
        StartQueueButton.IsEnabled=!requested;
        RunState.Text=live?studio!.ActiveFlowLabel+" · "+stage:
            (state.Intent=="stopped"?"全流程未运行":"本机队列运行中 · "+setting.Label)+"   /   "+stage;
        RunState.ToolTip=RunState.Text+" · 代次 "+state.Generation;
        var held=store.Pauses().Where(x=>x.Paused).ToArray();
        void PauseControl(Button button,string scope,string title){
            bool paused=held.Any(x=>x.Scope==scope);
            button.Tag=paused;
            button.Content=(paused?"恢复":"暂停")+title;
            button.ToolTip=paused?$"解除{title}暂停。全流程需重新确认后启动。":
                live?$"暂停{title}并结束本次全流程授权。已提交的稿件仍可在工作台核对。":$"暂停{title}，不会删除已有文件或稿件。";
        }
        PauseControl(UploadPauseButton,"upload","上传");
        PauseControl(PreparationPauseButton,"preparation","准备");
        var names=held.Any(x=>x.Scope=="show")?store.Shows().ToDictionary(x=>x.Id,x=>x.Site):new Dictionary<string,string>();
        var pauses=held.Select(x=>x.Scope switch{"upload"=>"上传","preparation"=>"准备",_=>"番剧 "+names.GetValueOrDefault(x.Key,x.Key)}).ToArray();
        PauseSummary.Visibility=pauses.Length==0?Visibility.Collapsed:Visibility.Visible;
        PauseSummary.Text="已暂停："+string.Join("、",pauses);
        if(ActiveKey=="工作台")store.ReadHome(()=>Home.Refresh(store,studio));
        LiveEpisodes.SetAccount(studio?.CurrentUid??0,studio?.CurrentDirectory);
    }
}
public sealed class StatusLabel : System.Windows.Data.IValueConverter {
    public object Convert(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>value switch{
        "queued"=>"排队中","ready"=>"就绪","copying"=>"正在接收","retry"=>"等待重试","paused"=>"已暂停","done"=>"已完成",
        "running"=>"处理中","completed"=>"已出片","needs_review" or "review"=>"待核实","cancelled"=>"已取消",
        "accepted"=>"模拟已受理","intent"=>"等待回执","unknown"=>"结果待核实","throttled"=>"额度受限",
        "retry_ready"=>"等待再提交","rejected"=>"已拒绝",_=>value
    };
    public object ConvertBack(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>System.Windows.Data.Binding.DoNothing;
}
