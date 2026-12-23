using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class PlaybackCaptionWindow:Window {
    sealed record Choice(SourceCandidate Hit,string Name);
    sealed record Item(PlaybackCaption Info,string Use){
        public string Line=>Info.Line;
        public string Tag=>Info.Detected;
        public string Confirmation=>Info.Confirmed==""?"—":Info.Confirmed;
        public string Language=>Info.Effective;
        public string Range=>Info.Episodes.Length==0?"无分集":string.Join("、",Info.Episodes.Take(6))+
            (Info.Episodes.Length>6?$"… 共 {Info.Episodes.Length} 集":"");
    }
    readonly ComboBox providers=new(){Name="CaptionProviders",DisplayMemberPath="Name",Padding=new Thickness(6)};
    readonly ComboBox version=new(){Name="CaptionVersion",ItemsSource=new[]{"简中","繁中","简繁"},Width=104,Padding=new Thickness(6)};
    readonly DataGrid grid=new(){Name="CaptionLines",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserReorderColumns=false,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=34,ColumnHeaderHeight=34,
        Background=Brushes.White,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly TextBlock status=new(){Name="CaptionStatus",TextWrapping=TextWrapping.Wrap,MinHeight=42};
    readonly Button refresh=Button("RefreshCaptions","联网读取线路");
    readonly Button apply=Button("ApplyCaption","确认并保存");
    readonly Button clear=Button("ClearCaption","清除确认");
    readonly bool strict;
    readonly Func<SourceCandidate,CancellationToken,Task<PlaybackCaption[]>> inspect;
    readonly Func<SourceCandidate,string,string,CancellationToken,Task> save;
    CancellationTokenSource? operation;
    bool writing;
    internal bool Saved{get;private set;}
    internal string Policy=>providers.SelectedItem is Choice selected&&Store.RepairSource(selected.Hit.Source)?
        "当前来源自动下载只收简中，简繁或繁中不入选。":
        strict?"本季设置为「仅简中」，仅使用简中和简繁，繁中不会入选。":"简中优先，简繁同样优先，繁中候补。";
    static Button Button(string name,string text)=>new(){Name=name,Content=text,Padding=new Thickness(13,6,13,6),Margin=new Thickness(8,0,0,0)};
    internal static PlaybackCaptionWindow Create(Store db,string show,int season,string? selected,Func<string,string> friendly){
        if(db.BangumiFor(show) is not int subject||subject<=0)throw new InvalidOperationException("请先在 Bangumi 名单中关联本番。");
        var rule=db.ReadEdition(show,season);
        void Check(Store live){
            if(live.BangumiFor(show)!=subject||live.ReadEdition(show,season).CurrentMode!=rule.CurrentMode)
                throw new InvalidOperationException("Bangumi 关联或本季设置已变化，请重新打开。");
        }
        return new(db.SourceCandidates(show,season),subject,show,season,selected,rule.CurrentMode=="仅简中",friendly,
            (hit,ct)=>Task.Run(async ()=>{
                using var live=new Store(RuntimePaths.Database);
                Check(live);
                var list=await live.InspectPlaybackLinesAsync(hit,ct);
                Check(live);
                return list;
            },ct),
            (hit,line,caption,ct)=>Task.Run(async ()=>{
                using var live=new Store(RuntimePaths.Database);
                Check(live);
                await live.SetPlaybackCaptionAsync(hit,line,caption,ct);
            },ct));
    }
    internal PlaybackCaptionWindow(SourceCandidate[] candidates,int subject,string show,int season,string? selected,
        bool onlyHans,Func<string,string> friendly,Func<SourceCandidate,CancellationToken,Task<PlaybackCaption[]>> read,
        Func<SourceCandidate,string,string,CancellationToken,Task> write){
        if(subject<=0)throw new InvalidOperationException("请先关联 Bangumi。");
        var options=candidates.Where(h=>h.Show==show&&h.Season==season&&h.Bound&&h.Verdict=="精确"&&Store.WatchSupported(h.Source))
            .Select(h=>new Choice(h,$"{friendly(h.Provider)} · {h.Title}")).ToArray();
        if(options.Length==0)throw new InvalidOperationException("本季没有可核对的来源。请先选定支持播放的精确匹配作品。");
        strict=onlyHans;inspect=read;save=write;
        Title="核对线路字幕";Width=854;Height=510;MinWidth=745;MinHeight=430;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SourceUi.Dialog(this);
        var panel=new DockPanel{Margin=new Thickness(16),Background=Background};
        Content=panel;
        void Add(FrameworkElement element,Dock side=Dock.Top){
            DockPanel.SetDock(element,side);panel.Children.Add(element);
        }
        var form=new StackPanel();
        form.Children.Add(SourceUi.Heading("\uE8BD",$"字幕核对   ·   Bangumi #{subject}   ·   第 {season} 季"));
        var hint=new TextBlock{Foreground=SourceUi.Secondary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
        form.Children.Add(hint);
        providers.ItemsSource=options;
        providers.SelectedItem=options.FirstOrDefault(x=>x.Hit.Source==selected)??options[0];
        var top=new DockPanel();
        DockPanel.SetDock(refresh,Dock.Right);top.Children.Add(refresh);top.Children.Add(providers);
        form.Children.Add(top);Add(SourceUi.Card(form));
        var dismiss=Button("CloseCaptions","关闭");
        dismiss.Click+=(_,_)=>Close();
        var bar=new DockPanel{Margin=new Thickness(0,10,0,8)};
        DockPanel.SetDock(dismiss,Dock.Right);bar.Children.Add(dismiss);
        SourceUi.Primary(apply);status.Foreground=SourceUi.Secondary;
        bar.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Children={
            new TextBlock{Text="实看字幕　",VerticalAlignment=VerticalAlignment.Center},version,apply,clear}});
        Add(status,Dock.Bottom);Add(bar,Dock.Bottom);
        foreach(var (header,key,width) in new[]{("线路","Line",151),("已有标记","Tag",90),("手动确认","Confirmation",90),
                ("生效字幕","Language",90),("自动选择","Use",106),("分集","Range",0)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(6,0,6,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(TextBlock.ToolTipProperty,new Binding(key)));
            grid.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(key),ElementStyle=style,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),MinWidth=width==0?110:70});
        }
        panel.Children.Add(SourceUi.List(grid,"暂无可核对的线路，请选择已关联来源并读取线路。"));
        System.Windows.Automation.AutomationProperties.SetName(providers,"已精确绑定的来源");
        System.Windows.Automation.AutomationProperties.SetName(version,"实看字幕");
        version.SelectionChanged+=(_,_)=>Buttons();
        grid.SelectionChanged+=(_,_)=>{version.SelectedItem=(grid.SelectedItem as Item)?.Info.Confirmed;Buttons();};
        void PolicyText()=>hint.Text=Policy+"请实看后再确认，设置只影响当前番季和来源的这条线路。";
        PolicyText();
        providers.SelectionChanged+=async (_,_)=>{PolicyText();await Run(null);};
        Loaded+=async (_,_)=>await Run(null);
        refresh.Click+=async (_,_)=>await Run(null);
        apply.Click+=async (_,_)=>{if(apply.IsEnabled&&version.SelectedItem is string value)await Run(value);};
        clear.Click+=async (_,_)=>{if(clear.IsEnabled)await Run("");};
        Closing+=(_,e)=>{
            if(writing){e.Cancel=true;status.Text="正在重新核对线路并保存，请稍候。";}
            else operation?.Cancel();
        };
        Buttons();
    }
    void Buttons(){
        bool idle=operation==null;
        refresh.IsEnabled=providers.IsEnabled=grid.IsEnabled=idle;
        var row=(grid.SelectedItem as Item)?.Info;
        version.IsEnabled=idle&&row?.Detected=="未知";
        apply.IsEnabled=version.IsEnabled&&version.SelectedItem is string value&&value!=row?.Confirmed;
        clear.IsEnabled=idle&&row?.Confirmed.Length>0;
    }
    void Display(SourceCandidate hit,IEnumerable<PlaybackCaption> rows,string? line){
        var visible=rows.Where(r=>!PlaybackLineBlocklist.Listed(hit.Source,r.Line)).Select(r=>new Item(r,r.Effective switch{
            "简繁" or "繁中" when Store.RepairSource(hit.Source)=>"来源排除",
            "简中" or "简繁"=>"优先","繁中"=>strict?"本季排除":"候补",_=>"暂不使用"
        })).ToArray();
        grid.ItemsSource=visible;
        grid.SelectedItem=visible.FirstOrDefault(x=>x.Line==line)??visible.FirstOrDefault();
    }
    async Task Run(string? caption){
        if(operation!=null||providers.SelectedItem is not Choice choice)return;
        var hit=choice.Hit;
        using var cts=new CancellationTokenSource();
        bool committed=false;
        operation=cts;writing=caption!=null;Buttons();
        try{
            if(caption==null){
                grid.ItemsSource=null;
                status.Text="正在读取本季公开分集，跳过黑名单线路…";
                var rows=await inspect(hit,cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                Display(hit,rows,null);
                status.Text=grid.Items.Count==0?"未找到可用正片线路。":$"已读取 {grid.Items.Count} 条线路。只有标记为「未知」的线路可手动确认，保存前会再次联网核对。";
            }else if(grid.SelectedItem is Item row){
                if(caption!=""&&row.Info.Detected!="未知"||row.Info.Confirmed==caption)return;
                status.Text="正在重新核对并保存所选线路…";
                await save(hit,row.Line,caption,cts.Token);
                Saved=committed=true;
                var changed=row.Info with{Confirmed=caption,Effective=caption==""?row.Info.Detected:caption};
                Display(hit,grid.Items.Cast<Item>().Select(x=>x.Line==row.Line?changed:x.Info),row.Line);
                status.Text=$"已保存 · {row.Line} · {(caption==""?"已清除确认":caption)}。"+Policy;
            }
        }catch(OperationCanceledException){status.Text="核对已取消或超时，请重新联网读取。";}
        catch(Exception ex){status.Text=(committed?"已保存，请重新读取 · ":writing?"本次未保存 · ":"核对失败 · ")+ex.Message;}
        finally{operation=null;writing=false;Buttons();}
    }
}
