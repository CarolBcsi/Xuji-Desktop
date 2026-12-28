using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class NativeRepairPanel : UserControl {
    readonly ComboBox filter=new(){ItemsSource=new[]{"全部","需要补档","待核","目录未见","已有公开","锁定","退回","仅自见","公开限流","本地修订"},SelectedIndex=0,MinWidth=110,Padding=new Thickness(6)};
    readonly TextBox query=new(){MinWidth=190,Padding=new Thickness(7),Margin=new Thickness(8,0,8,0),ToolTip="搜索番名、稿件标题、旧稿或公开稿编号、平台原因"};
    readonly TextBlock summary=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly TextBlock reason=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6,10,6,8),MaxHeight=102};
    readonly Button old=new(){Content="查看原稿",Padding=new Thickness(10,5,10,5)};
    readonly Button other=new(){Content="对照公开稿",Margin=new Thickness(8,0,0,0),Padding=new Thickness(10,5,10,5)};
    readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,RowHeight=34,SelectionMode=DataGridSelectionMode.Single};
    NativeRepairRow[] rows=[];
    bool synced;
    public event Action<string>? Navigate;
    public NativeRepairPanel(){
        var dock=new DockPanel{Margin=new Thickness(10)};
        var top=new StackPanel{Children={new WrapPanel{Children={filter,query,old,other}},summary}};
        DockPanel.SetDock(top,Dock.Top);dock.Children.Add(top);
        DockPanel.SetDock(reason,Dock.Bottom);dock.Children.Add(reason);
        foreach(var (caption,key,width) in new[]{("对照结论","Action",98),("旧稿","Status",80),("番剧","Show",205),("集号","Episode",62),("标题","Title",295),("原稿 BV","OldBvid",145),("公开稿线索","Replacement",165),("判断依据","Reason",360)})
            grid.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=CreatorLabels.Cell(),Binding=new Binding(key){Mode=BindingMode.OneWay}});
        CreatorTableLayout.Fit<NativeRepairRow>(grid,
            [(98,0),(82,0),(-3,0),(56,0),(-4,0),(142,1150),(154,990),(-3,840)],
            (i,r)=>i switch{5=>CreatorTableLayout.Meaningful(r.OldBvid),6=>CreatorTableLayout.Meaningful(r.Replacement),
                7=>CreatorTableLayout.Meaningful(r.Reason),_=>true});
        CreatorLabels.CopyDetails<NativeRepairRow>(grid,"复制补档依据和原稿编号",r=>
            $"{r.Title}\n{r.Action} · {r.Status} · {r.Reason}\n{r.OldBvid} · {r.OldAid} · {r.Replacement}");
        dock.Children.Add(CreatorVisual.Table(grid,"当前没有符合条件的补档记录"));Content=dock;
        filter.SelectionChanged+=(_,_)=>Apply();
        query.TextChanged+=(_,_)=>Apply();
        grid.SelectionChanged+=(_,_)=>Describe();
        old.Click+=(_,_)=>{if(grid.SelectedItem is NativeRepairRow r)Navigate?.Invoke(r.OldBvid);};
        other.Click+=(_,_)=>{if(grid.SelectedItem is NativeRepairRow {Action:"已有公开"} r)Navigate?.Invoke(r.Replacement);};
        Apply();
    }
    public void SetRows(NativeRepairRow[]? data){
        synced=data!=null;rows=data??[];
        if(!synced){query.Clear();filter.SelectedIndex=0;}
        Apply();
    }
    void Apply(){
        var term=query.Text.Trim();string tag=(string)filter.SelectedItem;
        bool Hit(string value)=>value.Contains(term,StringComparison.OrdinalIgnoreCase);
        var visible=rows.Where(r=>(filter.SelectedIndex==0||r.Status==tag||r.Action==tag)&&
            (Hit(r.Show)||Hit(r.Title)||Hit(r.OldAid)||Hit(r.OldBvid)||Hit(r.Replacement)||Hit(r.Reason))).ToArray();
        grid.ItemsSource=visible;
        if(visible.Length>0)grid.SelectedIndex=0;
        summary.Text=!synced?"等待本账号完整目录。":$"已开启投稿的番剧 · 显示 {visible.Length} / {rows.Length} 条旧稿  ·  补档缺口 {rows.Count(x=>x.Action=="需要补档")}  ·  待核 {rows.Count(x=>x.Action=="待核")}  ·  已有公开 {rows.Count(x=>x.Action=="已有公开")}  ·  公开限流 {rows.Count(x=>x.Status=="公开限流")}。对照结果不触发重投或删除。";
        Describe();
    }
    void Describe(){
        var row=grid.SelectedItem as NativeRepairRow;
        old.IsEnabled=row!=null&&row.Status!="目录未见";other.IsEnabled=row?.Action=="已有公开";
        reason.Text=row==null?"":string.Join(" · ",new[]{row.Title,row.Reason,row.OldBvid,
            CreatorTableLayout.Meaningful(row.Replacement)?"公开稿 "+row.Replacement:""}.Where(CreatorTableLayout.Meaningful));
        reason.ToolTip=reason.Text;
    }
}
