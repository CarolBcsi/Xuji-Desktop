using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekReceiveWindow:Window {
    readonly string database=RuntimePaths.Database;
    readonly WeekSheet sheet;
    readonly WeekRow[] chosen;
    readonly ComboBox filter=new(){Name="WeekReceiveFilter",ItemsSource=new[]{"全部","可投递","待核对","不可投递"},
        SelectedIndex=0,Width=110};
    readonly TextBox query=new(){Name="WeekReceiveSearch",MaxLength=256,Width=180,ToolTip="按名称、ID、来源、线路、集号或文件名查找",Padding=new Thickness(5,3,5,3)};
    readonly Button refresh=ButtonFor("Refresh","刷新资格"),clear=ButtonFor("Clear","清除筛选"),
        select=ButtonFor("Select","选当前可投递"),unselect=ButtonFor("Unselect","取消选择"),
        enroll=ButtonFor("Enroll","核对所选并登记…"),export=ButtonFor("Export","导出所选清单…"),
        desk=ButtonFor("Desk","按季工作台…"),close=ButtonFor("Close","关闭");
    readonly TextBlock summary=Note("Summary"),selection=Note("Selection"),status=Note("Status");
    readonly DataGrid rows=new(){Name="WeekReceiveRows",IsReadOnly=true,CanUserAddRows=false,
        CanUserReorderColumns=false,AutoGenerateColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
        SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Extended,
        GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    WeekReceiving? board;
    CancellationTokenSource? loading;
    bool resetting,exporting,closed;
    int revision,eligibleCount;

    static Button ButtonFor(string key,string text)=>new(){Name="WeekReceive"+key,Content=text,Padding=new Thickness(10,5,10,5)};
    static TextBlock Note(string key)=>new(){Name="WeekReceive"+key,Margin=new Thickness(0,4,0,4),TextWrapping=TextWrapping.Wrap};
    static WrapPanel Bar(params FrameworkElement[] elements){
        var bar=new WrapPanel();
        foreach(var item in elements){
            item.Margin=new Thickness(0,3,8,3);
            item.VerticalAlignment=VerticalAlignment.Center;
            bar.Children.Add(item);
        }
        return bar;
    }
    public WeekReceiveWindow(WeekSheet sheet,WeekRow[] selected){
        this.sheet=sheet;
        chosen=selected.ToArray();
        Title=$"整周收件 · 第 {sheet.Season} 季";
        Width=Math.Min(1160,SystemParameters.WorkArea.Width);Height=Math.Min(720,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(790,Width);MinHeight=Math.Min(530,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{filter,query,refresh,clear,select,unselect,enroll,export,desk,close,summary,selection,status,rows})
            RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(16,12,16,12)};Content=root;
        void Put(UIElement e,Dock edge=Dock.Top){DockPanel.SetDock(e,edge);root.Children.Add(e);}
        Put(Bar(new TextBlock{Text="整周收件",FontSize=20,FontWeight=FontWeights.SemiBold},refresh,
            new TextBlock{Text="仅接收获准的本机测试副本 · 不联网、不下载、不真实投稿"}));
        Put(summary);
        Put(Bar(filter,new TextBlock{Text="关键词"},query,clear,select,unselect));
        Put(Bar(enroll,export,desk,close),Dock.Bottom);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=58},Dock.Bottom);
        Put(new ScrollViewer{Content=selection,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=70},Dock.Bottom);
        foreach(var (title,field,width) in new[]{
            ("番剧与季","Label",160),("集号","Episode",64),("投递资格","Action",100),
            ("核对说明","Reason",228),("当前优先源","Provider",118),("线路","Line",125),
            ("缺集依据","Gap",96),("投递文件名","FileName",215),("番库 ID","Show",112)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,5,5,5)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            var binding=new Binding(field){Mode=BindingMode.OneWay};
            if(field=="Episode")binding.StringFormat="{0:0;—;—}";
            rows.Columns.Add(new DataGridTextColumn{Header=title,Binding=binding,ElementStyle=style,Width=width});
        }
        rows.FrozenColumnCount=2;
        root.Children.Add(rows);
        filter.SelectionChanged+=(_,_)=>Filter();
        query.TextChanged+=(_,_)=>Filter();
        clear.Click+=(_,_)=>{resetting=true;filter.SelectedIndex=0;query.Clear();resetting=false;Filter();};
        rows.SelectionChanged+=(_,_)=>{if(!resetting)Controls();};
        select.Click+=(_,_)=>{
            if(!select.IsEnabled)return;
            resetting=true;
            try{
                rows.UnselectAll();
                foreach(var row in rows.Items.Cast<WeekReceiptLine>().Where(r=>r.Eligible))rows.SelectedItems.Add(row);
            }finally{resetting=false;Controls();}
        };
        unselect.Click+=(_,_)=>rows.UnselectAll();
        desk.Click+=(_,_)=>Open(false);
        enroll.Click+=(_,_)=>Open(true);
        export.Click+=async (_,_)=>await Export();
        refresh.Click+=(_,_)=>Reload();
        Loaded+=(_,_)=>Reload();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(loading==null&&!exporting)return;
            e.Cancel=true;loading?.Cancel();status.Text=exporting?"正在导出，请稍后关闭。":"正在停止读取，请稍后关闭。";
        };
        Closed+=(_,_)=>{closed=true;revision++;};
        Controls();
    }

    WeekReceiptLine[] Picks()=>rows.SelectedItems.Cast<WeekReceiptLine>().ToArray();
    void Controls(){
        bool idle=loading==null&&!exporting&&!closed;
        close.IsEnabled=refresh.IsEnabled=idle;
        filter.IsEnabled=query.IsEnabled=clear.IsEnabled=idle&&board!=null;
        rows.IsEnabled=filter.IsEnabled&&rows.ItemsSource!=null;
        select.IsEnabled=rows.IsEnabled&&eligibleCount is >0 and <=200;
        select.ToolTip=eligibleCount>200?"超过 200 集，请缩小筛选范围或手动选择。":"仅选择当前可见且可投递的分集。";
        var picked=Picks();
        var count=picked.Length;
        int works=picked.Select(x=>x.Show).Distinct().Count();
        int blocked=picked.Count(x=>!x.Eligible);
        unselect.IsEnabled=rows.IsEnabled&&count>0;
        desk.IsEnabled=rows.IsEnabled&&works==1&&picked[0].Show!="";
        export.IsEnabled=enroll.IsEnabled=rows.IsEnabled&&count is >0 and <=200&&blocked==0;
        selection.Text=count==0?"未选分集 · 按 Ctrl 或 Shift 多选，单次最多 200 集。":
            $"已选 {works} 部 · {count} 行 · 可投递 {count-blocked} 集"+
            (count>200?" · 请分批选择，每次最多 200 集。":blocked>0?$" · 含 {blocked} 行不可投递，请先取消这些选择。":" · 下一步仍须核对文件与授权。")+
            (count==1?$"\n{picked[0].Label}（{picked[0].Show}） · {picked[0].Reason}":"");
    }
    void Reset(string message){
        revision++;board=null;eligibleCount=0;
        rows.UnselectAll();rows.ItemsSource=null;
        summary.Text="";status.Text=message;
        Controls();
    }
    async void Reload(){
        if(closed||loading!=null||exporting)return;
        using var work=new CancellationTokenSource();
        loading=work;
        Reset("正在核对整周名单、优先来源、独立缺集和任务状态…");
        try{
            board=await Task.Run(()=>{
                using var db=new Store(database);
                return db.ReadWeekReceiving(sheet,chosen,work.Token);
            },work.Token);
            work.Token.ThrowIfCancellationRequested();
        }catch(OperationCanceledException){Reset("已取消读取。");}
        catch(Exception ex){
            Reset((ex is InvalidOperationException or InvalidDataException?ex.Message:"无法读取收件资格，请检查本机资料库。")+
                " 请返回整周追番，刷新并重新选择。");
        }finally{loading=null;Controls();}
        Filter();
    }
    async void Filter(){
        if(resetting||closed||loading!=null||exporting||board is not {} current)return;
        int request=++revision;
        string text=query.Text.Trim(),kind=filter.SelectedItem as string??"全部";
        rows.UnselectAll();rows.ItemsSource=null;eligibleCount=0;
        summary.Text="";Controls();
        try{
            WeekReceiptLine[] visible;
            if(text!=""&&current.Rows.Length>1000){
                status.Text="正在筛选…";
                await Task.Delay(150);
                if(request!=revision)return;
                visible=await Task.Run(()=>current.Filter(kind,text));
                if(request!=revision)return;
            }else visible=current.Filter(kind,text);
            eligibleCount=visible.Count(r=>r.Eligible);
            rows.ItemsSource=visible;
            summary.Text=$"第 {sheet.Season} 季 · {chosen.Length} 部 · {(sheet.Intent=="simulation"?"离线运行":"已停止")}　"+
                $"显示 {visible.Length} / {current.Rows.Length} 行　可投递 {eligibleCount} 集　待核对 {visible.Count(r=>r.Review)} 行";
            status.Text=current.Rows.Length==0?"暂无分集记录，请返回核对来源和目录。":
                visible.Length==0?"没有匹配项。请清除筛选后重试。":
                eligibleCount>200?"当前可投递超过 200 集，请缩小范围或手动分批选择。":
                sheet.Intent!="simulation"?"已停止，仅可查看。登记前请先运行新端离线接收，再重新选择。":
                "仅观察到集号不能收件。登记和导出只针对所选行，改变筛选条件会清空选择。";
        }catch(Exception){
            if(request!=revision)return;
            rows.ItemsSource=null;status.Text="无法筛选，请清除关键词后重试。";
        }
        Controls();
    }
    void Open(bool register){
        if(board is not {} current||!(register?enroll:desk).IsEnabled)return;
        var selected=Picks();
        Reset("");
        try{
            Window child=register?new WeekEnrollWindow(current,selected):new SeasonDeskWindow(selected[0].Show,sheet.Season);
            child.Owner=this;child.ShowDialog();
        }catch(Exception){Reset("未能打开窗口，请刷新后重试。");return;}
        Reload();
    }
    async Task Export(){
        if(board is not {} current||!export.IsEnabled)return;
        var selected=Picks();
        exporting=true;Controls();
        try{
            var save=new SaveFileDialog{Title=$"导出所选 {selected.Length} 集（不覆盖已有文件）",Filter="CSV 文件|*.csv",
                DefaultExt=".csv",FileName=$"整周收件-{DateTime.Now:yyyyMMdd-HHmmss}.csv",AddToRecent=false,
                DereferenceLinks=false,OverwritePrompt=false};
            if(save.ShowDialog(this)!=true){status.Text="已取消导出。";return;}
            var path=save.FileName;
            status.Text="正在复核投递资格并导出所选清单…";
            await Task.Run(()=>{
                using var db=new Store(database);
                var latest=db.ReadWeekReceiving(sheet,chosen);
                if(latest.Stamp!=current.Stamp||selected.Except(latest.Rows.Where(x=>x.Eligible)).Any())
                    throw new InvalidOperationException("投递资格已变化，请刷新并重新选择。");
                Store.ExportWeekReceipt(path,selected);
            });
            status.Text=$"已导出所选 {selected.Length} 集的清单，未登记收件。";
        }catch(InvalidOperationException){Reset("名单或投递资格已变化，请刷新并重新选择。");}
        catch(Exception){status.Text="未能导出，请使用独立本机目录和全新的 CSV 文件名。";}
        finally{exporting=false;Controls();}
    }
}
