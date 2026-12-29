using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class MultiSourceWindow:Window {
    public MultiSourceWindow():this(false){}
    public MultiSourceWindow(bool startPublicWatch):this(startPublicWatch,false){}
    internal MultiSourceWindow(bool startPublicWatch,bool sourceOrder){
        SourceUi.Dialog(this);
        Title="多源追番 · 搜索与追踪";Width=1050;Height=700;MinWidth=760;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var board=new SourceWorkspace();
        Content=board;
        if(sourceOrder)board.ShowSourceOrder();
        if(startPublicWatch)ContentRendered+=(_,_)=>board.StartWatch();
        Closed+=(_,_)=>board.StopWork();
    }
}
public sealed class SourceWorkspace:UserControl {
    readonly BangumiWatchPanel watch=new();
    readonly BangumiPanel calendar=new();
    internal void OpenLibrary(){
        if(tabs.SelectedIndex==tabs.Items.Count-1){if(watch.IsLoaded)watch.Reload();}
        else tabs.SelectedIndex=tabs.Items.Count-1;
    }
    internal void OpenBangumi(){
        if(tabs.SelectedIndex==1){if(calendar.IsLoaded)calendar.Reload();}
        else tabs.SelectedIndex=1;
    }
    internal void ShowSourceOrder()=>tabs.SelectedIndex=0;
    public void StartWatch()=>watch.BeginWatching();
    public void StartDownloads()=>watch.StartDownloads();
    internal bool CanStartDownloads=>!busy&&searchToken==null&&watch.CanStartDownloads;
    internal bool DownloadsRunning=>watch.DownloadsRunning;
    internal string? FlowFailure=>watch.FlowFailure;
    internal CreatorWorkflowStageSnapshot[] WorkflowStages=>watch.WorkflowStages;
    public void StopWork(){searchToken?.Cancel();watch.StopWork();}
    readonly TabControl tabs=new();
    readonly ComboBox shows=new(){Name="SourceShow",Width=250,DisplayMemberPath="Label",SelectedValuePath="Id"};
    readonly ComboBox provider=new(){Width=175,SelectedValuePath="Id"};
    readonly TextBox season=new(){Name="SourceSeason",Width=48,Text="1",MaxLength=4};
    readonly TextBox keyword=new(){Width=165,MaxLength=180};
    readonly CheckBox consent=new(){Content="已获准保存本次 RSS / Atom 附件链接"};
    readonly TextBlock status=Note("全部停止时可按顺序联网检索公开标题，或导入本机快照。");
    readonly Button online=new(){Name="OnlineSourceSearch",Content="按顺序联网搜索",Padding=new Thickness(11,6,11,6)};
    readonly Button cancel=new(){Name="CancelSourceSearch",Content="取消搜索",Visibility=Visibility.Collapsed};
    readonly Button syncUpstream=new(){Name="SyncAnimeFlowUpstream",Content="检查 AnimeFlow 上游更新",Padding=new Thickness(11,6,11,6),ToolTip="每 12 小时核对一次。只采用与内置请求兼容的搜索字段。全源模式下自动纳入新增且已适配的来源，保留手动关闭和排序。"};
    readonly Button syncAnimeko=new(){Name="SyncAnimekoUpstream",Content="更新 Animeko 订阅",Padding=new Thickness(11,6,11,6),
        ToolTip="核对网页、JSON 和 RSS 两份目录。全源模式将自动启用可查集的订阅。正片仍须由本机授权的同站来源核实。"};
    readonly DispatcherTimer upstreamTimer=new(){Interval=TimeSpan.FromHours(12)};
    CancellationTokenSource? searchToken;
    SourceRoute? playRoute;
    PlayMedia? playMedia;
    readonly TextBlock policy=Note("");
    Dictionary<int,DownloadPreview> previews=new();
    Dictionary<string,string> access=new();
    SourceProvider[] allSources=[];
    IReadOnlyDictionary<string,AnimekoPeer> peers=new Dictionary<string,AnimekoPeer>();
    HashSet<string> poolCandidates=[];
    bool sourcePoolActive;
    readonly Button allAdapted=new(){Name="UseAllAdaptedSources",Content="启用全部适配来源（简中优先）",Padding=new Thickness(10,5,10,5)};
    Dictionary<string,int> ranks=new();
    Dictionary<string,string> blockedLines=new();
    Dictionary<string,WatchHostStatus> restricted=new();
    static bool FeedInfo(SourceProvider source)=>source.Subscription?.Type=="rss";
    string SourceUsage(SourceProvider source){
        if(!source.Enabled)return !source.CanLookup&&!source.SupportsDownload?"未适配":"已停用";
        if(restricted.TryGetValue(source.Id,out var site))return site.SummaryLabel;
        if(FeedInfo(source))return "BT 订阅 · 查集";
        if(!source.SupportsDownload)return source.CanLookup?"只查集":"未适配";
        return access.GetValueOrDefault(source.Id,"待核对");
    }
    string SourceCondition(SourceProvider source){
        string note=restricted.TryGetValue(source.Id,out var site)?site.ReviewLabel(DateTimeOffset.UtcNow)+" · ":"";
        if(FeedInfo(source))return note+"RSS 只读取番名与集号，不下载种子或正片";
        var peer=peers.GetValueOrDefault(source.Id);
        return note+(blockedLines.TryGetValue(source.Id,out var names)?"已排除 "+names+" · ":"")+
            (peer is {Provider.Length:>0}?"同站 "+Friendly(peer.Name)+" · "+peer.Status+" · ":"")+source.Format;
    }
    readonly ComboBox sourceScope=new(){Name="SourceScope",Width=135,SelectedIndex=0,
        ToolTip="站点受限是临时网络、验证或频率限制。有黑名单线路只筛选已屏蔽部分线路的来源。",
        ItemsSource=new[]{"全部来源","可参与下载","仅搜索","搜索停用","待适配或受限","有黑名单线路","Animeko 订阅","可查集的订阅","全部适配来源","有同站正片源","站点受限","BT / RSS 查集"}};
    readonly Button pausedSourceFilter=new(){Name="ShowRestrictedSources",Content="临时受限",
        ToolTip="仅查看暂时受限的来源。站点到期后可复核，换网后请到「我的追番」复核到期站点。"};
    readonly Button blockedLineFilter=new(){Name="ShowBlockedSources",Content="有屏蔽线路",
        ToolTip="只看含广告屏蔽、手动禁用或默认排除线路的来源。请在「线路黑名单」核对具体线路。"};
    readonly TextBox sourceQuery=new(){Name="SourceFilter",Width=166,MaxLength=120};
    readonly TextBlock orderMatches=Note("");
    readonly Button moveUp=new(){Name="SourceUp",Content="上移"},moveDown=new(){Name="SourceDown",Content="下移"};
    readonly Button lastCheck=new(){Name="LastSourceCheck",Content="上次检测",Visibility=Visibility.Collapsed};
    SourceInspectionSnapshot? inspection;
    readonly TextBlock downloadScope=new(){Name="ActiveDownloads",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly DataGrid order=Table("SourceOrder",("来源","Name",180),("分组","Family",110),("规则及适配状态","Format",360),("参与搜索","Active",100),("代号","Id",200));
    readonly DataGrid hits=Table("SourceHits",("来源","Provider",155),("候选标题","Title",240),("匹配","Verdict",90),("追踪","Binding",80),("详情标识","Link",310));
    readonly DataGrid routes=Table("SourceEpisodes",("集","Episode",54),("分集来源","Provider",149),("线路","Line",115),("上游集","OriginalLabel",80),("番名","Title",175),("备选数","Alternatives",75),("记录","Kind",160));
    bool updating,busy,syncingUpstream,sourceReady;
    string directoryNotice="";
    readonly TextBlock blockedNotice=Note(PlaybackLineBlocklist.Notice);
    readonly CheckBox allRouteDetails=new(){Name="AllRouteDetails",Content="全部列",VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(10,0,12,0),ToolTip="窄窗口也显示番名、备选数和记录。可横向滚动查看。"};
    string ShowId=>shows.SelectedValue as string??throw new InvalidOperationException("请在「我的追番」中添加或选择番剧。");
    int Season=>int.TryParse(season.Text,out var n)&&n is >=1 and <=9999?n:throw new InvalidOperationException("季号须为 1–9999");
    string ProviderId=>provider.SelectedValue as string??throw new InvalidOperationException("请选择来源");
    SourceProvider Row=>order.SelectedItem as SourceProvider??throw new InvalidOperationException("请选择来源行");
    SourceCandidate Hit=>hits.SelectedItem as SourceCandidate??throw new InvalidOperationException("请选择一条候选");
    static TextBlock Note(string text)=>new(){Text=text,Foreground=SourceUi.Secondary,FontSize=13,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,3,2,4),VerticalAlignment=VerticalAlignment.Center};
    internal static string Friendly(string name)=>name switch {
        "原站 FSDM" or "FSDM"=>"番薯动漫（原站）",
        "xfdmnext"=>"稀饭动漫（xfdmnext）",
        "AniCh 备选"=>"AniCh 聚合源",
        "NeoSekai(需要梯子访问)"=>"NeoSekai",
        "动漫共和国(应该只是个蹭热度的网站)"=>"动漫共和国",
        "Fantuan"=>"饭团（Fantuan）",
        _=>name
    };
    sealed class SourceLabel:IValueConverter {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>value is string s?Friendly(s):value;
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    static Binding LabelBinding(string key)=>new(key){Mode=BindingMode.OneWay,Converter=new SourceLabel()};
    sealed class SnapshotLabel(Func<object,string> label):IValueConverter {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>label(value);
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    static DataGridTextColumn SnapshotColumn(string header,int width,Func<object,string> label)=>new(){
        Header=header,Width=width,Binding=new Binding{Mode=BindingMode.OneWay,Converter=new SnapshotLabel(label)}
    };
    void ConfigureSourceColumns(){
        policy.Name="SourcePolicy";
        var label=new FrameworkElementFactory(typeof(TextBlock));
        label.SetBinding(TextBlock.TextProperty,LabelBinding(nameof(SourceProvider.Name)));
        label.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        label.SetBinding(ToolTipProperty,LabelBinding(nameof(SourceProvider.Name)));
        provider.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        provider.ItemTemplate=new DataTemplate{VisualTree=label};
        var box=new FrameworkElementFactory(typeof(CheckBox));
        SourceUi.Toggle(box);
        box.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        box.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        box.SetValue(ToolTipProperty,"仅在队列停止时可更改下载授权，不改变搜索设置。");
        box.SetBinding(IsEnabledProperty,new Binding(nameof(SourceProvider.SupportsDownload)));
        box.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Name"){StringFormat="允许下载：{0}",Converter=new SourceLabel()});
        box.SetBinding(CheckBox.IsCheckedProperty,new Binding(nameof(SourceProvider.DownloadAllowed)){Mode=BindingMode.OneWay});
        box.AddHandler(CheckBox.ClickEvent,new RoutedEventHandler(ChangeDownload));
        order.Columns.Insert(1,new DataGridTemplateColumn{Header="允许下载",Width=95,CellTemplate=new DataTemplate{VisualTree=box}});
        order.Columns.Insert(2,SnapshotColumn("用途 / 状态",132,x=>x is SourceProvider p?SourceUsage(p):""));
        order.Columns[0]=SnapshotColumn("顺序 · 来源",194,x=>x is SourceProvider p?$"{ranks.GetValueOrDefault(p.Id):00}   {Friendly(p.Name)}":"");
        order.Columns[4]=SnapshotColumn("线路与站点说明",315,x=>x is SourceProvider p?SourceCondition(p):"");
        order.SelectionChanged+=(_,_)=>{
            if(!updating&&order.SelectedItem is SourceProvider p&&tabs.SelectedIndex==0)
                status.Text=Friendly(p.Name)+" · "+SourceCondition(p);
        };
        hits.Columns.Insert(1,SnapshotColumn("来源权限",146,x=>x is SourceCandidate h?access.GetValueOrDefault(h.Source,"待核对"):""));
        routes.Columns.Insert(2,SnapshotColumn("该来源自动下载",149,x=>x is SourceRoute r?previews.GetValueOrDefault(r.Episode)?.Status??"":""));
        routes.Columns.Insert(3,SnapshotColumn("本集自动候选",172,x=>x is SourceRoute r&&
            previews.GetValueOrDefault(r.Episode) is {Candidate.Length:>0} p?Friendly(p.Candidate):"暂无"));
        static void Fit(DataGrid grid,int fill,params double[] minimum){
            // WPF shrinks every fixed column before showing a scroll bar for
            // star-sized columns. Keep switches, episode numbers and headings readable.
            for(int i=0;i<minimum.Length;i++)grid.Columns[i].MinWidth=minimum[i];
            grid.Columns[fill].Width=new DataGridLength(1,DataGridLengthUnitType.Star);
        }
        Fit(order,4,177,81,119,90,156,82,180);
        Fit(hits,5,130,119,138,63,62,106);
        Fit(routes,4,48,138,123,150,90,72,106,71,123);
        order.Columns[6].Visibility=Visibility.Collapsed;
        order.SizeChanged+=(_,e)=>order.Columns[3].Visibility=e.NewSize.Width<825?Visibility.Collapsed:Visibility.Visible;
        void FitRouteDetails(){
            bool all=allRouteDetails.IsChecked==true;
            double width=routes.ActualWidth;
            routes.Columns[6].Visibility=all||width>=870?Visibility.Visible:Visibility.Collapsed;
            routes.Columns[7].Visibility=all||width>=750?Visibility.Visible:Visibility.Collapsed;
            routes.Columns[8].Visibility=all||width>=965?Visibility.Visible:Visibility.Collapsed;
            allRouteDetails.Visibility=width<965?Visibility.Visible:Visibility.Collapsed;
        }
        routes.SizeChanged+=(_,_)=>FitRouteDetails();
        allRouteDetails.Click+=(_,_)=>FitRouteDetails();
    }
    void ChangeDownload(object sender,RoutedEventArgs e){
        if(sender is not CheckBox {DataContext:SourceProvider selected} box)return;
        bool allow=box.IsChecked==true;
        box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
        if(updating||busy){status.Text="请等待当前操作完成后再调整下载授权。";return;}
        Run(db=>{
            if(db.Control().Intent!="stopped")throw new InvalidOperationException("请先停止队列，再调整下载授权。");
            db.SetSourceDownload(selected.Id,allow);
            Reload(db,selected.Id);
            if(order.SelectedItem!=null)order.ScrollIntoView(order.SelectedItem);
            status.Text=Friendly(selected.Name)+(allow?" 已允许下载。":" 已取消下载授权。")+"参与搜索设置未更改。";
        });
    }
    void FilterOrder(string? preferred=null){
        string query=sourceQuery.Text.Trim();
        bool Match(SourceProvider item){
            if(query!=""&&!Friendly(item.Name).Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !item.Name.Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !item.Family.Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !item.Id.Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !SourceUsage(item).Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !SourceCondition(item).Contains(query,StringComparison.OrdinalIgnoreCase)&&
                !(peers.GetValueOrDefault(item.Id) is {Provider.Length:>0} peer&&Friendly(peer.Name).Contains(query,StringComparison.OrdinalIgnoreCase)))return false;
            return sourceScope.SelectedIndex switch{
                1=>access[item.Id]=="可参与下载",
                2=>item.Enabled&&!item.DownloadAllowed,
                3=>!item.Enabled,
                4=>item.Enabled&&item.DownloadAllowed&&access[item.Id]!="可参与下载"||item.IsAnimekoRule&&!item.CanLookup,
                5=>blockedLines.ContainsKey(item.Id),
                6=>item.IsAnimekoRule,
                7=>item.IsAnimekoRule&&item.CanLookup,
                8=>poolCandidates.Contains(item.Id),
                9=>peers.GetValueOrDefault(item.Id) is {Provider.Length:>0},
                10=>restricted.ContainsKey(item.Id),
                11=>FeedInfo(item),
                _=>true
            };
        }
        preferred??=(order.SelectedItem as SourceProvider)?.Id;
        bool filtered=sourceScope.SelectedIndex>0||query!="";
        var visible=filtered?allSources.Where(Match).ToArray():allSources;
        order.ItemsSource=visible;
        order.SelectedItem=visible.FirstOrDefault(x=>x.Id==preferred);
        orderMatches.Text=$"{visible.Length} / {allSources.Length}";
        if(!updating&&tabs.SelectedIndex==0)
            status.Text=filtered?"筛选仅改变显示范围。序号为全局顺序，清除筛选后可移动来源。":
                $"{PlaybackLineBlocklist.Notice}。授权不代表实测下载成功。";
        moveUp.IsEnabled=moveDown.IsEnabled=!filtered;
        moveUp.ToolTip=moveDown.ToolTip=filtered?"清除筛选后按全部来源调整顺序。":"按全局顺序移动选中来源。";
    }
    static DataGrid Table(string name,params (string caption,string key,int width)[] columns){
        var grid=new DataGrid{Name=name,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,
            HeadersVisibility=DataGridHeadersVisibility.Column,CanUserSortColumns=false,RowHeight=34,Background=Brushes.White};
        foreach(var (caption,key,width) in columns)grid.Columns.Add(new DataGridTextColumn{Header=caption,Binding=key is "Name" or "Provider"?LabelBinding(key):new Binding(key),Width=width});
        return grid;
    }
    static WrapPanel Line(params UIElement[] children){
        var line=new WrapPanel();
        foreach(FrameworkElement child in children){
            child.VerticalAlignment=VerticalAlignment.Center;child.Margin=new Thickness(0,3,8,3);line.Children.Add(child);
        }
        return line;
    }
    Button Act(string title,Action<Store> action,string name=""){
        var b=new Button{Name=name,Content=title,Padding=new Thickness(11,6,11,6)};
        b.Click+=(_,_)=>Run(action);return b;
    }
    void Run(Action<Store> action){
        if(updating||busy)return;
        try{using var db=new Store(RuntimePaths.Database);action(db);}
        catch(Exception ex){status.Text=ex.Message;}
    }
    FrameworkElement SourceNavigation(){
        // Keep the native tabs, keys and selected show. The visible order follows
        // the usual path from the library to manual search and episode downloads.
        var row=new WrapPanel{Name="SourcePages",Visibility=Visibility.Collapsed,Margin=new(0,2,0,0)};
        var links=new List<(int Index,Button Button)>();
        foreach(var (index,title,tip) in new[]{
            (4,"我的追番","按番剧设置追踪、下载、投稿和分 P，查看更新与暂时受限的站点。"),
            (1,"Bangumi 名单","浏览当季和日历，添加番剧，核对已有作品的关联。"),
            (2,"搜索与核对","选择番剧和季号，按来源搜索，核对标题、分集与字幕。"),
            (3,"按集追踪","检查自动候选，手动选集播放、下载或出片。"),
            (0,"来源顺序","调整来源顺序和下载权限，区分临时受限与已屏蔽线路。")}){
            var link=new Button{Name="SourcePage"+index,Content=title,ToolTip=tip,Padding=new(10,5,10,5),Margin=new(0,0,5,2)};
            link.Click+=(_,_)=>{
                if(index==4)OpenLibrary();
                else if(index==1)OpenBangumi();
                else tabs.SelectedIndex=index;
            };
            links.Add((index,link));row.Children.Add(link);
        }
        void Highlight(){
            foreach(var (index,button) in links){
                bool current=index==tabs.SelectedIndex;
                button.FontWeight=current?FontWeights.SemiBold:FontWeights.Normal;
                CreatorVisual.SetAction(button,current);
                if(current&&button.TryFindResource("Workspace.Teal")==null)
                    button.Background=button.BorderBrush=SourceUi.Accent;
            }
        }
        tabs.Loaded+=(_,_)=>{
            tabs.ApplyTemplate();
            if(VisualTreeHelper.GetParent((TabItem)tabs.Items[0]) is not Panel {IsItemsHost:true} strip)return;
            strip.Visibility=Visibility.Collapsed;
            row.Visibility=Visibility.Visible;
            Highlight();
        };
        tabs.SelectionChanged+=(_,e)=>{if(ReferenceEquals(e.OriginalSource,tabs))Highlight();};
        return row;
    }
    void Page(string title,UIElement body,params UIElement[] controls){
        var root=new DockPanel{Margin=new Thickness(0,8,0,0),Background=SourceUi.Canvas};
        if(body==order||body==routes||body==hits){
            var tools=new StackPanel();
            var section=body==order?SourceUi.Heading("\uE8FD","来源与授权",downloadScope):
                body==routes?SourceUi.Heading("\uE714","逐集选源",new DockPanel{Children={allRouteDetails,blockedNotice}}):SourceUi.Heading("\uE721","番名与线路核对");
            tools.Children.Add(section);
            foreach(var element in controls)tools.Children.Add(element);
            var card=SourceUi.Card(tools);
            var scroll=new ScrollViewer{Content=card,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
            root.SizeChanged+=(_,e)=>{
                bool compact=e.NewSize.Height<410;
                card.Padding=compact?new Thickness(12,5,12,5):new Thickness(14,11,14,11);
                card.Margin=new Thickness(0,0,0,compact?4:8);
                section.Margin=new Thickness(0,0,0,compact?3:6);
                scroll.MaxHeight=Math.Max(76,e.NewSize.Height-132);
            };
            DockPanel.SetDock(scroll,Dock.Top);root.Children.Add(scroll);
        }else foreach(var element in controls){DockPanel.SetDock(element,Dock.Top);root.Children.Add(element);}
        root.Children.Add(body is DataGrid list?SourceUi.List(list,body==routes?
            "还没有可见分集。在「搜索与核对」选定作品后，联网更新分集。":body==hits?
            "暂无匹配结果。选择已追踪的番剧后联网搜索，或清除标题筛选。":"未找到匹配来源，请清除筛选。"):body);
        tabs.Items.Add(new TabItem{Header=title,Padding=new Thickness(14,8,14,8),Content=root});
    }
    string? Pick(string title,string filter){
        var d=new OpenFileDialog{Title=title,Filter=filter,AddToRecent=false,CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
        return d.ShowDialog(Window.GetWindow(this))==true?d.FileName:null;
    }
    void ReadFile(string title,string filter,Func<Store,string,string> apply){
        var file=Pick(title,filter);
        if(file!=null)LoadFile(file,apply);
    }
    async void LoadFile(string file,Func<Store,string,string> apply){
        busy=true;IsEnabled=false;status.Text="正在读取本机快照…";
        try{
            string message=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return apply(db,FeedMonitorPanel.ReadLocal(file,true));
            });
            using var fresh=new Store(RuntimePaths.Database);
            Reload(fresh,provider.SelectedValue as string);
            status.Text=message;
        }catch(Exception ex){status.Text=ex.Message;}
        finally{busy=false;IsEnabled=true;}
    }
    public SourceWorkspace():this(null){}
    internal SourceWorkspace(Func<HttpMessageHandler>? giriTransport){
        status.Name="SourceStatus";
        Background=tabs.Background=SourceUi.Canvas;Foreground=SourceUi.Ink;FontSize=13;UseLayoutRounding=true;
        tabs.BorderThickness=new Thickness(0);tabs.Padding=new Thickness(0);
        SourceUi.Primary(online);
        SourceUi.AccentText(downloadScope);downloadScope.FontSize=13;
        blockedNotice.Foreground=SourceUi.Secondary;
        ConfigureSourceColumns();
        var root=new DockPanel{Margin=new Thickness(8,2,8,6),Background=SourceUi.Canvas};
        var header=new StackPanel();
        var folders=Act("下载与出片目录…",db=>MediaFoldersWindow.Edit(Window.GetWindow(this),db,status),"SourceMediaFolders");
        var standalone=Line(folders,Act("AniCh 账号…",_=>new AniChWindow{Owner=Window.GetWindow(this)}.ShowDialog(),"AniChAccountMain"));
        header.Children.Add(standalone);
        var context=Line(Note("番剧"),shows,Note("季"),season,Note("操作来源"),provider,
            Act("刷新",db=>{ReloadShows(db,shows.SelectedValue as string);Reload(db,provider.SelectedValue as string);}));
        context.Name="SourceContext";
        root.SizeChanged+=(_,e)=>{
            shows.Width=e.NewSize.Width<770?189:260;
            provider.Width=e.NewSize.Width<770?242:Math.Min(330,e.NewSize.Width-530);
        };
        header.Children.Add(context);
        header.Children.Add(policy);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var bottom=new DockPanel();
        DockPanel.SetDock(cancel,Dock.Right);bottom.Children.Add(cancel);
        bottom.Children.Add(new ScrollViewer{Content=status,MaxHeight=105,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        online.Click+=async (_,_)=>await SearchOnline();
        cancel.Click+=(_,_)=>searchToken?.Cancel();
        syncUpstream.Click+=async (_,_)=>await SyncAnimeFlowUpstream(true);
        syncAnimeko.Click+=async (_,_)=>await SyncAnimekoUpstream(true);
        Task RefreshIndexes()=>Task.WhenAll(SyncAnimeFlowUpstream(false),SyncAnimekoUpstream(false));
        upstreamTimer.Tick+=async (_,_)=>await RefreshIndexes();
        Loaded+=async (_,_)=>{
            standalone.Visibility=Window.GetWindow(this) is MainWindow?Visibility.Collapsed:Visibility.Visible;
            if(RuntimePaths.TestDirectory==null)upstreamTimer.Start();
            if(tabs.SelectedIndex is 0 or 2 or 3&&!sourceReady)Run(ActivateSources);
            if(RuntimePaths.TestDirectory==null)await RefreshIndexes();
        };
        Unloaded+=(_,_)=>upstreamTimer.Stop();
        root.Children.Add(tabs);Content=root;
        const string json="JSON|*.json";
        const string video="本地 MP4|*.mp4";
        void Move(Store db,int shift){var id=Row.Id;db.MoveSource(id,shift);Reload(db,id);status.Text="全局顺序已保存；已单独设定顺序的番季不受影响。";}
        moveUp.Click+=(_,_)=>Run(db=>Move(db,-1));moveDown.Click+=(_,_)=>Run(db=>Move(db,1));
        orderMatches.Name="SourceMatches";
        System.Windows.Automation.AutomationProperties.SetName(sourceScope,"按来源授权和黑名单筛选");
        sourceQuery.TextChanged+=(_,_)=>FilterOrder();
        sourceScope.SelectionChanged+=(_,_)=>FilterOrder();
        var clearSources=new Button{Content="清除筛选",Name="SourceReset"};
        clearSources.Click+=(_,_)=>{sourceScope.SelectedIndex=0;sourceQuery.Clear();};
        pausedSourceFilter.Click+=(_,_)=>{sourceQuery.Clear();sourceScope.SelectedIndex=10;};
        blockedLineFilter.Click+=(_,_)=>{sourceQuery.Clear();sourceScope.SelectedIndex=5;};
        var verifySearch=new Button{Name="VerifyBeforeSearch",Content="验证并重查所选来源…",Padding=new Thickness(10,6,10,6)};
        verifySearch.Click+=async (_,_)=>{
            if(busy||updating)return;
            try{
                busy=true;
                var p=Row;var show=ShowId;int n=Season;
                using var db=new Store(RuntimePaths.Database);
                var url=db.ManualSearchPage(show,n,p.Id);
                var dialog=new SiteVerifyWindow(p.Name,url,true,p.Profile?.IsApi==true){Owner=Window.GetWindow(this)};
                if(dialog.ShowDialog()!=true||dialog.PageBody is not {} body)return;
                if(db.ManualSearchPage(show,n,p.Id)!=url)throw new InvalidOperationException("搜索条件已变化，请重新核对。");
                var found=await db.SearchOnlineCoreAsync(show,n,new VerifiedPage(url,body),onlySource:p.Id);
                RefreshSearch(db);
                status.Text=p.Name+" · "+found.Single().Status;
            }catch(Exception ex){status.Text="所选来源未更新："+ex.Message;}
            finally{busy=false;}
        };
        var network=new ComboBox{Name="SourceNetworkMode",ItemsSource=new[]{"系统代理","自动","直连"},SelectedItem=SourceNetwork.Mode,MinWidth=115};
        network.SelectionChanged+=(_,_)=>{
            if(network.SelectedItem is not string mode||SourceNetwork.Mode==mode)return;
            try{SourceNetwork.Mode=mode;status.Text="来源网络已保存："+mode+"。虚拟网卡可能同时接管两种连接。";}
            catch(Exception ex){status.Text="保存网络设置失败："+ex.Message;network.SelectedItem=SourceNetwork.Mode;}
        };
        var parallel=new ComboBox{Name="SourceParallelSegments",ItemsSource=new[]{1,2,3,4},SelectedItem=SourceNetwork.SegmentParallelism,
            MinWidth=75,ToolTip="视频分片同时接收的数量。1 路最省资源，4 路为原默认值，下一次接收生效。"};
        parallel.SelectionChanged+=(_,_)=>{
            if(parallel.SelectedItem is not int value||SourceNetwork.SegmentParallelism==value)return;
            try{SourceNetwork.SegmentParallelism=value;status.Text=$"下一次接收视频时，每集最多并行下载 {value} 个分片。";}
            catch(Exception error){status.Text="并发设置未保存。"+error.Message;parallel.SelectedItem=SourceNetwork.SegmentParallelism;}
        };
        network.ToolTip="自动模式在连接失败时切换。内置浏览器和账号接口使用系统设置。";
        var options=new Expander{Header="网络和规则设置",Margin=new Thickness(4),Content=new StackPanel{Children={
            Line(Note("来源网络"),network,Note("每集并行下载分片数"),parallel,Note("1 路省资源，4 路为默认值。")),
            Line(verifySearch,syncUpstream,syncAnimeko,Act("导入 AnimeFlow 规则",_=>ReadFile("导入授权的搜索规则",json,(db,s)=>$"已读取 {db.ImportAnimeProfiles(s)} 份规则。"))),
            Note("停机后可改下载权限。上游每 12 小时更新。全源模式仅自动纳入新增且适配的来源，保留手动停用、暂停和本季固定。导入新规则会清除对应旧候选和绑定。")
        }}};
        options.Expanded+=(_,_)=>{order.Columns[6].Visibility=Visibility.Visible;ShowContext();};
        options.Collapsed+=(_,_)=>{order.Columns[6].Visibility=Visibility.Collapsed;ShowContext();};
        void ApplyDownloads(Store db,bool includeAniCh){
            var before=allSources;
            if(before.Length==0)throw new InvalidOperationException("请先刷新来源目录。");
            bool changed=includeAniCh?db.UsePrimaryAndAniChDownloads(before):db.UsePrimaryDownloads(before);
            Reload(db,"FSDM");
            status.Text=(changed?"已保存。":"设置未变。")+
                (includeAniCh?"三源预设，AniCh 需已登录，简中优先。":"双源预设，番薯、稀饭优先。")+
                "已关闭自动扩展。保留手动停用，实际可用范围见授权顺序，固定到其他来源的番季将等待。";
        }
        SourceUi.Primary(allAdapted);
        allAdapted.Click+=(_,_)=>Run(db=>{
            if(allSources.Length==0)throw new InvalidOperationException("请先刷新来源目录。");
            bool enabled=!sourcePoolActive;
            db.UseAllAdaptedSources(enabled,allSources,sourcePoolActive);
            Reload(db,"FSDM",false);
            status.Text=enabled?"全源模式已开启。新适配来源将自动纳入。手动关闭、站点暂停、黑名单和单季限制仍有效。":
                "已停止自动扩展，现有搜索和下载设置保持不变。";
        });
        Page("来源顺序",order,
            new WrapPanel{Children={
            Line(SourceUi.Search(sourceQuery,"来源、分组或编号"),sourceScope,orderMatches,clearSources,
                Act("刷新",db=>Reload(db,(order.SelectedItem as SourceProvider)?.Id),"SourceRefresh")),
            Line(pausedSourceFilter,blockedLineFilter)}},
            Line(allAdapted,
                Act("线路检测…",db=>new PlaybackInspectionWindow(db,Friendly){Owner=Window.GetWindow(this)}.ShowDialog(),"InspectPlaybackLines"),
                Act("线路黑名单…",db=>{
                var editor=new PlaybackLineWindow(db,order.SelectedItem is SourceProvider selected?selected.Id:null,Friendly){Owner=Window.GetWindow(this)};
                editor.ShowDialog();
                if(editor.Saved){Reload(db,(order.SelectedItem as SourceProvider)?.Id,false);status.Text=PlaybackLineBlocklist.Notice;}
            },"EditPlaybackLines")),
            Note("最低 1080p，简中或简繁优先，繁中候补。「线路检测」可查广告和字幕。网络受限到期复查，确认广告只屏蔽对应线路。"),
            Line(Act("只调整顺序，番薯优先",db=>{
                var changed=db.ApplyPreferredSourceOrder();
                Reload(db,"FSDM");
                status.Text=(changed?"已更新":"已是此顺序")+" · "+(sourcePoolActive?Store.AdaptedOrderLabel:Store.PreferredOrderLabel)+"。保留停用、单季顺序及固定来源。";
            },"PreferFsdm"),
                moveUp,moveDown,
                Act("启用 / 停用搜索",db=>{var p=Row;db.EnableSource(p.Id,!p.Enabled);Reload(db,p.Id);status.Text=Friendly(p.Name)+(p.Enabled?" 已停用搜索":" 已启用搜索");},"SourceToggle"),
                Act("用此源搜索",db=>{provider.SelectedValue=Row.Id;tabs.SelectedIndex=2;RefreshSearch(db);})),
            Line(Note("限定下载来源"),Act("仅番薯、稀饭",db=>ApplyDownloads(db,false),"OnlyPrimaryDownloads"),
                Act("仅番薯、稀饭和 AniCh",db=>ApplyDownloads(db,true),"PrimaryAndAniChDownloads"),
                Note("切换预设会关闭全源自动扩展。")),options);
        Page("Bangumi 名单",calendar);
        calendar.SelectedShow+=OpenSources;
        calendar.OnlineFollow+=async id=>{
            if(!busy&&shows.SelectedValue as string==id&&season.Text!="")await SearchOnline(true);
        };
        var detail=new Button{Name="RefreshPublicEpisodes",Content="联网更新所选分集",Padding=new Thickness(11,6,11,6)};
        var inspect=new Button{Name="CheckAllSources",Content="检测全部来源",Padding=detail.Padding,
            ToolTip="按本季顺序检测公开来源和已登录的 AniCh，列出搜索和分集结果。不更改绑定，不下载视频。"};
        inspect.Click+=async (_,_)=>await SearchOnline(inspectOnly:true);
        var subscription=new Button{Name="CheckAnimekoCatalog",Content="查所选订阅分集",Padding=detail.Padding,
            Visibility=Visibility.Collapsed,ToolTip="核对这一季已经更新到哪一集。仅记录准确匹配的集数，自动沿用有效期内的结果。"};
        ToolTipService.SetShowOnDisabled(subscription,true);
        void ShowSubscription(){
            var p=provider.SelectedItem as SourceProvider;
            subscription.Visibility=p is {IsAnimekoRule:true}?Visibility.Visible:Visibility.Collapsed;
            subscription.IsEnabled=!busy&&p is {Enabled:true,CanLookup:true};
            subscription.ToolTip=p is {CanLookup:false}?"该订阅暂未适配，无法查集。":
                p is {Enabled:false}?"请先在「来源顺序」中启用这个来源。":"只核对本季更新集数，已有近期记录时直接复用。";
        }
        string? subscriptionMessage=null;
        void ClearSubscription(){
            if(subscriptionMessage!=null&&status.Text==subscriptionMessage)status.Text="";
            subscriptionMessage=null;
        }
        provider.SelectionChanged+=(_,_)=>{ClearSubscription();ShowSubscription();};
        shows.SelectionChanged+=(_,_)=>ClearSubscription();
        season.TextChanged+=(_,_)=>ClearSubscription();
        ShowSubscription();
        subscription.Click+=async (_,_)=>{
            if(busy||updating||provider.SelectedItem is not SourceProvider {IsAnimekoRule:true,Enabled:true,CanLookup:true} p)return;
            using var cts=new CancellationTokenSource();
            var originalShow=shows.SelectedValue;
            var originalSeason=season.Text;
            void Report(string message){
                if(!Equals(originalShow,shows.SelectedValue)||season.Text!=originalSeason||provider.SelectedValue as string!=p.Id)return;
                status.Text=subscriptionMessage=message;
            }
            try{
                string show=ShowId;int n=Season;
                busy=true;searchToken=cts;cancel.Visibility=Visibility.Visible;subscription.IsEnabled=false;
                Report("正在核对 "+p.Name+" 已更新的正片…");
                var result=await Task.Run(async()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return await db.ProbeAnimekoAsync(show,n,p.Id,cts.Token).ConfigureAwait(false);
                },cts.Token);
                Report(p.Name+" · 订阅"+result.Status+(result.Episodes.Length>0?"\n集号 "+string.Join("、",result.Episodes.Take(80))+
                        (result.Episodes.Length>80?"…":""):"")+"。仅记录更新进度。");
            }catch(OperationCanceledException){Report("已取消订阅查集。");}
            catch(Exception error){Report("查集未完成。"+error.Message);}
            finally{busy=false;searchToken=null;cancel.Visibility=Visibility.Collapsed;ShowSubscription();}
        };
        lastCheck.Click+=(_,_)=>{
            if(inspection!=null&&inspection.Show==shows.SelectedValue as string&&
                int.TryParse(season.Text,out var n)&&n==inspection.Season)
                new SourceInspectionWindow(inspection){Owner=Window.GetWindow(this)}.ShowDialog();
        };
        detail.Click+=async (_,_)=>await ReadEpisodes();
        Page("搜索与核对",hits,
            Line(online,inspect,subscription,lastCheck,SourceUi.Search(keyword,"筛选已保存的番名"),Act("筛选",RefreshSearch)),
            Line(Act("选定作品",db=>Bind(db,true)),Act("解除选定",db=>Bind(db,false)),detail,Act("核对线路字幕…",db=>{
                var editor=PlaybackCaptionWindow.Create(db,ShowId,Season,(hits.SelectedItem as SourceCandidate)?.Source,Friendly);
                editor.Owner=Window.GetWindow(this);
                editor.ShowDialog();
                if(editor.Saved){RefreshSearch(db);status.Text=editor.Policy;}
            },"CheckPlaybackCaptions"),Act("线路与更新计划",db=>{
                if(!Hit.Bound)throw new InvalidOperationException("请先选定作品。");
                new ShelfScheduleWindow(Hit){Owner=Window.GetWindow(this)}.ShowDialog();RefreshSearch(db);
            },"SourceLinePlan")),
            SourceUi.More("本机联搜与快照导入",Line(Act("多源联搜",db=>{
                new SweepWindow(ShowId,Season){Owner=Window.GetWindow(this)}.ShowDialog();
                keyword.Clear();RefreshSearch(db);
            },"OpenSweep"),Act("导入此源搜索页",_=>{
                var p=ProviderId;var show=ShowId;var n=Season;
                ReadFile("选择当前源的搜索结果","搜索快照|*.html;*.htm;*.json",(db,s)=>$"已读取 {db.ImportSourcePage(p,show,n,s)} 条。");
            }),consent,Act("导入所选作品分集",_=>{
                var hit=Hit;var allowed=consent.IsChecked==true;consent.IsChecked=false;
                ReadFile("选择与所选标题一致的分集快照","本地快照|*.xml;*.rss;*.atom;*.html;*.htm",(db,s)=>{
                    var r=db.ImportSourceEpisodes(hit,s,allowed);
                    return r.Status=="ok"?$"{hit.Provider} · {r.Entries.Length} 集，首次观察 {r.Added} 集。转到按集追踪查看。":$"未启用本次分集：{r.Reason}";
                });
            }))));
        routes.SelectionMode=DataGridSelectionMode.Extended;
        var seven=new Button{Name="ReadSevenPublicLink",Content="核对七色公开直链…",Padding=new Thickness(11,6,11,6),
            ToolTip="仅检查所选七色分集的公开播放页，不执行脚本或读取视频。"};
        seven.Click+=async (_,_)=>await ReadSevenLink();
        var verify=new Button{Name="OpenSiteVerify",Content="站点验证窗口…",Padding=new Thickness(11,6,11,6),
            ToolTip="打开所选来源的站内页面，由你本人完成站点要求的验证；通过状态保存在本机配置目录。"};
        var play=new Button{Name="ResolvePlayPage",Content="解析所选集播放地址…",Padding=new Thickness(11,6,11,6),
            ToolTip="girigiri 按上游集号核对字幕线路和播放清单时长，优先简中。其他来源在内置浏览器核对播放页和媒体地址。解析不会保存正片或投稿。"};
        var preview=new Button{Name="PreviewEpisode",Content="站内播放",IsEnabled=false,Padding=new Thickness(11,6,11,6)};
        var save=new Button{Name="SaveEpisode",Content="仅下载正片…",IsEnabled=false,Padding=new Thickness(11,6,11,6)};
        var saveAs=new Button{Name="SaveEpisodeAs",Content="另存为…",IsEnabled=false,Padding=save.Padding,
            Visibility=MediaLibraryPaths.Enabled?Visibility.Visible:Visibility.Collapsed};
        if(MediaLibraryPaths.Enabled){save.Content="仅下载正片";save.ToolTip="按本地番名保存到设置中的下载目录。";}
        Uri? selectedPage=null;
        GiriPlayback? giri=null;
        var playDownload=new Button{Name="PlayDownload",Content="下载并出片所选集",Padding=new Thickness(11,6,11,6),IsEnabled=false,
            ToolTip="下载已解析的播放地址，核验后按快速版设置拼接素材，存入番集库，不投稿。"};
        void ClearMedia(){
            playRoute=null;playMedia=null;selectedPage=null;giri=null;
            preview.IsEnabled=save.IsEnabled=saveAs.IsEnabled=playDownload.IsEnabled=false;
        }
        routes.SelectionChanged+=(_,_)=>ClearMedia();
        preview.Click+=(_,_)=>{
            if(busy||selectedPage==null||routes.SelectedItem is not SourceRoute r)return;
            new SiteVerifyWindow(r.Provider,selectedPage){Owner=Window.GetWindow(this),Title=$"{r.Title} · {r.Line} · 第 {r.Episode} 话"}.ShowDialog();
        };
        save.Click+=async (_,_)=>await SaveEpisode(false);
        saveAs.Click+=async (_,_)=>await SaveEpisode(true);
        async Task SaveEpisode(bool choose){
            if(busy||playRoute is not {} r)return;
            var selection=giri;
            var m=playMedia;
            if((selection==null&&m==null)||selection is {CanSave:false})return;
            using var cts=new CancellationTokenSource(TimeSpan.FromHours(1));
            try{
                string folder="";
                if(choose||!MediaLibraryPaths.Enabled){
                    var picker=new OpenFolderDialog{Title="选择正片保存目录"};
                    if(picker.ShowDialog()!=true)return;
                    folder=picker.FolderName;
                }
                busy=true;searchToken=cts;cancel.Content="取消下载";cancel.Visibility=Visibility.Visible;
                var progress=new Progress<string>(s=>{if(searchToken==cts)status.Text=s;});
                var path=await Task.Run(async ()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return selection!=null?await db.SaveGiriEpisodeAsync(selection,folder,progress,cts.Token)
                        :await db.SavePlayAsync(r,m!,folder,progress,cts.Token);
                },cts.Token);
                status.Text=$"已保存 {r.Title} 第 {r.Episode} 话，未拼接或投稿：{path}";
            }catch(OperationCanceledException){status.Text="下载已取消或超时。";}
            catch(Exception ex){status.Text="保存未完成："+ex.Message;}
            finally{busy=false;searchToken=null;cancel.Visibility=Visibility.Collapsed;cancel.Content="取消搜索";}
        }
        verify.Click+=(_,_)=>{
            if(routes.SelectedItems.Count!=1||routes.SelectedItem is not SourceRoute route||!Store.SupportsPlayPage(route.Source)){
                status.Text="请只选中一条支持播放页的分集线路。";return;
            }
            new SiteVerifyWindow(route.Provider,Store.PlayOrigin(route))
                {Owner=Window.GetWindow(this)}.ShowDialog();
            status.Text="验证窗口已关闭。再次解析播放地址时将使用本机已保存的站点通行状态。";
        };
        play.Click+=async (_,_)=>{
            if(busy||updating)return;
            if(routes.SelectedItems.Count!=1||routes.SelectedItem is not SourceRoute route||
               (!Store.IsGiriEpisode(route)&&!Store.SupportsPlayPage(route.Source))){
                status.Text="请只选中一条可解析的分集线路。";return;
            }
            play.IsEnabled=false;ClearMedia();
            using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try{
                busy=true;
                if(Store.IsGiriEpisode(route)){
                    searchToken=cts;cancel.Content="取消解析";cancel.Visibility=Visibility.Visible;
                    status.Text=$"正在核对 {route.Title} 第 {route.Episode} 话的 girigiri 字幕线路和清单时长…";
                    var result=await Task.Run(async ()=>{
                        using var db=new Store(RuntimePaths.Database);
                        return await db.ResolveGiriPlaybackAsync(route,cts.Token,giriTransport?.Invoke());
                    },cts.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    if(!Equals(routes.SelectedItem,route)||routes.SelectedItems.Count!=1){
                        status.Text="所选分集已变化，请重新解析。";return;
                    }
                    giri=result;playRoute=route;
                    save.IsEnabled=saveAs.IsEnabled=result.CanSave;
                    status.Text=$"{route.Title} 第 {route.Episode} 话 · 上游第 {result.Target.SiteEpisode} 话 · {result.Target.Line} · {result.Language} · {result.Manifest.Host} · 清单时长 {result.Seconds:F3} 秒。"+
                        (result.CanSave?"可按本集保存正片。":"仅核对了播放清单。保存正片需来源和番剧均允许下载，并确认字幕版本。");
                    return;
                }
                status.Text=$"正在内置浏览器中读取 {route.Title} 第 {route.Episode} 话的作品页与播放位置…";
                var page=await Task.Run(async ()=>{using var db=new Store(RuntimePaths.Database);return await db.ResolvePlayPageAsync(route,cts.Token,(u,t)=>WebViewPlayResolver.ReadPageAsync(u,30,t));},cts.Token);
                if(!Equals(routes.SelectedItem,route)||routes.SelectedItems.Count!=1)return;
                var request=new PlayPageRequest(route.Source,route.Show,route.Season,route.Episode,page);
                selectedPage=page;preview.IsEnabled=Store.DirectCatalogMedia(request)==null;
                status.Text=$"正在核对 {route.Provider} 第 {route.Episode} 话的媒体地址…";
                var media=await WebViewPlayResolver.ResolveAsync(request,60,cts.Token);
                if(selectedPage!=page)return;
                playRoute=route;playMedia=media;
                using var current=new Store(RuntimePaths.Database);
                var granted=current.SourceDownloadAllowed(route.Source)&&
                    current.Shows().Any(s=>s.Id==route.Show&&s.Tracking&&s.Download);
                save.IsEnabled=saveAs.IsEnabled=playDownload.IsEnabled=granted;
                status.Text=$"已取得 {route.Title} 第 {route.Episode} 话播放地址 · {media.Url.Host}{Path.GetExtension(media.Url.AbsolutePath)}。"+
                    (granted?"可按本集下载，保存前核验画质。":"仅供核对。下载需要同时开启本番追踪、下载和该来源的下载权限。");
            }catch(OperationCanceledException){status.Text="解析已取消或超时。";}
            catch(Exception ex){status.Text="解析未完成："+ex.Message;}
            finally{
                busy=false;play.IsEnabled=true;
                if(searchToken==cts){searchToken=null;cancel.Visibility=Visibility.Collapsed;cancel.Content="取消搜索";}
            }
        };
        playDownload.Click+=async (_,_)=>{
            if(busy||playRoute==null||playMedia==null)return;
            var route=playRoute;var media=playMedia;
            playDownload.IsEnabled=false;
            using var cts=new CancellationTokenSource();
            try{
                busy=true;searchToken=cts;cancel.Visibility=Visibility.Visible;
                var progress=new Progress<string>(s=>{if(searchToken==cts)status.Text=s;});
                var path=await Task.Run(async ()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return await db.ReceivePlayAsync(route,media,progress,cts.Token);
                },cts.Token);
                status.Text=$"{route.Title} 第 {route.Episode} 话已出片，未投稿：{path}";
            }catch(OperationCanceledException){status.Text="下载已取消。";}
            catch(Exception ex){status.Text="下载未完成："+ex.Message;}
            finally{busy=false;searchToken=null;cancel.Visibility=Visibility.Collapsed;playDownload.IsEnabled=playMedia!=null;}
        };
        SourceUi.Primary(play);
        Page("按集追踪",routes,
            Note("选一集播放或下载。自动候选优先简中或简繁，繁中候补。接收前核对缺集、时长和画质。"),
            Line(play,preview,save,saveAs,playDownload),
            Line(Act("按季工作台…",db=>{new SeasonDeskWindow(ShowId,Season){Owner=Window.GetWindow(this)}.ShowDialog();RefreshSearch(db);},"OpenSeasonDesk"),
                Act("逐集选源…",db=>{
                    var id=ShowId;int n=Season;
                    int? focus=routes.SelectedItems.Count==1&&routes.SelectedItem is SourceRoute row&&row.Show==id&&row.Season==n?row.Episode:null;
                    new RouteReviewWindow(id,n,focus){Owner=Window.GetWindow(this)}.ShowDialog();RefreshSearch(db);
                },"OpenRouteReview"),
                Act("按优先顺序",db=>{db.PinSource(ShowId,Season,"");RefreshSearch(db);}),
                Act("只用上方来源",db=>{db.PinSource(ShowId,Season,ProviderId);RefreshSearch(db);}),verify),
            SourceUi.More("本机配对、离线投递与附件工具",Line(
                Act("预览本机 MP4",_=>{if(Pick("选择获准预览的本机样片",video) is {} f)new LocalPreviewWindow(f){Owner=Window.GetWindow(this)}.ShowDialog();}),
                Act("手动配对一集",_=>QueueSample()),seven,
                Act("AniCh 账号…",_=>new AniChWindow{Owner=Window.GetWindow(this)}.ShowDialog(),"AniChAccount")),
            Line(Act("按来源顺序准备一集",db=>{new AutoFeedWindow(ShowId,Season){Owner=Window.GetWindow(this)}.ShowDialog();RefreshSearch(db);},"AutoFeedOpen"),
            Act("按选集登记投递",db=>{
                var selected=routes.SelectedItems.Cast<SourceRoute>().ToArray();
                if(selected.Length==0)throw new InvalidOperationException("请先选中需要的集。");
                new RouteInboxWindow(selected){Owner=Window.GetWindow(this)}.ShowDialog();
            },"RouteInbox"),Act("查看 / 撤销计划",db=>{
                new ShelfScheduleWindow(null){Owner=Window.GetWindow(this)}.ShowDialog();RefreshSearch(db);
            },"SourceSchedules"),Act("附件镜像",_=>{
                if(routes.SelectedItems.Count!=1||routes.SelectedItem is not SourceRoute {Attachment:true} selected)
                    throw new InvalidOperationException("请选一集有附件记录的分集。仅观察不可传输。");
                new MirrorQueueWindow(selected){Owner=Window.GetWindow(this)}.ShowDialog();
            },"MirrorOpen"),Act("传输记录",_=>new MirrorQueueWindow(null){Owner=Window.GetWindow(this)}.ShowDialog(),"MirrorHistory"),
            Act("批量镜像",_=>new MirrorBatchWindow(ShowId,Season,routes.SelectedItems.Cast<SourceRoute>()
                .Select(x=>x.Episode).ToArray()){Owner=Window.GetWindow(this)}.ShowDialog(),"MirrorBatchOpen"),
            Note("Ctrl / Shift 多选"))));

        Page("我的追番",watch);
        header.Children.Insert(0,SourceNavigation());
        watch.SelectedShow+=OpenSources;
        // Only provider tools use the show/season selector. The calendar and
        // library have their own selection and must not inherit the first show.
        void ShowContext(){
            bool local=tabs.SelectedIndex is 1 or 4;
            context.Visibility=local||tabs.SelectedIndex==0&&!options.IsExpanded?Visibility.Collapsed:Visibility.Visible;
            policy.Visibility=tabs.SelectedIndex is 2 or 3?Visibility.Visible:Visibility.Collapsed;
            bottom.Visibility=local&&cancel.Visibility!=Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
        }
        folders.Click+=(_,_)=>bottom.Visibility=Visibility.Visible;
        tabs.SelectionChanged+=(_,e)=>{
            if(!ReferenceEquals(e.OriginalSource,tabs))return;
            ShowContext();
            if(tabs.SelectedIndex is 0 or 2 or 3&&!busy&&!updating)
                Run(ActivateSources);
        };
        tabs.SelectedIndex=tabs.Items.Count-1;ShowContext();
        shows.SelectionChanged+=(_,_)=>Run(db=>{PickSeason(db);RefreshSearch(db);});
        season.TextChanged+=(_,_)=>Run(RefreshSearch);
        hits.SelectionChanged+=(_,_)=>consent.IsChecked=false;

        void ActivateSources(Store db){
            if(!sourceReady)db.MigrateSourcePriority();
            ReloadShows(db,shows.SelectedValue as string);
            Reload(db,provider.SelectedValue as string,!sourceReady);
            sourceReady=true;
        }
    }
    void OpenSources(string id)=>Run(db=>{
        ReloadShows(db,id,true);
        keyword.Clear();
        if(tabs.SelectedIndex!=2)tabs.SelectedIndex=2;
        else RefreshSearch(db);
    });
    async Task SyncAnimekoUpstream(bool manual){
        if(busy||updating||!syncAnimeko.IsEnabled||!IsLoaded)return;
        syncAnimeko.IsEnabled=false;
        if(manual)status.Text="正在核对 Animeko 网页、JSON 和 RSS 目录…";
        try{
            var result=await AnimekoUpstreamSync.RunAsync(manual,CancellationToken.None);
            if(!IsLoaded||busy||updating||!manual&&result.State is "cached" or "busy")return;
            if(result.Ok&&sourceReady){
                using var db=new Store(RuntimePaths.Database);
                Reload(db,provider.SelectedValue as string,false);
            }
            if(manual||tabs.SelectedIndex==0)status.Text=result.Message;
        }catch(Exception){status.Text="Animeko 订阅未更新，保留原目录。";}
        finally{syncAnimeko.IsEnabled=true;}
    }
    async Task SyncAnimeFlowUpstream(bool manual){
        if(busy||updating||syncingUpstream||!IsLoaded)return;
        syncingUpstream=true;
        syncUpstream.IsEnabled=false;
        if(manual)status.Text="正在检查 AnimeFlow 上游索引及各来源的搜索规则…";
        try{
            var result=await AnimeFlowUpstreamSync.RunAsync(manual,CancellationToken.None);
            if(!IsLoaded||busy||updating||!manual&&result.State is "cached" or "busy")return;
            using var db=new Store(RuntimePaths.Database);
            if(result.Ok&&sourceReady)Reload(db,provider.SelectedValue as string,false);
            if(manual||tabs.SelectedIndex==0)status.Text=result.Ok&&sourceReady?
                AnimeFlowCoverage.Read(allSources).Summary+(result.Application is {State:not "synced"} app?
                    app.Message:$" 新增 {result.Added} 项。"+(sourcePoolActive?
                        "已按全源设置纳入新适配来源，保留各站的手动选择。":"启用情况及下载授权保持不变。")):result.Message;
        }catch(Exception ex){
            var error=ex.Message;
            try{using var db=new Store(RuntimePaths.Database);Reload(db,provider.SelectedValue as string);}
            catch(Exception cached){directoryNotice="缓存目录载入失败："+cached.Message;}
            status.Text="AnimeFlow 上游检查失败，保留上次来源目录。"+error+" "+directoryNotice;
        }
        finally{syncingUpstream=false;syncUpstream.IsEnabled=true;}
    }
    sealed record Choice(ShowRow Row,BangumiEntry? Entry){
        public string Id=>Row.Id;
        public string Label=>BangumiPanel.ShowLabel(Row,Entry);
    }
    void PickSeason(Store db){
        if(shows.SelectedItem is not Choice choice)return;
        var n=choice.Entry==null?1:db.LocalOrdinal(choice.Row,choice.Entry);
        bool prior=updating;
        updating=true;
        try{season.Text=n==0?"":n.ToString();}
        finally{updating=prior;}
    }
    void ReloadShows(Store db,string? selected,bool resetSeason=false){
        updating=true;
        try{
            var flags=db.LibraryFlags();
            var previous=shows.SelectedItem as Choice;
            var bindings=db.BangumiOwners().ToDictionary(x=>x.Value,x=>x.Key);
            var entries=db.BangumiEntries().ToDictionary(x=>x.Id);
            shows.ItemsSource=db.Shows().Where(x=>!Store.IsOfflineSample(x)&&!flags.GetValueOrDefault(x.Id).Removed)
                .Select(x=>new Choice(x,entries.GetValueOrDefault(bindings.GetValueOrDefault(x.Id)))).ToArray();
            if(selected!=null)shows.SelectedValue=selected;
            else if(shows.Items.Count>0)shows.SelectedIndex=0;
            if(resetSeason||!Equals(previous,shows.SelectedItem))PickSeason(db);
        }finally{updating=false;}
    }
    async Task ReadSevenLink(){
        if(busy||updating)return;
        if(routes.SelectedItems.Count!=1||routes.SelectedItem is not SourceRoute {Provider:"七色动漫",Attachment:false} route){
            status.Text="请选择一集首选来源为七色动漫、已联网更新分集的记录。";return;
        }
        var owner=Window.GetWindow(this);
        if(MessageBox.Show(owner,$"{route.Title} · 第 {route.Season} 季第 {route.Episode} 集 · {route.Line}\n确认已获准从七色动漫的作品详情与播放页查找公开 MP4 地址？\n只核对这一集，不保存地址、不请求视频。",
            "核对七色公开直链",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var cts=new CancellationTokenSource();
        try{
            busy=true;searchToken=cts;cancel.Visibility=Visibility.Visible;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=false;
            status.Text=$"正在核对七色动漫第 {route.Episode} 集的作品编号、线路与播放页…";
            var result=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.ResolveSevenDirectAsync(route,true,cts.Token);
            },cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(!IsLoaded||routes.SelectedItem is not SourceRoute current||current!=route)return;
            status.Text=$"七色线路 {result.Line} · 第 {result.Episode} 集 · 播放位置 {result.Slot}。仅发现地址，未验证视频内容。";
            var dialog=SevenAddressDialog(route.Title+" · "+status.Text,result.Mp4);
            dialog.Owner=owner;
            dialog.ShowDialog();
        }catch(OperationCanceledException){status.Text="已取消七色直链核对。";}
        catch(HttpRequestException){status.Text="七色页面连接失败，未重试。";}
        catch(Exception ex){status.Text="未取得七色直链："+ex.Message;}
        finally{
            busy=false;searchToken=null;cancel.Visibility=Visibility.Collapsed;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=true;
        }
    }
    internal static Window SevenAddressDialog(string summary,string address){
        var box=new TextBox{Name="SevenPublicLink",Text=address,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(2,8,2,8),Padding=new Thickness(6),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var close=new Button{Content="关闭",IsCancel=true,HorizontalAlignment=HorizontalAlignment.Right,
            Padding=new Thickness(12,5,12,5),Margin=new Thickness(2,4,2,0)};
        var note=new ScrollViewer{Content=Note(summary),MaxHeight=72,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(note,Dock.Top);DockPanel.SetDock(close,Dock.Bottom);
        var dialog=new Window{Title="七色动漫 · 公开地址",Width=570,Height=292,MinWidth=355,MinHeight=245,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new DockPanel{Margin=new Thickness(14),Children={note,close,box}}};
        SourceUi.Dialog(dialog);
        return dialog;
    }
    async Task ReadEpisodes(){
        if(busy||updating)return;
        using var cts=new CancellationTokenSource();
        try{
            var target=Hit;
            if(!target.Bound)throw new InvalidOperationException("请先选定此作品，再读取公开分集。");
            busy=true;searchToken=cts;cancel.Visibility=Visibility.Visible;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=false;
            status.Text="读取公开分集："+target.Provider;
            var report=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.RefreshOnlineEpisodesAsync(target,true,cts.Token);
            });
            using var fresh=new Store(RuntimePaths.Database);
            RefreshSearch(fresh);tabs.SelectedIndex=3;
            status.Text=$"{target.Provider} · {report.Entries.Length} 集，新增 {report.Added} 集。只观察分集，不代表已获得下载地址。";
        }catch(OperationCanceledException){status.Text="已取消分集查询。";}
        catch(Exception e){status.Text="未更新分集："+e.Message;}
        finally{
            busy=false;searchToken=null;cancel.Visibility=Visibility.Collapsed;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=true;
        }
    }
    sealed class VerifiedPage(Uri expected,string body):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            token.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get||request.RequestUri!=expected)throw new InvalidDataException("搜索地址已变化。");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){
                RequestMessage=request,Content=new StringContent(body,System.Text.Encoding.UTF8,request.Headers.Accept.First().MediaType!)
            });
        }
    }
    async Task SearchOnline(bool follow=false,bool inspectOnly=false){
        if(busy||updating)return;
        using var cts=new CancellationTokenSource();
        try{
            var show=ShowId;int n=Season;
            searchToken=cts;busy=true;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=false;
            cancel.Visibility=Visibility.Visible;
            var progress=new Progress<string>(s=>{if(searchToken==cts)status.Text=s;});
            if(inspectOnly){
                string network=SourceNetwork.Mode;
                var report=await Task.Run(async ()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return await db.InspectSourcesAsync(show,n,progress,cts.Token,includeSignedIn:true);
                },cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                status.Text=$"已核对 {report.Length} 个来源，其中 {report.Count(x=>x.Episodes>0)} 个读到分集。未改绑定或下载。";
                inspection=new(show,shows.Text,n,network,DateTimeOffset.Now,report);
                lastCheck.Visibility=Visibility.Visible;
                new SourceInspectionWindow(inspection){Owner=Window.GetWindow(this)}.ShowDialog();
                return;
            }
            var notes=new List<string>();
            var results=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                var found=await db.SearchOnlineAsync(show,n,progress,cts.Token);
                if(follow)foreach(var result in found.Where(x=>x.ExactLink!=""&&Store.SupportsPublicEpisodes(x.Name))){
                    cts.Token.ThrowIfCancellationRequested();
                    try{
                        var target=db.FollowExactResult(show,n,result);
                        var report=await db.RefreshOnlineEpisodesAsync(target,true,cts.Token);
                        notes.Add($"{target.Provider}：已观察 {report.Entries.Length} 集");
                    }catch(Exception ex)when(ex is not OperationCanceledException){notes.Add(Friendly(result.Name)+"："+ex.Message);}
                }
                return found;
            });
            using var fresh=new Store(RuntimePaths.Database);
            keyword.Clear();RefreshSearch(fresh);
            var best=results.FirstOrDefault(x=>x.ExactLink!="");
            if(best!=null&&hits.ItemsSource is SourceCandidate[] rows&&
               rows.FirstOrDefault(x=>x.Source==best.Source&&x.Link==best.ExactLink&&x.Verdict=="精确") is {} item){
                provider.SelectedValue=item.Source;hits.SelectedItem=item;hits.ScrollIntoView(item);
            }else hits.SelectedItem=null;
            status.Text=(hits.SelectedItem==null?"本次无唯一精确推荐。":$"优先推荐：{Friendly(best!.Name)}。")+
                string.Join("；",notes)+
                "未更新来源仍显示原记录。\n"+string.Join("　",results.Take(12).Select(x=>$"{Friendly(x.Name)}：{x.Status}"+(x.Count>0?$" {x.Count} 条":"")))+
                (results.Length>12?$" 等 {results.Length} 个来源":"");
        }catch(OperationCanceledException){status.Text="本次联搜已停止，已完成的来源保留。";}
        catch(Exception e){status.Text="联网检索未完成："+e.Message;}
        finally{
            searchToken=null;busy=false;cancel.Visibility=Visibility.Collapsed;
            tabs.IsEnabled=shows.IsEnabled=season.IsEnabled=provider.IsEnabled=true;
        }
    }
    void Reload(Store db,string? id,bool syncDirectory=true){
        updating=true;
        try{
            directoryNotice="";
            var sync=db.AnimeFlowSyncStatus();
            if(syncDirectory&&sync is {LastSuccessAt:not null} synced)
                directoryNotice=synced.Message;
            else if(syncDirectory)try{
                var cached=AnimeFlowUpstreamTracker.DisplaySources(Path.Combine(RuntimePaths.Data,"AnimeFlowUpstream"));
                if(cached.Length>0){
                    if(db.Control().Intent=="stopped"){
                        int added=db.RefreshAnimeFlowDirectory(cached);
                        directoryNotice=$"已登记来源目录 {cached.Length} 项，本次新增 {added} 项。";
                    }else directoryNotice="上游目录已缓存；停止队列后刷新可登记新增来源。";
                }
            }catch(Exception ex){directoryNotice="上游缓存目录未应用："+ex.Message;}
            var list=db.SourceProviders();
            allSources=list;
            sourcePoolActive=db.SourcePoolActive();
            poolCandidates=db.SourcePoolCandidates(list);
            var heldHosts=db.OnlineWatchHolds();
            var diagnoses=db.WatchHostStatuses().Where(h=>h.Held).ToArray();
            restricted=new();
            foreach(var p in list)
                if(Store.WatchCatalogHost(p) is {} host&&diagnoses.FirstOrDefault(h=>Store.WatchHostPaused([h.Host],host)) is {} site)
                    restricted[p.Id]=site;
            peers=db.PeerDirectory(list,heldHosts);
            allAdapted.Content=sourcePoolActive?"全源已开启 · 停止自动扩展":"启用全部适配来源（简中优先）";
            allAdapted.ToolTip=sourcePoolActive?"停止扩展只影响上游新来源，现有权限不变。下次可单独关闭任一来源。":
                "将启用全部已适配正片源的搜索和下载，优先番薯、稀饭、AniCh。可用订阅仅查集。以后自动纳入新适配来源，保留后续手动关闭的站点。";
            var coverage=AnimeFlowCoverage.Read(list);
            var summary=coverage.Summary+(sync.Application is {State:not "synced"} app?app.Message:"");
            var animeko=db.AnimekoSyncStatus();
            if(animeko.Total>0)summary+=$" Animeko 订阅 {animeko.Total} 个，{animeko.Ready} 个可查集。";
            if(syncDirectory&&coverage.Directory>0&&sync.Ok)directoryNotice=summary;
            ranks=list.Select((s,i)=>(s.Id,Rank:i+1)).ToDictionary(x=>x.Id,x=>x.Rank);
            blockedLines=PlaybackLineBlocklist.Read().GroupBy(x=>x.Source)
                .ToDictionary(g=>g.Key,g=>string.Join("、",g.Select(x=>x.Line)));
            pausedSourceFilter.Content=$"临时受限 {restricted.Count} 源";
            blockedLineFilter.Content=$"有屏蔽线路 {list.Count(x=>blockedLines.ContainsKey(x.Id))} 源";
            access=list.ToDictionary(p=>p.Id,p=>db.DownloadRestriction(p,heldHosts) is {Length:>0} why?
                restricted.GetValueOrDefault(p.Id)?.SummaryLabel??why:"可参与下载");
            var live=list.Where(p=>p.Enabled&&p.DownloadAllowed).Select(p=>p.Id switch{
                "FSDM"=>"番薯","AniCh"=>"AniCh",_ when p.Name=="xfdmnext"=>"稀饭",_=>Friendly(p.Name)
            }).ToArray();
            downloadScope.Text=sourcePoolActive?
                $"全源 · 可选 {access.Count(x=>x.Value=="可参与下载")} / 授权 {live.Length} · 仅查集 {list.Count(p=>!p.SupportsDownload&&p.Enabled&&p.CanLookup)}":live.Length switch{
                0=>"当前没有启用且授权的来源",
                <=3=>"全局授权顺序　"+string.Join(" → ",live),
                _=>$"已启用并授权 {live.Length} 个来源，前两项为 {live[0]}、{live[1]}"
            };
            downloadScope.ToolTip=summary+Environment.NewLine+string.Join(Environment.NewLine,live);
            provider.ItemsSource=list;
            var selected=list.FirstOrDefault(x=>x.Id==id)??list.FirstOrDefault();
            FilterOrder(selected?.Id);provider.SelectedValue=selected?.Id;
            if(shows.SelectedIndex<0&&shows.Items.Count>0)shows.SelectedIndex=0;
        }finally{updating=false;}
        RefreshSearch(db);
        if(directoryNotice!="")status.Text=directoryNotice+" 来源可见不代表下载已验证。";
    }
    void RefreshSearch(Store db){
        lastCheck.Visibility=inspection!=null&&inspection.Show==shows.SelectedValue as string&&
            int.TryParse(season.Text,out var selectedSeason)&&inspection.Season==selectedSeason?Visibility.Visible:Visibility.Collapsed;
        blockedNotice.Text=PlaybackLineBlocklist.Notice;
        var prior=hits.SelectedItem as SourceCandidate;
        hits.ItemsSource=null;routes.ItemsSource=null;policy.Text="";
        previews.Clear();
        if(tabs.SelectedIndex is 1 or 4)return;
        if(tabs.SelectedIndex==0){
            status.Text=$"{PlaybackLineBlocklist.Notice}。授权不代表实测下载成功。";
            return;
        }
        if(shows.SelectedIndex<0){status.Text="先在「我的追番」添加或选择番剧。";return;}
        if(season.Text==""){status.Text="季号待核对，请按所选作品填写季号后再搜索。";return;}
        var show=ShowId;int n=Season;
        var list=db.SourceCandidates(show,n,keyword.Text);
        hits.ItemsSource=list;
        if(prior!=null)hits.SelectedItem=list.FirstOrDefault(x=>x.Source==prior.Source&&x.Link==prior.Link);
        var preview=db.PreviewDownloads(show,n);
        previews=preview.ToDictionary(x=>x.Visible.Episode,x=>x.Status=="站点暂停待复核"&&restricted.TryGetValue(x.Visible.Source,out var site)
            ?x with{Status=site.SummaryLabel}:x);
        var choices=preview.Select(x=>x.Visible).ToArray();
        routes.ItemsSource=choices;
        var id=db.PinnedSource(show,n);
        var p=db.SourceProviders().SingleOrDefault(x=>x.Id==id);
        var first=db.SeasonProviders(show,n).FirstOrDefault(x=>x.Enabled);
        var label=Friendly(first?.Name??"暂无启用来源");
        policy.Text=(id==""?$"{db.RoutePolicy(show,n)} · 检索首选 {label}":$"固定来源 {Friendly(p?.Name??id)} · {access.GetValueOrDefault(id,"待核对")}")+
            $"    |    标题 {list.Length}    |    可选线路 {choices.Length} 集    |    有自动候选 {preview.Count(x=>x.Candidate!="")} 集";
        status.Text=db.Shows().Single(x=>x.Id==show).Tracking?"这里只显示所选番季的来源与分集。":"当前番剧未开启追踪，可在「我的追番」调整。";
    }
    void Bind(Store db,bool bind){
        var hit=Hit;
        if(bind&&MessageBox.Show(Window.GetWindow(this),$"将 {hit.Provider} 的「{hit.Title}」对应到 {shows.Text} 第 {Season} 季？\n{hit.Link}\n请核实同名、季度与年份。改选后需重新导入分集。","确认作品",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        db.BindSource(hit,bind);RefreshSearch(db);
        status.Text=bind?"已选定作品，可联网更新分集或导入快照。已关联 Bangumi 的精确匹配作品可核对线路字幕。":"已解除对应关系。";
    }
    async void QueueSample(){
        if(routes.SelectedItems.Count!=1||routes.SelectedItem is not SourceRoute row){status.Text="手动配对只允许选择一集。";return;}
        const string video="本地 MP4|*.mp4";
        try{
            if(Pick("选择本集的授权测试副本",video) is not {} file||Pick("选择授权尾段副本",video) is not {} tail)return;
            if(MessageBox.Show(Window.GetWindow(this),$"{row.Title} · S{row.Season} E{row.Episode} · {row.Provider}\n样片：{file}\n尾段：{tail}\n确认两份均为获准的本机测试副本，集号已核对？仅入离线处理队列，不投稿。","接收样片",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            busy=true;IsEnabled=false;status.Text="校验样片和当前缺集依据…";
            var job=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return db.QueueSourceSample(row,file,tail);});
            status.Text=$"离线接收任务 #{job}，请在主窗查看处理进度。";
        }catch(Exception ex){status.Text=ex.Message;}
        finally{busy=false;IsEnabled=true;}
    }
}




