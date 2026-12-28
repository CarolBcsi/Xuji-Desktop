using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class InboxPanel:UserControl {
    sealed record Option(DiscoveryEpisode Gap,string Title){
        public string Filename=>InboxItem.NameFor(Gap);
        public string Part=>$"S{Gap.Season} · 第 {Gap.Episode} 集";
    }
    readonly DataGrid available=Table("InboxOptions"),history=Table("InboxRows");
    readonly TextBlock status=new(){Name="InboxStatus",TextWrapping=TextWrapping.Wrap,Foreground=new SolidColorBrush(Color.FromRgb(8,100,88))};
    readonly Button scan=new(){Content="刷新可接收集"},enroll=new(){Content="选择收件目录与尾段",IsEnabled=false},
        cancel=new(){Content="撤销选中等待",IsEnabled=false};
    readonly CheckBox bind=new(){Content="出片后绑定模拟投稿",VerticalAlignment=VerticalAlignment.Center};
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3)};
    bool busy;long generation;
    EpisodePick? ticket;
    public void Preselect(EpisodePick pick)=>ticket=pick;
    static DataGrid Table(string name)=>new(){Name=name,IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,MinHeight=75,Background=Brushes.White,SelectionUnit=DataGridSelectionUnit.FullRow};
    WorkNames names=WorkNames.Empty;
    static void Columns(DataGrid table,params (string Label,string Key,int Size)[] cols){
        foreach(var (label,key,width) in cols)table.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(key),
            ElementStyle=SourceUi.ReadableCell(),
            Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),
            MinWidth=key is "Gap.Id" or "Title"?155:key=="Filename"?155:width==0?160:Math.Max(48,label.Length*15+18)});
    }
    public InboxPanel(){
        NameScope.SetNameScope(this,new NameScope());foreach(var e in new FrameworkElement[]{available,history,status})RegisterName(e.Name,e);
        var grid=new Grid{Margin=new Thickness(12)};
        void Row(UIElement e,bool stretch=false){
            Grid.SetRow(e,grid.RowDefinitions.Count);
            grid.RowDefinitions.Add(new RowDefinition{Height=stretch?new GridLength(1,GridUnitType.Star):GridLength.Auto});
            grid.Children.Add(e);
        }
        var buttons=new WrapPanel();
        foreach(var b in new Control[]{scan,enroll,cancel,bind}){b.Margin=new Thickness(0,0,8,4);buttons.Children.Add(b);}
        Row(new TextBlock{Text="只看本机授权样片。用 Ctrl 或 Shift 多选同一番季，选择独立目录与尾段。把正片复制为表中指定文件名，后台会等文件稳定后接收。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6)});
        Row(buttons);Row(status);
        Columns(available,("番名","Title",160),("季集","Part",104),("类型","Gap.Kind",64),("指定文件名","Filename",0),("来源","Gap.Site",98));
        Row(available,true);
        Row(new TextBlock{Text="后台收件记录  ·  全部停止后，未交接的等待失效。已交接任务请到「手动收件」核对。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,6)});
        history.SelectionMode=DataGridSelectionMode.Single;
        Columns(history,("状态","Status",78),("番名","Gap.Id",165),("集","Gap.Episode",52),("收件文件","Filename",226),("说明","Note",0),("下次检查","Next",96),("处理","Action",125),("收件目录","Folder",375));
        ((DataGridTextColumn)history.Columns[1]).Binding=new Binding("Gap.Id"){Mode=BindingMode.OneWay,
            Converter=new SourceUi.Display<string>(id=>names.ForShow(id))};
        Row(history,true);
        Content=grid;
        IsVisibleChanged+=(_,_)=>{
            if(!IsVisible){timer.Stop();return;}
            Refresh(true);timer.Start();
        };
        Unloaded+=(_,_)=>{timer.Stop();bind.IsChecked=false;ticket=null;};
        timer.Tick+=(_,_)=>Refresh(false);
        scan.Click+=(_,_)=>{ticket=null;Refresh(true);};
        available.SelectionChanged+=(_,_)=>Buttons();
        history.SelectionChanged+=(_,_)=>Buttons();
        cancel.Click+=(_,_)=>{
            if(history.SelectedItem is not InboxItem row)return;
            try{
                using var store=new Store(RuntimePaths.Database);
                var ok=store.CancelInbox(row.Id);
                Refresh(true);status.Text=ok?"已撤销，未改动样片。":"状态已变化，未撤销已交接任务。";
            }catch(Exception ex){status.Text=ex.Message;}
        };
        enroll.Click+=async (_,_)=>await Enroll();
    }
    void Buttons(){
        cancel.IsEnabled=!busy&&history.SelectedItem is InboxItem{Status:"等待" or "复检"};
        bind.IsEnabled=!busy&&ticket==null;
        enroll.IsEnabled=!busy&&available.SelectedItems.Count>0&&(ticket==null||
            available.SelectedItems.Count==ticket.Episodes.Length&&generation==ticket.Stamp.Generation);
        enroll.ToolTip=enroll.IsEnabled?"只读取指定文件，不移动源文件":"先选中上表一集或多集。";
        cancel.ToolTip="仅能撤销尚未交接的等待或复检项。";
    }
    void Refresh(bool all){
        if(busy)return;
        try{
            using var store=new Store(RuntimePaths.Database);
            if(all)available.ItemsSource=null;
            var rows=store.Inbox();
            var selected=(history.SelectedItem as InboxItem)?.Id;
            var current=store.Control();
            bool changed=!history.Items.OfType<InboxItem>().SequenceEqual(rows);
            if(changed||all||generation!=current.Generation)names=WorkNames.Read(store);
            if(changed){
                history.ItemsSource=rows;
                history.SelectedItem=rows.FirstOrDefault(x=>x.Id==selected);
            }else if(all&&rows.Count>0)history.Items.Refresh();
            if(ticket is {IsFull:true} full&&!store.IsFullIntakeCurrent(full)){
                available.ItemsSource=null;status.Text="整部补全授权已失效，请返回“快照分集明细”重新预选。";Buttons();return;
            }
            if(!all&&generation==current.Generation)return;
            generation=current.Generation;
            var taken=rows.Where(x=>x.Status is "等待" or "复检").Select(x=>x.Gap).ToHashSet();
            var options=store.DiscoveryQueue(DateTimeOffset.UtcNow).Where(g=>!taken.Contains(g))
                .Select(g=>new Option(g,names.ForShow(g.Id))).ToList();
            if(ticket is {} pick){
                bind.IsChecked=false;
                var t=pick.Stamp.Target;
                var match=options.Where(o=>(o.Gap.Site,o.Gap.Id,o.Gap.Season)==(t.Site,t.Id,t.Season)&&pick.Episodes.Contains(o.Gap.Episode)).ToList();
                if(match.Count!=pick.Episodes.Length||generation!=pick.Stamp.Generation){
                    available.ItemsSource=null;
                    status.Text="收件任务或运行代次变化，请返回“快照分集明细”重新选择。";Buttons();return;
                }
                available.ItemsSource=match;
                available.SelectAll();
                status.Text=$"逐集核对带入 {match.Count} 集，仅准备，尚未安排。确认目录与尾段后才会登记。点刷新可退出此次预选。";
                if(pick.IsFull)status.Text="整部补全 · "+status.Text;
                Buttons();return;
            }
            available.ItemsSource=options;
            status.Text=options.Count==0?"暂无可选集。请先核准番剧，开启追踪与下载，配置 FFmpeg，启动离线队列并刷新差集。":
                $"可选 {options.Count} 集  ·  仅监测所选文件，不联网。请用完整文件，复制完再改为指定名称。";
            Buttons();
        }catch(Exception ex){status.Text="读取失败："+ex.Message;}
    }
    async Task Enroll(){
        var gaps=available.SelectedItems.OfType<Option>().Select(x=>x.Gap).ToArray();
        if(gaps.Length is 0 or >200||gaps.Select(x=>(x.Site,x.Id,x.Season)).Distinct().Count()!=1){
            status.Text="请一次选择同一番季的 1 至 200 集。";return;
        }
        var gen=generation;
        var fromEpisodes=ticket;
        var auto=fromEpisodes==null&&bind.IsChecked==true;
        var owner=Window.GetWindow(this);
        var folder=new OpenFolderDialog{Title="选择本机样片收件目录（只看指定文件名）",AddToRecent=false};
        if(folder.ShowDialog(owner)!=true)return;
        var picker=new OpenFileDialog{Title="选择共用尾段 MP4",Filter="本机视频|*.mp4",AddToRecent=false,DereferenceLinks=false};
        if(picker.ShowDialog(owner)!=true)return;
        var root=folder.FolderName;var tail=picker.FileName;
        if(Store.InboxLayoutIssue(RuntimePaths.Database,root,tail) is {} issue){status.Text=issue;bind.IsChecked=false;return;}
        var mode=auto?"出片后将模拟投稿，不向平台提交":"仅接收和出片，不绑定投稿";
        if(fromEpisodes?.IsFull==true)mode+="；移除整部补全将取消尚未交接的整部收件单";
        if(MessageBox.Show(owner,$"{names.ForShow(gaps[0].Id)} 第 {gaps[0].Season} 季，共 {gaps.Length} 集。\n目录：{root}\n尾段：{tail}\n{mode}。确认交给后台？",
            "确认批量收件",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        try{
            busy=true;scan.IsEnabled=bind.IsEnabled=available.IsEnabled=false;Buttons();
            status.Text="正在核实权限与尾段…";
            await Task.Run(()=>{using var store=new Store(RuntimePaths.Database);store.WatchInbox(gaps,root,tail,auto,gen,fromEpisodes);});
            ticket=null;busy=false;Refresh(true);status.Text=$"已交给后台等待 {gaps.Length} 集。{mode}。";
        }catch(Exception ex){status.Text="未添加："+ex.Message;}
        finally{busy=false;scan.IsEnabled=bind.IsEnabled=available.IsEnabled=true;bind.IsChecked=false;Buttons();}
    }
}
