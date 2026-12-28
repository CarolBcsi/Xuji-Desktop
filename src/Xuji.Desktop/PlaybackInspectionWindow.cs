using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class PlaybackInspectionWindow:Window {
    sealed record Entry(PlaybackInspection Record,string Provider){
        public string Route=>Provider+" · "+Record.Line;
        public string Work=>$"{Record.Title} · 第 {Record.Episode} 话";
        public string Result=>Record.Result switch{"疑似广告，已跳过"=>"疑似广告","查验不完整，已跳过"=>"未完成",_=>Record.Result};
        public string Current=>Record.Blocked?"已屏蔽":"未屏蔽";
        public string Caption=>Record.Caption;
        public string At=>Record.CheckedAt.LocalDateTime.ToString("MM-dd HH:mm");
        public string Detail=>Work+"　"+Route+"\n"+Record.Result+
            (Record.FirstHit is double s?$" · 首次命中 {(int)s/60:D2}:{(int)s%60:D2}":"")+
            $" · 抽检 {Record.Samples} 帧 · 字幕{Caption} · {Current} · {Record.CheckedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}";
    }
    internal PlaybackInspectionWindow(Store db,Func<string,string>? display=null){
        Title="线路检测记录";
        Width=960;Height=550;MinWidth=660;MinHeight=390;
        MaxWidth=Math.Max(MinWidth,SystemParameters.WorkArea.Width);
        MaxHeight=Math.Max(MinHeight,SystemParameters.WorkArea.Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SourceUi.Dialog(this);
        var gridStyle=SourceUi.ReadableCell();
        gridStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        var root=new DockPanel{Margin=new Thickness(16),Background=Background};
        Content=root;
        void Add(FrameworkElement item,Dock side=Dock.Top){DockPanel.SetDock(item,side);root.Children.Add(item);}
        var count=new TextBlock{Name="InspectionCount",VerticalAlignment=VerticalAlignment.Center,Foreground=SourceUi.Secondary};
        Add(SourceUi.Heading("\uE9D9","线路检测记录",count));
        var hint=new TextBlock{Text="按集抽检画面，确认广告后屏蔽该线路。疑似广告或检测不完整时只跳过本次。未检测的线路不计入结果。",
            TextWrapping=TextWrapping.Wrap,Foreground=SourceUi.Secondary,Margin=new Thickness(0,0,0,8)};
        Add(hint);
        var search=new TextBox{Name="InspectionSearch",MinWidth=120,Padding=new Thickness(6,4,6,4)};
        var filter=new ComboBox{Name="InspectionFilter",MinWidth=130,Margin=new Thickness(8,0,0,0),SelectedIndex=0,
            ItemsSource=new[]{"全部检测结果","确认有广告","疑似或未完成","抽检未见广告","当前已屏蔽"}};
        var refresh=new Button{Name="InspectionRefresh",Content="刷新",Padding=new Thickness(12,4,12,4),Margin=new Thickness(8,0,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(search,"查找番名、来源或线路");
        System.Windows.Automation.AutomationProperties.SetName(filter,"按检测结果筛选");
        var bar=new DockPanel{Margin=new Thickness(0,0,0,10)};
        foreach(var button in new Control[]{refresh,filter}){DockPanel.SetDock(button,Dock.Right);bar.Children.Add(button);}
        bar.Children.Add(new Label{Content="番名、来源或线路",Target=search,VerticalContentAlignment=VerticalAlignment.Center});
        bar.Children.Add(search);
        Add(bar);
        var table=new DataGrid{Name="Inspections",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
            EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single,CanUserReorderColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=45,ColumnHeaderHeight=32,RowHeaderWidth=0,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,Background=Brushes.White};
        foreach(var (label,field,weight) in new[]{("来源与线路","Route",2.0),("作品与集数","Work",2.5),
                 ("检测结果","Result",1.55),("当前状态","Current",1.05),("检测时间","At",1.4)}){
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(field),
                SortMemberPath=field=="At"?"Record.CheckedAt":field,ElementStyle=field is "Route" or "Work"?gridStyle:SourceUi.ReadableCell(),
                Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
        }
        var bottom=new DockPanel{Margin=new Thickness(0,10,0,0)};
        var close=new Button{Content="关闭",IsCancel=true,Padding=new Thickness(14,5,14,5),VerticalAlignment=VerticalAlignment.Center};
        close.Click+=(_,_)=>Close();
        var details=new TextBlock{Name="InspectionDetail",TextWrapping=TextWrapping.Wrap,MinHeight=43,
            VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)};
        DockPanel.SetDock(close,Dock.Right);bottom.Children.Add(close);bottom.Children.Add(details);Add(bottom,Dock.Bottom);
        root.Children.Add(SourceUi.List(table,"暂无匹配的检测记录。"));
        Entry[] all=[];
        void Detail()=>details.Text=table.SelectedItem is Entry selected?selected.Detail:
            all.Length==0?"尚未检测到原片。接收正片后会在这里显示检测结果。":"清空搜索或切换筛选条件后再试。";
        void Filter(){
            string query=search.Text.Trim();
            bool Match(Entry e)=>filter.SelectedIndex switch{
                1=>e.Result=="检测到广告",2=>e.Record.Result.Contains("已跳过"),3=>e.Result=="抽检未见广告",
                4=>e.Record.Blocked,_=>true
            };
            var rows=all.Where(e=>Match(e)&&(query.Length==0||e.Route.Contains(query,StringComparison.OrdinalIgnoreCase)||
                e.Work.Contains(query,StringComparison.CurrentCultureIgnoreCase))).ToArray();
            count.Text=$"{rows.Length} / {all.Length} 条";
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
