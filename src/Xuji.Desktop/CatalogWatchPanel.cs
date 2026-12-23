using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CatalogWatchPanel : UserControl {
    public event Action? OpenDiscovery;
    static readonly Brush Teal=new SolidColorBrush(Color.FromRgb(8,127,115));
    static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(71,99,117));
    static readonly Brush Warning=new SolidColorBrush(Color.FromRgb(148,74,20));
    readonly TextBox folder=new(){Name="CatalogFolder",IsReadOnly=true,MinWidth=120,VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBox site=new(){Name="CatalogSite",MaxLength=64,Width=118,VerticalContentAlignment=VerticalAlignment.Center};
    readonly TextBox interval=new(){Name="CatalogInterval",Text="300",MaxLength=4,Width=58,VerticalContentAlignment=VerticalAlignment.Center};
    readonly CheckBox consent=new(){Name="CatalogConsent",Content="仅监测本机目录",Margin=new Thickness(12,4,10,4),VerticalAlignment=VerticalAlignment.Center};
    readonly Button browse=new(){Name="CatalogBrowse",Content="选择文件夹",Margin=new Thickness(8,0,0,0)};
    readonly Button start=new(){Name="CatalogStart",Content="开始监测",Background=Teal,BorderBrush=Teal,Foreground=Brushes.White};
    readonly Button stop=new(){Name="CatalogStop",Content="停止监测",Foreground=new SolidColorBrush(Color.FromRgb(147,50,48))};
    readonly Button retry=new(){Name="CatalogRetry",Content="立即重试"};
    readonly Button refresh=new(){Name="CatalogRefresh",Content="刷新记录"};
    readonly Button discovery=new(){Name="CatalogOpenDiscovery",Content="查看差集",Margin=new Thickness(0,2,0,2)};
    readonly TextBlock summary=new(){Name="CatalogSummary",Text="正在读取本机监测记录…",FontWeight=FontWeights.SemiBold,
        TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock status=new(){Name="CatalogStatus",Foreground=Muted,FontSize=13,TextWrapping=TextWrapping.Wrap};
    readonly TextBlock detail=new(){Name="CatalogDetail",TextWrapping=TextWrapping.Wrap,Foreground=Muted,FontSize=13,LineHeight=21};
    readonly DataGrid table=new(){Name="CatalogRows",AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,IsReadOnly=true,
        MinHeight=120,Height=180,Margin=new Thickness(0,6,0,0)};
    readonly TextBlock empty=new(){HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
        Margin=new Thickness(14,34,14,0),Foreground=Muted,TextWrapping=TextWrapping.Wrap,IsHitTestVisible=false};
    // Refresh only the visible projection. Actual polling is owned by the offline Worker.
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(3)};
    CatalogWatch[] rows=[];
    long? generation;
    int ticket;
    bool reading,changing,canReceive;
    static string Stamp(DateTimeOffset? at)=>at?.ToLocalTime().ToString("MM-dd HH:mm:ss",CultureInfo.InvariantCulture)??"—";
    sealed class LocalStamp:IValueConverter {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is DateTimeOffset at?Stamp(at):"—";
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }

    public CatalogWatchPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var element in new FrameworkElement[]{folder,site,interval,consent,browse,start,stop,retry,refresh,discovery,summary,status,detail,table}){
            RegisterName(element.Name,element);
            AutomationProperties.SetAutomationId(element,element.Name);
        }
        AutomationProperties.SetName(folder,"本机目录");
        AutomationProperties.SetName(site,"站点代号");
        AutomationProperties.SetName(interval,"监测间隔（秒）");
        AutomationProperties.SetName(table,"目录监测记录");
        site.ToolTip="与 catalog.json 的 Site 一致，限 1 至 64 位英文字母或数字。";
        interval.ToolTip="10 至 3600 秒。";
        retry.ToolTip="请求后台尽快重新检查所选目录，未运行的队列不会被启动。";
        stop.ToolTip="只停止选中的监测，保留历史和已读取的差集。";

        var body=new StackPanel{Margin=new Thickness(15,12,15,14)};
        Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var bar=new DockPanel{Margin=new Thickness(0,0,0,9)};
        DockPanel.SetDock(discovery,Dock.Right);bar.Children.Add(discovery);
        DockPanel.SetDock(refresh,Dock.Right);bar.Children.Add(refresh);bar.Children.Add(summary);body.Children.Add(bar);
        static TextBlock Caption(string text)=>new(){Text=text,VerticalAlignment=VerticalAlignment.Center,Foreground=Muted,
            Margin=new Thickness(0,0,8,0),FontSize=13};
        var form=new StackPanel();
        var pathRow=new DockPanel();
        pathRow.Children.Add(Caption("本机目录"));
        DockPanel.SetDock(browse,Dock.Right);pathRow.Children.Add(browse);pathRow.Children.Add(folder);
        form.Children.Add(pathRow);
        var settings=new WrapPanel{Margin=new Thickness(0,9,0,7)};
        settings.Children.Add(Caption("站点代号"));settings.Children.Add(site);
        settings.Children.Add(Caption("    主线间隔"));settings.Children.Add(interval);settings.Children.Add(Caption(" 秒"));
        settings.Children.Add(consent);settings.Children.Add(start);
        form.Children.Add(settings);
        form.Children.Add(new TextBlock{FontSize=13,Foreground=Muted,TextWrapping=TextWrapping.Wrap,
            Text="选择含 catalog.json 和详情文件的本机文件夹，代号须与索引中的 Site 一致。主线默认 300 秒，当日快线最长间隔 120 秒。不访问网站。"});
        body.Children.Add(new Border{Child=form,Padding=new Thickness(12,10,12,10),CornerRadius=new CornerRadius(7),
            Background=new SolidColorBrush(Color.FromRgb(245,249,251)),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromRgb(221,232,238))});
        var actions=new DockPanel{Margin=new Thickness(0,9,0,0)};
        DockPanel.SetDock(stop,Dock.Right);actions.Children.Add(stop);
        DockPanel.SetDock(retry,Dock.Right);actions.Children.Add(retry);
        status.VerticalAlignment=VerticalAlignment.Center;
        actions.Children.Add(status);body.Children.Add(actions);
        foreach(var (label,key,width) in new[]{("站点","Site",94),("监测状态","State",94),("主线成功","LastGood",135),
            ("失败次数","Failures",82),("下次检查","Due",135),("上次尝试","LastAttempt",135),("间隔（秒）","Interval",94),("目录","Folder",325)}){
            var binding=new Binding(key){Mode=BindingMode.OneWay};
            if(key is "LastGood" or "LastAttempt" or "Due")binding.Converter=new LocalStamp();
            table.Columns.Add(new DataGridTextColumn{Header=label,Binding=binding,Width=width,SortMemberPath=key});
        }
        table.FrozenColumnCount=1;
        var grid=new Grid();grid.Children.Add(table);grid.Children.Add(empty);body.Children.Add(grid);
        detail.Margin=new Thickness(1,8,0,0);body.Children.Add(detail);
        SizeChanged+=(_,_)=>table.Height=Math.Max(124,ActualHeight-285);
        table.SelectionChanged+=(_,_)=>ShowSelected();
        browse.Click+=(_,_)=>{
            var dialog=new OpenFolderDialog{Title="选择含 catalog.json 的本机目录",AddToRecent=false};
            if(dialog.ShowDialog(Window.GetWindow(this))==true)SetFolder(dialog.FolderName);
        };
        site.TextChanged+=(_,_)=>Buttons();interval.TextChanged+=(_,_)=>Buttons();
        consent.Checked+=(_,_)=>Buttons();consent.Unchecked+=(_,_)=>Buttons();
        discovery.Click+=(_,_)=>OpenDiscovery?.Invoke();
        refresh.Click+=async (_,_)=>await RefreshAsync();
        start.Click+=async (_,_)=>await Change("start");
        retry.Click+=async (_,_)=>await Change("retry");
        stop.Click+=async (_,_)=>await Change("stop");
        timer.Tick+=async (_,_)=>await RefreshAsync();
        IsVisibleChanged+=async (_,_)=>{
            if(IsVisible){timer.Start();await RefreshAsync();}
            else{timer.Stop();consent.IsChecked=false;}
        };
        Unloaded+=(_,_)=>timer.Stop();
        Note("选择目录并勾选确认后，才能开始监测。");
        ShowSelected();
    }

    public void SetFolder(string path){
        if(changing)return;
        consent.IsChecked=false;
        folder.Text="";folder.ToolTip=null;
        try{
            if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':')||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new ArgumentException("只接受本机磁盘上的目录。");
            folder.Text=Path.GetFullPath(path);folder.ToolTip=folder.Text;
            Note("已选目录。请核对站点和间隔，并勾选确认。");
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){
            Note("目录无效："+ex.Message,true);
        }
        Buttons();
    }
    void Note(string text,bool issue=false){status.Text=text;status.Foreground=issue?Warning:Muted;}
    string? StartBlock(){
        if(generation==null)return "请先点击右上角“启动已保存队列”，再刷新记录。";
        if(!canReceive)return "请切换至允许准备的队列模式，并解除准备暂停。";
        if(folder.Text.Length==0)return "请先选择本机目录。";
        var key=site.Text.Trim();
        if(key.Length is <1 or >64||!key.All(char.IsAsciiLetterOrDigit))return "站点代号限 1 至 64 位英文字母或数字。";
        if(!int.TryParse(interval.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n is <10 or >3600)
            return "监测间隔应为 10 至 3600 秒。";
        if(rows.Any(x=>x.Active&&(string.Equals(x.Site,key,StringComparison.OrdinalIgnoreCase)||
            string.Equals(Path.TrimEndingDirectorySeparator(x.Folder),Path.TrimEndingDirectorySeparator(folder.Text),StringComparison.OrdinalIgnoreCase))))
            return "此站点或目录已有有效监测，请先停止原监测。";
        return consent.IsChecked==true?null:"请先勾选“仅监测本机目录”。";
    }
    void Buttons(){
        var selected=table.SelectedItem as CatalogWatch;
        var reason=StartBlock();
        start.IsEnabled=!changing&&reason==null;
        start.ToolTip=reason??"仅保存本机目录的监测设置，实际检查由后台执行。";
        ToolTipService.SetShowOnDisabled(start,true);
        stop.IsEnabled=!changing&&selected?.Active==true;
        retry.IsEnabled=stop.IsEnabled&&generation.HasValue&&canReceive&&selected?.State is not ("读取中" or "等待");
        browse.IsEnabled=site.IsEnabled=interval.IsEnabled=consent.IsEnabled=!changing;
        refresh.IsEnabled=!changing&&!reading;
    }
    void ShowSelected(){
        if(table.SelectedItem is CatalogWatch item){
            detail.Text=$"{item.Site} · {item.State}   /   {item.Note}\n{item.Folder}\n上次尝试 {Stamp(item.LastAttempt)}   ·   最近成功 {Stamp(item.LastGood)}   ·   失败 {item.Failures} 次";
            detail.Foreground=item.Failures>0||item.State is "已暂停" or "部分失败" or "退避"?Warning:Muted;
        }else{
            detail.Text="停止监测后保留记录。关闭页面不会停止后台；全部停止后，旧监测不会自动恢复。";
            detail.Foreground=Muted;
        }
        Buttons();
    }

    void Display(CatalogWatch[] current,long? activeGeneration,bool allowed,long? preferred=null){
        bool changed=generation!=activeGeneration||allowed!=canReceive;
        if(generation.HasValue&&generation!=activeGeneration)consent.IsChecked=false;
        generation=activeGeneration;canReceive=allowed;
        var selected=preferred??(table.SelectedItem as CatalogWatch)?.Id;
        if(!rows.SequenceEqual(current)||table.ItemsSource==null){
            rows=current;
            table.ItemsSource=rows;
            table.SelectedItem=rows.FirstOrDefault(x=>x.Id==selected)??rows.FirstOrDefault();
        }else if(preferred.HasValue)table.SelectedItem=rows.FirstOrDefault(x=>x.Id==preferred);
        if(preferred.HasValue&&table.SelectedItem!=null)table.ScrollIntoView(table.SelectedItem);
        var active=rows.Count(x=>x.Active);
        var queue=!generation.HasValue?"队列已停止":canReceive?"本机队列已启用":"准备已暂停";
        summary.Text=$"{queue}   ·   有效 {active}   ·   保留 {rows.Length-active}   ·   {DateTime.Now:HH:mm:ss} 刷新";
        summary.Foreground=generation.HasValue?Teal:Muted;
        empty.Text=rows.Length==0?"还没有监测记录。选择目录后，点击“开始监测”。":"";
        if(!generation.HasValue)Note("请先启动已保存队列。本页不会启动队列。");
        else if(!canReceive)Note("当前模式不接收或准备已暂停。仍可停止监测。",true);
        else if(changed)Note("仅监测本机文件；无需保持本页打开。");
        ShowSelected();
    }
    static (CatalogWatch[] Rows,long? Generation,bool Allowed) Read(Store store){
        var control=store.Control();
        var allowed=control.Intent=="simulation"&&store.Dispatch().Receive&&!store.Pauses().Any(p=>p.Scope=="preparation"&&p.Paused);
        var records=store.CatalogWatches().OrderByDescending(x=>x.Active).ThenByDescending(x=>x.Id).ToArray();
        if(control!=store.Control())throw new InvalidOperationException("队列状态已变化，请刷新记录。");
        return (records,control.Intent=="simulation"?control.Generation:null,allowed);
    }
    async Task RefreshAsync(){
        if(reading||changing)return;
        reading=true;Buttons();
        int request=++ticket;
        try{
            var snapshot=await Task.Run(()=>{using var store=new Store(RuntimePaths.Database);return Read(store);});
            if(request==ticket)Display(snapshot.Rows,snapshot.Generation,snapshot.Allowed);
        }catch(Exception ex){
            if(request!=ticket)return;
            generation=null;rows=[];table.ItemsSource=null;consent.IsChecked=false;
            summary.Text="记录暂不可用";empty.Text="请刷新记录。";Note("读取失败："+ex.Message,true);
        }finally{reading=false;Buttons();}
    }
    async Task Change(string action){
        if(changing)return;
        var target=table.SelectedItem as CatalogWatch;
        if(action=="start"){
            if(StartBlock() is string reason){Note(reason,true);return;}
        }else if(target?.Active!=true)return;
        string directory=folder.Text,key=site.Text.Trim();
        int seconds=action=="start"?int.Parse(interval.Text,CultureInfo.InvariantCulture):0;
        var expected=generation;
        changing=true;ticket++;Buttons();
        Note("正在更新监测设置…");
        try{
            var result=await Task.Run(()=>{
                using var store=new Store(RuntimePaths.Database);
                if(!expected.HasValue||store.Control()!=("simulation",expected.Value))throw new InvalidOperationException("本机队列已停止或重新启动，请刷新。");
                long chosen;
                if(action=="start")chosen=store.WatchCatalog(directory,key,seconds,expected).Id;
                else{
                    chosen=target!.Id;
                    if(!(action=="stop"?store.StopCatalog(chosen):store.RetryCatalog(chosen)))
                        throw new InvalidOperationException(action=="retry"?"暂不可重试。请检查准备暂停或等待允许复核的时间。":"该监测已变化，请刷新后重试。");
                }
                return (Next:Read(store),Id:chosen);
            });
            consent.IsChecked=false;
            Display(result.Next.Rows,result.Next.Generation,result.Next.Allowed,result.Id);
            Note(action switch{"start"=>"已登记监测，等待后台检查目录。","stop"=>"已停止所选监测，历史记录仍保留。",_=>"已请求重试，请查看下次检查状态。"});
        }catch(Exception ex){Note("请核对当前记录："+ex.Message,true);}
        finally{changing=false;Buttons();}
    }
}
