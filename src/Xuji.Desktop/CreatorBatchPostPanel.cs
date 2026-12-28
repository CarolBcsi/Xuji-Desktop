using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

internal enum BatchPostMode { Independent, Split, Combined }
internal sealed record BatchPostRequest(CreatorQueueItem[] Items,BatchPostMode Mode,int Parallelism,EpisodeSplit? Split);

// Candidates and account readiness come from CreatorWorkspace. A selection is never an upload grant.
internal sealed class CreatorBatchPostPanel:UserControl {
    readonly ComboBox mode=new(){Name="BatchPostMode",Width=172,Margin=new(0,0,8,0),
        ItemsSource=new[]{"多条独立投稿","单集拆成多 P","同一部多集合为多 P"},SelectedIndex=0};
    readonly ComboBox parallel=new(){Name="BatchPostParallelism",Width=73,Margin=new(5,0,0,0),
        ItemsSource=new[]{"1 份","2 份","3 份"},SelectedIndex=1,ToolTip="同时传输 1 至 3 份文件。提交前逐条核对。"};
    readonly EpisodeSplitEditor split=new("BatchPost",false){Margin=new(8,0,0,0)};
    readonly TextBox search=new(){Name="BatchPostSearch",MaxLength=128,Padding=new(6,4,6,4)};
    readonly Button all=ActionButton("BatchPostSelectAll","全选当前"),clear=ActionButton("BatchPostClear","清空选择"),
        preview=ActionButton("BatchPostPreview","核对投稿"),back=ActionButton("BatchPostBack","返回修改"),
        confirm=ActionButton("BatchPostConfirm","确认投稿"),stop=ActionButton("BatchPostCancel","停止传输");
    readonly TextBlock count=CreatorVisual.Text("",CreatorVisual.Ink,13,true),notice=CreatorVisual.Text("");
    readonly ProgressBar progress=new(){Name="BatchPostProgress",Minimum=0,Maximum=1,Height=5,Margin=new(0,4,0,0)};
    readonly DataGrid rows=new(){Name="BatchPostRows",AutoGenerateColumns=false,IsReadOnly=true,RowHeight=32,
        SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.FullRow,
        CanUserAddRows=false,CanUserDeleteRows=false,CanUserSortColumns=false,CanUserReorderColumns=false};
    readonly DockPanel filters=new(){Margin=new(0,0,0,5)};
    readonly WrapPanel settings=new(){Margin=new(0,0,0,5)};
    readonly HashSet<CreatorQueueItem> selected=new(ReferenceEqualityComparer.Instance);
    CreatorQueueItem[] candidates=[],visible=[];
    internal WorkNames Works {get;set;}=WorkNames.Empty;
    internal string DisplayWork(CreatorQueueItem item)=>Works.Resolve(item.Collection,item.Show,item.Title);
    BatchPostRequest? pending;
    bool available,busy,sending,changing,cancelling;
    string reason="",report="";
    internal event Func<BatchPostRequest,Task>? SubmitRequested;
    internal event Action? CancelRequested;
    BatchPostMode Mode=>(BatchPostMode)mode.SelectedIndex;
    bool Active=>busy||sending;
    static Button ActionButton(string name,string title)=>new(){Name=name,Content=title,Margin=new(6,0,0,0),
        MinWidth=0,Padding=new(9,4,9,4)};

