using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class RouteOrderWindow : Window {
    readonly RouteReview baseline;
    readonly string database=RuntimePaths.Database;
    readonly DataGrid sources=Table("Sources"),rows=Table("Rows");
    readonly Button up=ButtonFor("Up","上移"),down=ButtonFor("Down","下移"),
        global=ButtonFor("Global","恢复全局并取消固定"),preview=ButtonFor("Preview","预览逐集变化"),
        apply=ButtonFor("Apply","保存本季设置"),close=ButtonFor("Close","关闭");
    readonly ComboBox pin=new(){Name="RouteOrderPin",MinWidth=230,MaxWidth=360,
        DisplayMemberPath="Label",SelectedValuePath="Id",Margin=new Thickness(0,0,10,6),Padding=new Thickness(6,4,6,4)};
    readonly CheckBox consent=new(){Name="RouteOrderConsent",IsChecked=false,Margin=new Thickness(0,8,0,8),
        Content=new TextBlock{Text="已确认全部停止，并核对本季每集的来源、附件和可能丢失的线路。仅保存选择，不启动任何任务。",TextWrapping=TextWrapping.Wrap}};
    readonly TextBlock summary=Note("Summary"),status=Note("Status");
    RouteSource[] draft;
    RoutePlan? plan;
    CancellationTokenSource? pending;
    bool useGlobal,saved,modified;
    int revision;

    static Button ButtonFor(string key,string text)=>new(){Name="RouteOrder"+key,Content=text,
        Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,6)};
    static TextBlock Note(string key)=>new(){Name="RouteOrder"+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,6)};
    static DataGrid Table(string key)=>new(){Name="RouteOrder"+key,AutoGenerateColumns=false,
        IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,CanUserReorderColumns=false,
        CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
        GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    sealed class Caption(Func<RouteEpisode,string> format):IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is RouteEpisode item?format(item):"";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    static void Column(DataGrid table,string title,int width,string path,Func<RouteEpisode,string>? format=null){
        var binding=new Binding(path){Mode=BindingMode.OneWay};
        if(format!=null)binding.Converter=new Caption(format);
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(4,4,4,4)));
        style.Setters.Add(new Setter(ToolTipProperty,binding));
        table.Columns.Add(new DataGridTextColumn{Header=title,Width=width,ElementStyle=style,Binding=binding});
    }

    public RouteOrderWindow(RouteReview report){
        baseline=report with{Sources=report.Sources.ToArray(),Rows=report.Rows.ToArray()};
        useGlobal=baseline.Policy=="全局顺序";
        draft=baseline.Sources.OrderBy(x=>x.Position).ToArray();
        Title="本季来源 · 优先顺序与固定线路";
        Width=Math.Min(1110,SystemParameters.WorkArea.Width);Height=Math.Min(780,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(720,Width);MinHeight=Math.Min(580,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{sources,up,down,global,pin,preview,rows,consent,apply,summary,status,close})
            RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(16,12,16,10)};Content=root;
        void Put(UIElement el,Dock side=Dock.Top){DockPanel.SetDock(el,side);root.Children.Add(el);}
        var heading=$"{report.Title} · 第 {report.Season} 季 · 当前：{report.Policy} · {(report.Intent=="stopped"?"已停止":"运行中")}";
        Put(new TextBlock{Text=heading,ToolTip=heading,TextTrimming=TextTrimming.CharacterEllipsis,
            FontSize=19,FontWeight=FontWeights.SemiBold});
        Put(new TextBlock{Text="自动模式从上到下选源；固定单源后，缺集也不改用其他来源。停用项保留位置。这里只调整本季，不改变全局顺序。",
            Margin=new Thickness(0,6,0,10),TextWrapping=TextWrapping.Wrap});
        Put(new WrapPanel{Children={up,down,global,new TextBlock{Text="本季选源：",Margin=new Thickness(10,5,0,0)},pin,preview}});
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=54},Dock.Bottom);
        Put(new WrapPanel{Children={apply,close}},Dock.Bottom);
        Put(consent,Dock.Bottom);
        var grid=new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        grid.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1.25,GridUnitType.Star)});
        Grid.SetRow(summary,1);Grid.SetRow(rows,2);
        grid.Children.Add(sources);grid.Children.Add(summary);grid.Children.Add(rows);Put(grid);
        Column(sources,"顺位",56,"Position");Column(sources,"来源",174,"Name");Column(sources,"源组",110,"Family");
        Column(sources,"状态",144,"State");Column(sources,"线路",64,"Options");Column(sources,"附件",64,"Attachments");
        Column(sources,"可用情况",260,"Health");Column(sources,"来源 ID",188,"Id");
        var prior=baseline.Rows.ToDictionary(x=>x.Episode);
        Column(rows,"集",54,"Episode");Column(rows,"变化",110,".",r=>plan==null?"—":Impact(prior.GetValueOrDefault(r.Episode),r));
        Column(rows,"原来源",130,".",r=>plan==null?r.Provider:r.Before);Column(rows,"拟用来源",130,"Provider");
        Column(rows,"原附件",134,".",r=>prior.GetValueOrDefault(r.Episode)?.Attachment??"—");
        Column(rows,"拟用附件",134,"Attachment");Column(rows,"线路",96,"Line");
        Column(rows,"原因",212,"Reason");Column(rows,"下一步",190,"Next");
        var choices=draft.Where(s=>s.Enabled||s.Id==baseline.Pin)
            .Select(s=>new {s.Id,Label=$"固定：{s.Name} · {s.Family}"+(s.Enabled?"":"（已停用）")})
            .Prepend(new {Id="",Label="自动 · 按优先顺序"}).ToArray();
        pin.ItemsSource=choices;pin.SelectedValue=baseline.Pin;
        sources.ItemsSource=draft;sources.SelectedIndex=draft.Length>0?0:-1;
        sources.SelectionChanged+=(_,_)=>Refresh();
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);
        pin.SelectionChanged+=(_,_)=>InvalidatePlan();
        global.Click+=(_,_)=>{
            if(!global.IsEnabled)return;
            useGlobal=true;draft=[];sources.ItemsSource=draft;pin.SelectedValue="";
            InvalidatePlan();status.Text="已取消草稿中的固定来源。请预览以读取全局顺序，尚未保存。";
        };
        preview.Click+=(_,_)=>{if(preview.IsEnabled)Run(null);};
        consent.Checked+=(_,_)=>{if(!consent.IsEnabled)consent.IsChecked=false;Refresh();};
        consent.Unchecked+=(_,_)=>Refresh();
        apply.Click+=(_,_)=>{if(apply.IsEnabled&&plan!=null)Run(plan);};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(pending==null)return;
            e.Cancel=true;pending.Cancel();status.Text="已请求取消，请等待处理结果。";
        };
        InvalidatePlan();
    }

    static bool Present(string? value)=>!string.IsNullOrWhiteSpace(value)&&value!="—";
    static string Impact(RouteEpisode? old,RouteEpisode row){
        if(old!=null){
            if(Present(old.Source)&&!Present(row.Source))return "丢失来源";
            if(old.HasAttachment&&!row.HasAttachment)return "丢失附件";
            if(!Present(old.Source)&&Present(row.Source))return "新增来源";
        }
        return row.Changed?"已变化":"不变";
    }
    void Move(int step){
        int from=sources.SelectedIndex,to=from+step;
        if(saved||pending!=null||from<0||to<0||to>=draft.Length)return;
        var next=draft.ToArray();
        (next[from],next[to])=(next[to] with{Position=from+1},next[from] with{Position=to+1});
        useGlobal=false;draft=next;
        sources.ItemsSource=draft;sources.SelectedIndex=to;sources.ScrollIntoView(draft[to]);
        InvalidatePlan();
    }
    void InvalidatePlan(){
        if(saved)return;
        revision++;plan=null;modified=false;consent.IsChecked=false;
        rows.ItemsSource=baseline.Rows.ToArray();
        summary.Text=$"草稿：{(useGlobal?"全局顺序":"本季顺序")} · 尚未预览，下表仅为原配置。";
        status.Text=baseline.Intent!="stopped"?"请先全部停止，再重新打开本季来源设置。":"请预览逐集差异，确认后方可保存。";
        Refresh();
    }
    void Refresh(){
        bool edit=pending==null&&!saved;
        up.IsEnabled=edit&&sources.SelectedIndex>0;
        down.IsEnabled=edit&&sources.SelectedIndex>=0&&sources.SelectedIndex+1<draft.Length;
        pin.IsEnabled=edit&&draft.Length!=0;
        global.IsEnabled=edit;
        preview.IsEnabled=edit&&pin.SelectedValue is string&&(useGlobal||draft.Length>0);
        consent.IsEnabled=edit&&modified&&baseline.Intent=="stopped"&&plan?.Proposed.Intent=="stopped";
        apply.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        close.IsEnabled=pending==null;
    }
    void Display(RoutePlan result){
        plan=result;
        var next=result.Proposed;
        draft=next.Sources.OrderBy(x=>x.Position).ToArray();
        modified=next.Pin!=baseline.Pin||next.Policy!=baseline.Policy||
            !draft.Select(s=>s.Id).SequenceEqual(baseline.Sources.OrderBy(s=>s.Position).Select(s=>s.Id));
        var selected=(sources.SelectedItem as RouteSource)?.Id;
        sources.ItemsSource=draft;
        sources.SelectedIndex=Math.Max(0,Array.FindIndex(draft,s=>s.Id==selected));
        var before=result.Previous.Rows.ToDictionary(r=>r.Episode);
        int lost=next.Rows.Count(r=>Impact(before.GetValueOrDefault(r.Episode),r).StartsWith("丢失",StringComparison.Ordinal));
        rows.ItemsSource=next.Rows.OrderByDescending(x=>x.Changed).ThenBy(x=>x.Episode).ToArray();
        summary.Text=$"预览：{next.Policy} · 共 {next.Rows.Length} 集，变化 {next.Rows.Count(r=>r.Changed)} 集，丢失来源或附件 {lost} 集，待核对 {next.Rows.Count(r=>r.Review)} 集。";
        status.Text=!modified?"选源和顺序均未变化，无需保存。":
            next.Intent!="stopped"?"请全部停止后重新打开，再预览并确认。":
            lost>0?"请特别核对丢失来源或附件的分集，必要时改用自动选源。":"已预览，尚未保存。请核对后确认。";
    }
    async void Run(RoutePlan? commit){
        if(pending!=null||saved)return;
        using var work=MediaWorkScope.Link();
        var token=work.Token;
        string[] order=useGlobal?[]:draft.Select(s=>s.Id).ToArray();
        string selected=(string)pin.SelectedValue;
        pending=work;
        if(commit==null)InvalidatePlan();
        int before=revision;
        Refresh();
        status.Text=commit==null?"正在核对本季来源与逐集变化…":"正在复核停机状态并保存…";
        try{
            if(commit==null){
                var result=await Task.Run(()=>{
                    using var db=new Store(database);
                    return db.PreviewRouteOrder(baseline,order,selected,token);
                },token);
                token.ThrowIfCancellationRequested();
                if(before==revision)Display(result);
                return;
            }
            await Task.Run(()=>{
                using var db=new Store(database);
                db.ApplyRouteOrder(commit,token);
            },token);
            saved=true;consent.IsChecked=false;
            status.Text="已保存本季来源设置。未启动追踪、收件或投稿。";
        }catch(OperationCanceledException){
            InvalidatePlan();status.Text="已取消，请重新预览。";
        }catch(Exception ex){
            InvalidatePlan();
            status.Text="未完成："+(ex is InvalidOperationException or ArgumentException or InvalidDataException?
                ex.Message:"请检查本机资料库。")+" 请返回刷新后重试。";
        }finally{pending=null;Refresh();}
    }
}
