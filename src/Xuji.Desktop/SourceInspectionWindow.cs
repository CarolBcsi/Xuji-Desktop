using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

// Only the latest completed inspection is kept in memory. Its labels refer to the
// show, season and network setting at the time of the request.
internal sealed record SourceInspectionSnapshot(string Show,string Title,int Season,string Network,
    DateTimeOffset CheckedAt,SourceCheck[] Results);

internal sealed class SourceInspectionWindow : Window {
    sealed record Item(int Rank,SourceCheck Data){
        public string Provider=>SourceWorkspace.Friendly(Data.Provider);
        public string Result=>Data.NeedsVerification?"需要验证":Data.Episodes>0?"已读分集":
            Data.Search is "已停用" or "本季已固定其他来源" or "仅本地导入"?"未请求":"未读到分集";
        public string Episodes=>Data.Episodes>0?Data.Episodes.ToString():"—";
        public string Simplified=>Data.Simplified.Length>0?Data.Simplified.Length.ToString():"—";
    }
    internal SourceInspectionWindow(SourceInspectionSnapshot report){
        SourceUi.Dialog(this);
        Title="来源检测结果";Width=960;Height=650;MinWidth=690;MinHeight=475;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var rows=report.Results.Select((check,index)=>new Item(index+1,check)).ToArray();
        var root=new DockPanel{Margin=new Thickness(16,14,16,14)};
        Content=new Border{Child=root,Background=SourceUi.Canvas};
        var stamp=new TextBlock{Text=$"网络设置 {report.Network}   ·   {report.CheckedAt:MM-dd HH:mm:ss}",
            Foreground=SourceUi.Secondary,VerticalAlignment=VerticalAlignment.Center};
        var description=new TextBlock{Name="InspectionSummary",Foreground=SourceUi.Secondary,TextWrapping=TextWrapping.Wrap,
            Text=$"来源 {rows.Length}   ·   已读分集 {rows.Count(x=>x.Data.Episodes>0)}   ·   含简中 {rows.Count(x=>x.Data.Simplified.Length>0)}   ·   需要验证 {rows.Count(x=>x.Data.NeedsVerification)}"};
        var filter=new ComboBox{Name="InspectionScope",Width=136,SelectedIndex=0,
            ItemsSource=new[]{"全部结果","已读分集","含简中","需要验证","未读到分集","未请求"}};
        var query=new TextBox{Name="InspectionFilter",Width=200};
        var count=new TextBlock{Name="InspectionCount",Margin=new Thickness(12,0,0,0),
            Foreground=SourceUi.Accent,VerticalAlignment=VerticalAlignment.Center};
        var line=new WrapPanel{Margin=new Thickness(0,7,0,0),Children={
            SourceUi.Search(query,"来源、线路或结果"),filter,count}};
        var head=SourceUi.Card(new StackPanel{Children={
            SourceUi.Heading("\uE9D9",$"{report.Title} · 第 {report.Season} 季",stamp),description,line}});
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var detail=new TextBlock{Name="InspectionDetail",TextWrapping=TextWrapping.Wrap};
        var ani=new Button{Name="InspectionAniCh",Content="在 AniCh 中核对本番线路",
            HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,6,0,0)};
        var footer=SourceUi.Card(new StackPanel{Children={
            new ScrollViewer{Content=detail,MaxHeight=74,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},
            ani,new TextBlock{Foreground=SourceUi.Secondary,Margin=new Thickness(0,6,0,0),TextWrapping=TextWrapping.Wrap,
                Text="检测只读取搜索与分集信息。含简中统计包含简繁双字幕，尚未核验 1080p、广告或下载结果。"}}});
        footer.Margin=new Thickness(0,9,0,0);
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var grid=new DataGrid{Name="InspectionRows",IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
            SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column};
        foreach(var (name,path,width) in new[]{("顺序","Rank",54),("来源","Provider",161),("结果","Result",112),
            ("分集","Episodes",60),("含简中","Simplified",73),("搜索反馈","Data.Search",0)})
            grid.Columns.Add(new DataGridTextColumn{Header=name,Binding=new Binding(path){Mode=BindingMode.OneWay},
                SortMemberPath=path switch{"Episodes"=>"Data.Episodes","Simplified"=>"Data.Simplified.Length",_=>path},
                Width=width>0?new DataGridLength(width):new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=width>0?width:122});
        root.Children.Add(SourceUi.List(grid,"没有符合筛选条件的检测结果。"));
        void Select(){
            var check=(grid.SelectedItem as Item)?.Data;
            ani.Visibility=check is {ExactTitle.Length:>0}&&check.Provider.StartsWith("AniCh",StringComparison.Ordinal)?
                Visibility.Visible:Visibility.Collapsed;
            detail.Text=check==null?"选择一行查看对应的分集和线路说明。":
                $"{SourceWorkspace.Friendly(check.Provider)}  ·  {check.Search}\n{check.Detail}";
            detail.Foreground=check?.NeedsVerification==true?SourceUi.Danger:SourceUi.Ink;
        }
        void Filter(){
            var key=query.Text.Trim();
            var selected=grid.SelectedItem as Item;
            var visible=rows.Where(x=>(filter.SelectedIndex switch{
                0=>true,2=>x.Data.Simplified.Length>0,_=>x.Result==filter.SelectedItem as string
            })&&(key==""||x.Provider.Contains(key,StringComparison.OrdinalIgnoreCase)||
                x.Data.Search.Contains(key,StringComparison.OrdinalIgnoreCase)||
                x.Data.Detail.Contains(key,StringComparison.OrdinalIgnoreCase))).ToArray();
            grid.ItemsSource=visible;
            grid.SelectedItem=selected!=null&&visible.Contains(selected)?selected:visible.FirstOrDefault();
            count.Text=$"显示 {visible.Length} / {rows.Length}";
            Select();
        }
        ani.Click+=(_,_)=>{
            if(grid.SelectedItem is Item item&&item.Data.ExactTitle!="")
                new AniChWindow(item.Data.ExactTitle){Owner=this}.ShowDialog();
        };
        grid.SelectionChanged+=(_,_)=>Select();
        query.TextChanged+=(_,_)=>Filter();filter.SelectionChanged+=(_,_)=>Filter();Filter();
    }
}
