using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class DeliveryProofWindow:Window {
    readonly string database=RuntimePaths.Database,show;
    readonly int season;
    readonly int[] episodes;
    readonly TextBlock heading=Note("Heading"),summary=Note("Summary"),count=Note("Count"),
        detail=Note("Detail"),status=Note("Status");
    readonly ComboBox group=new(){Name="Proof46Group",Width=144,SelectedIndex=0,ItemsSource=new[]{
        "全部","待核验","未出片","仅成片","待回查","模拟回查一致","需核对"}};
    readonly CheckBox consent=new(){Name="Proof46Consent",Content=new TextBlock{TextWrapping=TextWrapping.Wrap,
        Text="我确认可核验本批全部集的本机接收副本、成片及独立模拟平台记录，包括导出时再次核验。"}};
    readonly ProgressBar progress=new(){Name="Proof46Progress",Height=5,Margin=new Thickness(0,5,0,3)};
    readonly Button refresh=Btn("Refresh","刷新摘要"),verify=Btn("Verify","核验整批"),
        cancel=Btn("Cancel","取消核验"),export=Btn("Export","复核并导出整批…"),close=Btn("Close","关闭");
    readonly DataGrid rows=Table("Rows",("集号","Episode",58),("状态","State",136),("下一步","Next",270),
        ("接收来源","Origin",136),("成片字节","Bytes",112),("模拟受理日","Day",122),
        ("模拟 AID","Aid",110),("模拟 BVID","Bvid",148),("成片摘要","Digest",250));
    readonly DataGrid steps=Table("Steps",("环节","Stage",148),("核对结果","State",150),("依据与提示","Detail",0));
    ProofSheet? sheet;
    CancellationTokenSource? pending;
    bool closeAfter,closed;

    static TextBlock Note(string key)=>new(){Name="Proof46"+key,TextWrapping=TextWrapping.Wrap,
        Margin=new Thickness(0,4,0,4)};
    static Button Btn(string key,string caption)=>new(){Name="Proof46"+key,Content=caption,
        Margin=new Thickness(0,3,8,3),Padding=new Thickness(12,5,12,5)};
    static DataGrid Table(string key,params (string Header,string Field,int Width)[] cols){
        var grid=new DataGrid{Name="Proof46"+key,AutoGenerateColumns=false,IsReadOnly=true,
            CanUserAddRows=false,CanUserReorderColumns=false,CanUserSortColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
            SelectionUnit=DataGridSelectionUnit.FullRow,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
        foreach(var (header,field,width) in cols){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(5,4,5,4)));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(field)));
            var binding=new Binding(field){Mode=BindingMode.OneWay};
            if(field is "Bytes" or "Aid")binding.StringFormat="{0:0;-0;—}";
            grid.Columns.Add(new DataGridTextColumn{Header=header,Binding=binding,ElementStyle=style,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        }
        grid.FrozenColumnCount=1;
        return grid;
    }
    public DeliveryProofWindow(string show,int season,int[] episodes){
        this.show=show;this.season=season;this.episodes=episodes.ToArray();
        Title="交付核验 · 仅本机";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(1130,SystemParameters.WorkArea.Width);Height=Math.Min(770,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(760,Width);MinHeight=Math.Min(570,Height);
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{heading,summary,group,count,consent,rows,detail,steps,status,
            progress,refresh,verify,cancel,export,close})RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(16,10,16,10)};Content=root;
        void Put(UIElement child,Dock side=Dock.Top){DockPanel.SetDock(child,side);root.Children.Add(child);}
        heading.FontSize=18;heading.FontWeight=FontWeights.SemiBold;
        heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.Text=$"第 {season} 季 · 交付核验";
        var top=new DockPanel();DockPanel.SetDock(refresh,Dock.Right);
        top.Children.Add(refresh);top.Children.Add(heading);Put(top);
        Put(new TextBlock{Text="不联网、不登录、不提交。传输完成不等于受理，模拟回查一致不代表线上公开。",
            TextWrapping=TextWrapping.Wrap});
        Put(summary);
        var filters=new WrapPanel();
        foreach(var el in new FrameworkElement[]{new TextBlock{Text="状态"},group,count}){
            el.VerticalAlignment=VerticalAlignment.Center;el.Margin=new Thickness(0,3,10,6);filters.Children.Add(el);
        }
        Put(filters);
        Put(new WrapPanel{Children={verify,cancel,export,close}},Dock.Bottom);
        Put(consent,Dock.Bottom);
        Put(new ScrollViewer{Content=status,MaxHeight=55,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},Dock.Bottom);
        Put(progress,Dock.Bottom);
        var body=new Grid();
        body.RowDefinitions.Add(new(){Height=new GridLength(3,GridUnitType.Star)});
        body.RowDefinitions.Add(new(){Height=GridLength.Auto});
        body.RowDefinitions.Add(new(){Height=new GridLength(2,GridUnitType.Star)});
        Grid.SetRow(detail,1);Grid.SetRow(steps,2);
        body.Children.Add(rows);body.Children.Add(detail);body.Children.Add(steps);root.Children.Add(body);
        group.SelectionChanged+=(_,_)=>Filter();
        rows.SelectionChanged+=(_,_)=>Explain();
        consent.Checked+=(_,_)=>{if(!consent.IsEnabled)consent.IsChecked=false;Buttons();};
        consent.Unchecked+=(_,_)=>Buttons();
        refresh.Click+=(_,_)=>Run(Read);
        verify.Click+=(_,_)=>{if(verify.IsEnabled&&sheet is {} current)Run(t=>Verify(current,t));};
        export.Click+=(_,_)=>{if(export.IsEnabled&&sheet is {Verified:true} current)Run(t=>Export(current,t));};
        cancel.Click+=(_,_)=>Cancel();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(pending==null)return;
            closeAfter=true;e.Cancel=true;Cancel();
        };
        Closed+=(_,_)=>closed=true;
        Loaded+=(_,_)=>Run(Read);
        Buttons();
    }
    void Buttons(){
        bool idle=!closed&&pending==null;
        refresh.IsEnabled=close.IsEnabled=idle;
        group.IsEnabled=rows.IsEnabled=steps.IsEnabled=idle&&sheet!=null;
        consent.IsEnabled=idle&&sheet is {Rows.Length:>0};
        verify.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        export.IsEnabled=idle&&sheet is {Verified:true,Rows.Length:>0};
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
    }
    void Cancel(){
        if(pending is not {IsCancellationRequested:false} work)return;
        work.Cancel();Buttons();status.Text="正在取消，请等待当前读取结束…";
    }
    void Clear(){
        sheet=null;rows.ItemsSource=null;steps.ItemsSource=null;
        summary.Text=count.Text=detail.Text="";progress.Value=0;
    }
    async void Run(Func<CancellationToken,Task> operation){
        if(pending!=null||closed)return;
        using var gate=MediaWorkScope.Link();
        pending=gate;consent.IsChecked=false;Buttons();
        try{await operation(gate.Token);}
        catch(OperationCanceledException){Clear();status.Text="本次操作已取消。请刷新后重新核验。";}
        catch(Exception){
            Clear();status.Text="核验未完成。请核对分集、资料库与文件状态，刷新后重试。导出须选择新的本地文件名。";
        }finally{
            pending=null;progress.IsIndeterminate=false;Buttons();
            if(closeAfter&&!closed)Close();
        }
    }
    void Present(ProofSheet data){
        sheet=data;
        heading.Text=$"{data.Title} · 第 {data.Season} 季 · {data.Rows.Length} 集";
        heading.ToolTip=heading.Text;
        summary.Text=$"{(data.Verified?"核验完成":"只读摘要")} · {data.Captured.ToLocalTime():yyyy-MM-dd HH:mm:ss} · "+
            $"成片记录 {data.Rows.Count(r=>r.Completed)} 集 · 模拟回查一致 {data.Rows.Count(r=>r.Confirmed)} 集 · "+
            $"需核对 {data.Rows.Count(r=>r.Review)} 集";
        group.SelectedIndex=0;Filter();
    }
    void Filter(){
        if(sheet is not {} current)return;
        var state=group.SelectedItem as string??"全部";
        var list=state=="全部"?current.Rows:current.Rows.Where(r=>r.State==state).ToArray();
        count.Text=$"显示 {list.Length} / {current.Rows.Length} 集 · 筛选仅影响显示，核验与导出涵盖整批";
        rows.ItemsSource=list;rows.SelectedIndex=list.Length==0?-1:0;
        Explain();
    }
    void Explain(){
        var selected=rows.SelectedItem as ProofRow;
        steps.ItemsSource=selected?.Lines;
        detail.Text=selected==null?"没有选中的分集，请切换状态或选择一行。":$"第 {selected.Episode} 集 · 核对步骤";
    }
    async Task Read(CancellationToken token){
        Clear();progress.IsIndeterminate=true;
        status.Text="正在读取分集和交付记录…";
        var data=await Task.Run(()=>{
            using var db=new Store(database);
            return db.ReadDeliveryProof(show,season,episodes,token);
        },token);
        token.ThrowIfCancellationRequested();
        Present(data);status.Text="只读摘要，尚未核验媒体与独立模拟平台。请先核对本批集号。";
    }
    IProgress<ProofProgress> Track(string label,CancellationToken token){
        progress.Maximum=Math.Max(1,episodes.Length);progress.Value=0;
        status.Text=label+"…";
        return new Progress<ProofProgress>(p=>{
            if(closed||token.IsCancellationRequested||pending?.Token!=token)return;
            progress.Maximum=Math.Max(1,p.Total);progress.Value=Math.Clamp(p.Done,0,progress.Maximum);
            status.Text=$"{label} · {p.Done}/{p.Total} · 第 {p.Episode} 集 · {p.Stage}";
        });
    }
    async Task Verify(ProofSheet current,CancellationToken token){
        Clear();
        var tracker=Track("正在核验",token);
        var data=await Task.Run(async ()=>{
            using var db=new Store(database);
            return await db.VerifyDeliveryProof(current,tracker,token);
        },token);
        token.ThrowIfCancellationRequested();
        progress.Value=progress.Maximum;Present(data);
        status.Text="核验完成。请逐集查看状态与核对步骤，完成核验不代表全部通过。可导出整批脱敏报告。";
    }
    async Task Export(ProofSheet current,CancellationToken token){
        var picker=new SaveFileDialog{Title="导出整批核验报告（不受筛选影响，请选新文件）",
            Filter="JSON 文件|*.json",DefaultExt=".json",AddToRecent=false,DereferenceLinks=false,
            FileName=$"交付核验-S{season}-{DateTime.Now:yyyyMMdd-HHmmss}.json"};
        if(picker.ShowDialog(this)!=true)return;
        token.ThrowIfCancellationRequested();
        string path=picker.FileName;
        var tracker=Track("导出前正在复核整批",token);
        await Task.Run(async ()=>{
            using var db=new Store(database);
            await db.ExportDeliveryProof(path,current,tracker,token);
        },token);
        progress.Value=progress.Maximum;
        status.Text="已重新核验并导出整批脱敏报告。未修改任何任务。";
    }
}

