using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class HealthRepairWindow:Window {
    sealed record Difference(int Episode,string Before,string After,string Change);
    readonly ShelfHealth row;
    readonly string database=RuntimePaths.Database;
    readonly Button preview=ActionButton("Preview","重新预检原文件"),apply=ActionButton("Apply","确认恢复映射"),
        cancel=ActionButton("Cancel","取消操作"),close=ActionButton("Close","关闭");
    readonly CheckBox consent=new(){Name="HealthRepairConsent",Margin=new Thickness(0,8,0,8),
        Content="我已核对全部集号，仅恢复这条线路的映射，不恢复观察计划。"};
    readonly TextBlock status=Note("Status"),summary=Note("Summary"),source=Note("Source");
    readonly DataGrid rows=new(){Name="HealthRepairRows",AutoGenerateColumns=false,IsReadOnly=true,
        CanUserAddRows=false,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    ShelfRepair? verified;
    CancellationTokenSource? pending;
    bool restored;

    static TextBlock Note(string name)=>new(){Name="HealthRepair"+name,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,0,4)};
    static Button ActionButton(string name,string caption)=>new(){Name="HealthRepair"+name,
        Content=caption,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,8,0)};

    public HealthRepairWindow(ShelfHealth row){
        this.row=row with{Episodes=row.Episodes.ToArray(),Added=row.Added.ToArray()};
        Title="恢复分集映射 · 仅本机";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(780,SystemParameters.WorkArea.Width);Height=Math.Min(570,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(600,Width);MinHeight=Math.Min(460,Height);
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{preview,apply,cancel,close,consent,source,status,summary,rows})
            RegisterName(el.Name,el);

        var body=new DockPanel{Margin=new Thickness(16)};Content=body;
        void DockAt(UIElement item,Dock side=Dock.Top){DockPanel.SetDock(item,side);body.Children.Add(item);}
        var identity=$"#{row.Id} · {row.Label} · {row.Provider} / {row.Line}";
        DockAt(new TextBlock{Text=identity,ToolTip=identity,FontSize=18,FontWeight=FontWeights.SemiBold,
            TextTrimming=TextTrimming.CharacterEllipsis});
        DockAt(new TextBlock{Text="全部停止后，只读取原计划指定的本机详情文件。请勿替换其他文件。预检不写入，恢复不下载、不投稿。",
            Margin=new Thickness(0,7,0,4),TextWrapping=TextWrapping.Wrap});
        source.TextWrapping=TextWrapping.NoWrap;source.TextTrimming=TextTrimming.CharacterEllipsis;
        DockAt(source);DockAt(summary);
        DockAt(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=66},Dock.Bottom);
        DockAt(new WrapPanel{Children={preview,apply,cancel,close}},Dock.Bottom);
        DockAt(consent,Dock.Bottom);
        foreach(var (label,key) in new[]{("本地集号","Episode"),("上次可信","Before"),("本次预检","After"),("变化","Change")})
            rows.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(key){Mode=BindingMode.OneWay},
                Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
        rows.RowHeight=27;
        body.Children.Add(rows);
        preview.Click+=(_,_)=>{if(preview.IsEnabled)Run(null);};
        apply.Click+=(_,_)=>{if(apply.IsEnabled&&verified!=null)Run(verified);};
        consent.Checked+=(_,_)=>Controls();consent.Unchecked+=(_,_)=>Controls();
        cancel.Click+=(_,_)=>Cancel();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(pending!=null){e.Cancel=true;Cancel();}};
        Clear();
        status.Text=row.CanRepair?"请重新预检，核对新增及保留的集号。":"当前不能恢复，请返回观察日报刷新。";
        Controls();
    }

    void Controls(){
        close.IsEnabled=pending==null;
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
        preview.IsEnabled=pending==null&&row.CanRepair&&!restored;
        consent.IsEnabled=preview.IsEnabled&&verified!=null;
        apply.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    void Clear(){
        verified=null;consent.IsChecked=false;rows.ItemsSource=null;
        summary.Text=$"上次可信：{row.Previous} · {row.TrustedText}";
        source.Text="原计划 · "+row.Note;source.ToolTip=source.Text;
    }
    void Cancel(){
        if(pending==null)return;
        pending.Cancel();Controls();status.Text="已请求取消，请等待最终结果。";
    }
    Difference[] Compare(ShelfRepair plan){
        var before=row.Episodes.ToHashSet();
        var after=plan.Episodes.ToHashSet();
        return before.Union(after).OrderBy(i=>before.Contains(i)&&after.Contains(i)).ThenBy(i=>i)
            .Select(i=>new Difference(i,before.Contains(i)?"有":"—",after.Contains(i)?"有":"—",
                !after.Contains(i)?"缺失":!before.Contains(i)?"新增":"保留")).ToArray();
    }
    async void Run(ShelfRepair? commit){
        if(pending!=null||restored||!row.CanRepair)return;
        using var scope=MediaWorkScope.Link();
        pending=scope;
        verified=null;consent.IsChecked=false;
        if(commit==null)Clear();
        Controls();
        status.Text=commit==null?"正在预检原文件…":"正在复核并恢复映射…";
        string? filename=null;
        try{
            if(commit!=null){
                var added=await Task.Run(()=>{
                    using var db=new Store(database);
                    return db.ApplyRepair(commit,scope.Token);
                },scope.Token);
                // A late stop request must not hide a completed transaction.
                restored=true;
                status.Text=$"已恢复映射，新增 {added} 集。原观察计划仍已停止；如需继续观察，请另行登记。";
                return;
            }
            var result=await Task.Run(()=>{
                using var db=new Store(database);
                var plan=db.ShelfSchedules().SingleOrDefault(p=>p.Id==row.Id);
                if(plan!=null)filename=Path.GetFileName(plan.File);
                var repair=db.PreviewRepair(row,scope.Token);
                return (Preview:repair,Changes:Compare(repair));
            },scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            rows.ItemsSource=result.Changes;
            var p=result.Preview;
            int missing=result.Changes.Length-p.Episodes.Length;
            summary.Text=$"上次可信：{row.Previous} · 本次 {p.Episodes.Length} 集 · 新增 {p.Added.Length} 集 · 缺失 {missing} 集";
            if(p.Episodes.Length==0||missing!=0){
                status.Text="集号不完整，不能恢复。请核对原文件。";return;
            }
            verified=p;
            status.Text="预检完成。变化的集号排在前面，选中行不改变恢复范围。";
        }catch(OperationCanceledException){
            Clear();status.Text="操作已取消，请重新预检。";
        }catch(Exception ex){
            Clear();
            var reason=ex is InvalidOperationException or InvalidDataException?ex.Message:
                "请检查原文件、读取权限和本机资料库。";
            status.Text=$"未完成：{reason} 请重新预检；记录变化时请返回观察日报刷新。";
        }finally{
            if(!string.IsNullOrWhiteSpace(filename)){
                source.Text="原详情文件："+filename;
                source.ToolTip=source.Text;
            }
            pending=null;Controls();
        }
    }
}
