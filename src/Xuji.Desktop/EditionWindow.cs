using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class EditionWindow : Window {
    readonly string show,database=RuntimePaths.Database;
    readonly int season;
    readonly TextBlock heading=Note("Heading"),summary=Note("Summary"),details=Note("Details"),status=Note("Status");
    readonly Button refresh=Btn("Refresh","刷新"),reset=Btn("Reset","恢复不限"),
        preview=Btn("Preview","预览逐集变化"),apply=Btn("Apply","保存本季规则"),close=Btn("Close","关闭");
    readonly ComboBox mode=Choice("Mode","不限","简中优先","仅简中"),
        filter=Choice("Filter","全部","仅看变化","选中来源","被排除","标签待核");
    readonly CheckBox extras=new(){Name="Edition47Extras",Content="排除非正片",VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(6,0,16,0),ToolTip="排除带有预告、花絮等明确标记的候选。没有标记并不能证明是正片。"};
    readonly CheckBox consent=new(){Name="Edition47Consent",Margin=new Thickness(0,8,0,4),
        Content=new TextBlock{Text="我已核对整季的选源变化及可能失去来源的分集，确认规则也适用于未来集。仅保存设置，不启动任务。",
            TextWrapping=TextWrapping.Wrap}};
    readonly DataGrid rows=new(){Name="Edition47Rows",AutoGenerateColumns=false,IsReadOnly=true,
        CanUserAddRows=false,CanUserDeleteRows=false,CanUserSortColumns=false,CanUserReorderColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        SelectionUnit=DataGridSelectionUnit.FullRow,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    EditionReview? current,plan;
    bool updating,busy;
    int revision;

    static Button Btn(string key,string text)=>new(){Name="Edition47"+key,Content=text,
        Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,4,8,4)};
    static TextBlock Note(string key)=>new(){Name="Edition47"+key,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};
    static ComboBox Choice(string key,params string[] options)=>new(){Name="Edition47"+key,ItemsSource=options,
        SelectedIndex=0,MinWidth=120,Padding=new Thickness(6,4,6,4),Margin=new Thickness(0,4,8,4)};
    static TextBlock Label(string text)=>new(){Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0)};
    static ScrollViewer Readable(TextBlock text,double height)=>new(){Content=text,MaxHeight=height,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    sealed class Caption(Func<EditionRow,string> format):IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>
            value is EditionRow item?format(item):"";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    void Column(string title,int width,Func<EditionRow,string> format){
        var binding=new Binding("."){Mode=BindingMode.OneWay,Converter=new Caption(format)};
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(MarginProperty,new Thickness(5,5,5,5)));
        style.Setters.Add(new Setter(ToolTipProperty,binding));
        rows.Columns.Add(new DataGridTextColumn{Header=title,Width=width,Binding=binding,ElementStyle=style});
    }
    static string Rule(string language,bool exclude)=>language+(exclude?" · 排除非正片":" · 不限片型");
    static string Decision(EditionRow row)=>!row.Eligible?"被排除":row.Winner?"选中":"备选";
    static string Line(EditionRow row)=>string.IsNullOrWhiteSpace(row.Line)?"—":row.Line;

    public EditionWindow(string show,int season){
        this.show=show;this.season=season;
        Title=$"字幕与版本 · 第 {season} 季";
        Width=Math.Min(1090,SystemParameters.WorkArea.Width);Height=Math.Min(730,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(740,Width);MinHeight=Math.Min(570,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{heading,summary,details,status,refresh,reset,preview,apply,close,
            mode,filter,extras,consent,rows})RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(16,12,16,10)};Content=root;
        void Put(UIElement el,Dock side=Dock.Top){DockPanel.SetDock(el,side);root.Children.Add(el);}
        heading.FontSize=18;heading.FontWeight=FontWeights.SemiBold;
        heading.TextWrapping=TextWrapping.NoWrap;heading.TextTrimming=TextTrimming.CharacterEllipsis;
        heading.VerticalAlignment=VerticalAlignment.Center;
        var header=new DockPanel();
        refresh.ToolTip="重新读取已保存的规则，放弃当前草稿和确认";
        reset.ToolTip="草稿恢复为不限字幕、不限片型，仍需预览并确认保存";
        DockPanel.SetDock(refresh,Dock.Right);header.Children.Add(refresh);header.Children.Add(heading);Put(header);
        Put(new TextBlock{Text="仅按标题和线路标签筛选，不代表字幕已核验，也不授予下载或投稿权限。固定来源时不跨源；不改变已交接任务。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)});
        Put(new WrapPanel{Children={Label("字幕偏好"),mode,extras,preview,reset}});
        Put(new TextBlock{Text="简中和简繁都算匹配。「简中优先」允许回落，「仅简中」不回落。下表筛选不缩小保存范围。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,6)});
        var bar=new DockPanel();
        var left=new WrapPanel{Children={Label("查看"),filter}};
        DockPanel.SetDock(left,Dock.Left);bar.Children.Add(left);bar.Children.Add(Readable(summary,64));Put(bar);
        Put(Readable(status,54),Dock.Bottom);
        Put(new WrapPanel{Children={apply,close}},Dock.Bottom);
        Put(consent,Dock.Bottom);Put(Readable(details,62),Dock.Bottom);
        Column("集号",58,r=>r.Episode.ToString(CultureInfo.InvariantCulture));
        Column("选源结果",80,Decision);Column("变化",72,r=>r.Changed?"有变化":"—");
        Column("来源",134,r=>r.Provider);Column("线路",136,Line);Column("字幕标签",84,r=>r.Language);
        Column("非正片",84,r=>r.Extra?"有标记":"未标记");Column("附件",72,r=>r.Attachment?"已见":"未见");
        Column("依据",285,r=>r.Reason);rows.FrozenColumnCount=2;Put(rows);
        rows.SelectionChanged+=(_,_)=>Describe();
        filter.SelectionChanged+=(_,_)=>{if(!updating)Display();};
        mode.SelectionChanged+=(_,_)=>DraftChanged();
        extras.Checked+=(_,_)=>DraftChanged();extras.Unchecked+=(_,_)=>DraftChanged();
        reset.Click+=(_,_)=>{if(reset.IsEnabled){SetDraft("不限",false);DraftChanged();}};
        consent.Checked+=(_,_)=>{if(!consent.IsEnabled)consent.IsChecked=false;Buttons();};
        consent.Unchecked+=(_,_)=>Buttons();
        refresh.Click+=(_,_)=>Run(Reload);
        preview.Click+=(_,_)=>{if(preview.IsEnabled)Run(Preview);};
        apply.Click+=(_,_)=>{if(apply.IsEnabled&&plan is {} approved)Run(t=>Save(approved,t));};
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy){e.Cancel=true;status.Text="正在核对结果，请稍后再关闭。";}};
        Loaded+=(_,_)=>Run(Reload);
        Buttons();
    }
    void Buttons(){
        bool edit=!busy&&current?.Intent=="stopped";
        refresh.IsEnabled=close.IsEnabled=!busy;
        rows.IsEnabled=filter.IsEnabled=!busy&&current!=null;
        mode.IsEnabled=extras.IsEnabled=reset.IsEnabled=edit;
        preview.IsEnabled=edit&&mode.SelectedItem is string;
        consent.IsEnabled=edit&&plan is {Intent:"stopped"} p&&(p.Mode!=p.CurrentMode||p.Exclude!=p.CurrentExclude);
        apply.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
    }
    void SetDraft(string choice,bool exclude){
        updating=true;
        try{mode.SelectedItem=choice;extras.IsChecked=exclude;}
        finally{updating=false;}
    }
    void DraftChanged(){
        if(updating)return;
        revision++;plan=null;consent.IsChecked=false;
        Display();
        status.Text="草稿尚未预览，下表为原规则的结果。请预览逐集变化。";
        Buttons();
    }
    void Describe(){
        details.Text=rows.SelectedItem is EditionRow r?
            $"第 {r.Episode} 集 · {r.Provider} · {Line(r)} · {r.Language} · {Decision(r)}｜{r.Reason}":"";
    }
    void Display(bool all=false){
        if(all&&filter.SelectedIndex!=0){filter.SelectedIndex=0;return;}
        var data=plan??current;
        if(data==null){rows.ItemsSource=null;summary.Text=details.Text="";return;}
        var list=data.Rows;
        var visible=filter.SelectedIndex switch{
            1=>list.Where(r=>r.Changed).ToArray(),
            2=>list.Where(r=>r.Winner).ToArray(),
            3=>list.Where(r=>!r.Eligible).ToArray(),
            4=>list.Where(r=>r.Language is "未知" or "冲突").ToArray(),
            _=>list
        };
        rows.ItemsSource=visible;
        rows.SelectedIndex=visible.Length==0?-1:0;
        Describe();
        int count=list.Select(r=>r.Episode).Distinct().Count();
        int selected=list.Where(r=>r.Winner).Select(r=>r.Episode).Distinct().Count();
        string scope=plan==null?"当前":"预览";
        summary.Text=$"{scope}：{Rule(data.Mode,data.Exclude)}｜候选覆盖 {count} 集，未选中来源 {count-selected} 集。"+
            $"变化 {list.Count(r=>r.Changed)} 条，排除 {list.Count(r=>!r.Eligible)} 条，显示 {visible.Length}/{list.Length} 条。";
    }
    async void Run(Func<CancellationToken,Task> action){
        if(busy)return;
        using var gate=MediaWorkScope.Link();
        busy=true;consent.IsChecked=false;Buttons();
        try{await action(gate.Token);}
        catch(OperationCanceledException){DraftChanged();status.Text="操作已中断，请刷新核对。";}
        catch(Exception ex){
            DraftChanged();
            status.Text="未完成："+(ex is ArgumentException or InvalidOperationException or InvalidDataException?
                ex.Message:"请检查本机资料库。")+" 请刷新并重新预览。";
        }finally{busy=false;Buttons();}
    }
    async Task Reload(CancellationToken token){
        plan=current=null;heading.Text="";heading.ToolTip=null;Display(true);
        status.Text="正在读取本季设置和候选线路…";
        var data=await Task.Run(()=>{
            using var db=new Store(database);
            return db.ReadEdition(show,season,token);
        },token);
        token.ThrowIfCancellationRequested();
        current=data;
        SetDraft(data.CurrentMode,data.CurrentExclude);
        heading.Text=$"{data.Title} · 第 {data.Season} 季 · {(data.Intent=="stopped"?"已停止":"运行中，只读")} · 当前：{Rule(data.CurrentMode,data.CurrentExclude)}";
        heading.ToolTip=heading.Text;
        Display();
        status.Text=data.Intent!="stopped"?"运行中仅可查看。请全部停止后刷新，再修改本季规则。":
            data.Rows.Length==0?"尚无候选线路。请核对追踪、固定来源与分集映射。":"选择字幕与片型，预览后确认保存。";
    }
    async Task Preview(CancellationToken token){
        if(current is not {} before||mode.SelectedItem is not string choice)return;
        bool exclude=extras.IsChecked==true;
        int start=revision;
        plan=null;Display(true);status.Text="正在核对停机状态与逐集选源…";
        var result=await Task.Run(()=>{
            using var db=new Store(database);
            return db.PreviewEdition(before,choice,exclude,token);
        },token);
        token.ThrowIfCancellationRequested();
        if(start!=revision)return;
        plan=result;Display(true);
        status.Text=result.Intent!="stopped"?"状态已变化，请全部停止后刷新。":
            result.Mode==result.CurrentMode&&result.Exclude==result.CurrentExclude?"规则与当前相同，无需保存。":
            result.Rows.Any(r=>r.Changed)?"预览完成，尚未保存。请核对变化和被排除的来源。":
            "已知线路没有变化，但规则不同。请核对未来集的适用范围。";
    }
    async Task Save(EditionReview approved,CancellationToken token){
        status.Text="正在复核并保存本季规则…";
        await Task.Run(()=>{
            using var db=new Store(database);
            db.SaveEdition(approved,token);
        },token);
        try{
            await Reload(token);
            status.Text="已保存本季规则，未启动任何任务。"+status.Text;
        }catch(Exception){
            status.Text="已保存，但未能重新读取本季线路。请刷新核对，不要重复提交。";
        }
    }
}
