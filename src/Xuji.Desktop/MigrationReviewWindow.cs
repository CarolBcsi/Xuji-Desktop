using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class MigrationReviewWindow:Window {
    readonly DataGrid items=new(){IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,
        SelectionUnit=DataGridSelectionUnit.FullRow,CanUserAddRows=false,AutoGenerateColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column};
    readonly TextBlock progress=Label(),status=Label(),selected=Label();
    readonly ProgressBar bar=new(){Height=6,Margin=new Thickness(4)};
    readonly ComboBox reason=new(){Width=300},kind=new(){Width=120},state=new(){Width=110};
    readonly TextBox search=new(){Width=145,MaxLength=120,ToolTip="查找编号、来源或依据"};
    readonly Button pick=Button("选择隔离副本"),refresh=Button("重新核对"),local=Button("只看本机"),
        cancel=Button("取消核对"),keep=Button("保留隔离"),withdraw=Button("撤回复核");
    MigrationReviewBoard? board;
    CancellationTokenSource? pending;
    string? folder;
    static TextBlock Label(string text="")=>new(){Text=text,Margin=new Thickness(4),TextWrapping=TextWrapping.Wrap};
    static Button Button(string caption)=>new(){Content=caption,Padding=new Thickness(10,5,10,5)};
    static WrapPanel Line(params FrameworkElement[] fields){
        var row=new WrapPanel();
        foreach(var field in fields){
            field.VerticalAlignment=VerticalAlignment.Center;
            field.Margin=new Thickness(4);
            row.Children.Add(field);
        }
        return row;
    }
    public MigrationReviewWindow(string? directory=null){
        Title="迁移 · 孤儿凭据逐项复核";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=980;Height=730;MinWidth=700;MinHeight=585;
        folder=directory;
        var panel=new DockPanel{Margin=new Thickness(12)};
        Content=panel;
        var head=new StackPanel();
        DockPanel.SetDock(head,Dock.Top);
        head.Children.Add(Label("只记录单条历史凭据继续隔离；撤回仅恢复待复核。两项操作都不做归并、不授权、不启动任务，也不代表整库验收。"));
        head.Children.Add(Line(pick,refresh,local,cancel));
        head.Children.Add(status);
        head.Children.Add(progress);
        head.Children.Add(bar);
        state.ItemsSource=new[]{"全部进度","待复核","保留隔离","依据异常"};
        state.SelectedIndex=0;
        head.Children.Add(Line(reason,kind,state,Line(Label("查找"),search)));
        panel.Children.Add(head);
        var bottom=new StackPanel();
        DockPanel.SetDock(bottom,Dock.Bottom);
        var detail=new ScrollViewer{Content=selected,Height=118,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        bottom.Children.Add(detail);
        bottom.Children.Add(Line(keep,withdraw,Label("仅对当前选中行生效，写入时再次校验。")));
        panel.Children.Add(bottom);
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(4)));
        foreach(var (label,path,width) in new[]{("分类 / 编号","Key",215),("复核进度","State",105),("隔离依据","Reason",0),("事件数","Events.Length",75)})
            items.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=style,Binding=new Binding(path),
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        panel.Children.Add(items);

        pick.Click+=async (_,_)=>{
            var picker=new OpenFolderDialog{Title="请选择迁移时的只读隔离副本根目录"};
            if(picker.ShowDialog(this)!=true)return;
            folder=picker.FolderName;
            await LoadBoard();
        };
        local.Click+=async (_,_)=>{folder=null;await LoadBoard();};
        refresh.Click+=async (_,_)=>await LoadBoard();
        cancel.Click+=(_,_)=>pending?.Cancel();
        foreach(var box in new[]{reason,kind,state})box.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        items.SelectionChanged+=(_,_)=>{detail.ScrollToTop();Selection();};
        keep.Click+=async (_,_)=>await Confirm(true);
        withdraw.Click+=async (_,_)=>await Confirm(false);
        Loaded+=async (_,_)=>await LoadBoard();
        Closing+=(_,e)=>{
            if(pending==null)return;
            e.Cancel=true;
            pending.Cancel();
            status.Text="正在结束核对，请稍后再关闭。";
        };
        Selection();
    }

    static string Chosen(ComboBox box)=>box.SelectedIndex>0?(string)box.SelectedItem:"";
    static void Groups(ComboBox box,IEnumerable<string> values,string all){
        var current=Chosen(box);
        var list=values.Distinct().Order().Prepend(all).ToArray();
        box.ItemsSource=list;
        box.SelectedIndex=Math.Max(0,Array.IndexOf(list,current));
    }
    void Filter(string? focus=null){
        if(board==null)return;
        var rows=board.Filter(Chosen(reason),Chosen(kind),Chosen(state),search.Text).ToArray();
        items.ItemsSource=rows;
        items.SelectedItem=focus==null?null:rows.FirstOrDefault(x=>x.Key==focus);
        if(items.SelectedItem!=null)items.ScrollIntoView(items.SelectedItem);
        progress.Text=$"本机已复核 {board.Confirmed} / {board.Items.Length}  ·  待复核 {board.Pending}  ·  依据异常 {board.Invalid}  ·  当前筛选 {rows.Length} 条，其中已复核 {rows.Count(x=>x.Reviewed)} 条";
        bar.Maximum=Math.Max(1,board.Items.Length);
        bar.Value=board.Confirmed;
        Selection();
    }
    void Selection(){
        keep.IsEnabled=withdraw.IsEnabled=false;
        if(items.SelectedItem is not MigrationReviewItem row){
            selected.Text=board?.Items.Length==0?"本机没有孤儿凭据。":"选择一条记录以查看证据与复核历史。";
            return;
        }
        var log=string.Join("\n",row.Events.Reverse().Select(x=>$"#{x.Id}  {x.At}  {x.Action}"));
        selected.Text=$"{row.Key}  ·  {row.Reason}  ·  {row.Source}\n{row.Detail}\n证据摘要：{row.Evidence}"+
            (row.Block==""?"":"\n"+row.Block)+"\n"+(log==""?"暂无复核事件":log);
        if(pending!=null||row.Fingerprint==""||folder==null)return;
        keep.IsEnabled=!row.Reviewed;
        withdraw.IsEnabled=row.Reviewed;
    }
    async Task Confirm(bool retain){
        if(items.SelectedItem is not MigrationReviewItem row||pending!=null||row.Fingerprint==""||folder==null)return;
        var action=retain?"保留隔离":"撤回复核";
        if(MessageBox.Show(this,$"{row.Key}  ·  {row.Source}\n{row.Reason}\n{row.Detail}\n\n仅本条：{action}？不会改动原账、关联、权限或任务。",
            "逐条复核",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await LoadBoard(row,retain);
    }
    async Task LoadBoard(MigrationReviewItem? target=null,bool retain=false){
        if(pending!=null)return;
        var focus=target?.Key??(items.SelectedItem as MigrationReviewItem)?.Key;
        var path=folder;
        using var cts=MediaWorkScope.Link();
        pending=cts;
        cancel.IsEnabled=true;
        pick.IsEnabled=local.IsEnabled=refresh.IsEnabled=items.IsEnabled=false;
        board=null;
        items.ItemsSource=null;
        Selection();
        progress.Text="";
        bar.Value=0;
        status.Text=path==null?"正在读取本机复核进度…":"正在只读核对副本、凭据及历史事件…";
        try{
            var result=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return target==null?db.MigrationReviews(path,cts.Token):db.SetMigrationReview(path!,target.Key,target.Fingerprint,retain,cts.Token);
            },cts.Token);
            Groups(reason,result.Items.Select(x=>x.Reason),"全部隔离依据");
            Groups(kind,result.Items.Select(x=>x.Kind),"全部分类");
            board=result;
            Filter(focus);
            status.Text=result.Block!=""?result.Block:target==null?"副本已核对。请逐条核实依据，再确认保留隔离。":
                $"{target.Key} 已{(retain?"确认保留隔离":"撤回复核")}，原账与关联未变。";
        }catch(OperationCanceledException){status.Text="已取消。请重新核对。";}
        catch(Exception ex){status.Text="未完成复核："+ex.Message+" 可选择“只看本机”查看留档。";}
        finally{
            pending=null;
            cancel.IsEnabled=false;
            pick.IsEnabled=local.IsEnabled=refresh.IsEnabled=items.IsEnabled=true;
            Selection();
        }
    }
}
