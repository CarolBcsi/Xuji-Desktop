using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class BangumiPanel : UserControl {
    public event Action<string>? SelectedShow;
    public event Action<string>? OnlineFollow;

    static readonly string[] Days=["未定","周一","周二","周三","周四","周五","周六","周日"];
    internal static string ShowLabel(ShowRow row,BangumiEntry? entry){
        string title=entry is {Chinese.Length:>0}?entry.Chinese:row.Local!=""?row.Local:row.Site;
        return entry==null?$"{title} · 待关联":$"{title} · #{entry.Id}";
    }
    sealed record LocalShow(ShowRow Row,BangumiEntry? Entry){
        public string Label=>ShowLabel(Row,Entry)+(Row.Tracking?"":" · 未追踪");
    }
    sealed record CalendarRow(BangumiEntry Entry,string Key,string Match){
        public string Day=>Days[Entry.Weekday];
        public string Year=>Entry.Year==0?"—":Entry.Year.ToString();
    }
    readonly ComboBox library=new(){Name="BgmLibrary",Width=275,DisplayMemberPath="Label",IsTextSearchEnabled=true};
    readonly ComboBox day=new(){Name="BgmWeekday",Width=105,ItemsSource=new[]{"全部星期"}.Concat(Days),SelectedIndex=0};
    readonly TextBox keyword=new(){Name="BgmKeyword",Width=205,MaxLength=256,ToolTip="输入中文、原名或条目 ID"};
    readonly CheckBox candidates=new(){Name="BgmCandidates",Content="只看名称候选",VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock current=new(){Name="BgmBinding",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock status=new(){Name="BgmStatus",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock count=new(){VerticalAlignment=VerticalAlignment.Center};
    readonly Button import=new(){Name="BgmImport",Content="导入本地 JSON"};
    readonly Button online=new(){Name="BgmOnline",Content="更新 Bangumi 日历",ToolTip="只请求 api.bgm.tv 公开日历；不发送番库或账号。"};
    readonly CheckBox latest=new(){Name="BgmLatest",Content="仅本次在线日历",IsEnabled=false};
    readonly Button follow=new(){Name="BgmFollow",Content="追踪所选并搜索",IsEnabled=false};
    readonly Button bind=new(){Name="BgmBind",Content="关联所选条目"};
    readonly Button unbind=new(){Name="BgmUnbind",Content="解除关联"};
    readonly Button week=new(){Name="BgmWeek",Content="整周追番…"};
    readonly Button search=new(){Name="BgmSearch",Content="去多源搜索"};
    readonly DataGrid grid=new(){Name="BgmRows",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single};
    BangumiEntry[] entries=[];
    Dictionary<int,string> owners=[];
    HashSet<int> onlineIds=[];
    CancellationTokenSource? fetching;
    CalendarRow[] rows=[];
    int? subject;
    bool loading;

    public BangumiPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var item in new FrameworkElement[]{library,day,keyword,candidates,current,status,import,bind,unbind,search,week,grid,online,latest,follow})
            RegisterName(item.Name,item);
        var root=new DockPanel{Background=SourceUi.Canvas};
        var top=new StackPanel();
        count.Foreground=current.Foreground=status.Foreground=SourceUi.Secondary;
        top.Children.Add(SourceUi.Heading("\uE787","找番与关联",count));
        static WrapPanel Line(params FrameworkElement[] items){
            var line=new WrapPanel();
            foreach(var item in items){
                item.VerticalAlignment=VerticalAlignment.Center;
                item.Margin=new Thickness(0,3,10,4);
                line.Children.Add(item);
            }
            return line;
        }
        var refresh=new Button{Content="重读本机"};
        var subjects=new Button{Name="BgmSubjectSearch",Content="备选追踪…",ToolTip="按番名、编号或 Bangumi 网址添加任意产地的动画和三次元作品。"};
        var japan=new Button{Name="BgmJapanSeason",Content="日本当季…"};
        RegisterName(japan.Name,japan);
        japan.Click+=(_,_)=>Run(()=>{
            if(fetching!=null)throw new InvalidOperationException("请先等待日历更新完成。");
            var dialog=new JapanSeasonWindow{Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            latest.IsChecked=false;candidates.IsChecked=false;day.SelectedIndex=0;keyword.Clear();
            Refresh();
            library.SelectedItem=library.Items.OfType<LocalShow>().FirstOrDefault(x=>x.Row.Id==dialog.SavedShow);
            grid.SelectedItem=rows.FirstOrDefault(x=>x.Entry.Id==dialog.SavedId);
            if(grid.SelectedItem!=null)grid.ScrollIntoView(grid.SelectedItem);
            status.Text=dialog.Result;
        });
        RegisterName(subjects.Name,subjects);
        subjects.Click+=(_,_)=>Run(()=>{
            if(fetching!=null)throw new InvalidOperationException("请先等待日历更新完成。");
            var selected=library.SelectedItem as LocalShow;
            var dialog=new SubjectSearchWindow(keyword.Text,selected?.Row.Id){Owner=Window.GetWindow(this)};
            if(dialog.ShowDialog()!=true)return;
            latest.IsChecked=false;candidates.IsChecked=false;day.SelectedIndex=0;keyword.Clear();
            Refresh();
            library.SelectedItem=library.Items.OfType<LocalShow>().FirstOrDefault(x=>x.Row.Id==dialog.SavedShow);
            grid.SelectedItem=rows.FirstOrDefault(x=>x.Entry.Id==dialog.SavedId);
            if(grid.SelectedItem!=null)grid.ScrollIntoView(grid.SelectedItem);
            status.Text=dialog.Result;
        });
        SourceUi.Primary(online);
        japan.ToolTip="按年份和季度查看日本动画、特摄和剧场版条目。";
        follow.ToolTip="选定下方的 Bangumi 条目并核对作品。新增追踪后仍需在「我的追番」设置下载和投稿。";
        search.ToolTip="按所选本地番剧的关联和季号，转到「搜索与核对」。";
        top.Children.Add(Line(online,japan,subjects,follow));
        top.Children.Add(Line(SourceUi.Search(keyword,"番名或 Bangumi ID"),day,latest,candidates));
        var pending=new Button{Content="核对待关联名单…",Padding=new Thickness(8,4,8,4)};
        pending.Click+=(_,_)=>Run(()=>{
            if(new BangumiReviewWindow{Owner=Window.GetWindow(this)}.ShowDialog()==true)
                Refresh("已关联勾选条目，保留原开关。");
        });
        top.Children.Add(Line(new TextBlock{Text="本地番剧",Foreground=SourceUi.Secondary},library,bind,unbind,search));
        library.ToolTip="先选已有的本地番剧，再选下表中同一季的 Bangumi 条目。";
        bind.ToolTip="核对作品和季度，确认后将两条记录关联。";
        unbind.ToolTip="先核对当前关联，确认后再解除。";
        top.Children.Add(current);
        top.Children.Add(SourceUi.More("待关联名单、整周追番与本机导入",Line(pending,week,refresh,import)));
        var actions=new ScrollViewer{Content=SourceUi.Card(top),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        root.SizeChanged+=(_,e)=>{
            library.Width=e.NewSize.Width<706?215:275;
            actions.MaxHeight=Math.Max(85,e.NewSize.Height-158);
        };
        DockPanel.SetDock(actions,Dock.Top);root.Children.Add(actions);
        status.Margin=new Thickness(0,7,0,0);
        DockPanel.SetDock(status,Dock.Bottom);root.Children.Add(status);
        foreach(var (label,path,width) in new[]{("提示","Match",93),("星期","Day",65),("年份","Year",65),
                ("中文名","Entry.Chinese",0),("原名","Entry.Name",0),("Bangumi ID","Entry.Id",106)})
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(path),
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),MinWidth=52});
        root.Children.Add(SourceUi.List(grid,"没有匹配的日历条目。请调整筛选条件或更新 Bangumi 日历。"));Content=root;
        Loaded+=(_,_)=>Reload();
        Unloaded+=(_,_)=>fetching?.Cancel();
        online.Click+=async (_,_)=>await UpdateOnline();
        latest.Click+=(_,_)=>Filter();
        follow.Click+=(_,_)=>Run(Follow);
        week.Click+=(_,_)=>Run(()=>{new WeekWindow(){Owner=Window.GetWindow(this)}.ShowDialog();Refresh();});
        refresh.Click+=(_,_)=>Run(()=>Refresh());
        import.Click+=async (_,_)=>await Import();
        library.SelectionChanged+=(_,_)=>{if(!loading)Run(SelectShow);};
        day.SelectionChanged+=(_,_)=>Filter();
        keyword.TextChanged+=(_,_)=>Filter();
        candidates.Click+=(_,_)=>Filter();
        grid.SelectionChanged+=(_,_)=>Buttons();
        bind.Click+=(_,_)=>Run(()=>Change(true));
        unbind.Click+=(_,_)=>Run(()=>Change(false));
        search.Click+=(_,_)=>Run(()=>{if(library.SelectedItem is LocalShow show)SelectedShow?.Invoke(show.Row.Id);});
    }
    internal void Reload(){if(fetching==null)Run(()=>Refresh());}
    void Run(Action action){
        try{action();}
        catch(Exception e){status.Text="操作未完成："+e.Message;}
    }
    void Refresh(string message=""){
        var selected=(library.SelectedItem as LocalShow)?.Row.Id;
        loading=true;
        try{
            using var db=new Store(RuntimePaths.Database);
            entries=db.BangumiEntries();
            owners=db.BangumiOwners();
            var bindings=owners.ToDictionary(x=>x.Value,x=>x.Key);
            var subjects=entries.ToDictionary(x=>x.Id);
            var flags=db.LibraryFlags();
            var shows=db.Shows().Where(x=>!Store.IsOfflineSample(x)&&!flags.GetValueOrDefault(x.Id).Removed)
                .OrderByDescending(x=>x.Tracking).Select(x=>new LocalShow(x,subjects.GetValueOrDefault(bindings.GetValueOrDefault(x.Id)))).ToArray();
            library.ItemsSource=shows;
            library.SelectedItem=shows.FirstOrDefault(x=>x.Row.Id==selected);
        }finally{loading=false;}
        SelectShow();
        if(message!="")status.Text=message;
    }
    void SelectShow(){
        subject=null;
        string[] names=[];
        var selected=library.SelectedItem as LocalShow;
        var show=selected?.Row;
        current.Text="选中日历条目可追踪新番。关联已有番剧前，请核对年份和季度。";
        if(show!=null){
            subject=selected?.Entry?.Id;
            names=[show.Site,show.Local,..Store.AliasNames(show.Aliases),..Store.AliasNames(show.Aliases,"localAliases")];
            var linked=selected?.Entry;
            current.Text=linked==null?"尚未关联 · 请选择下方条目，核对后手动关联。":
                $"已关联：{linked.Chinese} {linked.Name} · #{linked.Id} · {Days[linked.Weekday]}";
        }
        var keys=names.Select(SourceMatching.Normalize).Where(x=>x!="").ToHashSet();
        rows=entries.Select(x=>{
            var a=SourceMatching.Normalize(x.Chinese);
            var b=SourceMatching.Normalize(x.Name);
            bool near=keys.Any(k=>a!=""&&(a.Contains(k)||k.Contains(a))||b!=""&&(b.Contains(k)||k.Contains(b)));
            string label=x.Id==subject?"已关联":owners.ContainsKey(x.Id)?"已有归属":keys.Contains(a)||keys.Contains(b)?"同名候选":near?"近似候选":"";
            return new CalendarRow(x,$"{a}\n{b}\n{x.Id}",label);
        }).OrderBy(x=>x.Match switch{"已关联"=>0,"同名候选"=>1,"近似候选"=>2,_=>3}).ToArray();
        candidates.IsEnabled=show!=null;
        if(show==null)candidates.IsChecked=false;
        Filter();
        status.Text=entries.Length==0?"可在线更新公开日历，或导入本地名单 JSON（最多 8 MiB）。":"停止队列后可新增或关联。下载和投稿开关在「我的追番」设置。";
    }
    void Filter(){
        var key=SourceMatching.Normalize(keyword.Text);
        var matches=rows.Where(x=>(day.SelectedIndex<=0||x.Entry.Weekday==day.SelectedIndex-1)
            &&(latest.IsChecked!=true||onlineIds.Contains(x.Entry.Id))
            &&(candidates.IsChecked!=true||x.Match is "已关联" or "同名候选" or "近似候选")
            &&x.Key.Contains(key,StringComparison.Ordinal)).ToArray();
        if(grid.ItemsSource is not CalendarRow[] visible||!visible.SequenceEqual(matches)){
            grid.SelectedItem=null;
            grid.ItemsSource=matches;
        }
        count.Text=$"{matches.Length} / {entries.Length} 条";
        Buttons();
    }
    void Buttons(){
        search.IsEnabled=library.SelectedItem!=null;
        var row=grid.SelectedItem as CalendarRow;
        bool known=row!=null&&owners.ContainsKey(row.Entry.Id);
        follow.Content=known?"联网更新已关联番剧":"追踪并联网查集";
        follow.IsEnabled=fetching==null&&row!=null;
        bind.IsEnabled=fetching==null&&search.IsEnabled&&subject==null&&row!=null&&!known;
        unbind.IsEnabled=search.IsEnabled&&subject!=null;
    }
    void Follow(){
        if(grid.SelectedItem is not CalendarRow row)return;
        var entry=row.Entry;
        if(!owners.TryGetValue(entry.Id,out var id)){
            if(MessageBox.Show(Window.GetWindow(this),
                $"{entry.Chinese} {entry.Name} · #{entry.Id}\n{row.Year} · {row.Day}\n加入番库并开启追踪？不会开启下载、投稿或修改已有番剧。",
                "确认追踪",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            using var db=new Store(RuntimePaths.Database);
            id=db.TrackBangumi(entry);
        }
        Refresh();
        if(owners.GetValueOrDefault(entry.Id)!=id||
            library.Items.OfType<LocalShow>().FirstOrDefault(s=>s.Row.Id==id) is not {} target)
            throw new InvalidOperationException("关联已变化或已移出番库，请先复核。");
        library.SelectedItem=target;
        SelectedShow?.Invoke(id);
        OnlineFollow?.Invoke(id);
    }
    async Task UpdateOnline(){
        if(fetching!=null){fetching.Cancel();return;}
        using var source=new CancellationTokenSource();
        fetching=source;
        online.Content="取消更新";
        import.IsEnabled=false;
        Buttons();
        status.Text="正在读取 Bangumi 公开日历…";
        try{
            var batch=await BangumiOnline.FetchAsync(source.Token);
            source.Token.ThrowIfCancellationRequested();
            if(!IsLoaded)return;
            using var db=new Store(RuntimePaths.Database);
            db.SaveBangumiCalendar(batch);
            if(db.Control().Intent=="stopped")db.BangumiWatchlist(true);
            onlineIds=batch.Select(x=>x.Id).ToHashSet();
            latest.IsEnabled=true;latest.IsChecked=true;
            keyword.Clear();day.SelectedIndex=0;candidates.IsChecked=false;
            Refresh($"已更新 Bangumi 日历 · {DateTime.Now:HH:mm} · {batch.Length} 部。保留本机历史，改期的每周观察须重新确认。");
        }catch(OperationCanceledException){status.Text="更新已取消。";}
        catch(Exception e){status.Text="更新未完成："+e.Message;}
        finally{
            fetching=null;
            online.Content="更新 Bangumi 日历";
            import.IsEnabled=true;
            Buttons();
        }
    }
    void Change(bool attach){
        if(library.SelectedItem is not LocalShow show)return;
        var item=attach?(grid.SelectedItem as CalendarRow)?.Entry:entries.FirstOrDefault(x=>x.Id==subject);
        if(item==null)return;
        var action=attach?"关联":"解除关联";
        if(MessageBox.Show(Window.GetWindow(this),$"番库：{show.Label}\nBangumi：{item.Chinese} {item.Name} · #{item.Id}\n确认{action}？",
            "核对番剧及季度",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        using var db=new Store(RuntimePaths.Database);
        if(db.BangumiFor(show.Row.Id)!=subject)throw new InvalidOperationException("关联已变化，请刷新。");
        if(attach)db.BindBangumi(show.Row.Id,item.Id);else db.UnbindBangumi(show.Row.Id);
        Refresh($"已{action} · {show.Label} / #{item.Id}");
    }
    static BangumiEntry[] Read(string file){
        var path=Path.GetFullPath(file);
        if(path.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)
            ||!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择本机 JSON 文件。");
        var parts=new Stack<string>();
        for(var p=path;!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))parts.Push(p);
        foreach(var part in parts)
            if(File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))throw new IOException("不读取链接或重解析路径。");
        using var stream=File.OpenRead(path);
        if(stream.Length is 0 or >8*1024*1024)throw new InvalidDataException("请选择非空、8 MiB 以内的 JSON 文件。");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),true);
        return BangumiCalendar.Parse(reader.ReadToEnd());
    }
    async Task Import(){
        try{
            var picker=new OpenFileDialog{Title="选择本机 Bangumi 名单",Filter="日历或名单|*.json",AddToRecent=false,
                DereferenceLinks=false,CheckFileExists=false,CheckPathExists=false};
            if(picker.ShowDialog(Window.GetWindow(this))!=true)return;
            var path=picker.FileName;
            IsEnabled=false;
            status.Text="正在核对名单…";
            var batch=await Task.Run(()=>Read(path));
            if(!IsLoaded)return;
            using var db=new Store(RuntimePaths.Database);
            db.SaveBangumiCalendar(batch);
            latest.IsChecked=false;
            keyword.Clear();day.SelectedIndex=0;candidates.IsChecked=false;
            Refresh($"已核对 {batch.Length} 条，保留已有名单及关联。改期的每周观察须重新确认，每日观察不变。");
        }catch(Exception e){status.Text="导入未完成："+e.Message;}
        finally{IsEnabled=true;}
    }
}
