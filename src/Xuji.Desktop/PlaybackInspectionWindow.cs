using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class PlaybackInspectionWindow:Window {
    internal const string Guide="查看近期实片抽检。可按番名、来源、广告结果或字幕筛选，不会启动下载或重新扫描。";
    internal static void ShowLatest(Window owner){
        try{
            using var db=new Store(RuntimePaths.Database);
            new PlaybackInspectionWindow(db,SourceWorkspace.Friendly){Owner=owner}.ShowDialog();
        }catch(Exception ex)when(ex is InvalidOperationException or System.IO.IOException or System.IO.InvalidDataException or
            Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){
            MessageBox.Show(owner,"暂时无法读取本机检查记录，请稍后重试。","广告与字幕检查",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
    sealed record Entry(PlaybackInspection Record,string Provider){
        public string Route=>Provider+" · "+Record.Line;
        public string Work=>$"{Record.Title} · 第 {Record.Episode} 话";
        public string Result=>Record.Result switch{
            "抽检未见广告"=>"未检出","检测到广告"=>"确认广告","疑似广告，已跳过"=>"疑似广告",
            "查验不完整，已跳过"=>"未完成","署名大面积遮挡，已跳过"=>"署名遮挡",_=>Record.Result};
        public string Current=>Record.Blocked?"已屏蔽":"未屏蔽";
        public string Caption=>Record.Caption switch{
            "非中文" or "无字幕" or "简中" or "简繁" or "繁中"=>Record.Caption,_=>"简繁未知"};
        public string At=>Record.CheckedAt.LocalDateTime.ToString("MM-dd HH:mm");
        public string Detail=>Work+"　"+Route+"\n"+Record.Result+
            (Record.FirstHit is double s?$" · 首次命中 {(int)s/60:D2}:{(int)s%60:D2}":"")+
            $" · 抽检 {Record.Samples} 帧 · 字幕 {Caption} · 当前{Current} · {Record.CheckedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}"+
            (Caption is "非中文" or "无字幕"?"\n本候选不作原片。自动下载将尝试其他可用来源。":"");
    }
    internal PlaybackInspectionWindow(Store db,Func<string,string>? display=null){
        Title="广告与字幕检查 · 线路检测记录";
        Width=960;Height=550;MinWidth=660;MinHeight=390;
        MaxWidth=Math.Max(MinWidth,SystemParameters.WorkArea.Width);
        MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SourceUi.Dialog(this);
        var gridStyle=SourceUi.ReadableCell();
        gridStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        var root=new DockPanel{Margin=new Thickness(14,10,14,10),Background=Background};
        Content=root;
        void Add(FrameworkElement item,Dock side=Dock.Top){DockPanel.SetDock(item,side);root.Children.Add(item);}
        var count=new TextBlock{Name="InspectionCount",VerticalAlignment=VerticalAlignment.Center,Foreground=SourceUi.Secondary};
        Add(SourceUi.Heading("\uE9D9","广告与字幕检查",count));
        var hint=new TextBlock{Name="InspectionGuide",Text=
            $"本机每 {ProgrammeAd.Step} 秒抽一帧查画面博彩推广，可能漏检或误判。普通字幕组和压制署名保留，不查语音。\n"+
            "确认博彩广告才屏蔽对应线路。疑似、检查未完或片中署名持续大面积遮挡时换源，不封线。\n"+
            "简繁未知不等于无字幕。非中文或明确无字幕时，自动下载只跳过当前候选，继续尝试其他源。",
            TextWrapping=TextWrapping.Wrap,Foreground=SourceUi.Secondary,Margin=new Thickness(0,0,0,7)};
        Add(hint);
        var search=new TextBox{Name="InspectionSearch",MinWidth=120,Padding=new Thickness(6,4,6,4)};
        var filter=new ComboBox{Name="InspectionFilter",Width=158,Margin=new Thickness(8,0,0,0),SelectedIndex=0,
            ItemsSource=new[]{"全部检查结果","确认有广告","疑似或未完成","抽检未见广告","当前已屏蔽",
                "字幕 · 非中文","字幕 · 无字幕","字幕 · 简繁未知","字幕 · 简中或简繁","字幕 · 繁中","署名遮挡"}};
        var refresh=new Button{Name="InspectionRefresh",Content="刷新记录",Padding=new Thickness(12,4,12,4),Margin=new Thickness(8,0,0,0),
            ToolTip="重新读取最近的本机检查结果和当前屏蔽状态。不会再次扫描原片。"};
        System.Windows.Automation.AutomationProperties.SetName(search,"查找番名、来源、线路或字幕");
        System.Windows.Automation.AutomationProperties.SetName(filter,"按检测结果筛选");
        var bar=new DockPanel{Margin=new Thickness(0,0,0,7)};
        foreach(var button in new Control[]{refresh,filter}){DockPanel.SetDock(button,Dock.Right);bar.Children.Add(button);}
        bar.Children.Add(new Label{Content="番名、来源、线路或字幕",Target=search,VerticalContentAlignment=VerticalAlignment.Center});
        bar.Children.Add(search);
        Add(bar);
        var table=new DataGrid{Name="Inspections",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
            EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single,CanUserReorderColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=45,ColumnHeaderHeight=32,RowHeaderWidth=0,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,Background=Brushes.White};
        foreach(var (label,field,weight) in new[]{("作品与集数","Work",2.4),("来源与线路","Route",1.8),
                 ("字幕","Caption",1.15),("广告检查","Result",1.15),("当前线路","Current",1.15),("检查时间","At",1.55)}){
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(field),
                SortMemberPath=field=="At"?"Record.CheckedAt":field,ElementStyle=field is "Route" or "Work"?gridStyle:SourceUi.ReadableCell(),
                Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
        }
        var bottom=new DockPanel{Margin=new Thickness(0,6,0,0)};
        var close=new Button{Content="关闭",IsCancel=true,Padding=new Thickness(14,5,14,5),VerticalAlignment=VerticalAlignment.Center};
        close.Click+=(_,_)=>Close();
        var details=new TextBlock{Name="InspectionDetail",TextWrapping=TextWrapping.Wrap,MinHeight=43,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
        var detailView=new ScrollViewer{Content=details,MaxHeight=63,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        DockPanel.SetDock(close,Dock.Right);bottom.Children.Add(close);bottom.Children.Add(detailView);Add(bottom,Dock.Bottom);
        root.Children.Add(SourceUi.List(table,"暂无匹配的实片检查记录。"));
        table.RowHeight=45;
        Entry[] all=[];
        void Detail(){
            details.Text=table.SelectedItem is Entry selected?selected.Detail:
                all.Length==0?"尚未收到实片检查记录。接收原片时会自动抽检，之后可在这里查看结果。":"清空搜索或切换筛选条件后再试。";
            detailView.ScrollToTop();
        }
        void Filter(){
            string query=search.Text.Trim();
            bool Match(Entry e)=>filter.SelectedIndex switch{
                1=>e.Result=="确认广告",2=>e.Result is "疑似广告" or "未完成",3=>e.Result=="未检出",
                4=>e.Record.Blocked,5=>e.Caption=="非中文",6=>e.Caption=="无字幕",7=>e.Caption=="简繁未知",
                8=>e.Caption is "简中" or "简繁",9=>e.Caption=="繁中",10=>e.Result=="署名遮挡",_=>true
            };
            var rows=all.Where(e=>Match(e)&&(query.Length==0||e.Route.Contains(query,StringComparison.OrdinalIgnoreCase)||
                e.Work.Contains(query,StringComparison.CurrentCultureIgnoreCase)||e.Caption.Contains(query)||
                e.Result.Contains(query)||e.Record.Source.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
            count.Text=$"近期记录 {rows.Length} / {all.Length} 条";
            table.ItemsSource=rows;
            table.SelectedIndex=rows.Length>0?0:-1;
            Detail();
        }
        void Reload(){
            try{
                all=db.AllPlaybackInspections().Select(x=>new Entry(x,display?.Invoke(x.Provider)??x.Provider)).ToArray();
                Filter();
            }catch(Exception e)when(e is InvalidOperationException or System.IO.IOException or System.IO.InvalidDataException or
                Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException){
                details.Text="检测记录暂时不可读，保留上次结果。请稍后刷新。";
            }
        }
        table.SelectionChanged+=(_,_)=>Detail();
        filter.SelectionChanged+=(_,_)=>Filter();search.TextChanged+=(_,_)=>Filter();
        refresh.Click+=(_,_)=>Reload();
        Reload();
    }
}
