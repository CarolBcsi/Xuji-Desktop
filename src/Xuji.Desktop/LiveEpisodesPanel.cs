using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class LiveEpisodesPanel:UserControl {
    readonly ComboBox shows=new(){Name="LiveSeries",DisplayMemberPath="Label",MinWidth=100,MaxDropDownHeight=380};
    readonly TextBox search=new(){Name="LiveSearch",Width=162,MaxLength=150,ToolTip="搜索中文名、原名、别名或 Bangumi ID，支持 #编号。"};
    readonly ComboBox filter=new(){Name="LiveFilter",Width=113,ItemsSource=new[]{"全部集数","缺集线索","待核对","已入集","有原片","有出片"},SelectedIndex=0};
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
        var actions=new WrapPanel{Children={scope,previous,next,copy}};
        var navigation=new WrapPanel{Children={rollup,actions}};
        head.Children.Add(navigation);head.Children.Add(info);head.Children.Add(details);
        var totals=new DockPanel{Margin=new Thickness(0,8,0,10)};
        DockPanel.SetDock(filter,Dock.Right);filter.Margin=new Thickness(10,0,0,0);
        totals.Children.Add(filter);
        summary.FontWeight=FontWeights.SemiBold;summary.Foreground=MediaSurface.Ink;
        totals.Children.Add(summary);head.Children.Add(totals);
        var help=Line();
        help.FontSize=13;help.Foreground=MediaSurface.Muted;help.Margin=new Thickness(0,10,0,0);
        help.Text="来源取自最近一次查集。文件和本机回执不能证明已公开，投稿前会重新验片、查重。";
        DockPanel.SetDock(help,Dock.Bottom);dock.Children.Add(help);
        void Column(string title,string path,double size,double minimum,string? positive=null){
            var cell=MediaSurface.Cell(path);
            if(positive!=null)cell.Triggers.Add(new DataTrigger{Binding=new Binding(positive),Value=true,
                Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Success),new Setter(TextBlock.FontWeightProperty,FontWeights.SemiBold)}});
            if(path=="Note"){
                cell.Triggers.Add(new DataTrigger{Binding=new Binding("Gap"),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Primary)}});
                cell.Triggers.Add(new DataTrigger{Binding=new Binding("Review"),Value=true,Setters={new Setter(TextBlock.ForegroundProperty,MediaSurface.Danger)}});
            }
            // Give extra space to the variable-length text. Other fields can
            // shrink to their readable minimum in the smallest workspace.
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(path),MinWidth=minimum,
                ElementStyle=cell,Width=path is "Source" or "Note"?new DataGridLength(size,DataGridLengthUnitType.Star):new DataGridLength(size)});
        }
        grid.FontSize=13;
        Column("集数","Episode",54,46);Column("预定播出","Air",100,93);Column("来源记录","Source",103,77);
        Column("原片","Raw",85,49,"HasRaw");Column("出片","Output",121,65,"HasOutput");Column("本机投稿","Receipt",94,72);
        Column("平台状态","Online",89,72);Column("合集","Member",78,58,"Joined");Column("进度提示","Note",137,107);
        grid.FrozenColumnCount=1;
        string guide=help.Text;
        grid.SelectionChanged+=(_,_)=>{
            if(grid.SelectedItem is not LiveEpisodeLine row){help.Text=guide;help.ToolTip=null;return;}
            selectedEpisode=row.Episode;
            var detail=new[]{("播出",row.Air),("来源",row.Source),("原片",row.Raw),("出片",row.Output),
                ("投稿",row.Receipt),("平台",row.Online),("合集",row.Member),("提示",row.Note)};
            help.Text=$"第 {row.Episode} 集　"+string.Join("　",detail.Where(x=>WorkNames.HasText(x.Item2)).Select(x=>x.Item1+" "+x.Item2));
            help.ToolTip=help.Text;
        };
        help.MaxHeight=44;help.TextTrimming=TextTrimming.CharacterEllipsis;
        grid.SizeChanged+=(_,e)=>{if(e.WidthChanged&&grid.ItemsSource is LiveEpisodeLine[] list)FitRows(list);};
        dock.Children.Add(MediaSurface.DataView(grid,empty));Content=dock;
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){Clear();return;}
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
        search.TextChanged+=(_,_)=>SelectShows();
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
        try{
            var data=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var local=db.ReadLiveEpisodes(uid,snapshot,source.Token);
                if(local.Shows.All(x=>WorkNames.IsName(x.Title,x.Key,x.Subject)))return local;
                var names=WorkNames.Read(db);
                return local with{Shows=local.Shows.Select(x=>WorkNames.IsName(x.Title,x.Key,x.Subject)?x:
                    x with{Title=names.ForShow(x.Key)}).ToArray()};
            },source.Token);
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
        catch(Exception){
            if(request==source)info.Text="进度读取失败，请核对本机资料库及目录，再点刷新进度。";
        }finally{
            if(request==source){request=null;refresh.IsEnabled=true;}
        }
    }

    void SelectShows(){
        if(book==null)return;
        string query=search.Text.Trim();
        visible=all.Where(x=>x.Show.Matches(query)&&(scope.SelectedIndex switch{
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
        var width=grid.ActualWidth;
        // Keep the episode, result, and explanation visible. The selection
        // line retains every populated field when a compact view is needed.
        bool[] show=[true,lines.Any(x=>WorkNames.HasText(x.Air)),lines.Any(x=>WorkNames.HasText(x.Source)),
            lines.Any(x=>WorkNames.HasText(x.Raw)),lines.Any(x=>WorkNames.HasText(x.Output)),
            lines.Any(x=>WorkNames.HasText(x.Receipt)),true,lines.Any(x=>WorkNames.HasText(x.Member)),true];
        if(lines.Length==0)Array.Fill(show,true);
        int[] sizes=[54,100,115,85,121,94,89,78,141];
        int needed=Enumerable.Range(0,show.Length).Where(i=>show[i]).Sum(i=>sizes[i]);
        foreach(var i in new[]{1,2,5,3}){
            if(needed+24<=width)break;
            if(show[i]){show[i]=false;needed-=sizes[i];}
        }
        for(int i=0;i<show.Length;i++)grid.Columns[i].Visibility=show[i]?Visibility.Visible:Visibility.Collapsed;
    }
    void Display(){
        grid.ItemsSource=null;details.Text=summary.Text=empty.Text="";
        if(book==null)return;
        shows.ToolTip=null;
        previous.IsEnabled=next.IsEnabled=visible.Any(x=>x.Issue&&!ReferenceEquals(x,shows.SelectedItem));
        if(shows.SelectedItem is not Series series){
            empty.Text=book.Shows.Length==0?"暂无追踪作品，请先从 Bangumi 名单开启追踪。":"未找到匹配作品，请检查片名、条目编号或作品筛选。";
            return;
        }
        var show=series.Show;
        if(selected!=show.Key)selectedEpisode=null;
        selected=show.Key;shows.ToolTip=show.Label;
        var rows=show.Rows;
        var shown=rows.Where(x=>filter.SelectedIndex switch{
            1=>x.Gap,2=>x.Review,3=>x.Joined,4=>x.HasRaw,5=>x.HasOutput,_=>true
        }).ToArray();
        var progress=show.UpdatedThrough is int latest?$"已更新至 {latest} 话":"更新集数待确认";
        var total=show.TotalEpisodes is int count?show.TotalEstimated?$"约 {count} 话（来源推定）":$"共 {count} 话":"总集数未公布";
        var source=show.SourceLatest is int highest?$" · 来源已见 {highest} 话":"";
        details.Text=$"{progress} · {total}{source}   ·   {show.Permissions}   ·   {(show.Season>0?$"第 {show.Season} 季":"季号待核")}   ·   查集 {show.LastCheck}   ·   {show.Collection}";
        summary.Text=$"显示 {shown.Length} / {rows.Length} 集   ·   原片 {rows.Count(x=>x.HasRaw)}   ·   出片 {rows.Count(x=>x.HasOutput)}"+
            $"   ·   已入集 {series.Joined}   ·   缺集线索 {series.Gaps}   ·   待核 {series.Reviews}";
        if(shown.Length==0)empty.Text=rows.Length==0?"尚未取得这部作品的分集记录。可在追番页查集，或同步当前账号后再刷新。":"没有符合此筛选的集数。";
        FitRows(shown);
        grid.ItemsSource=shown;
        if(selectedEpisode is int ep&&shown.FirstOrDefault(x=>x.Episode==ep) is {} row){
            grid.SelectedItem=row;grid.ScrollIntoView(row);
        }
    }
}
