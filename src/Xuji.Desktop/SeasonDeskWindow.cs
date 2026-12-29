using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class SeasonDeskWindow:Window {
    readonly string show,database=RuntimePaths.Database;
    readonly int season;
    readonly TextBlock heading=Note("Heading"),summary=Note("Summary"),status=Note("Status"),
        selection=Note("Selection"),count=Note("Count");
    readonly ComboBox filter=new(){Name="DeskFilter",Width=112,ItemsSource=new[]{
        "全部","可投递","可镜像","处理中","待核对","本机副本","成片记录","缺口","新增","订阅范围","未订阅"},SelectedIndex=0};
    readonly TextBox episode=new(){Name="DeskEpisode",Width=76,Padding=new Thickness(4,2,4,2),ToolTip="输入单集集号，留空查看全部"};
    readonly CheckBox consent=new(){Name="DeskConsent",Content="已获准核验并预览所选本机测试副本或成片"};
    readonly Button edition=Btn("Edition","字幕与版本…"),proof=Btn("Proof","交付核验…"),refresh=Btn("Refresh","刷新进度"),subscribe=Btn("Subscribe","分集订阅…"),routesButton=Btn("Routes","逐集选源…"),sweep=Btn("Sweep","本机联搜…"),export=Btn("Export","导出全季摘要…"),
        clear=Btn("Clear","清除筛选"),inbox=Btn("Inbox","投递所选…"),mirror=Btn("Mirror","批量镜像…"),
        preview=Btn("Preview","预览副本"),output=Btn("Output","预览成片"),cancel=Btn("Cancel","取消核验"),close=Btn("Close","关闭");
    readonly DataGrid rows=Table("Rows",("集","Episode",58),("下一步","Next",216),("缺集依据","Gap",88),
        ("订阅","SubscriptionLabel",72),("当前优先源","Provider",120),("接收入口","Receipt",110),("接收","Intake",114),("拼接","Render",110),
        ("本机模拟投稿","Submission",155),("档案","Archive",145),("合集","Membership",130),("位置","Position",105),
        ("接收来源","Origin",130),("线路 · 原集号","Line",145),("可选数","Options",65),("等待","Wait",138),
        ("失败","Failures",55),("下次重试","Retry",135));
    readonly DataGrid journal=Table("Journal",("本机记录","Stage",130),("状态","State",170),("核对详情","Detail",460));
    DeskReport? report;
    CancellationTokenSource? pending;
    int journalVersion;
    bool closed;

    static TextBlock Note(string name)=>new(){Name="Desk"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    static Button Btn(string key,string label)=>new(){Name="Desk"+key,Content=label,Padding=new Thickness(10,5,10,5)};
    static DataGrid Table(string name,params (string Header,string Field,int Width)[] fields){
        var grid=new DataGrid{Name="Desk"+name,IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
            CanUserReorderColumns=false,CanUserSortColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
            SelectionMode=name=="Rows"?DataGridSelectionMode.Extended:DataGridSelectionMode.Single,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,4,5,4)));
        style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        foreach(var (header,field,width) in fields)
            grid.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(field){Mode=BindingMode.OneWay},
                Width=field=="Detail"?new DataGridLength(1,DataGridLengthUnitType.Star):width,ElementStyle=style});
        grid.FrozenColumnCount=1;
        return grid;
    }
    static WrapPanel Line(params FrameworkElement[] elements){
        var line=new WrapPanel();
        foreach(var e in elements){
            e.VerticalAlignment=VerticalAlignment.Center;e.Margin=new Thickness(0,3,8,3);line.Children.Add(e);
        }
        return line;
    }
    public SeasonDeskWindow(string show,int season){
        this.show=show;this.season=season;
        Title=$"按季工作台 · {show} 第 {season} 季";
        Width=Math.Min(1150,SystemParameters.WorkArea.Width);Height=Math.Min(795,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(790,Width);MinHeight=Math.Min(570,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{heading,summary,status,selection,count,filter,episode,consent,
                refresh,sweep,routesButton,subscribe,edition,proof,export,clear,inbox,mirror,preview,output,cancel,close,rows,journal})
            RegisterName(e.Name,e);
        var panel=new DockPanel{Margin=new Thickness(15,10,15,10)};Content=panel;
        void Put(UIElement item,Dock edge=Dock.Top){DockPanel.SetDock(item,edge);panel.Children.Add(item);}
        heading.FontSize=18;heading.FontWeight=FontWeights.SemiBold;heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.TextWrapping=TextWrapping.NoWrap;
        var top=new DockPanel();
        var buttons=Line(refresh,sweep,routesButton,export);DockPanel.SetDock(buttons,Dock.Right);
        top.Children.Add(buttons);top.Children.Add(heading);Put(top);
        Put(new ScrollViewer{Content=summary,MaxHeight=65,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Put(Line(new TextBlock{Text="显示"},filter,new TextBlock{Text="集号"},episode,clear,subscribe,edition,count));
        Put(Line(inbox,mirror,preview,output,proof,cancel,close),Dock.Bottom);
        Put(Line(consent,new TextBlock{Text="仅离线演练 · 模拟回读不代表实际公开"}),Dock.Bottom);
        Put(new ScrollViewer{Content=status,MaxHeight=52,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Dock.Bottom);
        var body=new Grid();
        body.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star)});
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star)});
        Grid.SetRow(selection,1);Grid.SetRow(journal,2);
        body.Children.Add(rows);body.Children.Add(selection);body.Children.Add(journal);panel.Children.Add(body);
        filter.SelectionChanged+=(_,_)=>FilterRows();
        episode.TextChanged+=(_,_)=>FilterRows();
        clear.Click+=(_,_)=>{episode.Clear();filter.SelectedIndex=0;FilterRows();};
        rows.SelectionChanged+=(_,_)=>SelectionChanged();
        consent.Checked+=(_,_)=>Buttons();consent.Unchecked+=(_,_)=>Buttons();
        refresh.Click+=(_,_)=>Run(RefreshDesk);
        proof.ToolTip="选择同季 1–50 集，核对接收副本、成片、分块和模拟平台回执";
        proof.Click+=(_,_)=>{
            if(!proof.IsEnabled)return;
            var selected=rows.SelectedItems.Cast<DeskRow>().Select(x=>x.Episode).Order().ToArray();
            Run(token=>ShowAndRefresh(new DeliveryProofWindow(show,season,selected),token));
        };
        edition.Click+=(_,_)=>Run(token=>ShowAndRefresh(new EditionWindow(show,season),token));
        subscribe.Click+=(_,_)=>Run(token=>ShowAndRefresh(new EpisodeSubscriptionWindow(show,season),token));
        routesButton.Click+=(_,_)=>Run(token=>ShowAndRefresh(new RouteReviewWindow(show,season,Single?.Episode),token));
        sweep.Click+=(_,_)=>Run(token=>ShowAndRefresh(new SweepWindow(show,season),token));
        inbox.Click+=(_,_)=>OpenBatch(false);mirror.Click+=(_,_)=>OpenBatch(true);
        preview.Click+=(_,_)=>Play(false);output.Click+=(_,_)=>Play(true);
        export.Click+=(_,_)=>Export();
        cancel.Click+=(_,_)=>{pending?.Cancel();cancel.IsEnabled=false;};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(pending!=null){e.Cancel=true;pending.Cancel();status.Text="正在结束操作，请稍后关闭。";}};
        Closed+=(_,_)=>{closed=true;journalVersion++;};
        Loaded+=(_,_)=>Run(RefreshDesk);
        cancel.IsEnabled=false;Buttons();
    }
    DeskRow? Single=>rows.SelectedItems.Count==1?rows.SelectedItem as DeskRow:null;
    void Buttons(){
        bool ready=pending==null;
        edition.IsEnabled=refresh.IsEnabled=sweep.IsEnabled=subscribe.IsEnabled=routesButton.IsEnabled=close.IsEnabled=ready;
        filter.IsEnabled=episode.IsEnabled=clear.IsEnabled=rows.IsEnabled=export.IsEnabled=ready&&report!=null;
        bool batch=rows.IsEnabled&&rows.SelectedItems.Count is >=1 and <=200;
        proof.IsEnabled=batch&&rows.SelectedItems.Count<=50;
        inbox.IsEnabled=batch&&rows.SelectedItems.Cast<DeskRow>().All(x=>x.CanReceive);
        mirror.IsEnabled=batch&&rows.SelectedItems.Cast<DeskRow>().All(x=>x.CanMirror);
        var item=Single;
        consent.IsEnabled=rows.IsEnabled&&item is {IntakeId:>0,Received:true};
        preview.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        output.IsEnabled=preview.IsEnabled&&item!.Completed;
    }
    async void Run(Func<CancellationToken,Task> operation,bool hashing=false){
        if(pending!=null||closed)return;
        using var work=new CancellationTokenSource();
        pending=work;cancel.IsEnabled=hashing;Buttons();
        try{await operation(work.Token);}
        catch(OperationCanceledException){status.Text="本次操作已取消。";}
        catch(Exception ex){
            status.Text="未完成："+(ex is InvalidOperationException or InvalidDataException or ArgumentException
                ?ex.Message:"请检查本机资料库、样片及文件权限。")+" 请刷新核对。";
        }finally{
            pending=null;cancel.IsEnabled=false;consent.IsChecked=false;Buttons();
        }
    }
    async Task RefreshDesk(CancellationToken token){
        report=null;rows.ItemsSource=null;summary.Text=count.Text="";
        heading.Text=$"第 {season} 季";status.Text="正在核对本机来源、缺集及任务记录…";
        SelectionChanged();
        var data=await Task.Run(()=>{using var db=new Store(database);return db.ReadDesk(show,season);},token);
        token.ThrowIfCancellationRequested();
        report=data;
        heading.Text=$"{data.Title} · 第 {season} 季";heading.ToolTip=heading.Text;
        summary.Text=$"{(data.Intent=="simulation"?"离线运行":"已停止")} · 代次 {data.Generation} · {data.Status}\n"+
            string.Join("　",data.Metrics.Select(m=>m.Name+" "+m.Count+(m.Highest>0?$"（最高 {m.Highest}）":"")));
        FilterRows();
    }
    void FilterRows(){
        rows.UnselectAll();
        if(report==null)return;
        int? n=null;
        if(episode.Text.Trim() is {Length:>0} s){
            if(!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out var value)||value is <1 or >99999){
                rows.ItemsSource=null;count.Text="";status.Text="集号应为 1 至 99999 的整数，留空显示全部。";return;
            }
            n=value;
        }
        var list=report.Filter(filter.SelectedItem as string??"全部",n);
        rows.ItemsSource=list;count.Text=$"显示 {list.Length} / {report.Rows.Length} 集";
        status.Text=list.Length==0?"尚无匹配集。可清除筛选，或打开本机联搜核对来源。":
            "选一集查看记录；按 Ctrl 或 Shift 可多选。接收须有独立可信缺集依据，进入操作后另行确认。";
    }
    async void SelectionChanged(){
        int version=++journalVersion;
        consent.IsChecked=false;journal.ItemsSource=null;Buttons();
        if(Single is not {} item){
            selection.Text=rows.SelectedItems.Count==0?"选一集查看本机记录":
                $"已选 {rows.SelectedItems.Count} 集 · 整批须满足相同接收条件，最多 200 集。";
            return;
        }
        selection.Text=$"第 {item.Episode} 集 · 正在核对记录…";
        try{
            await Task.Delay(80);
            if(version!=journalVersion)return;
            var events=await Task.Run(()=>{using var db=new Store(database);return db.DeskJournal(show,season,item.Episode);});
            if(version!=journalVersion)return;
            journal.ItemsSource=events;
            selection.Text=$"第 {item.Episode} 集 · 本机记录 {events.Length} 条 · {item.Next}";
        }catch(Exception){if(version==journalVersion)selection.Text="无法读取本集记录，请刷新后重试。";}
    }
    async Task ShowAndRefresh(Window dialog,CancellationToken token){
        token.ThrowIfCancellationRequested();
        dialog.Owner=this;dialog.ShowDialog();
        await RefreshDesk(token);
    }
    void OpenBatch(bool useMirror){
        if(report is not {} current||!(useMirror?mirror:inbox).IsEnabled)return;
        var numbers=rows.SelectedItems.Cast<DeskRow>().Select(x=>x.Episode).Order().ToArray();
        Run(async token=>{
            status.Text="正在核对选集与来源…";
            var routes=await Task.Run(()=>{using var db=new Store(database);return db.DeskSelection(current,numbers,useMirror);},token);
            await ShowAndRefresh(useMirror?new MirrorBatchWindow(show,season,numbers):new RouteInboxWindow(routes),token);
        });
    }
    void Play(bool rendered){
        if(!(rendered?output:preview).IsEnabled||Single is not {} item)return;
        Run(async token=>{
            status.Text=$"正在核对第 {item.Episode} 集本机文件的内容指纹…";
            using(var clip=await Task.Run(async ()=>{
                using var db=new Store(database);
                return await db.VerifyDeskClip(show,season,item.Episode,item.IntakeId,rendered,token);
            },token)){
                token.ThrowIfCancellationRequested();
                if(consent.IsChecked!=true||Single!=item)throw new OperationCanceledException();
                cancel.IsEnabled=false;
                new LocalPreviewWindow(clip.File){Owner=this}.ShowDialog();
            }
            await RefreshDesk(token);
        },true);
    }
    void Export(){
        if(report is not {} current||!export.IsEnabled)return;
        Run(async token=>{
            var picker=new SaveFileDialog{Title="导出全季离线摘要（新文件，不覆盖）",Filter="JSON 文件|*.json",
                FileName=$"按季摘要-S{season}-{DateTime.Now:yyyyMMdd-HHmmss}.json",AddToRecent=false,DereferenceLinks=false};
            if(picker.ShowDialog(this)!=true)return;
            var file=picker.FileName;
            status.Text="正在核对并导出全季摘要…";
            await Task.Run(()=>{using var db=new Store(database);db.ExportDesk(current,file);},token);
            status.Text="已导出全季离线摘要（不受当前筛选影响）。";
        });
    }
}

