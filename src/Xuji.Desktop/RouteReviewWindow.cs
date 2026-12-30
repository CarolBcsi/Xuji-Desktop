using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class RouteReviewWindow:Window {
    readonly string show,database=RuntimePaths.Database;
    readonly int season;
    readonly bool single;
    TabControl? episodeViews;
    readonly TextBlock headingTitle=new(){FontSize=17,FontWeight=FontWeights.SemiBold,
        VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly TextBlock why=Note("Why"),nextAction=Note("Next"),nothing=Note("NoChoices");
    string? initialStamp;
    // A freshly opened report is read-only. Once an editor opens, keep a
    // conservative invalidation until a successful reload proves no change.
    internal bool ProgressChanged {get;private set;}
    readonly TextBlock summary=Note("Summary"),status=Note("Status"),count=Note("Count"),detail=Note("Detail");
    readonly ComboBox group=new(){Name="RouteReviewGroup",Width=105,ItemsSource=new[]{
        "全部","回落","无来源","有附件","可投递","可镜像","待核对"},SelectedIndex=0};
    readonly TextBox episode=new(){Name="RouteReviewEpisode",Width=74,Padding=new Thickness(4,2,4,2),
        ToolTip="输入单集集号，留空查看全部"};
    readonly Button edition=Btn("Edition","字幕与版本…"),refresh=Btn("Refresh","刷新"),clear=Btn("Clear","清除筛选"),subscribe=Btn("Subscribe","分集订阅…"),order=Btn("Order","调整顺序…"),
        export=Btn("Export","导出全季摘要…"),close=Btn("Close","关闭");
    readonly DataGrid sources=Table("Sources",("顺序","Position",56),("来源","Name",146),("来源组","Family",102),
        ("状态","State",174),("健康记录","Health",220),("候选","Options",55),("附件","Attachments",55),
        ("启用","Enabled",55),("指定","Pinned",55),("暂停","Paused",55),("绑定","Bound",55),("来源编号","Id",154));
    readonly DataGrid rows=Table("Rows",("集","Episode",56),("检索首选","Provider",134),("线路","Line",120),
        ("取舍原因","Reason",225),("下一步","Next",205),("附件","Attachment",155),("缺集依据","Gap",110),
        ("接收来源","Origin",125),("此前","Before",118),("变化","Changed",55),("回落","Alternative",55),
        ("核对","Review",55),("投递","CanReceive",55),("镜像","CanMirror",55),("来源编号","Source",154));
    readonly DataGrid choices=Table("Choices",("顺位","Position",56),("来源","Provider",158),
        ("自动下载判断","Automatic",157),("检索首选","Winner",85),("线路 · 原集号","Line",140),
        ("检索依据","Reason",224),("本机接收","Access",156),("镜像","Mirror",55),("来源编号","Source",154));
    int? focus;
    RouteReview? report;
    CancellationTokenSource? pending,explaining;
    bool closed;

    static TextBlock Note(string key)=>new(){Name="RouteReview"+key,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,0,4)};
    static Button Btn(string key,string label)=>new(){Name="RouteReview"+key,Content=label,
        Margin=new Thickness(0,3,8,3),Padding=new Thickness(10,4,10,4)};
    sealed class YesNo:IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is bool flag?(flag?"是":"否"):value is string name&&parameter is "Provider" or "Name" or "Before"?
                SourceWorkspace.Friendly(name):value;
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    static DataGrid Table(string key,params (string Header,string Field,int Width)[] columns){
        var table=new DataGrid{Name="RouteReview"+key,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
            CanUserReorderColumns=false,CanUserSortColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
            SelectionMode=DataGridSelectionMode.Single,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,4,5,4)));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        var format=new YesNo();
        foreach(var (header,field,width) in columns)
            table.Columns.Add(new DataGridTextColumn{Header=header,Width=width,ElementStyle=style,
                Binding=new Binding(field){Mode=BindingMode.OneWay,Converter=format,ConverterParameter=field}});
        table.FrozenColumnCount=1;
        return table;
    }

    public RouteReviewWindow(string show,int season):this(show,season,null){}
    public RouteReviewWindow(string show,int season,int? focusEpisode){
        if(focusEpisode is <1 or >99999)throw new ArgumentOutOfRangeException(nameof(focusEpisode));
        focus=focusEpisode;single=focusEpisode!=null;
        this.show=show;this.season=season;
        Title=(single?"查看选源":"来源与分集取舍")+$" · 第 {season} 季";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(1180,SystemParameters.WorkArea.Width);Height=Math.Min(850,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(795,Width);MinHeight=Math.Min(600,Height);
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{summary,status,count,detail,group,episode,refresh,clear,subscribe,edition,order,export,close,sources,rows,choices,why,nextAction,nothing})
            RegisterName(e.Name,e);
        if(single)SourceUi.Dialog(this);
        var root=new DockPanel();
        Content=new Border{Background=Background,Padding=new Thickness(14,8,14,8),Child=root};
        void Put(UIElement item,Dock edge=Dock.Top){DockPanel.SetDock(item,edge);root.Children.Add(item);}
        var heading=new DockPanel();
        var actions=new WrapPanel{Children={refresh,subscribe,edition,order,export,close}};
        DockPanel.SetDock(actions,Dock.Right);heading.Children.Add(actions);
        headingTitle.Text=single?$"第 {season} 季 · 选源":"全季来源与分集取舍";
        heading.Children.Add(headingTitle);
        Put(heading);
        var filters=new WrapPanel();
        foreach(var e in new FrameworkElement[]{new TextBlock{Text="分集"},group,new TextBlock{Text="集号"},episode,clear,count}){
            e.VerticalAlignment=VerticalAlignment.Center;e.Margin=new Thickness(0,4,8,4);filters.Children.Add(e);
        }
        if(single){
            export.ToolTip="CSV 导出不含片名、线路、路径及账号。";
            status.Foreground=MediaSurface.Muted;
            Put(status,Dock.Bottom);
            root.Children.Add(EpisodePages(filters,focusEpisode!.Value));
        }else{
            Put(new ScrollViewer{Content=summary,MaxHeight=82,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Put(new TextBlock{Text="仅核对本机目录，不访问站点、不下载或投稿。播放不代表可下载或投稿。CSV 导出不含片名、线路、路径及账号。",
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)},Dock.Bottom);
            Put(status,Dock.Bottom);
            var body=new Grid();
            void Section(FrameworkElement control,int weight=0){
                Grid.SetRow(control,body.RowDefinitions.Count);
                body.RowDefinitions.Add(new(){Height=weight==0?GridLength.Auto:new GridLength(weight,GridUnitType.Star)});
                body.Children.Add(control);
            }
            Section(sources,2);Section(filters);Section(rows,3);
            detail.MaxHeight=65;detail.TextTrimming=TextTrimming.CharacterEllipsis;
            Section(detail);Section(choices,2);root.Children.Add(body);
        }
        group.SelectionChanged+=(_,_)=>FilterRows();
        episode.TextChanged+=(_,_)=>FilterRows();
        clear.Click+=(_,_)=>{episode.Clear();group.SelectedIndex=0;FilterRows();};
        rows.SelectionChanged+=(_,_)=>Explain();
        refresh.Click+=(_,_)=>Run(RefreshReport);
        subscribe.Click+=(_,_)=>Run(async token=>{
            ProgressChanged=true;
            new EpisodeSubscriptionWindow(show,season){Owner=this}.ShowDialog();
            await RefreshReport(token);
        });
        edition.Click+=(_,_)=>Run(async token=>{
            ProgressChanged=true;
            new EditionWindow(show,season){Owner=this}.ShowDialog();
            await RefreshReport(token);
        });
        order.Click+=(_,_)=>Run(ChangeOrder);
        export.Click+=(_,_)=>Run(ExportReport);
        close.IsCancel=true;close.Click+=(_,_)=>Close();
        Closed+=(_,_)=>{closed=true;pending?.Cancel();explaining?.Cancel();};
        Buttons();Loaded+=(_,_)=>Run(RefreshReport);
    }

    TabControl EpisodePages(WrapPanel filters,int requested){
        var pages=episodeViews=new TabControl{Name="RouteReviewPages",Margin=new Thickness(0,8,0,0)};
        RegisterName(pages.Name,pages);
        void Page(string title,FrameworkElement header,FrameworkElement body){
            var view=new DockPanel{Margin=new Thickness(6,4,6,6)};
            DockPanel.SetDock(header,Dock.Top);
            view.Children.Add(header);view.Children.Add(body);
            pages.Items.Add(new TabItem{Header=title,Content=view});
        }
        detail.FontWeight=FontWeights.SemiBold;detail.FontSize=15;detail.Foreground=MediaSurface.Primary;
        nextAction.Foreground=MediaSurface.Ink;why.Foreground=MediaSurface.Muted;
        nothing.MaxWidth=490;nothing.TextWrapping=TextWrapping.Wrap;
        var more=new CheckBox{Name="RouteReviewMoreFields",Content="更多列",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0),
            ToolTip="显示检索依据、本机接收、镜像及来源编号。"};
        RegisterName(more.Name,more);
        void Columns(){
            bool expanded=more.IsChecked==true;
            for(int i=5;i<choices.Columns.Count;i++)choices.Columns[i].Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            choices.Columns[2].Width=new DataGridLength(expanded?260:Math.Max(222,choices.ActualWidth-462));
        }
        more.Checked+=(_,_)=>Columns();more.Unchecked+=(_,_)=>Columns();
        choices.SizeChanged+=(_,e)=>{if(e.WidthChanged)Columns();};
        Columns();
        var top=new DockPanel();
        DockPanel.SetDock(more,Dock.Right);top.Children.Add(more);top.Children.Add(detail);
        var brief=MediaSurface.Card(new StackPanel{Children={top,why,nextAction}},10);
        brief.Margin=new Thickness(0,0,0,8);
        Page("本集选源",brief,MediaSurface.DataView(choices,nothing));
        var inspect=Btn("Inspect","查看本集选源");
        inspect.IsEnabled=false;
        RegisterName(inspect.Name,inspect);
        filters.Children.Add(inspect);
        inspect.Click+=(_,_)=>{if(rows.SelectedItem is RouteEpisode)pages.SelectedIndex=0;};
        rows.SelectionChanged+=(_,_)=>inspect.IsEnabled=rows.SelectedItem is RouteEpisode;
        rows.MouseDoubleClick+=(_,e)=>{
            if(e.ChangedButton!=System.Windows.Input.MouseButton.Left||e.OriginalSource is not DependencyObject origin||
               ItemsControl.ContainerFromElement(rows,origin) is not DataGridRow{Item:RouteEpisode row})return;
            e.Handled=true;rows.SelectedItem=row;pages.SelectedIndex=0;
        };
        Page("全季分集",filters,rows);
        Page("来源与健康",MediaSurface.Notice(summary,116),sources);
        bool initialFilter=true;
        pages.SelectionChanged+=(_,e)=>{
            // Remove only the entry-point filter on the first deliberate visit
            // to the season list. Do not override any subsequent user filters.
            if(!ReferenceEquals(e.OriginalSource,pages)||report==null)return;
            if(pages.SelectedIndex==0&&rows.SelectedItem is RouteEpisode&&choices.ItemsSource==null&&explaining==null)Explain();
            if(pages.SelectedIndex!=1||!initialFilter)return;
            initialFilter=false;
            if(group.SelectedIndex!=0||episode.Text!=requested.ToString(CultureInfo.InvariantCulture))return;
            episode.Clear();
            if(rows.Items.Cast<RouteEpisode>().FirstOrDefault(x=>x.Episode==requested) is {} exact){
                rows.SelectedItem=exact;rows.ScrollIntoView(exact);
            }
        };
        return pages;
    }

    void Buttons(){
        // The dialog exists before Loaded starts the initial database read.
        refresh.IsEnabled=IsLoaded&&!closed&&pending==null;
        group.IsEnabled=episode.IsEnabled=clear.IsEnabled=rows.IsEnabled=pending==null&&report!=null;
        export.IsEnabled=rows.IsEnabled&&report is {Rows.Length:>0};
        edition.IsEnabled=subscribe.IsEnabled=rows.IsEnabled;
        order.IsEnabled=rows.IsEnabled&&report?.Intent=="stopped";
        order.ToolTip="仅在队列停止后调整顺序";
    }
    async void Run(Func<CancellationToken,Task> work){
        if(closed||pending!=null)return;
        using var gate=MediaWorkScope.Link();pending=gate;Buttons();
        try{await work(gate.Token);}
        catch(OperationCanceledException){if(!closed)status.Text="已取消本次核对。";}
        catch(Exception){if(!closed)status.Text="操作未完成。请检查本机资料库；导出请选用新的本地文件名，然后刷新重试。";}
        finally{pending=null;if(!closed)Buttons();}
    }
    Task<RouteReview> Read(CancellationToken token)=>Task.Run(()=>{
        using var db=new Store(database);
        return db.ReadRouteReview(show,season,token);
    },token);
    static string Time(DateTimeOffset? value)=>value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"未记录";
    static string Permission(bool enabled)=>enabled?"允许":"未允许";
    async Task RefreshReport(CancellationToken token){
        var requested=(rows.SelectedItem as RouteEpisode)?.Episode??focus;
        if(single&&requested==null&&int.TryParse(episode.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int typed)&&
           typed is >0 and <=99999)requested=typed;
        if(focus is {} target)episode.Text=target.ToString(CultureInfo.InvariantCulture);
        report=null;summary.Text=count.Text="";sources.ItemsSource=rows.ItemsSource=null;
        Explain();status.Text="正在核对本机来源、目录时效及全季分集…";
        var data=await Read(token);
        token.ThrowIfCancellationRequested();
        initialStamp??=data.Stamp;
        ProgressChanged=initialStamp!=data.Stamp;
        report=data;sources.ItemsSource=data.Sources;
        if(single){
            headingTitle.Text=$"{data.Title} · 第 {data.Season} 季";
            headingTitle.ToolTip=headingTitle.Text;
            Title=headingTitle.Text+" · 查看选源";
        }
        string pin=string.IsNullOrEmpty(data.Pin)?"按顺序选择":("指定："+(data.Sources.FirstOrDefault(x=>x.Id==data.Pin)?.Name??data.Pin));
        summary.Text=$"{data.Title} · 第 {data.Season} 季　{(data.Intent=="stopped"?"已停止":"离线运行（调整顺序需停机）")} · 代次 {data.Generation}　"+
            $"全部来源 {data.Sources.Length} 个 · {data.Policy} · {pin} · {data.EditionLabel}\n"+
            $"目录：{data.Catalog}　可信时间：{Time(data.Trusted)}　到期：{Time(data.Expires)}{(data.Expires<=DateTimeOffset.UtcNow?"（已过期）":"")}\n"+
            $"授权记录：追踪 {Permission(data.Tracking)}　下载 {Permission(data.Download)}　投稿 {Permission(data.Upload)}　"+
            $"回落 {data.Rows.Count(x=>x.Alternative)} 集 · 待核对 {data.Rows.Count(x=>x.Review)} 集";
        FilterRows();
        focus=null;
        if(requested is {} number){
            var exact=rows.Items.Cast<RouteEpisode>().FirstOrDefault(row=>row.Episode==number);
            if(exact!=null){rows.SelectedItem=exact;if(rows.IsVisible)rows.ScrollIntoView(exact);}
            else MissingEpisode(number);
        }
    }
    void MissingEpisode(int number){
        status.Text=$"当前筛选没有第 {number} 集。请清除筛选或在「搜索与核对」更新本季分集。";
        if(!single)return;
        bool filtered=report?.Rows.Any(x=>x.Episode==number)==true;
        detail.Text=$"第 {number} 集 · "+(filtered?"不在当前筛选范围":"本机目录暂未收录");
        why.Text=filtered?"当前分集筛选隐藏了这一集。":"还没有可核对的线路记录。";
        nextAction.Text=filtered?"下一步　到「全季分集」清除筛选。":"下一步　到「搜索与核对」更新这部作品的分集，再回来刷新。";
        nothing.Text="未切换到其他集。可在「全季分集」查看已收录的集数。";
        status.Text=$"第 {number} 集暂无可见记录。本页不会自动查站、下载或投稿。";
    }
    void FilterRows(){
        if(report is not {} current)return;
        rows.UnselectAll();rows.ItemsSource=null;count.Text="";
        int? number=null;
        if(episode.Text.Trim() is {Length:>0} s){
            if(!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var value)||value is <1 or >99999){
                status.Text="集号应为 1 至 99999 的整数，留空显示全部。";return;
            }
            number=value;
        }
        var list=current.Filter(group.SelectedItem as string??"全部",number);
        rows.ItemsSource=list;count.Text=$"显示 {list.Length} / {current.Rows.Length} 集";
        status.Text=list.Length==0?"没有匹配的分集。请清除筛选或核对本机目录。":
            single?"仅查看本机记录，不会启动下载或投稿。可在「全季分集」双击其他集切换。":
            "选择一集查看各来源的线路、接收条件和未选原因。";
        if(single&&number is {} target){
            if(list is [var exact]&&exact.Episode==target)rows.SelectedItem=exact;
            else if(list.Length==0)MissingEpisode(target);
        }
    }
    async void Explain(){
        explaining?.Cancel();explaining=null;
        choices.ItemsSource=null;detail.Text=single?"请先在「全季分集」选择一集":"选择分集，查看检索首选、自动下载候选和未选原因";detail.ToolTip=null;
        why.Text=nextAction.Text=nothing.Text="";
        if(closed||episodeViews is {SelectedIndex:>0}||report is not {} current||rows.SelectedItem is not RouteEpisode item)return;
        using var gate=MediaWorkScope.Link();explaining=gate;
        var token=gate.Token;
        detail.Text=$"第 {item.Episode} 集 · 正在核对备选线路…";
        try{
            await Task.Delay(70,token);
            var data=await Task.Run(()=>{
                using var db=new Store(database);
                return db.ExplainEpisodeSources(current,item.Episode,token);
            },token);
            token.ThrowIfCancellationRequested();
            // Keep the saved position visible while bringing relevant sources
            // above unrelated catalogues, including on smaller screens.
            var linked=current.Sources.Where(s=>s.Pinned||s.Bound).Select(s=>s.Id).ToHashSet();
            choices.ItemsSource=data.Choices.OrderBy(c=>c.Source==data.PreferredSource?0:
                c.Winner||c.Source==current.Pin?1:linked.Contains(c.Source)?2:3).ToArray();
            if(choices.Items.Count>0)choices.ScrollIntoView(choices.Items[0]);
            var pick=data.WaitingSimplified?"等待简中":data.Candidate==""?"暂无自动候选":"自动候选 "+SourceWorkspace.Friendly(data.Candidate);
            var retry=data.RetryAt is {} due?$" · 最早重试 {due.ToLocalTime():MM-dd HH:mm}":"";
            detail.Text=$"第 {item.Episode} 集 · {pick} · 初筛符合 {data.Eligible} 个来源{retry}";
            if(single){
                var first=data.Choices.FirstOrDefault(c=>c.Winner);
                var reason=data.Reason;
                const string restricted="检索首选受限 · ";
                if(first!=null&&reason.StartsWith(restricted,StringComparison.Ordinal))reason=reason[restricted.Length..];
                if(reason=="仅搜索")reason="只参与搜索，未授权自动下载";
                why.Text=(first==null?"选择依据　":"检索首选　"+SourceWorkspace.Friendly(first.Provider)+"　·　")+reason;
                nextAction.Text="下一步　"+data.Next;
                if(data.Choices.Length==0)nothing.Text="未找到可核对的来源。请在「搜索与核对」更新本季目录，再回来刷新。";
            }else detail.Text+=$"\n{data.Reason} · {data.Next}";
            detail.ToolTip=detail.Text;
        }catch(OperationCanceledException){}
        catch(Exception){if(!token.IsCancellationRequested)detail.Text="无法核对本集线路，资料可能已更新。请刷新后重选。";}
        finally{if(explaining==gate)explaining=null;}
    }
    async Task ChangeOrder(CancellationToken token){
        if(report is not {Intent:"stopped"} current)return;
        var latest=await Read(token);
        token.ThrowIfCancellationRequested();
        if(latest.Intent!="stopped"||latest.Generation!=current.Generation||latest.Stamp!=current.Stamp){
            await RefreshReport(token);status.Text="队列状态或目录已变化，已刷新。请重新核对后再调整顺序。";return;
        }
        ProgressChanged=true;
        new RouteOrderWindow(latest){Owner=this}.ShowDialog();
        token.ThrowIfCancellationRequested();
        await RefreshReport(token);
    }
    async Task ExportReport(CancellationToken token){
        if(report is not {} current)return;
        var picker=new SaveFileDialog{Title="导出全季来源摘要（不受筛选影响，请选新文件）",Filter="CSV 文件|*.csv",
            FileName=$"来源摘要-S{season}-{DateTime.Now:yyyyMMdd-HHmmss}.csv",AddToRecent=false,DereferenceLinks=false};
        if(picker.ShowDialog(this)!=true)return;
        var path=picker.FileName;
        status.Text="正在核对全季摘要…";
        var latest=await Read(token);
        token.ThrowIfCancellationRequested();
        if(latest.Stamp!=current.Stamp||latest.Generation!=current.Generation||latest.Intent!=current.Intent){
            await RefreshReport(token);status.Text="资料已变化，未导出。请核对刷新后的全季摘要。";return;
        }
        await Task.Run(()=>Store.ExportRouteReview(path,latest),token);
        if(!closed)status.Text="已导出全季来源摘要（不受当前筛选影响）。";
    }
}
