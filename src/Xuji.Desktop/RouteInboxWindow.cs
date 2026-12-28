using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class RouteInboxWindow:Window {
    readonly SourceRoute[] selection;
    readonly string workName="未匹配番名";
    readonly TextBox folder=new(){Name="RouteFolder",IsReadOnly=true};
    readonly TextBox tail=new(){Name="RouteTail",IsReadOnly=true};
    readonly Button chooseFolder=new(){Name="RouteChooseFolder",Content="选择投递目录"};
    readonly Button chooseTail=new(){Name="RouteChooseTail",Content="选择共用尾段"};
    readonly CheckBox consent=new(){Name="RouteConsent",IsChecked=false,Content="已核对集号，授权后台接收以上测试副本和尾段，均非旧系统文件或原始媒体。"};
    readonly CheckBox bind=new(){Name="RouteBind",IsChecked=false,Content="额外允许出片后模拟投稿（仅本机模拟平台）"};
    readonly Button arm=new(){Name="RouteArm",Content="确认并等待到件",IsEnabled=false,Padding=new Thickness(14,6,14,6)};
    readonly Button close=new(){Name="RouteClose",Content="关闭",IsCancel=true,Padding=new Thickness(14,6,14,6)};
    readonly TextBlock status=new(){Name="RouteStatus",TextWrapping=TextWrapping.Wrap};
    long generation;
    bool eligible,mayBind,busy;
    string? pathIssue;

    public RouteInboxWindow(SourceRoute[] routes){
        selection=routes.OrderBy(r=>r.Episode).ToArray();
        Title="按集投递 · 离线批量收件";
        Width=930;Height=610;MinWidth=660;MinHeight=480;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel{Margin=new Thickness(16)};
        var title=new TextBlock{FontSize=18,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,6),
            TextTrimming=TextTrimming.CharacterEllipsis};
        title.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=title});
        var help=new TextBlock{Text="仅等待下表指定文件，不联网、不下载。请将测试副本复制完成后，再按本地集号改成表中完整文件名。停止离线队列会使未交接的等待失效。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
        var head=new StackPanel{Children={title,help}};
        DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var foot=new StackPanel();
        foreach(var (pick,path) in new[]{(chooseFolder,folder),(chooseTail,tail)}){
            pick.MinWidth=118;pick.Padding=new Thickness(8,4,8,4);pick.Margin=new Thickness(0,0,8,0);
            path.VerticalContentAlignment=VerticalAlignment.Center;
            path.SetBinding(ToolTipProperty,new Binding(nameof(TextBox.Text)){Source=path});
            path.TextChanged+=(_,_)=>{consent.IsChecked=bind.IsChecked=false;Controls();};
            foot.Children.Add(new DockPanel{Margin=new Thickness(0,8,0,0),Children={pick,path}});
        }
        bind.Margin=consent.Margin=new Thickness(0,9,0,0);
        foot.Children.Add(consent);foot.Children.Add(bind);
        foot.Children.Add(new ScrollViewer{MaxHeight=72,Margin=new Thickness(0,10,0,8),Content=status,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        close.Margin=new Thickness(10,0,0,0);
        foot.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Children={arm,close}});
        DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var grid=new DataGrid{Name="RouteRows",IsReadOnly=true,CanUserAddRows=false,AutoGenerateColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single};
        var labels=new Style(typeof(TextBlock));
        labels.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        labels.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(TextBlock.Text)){RelativeSource=RelativeSource.Self}));
        labels.Setters.Add(new Setter(MarginProperty,new Thickness(5,0,5,0)));
        labels.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        foreach(var (caption,key,width) in new[]{("本地集","Episode",65),("上游集","Upstream",65),("番名","Title",158),
            ("来源","Provider",128),("线路","Line",108),("预期文件名","Filename",268)}){
            grid.Columns.Add(new DataGridTextColumn{Header=caption,Binding=new Binding(key),ElementStyle=labels,
                Width=new DataGridLength(width,DataGridLengthUnitType.Star),MinWidth=key switch{
                    "Episode" or "Upstream"=>64,"Title"=>108,"Filename"=>150,_=>75}});
        }
        grid.ItemsSource=selection.Select(r=>new{
            r.Episode,Upstream=r.Original==0?"—":r.Original.ToString(),r.Title,r.Provider,
            Line=string.IsNullOrEmpty(r.Line)?"—":r.Line,
            Filename=InboxItem.NameFor(new DiscoveryEpisode(r.Source,r.Show,r.Season,r.Episode,"",default))
        }).ToArray();
        root.Children.Add(grid);Content=root;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{grid,folder,tail,chooseFolder,chooseTail,consent,bind,arm,status,close})RegisterName(e.Name,e);
        chooseFolder.Click+=(_,_)=>Choose(true);
        chooseTail.Click+=(_,_)=>Choose(false);
        consent.Checked+=(_,_)=>Controls();
        consent.Unchecked+=(_,_)=>{bind.IsChecked=false;Controls();};
        arm.Click+=async (_,_)=>await Enroll();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        title.Text="核对待收件清单";
        Controls();
        if(selection.Length is <1 or >200||selection.Select(r=>(r.Show,r.Season)).Distinct().Count()!=1||
            selection.Select(r=>r.Episode).Distinct().Count()!=selection.Length){
            status.Text="请返回选择同一番季的 1 至 200 个不同集号。";return;
        }
        var first=selection[0];
        title.Text=$"第 {first.Season} 季 · 共 {selection.Length} 集 · {first.Title}";
        try{
            using var db=new Store(RuntimePaths.Database);
            workName=WorkNames.Read(db).ForShow(first.Show,first.Title);
            title.Text=$"第 {first.Season} 季 · 共 {selection.Length} 集 · {workName}";
            var state=db.Control();
            generation=state.Generation;
            eligible=state.Intent=="simulation"&&db.Dispatch().Receive;
            mayBind=eligible&&db.Dispatch().Upload&&db.CanRunScope("upload",first.Show)&&db.Shows().Any(x=>x.Id==first.Show&&x.Upload);
            status.Text=!eligible?"当前队列未运行或模式不接收。请先在主窗口启动离线接收，再重新选择分集。":
                "登记时将复核来源、缺集和授权。"+(mayBind?"默认只接收和出片。":"未开启模拟投稿权限或当前模式仅准备。");
        }catch(Exception ex){eligible=false;status.Text="无法核对队列："+ex.Message;}
        Controls();
    }
    void Controls(){
        chooseFolder.IsEnabled=chooseTail.IsEnabled=eligible&&!busy;
        bool chosen=eligible&&!busy&&folder.Text.Length>0&&tail.Text.Length>0;
        var issue=chosen?Store.InboxLayoutIssue(RuntimePaths.Database,folder.Text,tail.Text):null;
        if(issue!=null)status.Text=issue;
        else if(pathIssue!=null&&status.Text==pathIssue)status.Text="请核对收件和尾段路径后重新授权。";
        pathIssue=issue;
        consent.IsEnabled=chosen&&issue==null;
        arm.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        bind.IsEnabled=mayBind&&arm.IsEnabled;
        close.IsEnabled=!busy;
    }
    void Choose(bool directory){
        try{
            if(directory){
                var picker=new OpenFolderDialog{Title="选择独立的本机测试投递目录",AddToRecent=false,DereferenceLinks=false};
                if(picker.ShowDialog(this)==true)folder.Text=ShelfFiles.Folder(picker.FolderName);
            }else{
                var picker=new OpenFileDialog{Title="选择本机测试尾段",Filter="尾段 MP4|*.mp4",AddToRecent=false,DereferenceLinks=false};
                if(picker.ShowDialog(this)==true)tail.Text=ShelfFiles.Sample(Path.GetDirectoryName(picker.FileName)!,Path.GetFileName(picker.FileName));
            }
        }catch(Exception ex){(directory?folder:tail).Clear();status.Text="未选用："+ex.Message;}
    }
    async Task Enroll(){
        if(busy||!arm.IsEnabled||consent.IsChecked!=true)return;
        var root=folder.Text;var ending=tail.Text;
        bool simulate=bind.IsEnabled&&bind.IsChecked==true;
        var action=simulate?"出片后允许本机模拟投稿":"仅接收和出片，不投稿";
        var prompt=$"{workName} · 第 {selection[0].Season} 季，共 {selection.Length} 集\n目录：{root}\n尾段：{ending}\n{action}。确认登记这批等待？";
        if(MessageBox.Show(this,prompt,"确认离线收件",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        busy=true;Controls();status.Text="正在核对尾段、来源和接收条件…";
        try{
            var ids=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return db.WatchSourceInbox(selection,root,ending,simulate,generation);
            });
            eligible=false;
            status.Text=$"已登记 {ids.Length} 集，{action}。请到“批量收件”查看进度或撤销等待。任务号：{string.Join("、",ids)}";
        }catch(Exception ex){status.Text="未登记："+ex.Message+" 如队列或分集已变化，请返回重新选择。";}
        finally{busy=false;consent.IsChecked=bind.IsChecked=false;Controls();}
    }
}
