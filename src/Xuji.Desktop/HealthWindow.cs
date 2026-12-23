using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class HealthWindow : Window {
    readonly string database=RuntimePaths.Database;
    readonly ComboBox group=new(){Name="HealthGroup",Width=104,
        ItemsSource=new[]{"全部","正常更新","无新增","未检查","待复核","已修复"},SelectedIndex=0};
    readonly TextBox search=new(){Name="HealthSearch",Width=220,MaxLength=256,Padding=new Thickness(5,3,5,3),
        ToolTip="输入番名、番库 ID、来源名称、来源 ID 或线路筛选"};
    readonly Button refresh=ButtonFor("Refresh","刷新"),clear=ButtonFor("Clear","清除筛选"),
        repair=ButtonFor("Repair","核对与修复…"),export=ButtonFor("Export","导出筛选结果…"),close=ButtonFor("Close","关闭");
    readonly TextBlock summary=Note("Summary"),detail=Note("Detail"),status=Note("Status");
    readonly DataGrid rows=new(){Name="HealthRows",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserReorderColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,SelectionUnit=DataGridSelectionUnit.FullRow,
        SelectionMode=DataGridSelectionMode.Single,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    ShelfReport? report;
    int filterVersion;
    bool busy,closed,resetting;

    static Button ButtonFor(string name,string caption)=>new(){Name="Health"+name,Content=caption,Padding=new Thickness(12,5,12,5)};
    static TextBlock Note(string name)=>new(){Name="Health"+name,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)};
    static WrapPanel Line(params FrameworkElement[] fields){
        var bar=new WrapPanel();
        foreach(var field in fields){
            field.Margin=new Thickness(0,4,10,4);
            field.VerticalAlignment=VerticalAlignment.Center;
            bar.Children.Add(field);
        }
        return bar;
    }
    public HealthWindow(){
        Title="观察日报 · 本机追踪计划";
        Width=Math.Min(1160,SystemParameters.WorkArea.Width);Height=Math.Min(705,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(750,Width);MinHeight=Math.Min(510,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var element in new FrameworkElement[]{group,search,refresh,clear,repair,export,close,summary,detail,status,rows})
            RegisterName(element.Name,element);

        var root=new DockPanel{Margin=new Thickness(16,12,16,12)};Content=root;
        void Put(UIElement element,Dock edge=Dock.Top){DockPanel.SetDock(element,edge);root.Children.Add(element);}
        Put(Line(new TextBlock{Text="观察日报",FontSize=20,FontWeight=FontWeights.SemiBold},refresh,
            new TextBlock{Text="只读取本机记录 · 时间按上海显示"}));
        Put(summary);
        Put(Line(new TextBlock{Text="观察结果"},group,new TextBlock{Text="关键词"},search,clear));
        Put(Line(repair,export,close),Dock.Bottom);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=50},Dock.Bottom);
        Put(new ScrollViewer{Content=detail,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=105},Dock.Bottom);
        foreach(var (caption,field,width) in new[]{
            ("番剧与季","Label",162),("观察结果","Result",92),("来源","Provider",115),
            ("当前集数","Current",82),("上次可信集数","Previous",104),("上次可信时间","TrustedText",148),
            ("本次新增集号","Delta",118),("检查时间","LastText",148),("线路","Line",102),
            ("计划状态","State",88),("下次观察","NextText",148),("计划号","Id",72)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            rows.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=style,
                Binding=new Binding(field){Mode=BindingMode.OneWay}});
        }
        rows.FrozenColumnCount=2;
        root.Children.Add(rows);
        export.ToolTip="仅导出筛选后的记录，CSV 不包含番名、来源名称、线路名称或本机路径。";
        repair.ToolTip="全部停止后，选择一条可核对的失败记录，重新预检原计划快照。";

        Loaded+=async (_,_)=>await Refresh();
        refresh.Click+=async (_,_)=>await Refresh();
        group.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        clear.Click+=(_,_)=>{resetting=true;search.Clear();group.SelectedIndex=0;resetting=false;Filter();};
        rows.SelectionChanged+=(_,_)=>Controls();
        repair.Click+=async (_,_)=>await Repair();
        export.Click+=async (_,_)=>await Export();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="正在核对本机记录，请稍后关闭。";}};
        Closed+=(_,_)=>{closed=true;filterVersion++;};
        Controls();
    }

    void Controls(){
        refresh.IsEnabled=close.IsEnabled=!busy;
        clear.IsEnabled=group.IsEnabled=search.IsEnabled=!busy&&report!=null;
        rows.IsEnabled=!busy&&rows.ItemsSource!=null;
        export.IsEnabled=rows.IsEnabled&&rows.Items.Count>0;
        var chosen=rows.SelectedItem as ShelfHealth;
        repair.IsEnabled=rows.IsEnabled&&report?.Intent=="stopped"&&chosen is {Result:"待复核",CanRepair:true};
        if(chosen==null){
            detail.Text=rows.Items.Count>0?"选择一行查看可信集号、检查说明和处理建议。":"";
            return;
        }
        var episodes=chosen.Episodes;
        string trusted=episodes.Length==0?"—":string.Join("、",episodes.Take(60))+
            (episodes.Length>60?$" …（共 {episodes.Length} 集）":"");
        detail.Text=$"#{chosen.Id} · {chosen.Label}（{chosen.Show}） · {chosen.Provider} / {chosen.Line} · {chosen.State}\n"+
            $"当前：{chosen.Current} · 上次可信：{chosen.Previous}（{chosen.TrustedText}） · 集号：{trusted}\n{chosen.Note}\n建议：{chosen.Advice}"+
            (chosen.Result=="待复核"&&report?.Intent!="stopped"?"　请先全部停止，再刷新日报核对。":"");
    }

    async void Filter(){
        if(resetting||busy||closed||report is not {} snapshot)return;
        int version=++filterVersion;
        string result=group.SelectedItem as string??"全部";
        string text=search.Text.Trim();
        rows.UnselectAll();rows.ItemsSource=null;summary.Text="";
        Controls();
        try{
            ShelfHealth[] visible;
            if(text!=""&&snapshot.Rows.Length>1000){
                status.Text="正在筛选观察记录…";
                await Task.Delay(150);
                if(version!=filterVersion)return;
                visible=await Task.Run(()=>snapshot.Filter(result,text));
                if(version!=filterVersion)return;
            }else visible=snapshot.Filter(result,text);
            rows.ItemsSource=visible;
            int Count(string label)=>visible.Count(x=>x.Result==label);
            summary.Text=$"{(snapshot.Intent=="stopped"?"已停止":"离线运行")} · 显示 {visible.Length} / {snapshot.Rows.Length} 条　"+
                $"正常更新 {Count("正常更新")}　无新增 {Count("无新增")}　未检查 {Count("未检查")}　待复核 {Count("待复核")}　已修复 {Count("已修复")}";
            status.Text=snapshot.Rows.Length==0?"暂无记录。请在按集追踪或整周联搜中登记本机观察计划。":
                visible.Length==0?"没有匹配的记录，请清除筛选。":"当前未知不等于没有更新。历史集号仅供核对，不作为收件依据。";
            Controls();
        }catch(Exception){
            if(version!=filterVersion)return;
            rows.ItemsSource=null;status.Text="无法筛选，请清除关键词或刷新日报。";Controls();
        }
    }

    async Task Refresh(){
        if(busy||closed)return;
        busy=true;filterVersion++;report=null;summary.Text="";status.Text="正在读取本机观察记录…";
        rows.UnselectAll();rows.ItemsSource=null;Controls();
        try{
            report=await Task.Run(()=>{using var db=new Store(database);return db.ReadHealth();});
        }catch(Exception){status.Text="读取失败，请检查本机资料库后刷新。";}
        finally{busy=false;Controls();}
        Filter();
    }

    async Task Repair(){
        if(!repair.IsEnabled||rows.SelectedItem is not ShelfHealth selected||report is not {} snapshot)return;
        busy=true;Controls();status.Text="正在重新核对停机状态与计划…";
        try{
            var current=await Task.Run(()=>{using var db=new Store(database);return db.ReadHealth();});
            var row=current.Rows.SingleOrDefault(x=>x.Id==selected.Id);
            if(current.Intent!="stopped"||current.Generation!=snapshot.Generation||row is not {CanRepair:true,Result:"待复核"}||
                row.Show!=selected.Show||row.Season!=selected.Season||row.Source!=selected.Source||row.Line!=selected.Line||
                row.Checked!=selected.Checked||row.Trusted!=selected.Trusted||!row.Episodes.SequenceEqual(selected.Episodes)){
                report=null;summary.Text="";rows.ItemsSource=null;
                status.Text="计划或队列已变化，请刷新后重新选择。";
                return;
            }
            new HealthRepairWindow(row){Owner=this}.ShowDialog();
        }catch(Exception){
            report=null;summary.Text="";rows.ItemsSource=null;
            status.Text="无法打开修复窗口，请刷新后重新核对。";
            return;
        }finally{busy=false;Controls();}
        await Refresh();
    }

    async Task Export(){
        if(!export.IsEnabled)return;
        var visible=rows.Items.Cast<ShelfHealth>().ToArray();
        busy=true;Controls();
        try{
            var picker=new SaveFileDialog{Title=$"导出当前筛选的 {visible.Length} 条本机记录（新文件，不覆盖）",
                Filter="CSV 文件|*.csv",DefaultExt=".csv",FileName=$"观察日报-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
                AddToRecent=false,DereferenceLinks=false,OverwritePrompt=false};
            if(picker.ShowDialog(this)!=true){status.Text="已取消导出。";return;}
            string file=picker.FileName;
            status.Text="正在导出本机观察记录…";
            await Task.Run(()=>Store.ExportHealth(file,visible));
            status.Text=$"已导出当前筛选的 {visible.Length} 条记录。";
        }catch(Exception){status.Text="未能导出，请在可写的独立本机目录中使用新的 CSV 文件名。";}
        finally{busy=false;Controls();}
    }
}
