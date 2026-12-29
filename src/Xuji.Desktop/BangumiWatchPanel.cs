using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class BangumiWatchPanel:UserControl {
    public event Action<string>? SelectedShow;
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly TextBlock network=new(){Name="WatchNetworkStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,0,5,0)};
    readonly TextBlock count=new(){Name="WatchCounts",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,3,5,5)};
    readonly Button run=new(){Content="启动自动查集",Name="WatchRun"};
    readonly Button progress=new(){Name="WatchProgress",Content="本番进度",IsEnabled=false,
        Margin=new Thickness(3),Padding=new Thickness(9,4,9,4)};
    readonly Button cover=new(){Name="WatchCover",Content="封面…",Margin=new Thickness(4),
        Padding=new Thickness(8,4,8,4),ToolTip="查看或下载所选 Bangumi 条目的封面。新合集使用 Bangumi 封面，视频封面从成片抽帧。"};
    (CancellationTokenSource Stop,BangumiWatchRow Item,string Message)? coverRequest;
    readonly Button receive=new(){Content="允许自动下载已授权附件",Name="WatchReceive",Margin=new Thickness(4)};
    readonly TextBlock downloads=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5)};
    readonly DownloadReadinessBar readiness;
    CancellationTokenSource? accepting;
    readonly ComboBox holds=new(){Name="WatchHeldHosts",Width=178};
    Dictionary<string,string> hostLabels=new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string,long> heldSince=new();
    Dictionary<string,WatchHostStatus> holdReasons=new();
    readonly TextBlock holdReason=new(){Name="WatchHoldReason",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,0,5,0),
        VerticalAlignment=VerticalAlignment.Center};
    readonly WrapPanel pausedHosts=new();
    readonly Button checkCatalogs=new(){Name="WatchReviewCatalogs",Margin=new Thickness(3),
        Content="复核到期站点",ToolTip="换网后可以点这里。只读取已到期且已授权的站点目录，确认可用才恢复。不会更改广告线路名单。"};
    readonly TextBlock currentCatalogs=new(){Name="WatchHeldCatalogCount",VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(5,0,7,0),Foreground=SourceUi.Secondary};
    CancellationTokenSource? checkingCatalogs;
    readonly TextBox query=new(){Name="WatchFilter",Width=204,Padding=new Thickness(5),MaxLength=200,
        ToolTip="搜索中文名、原名、别名或 Bangumi ID，支持 #编号。"};
    readonly ComboBox scope=new(){Name="WatchScope",Width=135,VerticalAlignment=VerticalAlignment.Center,
        ItemsSource=new[]{"全部作品","追踪中","只开追踪","已开下载","已开投稿","待关联 Bangumi","追踪且未开投稿","审核或迁移限制","未追踪","整部分 P"},
        SelectedIndex=0,ToolTip="按当前生效的开关筛选。已开下载仍需核对关联、来源和画质。待关联包括手填作品。"};
    readonly TextBlock selectedCount=new(){Name="WatchSelection",Foreground=SourceUi.Accent,
        FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,8,0)};
    readonly Button splitList=new(){Name="WatchSeriesSplit",Content="分 P 名单…",Margin=new(3),Padding=new(9,4,9,4),
        ToolTip="管理当前投稿账号的整部分 P 名单，设置时长、浮动和片尾。可先选择一部作品。"};
    bool changingSeries;
    readonly DataGrid table=new(){Name="WatchLibrary",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,RowHeight=34,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended};
    CancellationTokenSource? cycle;
    WeakReference<Window>? watchOwner;
    Row[] rows=[];
    sealed record Row(BangumiWatchRow Item,string Result,string Due,WatchCount? Stats,string SearchTerms,string Name){
        public string ResultHelp {get;init;}="";
        public long Uid {get;init;}
        public long Collection {get;init;}
        public SeriesSplitSetting? Setting {get;init;}
        public bool Conflict {get;init;}
        public string SplitLabel=>!Upload?"关闭":Uid<=0||Conflict?"待核":Setting==null?"普通":"分 P";
        public string ModeButton=>SystemParameters.HighContrast?SplitLabel+" ▾":SplitLabel;
        public string SplitDetail {get;init;}="请先登录投稿账号并同步目录";
        public string Day=>Item.Weekday is >0 and <=7?"周"+"一二三四五六日"[Item.Weekday-1]:"—";
        public string Subject=>Item.Subject==0?"待关联":Item.Subject.ToString();
        public bool Track=>Item.Tracking;
        public bool Download=>Item.Tracking&&Item.Download;
        public bool Upload=>Download&&Item.Upload;
        public bool CanTrack=>Track||Item.Status!="审核暂停";
        public bool CanDownload=>Download||Track&&Item.Status!="审核暂停";
        public bool CanUpload=>Upload||Download&&Item.Status is not ("旧上传排除" or "审核暂停");
        public bool Matches(int mode)=>mode switch{
            1=>Track,2=>Track&&!Download,3=>Download,4=>Upload,5=>Item.Subject==0,
            6=>Track&&!Upload,7=>Item.Status is "旧上传排除" or "审核暂停" or "部分分集审核暂停",
            8=>!Track,9=>SplitLabel=="分 P",_=>true
        };
        public bool CanChange(string key,bool value)=>key switch{
            "tracking"=>CanTrack&&Track!=value,
            "download"=>CanDownload&&Download!=value,
            "upload"=>CanUpload&&Upload!=value,
            _=>false
        };
        public string Coverage=>Stats?.UpdatedThrough==null&&Stats?.TotalEpisodes==null?
            Item.Subject==0?"待关联":Track?"待查集":"未追踪":
            $"{Stats!.UpdatedThrough?.ToString()??"待查"} / {(Stats.TotalEstimated?"约 ":"")}{Stats.TotalEpisodes?.ToString()??"未公布"}";
        public string CoverageHelp=>!Track?"未追踪":Item.Subject==0?"待关联 Bangumi":
            $"已到排期 {Stats?.AiredLatest?.ToString()??"待查"} · 来源已见 {Stats?.SourceLatest?.ToString()??"待查"}"+
            "\n以上为最高集号，不代表每集都有。选中此番后点「本番进度」逐集查看。";
        public string Seen=>Stats is not {Episodes:>0}?"—":$"{Stats.Episodes} / {Stats.Latest}";
        public string Gaps=>Stats is {Gaps:>0}?Stats.Gaps.ToString():"—";
        public string Progress=>Stats==null||Stats.Attachments+Stats.Received+Stats.Rendered==0?"—":$"{Stats.Attachments} / {Stats.Received} / {Stats.Rendered}";
    }
    public BangumiWatchPanel():this(null,null){}
    internal BangumiWatchPanel(CreatorWorkspace? studio,Func<string,bool>? confirm){
        attachedStudio=studio;
        confirmPostingMode=confirm;
        var root=new DockPanel{Background=SourceUi.Canvas};Content=root;
        var header=new StackPanel();
        var operations=new WrapPanel();
        var filters=new WrapPanel();
        var extras=new WrapPanel();
        var switches=new WrapPanel();
        static TextBlock Tip(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Foreground=SourceUi.Secondary,
            FontSize=13,Margin=new(4,2,4,3),VerticalAlignment=VerticalAlignment.Center};
        readiness=new(()=>(AutomaticTail.Available(),accepting!=null,cycle!=null),()=>DownloadsRunning);
        count.Foreground=SourceUi.Secondary;count.FontSize=13;count.VerticalAlignment=VerticalAlignment.Center;
        SourceUi.AccentText(selectedCount);
        header.Children.Add(SourceUi.Heading("\uE8F1","我的追番",count));
        count.ToolTip="统计全库开关。只想暂停请关闭下载。关闭追踪会关闭投稿，并清理已核实的自动下载素材。";
        header.Children.Add(filters);
        header.Children.Add(operations);
        var inspections=new Button{Name="WatchInspections",Content="广告与字幕检查…",ToolTip=PlaybackInspectionWindow.Guide,
            Padding=new Thickness(9,4,9,4),Margin=new(3,1,3,1)};
        inspections.Click+=(_,_)=>PlaybackInspectionWindow.ShowLatest(Window.GetWindow(this));
        DockPanel.SetDock(inspections,Dock.Right);
        header.Children.Add(new DockPanel{Children={inspections,
            Tip("投稿列可选普通或分 P，每集一稿。选源优先简中或简繁，繁中候补。")}});
        filters.Children.Add(SourceUi.Search(query,"番名或 Bangumi ID"));
        System.Windows.Automation.AutomationProperties.SetName(scope,"筛选追踪、下载、投稿和关联状态");
        filters.Children.Add(scope);scope.Margin=new Thickness(0,0,5,0);
        filters.Children.Add(splitList);
        splitList.Click+=(_,_)=>Run(db=>{
            var selected=table.SelectedItems.Count==1?(table.SelectedItem as Row)?.Item.Show:null;
            var pane=WatchStudio()??throw new InvalidOperationException("请先在主窗进入投稿工作台，登录并同步全部目录，再打开分 P 名单。");
            new SeriesSplitWindow(pane,selected){Owner=Window.GetWindow(this)}.ShowDialog();
            Refresh(db);
        });
        var subjects=new Button{Name="WatchSubjectSearch",Content="备选追踪…",Margin=new Thickness(4),Padding=new Thickness(8,4,8,4),
            ToolTip="按番名、编号或 Bangumi 网址添加任意产地的作品。选中未关联的本地番剧后可直接关联。"};
        var japan=new Button{Name="WatchJapanSeason",Content="日本当季…",Margin=new Thickness(4),Padding=new Thickness(8,4,8,4)};
        filters.Children.Add(japan);
        japan.Click+=(_,_)=>Run(db=>{
            var dialog=new JapanSeasonWindow{Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            UpdateCreatorAudit();
            scope.SelectedIndex=0;query.Clear();Refresh(db);table.UnselectAll();
            table.SelectedItem=rows.FirstOrDefault(x=>x.Item.Show==dialog.SavedShow&&x.Item.Subject==dialog.SavedId);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=dialog.Result;
        });
        SourceUi.Primary(subjects);filters.Children.Add(subjects);
        extras.Children.Add(cover);
        cover.Click+=async (_,_)=>await ShowSelectedCover(BangumiCover.DownloadAsync);
        subjects.Click+=(_,_)=>Run(db=>{
            var row=table.SelectedItems.Count==1?table.SelectedItem as Row:null;
            var dialog=new SubjectSearchWindow(query.Text,row?.Item.Show){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            UpdateCreatorAudit();
            scope.SelectedIndex=0;query.Clear();
            Refresh(db);
            table.UnselectAll();
            table.SelectedItem=rows.FirstOrDefault(x=>x.Item.Show==dialog.SavedShow&&x.Item.Subject==dialog.SavedId);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=dialog.Result;
        });
        Act(extras,"手填番名…",db=>{
            var dialog=new ManualTrackingWindow(query.Text){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            UpdateCreatorAudit();
            scope.SelectedIndex=0;query.Clear();Refresh(db);table.UnselectAll();
            var added=dialog.Added.ToHashSet();
            foreach(var row in rows.Where(x=>added.Contains(x.Item.Show)))table.SelectedItems.Add(row);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=$"已手填追踪 {added.Count} 部。下载和投稿未开启，可选中一部后通过搜番关联 Bangumi。";
        });
        Act(extras,"导入核对名单…",db=>{
            var file=new Microsoft.Win32.OpenFileDialog{Filter="核对名单 (*.json)|*.json"};
            if(file.ShowDialog(Window.GetWindow(this))!=true)return;
            if(new System.IO.FileInfo(file.FileName).Length>1048576)throw new InvalidOperationException("名单超过 1 MiB。");
            var json=System.IO.File.ReadAllText(file.FileName);
            if(MessageBox.Show(Window.GetWindow(this),"确认导入已核对的 Bangumi 关联？已有绑定与追踪、下载、投稿开关保持不变。","导入核对名单",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            int added=db.ImportReviewedBindings(json);
            if(added>0)UpdateCreatorAudit();
            Refresh(db);
            status.Text=$"新增 {added} 条 Bangumi 关联，已有绑定未改动。";
        });
        var headerCard=SourceUi.Card(header);
        var actions=new ScrollViewer{Content=headerCard,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        foreach(var line in new[]{downloads,network,status}){
            line.Foreground=SourceUi.Secondary;
            line.Margin=new Thickness(4,4,4,2);
            var style=new Style(typeof(TextBlock));
            var empty=new Trigger{Property=TextBlock.TextProperty,Value=""};
            empty.Setters.Add(new Setter(VisibilityProperty,Visibility.Collapsed));style.Triggers.Add(empty);
            line.Style=style;
        }
        var notices=new ScrollViewer{Content=new StackPanel{Children={downloads,network,status}},MaxHeight=76,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        void Resize()=>actions.MaxHeight=Math.Max(80,root.ActualHeight-notices.ActualHeight-130);
        root.SizeChanged+=(_,e)=>{
            query.Width=e.NewSize.Width<715?164:204;
            holds.Width=Math.Clamp(e.NewSize.Width-334,190,334);
            bool compact=e.NewSize.Height<540;
            headerCard.Padding=compact?new Thickness(9,3,9,2):new Thickness(14,11,14,11);
            headerCard.Margin=new Thickness(0,0,0,compact?4:8);
            readiness.Margin=new Thickness(0,0,0,compact?1:6);
            count.Margin=compact?new Thickness(5,0,5,1):new Thickness(5,3,5,5);
            Resize();
        };
        notices.SizeChanged+=(_,_)=>Resize();
        DockPanel.SetDock(actions,Dock.Top);root.Children.Add(actions);
        DockPanel.SetDock(notices,Dock.Bottom);root.Children.Add(notices);
        root.Children.Add(SourceUi.List(table,"暂无匹配的追番。清除筛选或通过「日本当季」「备选追踪」添加作品。"));
        table.RowHeight=double.NaN;
        table.MinRowHeight=34;
        void Toggle(string caption,string key,string value,string enabled){
            var cell=new FrameworkElementFactory(typeof(CheckBox));
            SourceUi.Toggle(cell);
            cell.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            cell.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            cell.SetBinding(CheckBox.IsCheckedProperty,new Binding(value){Mode=BindingMode.OneWay});
            cell.SetBinding(IsEnabledProperty,new Binding(enabled){Mode=BindingMode.OneWay});
            cell.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Name"){StringFormat=caption+" {0}"});
            cell.SetValue(ToolTipProperty,key switch{
                "tracking"=>"关闭追踪会暂停下载、关闭投稿并永久清理本番可核实的自动下载原片和成片。仅暂停下载请关闭「下载」。",
                "download"=>"关闭下载会同时关闭投稿。已关联 Bangumi 的番剧才可进入全流程。",
                _=>"普通作品仅设置投稿开关。整部累计停投的作品开启时会先核对并确认分 P 恢复方案，不立即投稿。"
            });
            cell.AddHandler(CheckBox.ClickEvent,new RoutedEventHandler((sender,e)=>{
                if(sender is not CheckBox {DataContext:Row row} box)return;
                var requested=box.IsChecked==true;
                try{Run(db=>Change(db,key,requested,row.Item));}
                finally{box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();}
            }));
            bool posting=key=="upload";
            table.Columns.Add(new DataGridTemplateColumn{Header=caption,Width=posting?112:55,MinWidth=posting?110:50,
                CellTemplate=new DataTemplate{VisualTree=posting?PostingCell(cell):cell}});
        }
        Toggle("追踪","tracking","Track","CanTrack");
        Toggle("下载","download","Download","CanDownload");
        Toggle("投稿","upload","Upload","CanUpload");
        var history=new CheckBox{Name="WatchHistory",Content="详情与历史",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,2,0),
            ToolTip="显示关联状态、星期、下次检查、来源和接收历史等全部列。"};
        foreach(var (label,path,size) in new[]{("番名","Name",215),("Bangumi ID","Subject",104),("关联状态","Item.Status",115),
                ("更新结果","Result",205),("星期","Day",53),("更新至 / 总集数","Coverage",119),("下次检查","Due",111),("已见 / 最高","Seen",94),
                ("已报缺口","Gaps",83),("附件 / 接收 / 出片记录","Progress",163)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(path switch{
                "Result"=>nameof(Row.ResultHelp),"Coverage"=>nameof(Row.CoverageHelp),_=>path})));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(6,0,4,0)));
            if(path is "Name" or "Result" or "Item.Status"){
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                style.Setters.Add(new Setter(MaxHeightProperty,42d));
            }
            string? help=path switch{
                "Result"=>"上次查集的结果。站点验证、拒绝访问或限频可能暂停查集。当前暂停数见上方，广告线路另行管理。",
                "Progress"=>"订阅附件、接收和队列出片的历史记录，实际本地存量见「全名单更新对照」。",
                "Gaps"=>"缺集清单中尚未接收的已知缺口。横线表示暂无记录，不能据此判断完结。",
                "Coverage"=>"左侧为排期或来源的更新进度，右侧为同季总集数。“约”表示来源推定。选中一部点「本番进度」核对实际集号。",
                "Seen"=>"来自来源分集和已核清单，按季、集去重。横线表示暂无记录。",
                _=>null
            };
            var column=new DataGridTextColumn{Header=label,Width=path=="Result"?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(size),
                MinWidth=path switch{"Result"=>112,"Name"=>141,_=>size},ElementStyle=style,Binding=new Binding(path){Mode=BindingMode.OneWay}};
            if(help!=null){
                var text=new FrameworkElementFactory(typeof(TextBlock));
                text.SetValue(TextBlock.TextProperty,label);text.SetValue(ToolTipProperty,help);
                column.HeaderTemplate=new DataTemplate{VisualTree=text};
            }
            if(path is "Gaps" or "Progress" or "Seen")column.Visibility=Visibility.Collapsed;
            table.Columns.Add(column);
        }
        table.FrozenColumnCount=4;
        void FitColumns(){
            bool all=history.IsChecked==true;
            double width=table.ActualWidth;
            double name=Math.Clamp(width*.25,141,330);
            if(table.Columns[3].Width.Value!=name)table.Columns[3].Width=new DataGridLength(name);
            // Keep the released / total column next to the result at every size.
            // Association can be expanded explicitly when space is tight.
            void Show(int i,bool value)=>table.Columns[i].Visibility=value?Visibility.Visible:Visibility.Collapsed;
            Show(4,all||width>=695);
            Show(5,all||width>=940);
            Show(7,hasWeekday&&(all||width>=1040));
            Show(9,hasCheck&&(all||width>=1190));
            Show(10,hasSeen&&all);
            Show(11,hasGap&&all);
            Show(12,hasLog&&all);
        }
        fitWatchColumns=FitColumns;
        table.SizeChanged+=(_,_)=>FitColumns();
        history.Click+=(_,_)=>FitColumns();
        void Act(WrapPanel bar,string text,Action<Store> action){
            var button=new Button{Content=text,Margin=new Thickness(3),Padding=new Thickness(9,4,9,4)};
            button.Click+=(_,_)=>{Run(action);readiness.Refresh(true);};bar.Children.Add(button);
        }
        var selectAll=new Button{Content="选中筛选结果",Name="WatchSelectVisible"};
        var clear=new Button{Content="取消选择",Name="WatchClearSelection"};
        var reset=new Button{Content="清除筛选",Name="WatchReset",ToolTip="恢复全部作品并清除搜索框"};
        selectAll.Click+=(_,_)=>table.SelectAll();
        clear.Click+=(_,_)=>table.UnselectAll();
        reset.Click+=(_,_)=>{scope.SelectedIndex=0;query.Clear();};
        var selection=new WrapPanel{Children={selectedCount,selectAll,clear,reset}};
        var batch=new List<(string Key,bool Value,Button Button)>();
        foreach(var (label,key) in new[]{("追踪","tracking"),("下载","download"),("投稿","upload")})
            foreach(bool value in new[]{true,false}){
                Act(switches,(value?"开启":"关闭")+label,db=>Change(db,key,value));
                batch.Add((key,value,(Button)switches.Children[^1]));
            }
        operations.Children.Add(progress);
        ToolTipService.SetShowOnDisabled(progress,true);
        progress.Click+=(_,_)=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not Row{Track:true} row||row.Item.Show=="")return;
            var focus=new LiveEpisodesPanel.FocusTarget(row.Item.Show,row.Item.Subject,row.Stats?.SeasonOrdinal??0,row.Name);
            var owner=Window.GetWindow(this);
            if(owner is MainWindow host){host.ShowWatchProgress(focus);return;}
            // An independent watch window does not own an authenticated posting session.
            var panel=new LiveEpisodesPanel();
            panel.FocusShow(focus);
            var dialog=new Window{Owner=owner,Content=panel,Title=row.Name+" · 逐集进度",
                Width=Math.Min(1140,SystemParameters.WorkArea.Width),Height=Math.Min(720,SystemParameters.WorkArea.Height),
                WindowStartupLocation=WindowStartupLocation.CenterOwner};
            SourceUi.Dialog(dialog);
            dialog.ShowDialog();
        };
        Act(operations,"来源与分集",db=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not Row row||row.Item.Show=="")throw new InvalidOperationException("请只选中一部番剧。");
            SelectedShow?.Invoke(row.Item.Show);
        });
        var advanced=SourceUi.More("批量开关",selection,switches,
            Tip("按 Ctrl 或 Shift 多选，只改筛选范围内选中的作品。只想暂停请关闭下载。关闭追踪将清理已核实的自动下载素材。"));
        advanced.Name="WatchExtras";
        void SelectionSummary(){
            if(coverRequest is {} request&&!CoverSelected(request.Item))CancelCover();
            int n=table.SelectedItems.Count;
            progress.IsEnabled=n==1&&table.SelectedItem is Row{Track:true,Item.Show.Length:>0};
            progress.ToolTip=n!=1?"请选中一部正在追踪的番剧。":!progress.IsEnabled?"仅追踪中的番剧有逐集进度。":
                "查看这部番剧的排期、来源、原片、出片和投稿结果。只读核对，不启动下载或投稿。";
            advanced.Header="批量开关"+(n==0||advanced.IsExpanded?"  ·  追踪、下载、投稿":$"  ·  已选 {n} 部");
            selectedCount.Text=$"已选 {n} / {table.Items.Count} 部";
            selectAll.IsEnabled=table.Items.Count>n;
            clear.IsEnabled=n>0;
            reset.IsEnabled=scope.SelectedIndex!=0||query.Text.Trim().Length>0;
            if(!advanced.IsExpanded)return;
            foreach(var (key,value,button) in batch){
                int targets=table.SelectedItems.Cast<Row>().Count(row=>row.CanChange(key,value));
                button.IsEnabled=targets>0;
                button.ToolTip=$"仅更改选中且可操作的 {targets} 部，跳过未变化或受限条目。"+
                    (key=="tracking"&&!value?"关闭追踪会清理已核实的自动下载素材。只想暂停请关闭下载。":"");
            }
        }
        table.SelectionChanged+=(_,_)=>{if(!refreshingSelection)SelectionSummary();};
        advanced.Collapsed+=(_,_)=>SelectionSummary();
        advanced.Expanded+=(_,_)=>{
            SelectionSummary();
            Dispatcher.InvokeAsync(()=>{if(advanced.IsExpanded)switches.BringIntoView();},
                System.Windows.Threading.DispatcherPriority.Loaded);
        };
        selectionChanged=SelectionSummary;
        SelectionSummary();
        header.Children.Add(advanced);
        header.Children.Add(readiness);
        header.Children.Add(pausedHosts);
        run.Padding=new Thickness(12,4,12,4);
        operations.Children.Add(run);
        var media=new WrapPanel();
        header.Children.Add(SourceUi.More("封面、手填番名、关联与订阅",
            extras,Tip("订阅附件需单独授权。全流程自动选源与按集下载在投稿工作台启动。"),media));
        Act(media,"番薯动漫订阅…",db=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not Row row||row.Item.Show=="")
                throw new InvalidOperationException("请只选中一部已关联的番剧。");
            var target=db.FsdmSubscriptionTarget(row.Item.Show,row.Item.Subject);
            var dialog=new FsdmSubscriptionWindow(db,target){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()==true)status.Text=$"{target.Hit.Title} · 第 {target.Hit.Season} 季原站订阅已保存，待首次刷新。可在「自动订阅」查看或撤销。";
        });
        Act(media,"批量订阅原站…",db=>{
            var selected=table.SelectedItems.Cast<Row>().Select(x=>x.Item).ToArray();
            if(selected.Length is <1 or >120)throw new InvalidOperationException("请先选中 1 至 120 部番剧。");
            if(db.Control().Intent!="stopped")throw new InvalidOperationException("请先停止准备队列。");
            var dialog=new FsdmChannelsWindow(db,selected){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()==true)status.Text=$"已保存 {dialog.Saved} 部原站频道，待首次刷新。";
        });
        Act(media,"自动订阅…",db=>ManageSubscriptions(db));
        Act(media,"自动拼接素材…",_=>{
            AutoTailOverview.Edit(Window.GetWindow(this));
            downloads.Text=AutoTailOverview.Summary();
            readiness.Refresh(true);
        });
        media.Children.Add(receive);
        receive.ToolTip="此按钮只接收已授权的订阅附件。自动选源、下载、出片和投稿请使用 Bangumi 全流程。";
        receive.Click+=async (_,_)=>{await Receive();readiness.Refresh(true);};
        Act(extras,"关联唯一匹配项",db=>Refresh(db,true));
        Act(operations,"刷新进度",db=>Refresh(db));
        var compare=new Button{Content="全名单更新对照",Name="TrackedDifference",Margin=new Thickness(3),Padding=new Thickness(9,4,9,4)};
        compare.Click+=(_,_)=>{new TrackingDifferenceWindow{Owner=Window.GetWindow(this)}.ShowDialog();Reload();};
        operations.Children.Add(compare);
        operations.Children.Add(history);
        operations.Children.Add(checkCatalogs);
        checkCatalogs.SetBinding(VisibilityProperty,new Binding(nameof(Visibility)){Source=pausedHosts});
        holds.ItemTemplate=SourceUi.Option<string>(host=>hostLabels.GetValueOrDefault(host,host));
        pausedHosts.Children.Add(currentCatalogs);pausedHosts.Children.Add(holds);
        var review=new Button{Name="WatchReviewHold",Content="复核后恢复",Margin=new Thickness(3),Padding=new Thickness(9,4,9,4),
            ToolTip="到期后只读核对所选站点目录，确认可用才恢复。换网后可复核到期站点。"};
        pausedHosts.Children.Add(review);
        pausedHosts.Children.Add(holdReason);
        pausedHosts.Children.Add(Tip("网络、验证或限频受限会到期复核。广告只屏蔽具体线路，见「来源顺序」的线路黑名单。"));
        checkCatalogs.Click+=async (_,_)=>{
            if(checkingCatalogs is {} pending){pending.Cancel();return;}
            if(!review.IsEnabled)return;
            using var stop=new CancellationTokenSource();
            checkingCatalogs=stop;
            review.IsEnabled=holds.IsEnabled=false;
            checkCatalogs.Content="停止复核";
            status.Text="正在逐站复核已到期的目录，其他任务继续。";
            int done=0;
            var feedback=new Progress<SourceHoldReview>(item=>{
                if(checkingCatalogs==stop&&!stop.IsCancellationRequested)
                    status.Text=$"已复核 {++done} 个 · {hostLabels.GetValueOrDefault(item.Host,item.Host)} · {item.Message}";
            });
            try{
                var batch=await Task.Run(async ()=>{
                    using var independent=new Store(RuntimePaths.Database);
                    return await independent.ReviewSourceHoldsAsync(stop.Token,feedback);
                },stop.Token);
                status.Text=batch.Message;
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){
                status.Text="已停止复核。已核实的结果保留，其余站点维持原状态。";
            }catch(Exception e)when(e is not OutOfMemoryException){
                status.Text="部分目录未能核实。请查看各站点的结果和下次复核时间。";
            }finally{
                checkingCatalogs=null;
                review.IsEnabled=holds.IsEnabled=true;
                checkCatalogs.Content="复核到期站点";
                if(IsLoaded)Run(db=>{Refresh(db);readiness.Refresh(true);});
            }
        };
        holds.SelectionChanged+=(_,_)=>DescribeHold();
        review.Click+=async (_,_)=>{
            if(holds.SelectedItem is not string host||!heldSince.TryGetValue(host,out long since)){
                status.Text="请选择要复核的暂停站点。";return;
            }
            review.IsEnabled=holds.IsEnabled=checkCatalogs.IsEnabled=false;
            status.Text="正在核实 "+hostLabels.GetValueOrDefault(host,host)+" 的目录…";
            try{
                using var db=new Store(RuntimePaths.Database);
                string id=db.ReviewProvider(host).Id;
                var result=await db.ReviewSourceHoldAsync(id,host,since,CancellationToken.None);
                Refresh(db);readiness.Refresh(true);
                status.Text=result.Message;
            }catch(InvalidOperationException e){status.Text=e.Message;}
            catch(Exception e)when(e is not OutOfMemoryException){status.Text="未确认复核结果，请刷新站点状态。";}
            finally{review.IsEnabled=holds.IsEnabled=checkCatalogs.IsEnabled=true;}
        };
        run.Click+=async (_,_)=>{var task=Cycle();readiness.Refresh(true);await task;};
        query.TextChanged+=(_,_)=>Filter();
        scope.SelectionChanged+=(_,_)=>Filter();
        Loaded+=(_,_)=>{
            // A tab switch unloads this view but ongoing watch jobs still
            // belong to its window. Do not root discarded views in the shell.
            if(Window.GetWindow(this) is {} owner){
                if(watchOwner!=null&&watchOwner.TryGetTarget(out var previous))
                    WeakEventManager<Window,EventArgs>.RemoveHandler(previous,nameof(Window.Closed),WatchOwnerClosed);
                watchOwner=new(owner);
                WeakEventManager<Window,EventArgs>.AddHandler(owner,nameof(Window.Closed),WatchOwnerClosed);
            }
            Reload();
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)CancelCover();};
        Unloaded+=(_,_)=>{CancelCover();ObservePostingModes(null);};
    }
    void WatchOwnerClosed(object? sender,EventArgs args){
        watchOwner=null;
        CancelCover();
        cycle?.Cancel();accepting?.Cancel();checkingCatalogs?.Cancel();
    }
    bool CoverSelected(BangumiWatchRow item)=>table.SelectedItems.Count==1&&table.SelectedItem is Row current&&
        current.Item.Show==item.Show&&current.Item.Subject==item.Subject;
    void CancelCover(){
        if(coverRequest is not {} request)return;
        coverRequest=null;
        cover.IsEnabled=true;
        if(status.Text==request.Message)status.Text="";
        request.Stop.Cancel();
    }
    internal async Task ShowSelectedCover(Func<int,CancellationToken,Task<byte[]>> download){
        if(coverRequest!=null||!IsVisible||Window.GetWindow(this) is not {} owner)return;
        if(table.SelectedItems.Count!=1||table.SelectedItem is not Row row||row.Item.Subject<=0){
            status.Text="请选中一部带 Bangumi 编号的作品。";return;
        }
        var item=row.Item;
        using var stop=new CancellationTokenSource();
        var message=$"正在下载《{item.Name}》封面…";
        coverRequest=(stop,item,message);
        cover.IsEnabled=false;
        try{
            using(var db=new Store(RuntimePaths.Database)){
                db.CheckSubjectSearch();
                if(db.OnlineWatchHolds().Concat(db.FeedPauses().Select(p=>p.Host)).Contains("lain.bgm.tv",StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("封面站点已暂停。");
            }
            status.Text=message;
            var bytes=await download(item.Subject,stop.Token).WaitAsync(stop.Token);
            if(stop.IsCancellationRequested||!IsVisible||Window.GetWindow(this)!=owner||!CoverSelected(item))return;
            var preview=CoverPreview(item,bytes);
            preview.Owner=owner;
            status.Text=$"已获取《{item.Name}》封面。";
            preview.ShowDialog();
        }catch(OperationCanceledException){
            if(!stop.IsCancellationRequested)status.Text="封面下载超时或已取消。";
        }catch(Exception e){
            if(!stop.IsCancellationRequested)status.Text="封面获取失败 · "+e.Message;
        }finally{
            if(coverRequest?.Stop==stop){coverRequest=null;cover.IsEnabled=true;}
        }
    }
    // WIC can keep the metadata decoder and BitmapImage.StreamSource alive
    // beyond the dialog. Disposed MemoryStream itself still owns its array.
    // Disconnect the array after OnLoad without copying the full download.
    sealed class CoverStream:System.IO.Stream {
        System.IO.MemoryStream? source;
        public CoverStream(byte[] data)=>source=new(data,writable:false);
        System.IO.MemoryStream Open=>source??throw new ObjectDisposedException(nameof(CoverStream));
        public override bool CanRead=>source!=null;
        public override bool CanSeek=>source!=null;
        public override bool CanWrite=>false;
        public override long Length=>Open.Length;
        public override long Position {get=>Open.Position;set=>Open.Position=value;}
        public override int Read(byte[] buffer,int offset,int count)=>Open.Read(buffer,offset,count);
        public override int Read(Span<byte> buffer)=>Open.Read(buffer);
        public override long Seek(long offset,System.IO.SeekOrigin origin)=>Open.Seek(offset,origin);
        public override void Flush(){}
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){
            var old=source;
            source=null;
            if(disposing)old?.Dispose();
            base.Dispose(disposing);
        }
    }
    internal static Window CoverPreview(BangumiWatchRow item,byte[] bytes){
        using var stream=new CoverStream(bytes);
        var info=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        var size=(Width:info.PixelWidth,Height:info.PixelHeight);
        var ratio=Math.Min(1,Math.Min(560.0/size.Width,700.0/size.Height));
        stream.Position=0;
        var frame=new BitmapImage();
        frame.BeginInit();frame.CacheOption=BitmapCacheOption.OnLoad;
        frame.DecodePixelWidth=Math.Max(1,(int)Math.Round(size.Width*ratio));
        frame.DecodePixelHeight=Math.Max(1,(int)Math.Round(size.Height*ratio));
        frame.StreamSource=stream;frame.EndInit();frame.Freeze();
        var panel=new DockPanel{Margin=new Thickness(12)};
        var preview=new Window{Title=$"{item.Name} · Bangumi #{item.Subject}",Content=panel,MinWidth=320,MinHeight=290,
            Width=Math.Min(580,SystemParameters.WorkArea.Width),Height=Math.Min(800,SystemParameters.WorkArea.Height),
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var save=new Button{Content="另存原图…",Margin=new Thickness(0,8,0,0),Padding=new Thickness(12,6,12,6)};
        SourceUi.Dialog(preview);SourceUi.Primary(save);
        var note=new TextBlock{Text=$"{size.Width} × {size.Height} · 合集优先使用 Bangumi 封面，视频封面从成片抽帧。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(save,Dock.Bottom);panel.Children.Add(save);
        var detail=new ScrollViewer{Content=note,MaxHeight=79,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(detail,Dock.Bottom);panel.Children.Add(detail);
        var image=new Image{Source=frame,Stretch=System.Windows.Media.Stretch.Uniform};
        panel.Children.Add(image);
        byte[]? original=bytes;
        void Save(object sender,RoutedEventArgs args){
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"Bangumi-{item.Subject}.jpg",Filter="JPEG 图片|*.jpg",OverwritePrompt=true};
            if(dialog.ShowDialog(preview)!=true||original==null)return;
            try{System.IO.File.WriteAllBytes(dialog.FileName,original);note.Text="原图已保存至 "+dialog.FileName;}
            catch(Exception e){note.Text="保存失败 · "+e.Message;}
        }
        void Release(object? sender,EventArgs args){
            preview.Closed-=Release;
            save.Click-=Save;
            image.Source=null;
            original=null;
        }
        save.Click+=Save;
        preview.Closed+=Release;
        return preview;
    }
    void Run(Action<Store> action){
        try{using var db=new Store(RuntimePaths.Database);action(db);}
        catch(Exception e){status.Text=e.Message;}
    }
    void UpdateCreatorAudit(){
        WatchStudio()?.InvalidateMembershipAudit();
    }
    CreatorWorkspace? WatchStudio(){
        var window=Window.GetWindow(this);
        return attachedStudio??(window as MainWindow??window?.Owner as MainWindow)?.StudioHost.Content as CreatorWorkspace;
    }
    async Task ResumeSeries(BangumiWatchRow item){
        if(changingSeries)return;
        changingSeries=true;
        try{
            var pane=WatchStudio()??throw new InvalidOperationException("整部已停投，请先在主窗登录投稿账号并同步全部目录。");
            status.Text="正在核对整部停投记录、账号与分 P 设置…";
            var message=await pane.ResumeWatchSeries(item,ConfirmPosting);
            Reload();status.Text=message;
        }catch(Exception ex)when(ex is not OutOfMemoryException){Reload();status.Text=ex.Message;}
        finally{changingSeries=false;}
    }
    void Change(Store db,string key,bool enabled,BangumiWatchRow? single=null){
        BangumiWatchRow[] chosen=single!=null?[single]:table.SelectedItems.Cast<Row>()
            .Where(r=>r.CanChange(key,enabled)).Select(r=>r.Item).ToArray();
        if(key=="upload"&&enabled&&chosen is [var stopped]&&(single!=null||table.SelectedItems.Count==1)&&db.SeriesUploadHeld(stopped.Show)){
            _=ResumeSeries(stopped);return;
        }
        if(db.Control().Intent!="stopped"&&enabled)throw new InvalidOperationException("增加权限前请先停止主队列，关闭权限不受限。");
        int skipped=single==null?table.SelectedItems.Count-chosen.Length:0;
        if(chosen.Length==0)throw new InvalidOperationException("选中作品的开关已符合要求或暂不可更改。");
        bool untrack=key=="tracking"&&!enabled;
        if(untrack||single==null&&table.SelectedItems.Count>1){
            var action=(enabled?"开启":"关闭")+(key=="tracking"?"追踪":key=="download"?"下载":"投稿");
            var effect=(key,enabled) switch{
                ("tracking",false)=>"将暂停下载、关闭投稿，并在后台永久删除这些作品由序集自动下载的原片、接收副本，以及生成的普通和分 P 成片。仅清理已核实归属和指纹的文件。已占用或待核的文件稍后复查。手动原片、备份和线上稿件保留。\n\n仅想暂停下载，请取消后关闭「下载」。",
                ("tracking",true)=>"恢复原有下载偏好，投稿保持关闭。",
                ("download",false)=>"同时关闭投稿。",
                ("upload",true)=>"仅更改投稿权限。启动全流程后才会排片投稿。",
                _=>"仅更改选中作品的开关。"
            };
            var names=string.Join("、",chosen.Take(5).Select(x=>x.Name))+(chosen.Length>5?" 等":"");
            if(MessageBox.Show(Window.GetWindow(this),$"{action} {chosen.Length} 部，跳过未变化或受限的 {skipped} 部。\n{names}\n\n{effect}",
                untrack?"关闭追踪并清理本地文件":"确认批量"+action,MessageBoxButton.OKCancel,
                untrack?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        }
        int success=0;var issues=new List<string>();
        foreach(var item in chosen){
            try{
                db.SetWatchPermission(item,key,enabled);
                success++;
            }catch(Exception e){issues.Add(item.Name+"："+e.Message);}
        }
        if(success>0)UpdateCreatorAudit();
        Refresh(db);
        if(single!=null)readiness.Refresh(true);
        status.Text=$"已保存 {success} 部，跳过 {skipped} 部，失败 {issues.Count} 部。"+
            (untrack&&success>0?"后台将核对可清理文件，进度和保留原因见运行记录。":"")+string.Join("　",issues.Take(2));
    }
    internal void Reload()=>Run(db=>Refresh(db));
    static string Outcome(BangumiWatchRow item,OnlineWatchStatus? state,WatchCount? stats){
        if(!item.Tracking)return "未开启追踪";
        if(item.Subject==0)return "待关联 Bangumi";
        if(state!=null)return WatchOutcome.Present(state.Status);
        if(stats?.SourceLatest is int seen)return $"来源已见第 {seen} 话";
        if(stats?.AiredLatest is int aired)return $"排期至第 {aired} 话";
        return stats?.SeasonOrdinal==0?"季号待核":"尚未查集";
    }
    void DescribeHold(){
        if(holds.SelectedItem is not string host||!holdReasons.TryGetValue(host,out var info)){
            holdReason.Text="";holds.ToolTip=holdReason.ToolTip=null;return;
        }
        holds.ToolTip=hostLabels.GetValueOrDefault(host,host);
        var reason=info.CheckReason??info.CheckResult??info.Reason??"未记录原因";
        holdReason.Text=info.ReviewLabel(DateTimeOffset.UtcNow);
        holdReason.ToolTip=reason+(info.HeldSince is {} at?" · 暂停于 "+at.ToLocalTime().ToString("MM-dd HH:mm:ss"):"")+
            "。目录核实后才会重新安排查集。";
    }
    void Refresh(Store db,bool bind=false){
        var (list,library,calendar)=db.WatchLibrarySnapshot(bind);
        var entries=calendar.ToDictionary(x=>x.Id);
        var studio=WatchStudio();
        if(IsLoaded)ObservePostingModes(studio);
        var uid=studio?.CurrentUid??0;
        var settings=uid>0?db.SeriesSplitSettings(uid):[];
        var recipes=settings.ToDictionary(s=>(s.Show,s.Subject,s.Collection));
        var occupied=settings.Where(s=>s.Collection>0).Select(s=>s.Collection).ToHashSet();
        splitList.Content=uid>0?$"分 P 名单 · {settings.Length}…":"分 P 名单…";
        var counts=db.WatchCounts();
        var states=db.WatchStatuses().ToDictionary(x=>(x.Show,x.Subject,x.Season));
        // Calendar-only candidates belong to the discovery tab. The library
        // contains one row per non-removed show, including unbound manual adds.
        rows=list.Where(x=>x.Show!=""&&x.Status!="已移出"&&library.ContainsKey(x.Show))
            .OrderByDescending(x=>x.Tracking).ThenBy(x=>x.Weekday==0?8:x.Weekday).ThenBy(x=>x.Name)
            .Select(item=>{
                var stats=counts.GetValueOrDefault(item.Show);
                var state=states.GetValueOrDefault((item.Show,item.Subject,stats?.SeasonOrdinal??0));
                var show=library[item.Show];
                var search=$"{item.Name}\n{entries.GetValueOrDefault(item.Subject)?.Name}\n{show.Site}\n{show.Local}\n{show.DisplayAliases}\n{item.Status}";
                var due=item.Tracking&&item.Subject!=0?state?.Due.ToLocalTime().ToString("MM-dd HH:mm"):null;
                var name=WorkNames.IsName(item.Name,item.Show,item.Subject,show.Season)?item.Name:
                    WorkNames.WorkTitle(show,entries.GetValueOrDefault(item.Subject));
                var result=Outcome(item,state,stats);
                var row=new Row(item,result,due??"—",stats,search,name==""?"番名待补":name){
                    ResultHelp=state?.Status.Contains("暂停待复核")==true?
                        result+"\n这是上次查集的记录。当前暂停的站点和原因见上方。换网后可点“复核到期站点”，广告线路名单不受影响。":result};
                if(uid==0)return row;
                long collection=0;
                bool invalid=show.Season!=""&&(!long.TryParse(show.Season,out collection)||collection<=0);
                var recipe=recipes.GetValueOrDefault((item.Show,item.Subject,collection));
                bool conflict=invalid||recipe==null&&occupied.Contains(collection);
                return row with{Uid=uid,Collection=collection,Setting=recipe,Conflict=conflict,
                    SplitDetail=conflict?"作品绑定已变化，请核对分 P 名单":recipe==null?"选择普通或分 P 投稿":
                        (row.Upload?"":"已关闭，保留方案。")+(collection==0?"首次绑定合集后生效。":"")+EpisodeSplitEditor.Describe(recipe.Recipe,true)};
            }).ToArray();
        var prior=holds.SelectedItem;
        holdReasons=db.WatchHostStatuses().Where(h=>h.Held&&h.HeldSinceUnix!=null).ToDictionary(h=>h.Host);
        heldSince=holdReasons.Values.ToDictionary(h=>h.Host,h=>h.HeldSinceUnix!.Value);
        // Selection is still the original host. Only label unambiguous
        // catalogue matches, never infer a site from a media host suffix.
        hostLabels.Clear();
        var catalogs=new List<string>();
        if(heldSince.Count>0){
            var matching=db.SourceProviders().Where(p=>p.SupportsDownload)
                .Select(p=>(Host:Store.WatchCatalogHost(p),p.Name,Included:p.Enabled&&p.DownloadAllowed))
                .Where(p=>p.Host!=null&&heldSince.ContainsKey(p.Host))
                .GroupBy(p=>p.Host!,StringComparer.OrdinalIgnoreCase);
            foreach(var group in matching.Where(g=>g.Count()==1)){
                hostLabels[group.Key]=ShortProvider(SourceWorkspace.Friendly(group.Single().Name))+" · "+group.Key;
                if(group.Single().Included)catalogs.Add(group.Key);
            }
        }
        currentCatalogs.Text=catalogs.Count>0?$"查集暂停 {catalogs.Count} 站":"其他暂停站点";
        currentCatalogs.ToolTip="已授权且暂时无法查集的目录，按站点统计。可在换网后复核到期站点。广告线路另计。\n"+
            string.Join("\n",catalogs.Select(h=>hostLabels[h]+" · "+holdReasons[h].ReviewLabel(DateTimeOffset.UtcNow)));
        holds.ItemsSource=catalogs.Concat(heldSince.Keys.Except(catalogs,StringComparer.OrdinalIgnoreCase)).ToArray();
        pausedHosts.Visibility=holds.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
        if(prior!=null&&holds.Items.Contains(prior))holds.SelectedItem=prior;
        else if(holds.Items.Count>0)holds.SelectedIndex=0;
        DescribeHold();
        Filter();
        readiness.Refresh();
        if(bind)status.Text=$"本次新增关联 {rows.Count(x=>x.Item.Status=="本次关联")} 部，仍待核对 {rows.Count(x=>x.Item.Subject==0)} 部。开关不变。";
    }
    static string ShortProvider(string value){
        int i=value.LastIndexOf('（');
        if(i<=0||!value.EndsWith('）'))return value;
        var code=value[(i+1)..^1];
        return code.Length>0&&code.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')?value[..i].TrimEnd():value;
    }
    readonly Action selectionChanged;
    readonly Action fitWatchColumns;
    bool hasWeekday,hasCheck,hasSeen,hasGap,hasLog;
    bool refreshingSelection;
    void Filter(){
        var selected=table.SelectedItems.Cast<Row>().Select(x=>x.Item.Show).ToHashSet();
        var key=query.Text.Trim();
        var showing=rows.Where(x=>x.Matches(scope.SelectedIndex)&&
            (key.StartsWith('#')?x.Item.Subject>0&&x.Subject==key[1..]:
                x.Subject.Contains(key,StringComparison.Ordinal)||x.SearchTerms.Contains(key,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(table.ItemsSource is not Row[] current||!current.SequenceEqual(showing)){
            refreshingSelection=true;
            try{
                table.ItemsSource=showing;
                hasWeekday=showing.Any(r=>r.Item.Weekday is >0 and <=7);
                hasCheck=showing.Any(r=>r.Due!="—");
                hasSeen=showing.Any(r=>r.Stats?.Episodes>0);
                hasGap=showing.Any(r=>r.Stats?.Gaps>0);
                hasLog=showing.Any(r=>r.Progress!="—");
                fitWatchColumns();
                if(selected.Count>0)
                    foreach(var row in showing.Where(x=>selected.Contains(x.Item.Show)))table.SelectedItems.Add(row);
            }finally{refreshingSelection=false;}
        }
        selectionChanged();
        count.Text=$"显示 {showing.Length} / {rows.Length}　全库追踪 {rows.Count(r=>r.Track)} · 下载 {rows.Count(r=>r.Download)} · 投稿 {rows.Count(r=>r.Upload)} · 待关联 {rows.Count(r=>r.Track&&r.Item.Subject==0)}"+
            (holds.Items.Count>0?$" · {currentCatalogs.Text}":"");
    }
    void ManageSubscriptions(Store db){
        if(table.SelectedItem is not Row row||row.Item.Show=="")
            throw new InvalidOperationException("请先选中已关联的番剧。");
        var dialog=SubscriptionDialog(db,row.Item);
        dialog.Owner=Window.GetWindow(this);
        dialog.ShowDialog();
    }
    internal static Window SubscriptionDialog(Store db,BangumiWatchRow item){
        string show=item.Show;
        var dialog=new Window{Title="自动订阅 · "+item.Name,
            Width=680,Height=510,MinHeight=350,MinWidth=460,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        SourceUi.Dialog(dialog);
        var panel=new StackPanel{Margin=new Thickness(18)};
        dialog.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var season=new TextBox{Text="1",Width=55,Margin=new Thickness(8,0,8,0)};
        var choices=new ComboBox{MinWidth=250,ItemTemplate=SourceUi.Option<SourceCandidate>(
            hit=>SourceWorkspace.Friendly(hit.Provider)+" · "+hit.Title)};
        var url=new TextBox{Margin=new Thickness(0,6,0,10),MaxLength=2048};
        var links=new CheckBox{Content="允许持续读取该订阅并在本机保存同域 MP4 链接"};
        var receiveFiles=new CheckBox{Content="另允许自动下载此订阅中的同域 MP4 正片",Margin=new Thickness(0,8,0,8)};
        var saved=new ListBox{DisplayMemberPath="Label",Height=112};
        var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,6)};
        void Explain(string text)=>panel.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)});
        void Update()=>saved.ItemsSource=db.AutoFeeds(show).Where(x=>x.Url!="").ToArray();
        void Reset(){links.IsChecked=false;receiveFiles.IsChecked=false;}
        void Reload(){
            Reset();choices.ItemsSource=null;
            if(!int.TryParse(season.Text,out var number)||number is <1 or >9999)return;
            choices.ItemsSource=db.SourceCandidates(show,number).Where(x=>x.Bound&&x.Verdict=="精确").ToArray();
            if(choices.Items.Count>0)choices.SelectedIndex=0;
            note.Text=choices.Items.Count==0?"请先在来源与分集绑定唯一精确的作品。":"";
        }
        void RunAction(Action action){
            try{action();}catch(Exception ex){note.Text=ex.Message;}
        }
        Explain("一次配置每个获准的 RSS / Atom 频道。仅准备队列和自动下载循环同时开启时按来源顺序刷新，每次成功后间隔 15 分钟。只存链接不会自动下载。");
        panel.Children.Add(new WrapPanel{Children={new Label{Content="季号"},season,choices}});
        Explain("公开 HTTPS 订阅地址（不含令牌或查询参数），频道标题须与所选作品一致。");
        panel.Children.Add(url);panel.Children.Add(links);panel.Children.Add(receiveFiles);
        var save=new Button{Content="保存或更新订阅",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(10,5,10,5)};
        panel.Children.Add(save);panel.Children.Add(note);panel.Children.Add(saved);
        var revoke=new Button{Content="撤销选中订阅",HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,8,0,0)};
        panel.Children.Add(revoke);
        season.TextChanged+=(_,_)=>RunAction(Reload);
        url.TextChanged+=(_,_)=>Reset();
        choices.SelectionChanged+=(_,_)=>{url.Clear();Reset();};
        save.Click+=(_,_)=>RunAction(()=>{
            if(choices.SelectedItem is not SourceCandidate hit||!Uri.TryCreate(url.Text.Trim(),UriKind.Absolute,out var target))
                throw new InvalidOperationException("请选择已绑定作品并填写完整地址。");
            db.SaveAutoFeed(hit,target,links.IsChecked==true,receiveFiles.IsChecked==true);
            url.Clear();Reset();Update();note.Text="订阅已保存；开启追踪和下载且有可信缺集后才会接收正片。";
        });
        revoke.Click+=(_,_)=>RunAction(()=>{
            if(saved.SelectedItem is not AutoFeedSubscription feed)
                throw new InvalidOperationException("请先选择订阅。");
            db.RevokeAutoFeed(feed);Update();note.Text="已撤销；保留历史观察和本地素材。";
        });
        Reload();Update();return dialog;
    }
    bool joined;
    bool downloadWorking;
    internal CreatorWorkflowStageSnapshot[] WorkflowStages {
        get {
            var now=DateTimeOffset.UtcNow;
            bool watching=cycle is {IsCancellationRequested:false};
            bool receiving=accepting is {IsCancellationRequested:false};
            return [
                new("sourceWatch",watching?"watching":"stopped",watching,watching?null:false,
                    status.Text,now),
                new("download",!receiving?"stopped":downloadWorking?"checkingOrReceiving":"waiting",receiving,
                    downloadWorking,downloads.Text,now)
            ];
        }
    }
    internal bool CanStartDownloads=>cycle==null&&accepting==null&&AutomaticTail.Available();
    internal bool DownloadsRunning=>joined&&cycle is {IsCancellationRequested:false}&&accepting is {IsCancellationRequested:false};
    internal string? FlowFailure {get;private set;}
    string DescribeFailure(string stage,Exception error,bool integrated){
        if(!integrated)return stage+"已暂停："+error.Message;
        var issue=new CreatorFlowIssue(stage);
        string notice=$"{stage} · {issue.Explain(error)}（{issue.Code(error)}）。请查看运行记录。";
        FlowFailure??=notice;
        try{
            using var db=new Store(RuntimePaths.Database);
            db.RecordCreatorIssue(issue,error,false);
        }catch(Exception){ /* Retain the first failure in the panel even during a storage error. */ }
        return notice;
    }
    internal void StartDownloads(){
        if(CanStartDownloads){FlowFailure=null;_=Receive(true);}
    }
    async Task Receive(bool integrated=false){
        if(accepting!=null){accepting.Cancel();receive.IsEnabled=false;return;}
        using var cts=new CancellationTokenSource();
        accepting=cts;receive.Content="停止自动下载";const string tail="";
        try{
            using var db=new Store(RuntimePaths.Database);
            var state=db.Control();
            if(state.Intent!="simulation"||db.Dispatch().Mode!=WorkMode.Prepare){
                downloads.Text="请先在主窗配置媒体工具，选择「仅准备」并启动准备队列。本入口只对追踪且允许下载的番剧生效。";
                return;
            }
            if(integrated){
                if(cycle!=null){downloads.Text="请先停止独立查集，再启动自动接续。";return;}
                joined=true;
                _=Cycle(state.Generation);
            }else BeginWatching();
            readiness.Refresh(true);
            while(!cts.IsCancellationRequested){
                if(integrated){
                    if(!await OnlineWatchLoop.CheckPreparationAsync(state.Generation,db.Control,()=>db.Dispatch().Mode,
                        ()=>downloads.Text=Store.WatchQueueBusy,TimeSpan.FromSeconds(30),cts.Token))break;
                }else if(db.Control()!=state||db.Dispatch().Mode!=WorkMode.Prepare)break;
                downloads.Text="核对当前名单、首选来源和可信缺集…";
                bool received=false,reporting=true;
                var progress=new Progress<string>(message=>{
                    if(reporting&&accepting==cts&&!cts.IsCancellationRequested)downloads.Text=message;
                });
                try{
                    downloadWorking=true;
                    downloads.Text=await Task.Run(async ()=>{
                        if(!WatchNetworkState.Available())return "网络已断开，自动接收将在连接恢复后继续。";
                        Store connection;
                        try{connection=new Store(RuntimePaths.Database);}
                        catch(Exception error)when(integrated&&!cts.IsCancellationRequested&&LocalReadContention.IsTemporary(error)){
                            return Store.WatchQueueBusy;
                        }
                        using var owned=connection;
                        if(integrated){
                            string result=await connection.WatchDownloadCore(tail,
                                (request,t)=>WebViewPlayResolver.ResolveAsync(request,60,t),cts.Token,
                                progress:progress,expectedGeneration:state.Generation);
                            received=connection.WatchReceivedThisPass;
                            return result;
                        }
                        if(connection.Control()!=state)return "代次已失效。";
                        return await connection.AutoFeedTickAsync(tail,cts.Token);
                    },cts.Token);
                }catch(Exception ex)when(!cts.IsCancellationRequested&&WatchNetworkRecovery.Temporary(ex)){
                    downloads.Text="接收连接中断，保留已有进度，稍后按原计划重查。";
                }finally{reporting=false;downloadWorking=false;}
                RefreshProgress();
                // Only a committed download or handoff wakes the next episode.
                // Idle checks, rejected and rate-limited sources keep their backoff.
                await Task.Delay(TimeSpan.FromSeconds(received?2:30),cts.Token);
            }
            downloads.Text="主队列已停止或代次变化，自动下载结束。";
        }catch(OperationCanceledException){downloads.Text="自动下载已停止，已入队的任务仍保留。";}
        catch(Exception ex){downloads.Text=DescribeFailure("自动下载",ex,integrated);}
        finally{
            if(integrated){joined=false;cycle?.Cancel();}
            accepting=null;receive.IsEnabled=true;receive.Content="允许自动下载已授权附件";
        }
    }
    public void StopWork(){cycle?.Cancel();accepting?.Cancel();}
    long lastProgress;
    void RefreshProgress(){
        var now=Environment.TickCount64;
        if(!IsVisible||now-lastProgress<2500)return;
        lastProgress=now;
        Run(db=>Refresh(db));
    }
    public void BeginWatching(){if(cycle==null)_=Cycle();}
    async Task Cycle(long? generation=null){
        bool integrated=generation.HasValue;
        if(cycle!=null){cycle.Cancel();run.IsEnabled=false;return;}
        using var cts=new CancellationTokenSource();
        cycle=cts;run.Content="停止自动查集";
        status.Text="正在检查日历与已关联名单…";
        try{
            var progress=new Progress<string>(message=>{
                if(cycle!=cts)return;
                if(message.StartsWith(WatchNetworkRecovery.Prefix,StringComparison.Ordinal)){network.Text=message;return;}
                status.Text=message;
                if(message.Contains("下次"))RefreshProgress();
            });
            if(generation is {} expected)
                await OnlineWatchLoop.RunIntegratedAsync(RuntimePaths.Database,progress,cts.Token,expected);
            else await OnlineWatchLoop.RunAsync(RuntimePaths.Database,progress,cts.Token);
            status.Text="查集循环已结束，检查主队列的运行模式。";
        }catch(OperationCanceledException){status.Text="自动查集已停止，保留下次检查时间。";}
        catch(Exception e){status.Text=DescribeFailure("自动查集",e,integrated);}
        finally{
            if(integrated)accepting?.Cancel();
            network.Text="";
            cycle=null;run.Content="启动自动查集";run.IsEnabled=true;if(IsLoaded)Run(db=>Refresh(db));
        }
    }
}
