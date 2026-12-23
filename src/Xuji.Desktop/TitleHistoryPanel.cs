using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class TitleHistoryPanel : UserControl {
    public event Action<string>? OpenLibrary;

    sealed class LocalTime : IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is DateTimeOffset at?at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"—";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(8,127,115));
    readonly TextBox search=new(){Name="TitleHistorySearch",Width=186,MaxLength=160,ToolTip="输入站点、番剧 ID、旧名、新名或变更理由"};
    readonly ComboBox state=new(){Name="TitleHistoryState",Width=112,
        ItemsSource=new[]{"全部状态","待复核","人工核实","已学习","已撤回"},SelectedIndex=0};
    readonly Button refresh=new(){Name="TitleHistoryRefresh",Content="刷新历史"};
    readonly Button reset=new(){Name="TitleHistoryReset",Content="全部记录",ToolTip="清除内部编号、关键词和状态筛选"};
    readonly Button open=new(){Name="TitleHistoryOpen",Content="核对名称与绑定",IsEnabled=false,Background=Accent,BorderBrush=Accent,Foreground=Brushes.White};
    readonly TextBlock summary=new(){Name="TitleHistorySummary",Margin=new Thickness(0,5,0,8),Foreground=Accent,TextWrapping=TextWrapping.Wrap};
    readonly TextBlock detail=new(){Name="TitleHistoryDetail",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock aliases=new(){Name="ProtectedTitleList",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,0)};
    readonly TextBlock empty=new(){IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Center,
        VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(18,32,18,0)};
    readonly DataGrid table=new(){Name="TitleHistoryGrid",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,Background=Brushes.White,MinHeight=92};
    TitleEvidence[] history=[];
    readonly Dictionary<string,string[]> protections=new(StringComparer.Ordinal);
    string? exactId;
    bool updating;

    public TitleHistoryPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{search,state,refresh,reset,open,summary,detail,aliases,table})RegisterName(e.Name,e);
        AutomationProperties.SetName(search,"搜索改名记录");
        AutomationProperties.SetName(state,"核对状态");
        var root=new DockPanel{Margin=new Thickness(13)};
        var head=new StackPanel();
        head.Children.Add(new TextBlock{Text="名称变更历史",FontWeight=FontWeights.SemiBold,FontSize=18});
        head.Children.Add(new TextBlock{Text="显示历史目录的改名记录。按来源、内部编号、名称或理由搜索，选中一行可核对本地名称和合集绑定。",
            Margin=new Thickness(0,5,0,9),TextWrapping=TextWrapping.Wrap});
        var filters=new WrapPanel();
        filters.Children.Add(new TextBlock{Text="搜索  ",VerticalAlignment=VerticalAlignment.Center});
        foreach(var input in new Control[]{search,state,refresh,reset,open}){
            input.Margin=new Thickness(0,2,7,2);
            filters.Children.Add(input);
        }
        head.Children.Add(filters);head.Children.Add(summary);
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var bottom=new StackPanel();bottom.Children.Add(detail);bottom.Children.Add(aliases);
        var notes=new ScrollViewer{Content=bottom,MaxHeight=131,Margin=new Thickness(0,9,0,0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        DockPanel.SetDock(notes,Dock.Bottom);root.Children.Add(notes);
        foreach(var (label,path,width) in new[]{("采集时间（本机）","Captured",160),("状态","State",92),("变更前","Before",150),
            ("变更后","After",150),("季","Season",49),("内部编号","Id",99),("快照来源","Site",96),("理由","Note",280)}){
            var binding=new Binding(path){Mode=BindingMode.OneWay};
            if(path=="Captured")binding.Converter=new LocalTime();
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=binding,Width=width,SortMemberPath=path});
        }
        var body=new Grid();body.Children.Add(table);body.Children.Add(empty);root.Children.Add(body);
        Content=root;

        search.TextChanged+=(_,_)=>{if(!updating){exactId=null;Filter();}};
        state.SelectionChanged+=(_,_)=>{if(!updating)Filter();};
        table.SelectionChanged+=(_,_)=>{if(!updating)ShowSelection();};
        refresh.Click+=(_,_)=>Reload();
        reset.Click+=(_,_)=>FilterBy("");
        open.Click+=(_,_)=>{
            var id=(table.SelectedItem as TitleEvidence)?.Id??exactId;
            if(!string.IsNullOrWhiteSpace(id))OpenLibrary?.Invoke(id);
        };
        Loaded+=(_,_)=>Reload();
    }

    public void FilterBy(string id){
        exactId=string.IsNullOrWhiteSpace(id)?null:id.Trim();
        updating=true;
        search.Text=exactId??"";
        state.SelectedIndex=0;
        updating=false;
        Reload();
    }

    void Reload(){
        protections.Clear();
        try{
            using var store=new Store(RuntimePaths.Database);
            history=store.TitleHistory().OrderByDescending(x=>x.Captured).ToArray();
        }catch(Exception){
            history=[];table.ItemsSource=null;open.IsEnabled=false;
            empty.Text="无法读取本机历史，请稍后刷新。";
            summary.Text="本次读取失败，未沿用旧结果。";
            detail.Text=aliases.Text="";
            return;
        }
        Filter();
    }

    void Filter(){
        var query=search.Text.Trim();
        var selected=table.SelectedItem as TitleEvidence;
        var rows=history.Where(row=>{
            if(state.SelectedIndex>0&&row.State!=state.SelectedItem as string)return false;
            if(exactId!=null)return row.Id==exactId;
            return query==""||new[]{row.Site,row.Id,row.Before,row.After,row.Note,row.State}
                .Any(value=>value?.Contains(query,StringComparison.OrdinalIgnoreCase)==true);
        }).ToArray();
        updating=true;
        table.ItemsSource=rows;
        table.SelectedItem=rows.FirstOrDefault(x=>x==selected)??rows.FirstOrDefault();
        updating=false;
        var scope=exactId==null?"":$"精确 ID：{exactId}  ·  ";
        var pending=history.GroupBy(e=>(e.Site,e.Id,e.Season)).Select(g=>g.MaxBy(e=>e.Captured)!)
            .Count(e=>e.State is "待复核" or "人工核实");
        summary.Text=scope+$"显示 {rows.Length} / {history.Length} 条  ·  全库最新仍待核实 {pending} 个番季";
        empty.Text=rows.Length>0?"":history.Length==0?"暂无变更记录。":"没有匹配记录，请调整筛选条件。";
        ShowSelection();
    }

    void ShowSelection(){
        var selected=table.SelectedItem as TitleEvidence;
        var id=selected?.Id??exactId;
        open.IsEnabled=!string.IsNullOrWhiteSpace(id);
        detail.Text=selected==null?"当前没有选中的历史记录。":
            $"{selected.Site} · {selected.Id} · 第 {selected.Season} 季 · {selected.State}  |  {selected.Before} → {selected.After}\n理由：{selected.Note}";
        aliases.Text="";
        if(string.IsNullOrWhiteSpace(id))return;
        try{
            if(!protections.TryGetValue(id,out var names)){
                using var store=new Store(RuntimePaths.Database);
                protections[id]=names=store.ProtectedTitles(id);
            }
            aliases.Text=$"保护名称（{names.Length}）："+(names.Length==0?"暂无记录":string.Join("、",names));
        }catch(Exception){aliases.Text="保护名称暂时无法读取，请刷新后核实。";}
    }
}
