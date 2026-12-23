using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekWindow : Window {
    readonly string database=RuntimePaths.Database;
    readonly ComboBox day=new(){Name="WeekDay",Width=104,
        ItemsSource=new[]{"全部星期","周一","周二","周三","周四","周五","周六","周日","未定"},SelectedIndex=0};
    readonly ComboBox group=new(){Name="WeekGroup",Width=104,
        ItemsSource=new[]{"全部","可关联","已关联","可联搜","已排期","待核对"},SelectedIndex=0};
    readonly TextBox query=new(){Name="WeekSearch",Width=195,MaxLength=256,ToolTip="按站名、别名、原名、中文名或 ID 筛选"};
    readonly TextBox seasonBox=new(){Name="WeekSeason",Width=54,MaxLength=4,ToolTip="同批使用相同季号，修改后请刷新"};
    readonly TextBlock summary=Note("Summary"),selection=Note("Selection"),status=Note("Status");
    readonly CheckBox consent=new(){Name="WeekConsent",Margin=new Thickness(0,6,0,6)};
    readonly Button receive=ButtonFor("Receive","整周收件…"),history=ButtonFor("IntakeHistory","收件批次…");
    readonly Button lab=ButtonFor("Lab","离线实训…");
    readonly Button health=ButtonFor("Health","观察日报…");
    readonly Button refresh=ButtonFor("Refresh","刷新"),clear=ButtonFor("Clear","清除筛选"),
        bind=ButtonFor("Bind","关联所选"),cancel=ButtonFor("Cancel","撤销所选排期"),
        subscribe=ButtonFor("Subscribe","分集订阅…"),sweep=ButtonFor("Sweep","整周联搜…"),desk=ButtonFor("Desk","按季工作台…"),close=ButtonFor("Close","关闭");
    readonly DataGrid rows=new(){Name="WeekRows",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserReorderColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionUnit=DataGridSelectionUnit.FullRow,
        SelectionMode=DataGridSelectionMode.Extended,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    WeekSheet? sheet;
    CancellationTokenSource? pending;
    bool resetting,closed;
    int filterVersion;

    static TextBlock Note(string name)=>new(){Name="Week"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    static Button ButtonFor(string key,string text)=>new(){Name="Week"+key,Content=text,Padding=new Thickness(12,5,12,5)};
    static WrapPanel Line(params FrameworkElement[] controls){
        var bar=new WrapPanel();
        foreach(var c in controls){
            c.VerticalAlignment=VerticalAlignment.Center;
            c.Margin=new Thickness(0,3,9,4);
            bar.Children.Add(c);
        }
        return bar;
    }
    public WeekWindow(int season=1){
        Title="整周追番 · 本机名单";
        Width=Math.Min(1140,SystemParameters.WorkArea.Width);Height=Math.Min(740,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(770,Width);MinHeight=Math.Min(520,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        seasonBox.Text=season.ToString(CultureInfo.InvariantCulture);
        NameScope.SetNameScope(this,new NameScope());
        foreach(var c in new FrameworkElement[]{day,group,query,seasonBox,summary,selection,status,consent,
            receive,history,lab,health,refresh,clear,bind,cancel,sweep,desk,subscribe,close,rows})RegisterName(c.Name,c);

        var root=new DockPanel{Margin=new Thickness(16)};Content=root;
        void Put(UIElement e,Dock edge=Dock.Top){DockPanel.SetDock(e,edge);root.Children.Add(e);}
        var heading=new TextBlock{Text="整周追番",FontSize=20,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
        var tools=Line(new TextBlock{Text="季号"},seasonBox,refresh,health,history,lab);
        var top=new DockPanel();DockPanel.SetDock(tools,Dock.Right);
        top.Children.Add(tools);top.Children.Add(heading);Put(top);
        Put(summary);
        Put(Line(day,group,new TextBlock{Text="名称或 ID"},query,clear));
        Put(Line(bind,sweep,receive,desk,subscribe,cancel,close),Dock.Bottom);
        Put(consent,Dock.Bottom);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=58},Dock.Bottom);
        Put(selection,Dock.Bottom);
        foreach(var (label,field,width) in new[]{
            ("更新日","Day",65),("番库名称","Title",140),("日历标题","Name",140),("条目 ID","Subject",90),
            ("年份","Year",60),("状态","Status",90),("追踪","Permission",72),("等待计划","Waiting",80),
            ("番库 ID","Show",110),("核对依据","Reason",265)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,5,5,5)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            var binding=new Binding(field){Mode=BindingMode.OneWay};
            if(field is "Year" or "Subject")binding.StringFormat="{0:0;0;—}";
            rows.Columns.Add(new DataGridTextColumn{Header=label,Binding=binding,Width=width,ElementStyle=style});
        }
        rows.FrozenColumnCount=2;
        root.Children.Add(rows);
        Loaded+=(_,_)=>Refresh();
        refresh.Click+=(_,_)=>Refresh();
        lab.Click+=(_,_)=>{
            if(!lab.IsEnabled)return;
            consent.IsChecked=false;
            new WeekLabWindow{Owner=this}.ShowDialog();
        };
        receive.Click+=(_,_)=>{
            if(!receive.IsEnabled||sheet is not {} current)return;
            consent.IsChecked=false;
            new WeekReceiveWindow(current,Pick()){Owner=this}.ShowDialog();
            if(!closed)Refresh();
        };
        history.Click+=(_,_)=>{
            consent.IsChecked=false;
            new WeekIntakeHistoryWindow{Owner=this}.ShowDialog();
            if(!closed)Refresh();
        };
        health.Click+=(_,_)=>{
            consent.IsChecked=false;
            new HealthWindow{Owner=this}.ShowDialog();
            if(!closed)Refresh();
        };
        seasonBox.TextChanged+=(_,_)=>InvalidateSheet("季号已变化，请刷新后重新选择。");
        day.SelectionChanged+=(_,_)=>Filter();
        group.SelectionChanged+=(_,_)=>Filter();
        query.TextChanged+=(_,_)=>Filter();
        clear.Click+=(_,_)=>{
            resetting=true;query.Clear();day.SelectedIndex=0;group.SelectedIndex=0;resetting=false;
            Filter();
        };
        rows.SelectionChanged+=(_,_)=>{consent.IsChecked=false;Buttons();};
        consent.Checked+=(_,_)=>Buttons();
        consent.Unchecked+=(_,_)=>Buttons();
        bind.Click+=(_,_)=>Change(false);
        cancel.Click+=(_,_)=>Change(true);
        sweep.Click+=(_,_)=>Open(true);
        subscribe.Click+=(_,_)=>Open(false,true);
        desk.Click+=(_,_)=>Open(false);
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(pending==null)return;
            e.Cancel=true;pending.Cancel();status.Text="正在结束操作，请稍后关闭。";
        };
        Closed+=(_,_)=>{closed=true;filterVersion++;};
        Buttons();
    }

    WeekRow[] Pick()=>rows.SelectedItems.Cast<WeekRow>().ToArray();
    void Buttons(){
        bool ready=pending==null&&!closed;
        lab.IsEnabled=history.IsEnabled=health.IsEnabled=refresh.IsEnabled=close.IsEnabled=seasonBox.IsEnabled=ready;
        clear.IsEnabled=query.IsEnabled=day.IsEnabled=group.IsEnabled=ready&&sheet!=null;
        rows.IsEnabled=ready&&sheet!=null&&rows.ItemsSource!=null;
        var selected=Pick();
        var count=selected.Length;
        var valid=rows.IsEnabled&&count is >0 and <=100;
        var canBind=valid&&sheet?.Intent=="stopped"&&selected.All(r=>r.CanBind);
        var canCancel=valid&&sheet?.Intent=="simulation"&&selected.All(r=>r.Bound&&r.Waiting>0);
        consent.IsEnabled=canBind||canCancel;
        consent.Content=canBind?$"我已核对 {count} 组番名、季号、年份及条目 ID，只关联名单，不改变权限。":
            canCancel?$"确认撤销所选 {count} 部本季全部 {selected.Sum(r=>r.Waiting)} 条等待计划（含单独登记），保留映射与历史。":
            "选择可关联的候选或已排期的番剧后，在这里确认。";
        bind.IsEnabled=canBind&&consent.IsChecked==true;
        cancel.IsEnabled=canCancel&&consent.IsChecked==true;
        sweep.IsEnabled=valid&&count<=16&&selected.All(r=>r.CanSearch);
        receive.IsEnabled=sweep.IsEnabled;
        subscribe.IsEnabled=desk.IsEnabled=valid&&count==1&&selected[0].Show!="";
        selection.Text=sheet==null?"":$"显示 {rows.Items.Count} / {sheet.Rows.Length} 行 · 已选 {count} 行"+
            (count>100?" · 关联与撤销每次最多 100 部":count>16?" · 联搜每次最多 16 部":
            count==1?" · "+selected[0].Reason:"");
    }

    void InvalidateSheet(string message){
        filterVersion++;sheet=null;summary.Text="";status.Text=message;
        rows.UnselectAll();rows.ItemsSource=null;consent.IsChecked=false;Buttons();
    }
    async void Filter(string? message=null){
        if(resetting||sheet is not {} current)return;
        int version=++filterVersion;
        consent.IsChecked=false;rows.UnselectAll();rows.ItemsSource=null;Buttons();
        int weekday=day.SelectedIndex;
        var text=query.Text.Trim();
        var kind=group.SelectedItem as string??"全部";
        if(weekday<0)return;
        try{
            WeekRow[] visible;
            if(text!=""&&current.Rows.Length>1000){
                status.Text="正在筛选名单…";
                await Task.Delay(150);
                if(version!=filterVersion)return;
                visible=await Task.Run(()=>current.Filter(weekday,text,kind));
                if(version!=filterVersion)return;
            }else visible=current.Filter(weekday,text,kind);
            rows.ItemsSource=visible;
            status.Text=message??(visible.Length==0?"没有匹配项。请清除筛选，或回到 Bangumi 名单导入本机日历。":
                "按 Ctrl 或 Shift 多选。停机时可关联；已关联且开启追踪的番剧可联搜。仅观察本机快照，不下载或投稿。");
            Buttons();
        }catch(Exception){if(version==filterVersion)InvalidateSheet("筛选失败，请刷新周表。");}
    }

    void Change(bool revoke){
        if(sheet is not {} current||!(revoke?cancel:bind).IsEnabled||consent.IsChecked!=true)return;
        var chosen=Pick();
        Refresh((db,token)=>revoke
            ?$"已撤销 {db.CancelWeek(current,chosen,token)} 条等待计划，映射和历史已保留。"
            :$"已关联 {db.BindWeek(current,chosen,token)} 部番剧。追踪、下载与投稿权限未改变。");
    }
    void Open(bool multiple,bool subscriptions=false){
        if(sheet is not {} current||!(multiple?sweep:desk).IsEnabled)return;
        var chosen=Pick();
        InvalidateSheet("");
        try{
            Window dialog=multiple?new WeekSweepWindow(current,chosen):subscriptions?new EpisodeSubscriptionWindow(chosen.Single().Show,current.Season):new SeasonDeskWindow(chosen.Single().Show,current.Season);
            dialog.Owner=this;dialog.ShowDialog();
            if(!closed)Refresh();
        }catch(Exception){InvalidateSheet("无法打开窗口，请刷新后再试。");}
    }
    async void Refresh(Func<Store,CancellationToken,string>? change=null){
        if(pending!=null||closed)return;
        if(!int.TryParse(seasonBox.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int season)||
            season is <1 or >9999||change!=null&&sheet?.Season!=season){
            InvalidateSheet("请填写 1–9999 的整数季号并刷新。");return;
        }
        using var work=new CancellationTokenSource();
        pending=work;
        InvalidateSheet(change==null?"正在核对本机番库与更新表…":"正在重验所选条目与当前权限…");
        string? message=null;
        try{
            var data=await Task.Run(()=>{
                using var db=new Store(database);
                message=change?.Invoke(db,work.Token);
                return db.ReadWeek(season,work.Token);
            },work.Token);
            sheet=data;
            summary.Text=$"第 {data.Season} 季 · {(data.Intent=="simulation"?"离线运行":"已停止")}　"+
                $"已关联 {data.Rows.Count(x=>x.Bound)} 部　可联搜 {data.Rows.Count(x=>x.CanSearch)} 部　"+
                $"已排期 {data.Rows.Count(x=>x.Bound&&x.Waiting>0)} 部";
            Filter(message);
        }catch(Exception ex){
            var why=ex switch{
                OperationCanceledException=>"已取消。",
                InvalidOperationException or System.IO.InvalidDataException=>ex.Message,
                _=>"请检查本机资料库与文件权限。"
            };
            InvalidateSheet((message??"")+why+" 请刷新周表重新核对。");
        }finally{pending=null;Buttons();}
    }
}
