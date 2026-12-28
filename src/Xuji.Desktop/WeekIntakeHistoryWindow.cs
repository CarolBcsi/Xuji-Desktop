using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekIntakeHistoryWindow:Window {
    const string Prefix="WeekIntakeHistory";
    readonly string database=RuntimePaths.Database;
    readonly DataGrid batches=Table("Batches",
        ("批次","Id",76),("登记时间","Time",165),("番数","Shows",65),("总集数","Items.Length",72),
        ("可撤销","Pending",75),("已交接","Handed",75),("模拟投稿授权集数","Bound",135),("运行代次","Generation",90));
    WorkNames names=WorkNames.Empty;
    readonly DataGrid parts=Table("Parts",
        ("番名","Show",185),("季","Season",50),("集","Episode",55),("收件状态","Status",90),
        ("登记动作","Action",150),("来源","Provider",125),("投递文件名","FileName",210),
        ("说明","Note",235),("番库 ID","Show",125),("收件号","Id",74),("交接号","IntakeId",74));
    readonly Button proof=ButtonFor("Proof","核验所选集…"),refresh=ButtonFor("Refresh","刷新"),cancel=ButtonFor("Cancel","撤销本批未交接收件"),
        close=ButtonFor("Close","关闭");
    readonly CheckBox consent=new(){Name=Prefix+"Consent",Margin=new Thickness(0,6,0,6)};
    readonly TextBlock summary=Note("Summary"),detail=Note("Detail"),status=Note("Status");
    bool busy;

    static Button ButtonFor(string key,string text)=>new(){Name=Prefix+key,Content=text,Padding=new Thickness(12,5,12,5)};
    static TextBlock Note(string key)=>new(){Name=Prefix+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    static DataGrid Table(string key,params (string Header,string Field,int Width)[] fields){
        var table=new DataGrid{Name=Prefix+key,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
            CanUserReorderColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
            SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,
            GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,IsSynchronizedWithCurrentItem=false};
        foreach(var field in fields){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
            table.Columns.Add(new DataGridTextColumn{Header=field.Header,Width=field.Width,ElementStyle=style,
                Binding=new Binding(field.Field){Mode=BindingMode.OneWay}});
        }
        table.FrozenColumnCount=key=="Parts"?3:1;
        return table;
    }

    public WeekIntakeHistoryWindow(){
        ((DataGridTextColumn)parts.Columns[0]).Binding=new Binding(nameof(WeekIntakePart.Show)){
            Mode=BindingMode.OneWay,Converter=new SourceUi.Display<string>(id=>names.ForShow(id))};
        Title="整周收件记录 · 本机批次";
        Width=Math.Min(1120,SystemParameters.WorkArea.Width);Height=Math.Min(725,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(750,Width);MinHeight=Math.Min(520,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{batches,parts,refresh,proof,cancel,close,consent,summary,detail,status})
            RegisterName(e.Name,e);

        var root=new DockPanel{Margin=new Thickness(16,12,16,12)};Content=root;
        void Put(UIElement item,Dock dock){DockPanel.SetDock(item,dock);root.Children.Add(item);}
        var top=new DockPanel();
        DockPanel.SetDock(refresh,Dock.Right);top.Children.Add(refresh);
        top.Children.Add(new TextBlock{Text="整周收件记录",FontSize=20,FontWeight=FontWeights.SemiBold});
        Put(top,Dock.Top);Put(summary,Dock.Top);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal};
        close.Margin=new Thickness(10,0,0,0);proof.Margin=new Thickness(0,0,10,0);buttons.Children.Add(proof);buttons.Children.Add(cancel);buttons.Children.Add(close);
        Put(buttons,Dock.Bottom);Put(consent,Dock.Bottom);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=54},Dock.Bottom);
        var body=new Grid();
        body.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star)});
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star)});
        Grid.SetRow(detail,1);Grid.SetRow(parts,2);
        body.Children.Add(batches);body.Children.Add(detail);body.Children.Add(parts);root.Children.Add(body);

        parts.SelectionChanged+=(_,_)=>Controls();
        proof.Click+=async (_,_)=>{
            if(!proof.IsEnabled||parts.SelectedItem is not WeekIntakePart row)return;
            consent.IsChecked=false;
            new DeliveryProofWindow(row.Show,row.Season,[row.Episode]){Owner=this}.ShowDialog();
            await Reload();
        };
        batches.SelectionChanged+=(_,_)=>ShowBatch();
        consent.Checked+=(_,_)=>Controls();
        consent.Unchecked+=(_,_)=>Controls();
        refresh.Click+=async (_,_)=>await Reload();
        cancel.Click+=async (_,_)=>{
            if(cancel.IsEnabled&&consent.IsChecked==true&&batches.SelectedItem is WeekIntakeBatch batch)
                await Reload(batch);
        };
        Loaded+=async (_,_)=>await Reload();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="正在核对收件记录，请稍后关闭。";}};
        ShowBatch();
    }

    void Controls(){
        refresh.IsEnabled=close.IsEnabled=!busy;
        batches.IsEnabled=!busy&&batches.ItemsSource!=null;
        parts.IsEnabled=!busy&&parts.ItemsSource!=null;
        proof.IsEnabled=parts.IsEnabled&&parts.SelectedItem is WeekIntakePart {Status:"已交接",IntakeId:>0};
        consent.IsEnabled=!busy&&batches.SelectedItem is WeekIntakeBatch {Pending:>0};
        cancel.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    void ShowBatch(){
        consent.IsChecked=false;
        var batch=batches.SelectedItem as WeekIntakeBatch;
        parts.ItemsSource=batch?.Items;
        detail.Text=batch==null?"选择上方批次查看各集交接记录。":
            $"批次 #{batch.Id} · {batch.Shows} 部 / {batch.Items.Length} 集 · 已交接 {batch.Handed} 集 · 剩余可撤销 {batch.Pending} 集";
        consent.Content=batch is {Pending:>0}
            ?$"已核对批次 #{batch.Id}，确认撤销该批全部 {batch.Pending} 条等待和复检记录，不限于下表选中行。"
            :batch==null?"选中有等待或复检记录的批次后方可撤销。":"此批没有可撤销的等待或复检记录。";
        Controls();
    }
    async Task Reload(WeekIntakeBatch? revoke=null){
        if(busy)return;
        busy=true;batches.UnselectAll();batches.ItemsSource=null;ShowBatch();
        summary.Text="";
        status.Text=revoke==null?"正在读取整周收件记录…":"正在重新核对所选批次…";
        string outcome="";
        try{
            if(revoke!=null){
                try{
                    int count=await Task.Run(()=>{using var db=new Store(database);return db.CancelWeekIntake(revoke);});
                    outcome=$"已撤销批次 #{revoke.Id} 的 {count} 条未交接收件。";
                }catch(InvalidOperationException){
                    outcome="批次或运行状态已变化，未撤销。请核对最新记录后重新选择。";
                }catch(Exception){
                    outcome="无法确认撤销结果，请先核对当前收件记录。";
                }
            }
            var (list,labels)=await Task.Run(()=>{
                using var db=new Store(database);
                return (db.WeekIntakeHistory(),WorkNames.Read(db));
            });
            names=labels;
            batches.ItemsSource=list;
            summary.Text=$"共 {list.Length} 批 · 可撤销 {list.Sum(x=>x.Pending)} 集 · 已交接 {list.Sum(x=>x.Handed)} 集";
            status.Text=outcome+(list.Length==0?"暂无整周收件批次。":
                "撤销只停止该批等待和复检，不改变已交接任务或原文件。模拟投稿授权不代表已投稿。");
        }catch(Exception){
            batches.ItemsSource=null;
            status.Text=outcome+"无法读取本机收件记录，请检查资料库后刷新。";
        }finally{busy=false;ShowBatch();}
    }
}
