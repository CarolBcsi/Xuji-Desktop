using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class LiveEpisodesPanel:UserControl {
    readonly ComboBox shows=new(){Name="LiveSeries",DisplayMemberPath="Label",MinWidth=100,MaxDropDownHeight=380};
    readonly TextBox search=new(){Name="LiveSearch",Width=162,MaxLength=150,ToolTip="搜索中文名、原名、别名或 Bangumi ID，支持 #编号。"};
    readonly ComboBox filter=new(){Name="LiveFilter",Width=113,ItemsSource=new[]{"全部集数","缺集线索","待核对","已入集","有原片","有出片","未见原片","已到排期","来源已见"},SelectedIndex=0};
    readonly Button refresh=new(){Name="RefreshLiveSeries",Content="刷新进度",Padding=new Thickness(14,5,14,5)};
    readonly ComboBox scope=new(){Name="LiveScope",Width=122,SelectedIndex=0,Margin=new Thickness(0,2,8,2),
        ItemsSource=new[]{"全部作品","有缺集线索","有待核对","缺集或待核对","已有入集记录"}};
    readonly Button previous=new(){Name="LivePreviousIssue",Content="上一部",ToolTip="上一部有缺集线索或待核对的作品"};
    readonly Button next=new(){Name="LiveNextIssue",Content="下一部",ToolTip="下一部有缺集线索或待核对的作品"};
    readonly Button copy=new(){Name="CopyLiveGaps",Content="复制缺集清单",
        ToolTip="复制当前作品范围内的全部缺集线索，不受下方单部集数筛选影响。"};
    readonly TextBlock rollup=new(){Name="LiveTotals",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
        Foreground=MediaSurface.Ink,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,12,2)};
    readonly TextBlock info=Line(),details=Line(),summary=Line(),empty=Line();
    readonly DataGrid grid=new(){Name="LiveRows",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        CanUserDeleteRows=false,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    readonly DispatcherTimer expiry=new();
    CancellationTokenSource? request;
    LiveEpisodeBook? book;
    long account;
    CreatorDirectory? directory;
    string selected="";
    int? selectedEpisode;
    bool changing;
    sealed record Series(LiveEpisodeShow Show,int Gaps,int Reviews,int Joined){
        public string Label=>Show.Label+(Gaps>0?$"   ·   缺 {Gaps} 集":"")+(Reviews>0?$"   ·   待核 {Reviews} 集":"");
        public bool Issue=>Gaps>0||Reviews>0;
    }
    Series[] all=[],visible=[];

    static TextBlock Line()=>new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3),VerticalAlignment=VerticalAlignment.Center};

    public LiveEpisodesPanel(){
        var dock=new DockPanel{Margin=new Thickness(14)};
        var head=new StackPanel();
        DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);
        AutomationProperties.SetName(search,"搜索片名或 Bangumi ID");
        AutomationProperties.SetName(shows,"选择追踪番剧");
        AutomationProperties.SetName(filter,"筛选分集状态");
        AutomationProperties.SetName(scope,"跨作品筛选");
        AutomationProperties.SetName(previous,"上一部有问题的作品");
        AutomationProperties.SetName(next,"下一部有问题的作品");
        MediaSurface.Highlight(refresh);
        var bar=new DockPanel{Margin=new Thickness(0,0,0,6)};
        DockPanel.SetDock(refresh,Dock.Right);refresh.Margin=new Thickness(10,0,0,0);
        bar.Children.Add(refresh);
        bar.Children.Add(new Label{Content="片名 / ID",Target=search,VerticalAlignment=VerticalAlignment.Center,
            Foreground=MediaSurface.Muted,Padding=new Thickness(0,0,9,0)});
        search.Margin=new Thickness(0,0,10,0);
        bar.Children.Add(search);bar.Children.Add(shows);
        info.FontSize=details.FontSize=13;
        info.Foreground=details.Foreground=MediaSurface.Muted;
        head.Children.Add(bar);
        foreach(var button in new[]{previous,next,copy}){
            button.Margin=new Thickness(0,2,7,2);button.Padding=new Thickness(9,4,9,4);button.IsEnabled=false;
        }
        allShows.Margin=previous.Margin;allShows.Padding=previous.Padding;
        allShows.Click+=(_,_)=>{SetFocus(null);SelectShows();};
        var actions=new WrapPanel{Children={allShows,scope,previous,next,copy}};
        var navigation=new WrapPanel{Children={rollup,actions}};
        head.Children.Add(navigation);head.Children.Add(info);head.Children.Add(details);
        var totals=new DockPanel{Margin=new Thickness(0,8,0,10)};
        DockPanel.SetDock(filter,Dock.Right);filter.Margin=new Thickness(10,0,0,0);
        totals.Children.Add(filter);
        summary.FontWeight=FontWeights.SemiBold;summary.Foreground=MediaSurface.Ink;
        totals.Children.Add(summary);head.Children.Add(totals);
        var help=Line();
        help.FontSize=13;help.Foreground=MediaSurface.Muted;help.Margin=new Thickness(0,10,0,0);
        help.Text="双击一集查看选源。缺集线索指账号目录未见，未见原片指本地待找素材。";
        ToolTipService.SetShowOnDisabled(sourceDetails,true);
        sourceDetails.Click+=(_,_)=>ViewSourceDetails();
        UpdateSourceDetails();
        var foot=PriorityFooter(help);
        DockPanel.SetDock(foot,Dock.Bottom);dock.Children.Add(foot);
        void Column(string title,string path,double minimum,string? positive=null){
            var cell=MediaSurface.Cell(path);
            if(path=="Episode"){
                // Mark the selected episode even when focus has moved to the
                // action buttons. Leave the grid's focus and hover visuals intact.
                cell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty,TextAlignment.Center));
                cell.Setters.Add(new Setter(TextBlock.PaddingProperty,new Thickness(0,2,0,2)));
                cell.Triggers.Add(new DataTrigger{
                    Binding=new Binding("IsSelected"){RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(DataGridRow),1)},
                    Value=true,Setters={
                        new Setter(TextBlock.BackgroundProperty,new DynamicResourceExtension("Workspace.Teal")),
                        new Setter(TextBlock.ForegroundProperty,Brushes.White),
                        new Setter(TextBlock.FontWeightProperty,FontWeights.Bold)
                    }
                });
            }
            if(positive!=null)cell.Triggers.Add(new DataTrigger{Binding=new Binding(positive),Value=true,
                Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Success),new Setter(TextBlock.FontWeightProperty,FontWeights.SemiBold)}});
            if(path=="Note"){
                cell.Triggers.Add(new DataTrigger{Binding=new Binding("Gap"),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Primary)}});
                cell.Triggers.Add(new DataTrigger{Binding=new Binding("Review"),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Danger)}});
            }
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),MinWidth=minimum,
                ElementStyle=cell,Width=new DataGridLength(minimum)});
        }
        grid.FontSize=13;
        Column("集数","Episode",52);Column("预定播出","Air",98);Column("来源记录","Source",90);
        Column("原片","Raw",83,"HasRaw");Column("出片","Output",76,"HasOutput");Column("本机投稿","Receipt",92);
        Column("平台状态","Online",83);Column("合集","Member",78,"Joined");Column("进度提示","Note",145);
        grid.FrozenColumnCount=1;
        grid.MouseDoubleClick+=(_,e)=>{
            if(e.ChangedButton!=System.Windows.Input.MouseButton.Left||e.OriginalSource is not DependencyObject origin||
               ItemsControl.ContainerFromElement(grid,origin) is not DataGridRow{Item:LiveEpisodeLine row})return;
            e.Handled=true;
            grid.SelectedItem=row;
            if(sourceDetails.IsEnabled&&ReferenceEquals(grid.SelectedItem,row))ViewSourceDetails();
        };
        string guide=help.Text;
        grid.SelectionChanged+=(_,_)=>{
            UpdateSourceDetails();
            UpdatePriority();
            if(grid.SelectedItem is not LiveEpisodeLine row){help.Text=guide;help.ToolTip=null;return;}
            selectedEpisode=row.Episode;
            var detail=new[]{("排期",row.Air),("来源",row.Source),(row.MissingOriginal?"":"原片",row.Raw),("出片",row.Output),
                ("投稿",row.Receipt),("平台",row.Online),("合集",row.Member),("提示",row.Note==row.Raw?"":row.Note)};
            help.ToolTip=$"第 {row.Episode} 集　"+(row.Aired?"已到排期　":"")+(row.SourceSeen?"来源已见　":"")+
                string.Join("　",detail.Where(x=>WorkNames.HasText(x.Item2)).Select(x=>x.Item1==""?x.Item2:x.Item1+" "+x.Item2));
            var fields=new List<string>{$"第 {row.Episode} 集"};
            if(WorkNames.HasText(row.Air))fields.Add(row.Air);
            else if(row.Aired)fields.Add("已到排期");
            if(WorkNames.HasText(row.Source))fields.Add(row.Source);
            else if(row.SourceSeen)fields.Add("来源已见");
            fields.AddRange(detail.Skip(2).Where(x=>WorkNames.HasText(x.Item2))
                .Select(x=>x.Item1==""||x.Item1=="提示"?x.Item2:x.Item1+" "+x.Item2));
            help.Text=string.Join(" · ",fields);
        };
        help.MaxHeight=44;help.TextTrimming=TextTrimming.CharacterEllipsis;
        // The header is visible before the first asynchronous read completes.
        // Fit it even while the grid is empty or between two selections.
        grid.SizeChanged+=(_,e)=>{if(e.WidthChanged)FitRows(grid.ItemsSource as LiveEpisodeLine[]??[]);};
        dock.Children.Add(MediaSurface.DataView(grid,empty));Content=dock;
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){Clear();SetFocus(null);return;}
            refresh.IsEnabled=false;
            info.Text="正在读取追踪名单、媒体目录和账号状态…";
            // Let the shell supply the current account first. Opening this tab
            // must not start both an anonymous scan and a signed-in scan.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                if(IsVisible&&book==null&&request==null)Refresh();
            }));
        };
        refresh.Click+=(_,_)=>Refresh();
        expiry.Tick+=(_,_)=>{expiry.Stop();if(IsVisible)Refresh();};
        search.TextChanged+=(_,_)=>{if(search.Text.Length>0&&focus!=null)SetFocus(null);SelectShows();};
        scope.SelectionChanged+=(_,_)=>SelectShows();
        previous.Click+=(_,_)=>NavigateIssue(-1);
        next.Click+=(_,_)=>NavigateIssue(1);
        copy.Click+=(_,_)=>{
            var text=GapList();
            if(text.Length==0)return;
            try{Clipboard.SetText(text);copy.Content="清单已复制";}
            catch(System.Runtime.InteropServices.ExternalException){copy.Content="复制失败，重试";}
        };
        shows.SelectionChanged+=(_,_)=>{if(!changing)Display();};
        filter.SelectionChanged+=(_,_)=>Display();
    }

    internal void SetAccount(long uid,CreatorDirectory? value){
        if(uid<=0){uid=0;value=null;}
        if(uid==account&&ReferenceEquals(value,directory))return;
        if(uid!=account){
            Clear();selected="";selectedEpisode=null;search.Clear();
            scope.SelectedIndex=filter.SelectedIndex=0;
        }
        account=uid;directory=value;
        if(IsVisible)Refresh();else Clear();
    }

    void Clear(){
        expiry.Stop();request?.Cancel();request=null;
        ClearPriority();
        all=[];visible=[];rollup.Text="";
        previous.IsEnabled=next.IsEnabled=copy.IsEnabled=false;
        copy.Content="复制缺集清单";
        book=null;grid.ItemsSource=null;shows.ItemsSource=null;
        shows.ToolTip=null;
        info.Text=details.Text=summary.Text=empty.Text="";
        refresh.IsEnabled=true;
    }

    internal async void Refresh(){
        Clear();
        if(!IsVisible)return;
        using var source=new CancellationTokenSource();
        request=source;
        refresh.IsEnabled=false;
        info.Text="正在读取追踪名单、媒体目录和账号状态…";
        var uid=account;var snapshot=directory;
        Task<LiveEpisodeBook> ReadSnapshot()=>Task.Run(()=>{
            using var db=new Store(RuntimePaths.Database);
            var local=db.ReadLiveEpisodes(uid,snapshot,source.Token);
            if(local.Shows.All(x=>WorkNames.IsName(x.Title,x.Key,x.Subject)))return local;
            var names=WorkNames.Read(db);
            return local with{Shows=local.Shows.Select(x=>WorkNames.IsName(x.Title,x.Key,x.Subject)?x:
                x with{Title=names.ForShow(x.Key)}).ToArray()};
        },source.Token);
        try{
            LiveEpisodeBook data;
            try{data=await ReadSnapshot();}
            catch(Microsoft.Data.Sqlite.SqliteException ex)when(ex.SqliteErrorCode is 5 or 6){
                if(request!=source||source.IsCancellationRequested)return;
                // A concurrent commit can invalidate the read snapshot before
                // legacy readers initialise optional tables. Retry BUSY/LOCKED
                // only, using a new transaction and the same account.
                if(RuntimePaths.TestDirectory!=null)Console.Error.WriteLine($"逐集进度重读 SQLite {ex.SqliteErrorCode}/{ex.SqliteExtendedErrorCode}");
                info.Text="资料库正在更新，稍候自动重读进度…";
                await Task.Delay(180,source.Token);
                data=await ReadSnapshot();
            }
            if(request!=source||source.IsCancellationRequested)return;
            book=data;
            all=data.Shows.Select(x=>new Series(x,x.Rows.Count(r=>r.Gap),x.Rows.Count(r=>r.Review),x.Rows.Count(r=>r.Joined))).ToArray();
            int linked=data.Shows.Count(x=>x.Subject>0);
            info.Text=$"追踪 {data.Shows.Length} 部（Bangumi 已关联 {linked}，待关联 {data.Shows.Length-linked}）   ·   {data.Account}   ·   本机读取 {DateTime.Now:HH:mm:ss}"+
                (data.Files==""?"":"   ·   "+data.Files);
            if(data.Expires is {} until){
                var remaining=until-DateTimeOffset.UtcNow;
                expiry.Interval=remaining>TimeSpan.Zero?remaining+TimeSpan.FromSeconds(1):TimeSpan.FromSeconds(1);
                expiry.Start();
            }
            SelectShows();
        }catch(OperationCanceledException)when(source.IsCancellationRequested){}
        catch(Exception ex){
            if(RuntimePaths.TestDirectory!=null)Console.Error.WriteLine("逐集进度读取失败 "+ex);
            if(request==source)info.Text="进度读取失败，请核对本机资料库及目录，再点刷新进度。";
        }finally{
            if(request==source){request=null;refresh.IsEnabled=true;}
        }
    }

    void SelectShows(){
        if(book==null)return;
        string query=search.Text.Trim();
        visible=all.Where(x=>focus!=null?focus.Matches(x.Show):x.Show.Matches(query)&&(scope.SelectedIndex switch{
            1=>x.Gaps>0,2=>x.Reviews>0,3=>x.Issue,4=>x.Joined>0,_=>true
        })).ToArray();
        int gaps=visible.Sum(x=>x.Gaps);
        rollup.Text=$"筛选 {visible.Length} 部   ·   缺集线索 {visible.Count(x=>x.Gaps>0)} 部 / {gaps} 集"+
            $"   ·   待核对 {visible.Sum(x=>x.Reviews)} 集   ·   已入集 {visible.Sum(x=>x.Joined)} 集";
        copy.IsEnabled=gaps>0;copy.Content="复制缺集清单";
        changing=true;
        try{
            shows.ItemsSource=visible;
            shows.SelectedItem=visible.FirstOrDefault(x=>x.Show.Key==selected)??visible.FirstOrDefault();
        }finally{changing=false;}
        Display();
    }

    void NavigateIssue(int step){
        int start=shows.SelectedIndex;
        if(start<0)return;
        for(int i=1;i<visible.Length;i++){
            int index=(start+step*i+visible.Length)%visible.Length;
            if(visible[index].Issue){shows.SelectedIndex=index;return;}
        }
    }
    internal string GapList(){
        if(book?.Expires is not {} expiry||expiry<=DateTimeOffset.UtcNow)return "";
        return string.Join(Environment.NewLine,visible.Where(x=>x.Gaps>0).Select(x=>{
            var s=x.Show;
            string numbers=string.Join("、",s.Rows.Where(row=>row.Gap).Select(row=>row.Episode));
            return $"{s.Title} · Bangumi #{s.Subject} · 第 {s.Season} 季 · 缺集线索 {numbers}";
        }));
    }

    void FitRows(LiveEpisodeLine[] lines){
        // WPF star widths can remain at their minimum after a resize that also
        // hides columns. Keep readable widths even after repeated narrow/wide
        // transitions, and distribute spare pixels to provider and note text.
        var width=Math.Floor(grid.ActualWidth-SystemParameters.VerticalScrollBarWidth-
            grid.BorderThickness.Left-grid.BorderThickness.Right-2);
        // Keep the episode, result, and explanation visible. The selection
        // line retains every populated field when a compact view is needed.
        bool[] show=[true,lines.Any(x=>WorkNames.HasText(x.Air)),lines.Any(x=>WorkNames.HasText(x.Source)),
            lines.Any(x=>WorkNames.HasText(x.Raw)),lines.Any(x=>WorkNames.HasText(x.Output)),
            lines.Any(x=>WorkNames.HasText(x.Receipt)),true,lines.Any(x=>WorkNames.HasText(x.Member)),true];
        if(lines.Length==0)Array.Fill(show,true);
        var sizes=grid.Columns.Select(c=>c.MinWidth).ToArray();
        if(lines.Any(x=>x.Output.Length>4))sizes[4]=120;
        if(lines.Any(x=>x.Episode>=10000))sizes[0]=60;
        var needed=Enumerable.Range(0,show.Length).Where(i=>show[i]).Sum(i=>sizes[i]);
        foreach(var i in new[]{1,2,5,7}){
            if(width<=0||needed<=width)break;
            if(show[i]){show[i]=false;needed-=sizes[i];}
        }
        double extra=Math.Max(0,width-needed);
        double provider=show[2]?Math.Floor(extra*.45):0;
        sizes[2]+=provider;sizes[8]+=extra-provider;
        for(int i=0;i<show.Length;i++){
            var column=grid.Columns[i];
            column.Visibility=show[i]?Visibility.Visible:Visibility.Collapsed;
            if(show[i]&&column.Width.Value!=sizes[i])column.Width=new DataGridLength(sizes[i]);
        }
    }
    void Display(){
        grid.ItemsSource=null;details.Text=summary.Text=empty.Text="";
        if(book==null)return;
        shows.ToolTip=null;
        previous.IsEnabled=next.IsEnabled=visible.Any(x=>x.Issue&&!ReferenceEquals(x,shows.SelectedItem));
        if(shows.SelectedItem is not Series series){
            empty.Text=focus is {} target?$"《{target.Title}》的追踪状态、条目或季号已变化。请返回我的追番重新选择。":
                book.Shows.Length==0?"暂无追踪作品，请先从 Bangumi 名单开启追踪。":"未找到匹配作品，请检查片名、条目编号或作品筛选。";
            UpdatePriority();return;
        }
        var show=series.Show;
        if(selected!=show.Key)selectedEpisode=null;
        selected=show.Key;shows.ToolTip=show.Label;
        var rows=show.Rows;
        var shown=rows.Where(x=>filter.SelectedIndex switch{
            1=>x.Gap,2=>x.Review,3=>x.Joined,4=>x.HasRaw,5=>x.HasOutput,6=>x.MissingOriginal,
            7=>x.Aired,8=>x.SourceSeen,_=>true
        }).ToArray();
        var progress=rows.LastOrDefault(x=>x.Aired) is {} aired?$"排期至第 {aired.Episode} 话":"排期待核";
        var total=show.TotalEpisodes is int count?show.TotalEstimated?$"约 {count} 话（来源推定）":$"共 {count} 话":"总集数未公布";
        var source=show.SourceLatest is int highest?$" · 来源已见至第 {highest} 话":" · 来源待核";
        details.Text=$"{progress} · {total}{source} · {show.Permissions} · {(show.Season>0?$"第 {show.Season} 季":"季号待核")} · 查集 {show.LastCheck} · {show.Collection}";
        string raw=show.RawScanned?$"原片 {rows.Count(x=>x.HasRaw)}":"原片待核";
        string output=show.OutputScanned?$"出片 {rows.Count(x=>x.HasOutput)}":"出片待核";
        int missing=rows.Count(x=>x.MissingOriginal);
        var counts=new List<string>{shown.Length==rows.Length?$"共 {rows.Length} 集":$"显示 {shown.Length} / {rows.Length} 集",raw};
        if(missing>0)counts.Add($"未见原片 {missing}");
        counts.Add(output);
        if(series.Joined>0)counts.Add($"已入集 {series.Joined}");
        if(series.Gaps>0)counts.Add($"缺集线索 {series.Gaps}");
        if(series.Reviews>0)counts.Add($"待核 {series.Reviews}");
        summary.Text=string.Join(" · ",counts);
        if(shown.Length==0)empty.Text=rows.Length==0?"尚未取得这部作品的分集记录。可在追番页查集，或同步当前账号后再刷新。":"没有符合此筛选的集数。";
        FitRows(shown);
        grid.ItemsSource=shown;
        var targetRow=selectedEpisode is int ep?shown.FirstOrDefault(x=>x.Episode==ep):null;
        if(focus!=null)targetRow??=shown.FirstOrDefault(x=>x.Gap||x.Review||x.MissingOriginal)
            ??shown.LastOrDefault(x=>x.SourceSeen||x.Aired)??shown.FirstOrDefault();
        if(targetRow is {} row){
            grid.SelectedItem=row;grid.ScrollIntoView(row);
        }else UpdatePriority();
    }
}
