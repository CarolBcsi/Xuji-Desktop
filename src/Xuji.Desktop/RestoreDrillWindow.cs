using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class RestoreDrillWindow : Window {
    readonly TextBox path=new(){Name="DrillPath",Padding=new Thickness(6),VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button browse=Btn("Browse","选择快照…"),inspect=Btn("Inspect","只读预检"),run=Btn("Run","开始隔离演练"),
        cancel=Btn("Cancel","取消"),export=Btn("Export","导出预检摘要…"),refresh=Btn("Refresh","刷新历史"),verify=Btn("Verify","独立复核");
    readonly TextBlock summary=Note("Summary"),status=Note("Status"),outcome=Note("Outcome");
    readonly CheckBox confirm=new(){Name="DrillConfirm",Margin=new Thickness(0,8,0,4),
        Content="我确认仅创建停机副本，不切换资料库、不恢复任务。待核记录仍需人工核实。"};
    readonly ComboBox history=new(){Name="DrillHistory",VerticalContentAlignment=VerticalAlignment.Center};
    readonly DataGrid inventory=Table("Inventory"),receipts=Table("Receipts");
    readonly TabItem inventoryTab=new(),receiptsTab=new();
    readonly string home=RuntimePaths.Data;
    string Root=>Path.Combine(home,"restore-drills");
    CancellationTokenSource? pending;
    DrillPreview? preview;
    DrillResult? result;
    bool enough;
    static Button Btn(string id,string text)=>new(){Name="Drill"+id,Content=text,Padding=new Thickness(11,5,11,5),Margin=new Thickness(0,2,8,2)};
    static TextBlock Note(string id)=>new(){Name="Drill"+id,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    static DataGrid Table(string id)=>new(){Name="Drill"+id,AutoGenerateColumns=false,CanUserAddRows=false,IsReadOnly=true,
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    static void Columns(DataGrid grid,params (string Title,string Property,double Weight)[] items){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5)));
        grid.Columns.Add(new DataGridCheckBoxColumn{Header="待核",Binding=new Binding("Review"){Mode=BindingMode.OneWay},Width=55});
        foreach(var (title,property,weight) in items)
            grid.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(property),ElementStyle=style,
                Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
    }
    static DockPanel Row(params UIElement[] items){
        var row=new DockPanel();
        foreach(var item in items)row.Children.Add(item);
        return row;
    }
    public RestoreDrillWindow(string? snapshot=null){
        Title="隔离恢复演练";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(920,SystemParameters.WorkArea.Width);Height=Math.Min(750,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(650,Width);MinHeight=Math.Min(460,Height);
        FontSize=14;FontFamily=new System.Windows.Media.FontFamily("Microsoft YaHei UI");
        NameScope.SetNameScope(this,new NameScope());
        foreach(var item in new FrameworkElement[]{path,browse,inspect,summary,inventory,receipts,confirm,run,cancel,
            export,refresh,history,verify,status,outcome})RegisterName(item.Name,item);

        var body=new StackPanel{Margin=new Thickness(18,12,18,10)};
        Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        body.Children.Add(new TextBlock{Text="从快照演练恢复与试升",FontSize=20,FontWeight=FontWeights.SemiBold});
        body.Children.Add(new TextBlock{Text="请选择含 snapshot.json 的快照。仅还原资料库，不含媒体。副本保存在本机，含业务资料，请勿外传。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,9)});
        body.Children.Add(Row(browse,inspect,path));
        body.Children.Add(summary);
        Columns(inventory,("业务", "Kind",1.15),("状态","State",1.35),("数量","Count",.65),("处置建议","Advice",3));
        Columns(receipts,("模拟回执","Code",1.7),("数量","Count",.65),("处置建议","Advice",3));
        inventoryTab.Content=inventory;receiptsTab.Content=receipts;
        var reportTabs=new TabControl{Height=218,Items={inventoryTab,receiptsTab}};
        SizeChanged+=(_,e)=>{
            if(e.HeightChanged)reportTabs.Height=Math.Clamp(ActualHeight-345,140,405);
        };
        body.Children.Add(reportTabs);
        body.Children.Add(confirm);
        body.Children.Add(new WrapPanel{Children={run,cancel,export}});
        body.Children.Add(status);
        body.Children.Add(new Separator{Margin=new Thickness(0,4,0,6)});
        body.Children.Add(new TextBlock{Text="演练历史 · 无需原快照即可复核停机副本",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6)});
        body.Children.Add(Row(refresh,verify,history));
        body.Children.Add(outcome);
        path.Text=snapshot??"";
        path.TextChanged+=(_,_)=>Reset();
        confirm.Checked+=(_,_)=>UpdateActions();
        confirm.Unchecked+=(_,_)=>UpdateActions();
        history.SelectionChanged+=(_,_)=>{history.ToolTip=history.SelectedItem;ClearResult();UpdateActions();};
        export.ToolTip="保存到快照与演练目录外的本机新文件。导出时重新核验，不包含原始业务资料或路径。";
        browse.Click+=(_,_)=>{
            var picker=new OpenFolderDialog{Title="选择完整快照目录",Multiselect=false};
            var backups=Path.Combine(home,"backups");
            if(Directory.Exists(backups))picker.InitialDirectory=backups;
            if(picker.ShowDialog(this)==true)path.Text=picker.FolderName;
        };
        inspect.Click+=(_,_)=>Inspect();
        run.Click+=(_,_)=>Run();
        cancel.Click+=(_,_)=>{pending?.Cancel();cancel.IsEnabled=false;status.Text="已申请取消，正在等待当前步骤结束…";};
        refresh.Click+=(_,_)=>RefreshHistory();
        verify.Click+=(_,_)=>Verify();
        export.Click+=(_,_)=>Export();
        Closed+=(_,_)=>pending?.Cancel();
        Reset();
        Loaded+=(_,_)=>{if(Directory.Exists(Root))RefreshHistory();};
    }
    void UpdateActions(){
        var idle=pending==null;
        browse.IsEnabled=path.IsEnabled=refresh.IsEnabled=history.IsEnabled=idle;
        inspect.IsEnabled=idle&&!string.IsNullOrWhiteSpace(path.Text);
        confirm.IsEnabled=idle&&preview!=null&&enough;
        run.IsEnabled=confirm.IsEnabled&&confirm.IsChecked==true;
        verify.IsEnabled=idle&&history.SelectedItem is string;
        export.IsEnabled=idle&&preview!=null;
        export.Content=result==null?"导出预检摘要…":"导出演练摘要…";
        cancel.IsEnabled=!idle;
    }
    void ClearResult(){result=null;outcome.Text="";}
    void Reset(){
        preview=null;ClearResult();confirm.IsChecked=false;
        summary.Text="预检将核对清单、版本与空间，并列出待人工复核的记录。";
        inventory.ItemsSource=receipts.ItemsSource=null;
        inventoryTab.Header="业务盘点";receiptsTab.Header="模拟回执";
        status.Text="预检不会创建副本。演练不代表已安装升级或通过线上验收。";
        UpdateActions();
    }
    async void Execute(string text,Func<CancellationToken,Task> action,bool cancellable=true){
        if(pending!=null)return;
        using var work=MediaWorkScope.Link();
        pending=work;UpdateActions();cancel.IsEnabled=cancellable;status.Text=text;
        try{await action(work.Token);}
        catch(OperationCanceledException){status.Text="操作已取消。未切换资料库；未发布的临时目录不列入历史。";}
        catch(InvalidDataException ex){status.Text="未通过核验："+ex.Message;}
        catch(InvalidOperationException ex){status.Text="操作未完成："+ex.Message;}
        catch(UnauthorizedAccessException){status.Text="访问被拒绝。请核对快照和本机输出目录权限。";}
        catch(Exception){status.Text="操作未完成。请检查文件是否完整、目录是否可用、空间及文件占用。导出请使用新的本机 JSON 文件。";}
        finally{pending=null;UpdateActions();}
    }
    static string Size(long bytes)=>$"{bytes/1048576d:N2} MiB";
    void Inspect(){
        if(!inspect.IsEnabled)return;
        Reset();
        var source=path.Text;
        Execute("正在核验快照、盘点业务与模拟回执…",async token=>{
            var p=await Task.Run(()=>RestoreDrill.Inspect(source,token),token);
            token.ThrowIfCancellationRequested();
            if(path.Text!=source)return;
            var free=new DriveInfo(Path.GetPathRoot(home)!).AvailableFreeSpace;
            preview=p;enough=free>=p.RequiredBytes;
            summary.Text=$"快照 {p.Version} → {p.Target}　原控制：{p.Intent} · 代次 {p.Generation}　{p.Files} 库 · {p.Tables} 表\n"+
                $"大小 {Size(p.Bytes)}　需要 {Size(p.RequiredBytes)}　可用 {Size(free)}　快照指纹 {p.Revision[..Math.Min(p.Revision.Length,12)]}";
            inventory.ItemsSource=p.Inventory.OrderByDescending(x=>x.Review).ToArray();
            receipts.ItemsSource=p.Receipts.OrderByDescending(x=>x.Review).ToArray();
            inventoryTab.Header=$"业务盘点 · {p.Inventory.Count(x=>x.Review)} 组待核";
            receiptsTab.Header=$"模拟回执 · {p.Receipts.Count(x=>x.Review)} 组待核";
            status.Text=(!enough?"本机空间不足，请腾出空间后重新预检。":"预检通过。")+
                (p.NeedsReview?"有待核记录，请查看两页建议。":"")+(p.Target=="开发版"?"开发版仅试开副本，不写发行版标记。":"");
        });
    }
    void Run(){
        if(!run.IsEnabled||preview is not {} p)return;
        ClearResult();confirm.IsChecked=false;
        Execute("正在重新核对快照并准备停机副本…",async token=>{
            var progress=new Progress<string>(message=>{if(pending?.Token==token&&!token.IsCancellationRequested)status.Text=message;});
            DrillResult done;
            try{
                done=await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    ShelfFiles.Folder(home);
                    var folder=Directory.CreateDirectory(Root).FullName;
                    return RestoreDrill.Run(p,folder,token,progress);
                },token);
            }catch{
                Reset();
                throw;
            }
            try{
                await LoadHistory(done.Directory);
                status.Text="演练完成，已生成停机副本，当前资料库未切换。";
            }catch{status.Text="演练已生成，但历史加载失败。请刷新历史再复核。";}
            ShowResult(done);
        });
    }
    async Task LoadHistory(string? selected){
        var items=await Task.Run(()=>Directory.Exists(Root)?RestoreDrill.List(Root):Array.Empty<string>());
        history.ItemsSource=items;
        history.SelectedItem=items.Contains(selected)?selected:items.FirstOrDefault();
    }
    void RefreshHistory(){
        if(pending!=null)return;
        var selected=history.SelectedItem as string;
        ClearResult();history.ItemsSource=null;
        Execute("正在查找演练记录…",async _=>{
            await LoadHistory(selected);
            status.Text=history.Items.Count==0?"暂无已发布的演练。":$"共 {history.Items.Count} 次演练。选择一项后点击“独立复核”。";
        },false);
    }
    void Verify(){
        if(!verify.IsEnabled||history.SelectedItem is not string item)return;
        ClearResult();
        Execute("正在复核历史副本完整性和停机状态…",async token=>{
            var done=await Task.Run(()=>RestoreDrill.Verify(item,token),token);
            token.ThrowIfCancellationRequested();
            ShowResult(done);
            status.Text="历史复核通过。"+(result==null?"如需导出演练摘要，请先预检对应原快照并重新复核。":"");
        });
    }
    void ShowResult(DrillResult done){
        if(preview is {} p&&p.Revision==done.SourceRevision&&p.Target==done.Target)result=done;
        outcome.Text=$"停机副本 · 还原代次 {done.RestoredGeneration} → 试开代次 {done.TrialGeneration} · {done.Target} · {done.Tables} 表"+
            (done.NeedsReview?" · 仍有待核记录":"")+"\n"+done.Directory;
    }
    void Export(){
        if(!export.IsEnabled||preview is not {} p)return;
        var record=result;
        var save=new SaveFileDialog{Title="另存脱敏摘要（请使用快照外的新文件）",OverwritePrompt=false,Filter="JSON 摘要|*.json",DefaultExt=".json",
            FileName=$"隔离{(record==null?"预检":"演练")}-{DateTime.Now:yyyyMMdd-HHmmss}.json"};
        if(save.ShowDialog(this)!=true)return;
        var output=save.FileName;
        Execute("正在另存脱敏摘要…",async token=>{
            await Task.Run(()=>DrillExport.SaveNew(output,p,record),token);
            status.Text="已保存脱敏摘要："+output;
        },false);
    }
}

