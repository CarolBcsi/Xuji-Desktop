using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class LegacyReceiptPanel:UserControl {
    readonly ComboBox filter=new(){Width=130,ItemsSource=new[]{"全部","公开限流","退回","锁定","审核中","公开","仅自见",
        "精确回执","归属已核","待核对","有原片候选","原片证据不足","旧成片缺失","无旧回执"},SelectedIndex=0};
    readonly TextBox query=new(){Width=240,Margin=new Thickness(8,0,8,0),ToolTip="搜索番名、标题、集号、状态、编号或候选文件名"};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly DataGrid grid=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,RowHeight=32};
    readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=88,MaxHeight=140,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(6)};
    readonly Button export=new(){Content="导出筛选结果",IsEnabled=false,Padding=new Thickness(8,3,8,3),Margin=new Thickness(10,0,0,0)};
    readonly TextBlock feedback=new(){TextWrapping=TextWrapping.Wrap};
    LegacyReceiptRow[] rows=[],filtered=[];
    DateTimeOffset captured;
    string summary="";
    CancellationTokenSource? loading;

    internal LegacyReceiptPanel(){
        var root=new DockPanel{Margin=new Thickness(10)};
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="旧投稿回执对照 · 仅供核实。文件名匹配不能证明无片尾、原片来源或发布权，不会据此自动补档。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,4,4,8)});
        var reset=new Button{Content="重置",Padding=new Thickness(8,3,8,3)};
        header.Children.Add(new WrapPanel{Children={filter,new TextBlock{Text="   搜索",VerticalAlignment=VerticalAlignment.Center},query,reset,export}});
        header.Children.Add(status);
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var bottom=new StackPanel{Children={detail,feedback}};
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        foreach(var (label,field,width) in new[]{("状态","Status",94),("投稿标题","Title",280),("核对结果","Check",170),
            ("素材线索","Evidence",150),("旧成片","Render",152),("集号","Episode",58),("原合集","Collection",104),
            ("AID","Aid",148),("BVID","Bvid",130),("番名","Show",215)}){
            grid.Columns.Add(new DataGridTextColumn{Header=label,Width=width,ElementStyle=CreatorLabels.Cell(),Binding=new Binding(field){Mode=BindingMode.OneWay}});
        }
        CreatorTableLayout.Fit<LegacyReceiptRow>(grid,
            [(92,0),(-4,0),(144,0),(150,0),(-2,810),(54,730),(106,1400),(144,1550),(140,1250),(-3,1030)],
            (i,r)=>i switch{4=>CreatorTableLayout.Meaningful(r.Render),5=>r.Episode>0,6=>r.Collection>0,
                7=>r.Aid>0,8=>CreatorTableLayout.Meaningful(r.Bvid),9=>CreatorTableLayout.Meaningful(r.Show),_=>true});
        CreatorLabels.CopyDetails<LegacyReceiptRow>(grid,"复制旧回执与稿件编号",x=>detail.Text);
        root.Children.Add(CreatorVisual.Table(grid,"当前没有可显示的旧回执"));Content=root;
        status.Foreground=CreatorVisual.Muted;status.FontSize=13;
        detail.Visibility=Visibility.Collapsed;
        detail.TextChanged+=(_,_)=>detail.Visibility=detail.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        grid.SelectionChanged+=(_,_)=>Describe();
        filter.SelectionChanged+=(_,_)=>Filter();
        query.TextChanged+=(_,_)=>Filter();
        reset.Click+=(_,_)=>{query.Clear();filter.SelectedIndex=0;};
        export.Click+=(_,_)=>Export();
        SizeChanged+=(_,e)=>{
            detail.MinHeight=e.NewSize.Height<410?42:88;
            detail.MaxHeight=Math.Max(detail.MinHeight,Math.Min(140,e.NewSize.Height*.23));
        };
        SetData(null,null);
    }

    internal async void SetData(CreatorDirectory? data,Store? db){
        loading?.Cancel();
        rows=filtered=[];grid.ItemsSource=null;detail.Clear();export.IsEnabled=false;feedback.Text="";
        if(data==null||db==null){
            summary=status.Text="请先完整同步账号目录。";
            query.Clear();filter.SelectedIndex=0;
            return;
        }
        using var op=new CancellationTokenSource();
        loading=op;
        summary=status.Text="正在核对旧回执与本机素材目录…";
        try{
            // Store belongs to the caller and may be disposed immediately after SetData.
            var library=db.Shows().ToArray();
            var result=await Task.Run(()=>{
                var receipts=LegacyReceipts.Read(Path.Combine(AppContext.BaseDirectory,LegacyReceipts.Name));
                var folder=TrackedLocalFiles.Locate();
                var media=LegacyLocalMedia.Scan(folder==null?null:Path.GetDirectoryName(folder),op.Token);
                return (Rows:LegacyReceipts.Compare(data,library,receipts,media,op.Token),media.Summary,Count:receipts.Length);
            },op.Token);
            if(op.IsCancellationRequested)return;
            rows=result.Rows;
            captured=data.Captured;
            var limited=rows.Where(x=>x.Status=="公开限流").ToArray();
            summary=$"旧回执 {result.Count} 条，编号和标题一致 {rows.Count(x=>x.Matched)} 条，身份和归属一致 {rows.Count(x=>x.Verified)} 条。"+
                $"公开限流 {limited.Length} 条，其中 {limited.Count(x=>x.Matched)} 条有精确回执。{result.Summary}。";
            Filter();
        }catch(Exception e)when(e is not OutOfMemoryException){
            if(!op.IsCancellationRequested)summary=status.Text=e is FileNotFoundException?"当前版本未随附旧回执索引。":
                e is InvalidDataException?e.Message:"旧回执或本地目录未完整读取，请检查资料后重新同步。";
        }finally{if(loading==op)loading=null;}
    }
    void Filter(){
        filtered=rows.Where(r=>r.Matches(filter.SelectedItem as string??"全部",query.Text.Trim())).ToArray();
        grid.ItemsSource=filtered;
        if(filtered.Length>0)grid.SelectedIndex=0;
        export.IsEnabled=filtered.Length>0;
        status.Text=summary+(rows.Length>0?$" 筛选 {filtered.Length}/{rows.Length} 条。":"");
        feedback.Text="";
        Describe();
    }
    void Describe(){
        detail.Text=grid.SelectedItem is LegacyReceiptRow x?
            $"{x.Title} · {x.Status} · {x.Check} · {x.Bvid} · av{x.Aid}\n"+
            string.Join(" · ",new[]{x.Show,x.Episode>0?$"第 {x.Episode} 集":"",x.Collection>0?$"原合集 {x.Collection}":"",x.Reason}
                .Where(CreatorTableLayout.Meaningful))+$"\n{x.Render} · {x.Evidence}\n"+
            string.Join("\n",x.Candidates):"";
    }
    void Export(){
        var selected=filtered;
        if(selected.Length==0)return;
        var dialog=new SaveFileDialog{Filter="JSON 核对报告|*.json",FileName=$"旧回执核对-{DateTime.Now:yyyyMMdd-HHmmss}.json"};
        if(dialog.ShowDialog(Window.GetWindow(this))!=true||selected!=filtered)return;
        try{
            using var output=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            LegacyReceipts.Export(output,captured,selected);
            output.Flush();
            feedback.Text=$"已导出 {selected.Length} 条核对记录，仅含相对文件名线索。";
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            feedback.Text="无法写入，请选择可写位置和未使用的文件名。";
        }
    }
}
