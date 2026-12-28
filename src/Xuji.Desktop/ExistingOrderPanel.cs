using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class ExistingOrderPanel:UserControl {
    readonly TextBlock summary=new(){Margin=new(4),TextWrapping=TextWrapping.Wrap};
    readonly TextBox search=new(){Width=175,Margin=new(4),Padding=new(5),ToolTip="检索番名、合集号、稿件标题或 BVID"};
    readonly ComboBox filter=new(){ItemsSource=new[]{"全部","乱序","重复集号","待核","已升序","空合集","分 P 重叠","分 P 待核"},SelectedIndex=0,Margin=new(4),Padding=new(5)};
    readonly Button repair=new(){Content="核实并调整选中合集…",IsEnabled=false,Padding=new(8,4,8,4),Margin=new(4)};
    readonly DataGrid list=new(){IsReadOnly=true,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Single,RowHeight=35};
    readonly TextBox detail=new(){IsReadOnly=true,Height=140,Margin=new(4),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    CreatorDirectory? snapshot;
    ExistingOrderRow[] rows=[];
    internal event Func<long,Task>? RepairRequested;
    internal event Action<string>? NavigateRequested;
    internal event Func<Task>? SubmitRequested;
    readonly DataGrid duplicateList=new(){IsReadOnly=true,AutoGenerateColumns=false,SelectionMode=DataGridSelectionMode.Single,RowHeight=35};
    readonly Button keep=new(){Content="保留选中项，预览移出清单",Margin=new(4),Padding=new(8,4,8,4),IsEnabled=false};
    readonly Button submit=new(){Content="提交移出变更…",Margin=new(4),Padding=new(8,4,8,4),IsEnabled=false};
    readonly Button locate=new(){Content="到稿件页查看或删除…",Margin=new(4),Padding=new(8,4,8,4),IsEnabled=false};
    readonly TextBox preview=new(){IsReadOnly=true,Height=150,Margin=new(4),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    readonly TabItem duplicateTab=new(){Header="重复集号"};
    internal void ShowDuplicates()=>duplicateTab.IsSelected=true;
    ExistingChoice? draft;
    void ClearChoice(){
        submit.IsEnabled=false;draft=null;
        var row=duplicateList.SelectedItem as ExistingDuplicate;
        keep.IsEnabled=row?.Block=="";
        locate.IsEnabled=row!=null;
        preview.Text=row==null?"选中要保留的稿件，点击预览后核对同组将移出的成员。":
            $"{row.Season}  第 {row.Episode} 集\n{row.Label}\n{row.Reason}\n{row.Notice}  {row.Block}";
    }
    FrameworkElement DuplicateView(){
        var layout=new DockPanel{Margin=new(4)};
        var hint=new TextBlock{Text="只从合集移出，稿件保留。每次处理一组，切换选择或同步后需重新预览。",TextWrapping=TextWrapping.Wrap,Margin=new(4)};
        var actions=new WrapPanel{Children={keep,submit,locate}};
        foreach(var x in new FrameworkElement[]{hint,actions,preview}){
            DockPanel.SetDock(x,x==preview?Dock.Bottom:Dock.Top);layout.Children.Add(x);
        }
        foreach(var (label,key,width) in new[]{("合集","Season",220),("集号","Episode",55),("位置","Position",56),
            ("标题","Title",286),("BVID","Bvid",140),("状态","Status",90),("AID","Aid",144),("合集号","Collection",106),("保护原因","Block",160)})
            duplicateList.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=CreatorLabels.Cell(),Binding=new Binding(key){Mode=BindingMode.OneWay},Width=width});
        CreatorTableLayout.Fit<ExistingDuplicate>(duplicateList,
            [(-3,0),(54,0),(56,0),(-4,0),(142,790),(94,0),(144,1160),(104,1320),(-3,980)],
            (i,r)=>i!=8||CreatorTableLayout.Meaningful(r.Block));
        CreatorLabels.CopyDetails<ExistingDuplicate>(duplicateList,"复制成员与核对信息",r=>
            $"{r.Season} · 第 {r.Episode} 集\n{r.Label}\n{r.Reason}\n合集 {r.Collection} · {r.Block}");
        layout.Children.Add(CreatorVisual.Table(duplicateList,"暂无可按重复集号处理的成员"));
        hint.FontSize=13;hint.Foreground=CreatorVisual.Muted;
        duplicateList.SelectionChanged+=(_,_)=>ClearChoice();
        keep.Click+=(_,_)=>{
            ClearChoice();
            if(snapshot==null||duplicateList.SelectedItem is not ExistingDuplicate item)return;
            try{
                draft=ExistingDuplicates.Choose(snapshot,item);
                preview.Text=draft.Preview;
                submit.IsEnabled=true;
            }catch(InvalidDataException ex){preview.Text=ex.Message;}
        };
        locate.Click+=(_,_)=>{
            if(duplicateList.SelectedItem is not ExistingDuplicate item)return;
            ClearChoice();NavigateRequested?.Invoke(item.Bvid);
        };
        submit.Click+=async(_,_)=>{
            if(draft!=null&&SubmitRequested!=null)await SubmitRequested();
        };
        return layout;
    }
    internal static Window RemovalDialog(string text,int count){
        var dialog=new Window{Title="仅从合集移出 · 保留视频稿件",Width=780,Height=465,
            MinWidth=410,MinHeight=265,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        CreatorVisual.WindowStyle(dialog);
        var cancel=new Button{Content="取消",IsDefault=true,IsCancel=true,Margin=new(6),Padding=new(12,6,12,6)};
        var approve=new Button{Content=$"确认从合集移出 {count} 条",Margin=new(6),Padding=new(12,6,12,6)};
        CreatorVisual.SetAction(approve,true);
        approve.Click+=(_,_)=>dialog.DialogResult=true;
        cancel.Click+=(_,_)=>dialog.DialogResult=false;
        var actions=new WrapPanel{Children={cancel,approve}};
        DockPanel.SetDock(actions,Dock.Bottom);
        dialog.Content=new DockPanel{Margin=new(12),Children={actions,new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
            Text=text,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}}};
        return dialog;
    }
    internal async Task<string> SubmitAsync(NativeCreator client,string database,CancellationToken ct){
        if(snapshot==null||draft is not {} choice||duplicateList.SelectedItem is not ExistingDuplicate item||item!=choice.Keep)
            throw new InvalidDataException("请重新选择保留项并预览移出清单。");
        try{
            return await client.SubmitSeasonChoice(database,snapshot,choice,text=>{
                ct.ThrowIfCancellationRequested();
                if(!ReferenceEquals(snapshot,client.Directory)||!ReferenceEquals(choice,draft))return false;
                var dialog=RemovalDialog(text,choice.Remove.Length);
                dialog.Owner=Window.GetWindow(this);
                using var reg=ct.Register(()=>Dispatcher.InvokeAsync(()=>{if(dialog.IsVisible)dialog.Close();}));
                return dialog.ShowDialog()==true&&ReferenceEquals(choice,draft)&&ReferenceEquals(snapshot,client.Directory);
            },ct);
        }finally{ClearChoice();}
    }
    internal ExistingOrderPanel(){
        var layout=new DockPanel{Margin=new(8)};
        var tools=new WrapPanel{Children={filter,search,repair}};
        foreach(var element in new FrameworkElement[]{summary,tools,detail}){
            DockPanel.SetDock(element,element==detail?Dock.Bottom:Dock.Top);
            layout.Children.Add(element);
        }
        foreach(var (label,key,width) in new[]{("判定","Status",90),("合集","Title",245),("平台集序","Current",235),("建议集序","Desired",235),("保护原因","Protection",215),("合集号","Id",110)})
            list.Columns.Add(new DataGridTextColumn{Header=label,ElementStyle=CreatorLabels.Cell(),Binding=new Binding(key){Mode=BindingMode.OneWay},Width=width});
        ((DataGridTextColumn)list.Columns[3]).Binding=CreatorLabels.Display<ExistingOrderRow>(r=>
            r.Status=="已升序"&&r.Current==r.Desired?"无需调整":r.Desired);
        list.Columns[3].SortMemberPath="Desired";
        CreatorTableLayout.Fit<ExistingOrderRow>(list,
            [(90,0),(-4,0),(-3,0),(-3,1),(-3,870),(116,1250)],
            (i,r)=>i switch{3=>r.Current!=r.Desired&&CreatorTableLayout.Meaningful(r.Desired),
                4=>CreatorTableLayout.Meaningful(r.Protection),_=>true});
        CreatorLabels.CopyDetails<ExistingOrderRow>(list,"复制合集和成员顺序",r=>
            $"{r.Title} · 合集 {r.Id} · {r.Status}\n平台集序 {r.Current}\n建议集序 {r.Desired}\n"+string.Join("\n",r.Entries));
        layout.Children.Add(CreatorVisual.Table(list,"暂无可核对顺序的合集"));
        summary.FontSize=13;summary.Foreground=CreatorVisual.Muted;
        duplicateTab.Content=DuplicateView();
        Content=new TabControl{Items={new TabItem{Header="顺序与成员",Content=layout},duplicateTab}};
        SizeChanged+=(_,e)=>{
            detail.Height=preview.Height=Math.Clamp(e.NewSize.Height*.21,48,140);
            layout.Margin=e.NewSize.Height<400?new(2):new(8);
        };
        list.SelectionChanged+=(_,_)=>{
            var row=list.SelectedItem as ExistingOrderRow;
            repair.IsEnabled=row?.CanRepair==true;
            detail.Text=row==null?"":$"{row.Title} · {row.Status} · 合集 {row.Id}"+
                (CreatorTableLayout.Meaningful(row.Protection)?" · "+row.Protection:"")+"\n"+
                (row.Current!=row.Desired&&CreatorTableLayout.Meaningful(row.Desired)?$"建议集序 {row.Desired}\n":"")+
                string.Join("\n",row.Entries);
            detail.ScrollToHome();
        };
        filter.SelectionChanged+=(_,_)=>Refresh();
        search.TextChanged+=(_,_)=>Refresh();
        repair.Click+=async(_,_)=>{
            if(list.SelectedItem is ExistingOrderRow{CanRepair:true} selected&&RepairRequested!=null)
                await RepairRequested(selected.Id);
        };
        SetData(null,null);
    }
    void Refresh(){
        var q=search.Text.Trim();
        var selected=filter.SelectedItem as string;
        bool Match(ExistingOrderRow row)=>selected switch{
            "全部"=>true,"待核"=>row.Status is "重复集号" or "成员待核" or "集号待核"||row.Status!="分 P 重叠"&&row.Protection!="",
            _=>selected==row.Status
        };
        list.ItemsSource=rows.Where(x=>Match(x)&&(q==""||x.Title.Contains(q,StringComparison.OrdinalIgnoreCase)||
            x.Id.ToString().Contains(q)||x.Entries.Any(t=>t.Contains(q,StringComparison.OrdinalIgnoreCase)))).ToArray();
        list.SelectedIndex=list.Items.Count>0?0:-1;
        if(list.Items.Count==0){
            repair.IsEnabled=false;
            detail.Text=snapshot==null?"请先同步账号。":rows.Length==0?"当前没有可核序的合集。":"没有符合当前筛选的合集。";
        }
    }
    internal void SetData(CreatorDirectory? data,Store? db,long uid=0,NativeDetail[]? details=null){
        snapshot=data;rows=[];
        duplicateList.ItemsSource=null;duplicateTab.Header="重复集号";ClearChoice();
        summary.Text="同步本人稿件与合集后，按平台返回的成员顺序检查。缺集不重排。";
        if(data!=null){
            try{
                rows=ExistingOrder.Audit(data,db);
                var duplicates=ExistingDuplicates.List(data);
                var outlines=ExistingPartOutline.Project(data,uid,details??[],rows,ref duplicates);
                duplicateList.ItemsSource=duplicates;
                if(duplicates.Length==0)preview.Text=outlines>0?
                    "没有可按重复集号移出的成员。请在「顺序与成员」中查看分 P 明细，相关稿件仅供查看。":"当前未发现重复集号。";
                duplicateTab.Header=$"重复集号 · {duplicates.Select(x=>(x.Collection,x.Episode)).Distinct().Count()} 组 / {duplicates.Length} 条";
                summary.Text=$"合集 {rows.Length} · 已升序 {rows.Count(x=>x.Status=="已升序")} · 乱序 {rows.Count(x=>x.Status=="乱序")} · 可核实调整 {rows.Count(x=>x.CanRepair)}"+
                    (outlines>0?$" · 分 P 重叠 {rows.Count(x=>x.Status=="分 P 重叠")} · 分 P 待核 {rows.Count(x=>x.Status=="分 P 待核")}":"")+" · 缺集不重排";
            }catch(Exception ex)when(ex is not OutOfMemoryException){summary.Text="目录或番库未能完整核实，已停止核序。";}
        }
        Refresh();
    }
    internal Task<string> RepairAsync(NativeCreator client,string database,long id,CancellationToken ct){
        if(snapshot==null||list.SelectedItem is not ExistingOrderRow{CanRepair:true} selected||selected.Id!=id)
            throw new InvalidDataException("请选择要核实的乱序合集。");
        return client.RepairExistingOrder(database,snapshot,id,section=>{
            ct.ThrowIfCancellationRequested();
            return ReferenceEquals(list.SelectedItem,selected)&&ReferenceEquals(snapshot,client.Directory)&&
                MessageBox.Show(Window.GetWindow(this),
                $"账号 {client.Account?.Uid}\n《{selected.Title}》  合集号 {id}  小节 {section}\n\n原集序  {selected.Current}\n调整后  {selected.Desired}\n\n将在线保存上述顺序，成员和标题保持不变。确认继续？",
                "保存一个合集的顺序",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
        },ct);
    }
}
