using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class SweepWindow : Window {
    static readonly string[] Days=["每日","周一","周二","周三","周四","周五","周六","周日"];
    readonly string show,database=RuntimePaths.Database;
    readonly int season;
    readonly TextBox path=new(){Name="SweepPath",Padding=new Thickness(6,4,6,4),VerticalContentAlignment=VerticalAlignment.Center,
        ToolTip="粘贴本机联搜清单的完整路径，或选择 JSON 文件。"};
    readonly Button browse=Btn("Browse","选择清单…"),author=Btn("Author","制作清单…"),inspect=Btn("Preview","联搜预检"),
        apply=Btn("Apply","确认写入"),arm=Btn("Arm","登记观察"),cancel=Btn("Cancel","取消操作");
    readonly TextBlock summary=Note("Summary"),status=Note("Status"),timing=Note("Timing");
    readonly CheckBox confirm=new(){Name="SweepConfirm",Margin=new Thickness(0,6,0,4)};
    readonly ComboBox day=new(){Name="SweepDay",ItemsSource=Days,SelectedIndex=0,Width=84};
    readonly TextBox time=new(){Name="SweepTime",Text="18:00",MaxLength=5,Width=72,Padding=new Thickness(5,3,5,3)};
    readonly TabControl tabs=new(){Name="SweepTabs",Margin=new Thickness(0,5,0,5)};
    readonly TabItem sourcesTab=new(),routesTab=new();
    readonly DataGrid rows=GridFor("Rows"),routes=GridFor("Routes"),history=GridFor("History");
    readonly Button recent=Btn("Recent","历史记录"),reuse=Btn("Reuse","使用所选清单路径");
    CancellationTokenSource? pending;
    SweepPreview? preview;
    int weekday;
    static Button Btn(string key,string title)=>new(){Name="Sweep"+key,Content=title,Padding=new Thickness(11,5,11,5),
        Margin=new Thickness(0,2,8,2)};
    static TextBlock Note(string key)=>new(){Name="Sweep"+key,Margin=new Thickness(0,4,0,4),TextWrapping=TextWrapping.Wrap};
    static DataGrid GridFor(string key)=>new(){Name="Sweep"+key,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserSortColumns=false,CanUserReorderColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
        SelectionMode=DataGridSelectionMode.Single,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    static void Column(DataGrid grid,string title,string binding,int width){
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(4)));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        grid.Columns.Add(new DataGridTextColumn{Header=title,Width=width,Binding=new Binding(binding){Mode=BindingMode.OneWay},ElementStyle=style});
    }
    public SweepWindow(string show,int season,string? file=null){
        this.show=show;this.season=season;
        Title=$"本机联搜 · 第 {season} 季";
        Loaded+=async (_,_)=>{
            try{
                var caption=await Task.Run(()=>{using var db=new Store(database);return WorkNames.Read(db).ForShow(show);});
                if(IsLoaded)Title=$"本机联搜 · 第 {season} 季 · {caption}";
            }catch(Exception ex)when(ex is IOException or InvalidOperationException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException){
                // The existing controls report database errors when used. A
                // missing window caption must never block opening the manifest.
            }
        };
        Width=Math.Min(1030,SystemParameters.WorkArea.Width);Height=Math.Min(665,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(750,Width);MinHeight=Math.Min(530,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{path,browse,author,inspect,apply,arm,cancel,summary,status,timing,confirm,day,time,tabs,rows,routes,history,recent,reuse})
            RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(16,12,16,12)};Content=root;
        void Put(UIElement element,Dock edge=Dock.Top){DockPanel.SetDock(element,edge);root.Children.Add(element);}
        Put(SourceUi.WorkHeading(this));
        Put(new TextBlock{Text="按来源顺序比对已授权的本机文件。仅候选项需另行核对，不自动选定。这里不联网、不接收媒体、不投稿。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
        Put(new DockPanel{Children={browse,author,inspect,path}});
        Put(summary);
        Put(status,Dock.Bottom);
        Put(new WrapPanel{Children={apply,arm,cancel,recent}},Dock.Bottom);
        Put(confirm,Dock.Bottom);
        var clock=new DockPanel{Margin=new Thickness(0,4,0,4)};
        clock.Children.Add(new TextBlock{Text="上海时间",VerticalAlignment=VerticalAlignment.Center});
        day.Margin=new Thickness(8,0,8,0);clock.Children.Add(day);
        time.Margin=new Thickness(0,0,10,0);clock.Children.Add(time);
        clock.Children.Add(timing);Put(clock,Dock.Bottom);

        Column(rows,"来源","Provider",104);Column(rows,"状态","Status",82);
        Column(rows,"匹配作品","Title",135);Column(rows,"线路","Line",92);
        Column(rows,"偏移","Offset",50);Column(rows,"候选","Candidates",50);
        Column(rows,"集数","Episodes.Length",52);Column(rows,"新增","Added",50);
        rows.Columns.Add(new DataGridCheckBoxColumn{Header="写入",Binding=new Binding("Write"){Mode=BindingMode.OneWay},Width=50});
        rows.Columns.Add(new DataGridCheckBoxColumn{Header="登记",Binding=new Binding("Schedule"){Mode=BindingMode.OneWay},Width=50});
        Column(rows,"说明","Note",204);
        Column(rows,"作品标识","Work",230);Column(rows,"搜索快照","SearchFile",160);Column(rows,"观察详情文件","DetailFile",175);
        Column(routes,"本地集号","Episode",100);Column(routes,"优先来源","Provider",185);
        Column(routes,"上游集号","Original",100);Column(routes,"线路","Line",182);
        Column(routes,"其他可用源数","Alternatives",126);
        sourcesTab.Content=rows;routesTab.Content=routes;
        tabs.Items.Add(sourcesTab);tabs.Items.Add(routesTab);
        Column(history,"本机时间","LocalTime",146);Column(history,"动作","Action",85);
        Column(history,"清单","FileName",138);Column(history,"涉及源","Sources",65);
        Column(history,"有映射","Mapped",65);Column(history,"涉及集","Episodes",65);
        Column(history,"上海观察时刻","Schedule",127);Column(history,"代次","Generation",60);
        Column(history,"条目","Subject",86);Column(history,"完整本机路径","File",340);
        var historyPanel=new DockPanel();
        var header=new WrapPanel{Children={reuse,new TextBlock{Text="只填路径，重新核验后才能操作。历史不表示当前许可。",VerticalAlignment=VerticalAlignment.Center}}};
        DockPanel.SetDock(header,Dock.Top);historyPanel.Children.Add(header);historyPanel.Children.Add(history);
        tabs.Items.Add(new TabItem{Content=historyPanel,Header="本季历史",Visibility=Visibility.Collapsed});
        root.Children.Add(tabs);
        recent.Click+=(_,_)=>Execute("正在读取本季历史…",(db,_)=>db.SweepHistory(show,season),items=>{
            history.ItemsSource=items;
            ((TabItem)tabs.Items[2]).Visibility=Visibility.Visible;
            tabs.SelectedIndex=2;
            status.Text=$"最近 {items.Length} 笔操作（最多 100）。涉及集数仅对本次操作来源去重。";
        });
        history.SelectionChanged+=(_,_)=>UpdateActions();
        reuse.Click+=(_,_)=>{
            if(pending==null&&history.SelectedItem is SweepRecord entry){path.Text=entry.File;Reset();}
        };

        path.Text=file??"";
        path.TextChanged+=(_,_)=>Reset();
        day.SelectionChanged+=(_,_)=>ClockChanged();
        time.TextChanged+=(_,_)=>ClockChanged();
        confirm.Checked+=(_,_)=>UpdateActions();confirm.Unchecked+=(_,_)=>UpdateActions();
        inspect.Click+=(_,_)=>Preview();
        author.Click+=(_,_)=>CreateManifest();
        browse.Click+=(_,_)=>{
            if(!browse.IsEnabled)return;
            var picker=new OpenFileDialog{Title="选择本机联搜清单",Filter="联搜清单|*.json",AddToRecent=false,
                Multiselect=false,CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(picker.ShowDialog(this)==true){path.Text=picker.FileName;Reset();}
        };
        cancel.Click+=(_,_)=>Cancel();
        apply.Click+=(_,_)=>Commit(false);arm.Click+=(_,_)=>Commit(true);
        Closing+=(_,e)=>{if(pending!=null){e.Cancel=true;Cancel();}};
        Reset();
    }
    void Reset(){
        preview=null;weekday=0;confirm.IsChecked=false;
        ((TabItem)tabs.Items[2]).Visibility=Visibility.Collapsed;
        history.ItemsSource=null;
        rows.ItemsSource=routes.ItemsSource=null;
        sourcesTab.Header="来源核对";routesTab.Header="逐集优先";tabs.SelectedIndex=0;
        summary.Text="预检只显示清单内来源，清单外的已有线路不变。";
        confirm.Content="请先预检并核对来源、作品与线路。";
        status.Text="全部停止后可写入候选和分集。启动离线队列后，重新预检即可登记本机观察。";
        UpdateActions();
    }
    void ClockChanged(){confirm.IsChecked=false;UpdateActions();}
    bool ValidClock(out TimeOnly slot)=>TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out slot)
        &&day.SelectedIndex>=0&&(day.SelectedIndex==0||day.SelectedIndex==weekday);
    void UpdateActions(){
        bool idle=pending==null;
        author.IsEnabled=browse.IsEnabled=path.IsEnabled=recent.IsEnabled=idle;
        reuse.IsEnabled=idle&&history.SelectedItem is SweepRecord;
        inspect.IsEnabled=idle&&!string.IsNullOrWhiteSpace(path.Text);
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
        bool canWrite=preview?.CanApply==true;
        bool canSchedule=preview?.CanArm==true;
        day.IsEnabled=time.IsEnabled=idle&&canSchedule;
        bool valid=ValidClock(out var slot);
        timing.Text=!canSchedule?"观察只读取本机详情文件，全部停止后失效。":
            !valid?"请输入 HH:mm，选择每日或与 Bangumi 一致的更新日。":
            $"下次计划：{UpdateWindow.Next(DateTimeOffset.UtcNow,day.SelectedIndex,slot.Hour,slot.Minute):MM-dd HH:mm}。若今日时段已过，可能立即补查。";
        confirm.IsEnabled=idle&&(canWrite||canSchedule&&valid);
        apply.IsEnabled=canWrite&&confirm.IsEnabled&&confirm.IsChecked==true;
        arm.IsEnabled=canSchedule&&valid&&confirm.IsEnabled&&confirm.IsChecked==true;
    }
    void Cancel(){
        if(pending==null)return;
        pending.Cancel();cancel.IsEnabled=false;status.Text="已申请取消，正在等待操作结果…";
    }
    async void Execute<T>(string message,Func<Store,CancellationToken,T> action,Action<T> done){
        if(pending!=null)return;
        using var work=MediaWorkScope.Link();
        pending=work;Reset();status.Text=message;
        try{
            var result=await Task.Run(()=>{
                work.Token.ThrowIfCancellationRequested();
                using var db=new Store(database);
                return action(db,work.Token);
            },work.Token);
            // A committed result remains valid even if cancellation arrived while returning to the dispatcher.
            done(result);
        }catch(OperationCanceledException){Reset();status.Text="操作已取消。请重新预检。";}
        catch(Exception ex){
            Reset();
            status.Text="操作未完成："+(ex is InvalidOperationException or InvalidDataException or ArgumentException
                ?ex.Message:"请检查清单、文件权限和本机资料库状态。")+" 请重新预检。";
        }finally{pending=null;UpdateActions();}
    }
    void CreateManifest(){
        if(!author.IsEnabled)return;
        Execute("正在读取来源列表…",(db,token)=>(Providers:db.SeasonProviders(show,season),Subject:db.BangumiFor(show)??0,
            Name:WorkNames.Read(db).ForShow(show)),result=>{
            pending!.Token.ThrowIfCancellationRequested();
            var editor=new SweepAuthorWindow(result.Providers,result.Subject,season,result.Name){Owner=this};
            editor.ShowDialog();
            if(editor.SavedFile is string saved)path.Text=saved;
            status.Text=editor.SavedFile==null?"未创建新清单。":"已保存新清单，请联搜预检。";
        });
    }
    void Preview(){
        if(!inspect.IsEnabled)return;
        var source=path.Text;
        Execute("正在按优先顺序核对本机搜索、作品和分集…",(db,token)=>{
            var p=db.PreviewSweep(show,season,source,token);
            var dayNumber=p.Subject==0?0:db.BangumiEntries().Single(x=>x.Id==p.Subject).Weekday;
            return (Preview:p,Day:dayNumber);
        },result=>{
            pending!.Token.ThrowIfCancellationRequested();
            if(path.Text!=source){Reset();return;}
            var p=result.Preview;
            preview=p;weekday=result.Day;
            rows.ItemsSource=p.Rows;routes.ItemsSource=p.Routes;
            sourcesTab.Header=$"来源核对 · {p.Rows.Length}";routesTab.Header=$"逐集优先 · {p.Routes.Length} 集";
            var pin=p.Pin==""?"按优先顺序":"固定 "+(p.Rows.FirstOrDefault(x=>x.Source==p.Pin)?.Provider??p.Pin);
            var subject=p.Subject==0?"未关联 Bangumi":$"Bangumi #{p.Subject} · {(weekday is >=1 and <=7?Days[weekday]:"更新日未定")}";
            summary.Text=$"{subject}　{pin}　{(p.Intent=="stopped"?"已停止":"离线运行")} · 代次 {p.Generation}\n"+
                $"本清单 {p.Rows.Length} 个来源，优先路线覆盖 {p.Routes.Length} 集。向右滚动核对作品标识与观察文件，选择行不改变批次范围。";
            confirm.Content=p.CanApply?$"我已核对并同意写入全部 {p.Rows.Count(x=>x.Write)} 个标记来源的候选或映射。":
                p.CanArm?$"我同意本轮按上述时间观察全部 {p.Rows.Count(x=>x.Schedule)} 个标记来源的本机详情。":"本次没有可确认的操作。";
            status.Text="预检完成。"+(p.Rows.Any(x=>x.Status=="绑定待核")?"存在绑定冲突，请先人工核对原线路。":
                p.CanApply?"请核对写入列与逐集优先路线，再勾选确认。":
                p.CanArm?"确认后每个来源分别登记，计划可在“查看 / 撤销计划”中管理。":
                p.Intent=="stopped"?"无可写变更。已映射来源可在离线队列运行后重新预检。":"无可登记来源，请核对现有计划、接收权限及映射状态。");
        });
    }
    void Commit(bool schedule){
        if(preview is not {} p||!(schedule?arm:apply).IsEnabled)return;
        if(schedule){
            if(!ValidClock(out var slot))return;
            int index=day.SelectedIndex;
            Execute("正在复核并登记本机观察…",(db,token)=>db.ArmSweep(p,index,slot.Hour,slot.Minute,token),ids=>{
                status.Text=$"已登记 {ids.Length} 条本机观察计划，{Days[index]} {slot:HH:mm}（上海时间）。请在“查看 / 撤销计划”中管理。";
            });
        }else{
            Execute("正在复核并写入联搜结果…",(db,token)=>db.ApplySweep(p,token),n=>{
                status.Text=$"已写入 {n} 个来源。返回“搜索与核对”检查候选；启动离线队列后可重新预检并登记观察。";
            });
        }
    }
}