    internal CreatorBatchPostPanel(){
        count.Name="BatchPostCount";notice.Name="BatchPostMessage";
        notice.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=notice});
        AutomationProperties.SetName(mode,"投稿方式");AutomationProperties.SetName(parallel,"并行传输份数");
        AutomationProperties.SetName(rows,"可投稿的排片，点击选择或取消，支持多选");
        settings.Children.Add(mode);settings.Children.Add(CreatorVisual.Text("并行传输"));
        settings.Children.Add(parallel);settings.Children.Add(split);
        DockPanel.SetDock(clear,Dock.Right);DockPanel.SetDock(all,Dock.Right);
        filters.Children.Add(clear);filters.Children.Add(all);
        filters.Children.Add(CreatorVisual.Search(search,"搜索作品、集号、标题或合集编号…"));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Children={preview,confirm,back,stop}};
        DockPanel.SetDock(actions,Dock.Right);
        var controls=new DockPanel{Children={actions,count}};
        var explanation=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,MaxHeight=56,Margin=new(0,2,0,0),Content=notice};
        var footer=CreatorVisual.Card(new StackPanel{Children={controls,progress,explanation}},7,CreatorVisual.Surface);
        footer.Margin=new(0,5,0,0);
        DockPanel.SetDock(footer,Dock.Bottom);DockPanel.SetDock(filters,Dock.Top);DockPanel.SetDock(settings,Dock.Top);
        ConfigureRows();
        Content=new DockPanel{Margin=new(8),Children={settings,filters,footer,
            CreatorVisual.Table(rows,"没有匹配的可投排片。请检查筛选条件及排片状态。")}};
        mode.SelectionChanged+=(_,_)=>Adjust();parallel.SelectionChanged+=(_,_)=>Adjust();
        split.Changed+=Adjust;
        search.TextChanged+=(_,_)=>{if(!changing&&pending==null&&!Active){Filter();Adjust();}};
        all.Click+=(_,_)=>{if(!Active&&pending==null)rows.SelectAll();};
        clear.Click+=(_,_)=>{if(!Active&&pending==null){selected.Clear();Filter();Adjust();}};
        preview.Click+=(_,_)=>Preview();
        back.Click+=(_,_)=>Edit();
        confirm.Click+=async(_,_)=>await Submit();
        stop.Click+=(_,_)=>{
            if(!Active||cancelling||CancelRequested==null)return;
            cancelling=true;Update();CancelRequested.Invoke();
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible&&pending!=null)Edit();};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&pending!=null){Edit();e.Handled=true;}
            else if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control&&filters.IsVisible&&filters.IsEnabled){
                search.Focus();search.SelectAll();e.Handled=true;
            }
        };
        Update();
    }
    void ConfigureRows(){
        rows.Columns.Add(new DataGridCheckBoxColumn{Header="选择",Width=54,Binding=new Binding("IsSelected"){
            RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(DataGridRow),1),Mode=BindingMode.OneWay}});
        var style=new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        style.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
        foreach(var (title,field,width) in new[]{("作品","Show",-2),("集号","Episode",65),("合集编号","Collection",108),
                ("排片标题","Title",-3)}){
            rows.Columns.Add(new DataGridTextColumn{Header=title,Binding=field=="Show"?
                CreatorLabels.Display<CreatorQueueItem>(DisplayWork):new Binding(field){Mode=BindingMode.OneWay},
                Width=width>0?new DataGridLength(width):new DataGridLength(-width,DataGridLengthUnitType.Star),ElementStyle=style});
        }
        rows.SizeChanged+=(_,e)=>{
            if(e.WidthChanged)rows.Columns[3].Visibility=e.NewSize.Width>=960?Visibility.Visible:Visibility.Collapsed;
        };
        CreatorLabels.CopyDetails<CreatorQueueItem>(rows,"复制所选作品与合集编号",item=>
            $"{DisplayWork(item)} · 第 {item.Episode} 集\n{item.Title}\n合集 {item.Collection}");
        rows.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(pending!=null||Active||Keyboard.Modifiers!=ModifierKeys.None||e.OriginalSource is not DependencyObject element||
                ItemsControl.ContainerFromElement(rows,element) is not DataGridRow row)return;
            row.Focus();row.IsSelected=!row.IsSelected;e.Handled=true;
        };
        rows.SelectionChanged+=(_,e)=>{
            if(changing||pending!=null||Active)return;
            foreach(CreatorQueueItem x in e.RemovedItems)selected.Remove(x);
            foreach(CreatorQueueItem x in e.AddedItems)selected.Add(x);
            Adjust();
        };
    }

    internal void SetItems(IEnumerable<CreatorQueueItem> items){
        var next=items.ToArray();
        if(next.Length>0&&next.SequenceEqual(candidates))return;
        candidates=next;selected.Clear();pending=null;
        changing=true;
        try{
            search.Clear();
            if(!Active){report="";mode.SelectedIndex=0;parallel.SelectedIndex=1;split.Reset();}
        }finally{changing=false;}
        Filter();Update();
    }
    internal void SetState(bool available,bool busy,string reason=""){
        this.available=available;this.busy=busy;this.reason=reason;
        if(!Active)cancelling=false;
        if((!available||Active)&&pending!=null){pending=null;Filter();}
        Update();
    }
    internal void Report(string message,double? fraction=null){
        if(!Dispatcher.CheckAccess()){Dispatcher.InvokeAsync(()=>Report(message,fraction));return;}
        report=message;
        progress.IsIndeterminate=fraction==null;
        progress.Value=fraction is double n&&double.IsFinite(n)?Math.Clamp(n,0,1):0;
        Update();
    }
    void Filter(){
        var terms=CreatorVisual.Terms(search.Text);
        var subset=terms.Length==0?candidates:candidates.Where(x=>terms.All(w=>
            x.Show.Contains(w,StringComparison.OrdinalIgnoreCase)||x.Title.Contains(w,StringComparison.OrdinalIgnoreCase)||
            DisplayWork(x).Contains(w,StringComparison.OrdinalIgnoreCase)||
            x.Collection.Contains(w)||x.Episode.ToString()==w)).ToArray();
        ShowRows(subset,true);
    }
    void ShowRows(CreatorQueueItem[] items,bool restore){
        changing=true;
        try{
            visible=items;
            rows.UnselectAll();rows.ItemsSource=visible;
            if(restore)foreach(var x in visible)if(selected.Contains(x))rows.SelectedItems.Add(x);
        }finally{changing=false;}
    }
    void Adjust(){
        if(changing||Active)return;
        if(pending!=null){pending=null;Filter();}
        report="";Update();
    }
    string Describe(out EpisodeSplit? recipe,out bool valid){
        recipe=null;valid=false;
        if(Mode==BatchPostMode.Split&&!split.TryRead(out recipe,out string error))return error;
        if(selected.Count==0)return Mode switch{
            BatchPostMode.Split=>"只选一集。"+EpisodeSplitEditor.Describe(recipe!),
            BatchPostMode.Combined=>"选择同作品、同合集的两集以上。按集号从小到大排列，每集占一个 P，共发一条稿件。",
            _=>"点击行选择或取消，可跨作品和合集。每集单独投稿，切换搜索条件保留选择。"};
        if(Mode==BatchPostMode.Split&&selected.Count!=1)return "单集拆分只支持一集，请清空多选后重新选择。";
        if(Mode==BatchPostMode.Combined&&(selected.Count<2||selected.Any(x=>x.Collection!=selected.First().Collection||
            x.Show!=selected.First().Show)))return "合并多 P 需要同一部、同一合集的至少两集。";
        if(selected.Any(x=>x.Episode<1||!x.Enabled||x.HasReceipt||x.Review||x.Replacement||x.Upload!="pending"||x.Render!="done")||
            selected.DistinctBy(x=>(x.Collection,x.Episode)).Count()!=selected.Count)
            return "所选集数重复或排片状态有变，请重新同步并核对可投排片。";
        valid=true;
        return Mode switch{
            BatchPostMode.Split=>EpisodeSplitEditor.Describe(recipe!),
            BatchPostMode.Combined=>$"按集号升序合并为一条稿件，共 {selected.Count} P，每集一个 P。",
            _=>$"按各自的作品和合集独立投稿，生成 {selected.Count} 条稿件。"};
    }
    void Update(){
        bool asking=pending!=null;
        bool locked=Active||asking;
        settings.IsEnabled=!locked;
        settings.Children[1].Visibility=parallel.Visibility=Mode==BatchPostMode.Independent?Visibility.Visible:Visibility.Collapsed;
        split.Visibility=Mode==BatchPostMode.Split?Visibility.Visible:Visibility.Collapsed;
        filters.Visibility=locked?Visibility.Collapsed:Visibility.Visible;
        rows.Columns[0].Visibility=locked?Visibility.Collapsed:Visibility.Visible;
        // Keep scrolling, keyboard navigation and tooltips available when reviewing a long list.
        bool canEdit=!locked&&available;
        all.IsEnabled=canEdit&&visible.Length>0&&Mode!=BatchPostMode.Split;
        clear.IsEnabled=!locked&&selected.Count>0;
        string hint=Describe(out _,out bool valid);
        int hidden=locked?0:selected.Count-rows.SelectedItems.Count;
        count.Text=asking?(Mode==BatchPostMode.Independent?
            $"确认 {selected.Count} 集 · 最多并行 {parallel.SelectedIndex+1} 份":$"确认 {selected.Count} 集 · 1 条多 P 稿件"):
            Active?(cancelling?"正在停止…":"批量投稿进行中"):
            $"已选 {selected.Count} 集"+(hidden>0?$"（筛选外 {hidden} 集）":"")+$"  ·  当前 {visible.Length} / {candidates.Length}";
        preview.Visibility=locked?Visibility.Collapsed:Visibility.Visible;
        preview.IsEnabled=canEdit&&valid&&SubmitRequested!=null;
        confirm.Visibility=back.Visibility=asking?Visibility.Visible:Visibility.Collapsed;
        confirm.IsEnabled=asking&&available&&!Active&&valid&&SubmitRequested!=null;
        stop.Visibility=progress.Visibility=Active?Visibility.Visible:Visibility.Collapsed;
        stop.IsEnabled=Active&&!cancelling&&CancelRequested!=null;
        CreatorVisual.SetAction(preview,preview.IsEnabled);CreatorVisual.SetAction(confirm,confirm.IsEnabled);
        notice.Foreground=asking?CreatorVisual.Ink:!valid&&selected.Count>0&&!Active?CreatorVisual.Danger:CreatorVisual.Muted;
        notice.Text=asking?hint+" 确认后将按自制公开投稿。":
            report.Length>0?report:(!available||Active)&&reason.Length>0?reason:Active?"正在核对排片…":hint;
    }
    void Preview(){
        if(!available||Active||pending!=null||SubmitRequested==null)return;
        Describe(out var recipe,out bool valid);
        if(!valid){Update();return;}
        var ordered=candidates.Where(selected.Contains);
        if(Mode==BatchPostMode.Combined)ordered=ordered.OrderBy(x=>x.Episode);
        pending=new(ordered.ToArray(),Mode,Mode==BatchPostMode.Independent?parallel.SelectedIndex+1:1,recipe);
        ShowRows(pending.Items,false);Update();back.Focus();
    }
    void Edit(){
        if(Active)return;
        pending=null;Filter();Update();
        if(IsVisible)preview.Focus();
    }
    async Task Submit(){
        if(pending is not {} request||!available||Active||SubmitRequested is not {} submit)return;
        pending=null;sending=true;report="";progress.IsIndeterminate=true;Update();
        try{await submit(request);}
        catch(OperationCanceledException){report="已停止。请核对已提交的稿件与本机回执。";}
        catch(Exception ex)when(ex is not OutOfMemoryException){report="批量投稿未完成，请核对稿件和本机回执。"+ex.Message;}
        finally{
            sending=false;if(!busy)cancelling=false;
            selected.Clear();Filter();Update();
        }
    }
}
