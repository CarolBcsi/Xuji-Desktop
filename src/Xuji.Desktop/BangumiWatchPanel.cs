using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class BangumiWatchPanel:UserControl {
    public event Action<string>? SelectedShow;
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly TextBlock network=new(){Name="WatchNetworkStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,0,5,0)};
    readonly TextBlock count=new(){Name="WatchCounts",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,3,5,5)};
    readonly Button run=new(){Content="启动自动查集",Name="WatchRun"};
    readonly Button receive=new(){Content="允许自动下载已授权附件",Name="WatchReceive",Margin=new Thickness(4)};
    readonly TextBlock downloads=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5)};
    readonly DownloadReadinessBar readiness;
    CancellationTokenSource? accepting;
    readonly ComboBox holds=new(){Width=155};
    readonly WrapPanel pausedHosts=new();
    readonly TextBox query=new(){Name="WatchFilter",Width=204,Padding=new Thickness(5),MaxLength=200,
        ToolTip="搜索中文名、原名、别名或 Bangumi ID，支持 #编号。"};
    readonly ComboBox scope=new(){Name="WatchScope",Width=135,VerticalAlignment=VerticalAlignment.Center,
        ItemsSource=new[]{"全部作品","追踪中","只开追踪","已开下载","已开投稿","待关联 Bangumi","追踪且未开投稿","审核或迁移限制","未追踪"},
        SelectedIndex=0,ToolTip="按当前生效的开关筛选。已开下载仍需核对关联、来源和画质。待关联包括手填作品。"};
    readonly TextBlock selectedCount=new(){Name="WatchSelection",Foreground=SourceUi.Accent,
        FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,8,0)};
    readonly DataGrid table=new(){Name="WatchLibrary",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,RowHeight=34,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended};
    CancellationTokenSource? cycle;
    bool initialized;
    Row[] rows=[];
    sealed record Row(BangumiWatchRow Item,string Result,string Due,WatchCount? Stats,string SearchTerms){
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
            8=>!Track,_=>true
        };
        public bool CanChange(string key,bool value)=>key switch{
            "tracking"=>CanTrack&&Track!=value,
            "download"=>CanDownload&&Download!=value,
            "upload"=>CanUpload&&Upload!=value,
            _=>false
        };
        public string Seen=>Stats is not {Episodes:>0}?"—":$"{Stats.Episodes} / {Stats.Latest}";
        public string Gaps=>Stats is {Gaps:>0}?Stats.Gaps.ToString():"—";
        public string Progress=>Stats==null?"—":$"{Stats.Attachments} / {Stats.Received} / {Stats.Rendered}";
    }
    public BangumiWatchPanel(){
        var root=new DockPanel{Background=SourceUi.Canvas};Content=root;
        var header=new StackPanel();
        var operations=new WrapPanel();
        var filters=new WrapPanel();
        var switches=new WrapPanel();
        readiness=new(()=>(AutomaticTail.Available(),accepting!=null,cycle!=null),()=>DownloadsRunning);
        count.Foreground=SourceUi.Secondary;count.FontSize=13;count.VerticalAlignment=VerticalAlignment.Center;
        SourceUi.AccentText(selectedCount);
        header.Children.Add(SourceUi.Heading("\uE8F1","追番与权限",count));
        header.Children.Add(readiness);
        count.ToolTip="统计全库开关。关闭追踪会保留下载偏好，暂停下载并关闭投稿。重新开启追踪不会恢复投稿。";
        header.Children.Add(filters);header.Children.Add(operations);
        filters.Children.Add(SourceUi.Search(query,"番名或 Bangumi ID"));
        System.Windows.Automation.AutomationProperties.SetName(scope,"筛选追踪、下载、投稿和关联状态");
        filters.Children.Add(scope);scope.Margin=new Thickness(0,0,5,0);
        var subjects=new Button{Name="WatchSubjectSearch",Content="搜番 / 季度新作…",Margin=new Thickness(4),Padding=new Thickness(8,4,8,4),
            ToolTip="公开搜索动画和三次元作品，选中未映射的原名单行后可直接关联。"};
        var japan=new Button{Name="WatchJapanSeason",Content="日本当季…",Margin=new Thickness(4),Padding=new Thickness(8,4,8,4)};
        filters.Children.Add(japan);
        japan.Click+=(_,_)=>Run(db=>{
            var dialog=new JapanSeasonWindow{Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            scope.SelectedIndex=0;query.Clear();Refresh(db);table.UnselectAll();
            table.SelectedItem=rows.FirstOrDefault(x=>x.Item.Show==dialog.SavedShow&&x.Item.Subject==dialog.SavedId);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=dialog.Result;
        });
        SourceUi.Primary(subjects);filters.Children.Add(subjects);
        var cover=new Button{Name="WatchCover",Content="查看 / 下载封面…",Margin=new Thickness(4),
            Padding=new Thickness(8,4,8,4),ToolTip="选择已关联 Bangumi 的条目。新合集使用 Bangumi 封面，视频封面从成片抽帧。"};
        operations.Children.Add(cover);
        cover.Click+=async (_,_)=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not Row row||row.Item.Subject<=0){
                status.Text="请选中一部带 Bangumi 编号的作品。";return;
            }
            cover.IsEnabled=false;
            try{await ShowCover(row.Item);}
            catch(OperationCanceledException){status.Text="封面下载超时或已取消。";}
            catch(Exception e){status.Text="封面获取失败 · "+e.Message;}
            finally{cover.IsEnabled=true;}
        };
        subjects.Click+=(_,_)=>Run(db=>{
            var row=table.SelectedItems.Count==1?table.SelectedItem as Row:null;
            var dialog=new SubjectSearchWindow(query.Text,row?.Item.Show){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            scope.SelectedIndex=0;query.Clear();
            Refresh(db);
            table.UnselectAll();
            table.SelectedItem=rows.FirstOrDefault(x=>x.Item.Show==dialog.SavedShow&&x.Item.Subject==dialog.SavedId);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=dialog.Result;
        });
        Act(operations,"手填番名…",db=>{
            var dialog=new ManualTrackingWindow(query.Text){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            scope.SelectedIndex=0;query.Clear();Refresh(db);table.UnselectAll();
            var added=dialog.Added.ToHashSet();
            foreach(var row in rows.Where(x=>added.Contains(x.Item.Show)))table.SelectedItems.Add(row);
            if(table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
            status.Text=$"已手填追踪 {added.Count} 部。下载和投稿未开启，可选中一部后通过搜番关联 Bangumi。";
        });
        var extras=new WrapPanel();
        Act(extras,"导入核对名单…",db=>{
            var file=new Microsoft.Win32.OpenFileDialog{Filter="核对名单 (*.json)|*.json"};
            if(file.ShowDialog(Window.GetWindow(this))!=true)return;
            if(new System.IO.FileInfo(file.FileName).Length>1048576)throw new InvalidOperationException("名单超过 1 MiB。");
            var json=System.IO.File.ReadAllText(file.FileName);
            if(MessageBox.Show(Window.GetWindow(this),"确认导入已核对的 Bangumi 关联？已有绑定与追踪、下载、投稿开关保持不变。","导入核对名单",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            int added=db.ImportReviewedBindings(json);
            Refresh(db);
            status.Text=$"新增 {added} 条 Bangumi 关联，已有绑定未改动。";
        });
        var actions=new ScrollViewer{Content=SourceUi.Card(header),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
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
        root.SizeChanged+=(_,_)=>Resize();
        notices.SizeChanged+=(_,_)=>Resize();
        DockPanel.SetDock(actions,Dock.Top);root.Children.Add(actions);
        DockPanel.SetDock(notices,Dock.Bottom);root.Children.Add(notices);
        root.Children.Add(SourceUi.List(table,"暂无匹配的追番。清除筛选或通过「日本当季」「搜番」添加作品。"));
        void Toggle(string caption,string key,string value,string enabled){
            var cell=new FrameworkElementFactory(typeof(CheckBox));
            SourceUi.Toggle(cell);
            cell.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            cell.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            cell.SetBinding(CheckBox.IsCheckedProperty,new Binding(value){Mode=BindingMode.OneWay});
            cell.SetBinding(IsEnabledProperty,new Binding(enabled){Mode=BindingMode.OneWay});
            cell.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,new Binding("Item.Name"){StringFormat=caption+" {0}"});
            cell.SetValue(ToolTipProperty,key switch{
                "tracking"=>"关闭追踪会暂停下载、保留下载偏好并关闭投稿。",
                "download"=>"关闭下载会同时关闭投稿。已关联 Bangumi 的番剧才可进入全流程。",
                _=>"只设置投稿开关。启动全流程后仍须核对账号、分区、成片和回执。"
            });
            cell.AddHandler(CheckBox.ClickEvent,new RoutedEventHandler((sender,e)=>{
                if(sender is not CheckBox {DataContext:Row row} box)return;
                var requested=box.IsChecked==true;
                try{Run(db=>Change(db,key,requested,row.Item));}
                finally{box.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();}
            }));
            table.Columns.Add(new DataGridTemplateColumn{Header=caption,Width=55,MinWidth=50,CellTemplate=new DataTemplate{VisualTree=cell}});
        }
        Toggle("追踪","tracking","Track","CanTrack");
        Toggle("下载","download","Download","CanDownload");
        Toggle("投稿","upload","Upload","CanUpload");
        var history=new CheckBox{Name="WatchHistory",Content="详情与历史",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(8,0,2,0)};
        var extraColumns=new List<DataGridColumn>();
        foreach(var (label,path,size) in new[]{("番名","Item.Name",215),("Bangumi ID","Subject",104),("关联状态","Item.Status",115),
                ("更新结果","Result",205),("星期","Day",53),("已见 / 最高","Seen",94),("下次检查","Due",111),
                ("已报缺口","Gaps",83),("附件 / 接收 / 出片记录","Progress",163)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(path)));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(6,0,4,0)));
            string? help=path switch{
                "Progress"=>"订阅附件、接收和队列出片的历史记录，实际本地存量见「全名单更新对照」。",
                "Gaps"=>"缺集清单中尚未接收的已知缺口。横线表示暂无记录，不能据此判断完结。",
                "Seen"=>"来自来源分集和已核清单，按季、集去重。横线表示暂无记录。",
                _=>null
            };
            var column=new DataGridTextColumn{Header=label,Width=path=="Result"?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(size),
                MinWidth=path switch{"Result"=>185,"Item.Name"=>141,_=>size},ElementStyle=style,Binding=new Binding(path){Mode=BindingMode.OneWay}};
            if(help!=null){
                var text=new FrameworkElementFactory(typeof(TextBlock));
                text.SetValue(TextBlock.TextProperty,label);text.SetValue(ToolTipProperty,help);
                column.HeaderTemplate=new DataTemplate{VisualTree=text};
            }
            if(path is "Gaps" or "Progress"){
                column.Visibility=Visibility.Collapsed;
                extraColumns.Add(column);
            }
            table.Columns.Add(column);
        }
        table.FrozenColumnCount=4;
        void FitColumns(){
            bool all=history.IsChecked==true;
            double width=table.ActualWidth;
            double name=width<850?160:width<1020?190:215;
            if(table.Columns[3].Width.Value!=name)table.Columns[3].Width=new DataGridLength(name);
            table.Columns[7].Visibility=all||width>=820?Visibility.Visible:Visibility.Collapsed;
            table.Columns[8].Visibility=all||width>=975?Visibility.Visible:Visibility.Collapsed;
            table.Columns[9].Visibility=all||width>=1110?Visibility.Visible:Visibility.Collapsed;
            foreach(var column in extraColumns)column.Visibility=all?Visibility.Visible:Visibility.Collapsed;
        }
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
        Act(filters,"来源与分集",db=>{
            if(table.SelectedItems.Count!=1||table.SelectedItem is not Row row||row.Item.Show=="")throw new InvalidOperationException("请只选中一部番剧。");
            SelectedShow?.Invoke(row.Item.Show);
        });
        var more=new StackPanel();
        more.Children.Add(selection);
        more.Children.Add(switches);
        more.Children.Add(extras);
        var advanced=SourceUi.More("批量开关、关联和订阅",more);advanced.Name="WatchExtras";
        void SelectionSummary(){
            int n=table.SelectedItems.Count;
            advanced.Header="批量开关、关联和订阅"+(n==0||advanced.IsExpanded?"":$"    ·    已选 {n} 部");
            selectedCount.Text=$"已选 {n} / {table.Items.Count} 部";
            selectAll.IsEnabled=table.Items.Count>n;
            clear.IsEnabled=n>0;
            reset.IsEnabled=scope.SelectedIndex!=0||query.Text.Trim().Length>0;
            if(!advanced.IsExpanded)return;
            foreach(var (key,value,button) in batch){
                int targets=table.SelectedItems.Cast<Row>().Count(row=>row.CanChange(key,value));
                button.IsEnabled=targets>0;
                button.ToolTip=$"仅更改选中且可操作的 {targets} 部，跳过未变化或受限条目。";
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
        header.Children.Add(pausedHosts);header.Children.Add(advanced);
        run.Padding=new Thickness(12,4,12,4);
        operations.Children.Add(run);
        var media=new WrapPanel();more.Children.Add(media);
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
        pausedHosts.Children.Add(new Label{Content="暂停站点"});pausedHosts.Children.Add(holds);
        Act(pausedHosts,"复核后恢复",db=>{
            if(holds.SelectedItem is not string host)throw new InvalidOperationException("请选择暂停的站点。");
            db.ReviewOnlineWatchHold(host);Refresh(db);
        });
        run.Click+=async (_,_)=>{var task=Cycle();readiness.Refresh(true);await task;};
        query.TextChanged+=(_,_)=>Filter();
        scope.SelectionChanged+=(_,_)=>Filter();
        Loaded+=(_,_)=>{
            if(!initialized){
                initialized=true;
                if(Window.GetWindow(this) is {} owner)owner.Closed+=(_,_)=>{cycle?.Cancel();accepting?.Cancel();};
            }
            Reload();
        };
    }
    async Task ShowCover(BangumiWatchRow item){
        using(var db=new Store(RuntimePaths.Database)){
            db.CheckSubjectSearch();
            if(db.OnlineWatchHolds().Concat(db.FeedPauses().Select(p=>p.Host)).Contains("lain.bgm.tv",StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("封面站点已暂停。");
        }
        status.Text=$"正在下载《{item.Name}》封面…";
        var bytes=await BangumiCover.DownloadAsync(item.Subject);
        if(!IsLoaded||Window.GetWindow(this) is not {} owner)return;
        using var stream=new System.IO.MemoryStream(bytes);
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
        var preview=new Window{Owner=owner,Title=$"{item.Name} · Bangumi #{item.Subject}",Content=panel,
            Width=Math.Min(580,SystemParameters.WorkArea.Width),Height=Math.Min(800,SystemParameters.WorkArea.Height),
            WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var save=new Button{Content="另存原图…",Margin=new Thickness(0,8,0,0),Padding=new Thickness(12,6,12,6)};
        SourceUi.Dialog(preview);SourceUi.Primary(save);
        var note=new TextBlock{Text=$"{size.Width} × {size.Height} · 合集优先使用 Bangumi 封面，视频封面从成片抽帧。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(save,Dock.Bottom);panel.Children.Add(save);
        DockPanel.SetDock(note,Dock.Bottom);panel.Children.Add(note);
        panel.Children.Add(new Image{Source=frame,Stretch=System.Windows.Media.Stretch.Uniform});
        save.Click+=(_,_)=>{
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName=$"Bangumi-{item.Subject}.jpg",Filter="JPEG 图片|*.jpg",OverwritePrompt=true};
            if(dialog.ShowDialog(preview)!=true)return;
            try{System.IO.File.WriteAllBytes(dialog.FileName,bytes);note.Text="原图已保存至 "+dialog.FileName;}
            catch(Exception e){note.Text="保存失败 · "+e.Message;}
        };
        status.Text=$"已获取《{item.Name}》封面。";
        preview.ShowDialog();
    }
    void Run(Action<Store> action){
        try{using var db=new Store(RuntimePaths.Database);action(db);}
        catch(Exception e){status.Text=e.Message;}
    }
    void Change(Store db,string key,bool enabled,BangumiWatchRow? single=null){
        if(db.Control().Intent!="stopped"&&enabled)throw new InvalidOperationException("增加权限前请先停止主队列，关闭权限不受限。");
        BangumiWatchRow[] chosen=single!=null?[single]:table.SelectedItems.Cast<Row>()
            .Where(r=>r.CanChange(key,enabled)).Select(r=>r.Item).ToArray();
        int skipped=single==null?table.SelectedItems.Count-chosen.Length:0;
        if(chosen.Length==0)throw new InvalidOperationException("选中作品的开关已符合要求或暂不可更改。");
        if(single==null&&table.SelectedItems.Count>1){
            var action=(enabled?"开启":"关闭")+(key=="tracking"?"追踪":key=="download"?"下载":"投稿");
            var effect=(key,enabled) switch{
                ("tracking",false)=>"同时暂停下载并关闭投稿，保留下载偏好。",
                ("tracking",true)=>"恢复原有下载偏好，投稿保持关闭。",
                ("download",false)=>"同时关闭投稿。",
                ("upload",true)=>"仅更改投稿权限。启动全流程后才会排片投稿。",
                _=>"仅更改选中作品的开关。"
            };
            var names=string.Join("、",chosen.Take(5).Select(x=>x.Name))+(chosen.Length>5?" 等":"");
            if(MessageBox.Show(Window.GetWindow(this),$"{action} {chosen.Length} 部，跳过未变化或受限的 {skipped} 部。\n{names}\n\n{effect}",
                "确认批量"+action,MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
        }
        int success=0;var issues=new List<string>();
        foreach(var item in chosen){
            try{
                db.SetWatchPermission(item,key,enabled);
                success++;
            }catch(Exception e){issues.Add(item.Name+"："+e.Message);}
        }
        Refresh(db);
        if(single!=null)readiness.Refresh(true);
        status.Text=$"已保存 {success} 部，跳过 {skipped} 部，失败 {issues.Count} 部。"+string.Join("　",issues.Take(2));
    }
    internal void Reload()=>Run(db=>Refresh(db));
    static string Outcome(BangumiWatchRow item,OnlineWatchStatus? state){
        if(!item.Tracking)return "未开启追踪";
        if(item.Subject==0)return "待关联 Bangumi";
        if(state==null)return "尚未查集";
        return WatchOutcome.Present(state.Status);
    }
    void Refresh(Store db,bool bind=false){
        var list=db.BangumiWatchlist(bind);
        var library=db.Shows().Where(x=>!Store.IsOfflineSample(x)).ToDictionary(x=>x.Id);
        var entries=db.BangumiEntries().ToDictionary(x=>x.Id);
        var counts=db.WatchCounts();
        var states=db.WatchStatuses().GroupBy(x=>(x.Show,x.Subject)).ToDictionary(g=>g.Key,g=>g.MaxBy(x=>x.Due)!);
        // Calendar-only candidates belong to the discovery tab. The library
        // contains one row per non-removed show, including unbound manual adds.
        rows=list.Where(x=>x.Show!=""&&x.Status!="已移出"&&library.ContainsKey(x.Show))
            .OrderByDescending(x=>x.Tracking).ThenBy(x=>x.Weekday==0?8:x.Weekday).ThenBy(x=>x.Name)
            .Select(item=>{
                var state=states.GetValueOrDefault((item.Show,item.Subject));
                var show=library[item.Show];
                var search=$"{item.Name}\n{entries.GetValueOrDefault(item.Subject)?.Name}\n{show.Site}\n{show.Local}\n{show.DisplayAliases}\n{item.Status}";
                var due=item.Tracking&&item.Subject!=0?state?.Due.ToLocalTime().ToString("MM-dd HH:mm"):null;
                return new Row(item,Outcome(item,state),due??"—",counts.GetValueOrDefault(item.Show),search);
            }).ToArray();
        var prior=holds.SelectedItem;
        holds.ItemsSource=db.OnlineWatchHolds();
        pausedHosts.Visibility=holds.Items.Count==0?Visibility.Collapsed:Visibility.Visible;
        if(prior!=null&&holds.Items.Contains(prior))holds.SelectedItem=prior;
        Filter();
        readiness.Refresh();
        if(bind)status.Text=$"本次新增关联 {rows.Count(x=>x.Item.Status=="本次关联")} 部，仍待核对 {rows.Count(x=>x.Item.Subject==0)} 部。开关不变。";
    }
    readonly Action selectionChanged;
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
                if(selected.Count>0)
                    foreach(var row in showing.Where(x=>selected.Contains(x.Item.Show)))table.SelectedItems.Add(row);
            }finally{refreshingSelection=false;}
        }
        selectionChanged();
        count.Text=$"显示 {showing.Length} / {rows.Length}　全库追踪 {rows.Count(r=>r.Track)} · 下载 {rows.Count(r=>r.Download)} · 投稿 {rows.Count(r=>r.Upload)} · 待关联 {rows.Count(r=>r.Track&&r.Item.Subject==0)}";
    }
    void ManageSubscriptions(Store db){
        if(table.SelectedItem is not Row row||row.Item.Show=="")
            throw new InvalidOperationException("请先选中已关联的番剧。");
        string show=row.Item.Show;
        var dialog=new Window{Title="自动订阅 · "+row.Item.Name,Owner=Window.GetWindow(this),
            Width=680,Height=510,MinHeight=350,MinWidth=460,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(18)};
        dialog.Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var season=new TextBox{Text="1",Width=55,Margin=new Thickness(8,0,8,0)};
        var choices=new ComboBox{MinWidth=250,DisplayMemberPath="Provider"};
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
        Reload();Update();dialog.ShowDialog();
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
                _=Cycle(true);
            }else BeginWatching();
            readiness.Refresh(true);
            while(!cts.IsCancellationRequested&&db.Control()==state&&db.Dispatch().Mode==WorkMode.Prepare){
                downloads.Text="核对当前名单、首选来源和可信缺集…";
                var progress=new Progress<string>(message=>{
                    if(accepting==cts&&!cts.IsCancellationRequested)downloads.Text=message;
                });
                try{
                    downloadWorking=true;
                    downloads.Text=await Task.Run(async ()=>{
                        if(!WatchNetworkState.Available())return "网络已断开，自动接收将在连接恢复后继续。";
                        using var connection=new Store(RuntimePaths.Database);
                        if(connection.Control()!=state)return "代次已失效。";
                        if(integrated)return await connection.WatchDownloadAsync(tail,
                            (request,t)=>WebViewPlayResolver.ResolveAsync(request,60,t),cts.Token,progress);
                        return await connection.AutoFeedTickAsync(tail,cts.Token);
                    },cts.Token);
                }catch(Exception ex)when(!cts.IsCancellationRequested&&WatchNetworkRecovery.Temporary(ex)){
                    downloads.Text="接收连接中断，保留已有进度，稍后按原计划重查。";
                }finally{downloadWorking=false;}
                RefreshProgress();
                await Task.Delay(TimeSpan.FromSeconds(30),cts.Token);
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
    async Task Cycle(bool integrated=false){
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
            await OnlineWatchLoop.RunAsync(RuntimePaths.Database,progress,cts.Token,integrated);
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
