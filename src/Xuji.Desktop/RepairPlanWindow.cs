using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class RepairPlanPanel:UserControl {
    internal sealed class Row(NativeRepairItem item,string file,string folderIssue,string work):INotifyPropertyChanged {
        public NativeRepairItem Item {get;private set;}=item;
        public string Work {get;}=work;
        public string File {get;}=file;
        public string FolderIssue {get;}=folderIssue;
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Update(NativeRepairItem value){
            Item=value;
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
        public string Status=>!Item.Ready||FolderIssue!=""?"暂缓":File==""?"缺片":"已备原片";
        public string Episode=>Item.Episode>0?Item.Episode.ToString():"待核";
        public string Prior=>Item.OriginalCollection>0?Item.OriginalCollection.ToString():"待核";
        public string Current=>Item.Collection>0?Item.Collection.ToString():"待核";
        public string Evidence=>Item.Evidence==""?"未核实曾公开":Item.Evidence;
        public string Platform=>string.IsNullOrWhiteSpace(Item.Original.Reason)?"平台未提供原因":Item.Original.Reason;
        public string Hold=>Item.Blocked!=""?Item.Blocked:FolderIssue;
        public string NextStep=>Hold!=""?Hold:File==""?"等待原片":"核对出片条件";
        public string Source=>File!=""?File:FolderIssue!=""?FolderIssue:
            Item.ShowId==""||Item.Episode<=0?"归属或集号待核":"未找到唯一匹配的原片";
    }

    readonly TextBlock summary=new(){Name="RepairSummary",Margin=new Thickness(4),TextWrapping=TextWrapping.Wrap};
    readonly TextBlock paths=new(){Name="RepairFolders",Margin=new Thickness(4),TextWrapping=TextWrapping.NoWrap};
    readonly TextBox details=new(){Name="RepairDetail",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
        MaxHeight=145,Padding=new Thickness(7),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly ComboBox filter=new(){Name="RepairFilter",ItemsSource=new[]{"全部","已备原片","缺片","暂缓"},
        SelectedIndex=0,MinWidth=108,Padding=new Thickness(6)};
    readonly TextBox query=new(){Name="RepairSearch",Width=210,Padding=new Thickness(6),Margin=new Thickness(8,0,8,0),
        ToolTip="搜索番名、原稿标题、BV 号、合集编号或处理原因"};
    readonly DataGrid grid=new(){Name="RepairPlanRows",IsReadOnly=true,AutoGenerateColumns=false,
        CanUserAddRows=false,RowHeight=33,SelectionMode=DataGridSelectionMode.Single,Margin=new Thickness(0,7,0,7)};
    Row[] rows=[];
    long owner;
    CreatorDirectory? directory;
    NativeAutoSlot? preparation;
    Task<NativeRepairItem[]>? request;

    internal RepairPlanPanel(){
        var dock=new DockPanel{Margin=new Thickness(10)};
        var searchLabel=new Label{Content="搜索",Target=query,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
        var header=new StackPanel{Children={new WrapPanel{Children={filter,searchLabel,query,summary}},paths}};
        DockPanel.SetDock(header,Dock.Top);dock.Children.Add(header);
        DockPanel.SetDock(details,Dock.Bottom);dock.Children.Add(details);
        foreach(var (caption,key,width) in new[]{
            ("备片状态","Status",88),("番名","Work",188),("集号","Episode",58),("原稿标题","Item.Original.Title",260),
            ("原稿状态","Item.Reason",190),("原合集编号","Prior",110),("当前合集编号","Current",120),
            ("历史依据","Evidence",195),("平台回执原因","Platform",230),("下一步","NextStep",270),
            ("原稿 BV","Item.Original.Bvid",158),("本地原片","Source",380)})
            grid.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,Binding=new Binding(key){Mode=BindingMode.OneWay},
                ElementStyle=SourceUi.ReadableCell()});
        CreatorTableLayout.Fit<Row>(grid,[(88,0),(-3,0),(58,0),(-4,0),(-3,780),(112,1500),(124,1680),
            (-3,1150),(-3,1360),(-4,0),(146,1850),(-4,2100)],(i,r)=>i switch {
                5=>r.Item.OriginalCollection>0,
                6=>r.Item.Collection>0&&r.Item.Collection!=r.Item.OriginalCollection,
                _=>true
            });
        CreatorLabels.CopyDetails<Row>(grid,"复制所选原稿和核对依据",r=>details.Text);
        dock.Children.Add(CreatorVisual.Table(grid,"暂无待核对的本地原片"));Content=dock;
        paths.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=paths});
        paths.TextTrimming=TextTrimming.CharacterEllipsis;
        dock.SizeChanged+=(_,e)=>{
            // Leave room for five text lines plus padding at 1020 × 420.
            // Longer paths stay scrollable without taking over the table.
            details.MaxHeight=Math.Clamp(e.NewSize.Height*.31,74,152);
            paths.MaxHeight=44;
        };
        filter.SelectionChanged+=(_,_)=>Apply();
        query.TextChanged+=(_,_)=>Apply();
        grid.SelectionChanged+=(_,_)=>Describe();
        Reset();
    }

    internal void Reset(){
        owner=0;directory=null;preparation=null;request=null;rows=[];
        filter.IsEnabled=query.IsEnabled=false;
        filter.SelectedIndex=0;query.Clear();grid.ItemsSource=null;
        paths.Text=details.Text="";
        summary.Text="请先完整同步本账号的稿件和合集。";
    }
    internal bool Matches(long uid,CreatorDirectory current)=>owner==uid&&ReferenceEquals(directory,current);

    internal Task<NativeRepairItem[]> LoadAsync(long uid,CreatorDirectory current,CancellationToken ct,NativeAutoSlot? grant=null){
        ct.ThrowIfCancellationRequested();
        bool Selected()=>Matches(uid,current)&&ReferenceEquals(preparation,grant);
        if(Selected()&&request!=null&&(grant==null||grant.ValidAt(DateTimeOffset.UtcNow)))return request.WaitAsync(ct);
        Reset();
        owner=uid;directory=current;preparation=grant;
        summary.Text="正在核对历史公开记录与原片目录…";
        return request=Load();

        async Task<NativeRepairItem[]> Load(){
            try{
                var view=await Task.Run(()=>Read(uid,current,ct,grant),ct);
                ct.ThrowIfCancellationRequested();
                if(!Selected()||grant!=null&&!grant.ValidAt(DateTimeOffset.UtcNow))throw new OperationCanceledException(ct);
                paths.Text=view.Paths;
                rows=view.Rows;
                filter.IsEnabled=query.IsEnabled=true;
                Apply();
                return view.Plan;
            }catch(OperationCanceledException){
                if(Selected())Reset();
                throw;
            }catch(Exception ex)when(ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException){
                if(!Selected())throw new OperationCanceledException(ct);
                summary.Text="历史或本地记录无法核对，已暂缓备片。请核对目录并重新同步。";
                return [];
            }
        }
    }
    static (NativeRepairItem[] Plan,Row[] Rows,string Paths) Read(long uid,CreatorDirectory current,CancellationToken ct,
        NativeAutoSlot? grant){
        using var db=new Store(RuntimePaths.Database);
        var plan=NativeRepairPlan.BuildForWorkflow(db,uid,current,grant,ct);
        string issue="",paths="";
        LocalEpisodeFile[] files=[];
        try{
            var folders=MediaLibraryPaths.Read();
            paths=$"原片目录　{folders.Download}\n出片目录　{folders.Output}";
            if(!MediaLibraryPaths.Enabled||!Directory.Exists(folders.Download))issue="请核对原片目录设置";
            else if(plan.Any(x=>x.ShowId!=""&&x.Episode>0))
                files=LocalEpisodeIndex.Read(folders.Download,db.Shows().ToArray(),ct);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
            issue="媒体目录无法读取，请核对设置";
            if(paths=="")paths=issue;
        }
        var byEpisode=files.ToDictionary(f=>(f.Show,f.Episode));
        var names=WorkNames.Read(db,current);
        string Work(NativeRepairItem item){
            var collection=item.Collection>0?item.Collection:item.OriginalCollection;
            var caption=names.Resolve(collection.ToString(),item.ShowId,item.Original.Title);
            return caption==item.ShowId?names.ForShow(item.ShowId,item.Original.Title):caption;
        }
        var data=plan.Select(db.DisplayRepair).Select(item=>new Row(item,
            byEpisode.GetValueOrDefault((item.ShowId,item.Episode))?.Path??"",issue,Work(item)))
            .OrderBy(x=>x.Status=="暂缓").ThenBy(x=>x.Item.Collection).ThenBy(x=>x.Item.Episode).ToArray();
        return (plan,data,paths);
    }
    internal void UpdateInspection(CreatorDirectory current,NativeRepairItem value){
        if(!Matches(value.Uid,current)||rows.FirstOrDefault(r=>r.Item.Original==value.Original&&
            r.Item.ShowId==value.ShowId&&r.Item.Episode==value.Episode&&r.Item.Collection==value.Collection&&
            r.Item.Season==value.Season&&r.Item.Subject==value.Subject) is not {} row||row.Item==value)return;
        row.Update(value);
        Apply();
    }
    void Apply(){
        if(directory==null)return;
        string term=query.Text.Trim();
        bool Hit(string value)=>value.Contains(term,StringComparison.OrdinalIgnoreCase);
        var visible=rows.Where(r=>(filter.SelectedIndex==0||r.Status==(filter.SelectedItem as string))&&
            (Hit(r.Work)||Hit(r.Item.Original.Title)||Hit(r.Item.Original.Bvid)||Hit(r.Prior)||Hit(r.Current)||
             Hit(r.Item.Reason)||Hit(r.Platform)||Hit(r.Hold)||Hit(r.Evidence))).ToArray();
        if(grid.ItemsSource is not Row[] prior||!prior.SequenceEqual(visible)){
            var selected=grid.SelectedItem as Row;
            grid.ItemsSource=visible;
            if(selected!=null&&visible.Contains(selected))grid.SelectedItem=selected;
            else if(visible.Length>0)grid.SelectedIndex=0;
        }
        summary.Text=$"{directory.Captured.LocalDateTime:MM-dd HH:mm} 同步 · 显示 {visible.Length}/{rows.Length} · "+
            $"已备原片 {rows.Count(r=>r.Status=="已备原片")} · 缺片 {rows.Count(r=>r.Status=="缺片")} · 暂缓 {rows.Count(r=>r.Status=="暂缓")}";
        Describe();
    }
    void Describe(){
        if(grid.SelectedItem is not Row r){details.Text="本页只核对本地原片，不修改或重投原稿。";return;}
        details.Text=$"{r.Work} · 集号 {r.Episode} · {r.Item.Reason}\n原稿　{r.Item.Original.Title} · {r.Item.Original.Bvid}\n"+
            $"历史依据　{r.Evidence}　　原合集 {r.Prior} → 当前合集 {r.Current}\n平台回执　{r.Platform}\n"+
            (r.Hold==""?"":$"暂缓原因　{r.Hold}\n")+$"原片　{r.Source}\n按同步时的本地文件名核对，仅供备片，不修改或重投原稿。";
    }
}
