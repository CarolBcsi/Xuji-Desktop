using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;
namespace Xuji.Desktop;

public partial class MainWindow {
    CancellationTokenSource? scanCancel;
    List<AssetPreview> scanned=[];
    string? assetFolder,workspace;
    AssetPlan? lastAssetBatch,assetPreview;
    bool undoPreview;
    long assetRevision;
    const string CopyHint="只读盘点单个文件夹。建立工作副本会占用出片盘空间，请同时勾选重复组的保留项和副本。";
    const string WorkHint="仅修改工作副本。改名只选“改名预览”；隔离只选“重复副本”，不要勾选保留项。隔离不删除。";

    readonly Button exportAssets=new(){Content="导出操作清单",IsEnabled=false,
        ToolTip="保存完整 CSV，含筛选隐藏项、预览、批次结果与恢复路径。仅写入软件报告目录。"};
    readonly TextBox assetReportPath=new(){IsReadOnly=true,Visibility=Visibility.Collapsed,ToolTip="已保存清单，单击后按 Ctrl+C 复制路径。"};
    async void ExportAssets(object sender,RoutedEventArgs e){
        if(!exportAssets.IsEnabled||assetFolder is not {} folder)return;
        var selected=SelectedAssets();var plan=assetPreview;
        bool copy=workspace==folder,undo=undoPreview;
        AssetConfirm.IsChecked=false;
        await RunAssetOperation("正在重新盘点并生成完整清单，未移动素材…",async token=>{
            try{
                var report=await Task.Run(async ()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return await db.ExportAssetReport(folder,selected,copy,plan,undo,token);
                },token);
                if(exiting)return;
                assetReportPath.Text=report;
                assetReportPath.Visibility=Visibility.Visible;
                AssetSummary.Text="已保存 CSV，含未选项。点击路径可复制。"+(plan==null?"":"预览未执行，请重新勾选确认。");
            }catch(OperationCanceledException){AssetSummary.Text="已取消导出，当前选择与预览已保留。";}
        });
    }
    bool loadingFolders;
    void InventoryLoaded(object sender,RoutedEventArgs e){
        InventoryScroll.Loaded-=InventoryLoaded;
        PanelActivation.WhenShown(InventoryScroll,LoadInventoryFolders);
    }
    async void LoadInventoryFolders(){
        if(exiting)return;
        if(exportAssets.Parent==null&&AssetStop.Parent is DockPanel footer&&AssetSummary.Parent is StackPanel summary){
            AssetMode.Foreground=AssetPlanTitle.Foreground=MediaSurface.Ink;
            AssetPath.Foreground=AssetAdvice.Foreground=AssetSummary.Foreground=MediaSurface.Muted;
            AssetAdvice.FontSize=AssetSummary.FontSize=13;
            if(assetFolder==null)AssetAdvice.Text=CopyHint;
            AssetCount.TextWrapping=TextWrapping.Wrap;
            MediaSurface.Highlight(AssetCopy);MediaSurface.Highlight(AssetApply);
            foreach(var grid in new[]{AssetRows,AssetPlanRows}){
                grid.EnableRowVirtualization=grid.EnableColumnVirtualization=true;
                VirtualizingPanel.SetVirtualizationMode(grid,VirtualizationMode.Recycling);
                grid.HeadersVisibility=DataGridHeadersVisibility.Column;
                foreach(var column in grid.Columns.OfType<DataGridTextColumn>())
                    if(column.Binding is System.Windows.Data.Binding {Path.Path:{} path})column.ElementStyle=MediaSurface.Cell(path);
            }
            AssetRows.FrozenColumnCount=1;
            System.Windows.Automation.AutomationProperties.SetName(AssetWorkspaceList,"已建立的工作副本");
            System.Windows.Automation.AutomationProperties.SetName(AssetRows,"当前目录文件盘点结果");
            exportAssets.Click+=ExportAssets;
            DockPanel.SetDock(exportAssets,Dock.Right);
            footer.Children.Insert(1,exportAssets);
            assetReportPath.PreviewMouseLeftButtonDown+=(_,args)=>{assetReportPath.Focus();assetReportPath.SelectAll();args.Handled=true;};
            summary.Children.Add(assetReportPath);
        }
        if(scanCancel!=null||loadingFolders)return;
        var revision=assetRevision;
        loadingFolders=true;
        try{
            var saved=await Task.Run(()=>{using var db=new Store(RuntimePaths.Database);return db.AssetWorkspaces();});
            if(!exiting&&revision==assetRevision)AssetFolders(saved);
        }catch(Exception){if(!exiting&&revision==assetRevision)AssetSummary.Text="无法读取工作副本列表，请稍后重试。";}
        finally{loadingFolders=false;}
    }
    void AssetFolders(List<string> list){
        var previous=workspace??AssetWorkspaceList.SelectedItem as string;
        AssetWorkspaceList.ItemsSource=list;
        AssetWorkspaceList.SelectedItem=previous!=null&&list.Contains(previous)?previous:list.FirstOrDefault();
        AssetWorkspaceList.IsEnabled=list.Count>0;
        AssetWorkspaceList.ToolTip=list.Count==0?"尚未建立工作副本。":"选择登记的工作副本，然后点击右侧打开按钮。";
        AssetControls();
    }
    void AssetControls(){
        if(AssetRows==null||AssetApply==null)return;
        bool busy=scanCancel!=null,review=assetPreview!=null;
        AssetBusy.Visibility=busy?Visibility.Visible:Visibility.Collapsed;
        AssetStop.IsEnabled=busy;
        exportAssets.IsEnabled=!busy&&assetFolder!=null;
        if(busy)assetReportPath.Visibility=Visibility.Collapsed;
        AssetScanPane.IsEnabled=!busy;
        AssetScanPane.Visibility=review?Visibility.Collapsed:Visibility.Visible;
        AssetPlanPane.Visibility=review?Visibility.Visible:Visibility.Collapsed;
        AssetPlanPane.IsEnabled=!busy;
        AssetOpen.IsEnabled=!busy&&AssetWorkspaceList.SelectedItem is string;
        int count=AssetRows.SelectedItems.Count;
        AssetCount.Text=$"已选 {count} / {AssetRows.Items.Count} 项"+(count>500?" · 每批限 500 项":"");
        if(assetFolder!=null&&AssetRows.Items.Count==0)
            AssetCount.Text=scanned.Count==0?"未找到 MP4 / MKV，请选具体番剧文件夹。":"未发现需要核对的文件。";
        bool selected=!busy&&!review&&count is >0 and <=500;
        var rows=selected?AssetRows.SelectedItems.OfType<AssetPreview>().ToArray():[];
        var eligible=rows.Length>0&&rows.All(x=>x.Protection==""&&x.Target!=""&&
            x.Status is "名称一致" or "改名预览" or "重复副本" or "建议保留");
        var incomplete=rows.Where(x=>x.Status is "重复副本" or "建议保留").GroupBy(x=>x.Target,StringComparer.OrdinalIgnoreCase)
            .Any(g=>!g.Any(x=>x.Status=="重复副本")||!g.Any(x=>x.Status=="建议保留"));
        AssetCopy.IsEnabled=eligible&&!incomplete&&assetFolder!=null&&workspace==null;
        AssetUndo.IsEnabled=!busy&&!review&&workspace!=null&&lastAssetBatch!=null;
        var movable=eligible&&workspace!=null&&(lastAssetBatch==null||lastAssetBatch.State=="已完成");
        AssetRename.IsEnabled=movable&&rows.All(x=>x.Status=="改名预览");
        AssetQuarantine.IsEnabled=movable&&rows.All(x=>x.Status=="重复副本");
        if(selected&&assetFolder!=null){
            AssetCount.Text+=$" · {rows.Sum(x=>(decimal)x.Size)/1048576:N2} MiB";
            if(!eligible)AssetCount.Text+=" · 请取消冲突、待核或受保护项";
            else if(workspace==null&&incomplete)AssetCount.Text+=" · 请同时选择保留项和副本";
            else if(workspace!=null&&!movable)AssetCount.Text+=" · 请先撤销未完成批次";
            else if(workspace!=null&&!AssetRename.IsEnabled&&!AssetQuarantine.IsEnabled)
                AssetCount.Text+=" · 请单选同类改名或重复项";
        }
        AssetApply.IsEnabled=!busy&&review&&AssetConfirm.IsChecked==true;
    }
    void AssetSelectionChanged(object sender,SelectionChangedEventArgs e)=>AssetControls();
    void ConfirmAssets(object sender,RoutedEventArgs e)=>AssetControls();
    void ToggleAssetRow(object sender,MouseButtonEventArgs e){
        if(scanCancel!=null||sender is not FrameworkElement{DataContext:AssetPreview row})return;
        e.Handled=true;
        if(AssetRows.SelectedItems.Contains(row))AssetRows.SelectedItems.Remove(row);
        else AssetRows.SelectedItems.Add(row);
    }
    void SelectVisibleAssets(object sender,RoutedEventArgs e)=>AssetRows.SelectAll();
    void DeselectAssets(object sender,RoutedEventArgs e)=>AssetRows.UnselectAll();
    void FilterAssets(object sender,RoutedEventArgs e){
        AssetRows.UnselectAll();
        // A duplicate can only be copied together with its retained original.
        // The issues view must keep the pair selectable.
        AssetRows.ItemsSource=scanned.Where(x=>OnlyIssues.IsChecked!=true||x.Protection!=""||
            x.Status is "内容冲突" or "重复副本" or "建议保留" or "身份待核" or "空文件").ToArray();
        AssetControls();
    }
    void StopScan(object sender,RoutedEventArgs e){
        if(scanCancel==null)return;
        AssetStop.IsEnabled=false;AssetSummary.Text="正在停止，等待当前文件核对结束…";
        scanCancel.Cancel();
    }
    void DismissAssetPlan(){
        assetPreview=null;undoPreview=false;AssetConfirm.IsChecked=false;
        AssetPlanRows.ItemsSource=null;AssetPlanDetail.Text="";
        AssetControls();
    }
    async Task RunAssetOperation(string message,Func<CancellationToken,Task> operation,bool mayHaveWritten=false){
        if(scanCancel!=null||exiting)return;
        using var stop=MediaWorkScope.Link();
        scanCancel=stop;assetRevision++;AssetSummary.Text=message;AssetControls();
        try{await operation(stop.Token);}
        catch(Exception ex){
            if(exiting)return;
            var note=ex is OperationCanceledException?"操作已取消。":"操作未完成："+ex.Message;
            DismissAssetPlan();
            if(mayHaveWritten){
                scanned=[];AssetRows.ItemsSource=null;assetFolder=null;
                note+=" 原始文件未改动。请重新打开工作副本核对实际内容。";
            }
            try{
                var path=workspace;
                var saved=await Task.Run(()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return (Folders:db.AssetWorkspaces(),Last:path==null?null:db.LastAssetBatch(path));
                });
                lastAssetBatch=saved.Last;
                AssetFolders(saved.Folders);
                if(saved.Last!=null)note+=" 最近批次："+saved.Last.State+"。";
            }catch(Exception){lastAssetBatch=null;note+=" 暂时无法回读批次，请稍后重开。";}
            AssetSummary.Text=note;
        }finally{scanCancel=null;if(!exiting)AssetControls();}
    }
    async void ScanAssets(object sender,RoutedEventArgs e){
        if(scanCancel!=null)return;
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择具体番剧文件夹（只读，不包含子目录）",
            InitialDirectory=MediaToolDefaults.Folder(false),AddToRecent=false,DereferenceLinks=false};
        if(dialog.ShowDialog(this)==true)await ScanAssetFolder(dialog.FolderName);
    }
    // A path supplied from a picker is always read-only, even if its name resembles a workspace.
    public Task ScanAssetFolder(string folder)=>RunAssetOperation("正在只读盘点当前目录…",token=>LoadAssets(folder,false,token,""));
    async void OpenAssetWorkspace(object sender,RoutedEventArgs e){
        if(AssetWorkspaceList.SelectedItem is string folder)
            await RunAssetOperation("正在核实工作副本和最近批次…",token=>LoadAssets(folder,true,token,""));
    }
    async Task LoadAssets(string folder,bool copy,CancellationToken token,string note){
        DismissAssetPlan();
        scanned=[];AssetRows.ItemsSource=null;
        workspace=assetFolder=null;lastAssetBatch=null;
        AssetMode.Text=copy?"工作副本":"只读盘点";AssetPath.Text=folder;
        AssetAdvice.Text=copy?WorkHint:CopyHint;
        var result=await Task.Run(async ()=>{
            if(string.IsNullOrWhiteSpace(folder)||!Path.IsPathFullyQualified(folder)||folder[0] is '/' or '\\'||
               folder.AsSpan(2).Contains(':')||new DriveInfo(Path.GetPathRoot(folder)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new InvalidDataException("只读盘点仅接受本机磁盘目录。");
            var parents=new Stack<string>();
            for(string? path=Path.GetFullPath(folder);path!=null;path=Path.GetDirectoryName(path))parents.Push(path);
            foreach(var path in parents){
                token.ThrowIfCancellationRequested();
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("目录含有链接或重解析点，未读取素材。");
            }
            using var db=new Store(RuntimePaths.Database);
            var folders=db.AssetWorkspaces();
            if(copy&&!folders.Contains(folder))throw new InvalidOperationException("工作副本未登记，请重新选择。");
            var batch=copy?db.LastAssetBatch(folder):null;
            var files=await Inventory.Scan(folder,token);
            return (Rows:db.ProtectInventory(files,token),Folders:folders,Batch:batch);
        },token);
        token.ThrowIfCancellationRequested();
        assetFolder=folder;workspace=copy?folder:null;lastAssetBatch=result.Batch;
        scanned=result.Rows;OnlyIssues.IsChecked=false;
        AssetFolders(result.Folders);
        FilterAssets(this,new RoutedEventArgs());
        var counts=string.Join(" · ",scanned.GroupBy(x=>x.Status).Select(g=>$"{g.Key} {g.Count()}"));
        var batchInfo=result.Batch==null?"":$" · 最近批次：{result.Batch.State}";
        if(result.Batch is {State:not "已完成"} partial){
            var reason=partial.Rows.FirstOrDefault(x=>x.Note!="")?.Note;
            AssetAdvice.Text=$"已完成 {partial.Rows.Count(x=>x.Status=="已完成")}/{partial.Rows.Length} 项。{reason}请点击“撤销上一批”核对明细并恢复。";
        }
        AssetSummary.Text=$"{note}{(copy?"工作副本":"只读盘点")} · 共 {scanned.Count} 个文件{batchInfo}  {counts}";
        InventoryScroll.ScrollToTop();
    }
    string[] SelectedAssets()=>AssetRows.SelectedItems.Cast<AssetPreview>().Select(x=>x.Name).ToArray();
    async void CopySelectedAssets(object sender,RoutedEventArgs e){
        if(!AssetCopy.IsEnabled||assetFolder is not {} source||workspace!=null)return;
        var names=SelectedAssets();
        await RunAssetOperation($"正在复制并核验 {names.Length} 个文件，原始文件只读…",async token=>{
            var target=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.CopyAssets(source,names,token);
            },token);
            await LoadAssets(target,true,token,"已建立");
        },true);
    }
    async void PreviewAssetRename(object sender,RoutedEventArgs e)=>await PrepareAssetPlan(false,false);
    async void PreviewAssetQuarantine(object sender,RoutedEventArgs e)=>await PrepareAssetPlan(true,false);
    async void PreviewAssetUndo(object sender,RoutedEventArgs e)=>await PrepareAssetPlan(false,true);
    async Task PrepareAssetPlan(bool quarantine,bool undo){
        if(workspace is not {} folder||assetPreview!=null)return;
        var names=SelectedAssets();
        await RunAssetOperation("正在计算摘要并检查目标位置，尚未移动文件…",async token=>{
            var plan=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                if(undo)return db.LastAssetBatch(folder)??throw new InvalidOperationException("没有可撤销的批次。");
                return await db.PreviewAssets(folder,names,quarantine,token);
            },token);
            token.ThrowIfCancellationRequested();
            if(plan.Folder!=folder||plan.Rows.Length==0)throw new InvalidOperationException("副本或批次信息不完整。");
            assetPreview=plan;undoPreview=undo;
            var action=undo?"撤销上一批":quarantine?"隔离重复副本":"批量改名";
            AssetPlanTitle.Text=$"{action} · {plan.Rows.Length} 项 · {plan.State}";
            AssetPlanPath.Text=folder;AssetConfirm.IsChecked=false;
            AssetPlanRows.ItemsSource=undo?plan.Rows.Select(x=>x with{Name=x.Target,Target=x.Name}).ToArray():plan.Rows;
            AssetPlanRows.SelectedIndex=0;
            AssetSummary.Text=undo?"已对调路径以展示恢复方向。未执行或已撤销的记录不会再次移动。":
                "预览尚未执行。上方为工作目录，选择明细查看相对路径与 SHA-256，取消预览不会移动文件。";
            InventoryScroll.ScrollToTop();
        });
    }
    void AssetPlanSelectionChanged(object sender,SelectionChangedEventArgs e){
        if(assetPreview is not {} plan||AssetPlanRows.SelectedItem is not AssetMove row)return;
        AssetPlanDetail.Text=$"原文件：{row.Name}\n目标：{row.Target}\n"+
            $"SHA-256：{row.Digest}"+(row.Keeper==""?"":"\n保留："+row.Keeper)+(row.Note==""?"":"\n中断记录："+row.Note);
    }
    void CancelAssetPreview(object sender,RoutedEventArgs e){
        if(scanCancel!=null)return;
        DismissAssetPlan();AssetSummary.Text="已取消预览，未移动文件。";
    }
    async void ApplySelectedAssets(object sender,RoutedEventArgs e){
        if(!AssetApply.IsEnabled||AssetConfirm.IsChecked!=true||assetPreview is not {} plan||workspace!=plan.Folder)return;
        var undo=undoPreview;
        AssetConfirm.IsChecked=false;
        await RunAssetOperation(undo?"正在核对并恢复上一批…":"正在逐项复核并执行，原始文件只读…",async token=>{
            var result=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return undo?await db.UndoAssets(plan.Folder,token,plan.Id,plan):await db.ApplyAssets(plan,token);
            },token);
            await LoadAssets(plan.Folder,true,token,$"批次{result.State}。");
        },true);
    }
}
