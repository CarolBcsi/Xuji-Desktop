using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MaterialAuditWindow : Window {
    public string ShowId { get; }
    public MaterialAudit? Result { get; private set; }
    public DataGrid Rows => LinesGrid;
    public Task InitialCheck { get; }
    public bool IsBusy => reading != null || saving;
    public event Action? PermissionsChanged;
    CancellationTokenSource? reading;
    ShowRow? snapshot;
    bool saving, closed;

    public MaterialAuditWindow(string show){
        InitializeComponent();
        MediaSurface.Highlight(Recheck);
        foreach(var column in LinesGrid.Columns.OfType<DataGridTextColumn>())
            if(column.Binding is System.Windows.Data.Binding {Path.Path:{} path})column.ElementStyle=MediaSurface.Cell(path);
        ShowId=show;
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        Identity.Text="正在读取番剧资料…";
        Filter.SelectedIndex=0;
        Closed+=(_,_)=>{closed=true;reading?.Cancel();};
        InitialCheck=ReadAsync();
    }

    void UpdateControls(){
        Recheck.IsEnabled=!IsBusy;
        CancelRead.IsEnabled=reading is {IsCancellationRequested:false};
        Filter.IsEnabled=Result!=null && !IsBusy;
        PauseButton.IsEnabled=!IsBusy && Result!=null && (Result.Tracking||Result.Download||Result.Upload);
        Confirmation.Visibility=Visibility.Collapsed;
        Actions.Visibility=Visibility.Visible;
    }

    async Task ReadAsync(string prefix=""){
        if(closed||IsBusy)return;
        using var current=MediaWorkScope.Link();
        reading=current;
        Result=null;
        snapshot=null;
        Permissions.Text="";
        Summary.Text="正在只读核对本机记录和文件指纹…";
        Notice.Text=prefix+"取消对账不会关闭权限，也不会改动文件。";
        BindLines();
        UpdateControls();
        try{
            var (row,audit,subject)=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                var item=db.Shows().Single(x=>x.Id==ShowId);
                var result=await db.AuditMaterials(ShowId,current.Token);
                int? id=null;db.ReadHome(()=>id=db.BangumiFor(ShowId));
                return (item,result,id);
            },current.Token);
            current.Token.ThrowIfCancellationRequested();
            if(closed)return;
            if(audit.Show!=ShowId)throw new InvalidOperationException();
            snapshot=row;
            Result=audit;
            Title="素材对账 · "+row.Site;
            Identity.Text=$"{row.Site}  ·  "+(subject==null?"待关联 Bangumi":"Bangumi "+subject);
            static string State(bool on)=>on?"开":"关";
            Permissions.Text=$"追踪 {State(audit.Tracking)}    下载 {State(audit.Download)}    上传 {State(audit.Upload)}";
            Summary.Text=$"{audit.Lines.Length} 条记录   ·   已核新增 {audit.Lines.Count(x=>x.Added)}   ·   需要人工核实 {audit.Lines.Count(x=>x.Manual)}   ·   对账于 {DateTime.Now:HH:mm:ss}";
            Notice.Text=prefix+audit.Advice;
            BindLines();
        }catch(OperationCanceledException) when(current.IsCancellationRequested){
            if(closed)return;
            Summary.Text="已取消本次对账";
            Notice.Text=prefix+"未展示不完整结果。请重新对账后核实。";
        }catch(Exception){
            if(closed)return;
            Summary.Text="未能完成对账";
            Notice.Text=prefix+"请检查“名称与合集绑定”中的条目、本机数据库与素材目录是否可读，再重新对账。";
        }finally{
            reading=null;
            if(!closed)UpdateControls();
        }
    }

    async void Reload(object sender,RoutedEventArgs e)=>await ReadAsync();
    void CancelAudit(object sender,RoutedEventArgs e){
        if(reading==null)return;
        CancelRead.IsEnabled=false;
        Summary.Text="正在取消对账…";
        reading.Cancel();
    }

    void FilterChanged(object sender,SelectionChangedEventArgs e)=>BindLines();
    void BindLines(){
        var lines=Result?.Lines??[];
        var shown=Filter.SelectedIndex switch{
            1=>lines.Where(x=>x.Manual).ToArray(),
            2=>lines.Where(x=>x.Added).ToArray(),
            _=>lines
        };
        LinesGrid.ItemsSource=shown;
        CountLabel.Text=Result==null?"":$"显示 {shown.Length} / {lines.Length} 条";
        if(shown.Length>0)LinesGrid.SelectedIndex=0;
        else Evidence.Text=Result==null?"选中记录后，可查看来源、路径、指纹及核实建议。":
            lines.Length==0?"未找到关联记录，不代表本机没有文件。":"当前筛选无记录，请切换至全部记录。";
    }

    void ShowEvidence(object sender,SelectionChangedEventArgs e){
        if(LinesGrid.SelectedItem is not MaterialLine item){Evidence.Text="";return;}
        static string OrNone(string value)=>string.IsNullOrWhiteSpace(value)?"无证据":value;
        var size=item.Bytes is long n?$"{n:N0} 字节":"大小未知";
        Evidence.Text=$"{item.Kind} · {item.Origin} · {item.Status}  |  {(item.Manual?"需人工核实":"核实建议")}：{item.Advice}\n"+
            $"文件：{OrNone(item.Path)}  ·  {size}\n指纹：{OrNone(item.Digest)}";
        Evidence.ScrollToHome();
    }

    void RequestPause(object sender,RoutedEventArgs e){
        if(!PauseButton.IsEnabled||snapshot==null)return;
        Question.Text=$"仅关闭《{snapshot.Site}》的追踪、下载和投稿？不影响其他番剧和全局开关，不删除任何文件。";
        Actions.Visibility=Visibility.Collapsed;
        Confirmation.Visibility=Visibility.Visible;
        Back.Focus();
    }
    void AbortPause(object sender,RoutedEventArgs e)=>UpdateControls();
    async void ConfirmPause(object sender,RoutedEventArgs e){
        if(IsBusy||closed||Confirmation.Visibility!=Visibility.Visible||snapshot is not {} expected||Result is not {} audit)return;
        saving=true;
        UpdateControls();
        Notice.Text="正在核对本番身份和权限…";
        string message;
        try{
            var changed=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var row=db.Shows().Single(x=>x.Id==ShowId);
                if((row.Site,row.Local,row.Season)!=(expected.Site,expected.Local,expected.Season)||
                    (row.Tracking,row.Download,row.Upload)!=(audit.Tracking,audit.Download,audit.Upload))return false;
                db.PauseMaterials(ShowId,expected);
                return true;
            });
            message=changed?"已关闭本番三项权限，文件未改动。":"条目或权限已经变化，未执行关闭。请核实后重新确认。";
            if(changed&&!closed)PermissionsChanged?.Invoke();
        }catch(Exception){
            message="关闭结果未确认，请核实当前权限。";
        }finally{saving=false;}
        await ReadAsync(message);
    }
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
}
