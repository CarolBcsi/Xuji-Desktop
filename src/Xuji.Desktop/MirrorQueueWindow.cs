using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class MirrorQueueWindow : Window {
    sealed record Row(MirrorJob Item){
        public string Episode=>$"第 {Item.Offer.Route.Season} 季 {Item.Offer.Route.Episode} 集 · {Item.Offer.Route.Title}";
        public string Progress=>Item.Offer.Bytes>0?$"{(double)Item.Received/Item.Offer.Bytes:P1} · {Size(Item.Received)}":"—";
        public string Retry=>Item.Retry?.ToLocalTime().ToString("MM-dd HH:mm:ss")??"—";
        public string Target=>Item.Bind?"模拟投递":"仅出片";
        public string Intake=>Item.IntakeId>0?$"#{Item.IntakeId}":"—";
    }
    static string Size(long n)=>n<1024?$"{n:N0} B":n<1048576?$"{n/1024d:N1} KiB":$"{n/1048576d:N1} MiB";
    static Button ActionButton(string name,string caption)=>new(){Name=name,Content=caption,Padding=new Thickness(12,5,12,5)};
    static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5)};
    static WrapPanel Line(params FrameworkElement[] items){
        var panel=new WrapPanel();
        foreach(var el in items){
            el.Margin=new Thickness(5);el.VerticalAlignment=VerticalAlignment.Center;panel.Children.Add(el);
        }
        return panel;
    }
    readonly SourceRoute? route;
    readonly StackPanel editor=new();
    readonly TextBox file=new(){Name="MirrorFile"},tail=new(){Name="MirrorTail"};
    readonly CheckBox bind=new(){Name="MirrorBind",IsChecked=false,Content="出片后模拟投递"},
        consent=new(){Name="MirrorConsent",IsChecked=false,Content="已获授权，确认样片与所选季集一致，仅用于本轮离线队列"};
    readonly Button preview=ActionButton("MirrorPreview","预检文件"),queue=ActionButton("MirrorQueue","确认入队"),
        refresh=ActionButton("MirrorRefresh","刷新"),cancel=ActionButton("MirrorCancel","撤销所选"),retry=ActionButton("MirrorRetry","立即重试");
    readonly TextBlock status=Note(""),plan=Note(""),detail=Note("");
    readonly DataGrid jobs=new(){Name="MirrorJobs",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
        Margin=new Thickness(5),RowHeight=32};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    bool busy,closed,monitoring;
    long revision;
    CancellationTokenSource? hashing;
    MirrorOffer? offer;
    (string Intent,long Generation) control;
    MirrorJob? Selected=>(jobs.SelectedItem as Row)?.Item;

    public MirrorQueueWindow(SourceRoute? route){
        this.route=route;
        Title="附件传输 · 本机镜像";Width=970;Height=route==null?480:665;MinWidth=775;MinHeight=route==null?365:595;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        status.Name="MirrorStatus";plan.Name="MirrorPlan";detail.Name="MirrorDetail";
        var root=new DockPanel{Margin=new Thickness(14)};
        Content=root;
        void Add(FrameworkElement item,Dock edge=Dock.Top){DockPanel.SetDock(item,edge);root.Children.Add(item);}
        Add(Note("仅从本机 MP4 复制并校验，不访问附件地址、不实际投稿。已交接的任务请在素材接收记录中查看。"));
        if(route is {Attachment:true}){
            var title=Note($"第 {route.Season} 季 第 {route.Episode} 集 · {route.Title}  /  {SourceWorkspace.Friendly(route.Provider)}");
            title.FontWeight=FontWeights.SemiBold;title.FontSize=16;
            title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.ToolTip=title.Text+"\n番库 ID "+route.Show;
            editor.Children.Add(title);
            PathRow("附件样片",file);PathRow("片尾素材",tail);
            editor.Children.Add(Line(preview,bind));
            editor.Children.Add(plan);
            editor.Children.Add(Line(consent,queue));
            foreach(var el in new FrameworkElement[]{file,tail,bind,consent,preview,queue,plan})RegisterName(el.Name,el);
            file.TextChanged+=(_,_)=>Reset();tail.TextChanged+=(_,_)=>Reset();
            bind.Checked+=(_,_)=>consent.IsChecked=false;bind.Unchecked+=(_,_)=>consent.IsChecked=false;
            consent.Checked+=(_,_)=>UpdateActions();consent.Unchecked+=(_,_)=>UpdateActions();
            preview.Click+=(_,_)=>Run(PreviewFiles);
            queue.Click+=(_,_)=>Run(Enqueue);
            Add(editor);
        }else if(route!=null)Add(Note("此集只有观察记录。先选择有授权附件的来源，再添加本机镜像。"));
        foreach(var el in new FrameworkElement[]{jobs,refresh,cancel,retry,status,detail})RegisterName(el.Name,el);
        void Column(string caption,string property,int width)=>jobs.Columns.Add(new DataGridTextColumn{
            Header=caption,Binding=new Binding(property),Width=width});
        Column("编号","Item.Id",55);Column("状态","Item.State",72);Column("分集","Episode",205);
        Column("来源","Item.Offer.Route.Provider",110);Column("已传输","Progress",155);
        Column("处理方式","Target",90);Column("重试时间 · 本机","Retry",125);Column("接收号","Intake",75);
        Add(Line(Note("全部传输记录"),refresh,cancel,retry));
        Add(status,Dock.Bottom);Add(detail,Dock.Bottom);root.Children.Add(jobs);
        jobs.SelectionChanged+=(_,_)=>UpdateActions();
        refresh.Click+=(_,_)=>Run(()=>Reload("记录已刷新。"));
        cancel.Click+=(_,_)=>Run(()=>ChangeJob(false));
        retry.Click+=(_,_)=>Run(()=>ChangeJob(true));
        timer.Tick+=(_,_)=>MonitorJobs();
        Loaded+=(_,_)=>Run(()=>Reload("请选择记录查看校验及重试说明。"));
        Closing+=(_,e)=>{if(hashing!=null)hashing.Cancel();else if(busy)e.Cancel=true;};
        Closed+=(_,_)=>{timer.Stop();closed=true;};
        Reset();
    }
    void PathRow(string label,TextBox input){
        var picker=ActionButton("","选择 MP4");
        picker.Click+=(_,_)=>{
            var dlg=new OpenFileDialog{Title="选择已获授权的本机"+label,Filter="本机 MP4|*.mp4",AddToRecent=false,
                CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(dlg.ShowDialog(this)==true)input.Text=dlg.FileName;
        };
        var panel=new DockPanel{Margin=new Thickness(5,3,5,3)};
        DockPanel.SetDock(picker,Dock.Right);panel.Children.Add(picker);
        panel.Children.Add(Note(label));input.Margin=new Thickness(5,0,8,0);input.VerticalContentAlignment=VerticalAlignment.Center;
        input.ToolTip="选择或粘贴本机 MP4 文件完整路径";panel.Children.Add(input);editor.Children.Add(panel);
    }
    void Reset(){
        offer=null;consent.IsChecked=false;
        plan.Text="需开启离线队列，并有唯一可信的同季同集缺集记录。选好两个文件后预检。";
        UpdateActions();
    }
    void UpdateActions(){
        editor.IsEnabled=refresh.IsEnabled=jobs.IsEnabled=!busy;
        preview.IsEnabled=!busy&&route is {Attachment:true}&&file.Text.Length>0&&tail.Text.Length>0;
        consent.IsEnabled=!busy&&offer!=null;
        queue.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        var job=Selected;
        cancel.IsEnabled=!busy&&job?.State is "等待" or "传输中" or "退避";
        retry.IsEnabled=!busy&&job is {State:"退避"}&&control==("simulation",job.Offer.Generation);
        detail.Text=job==null?"选择记录后可撤销未交接的传输，或提前重试本轮退避任务。":
            $"#{job.Id}  总计 {Size(job.Offer.Bytes)}  ·  续传起点 {Size(job.Resumed)}  ·  失败 {job.Failures} 次  ·  {job.Note}";
    }
    static Task<T> Query<T>(Func<Store,T> action)=>Task.Run(()=>{
        using var db=new Store(RuntimePaths.Database);
        return action(db);
    });
    async void Run(Func<Task> action){
        if(busy||closed)return;
        busy=true;revision++;timer.Stop();UpdateActions();
        try{await action();}
        catch(Exception ex){
            Reset();
            status.Text=ex switch{
                InvalidOperationException or InvalidDataException=>ex.Message,
                IOException or UnauthorizedAccessException=>"文件读取失败，请检查本机路径、权限或文件是否正被占用。",
                _=>"操作未完成，请刷新记录核实状态。"
            };
        }finally{busy=false;UpdateActions();ResumeTimer();}
    }
    void ResumeTimer(){
        if(!busy&&!closed&&jobs.Items.Cast<Row>().Any(x=>x.Item.State is "等待" or "传输中" or "退避"))timer.Start();
    }
    // Background refresh must not steal keyboard focus, reset the current form
    // or overwrite a newer user action with an earlier database snapshot.
    async void MonitorJobs(){
        if(busy||closed||monitoring)return;
        monitoring=true;
        timer.Stop();
        long start=revision;
        try{await Reload(null);}
        catch(Exception){if(!closed&&revision==start)status.Text="自动刷新失败，可点击刷新重试。";}
        finally{monitoring=false;ResumeTimer();}
    }
    async Task Reload(string? message,long? select=null){
        long start=revision;
        var snapshot=await Query(db=>(Control:db.Control(),Rows:db.MirrorJobs().OrderByDescending(x=>x.Id).Select(x=>new Row(x)).ToArray()));
        if(closed||revision!=start)return;
        var id=select??Selected?.Id;
        control=snapshot.Control;
        if(offer!=null&&control!=("simulation",offer.Generation)){
            Reset();message="运行状态已变化，请重新预检。";
        }
        if(!jobs.Items.Cast<Row>().SequenceEqual(snapshot.Rows)){
            jobs.ItemsSource=snapshot.Rows;
            jobs.SelectedItem=snapshot.Rows.FirstOrDefault(x=>x.Item.Id==id);
            if(select!=null&&jobs.SelectedItem!=null)jobs.ScrollIntoView(jobs.SelectedItem);
        }
        if(message!=null)status.Text=message;
        UpdateActions();
    }
    async Task PreviewFiles(){
        Reset();
        if(route is not {Attachment:true} target)return;
        var source=file.Text;var ending=tail.Text;
        status.Text="正在校验缺集与文件指纹，关闭窗口可取消预检…";
        using var cts=new CancellationTokenSource();
        hashing=cts;
        try{
            var result=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.PreviewMirror(target,source,ending,cts.Token);
            });
            if(closed||source!=file.Text||ending!=tail.Text)return;
            offer=result;
            plan.Text=$"计划传输 {Size(result.Bytes)}（{result.Bytes:N0} 字节） · 缺集依据 {result.Gap.Site} · 样片 SHA-256 前 12 位 {result.Digest[..12]}";
            status.Text="预检通过。核对季集和处理方式后，勾选授权再入队。";
        }finally{hashing=null;}
    }
    async Task Enqueue(){
        if(offer is not {} verified||consent.IsChecked!=true)return;
        bool simulate=bind.IsChecked==true;
        Reset();
        var id=await Query(db=>db.QueueMirror(verified,simulate));
        bind.IsChecked=false;
        await Reload($"已加入本机传输队列 #{id}。关闭此窗口不会撤销任务。",id);
    }
    async Task ChangeJob(bool again){
        if(Selected is not {} job)return;
        var ok=await Query(db=>again?db.RetryMirror(job.Id,job.Offer.Generation):db.CancelMirror(job.Id));
        await Reload(!ok?"任务状态已变化，请核对记录。":again?"已请求重试。":"已撤销，未删除样片或片尾。",job.Id);
    }
}
