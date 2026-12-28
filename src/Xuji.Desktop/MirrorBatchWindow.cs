using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class MirrorBatchWindow : Window {
    readonly string show;
    string workName="";
    readonly TextBlock recordsHeading=Note("","选中批次查看逐集传输状态。点击上方刷新，读取最新进度。");
    readonly int season;
    readonly int[] episodes;
    readonly TabControl tabs=new(){Name="BatchTabs"};
    readonly StackPanel inputs=new();
    readonly TextBox manifest=new(){Name="BatchManifest"},tail=new(){Name="BatchTail"};
    readonly CheckBox full=new(){Name="BatchFull",IsChecked=false,Content="整部补全（仅准备）"};
    readonly CheckBox bind=new(){Name="BatchBind",IsChecked=false,Content="出片后模拟投递"};
    readonly CheckBox consent=new(){Name="BatchConsent",IsChecked=false,Content="已获授权，确认表中每集、来源及片尾，仅限本轮本机处理"};
    readonly Button author=ButtonFor("BatchAuthor","制作清单…"),preview=ButtonFor("BatchPreview","预检整批"),
        abort=ButtonFor("BatchAbort","取消预检"),queue=ButtonFor("BatchQueue","确认整批入队"),
        refresh=ButtonFor("BatchRefresh","刷新记录"),cancel=ButtonFor("BatchCancel","撤销本批未交接任务"),
        stopOne=ButtonFor("BatchStopOne","撤销选中一集"),export=ButtonFor("BatchExport","导出批次摘要…");
    readonly TextBlock status=Note("BatchStatus"),summary=Note("BatchSummary"),scope=Note("BatchScope"),detail=Note("BatchDetail");
    readonly DataGrid lines=Table("BatchLines",("集","Offer.Route.Episode",55),("选定来源","Offer.Route.Provider",122),
        ("本机样片","FileName",208),("选择原因","Reason",230),("来源代号","Offer.Route.Source",158),("字节","Offer.Bytes",110),("缺集依据","Offer.Gap.Site",95),
        ("样片 SHA-256","Offer.Digest",555));
    readonly DataGrid history=Table("BatchHistory",("批次号","Id",86),("登记时间（含时区）","Created",225),("集数","Jobs.Length",67));
    readonly DataGrid jobs=Table("BatchJobs",("集","Offer.Route.Episode",52),("状态","State",75),("来源","Offer.Route.Provider",120),
        ("任务号","Id",68),("接收号¹","IntakeId",77),("已传字节","Received",105),("总字节","Offer.Bytes",105),("说明","Note",260));
    bool busy,closed;
    CancellationTokenSource? hashing;
    MirrorBatch? plan;
    BatchHistory? Selected=>history.SelectedItem as BatchHistory;
    bool IsFull=>full.IsChecked==true&&episodes.Length==0;

    static TextBlock Note(string name,string text="")=>new(){Name=name,Text=text,Margin=new Thickness(5),TextWrapping=TextWrapping.Wrap};
    static Button ButtonFor(string name,string caption)=>new(){Name=name,Content=caption,Padding=new Thickness(10,5,10,5)};
    static DataGrid Table(string name,params (string Caption,string Field,int Width)[] fields){
        var grid=new DataGrid{Name=name,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,Margin=new Thickness(5),RowHeight=30};
        foreach(var f in fields)grid.Columns.Add(new DataGridTextColumn{Header=f.Caption,Binding=new Binding(f.Field),Width=f.Width});
        return grid;
    }
    static WrapPanel Line(params FrameworkElement[] children){
        var row=new WrapPanel();
        foreach(var c in children){c.VerticalAlignment=VerticalAlignment.Center;c.Margin=new Thickness(5);row.Children.Add(c);}
        return row;
    }
    static void Add(DockPanel panel,FrameworkElement item,Dock edge=Dock.Top){
        DockPanel.SetDock(item,edge);panel.Children.Add(item);
    }
    public MirrorBatchWindow(string show,int season,int[] episodes){
        this.show=show;this.season=season;this.episodes=episodes.ToArray();
        Title=$"批量镜像 · 第 {season} 季";Width=1030;Height=700;MinWidth=795;MinHeight=580;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{tabs,manifest,tail,full,bind,consent,author,preview,abort,queue,refresh,
                cancel,stopOne,export,status,summary,scope,detail,lines,history,jobs})RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(13)};
        Content=root;
        var top=new DockPanel();
        refresh.Margin=new Thickness(5);Add(top,refresh,Dock.Right);
        top.Children.Add(Note("","只读取获准的本机测试副本，不联网、不实际投稿。关闭窗口不会撤销已登记的任务。"));
        Add(root,SourceUi.WorkHeading(this));
        Add(root,top);
        Add(root,status,Dock.Bottom);
        root.Children.Add(tabs);

        var form=new DockPanel{Margin=new Thickness(7)};
        tabs.Items.Add(new TabItem{Header="选集与预检",Padding=new Thickness(14,7,14,7),Content=form});
        scope.TextWrapping=TextWrapping.NoWrap;scope.TextTrimming=TextTrimming.CharacterEllipsis;
        inputs.Children.Add(scope);
        PathRow("附件清单",manifest,"JSON",author);
        PathRow("片尾素材",tail,"MP4");
        inputs.Children.Add(Line(full,bind));
        Add(form,inputs);
        Add(form,Line(preview,abort,Note("","预检按来源顺序选片。固定来源不切换，入队后不换源。")));
        Add(form,Line(consent,queue),Dock.Bottom);
        Add(form,summary,Dock.Bottom);
        form.Children.Add(lines);

        var records=new DockPanel{Margin=new Thickness(7)};
        tabs.Items.Add(new TabItem{Header="批次记录",Padding=new Thickness(14,7,14,7),Content=records});
        history.Columns.Add(new DataGridCheckBoxColumn{Header="整部补全",Binding=new Binding("Full"),Width=90});
        history.Columns.Add(new DataGridCheckBoxColumn{Header="模拟投递",Binding=new Binding("Bind"),Width=90});
        history.Height=149;
        Add(records,recordsHeading);
        Add(records,history);
        Add(records,Line(cancel,stopOne,export));
        Add(records,detail);
        Add(records,Note("","¹ 接收号 0 表示尚未交接。撤销不删除样片或断点；已交接的任务请按接收号查看后续处理。"),Dock.Bottom);
        records.Children.Add(jobs);
        manifest.TextChanged+=(_,_)=>Reset();tail.TextChanged+=(_,_)=>Reset();
        full.Checked+=(_,_)=>{bind.IsChecked=false;Reset();};
        full.Unchecked+=(_,_)=>Reset();
        bind.Checked+=(_,_)=>consent.IsChecked=false;
        bind.Unchecked+=(_,_)=>consent.IsChecked=false;
        consent.Checked+=(_,_)=>Actions();consent.Unchecked+=(_,_)=>Actions();
        author.Click+=(_,_)=>Run(Author);
        preview.Click+=(_,_)=>Run(Preview);
        abort.Click+=(_,_)=>hashing?.Cancel();
        queue.Click+=(_,_)=>Run(Enqueue);
        refresh.Click+=(_,_)=>Run(()=>Reload("已刷新本季批次。"));
        history.SelectionChanged+=(_,_)=>{jobs.ItemsSource=Selected?.Jobs;Actions();};
        jobs.SelectionChanged+=(_,_)=>Actions();
        cancel.Click+=(_,_)=>Run(CancelBatch);
        stopOne.Click+=(_,_)=>Run(CancelOne);
        export.Click+=(_,_)=>Run(Export);
        Loaded+=(_,_)=>Run(()=>Reload("选取清单及片尾后预检，或切换到批次记录查看进度。"));
        Closing+=(_,e)=>{if(hashing!=null)hashing.Cancel();else if(busy)e.Cancel=true;};
        Closed+=(_,_)=>closed=true;
        Reset();
    }
    void PathRow(string label,TextBox input,string ext,Button? extra=null){
        var picker=ButtonFor("","选择 "+ext+"…");
        picker.Click+=(_,_)=>{
            var dlg=new OpenFileDialog{Title="选择本机"+label,Filter=$"{ext} 文件|*.{ext.ToLowerInvariant()}",
                AddToRecent=false,DereferenceLinks=false,CheckFileExists=false,CheckPathExists=false};
            if(dlg.ShowDialog(this)==true)input.Text=dlg.FileName;
        };
        var line=new DockPanel{Margin=new Thickness(5,3,5,3)};
        if(extra!=null){extra.Margin=new Thickness(7,0,0,0);Add(line,extra,Dock.Right);}
        Add(line,picker,Dock.Right);
        Add(line,Note("",label),Dock.Left);
        input.VerticalContentAlignment=VerticalAlignment.Center;
        input.Margin=new Thickness(5,0,7,0);
        input.ToolTip="可粘贴本机 "+ext+" 文件的完整路径";
        line.Children.Add(input);
        inputs.Children.Add(line);
    }
    void Reset(){
        plan=null;lines.ItemsSource=null;consent.IsChecked=false;
        scope.Text=IsFull?"仅读取在「名称与合集绑定」中手动加入整部补全的番季。本次最多预选 200 个可收件的缺集。":
            episodes.Length==0?"没有选集。可勾选整部补全，或返回「按集追踪」选 1 至 200 集。":
            $"已选 {episodes.Length} 集：{string.Join("、",episodes.Order())}  ·  如需整部补全请先清空选集";
        scope.ToolTip=scope.Text;
        summary.Text="尚未预检。需先开启离线队列，并为该番授权追踪及下载。";
        Actions();
    }
    static bool Active(MirrorJob job)=>job.State is "等待" or "传输中" or "退避";
    void Actions(){
        refresh.IsEnabled=inputs.IsEnabled=history.IsEnabled=jobs.IsEnabled=!busy;
        full.IsEnabled=episodes.Length==0;
        bind.IsEnabled=!IsFull;
        abort.IsEnabled=hashing!=null;
        preview.IsEnabled=!busy&&(IsFull||episodes.Length is >=1 and <=200)&&
            !string.IsNullOrWhiteSpace(manifest.Text)&&!string.IsNullOrWhiteSpace(tail.Text);
        consent.IsEnabled=!busy&&plan!=null;
        queue.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        cancel.IsEnabled=!busy&&Selected?.Jobs.Any(Active)==true;
        stopOne.IsEnabled=!busy&&jobs.SelectedItem is MirrorJob job&&Active(job);
        export.IsEnabled=!busy&&Selected!=null;
        detail.Text=Selected is {} batch?
            $"批次 #{batch.Id} · {batch.Jobs.Length} 集 · 可撤销 {batch.Jobs.Count(Active)} 集 · 已交接 {batch.Jobs.Count(x=>x.IntakeId>0)} 集":
            "未选择批次。";
    }
    static Task<T> Query<T>(Func<Store,T> action)=>Task.Run(()=>{
        using var db=new Store(RuntimePaths.Database);
        return action(db);
    });
    async void Run(Func<Task> action){
        if(busy||closed)return;
        busy=true;Actions();
        try{await action();}
        catch(Exception ex){
            Reset();
            status.Text=ex switch{
                OperationCanceledException=>"已取消核验，未入队。",
                InvalidDataException or InvalidOperationException=>ex.Message,
                IOException or UnauthorizedAccessException=>"无法读写。请核对文件路径、访问权限、同名文件和占用状态。",
                _=>"操作未完成，请刷新记录核实。"
            };
        }finally{busy=false;Actions();}
    }
    async Task Author(){
        var providers=await Query(db=>{
            var bound=db.SourceCandidates(show,season).Where(x=>x.Bound).Select(x=>x.Source).ToHashSet();
            return db.SeasonProviders(show,season).Where(x=>x.Enabled&&bound.Contains(x.Id)).ToArray();
        });
        if(providers.Length==0)throw new InvalidOperationException("请先在「搜索与核对」选定本季作品。");
        var dialog=new BatchAuthorWindow(show,season,providers,workName){Owner=this};
        dialog.ShowDialog();
        if(dialog.SavedFile is {} path){
            Reset();manifest.Text=path;
            status.Text="清单已生成，请核对片尾并预检。";
        }
    }
    async Task Preview(){
        Reset();
        string path=manifest.Text,ending=tail.Text;
        bool all=IsFull;
        using var cts=new CancellationTokenSource();
        hashing=cts;Actions();
        status.Text="正在核对清单、缺集及样片指纹…";
        var progress=new Progress<int>(n=>{
            if(hashing==cts&&!closed)status.Text=$"正在核验，已完成 {n} 集…";
        });
        try{
            var result=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.PreviewBatch(show,season,episodes,all,path,ending,cts.Token,progress);
            });
            cts.Token.ThrowIfCancellationRequested();
            if(closed||manifest.Text!=path||tail.Text!=ending||all!=IsFull)return;
            plan=result;lines.ItemsSource=result.Lines;
            summary.Text=$"本批 {result.Lines.Length} 集 · {result.Lines.Sum(x=>x.Offer.Bytes):N0} 字节 · 清单内容指纹前 12 位 {result.Digest[..12]}";
            status.Text="预检通过，未入队。核对逐集来源及处理方式后，再勾选授权。";
        }finally{hashing=null;}
    }
    async Task Enqueue(){
        if(plan is not {} approved||consent.IsChecked!=true)return;
        bool simulate=!approved.Full&&bind.IsChecked==true;
        Reset();bind.IsChecked=false;
        using var cts=new CancellationTokenSource();
        hashing=cts;abort.Content="取消复验";Actions();
        status.Text="正在锁定并重新核验全部样片与片尾，确认前可取消。";
        long id;
        var progress=new Progress<int>(n=>{
            if(hashing==cts&&!closed)status.Text=$"入队前复验 {n} / {approved.Lines.Length} 集…";
        });
        try{id=await Query(db=>db.QueueBatch(approved,simulate,cts.Token,progress));}
        finally{hashing=null;abort.Content="取消预检";}
        if(closed)return;
        tabs.SelectedIndex=1;
        await Reload($"已登记批次 #{id}，共 {approved.Lines.Length} 集。",id);
    }
    async Task Reload(string message,long? select=null){
        var id=select??Selected?.Id;
        var snapshot=await Query(db=>(Control:db.Control(),Name:WorkNames.Read(db).ForShow(show),Rows:db.BatchHistoryRows()
            .Where(x=>x.Show==show&&x.Season==season).OrderByDescending(x=>x.Id).ToArray()));
        workName=snapshot.Name;
        Title=$"批量镜像 · 第 {season} 季 · {workName}";
        recordsHeading.Text="选中批次查看逐集传输状态。点击上方刷新，读取最新进度。";
        recordsHeading.ToolTip=recordsHeading.Text+"\n番库 ID "+show;
        if(plan!=null&&plan.Lines.Any(x=>snapshot.Control!=("simulation",x.Offer.Generation))){
            Reset();message="运行代次已变化，请重新预检。";
        }
        history.ItemsSource=snapshot.Rows;
        history.SelectedItem=snapshot.Rows.FirstOrDefault(x=>x.Id==id);
        if(history.SelectedItem!=null&&history.IsVisible)history.ScrollIntoView(history.SelectedItem);
        status.Text=message;
    }
    async Task CancelBatch(){
        if(Selected is not {} batch)return;
        int count=await Query(db=>db.CancelBatch(batch.Id));
        await Reload($"批次 #{batch.Id} 已撤销 {count} 个未交接任务。",batch.Id);
    }
    async Task CancelOne(){
        if(jobs.SelectedItem is not MirrorJob job||Selected is not {} batch)return;
        bool changed=await Query(db=>db.CancelMirror(job.Id));
        await Reload(changed?$"已撤销第 {job.Offer.Route.Episode} 集。":"该任务已变化，请核对记录。",batch.Id);
    }
    async Task Export(){
        if(Selected is not {} batch)return;
        var dialog=new SaveFileDialog{Title="导出本机批次摘要（不覆盖）",Filter="CSV 摘要|*.csv",DefaultExt=".csv",
            FileName=$"批次-{batch.Id}.csv",AddToRecent=false,DereferenceLinks=false,OverwritePrompt=false};
        if(dialog.ShowDialog(this)!=true)return;
        var output=dialog.FileName;
        var current=await Query(db=>db.BatchHistoryRows().Single(x=>x.Id==batch.Id&&x.Show==show&&x.Season==season));
        await Task.Run(()=>BatchAudit.SaveNew(output,current));
        await Reload($"已导出批次 #{batch.Id} 的快照。");
    }
}
