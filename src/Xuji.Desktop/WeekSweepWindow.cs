using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekSweepWindow:Window {
    readonly WeekSheet sheet;
    readonly WeekRow[] selected;
    readonly string database=RuntimePaths.Database;
    readonly TextBox path=new(){Name="WeekSweepPath",Padding=new Thickness(5,4,5,4),VerticalContentAlignment=VerticalAlignment.Center,
        ToolTip="粘贴本机文件夹的完整路径。各番清单按 Bangumi 条目号命名，例如 400001.json。"};
    readonly TextBox time=new(){Name="WeekSweepTime",Text="18:00",MaxLength=5,Width=68,Padding=new Thickness(5,3,5,3)};
    readonly Button browse=Btn("Browse","选择目录…"),inspect=Btn("Preview","整周预检"),apply=Btn("Apply","确认写入"),
        arm=Btn("Arm","登记观察"),cancel=Btn("Cancel","取消操作"),close=Btn("Close","关闭");
    readonly TextBlock status=Note("Status"),summary=Note("Summary"),detail=Note("Detail"),clock=Note("Clock");
    readonly CheckBox confirm=new(){Name="WeekSweepConfirm",VerticalAlignment=VerticalAlignment.Center};
    readonly CheckBox consent=new(){Name="WeekSweepScheduleConsent",VerticalAlignment=VerticalAlignment.Center};
    readonly DataGrid items=Table("Items"),rows=Table("Rows"),routes=Table("Routes");
    readonly TabControl tabs=new(){Name="WeekSweepTabs"};
    readonly TabItem sourcesTab=new(){Header="来源与核对文件"},routesTab=new(){Header="逐集优先"};
    readonly string expected;
    WeekPreview? preview;
    CancellationTokenSource? pending;
    int folderRevision;

    static Button Btn(string key,string title)=>new(){Name="WeekSweep"+key,Content=title,
        Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,1,8,1)};
    static TextBlock Note(string key)=>new(){Name="WeekSweep"+key,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,0,4)};
    static DataGrid Table(string key)=>new(){Name="WeekSweep"+key,IsReadOnly=true,AutoGenerateColumns=false,
        CanUserSortColumns=false,CanUserReorderColumns=false,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    static void Columns(DataGrid table,params (string title,string field,int width)[] columns){
        foreach(var (title,field,width) in columns){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,4,5,4)));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            table.Columns.Add(new DataGridTextColumn{Header=title,Width=width,ElementStyle=style,
                Binding=new Binding(field){Mode=BindingMode.OneWay}});
        }
        table.FrozenColumnCount=1;
    }

    public WeekSweepWindow(WeekSheet sheet,WeekRow[] selected){
        this.sheet=sheet with{Rows=sheet.Rows.ToArray()};
        this.selected=selected.ToArray();
        Title=$"整周联搜 · 第 {sheet.Season} 季";
        Width=Math.Min(1080,SystemParameters.WorkArea.Width);Height=Math.Min(765,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(770,Width);MinHeight=Math.Min(580,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{path,time,browse,inspect,apply,arm,cancel,close,status,summary,detail,
            clock,confirm,consent,items,rows,routes,tabs})RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(16,10,16,10)};Content=root;
        void Put(UIElement el,Dock side=Dock.Top){DockPanel.SetDock(el,side);root.Children.Add(el);}
        Put(new TextBlock{Text=$"第 {sheet.Season} 季 · {selected.Length} 部  /  {(sheet.Intent=="stopped"?"已停止":"离线运行")} · 代次 {sheet.Generation}",
            FontSize=19,FontWeight=FontWeights.SemiBold});
        Put(new TextBlock{Text="只比对同一文件夹内的本机清单和快照，不联网、不收件、不投稿。选中行仅切换详情，确认范围始终是整批。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)});
        Put(new DockPanel{Children={browse,inspect,path}});
        expected=string.Join("　",selected.Select(x=>$"{x.Title}：{x.Subject}.json"));
        summary.ToolTip=expected;
        summary.TextWrapping=TextWrapping.NoWrap;
        summary.TextTrimming=TextTrimming.CharacterEllipsis;
        Put(summary);
        Put(new ScrollViewer{Content=status,MaxHeight=50,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Dock.Bottom);
        Put(new WrapPanel{Children={apply,arm,cancel,close}},Dock.Bottom);
        bool stopped=sheet.Intent=="stopped";
        confirm.Visibility=apply.Visibility=stopped?Visibility.Visible:Visibility.Collapsed;
        consent.Visibility=arm.Visibility=stopped?Visibility.Collapsed:Visibility.Visible;
        Put(confirm,Dock.Bottom);Put(consent,Dock.Bottom);
        var schedule=new DockPanel{Margin=new Thickness(0,3,0,3),Visibility=consent.Visibility};
        schedule.Children.Add(new TextBlock{Text="各自更新日 · 上海时间",VerticalAlignment=VerticalAlignment.Center});
        time.Margin=new Thickness(9,0,10,0);schedule.Children.Add(time);schedule.Children.Add(clock);
        Put(schedule,Dock.Bottom);

        Columns(items,("番库名称","Title",146),("更新","Day",57),("条目号","Row.Subject",85),("状态","Status",212),
            ("集数","Episodes",52),("写入源","Updates",69),("可排期","Schedules",69),("日历名称","Row.Name",140),
            ("番库 ID","Row.Show",125),("年份","Row.Year",62));
        Columns(rows,("来源","Provider",110),("状态","Status",91),("作品","Title",145),("线路","Line",96),
            ("偏移","Offset",55),("候选","Candidates",52),("集数","Episodes.Length",52),("新增","Added",52));
        foreach(var (title,field) in new[]{("写入","Write"),("登记","Schedule")})
            rows.Columns.Add(new DataGridCheckBoxColumn{Header=title,Binding=new Binding(field){Mode=BindingMode.OneWay},Width=52});
        Columns(rows,("说明","Note",186),("搜索文件","SearchFile",190),("详情文件","DetailFile",190),("作品标识","Work",218));
        Columns(routes,("本地集号","Episode",94),("优先来源","Provider",168),("上游集号","Original",96),
            ("线路","Line",168),("候补来源数","Alternatives",108));
        sourcesTab.Content=rows;routesTab.Content=routes;
        tabs.Items.Add(sourcesTab);tabs.Items.Add(routesTab);
        var body=new Grid();
        body.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star)});
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star)});
        detail.TextWrapping=TextWrapping.NoWrap;detail.TextTrimming=TextTrimming.CharacterEllipsis;
        Grid.SetRow(detail,1);Grid.SetRow(tabs,2);
        body.Children.Add(items);body.Children.Add(detail);body.Children.Add(tabs);root.Children.Add(body);

        items.SelectionChanged+=(_,_)=>ShowDetails();
        path.TextChanged+=(_,_)=>{folderRevision++;Reset();};
        time.TextChanged+=(_,_)=>{consent.IsChecked=false;Buttons();};
        confirm.Checked+=(_,_)=>Buttons();confirm.Unchecked+=(_,_)=>Buttons();
        consent.Checked+=(_,_)=>Buttons();consent.Unchecked+=(_,_)=>Buttons();
        browse.Click+=(_,_)=>{
            if(!browse.IsEnabled)return;
            var picker=new OpenFolderDialog{Title="选择整周联搜清单所在的本机文件夹",Multiselect=false,
                AddToRecent=false,DereferenceLinks=false};
            if(picker.ShowDialog(this)==true){path.Text=picker.FolderName;Reset();}
        };
        inspect.Click+=(_,_)=>Preview();
        apply.Click+=(_,_)=>Commit(false);
        arm.Click+=(_,_)=>Commit(true);
        cancel.Click+=(_,_)=>Cancel();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(pending!=null){e.Cancel=true;Cancel();}};
        Reset();
    }

    void ShowDetails(){
        var item=items.SelectedItem as WeekItem;
        var sweep=item?.Sweep;
        rows.ItemsSource=sweep?.Rows;routes.ItemsSource=sweep?.Routes;
        sourcesTab.Header=$"来源与核对文件 · {sweep?.Rows.Length??0}";
        routesTab.Header=$"逐集优先 · {sweep?.Routes.Length??0} 集";
        detail.Text=item==null?"请先预检，再选一部查看详情。":sweep==null?$"{item.Title} · {item.Status}":
            $"{item.Title} · {item.Row.Subject}.json · {(sweep.Pin==""?"按来源优先顺序":"仅固定源 "+sweep.Pin)} · 向右滚动查看文件名。";
        detail.ToolTip=detail.Text;
    }
    void Reset(){
        preview=null;
        confirm.IsChecked=consent.IsChecked=false;
        items.ItemsSource=null;tabs.SelectedIndex=0;ShowDetails();
        summary.Text="所需清单："+expected;
        status.Text="预检不会改变已有映射或观察计划。请先核对标题、来源、集号和文件。";
        Buttons();
    }
    bool ValidTime(out TimeOnly slot)=>TimeOnly.TryParseExact(time.Text,"HH:mm",CultureInfo.InvariantCulture,
        DateTimeStyles.None,out slot);
    void Buttons(){
        bool idle=pending==null;
        browse.IsEnabled=path.IsEnabled=close.IsEnabled=idle;
        inspect.IsEnabled=idle&&!string.IsNullOrWhiteSpace(path.Text);
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
        bool write=preview?.CanApply==true&&sheet.Intent=="stopped";
        bool schedule=preview?.CanArm==true&&sheet.Intent=="simulation";
        bool valid=ValidTime(out var slot);
        time.IsEnabled=idle&&schedule;
        clock.Text=!schedule?"先完成本机映射，再重新预检。":!valid?"请按 HH:mm 输入 00:00–23:59。":
            "各番按表中更新日观察；当日时段已过可能立即补查。全部停止后失效。";
        confirm.Content=write?$"已核对整批，同意写入所有标记的 {preview!.Items.Sum(x=>x.Updates)} 个来源。":"整批预检可写入后才能确认。";
        consent.Content=schedule&&valid?$"同意按各自更新日 {slot:HH:mm} 登记全部 {preview!.Items.Sum(x=>x.Schedules)} 条本机观察计划。":
            "整批预检可排期且时间有效后才能确认。";
        confirm.IsEnabled=idle&&write;
        consent.IsEnabled=idle&&schedule&&valid;
        apply.IsEnabled=confirm.IsEnabled&&confirm.IsChecked==true;
        arm.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    void Cancel(){
        if(pending==null)return;
        pending.Cancel();cancel.IsEnabled=false;status.Text="正在取消，请等待操作结果…";
    }
    async void Run<T>(string message,Func<Store,CancellationToken,T> work,Action<T> finished){
        if(pending!=null)return;
        using var scope=MediaWorkScope.Link();
        pending=scope;Reset();status.Text=message;
        try{
            var result=await Task.Run(()=>{
                scope.Token.ThrowIfCancellationRequested();
                using var db=new Store(database);
                return work(db,scope.Token);
            },scope.Token);
            // A late cancellation cannot undo a transaction that already committed.
            finished(result);
        }catch(OperationCanceledException){Reset();status.Text="操作已取消。请重新预检。";}
        catch(Exception ex){
            Reset();
            status.Text="操作未完成："+(ex is InvalidDataException or InvalidOperationException or ArgumentException
                ?ex.Message:"请检查清单、目录权限和本机资料库。")+" 请重新预检；名单变化时请返回整周追番刷新。";
        }finally{pending=null;Buttons();}
    }
    void Preview(){
        if(!inspect.IsEnabled)return;
        var folder=path.Text;int revision=folderRevision;
        Run("正在逐部核对本机清单、快照和映射…",(db,token)=>db.PreviewWeek(sheet,selected,folder,token),p=>{
            pending!.Token.ThrowIfCancellationRequested();
            if(revision!=folderRevision)return;
            preview=p;items.ItemsSource=p.Items;items.SelectedIndex=0;
            summary.Text=$"{p.Items.Length} 部 · 覆盖 {p.Items.Sum(x=>x.Episodes)} 个番集 · 待写入 {p.Items.Sum(x=>x.Updates)} 个来源 · 可登记 {p.Items.Sum(x=>x.Schedules)} 条观察";
            status.Text=p.CanApply?"预检完成。请逐部核对写入列；不更改清单外的来源。":
                p.CanArm?"预检完成。请核对每部的更新日、登记列与共同观察时刻。":
                p.Items.Any(x=>x.Sweep==null||x.Episodes==0)?"存在清单或映射问题。整批已阻止，请查看各番状态。":
                sheet.Intent=="stopped"?"整批无可写变更或存在冲突。核对各番状态；已映射的线路可在离线运行后重新预检。":
                "整批不可排期。请核对各番状态、更新日、已有计划及运行权限。";
        });
    }
    void Commit(bool schedule){
        if(preview is not {} p||!(schedule?arm:apply).IsEnabled)return;
        if(schedule){
            if(!ValidTime(out var slot))return;
            Run("正在复核并登记整批观察…",(db,token)=>db.ArmWeek(p,slot.Hour,slot.Minute,token),ids=>{
                status.Text=$"已登记 {ids.Length} 条本机观察计划，各自更新日 {slot:HH:mm}（上海时间）。返回整周追番可核对及撤销。";
            });
        }else{
            Run("正在复核并写入整批映射…",(db,token)=>db.ApplyWeek(p,token),count=>{
                status.Text=$"已写入 {count} 个来源。返回整周追番查看单季进度；离线运行后重新预检方可登记观察。";
            });
        }
    }
}
