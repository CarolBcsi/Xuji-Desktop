using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

// Replaces only the archive pane. Going back keeps the list, filters and selection.
internal sealed class CreatorProcessingPanel:UserControl {
    readonly Func<long,int,long?,CancellationToken,Task<ProcessingReport>> read;
    readonly Func<Exception,string> explain;
    readonly Button previous=ActionButton("上一页","ProcessingPrevious"),next=ActionButton("下一页","ProcessingNext"),
        refresh=ActionButton("刷新","ProcessingRefresh");
    readonly ComboBox parts=new(){Name="ProcessingPart",MinWidth=100,Padding=new(6,3,6,3),Margin=new(4,2,2,2),
        ToolTip="切换分 P 时只查询选中视频的清晰度详情"};
    readonly TextBlock page=CreatorVisual.Text("第 1 页"),audit=CreatorVisual.Text("正在核实稿件…",CreatorVisual.Ink,14,true),
        notice=CreatorVisual.Text("",CreatorVisual.Muted),note=CreatorVisual.Text("",CreatorVisual.Accent);
    readonly DataGrid rows=new(){Name="ProcessingResolutions",AutoGenerateColumns=false,IsReadOnly=true,
        CanUserAddRows=false,CanUserDeleteRows=false,MinRowHeight=26,RowHeight=31,HeadersVisibility=DataGridHeadersVisibility.Column,
        GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,AlternatingRowBackground=Brushes.AliceBlue,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,EnableRowVirtualization=true};
    internal long Aid{get;}
    internal string Bvid{get;}
    CancellationTokenSource? pending;
    int current=1;
    bool rendering;
    internal ProcessingReport? Last{get;private set;}
    static Button ActionButton(string name,string id)=>new(){Name=id,Content=name,Padding=new(9,3,9,3),Margin=new(2)};
    internal CreatorProcessingPanel(long aid,string bvid,string title,
        Func<long,int,long?,CancellationToken,Task<ProcessingReport>> read,Func<Exception,string> explain,Action back){
        Aid=aid;Bvid=bvid;this.read=read;this.explain=explain;
        var close=ActionButton("‹ 返回稿件","ProcessingBack");close.Click+=(_,_)=>back();
        var caption=CreatorVisual.Text($"处理进度   ·   {title}",CreatorVisual.Ink,15,true);
        caption.TextWrapping=TextWrapping.NoWrap;caption.TextTrimming=TextTrimming.CharacterEllipsis;
        caption.Margin=new(8,3,6,3);
        caption.ToolTip=$"{title}\nAV{aid}  ·  {bvid}";
        var head=new DockPanel{Children={close,refresh,caption}};
        DockPanel.SetDock(refresh,Dock.Right);
        var paging=new DockPanel{LastChildFill=true,Margin=new(0,3,0,3),Children={previous,page,next,parts}};
        var state=new StackPanel{Children={audit,note},Margin=new(4,0,4,0)};
        var statusCard=CreatorVisual.Card(state,5,CreatorVisual.Surface);
        statusCard.Margin=new(0,4,0,1);
        var header=new StackPanel{Children={head,statusCard,paging}};
        var area=new DockPanel{Margin=new(5)};
        DockPanel.SetDock(header,Dock.Top);area.Children.Add(header);
        notice.TextWrapping=TextWrapping.Wrap;
        DockPanel.SetDock(notice,Dock.Bottom);area.Children.Add(notice);
        CreatorVisual.HideEmpty(note,TextBlock.TextProperty);
        foreach(var (titleText,field,width) in new[]{("清晰度","Format",1.1),("转码状态","Label",1d),
            ("进度","ProgressText",.8),("异常原因","Failure",1.4)}){
            var cell=new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(MarginProperty,new Thickness(4,0,4,0)));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            cell.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            if(field=="Label"){
                foreach(var (status,brush) in new[]{("success",CreatorVisual.Success),("processing",CreatorVisual.Accent),("failed",CreatorVisual.Danger)})
                    cell.Triggers.Add(new DataTrigger{Binding=new Binding("Status"),Value=status,
                        Setters={new Setter(TextBlock.ForegroundProperty,brush),new Setter(TextBlock.FontWeightProperty,FontWeights.SemiBold)}});
            }
            rows.Columns.Add(new DataGridTextColumn{Header=titleText,Width=new DataGridLength(width,DataGridLengthUnitType.Star),
                MinWidth=66,ElementStyle=cell,Binding=new Binding(field){Mode=BindingMode.OneWay}});
        }
        rows.SizeChanged+=(_,e)=>{
            if(e.HeightChanged)rows.RowHeight=e.NewSize.Height<212?26:31;
            if(!e.WidthChanged)return;
            double available=Math.Max(292,e.NewSize.Width-20);
            rows.Columns[0].Width=Math.Floor(available*.25);
            rows.Columns[1].Width=Math.Floor(available*.22);
            rows.Columns[2].Width=Math.Floor(available*.20);
            rows.Columns[3].Width=Math.Floor(available*.33);
        };
        area.Children.Add(CreatorVisual.Table(rows,"暂无清晰度明细"));
        Content=area;
        refresh.ToolTip="25 秒内重复读取会复用刚才的进度，不重扫账号。";
        refresh.Click+=async(_,_)=>await Load(current,null);
        previous.Click+=async(_,_)=>await Load(current-1,null);
        next.Click+=async(_,_)=>await Load(current+1,null);
        parts.SelectionChanged+=async(_,_)=>{
            if(!rendering&&Selected is {} selected)await Load(current,selected.Cid);
        };
        Unloaded+=(_,_)=>Cancel();
    }
    ProcessingPart? Selected=>(parts.SelectedItem as ComboBoxItem)?.Tag as ProcessingPart;
    internal void Cancel(){
        if(pending==null)return;
        pending.Cancel();pending=null;Controls();
        notice.Text="已停止读取。点击刷新可重新查询。";
    }
    void Controls(){
        bool idle=pending==null;
        refresh.IsEnabled=idle;
        previous.IsEnabled=idle&&current>1;
        next.IsEnabled=idle&&Last?.HasMore==true;
    }
    internal async Task Load(int requested,long? cid){
        if(requested is <1 or >ProcessingData.MaxPage)return;
        Cancel();
        using var source=new CancellationTokenSource();
        pending=source;
        Controls();
        rows.ItemsSource=null;
        notice.Foreground=CreatorVisual.Muted;
        notice.Text=cid!=null?"正在读取所选分 P 的清晰度…":"正在读取分 P 与审核进度…";
        try{
            var result=await read(Aid,requested,cid,source.Token);
            if(pending!=source||result.Aid!=Aid||result.Bvid!=Bvid||result.Page!=requested)return;
            if(cid==null){
                long? prior=current==requested?Selected?.Cid:null;
                current=requested;
                var choice=result.Parts.FirstOrDefault(p=>p.Cid==prior)??result.Parts.FirstOrDefault(p=>p.State==1)??result.Parts.First();
                rendering=true;
                try{
                    parts.Items.Clear();
                    foreach(var p in result.Parts){
                        var option=new ComboBoxItem{Content=$"P{p.Index}  ·  {p.Label}  ·  CID {p.Cid}",Tag=p};
                        parts.Items.Add(option);
                        if(p==choice)parts.SelectedItem=option;
                    }
                }finally{rendering=false;}
                Last=result;
                ShowSummary(result);
                if(pending!=source)return;
                cid=choice.Cid;
                result=await read(Aid,requested,cid,source.Token);
            }
            if(pending!=source||result.Aid!=Aid||result.Bvid!=Bvid||result.Page!=current||Selected?.Cid!=cid||
               result.Detail is {} part&&part.Cid!=cid)return;
            Last=result;
            ShowSummary(result);
            rows.ItemsSource=result.Detail?.Resolutions;
            string value=result.DetailIssue??(result.Detail==null?"尚无该分 P 的转码信息":
                $"P{Selected!.Index} {result.Detail.Label}"+(result.Detail.Failure is {} failure?" · "+failure:""));
            var at=result.DetailAt??result.ObservedAt;
            notice.Text=$"{value}  ·  {at.ToLocalTime():HH:mm:ss}"+(result.DetailCached?" 缓存":"")+"  ·  处理进度不代表已公开。";
        }catch(Exception error)when(error is not OutOfMemoryException){
            if(pending!=source)return;
            notice.Text=explain(error);
            notice.Foreground=CreatorVisual.Danger;
        }finally{
            if(pending==source){pending=null;Controls();}
        }
    }
    void ShowSummary(ProcessingReport report){
        var data=report.Audit;
        audit.Text=$"{Bvid}  ·  {data?.Label??"审核信息不可用"}"+
            (data is {Archive:not null} or {Business:not null}?$"  ·  稿件 {data.ArchiveLabel}  ·  业务 {data.BusinessLabel}":"");
        note.Text=report.PendingEditObservation??"";
        page.Text=$"{current} / {(report.Total+ProcessingData.PageSize-1)/ProcessingData.PageSize} 页 · {report.Total} P";
    }
}
