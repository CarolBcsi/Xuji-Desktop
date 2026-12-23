using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CleanupPanel:UserControl {
    bool generated,busy;
    readonly CleanupSandbox lab=new();
    readonly ListBox list=new(){DisplayMemberPath=nameof(CleanupItem.Label),MinHeight=100,Margin=new Thickness(0,8,0,8)};
    readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,MinHeight=90,MaxHeight=150,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(8)};
    readonly Button hold=new(){Content="隔离选中样本",IsEnabled=false};
    readonly Button restore=new(){Content="恢复选中样本",IsEnabled=false};
    public CleanupPanel(){
        var panel=new DockPanel{Margin=new Thickness(14)};
        Content=panel;
        var header=new StackPanel();
        header.Children.Add(new TextBlock{Text="本地清理 · 自制样本演练",FontSize=19,FontWeight=FontWeights.SemiBold});
        header.Children.Add(new TextBlock{Text="仅识别固定演练文件和「本地渲染任务」生成的自制成片，不扫描用户库。需模拟公开、排序及全季复核；隔离可恢复，释放 0 B。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)});
        var generate=new Button{Content="生成自制样本"};
        var preview=new Button{Content="刷新预览"};
        var outputs=new Button{Content="核对自制成片"};
        var chunks=new Button{Content="收件分片"};
        chunks.Click+=(_,_)=>new ChunkPanel{Owner=Window.GetWindow(this)}.ShowDialog();
        var tools=new WrapPanel();
        foreach(var btn in new[]{preview,generate,outputs,chunks,hold,restore}){
            btn.Padding=new Thickness(10,5,10,5);btn.Margin=new Thickness(0,2,8,2);tools.Children.Add(btn);
        }
        header.Children.Add(tools);
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        DockPanel.SetDock(detail,Dock.Bottom);panel.Children.Add(detail);
        panel.Children.Add(list);
        list.SelectionChanged+=(_,_)=>{
            var item=list.SelectedItem as CleanupItem;
            hold.IsEnabled=item?.CanHold==true;
            restore.IsEnabled=item?.CanRestore==true;
            detail.Text=item==null?"请选择一项查看文件详情。":$"{item.Label}\n{item.Path}\nSHA-256：{item.Hash}";
        };
        outputs.Click+=async (_,_)=>await RefreshOutputs();
        preview.Click+=(_,_)=>{if(!busy){generated=false;Refresh();}};
        generate.Click+=(_,_)=>{if(!busy){generated=false;Refresh(()=>{lab.Generate();return "已补齐缺失样本；未覆盖现有文件。";});}};
        hold.Click+=(_,_)=>Move(false);
        restore.Click+=(_,_)=>Move(true);
        Loaded+=(_,_)=>{if(!busy){generated=false;Refresh();}};
    }
    async Task RefreshOutputs(CleanupItem? item=null,bool recover=false){
        if(busy)return;
        busy=generated=true;
        list.ItemsSource=null;
        hold.IsEnabled=restore.IsEnabled=false;
        detail.Text="正在只读核对成片、回执及独立模拟库…";
        try{
            var result=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var moved=item==null?null:db.MoveGeneratedOutput(item,recover);
                return (rows:db.GeneratedOutputs(),moved);
            });
            list.ItemsSource=result.rows;
            detail.Text=result.moved is {} x?$"{x.Result} · {x.Bytes:N0} B · 释放 0 B\n{x.Path}\nSHA-256：{x.Hash}":
                result.rows.Length==0?"暂无登记的自制成片，请到「本地渲染任务」生成新样片。":"请选择一项查看依据；如证据有变化，请再次点“核对自制成片”。";
        }catch(Exception ex){detail.Text="已停止本次操作，请重新核对自制成片。"+ex.Message;}
        finally{busy=false;}
    }
    async void Move(bool recover){
        if(list.SelectedItem is not CleanupItem item)return;
        var title=recover?"恢复":"隔离";
        if(MessageBox.Show($"仅{title}这一份自制样本？\n{item.Path}\n{item.Reason}\n不会覆盖文件或释放磁盘空间。",title+"确认",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        if(generated){await RefreshOutputs(item,recover);return;}
        Refresh(()=>{
            var moved=recover?lab.Restore(item):lab.Hold(item);
            return $"{title}完成 · {moved.Bytes} B · 释放 0 B\n{moved.Path}\nSHA-256：{moved.Hash}";
        });
    }
    void Refresh(Func<string>? action=null){
        list.ItemsSource=null;
        hold.IsEnabled=restore.IsEnabled=false;
        try{
            var status=action?.Invoke();
            var rows=lab.Preview();
            list.ItemsSource=rows;
            detail.Text=status??(rows.Length==0?"尚无样本。点击“生成自制样本”开始演练。":"预览完成，请选择样本查看路径与摘要。");
        }catch(Exception e){detail.Text="请保留现场并刷新预览。"+e.Message;}
    }
}
