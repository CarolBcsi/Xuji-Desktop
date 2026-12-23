using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class EpisodeSubscriptionWindow:Window {
    readonly string show,database=RuntimePaths.Database;
    readonly int season;
    readonly TextBlock heading=Note("Heading"),summary=Note("Summary"),status=Note("Status");
    readonly ComboBox mode=new(){Name="Sub45Mode",ItemsSource=new[]{"全季","只追","跳过"},
        Width=96,Margin=new Thickness(0,4,8,4),Padding=new Thickness(6,4,6,4)};
    readonly TextBox expression=new(){Name="Sub45Expression",VerticalContentAlignment=VerticalAlignment.Center,
        Padding=new Thickness(6,3,6,3),Margin=new Thickness(0,4,10,4),
        ToolTip="输入集号或范围。例如 1,3-6,9+ 表示第 1 集、第 3 至 6 集和第 9 集起。"};
    readonly Button refresh=Btn("Refresh","刷新"),preview=Btn("Preview","预览逐集变化"),
        only=Btn("Only","只追选中集"),skip=Btn("Skip","跳过选中集"),
        apply=Btn("Apply","保存本季订阅"),close=Btn("Close","关闭");
    readonly CheckBox changes=new(){Name="Sub45Changes",Content="仅看变化",VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(12,0,8,0)};
    readonly CheckBox consent=new(){Name="Sub45Consent",Margin=new Thickness(0,10,0,6),
        Content=new TextBlock{Text="我已核对本季规则、已知分集变化及未来适用范围。仅保存订阅，不启动任何任务。",
            TextWrapping=TextWrapping.Wrap}};
    readonly DataGrid rows=new(){Name="Sub45Rows",AutoGenerateColumns=false,IsReadOnly=true,
        CanUserAddRows=false,CanUserDeleteRows=false,CanUserSortColumns=false,CanUserReorderColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended,
        SelectionUnit=DataGridSelectionUnit.FullRow,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    SubscriptionSheet? current;
    SubscriptionPlan? plan;
    CancellationTokenSource? pending;
    bool updating;
    int revision;

    static Button Btn(string key,string text)=>new(){Name="Sub45"+key,Content=text,
        Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,4,8,4)};
    static TextBlock Note(string key)=>new(){Name="Sub45"+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    sealed class Caption(Func<SubscriptionRow,string> format):IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is SubscriptionRow item?format(item):"";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    void Column(string title,int width,Func<SubscriptionRow,string> format){
        var binding=new Binding("."){Mode=BindingMode.OneWay,Converter=new Caption(format)};
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(5,5,5,5)));
        style.Setters.Add(new Setter(ToolTipProperty,binding));
        rows.Columns.Add(new DataGridTextColumn{Header=title,Width=width,Binding=binding,ElementStyle=style});
    }

    public EpisodeSubscriptionWindow(string show,int season){
        this.show=show;this.season=season;
        Title=$"按集订阅 · 第 {season} 季";
        Width=Math.Min(1080,SystemParameters.WorkArea.Width);Height=Math.Min(720,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(740,Width);MinHeight=Math.Min(550,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{heading,summary,status,mode,expression,refresh,preview,
            only,skip,apply,close,changes,consent,rows})RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(16,12,16,10)};Content=root;
        void Put(UIElement item,Dock side=Dock.Top){DockPanel.SetDock(item,side);root.Children.Add(item);}
        heading.FontSize=18;heading.FontWeight=FontWeights.SemiBold;
        heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.VerticalAlignment=VerticalAlignment.Center;
        var header=new DockPanel();
        refresh.ToolTip="重新读取已保存的规则并丢弃本次草稿";
        DockPanel.SetDock(refresh,Dock.Right);header.Children.Add(refresh);header.Children.Add(heading);Put(header);
        Put(new TextBlock{Text="规则只影响本季后续收件，不停止来源观察，不取消既有任务。未获授权不收件；未入库的未来集只记规则。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)});
        var editor=new DockPanel();
        DockPanel.SetDock(mode,Dock.Left);editor.Children.Add(mode);
        DockPanel.SetDock(preview,Dock.Right);editor.Children.Add(preview);editor.Children.Add(expression);Put(editor);
        Put(new TextBlock{Text="例如 1,3-6,9+ 表示第 1 集、第 3 至 6 集和第 9 集起。全季无需输入。也可用 Ctrl 或 Shift 多选下表分集，替换草稿。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,6)});
        Put(new WrapPanel{Children={only,skip,changes}});
        Put(new ScrollViewer{Content=summary,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=66});
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=50},Dock.Bottom);
        Put(new WrapPanel{Children={apply,close}},Dock.Bottom);Put(consent,Dock.Bottom);
        Column("集号",62,r=>r.Episode.ToString(CultureInfo.InvariantCulture));
        Column("当前",70,r=>(plan==null?r.Included:r.Before)?"订阅":"跳过");
        Column("拟用",70,r=>plan==null?"—":r.Included?"订阅":"跳过");
        Column("变化",76,r=>!r.Changed?"—":r.Included?"纳入":"排除");
        Column("优先来源",128,r=>r.Provider);Column("缺集依据",100,r=>r.Gap);
        Column("可投递",72,r=>r.CanReceive?"是":"否");Column("已接收",72,r=>r.Received?"是":"否");
        Column("接收来源",122,r=>r.Origin);Column("待核对",72,r=>r.Review?"是":"否");
        Column("下一步",230,r=>r.Next);rows.FrozenColumnCount=1;Put(rows);
        mode.SelectionChanged+=(_,_)=>{
            if(updating)return;
            if(mode.SelectedItem as string=="全季")SetDraft("全季","");
            InvalidatePreview();
        };
        expression.TextChanged+=(_,_)=>{if(!updating)InvalidatePreview();};
        rows.SelectionChanged+=(_,_)=>Buttons();
        only.Click+=(_,_)=>UseSelection("只追");skip.Click+=(_,_)=>UseSelection("跳过");
        changes.Checked+=(_,_)=>Filter();changes.Unchecked+=(_,_)=>Filter();
        consent.Checked+=(_,_)=>{if(!consent.IsEnabled)consent.IsChecked=false;Buttons();};
        consent.Unchecked+=(_,_)=>Buttons();
        refresh.Click+=(_,_)=>Run(Reload);
        preview.Click+=(_,_)=>{if(preview.IsEnabled)Run(Preview);};
        apply.Click+=(_,_)=>{if(apply.IsEnabled&&plan is {} approved)Run(t=>Save(approved,t));};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(pending==null)return;
            e.Cancel=true;pending.Cancel();status.Text="已请求取消，正在核对结果…";
        };
        Loaded+=(_,_)=>Run(Reload);
        Buttons();
    }

    void Buttons(){
        bool ready=pending==null,edit=ready&&current?.Intent=="stopped";
        refresh.IsEnabled=close.IsEnabled=ready;
        rows.IsEnabled=ready&&current!=null;
        mode.IsEnabled=edit;
        expression.IsEnabled=edit&&mode.SelectedItem is "只追" or "跳过";
        only.IsEnabled=skip.IsEnabled=edit&&rows.SelectedItems.Count>0;
        preview.IsEnabled=edit&&mode.SelectedItem is string;
        changes.IsEnabled=ready&&plan!=null;
        consent.IsEnabled=edit&&plan!=null&&plan.Proposed.Rule!=plan.Previous.Rule;
        apply.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    void SetDraft(string choice,string text){
        updating=true;
        try{mode.SelectedItem=choice;expression.Text=text;}
        finally{updating=false;}
    }
    void UseSelection(string choice){
        if(!only.IsEnabled)return;
        var selected=rows.SelectedItems.Cast<SubscriptionRow>().Select(r=>r.Episode).Order().ToArray();
        var parts=new List<string>();
        for(int i=0;i<selected.Length;i++){
            int start=selected[i];
            while(i+1<selected.Length&&selected[i+1]==selected[i]+1)i++;
            parts.Add(start==selected[i]?start.ToString(CultureInfo.InvariantCulture):$"{start}-{selected[i]}");
        }
        SetDraft(choice,string.Join(",",parts));
        InvalidatePreview();
    }
    void Filter(){
        var data=plan?.Proposed??current;
        rows.UnselectAll();
        rows.ItemsSource=changes.IsChecked==true&&plan!=null?plan.Proposed.Rows.Where(r=>r.Changed).ToArray():data?.Rows;
        if(data==null){summary.Text="";return;}
        int count=data.Rows.Length,included=data.Rows.Count(r=>r.Included);
        summary.Text=plan==null?$"当前清单：已知 {count} 集，订阅 {included} 集，跳过 {count-included} 集。":
            $"预览：已知 {count} 集，订阅 {included} 集，跳过 {count-included} 集，变化 {data.Rows.Count(r=>r.Changed)} 集。拟用：{data.Rule.Label}";
    }
    void InvalidatePreview(){
        revision++;consent.IsChecked=false;
        bool reset=plan!=null;
        plan=null;changes.IsChecked=false;
        if(reset)Filter();
        status.Text="已编辑草稿，下表为原配置。请重新预览逐集变化。";
        Buttons();
    }
    async void Run(Func<CancellationToken,Task> action){
        if(pending!=null)return;
        using var gate=MediaWorkScope.Link();
        pending=gate;consent.IsChecked=false;Buttons();
        try{await action(gate.Token);}
        catch(OperationCanceledException){InvalidatePreview();status.Text="已取消，请刷新核对。";}
        catch(Exception ex){
            InvalidatePreview();
            status.Text="未完成："+(ex is ArgumentException or InvalidOperationException or InvalidDataException?
                ex.Message:"请检查本机资料库。")+" 请检查输入或刷新后重试。";
        }finally{pending=null;Buttons();}
    }
    async Task Reload(CancellationToken token){
        plan=null;current=null;changes.IsChecked=false;heading.Text="";Filter();
        status.Text="正在读取已保存的订阅与本季分集…";
        var data=await Task.Run(()=>{
            using var db=new Store(database);
            return db.ReadSubscription(show,season,token);
        },token);
        token.ThrowIfCancellationRequested();
        current=data;
        SetDraft(data.Rule.Mode,data.Rule.Expression);
        heading.Text=$"{data.Title} · 第 {data.Season} 季 · {(data.Intent=="stopped"?"已停止":"运行中，只读")} · 当前：{data.Rule.Label}";
        heading.ToolTip=heading.Text;
        Filter();
        status.Text=data.Intent!="stopped"?"运行中仅可查看。请全部停止后刷新，再编辑订阅。":
            data.Rows.Length==0?"尚无已知分集，可先设置未来集规则。":"可编辑订阅，预览后确认保存。";
    }
    async Task Preview(CancellationToken token){
        if(current is not {} report||mode.SelectedItem is not string choice)return;
        InvalidatePreview();
        int before=revision;
        string text=expression.Text;
        status.Text="正在核对停机状态与逐集变化…";
        var result=await Task.Run(()=>{
            using var db=new Store(database);
            return db.PreviewSubscription(report,choice,text,token);
        },token);
        token.ThrowIfCancellationRequested();
        if(before!=revision)return;
        plan=result;Filter();
        status.Text=result.Proposed.Rule==report.Rule?"预览结果与原规则相同，无需保存。":
            result.Proposed.Rows.Any(x=>x.Changed)?"预览完成，尚未保存。请核对后确认。":
            "预览完成，已知分集无变化，但规则不同。请核对未来集适用范围。";
    }
    async Task Save(SubscriptionPlan approved,CancellationToken token){
        status.Text="正在复核并保存本季订阅…";
        await Task.Run(()=>{
            using var db=new Store(database);
            db.ApplySubscription(approved,token);
        },token);
        try{
            await Reload(token);
            status.Text="已保存本季订阅，未启动任何任务。"+status.Text;
        }catch(Exception){
            status.Text="已保存，但未能重新读取本季清单。请刷新核对，不要重复提交。";
        }
    }
}
