using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class WeekLabWindow:Window {
    readonly TextBox encoder=new(){Name="WeekLabEncoder",Padding=new Thickness(7,5,7,5),
        VerticalContentAlignment=VerticalAlignment.Center,ToolTip="可信本机 ffmpeg.exe 的完整路径，ffprobe.exe 须在同一目录。"};
    readonly CheckBox consent=Choice("Consent","我信任这对工具，同意在独立临时库中处理两份合成片。");
    readonly CheckBox simulate=Choice("Simulate","额外允许《星港》出片后模拟投稿并回查；《云帆》只出片。");
    readonly Button pick=ButtonFor("Pick","选择 FFmpeg…"),start=ButtonFor("Start","开始演练"),
        cancel=ButtonFor("Cancel","取消演练"),open=ButtonFor("Open","打开结果目录"),
        export=ButtonFor("Export","导出报告…"),close=ButtonFor("Close","关闭");
    readonly TextBlock status=Label("Status"),summary=Label("Summary");
    readonly ProgressBar busy=new(){Height=3,Visibility=Visibility.Hidden};
    readonly DataGrid rows=new(){Name="WeekLabRows",AutoGenerateColumns=false,IsReadOnly=true,
        CanUserAddRows=false,CanUserReorderColumns=false,CanUserSortColumns=false,
        SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,
        GridLinesVisibility=DataGridGridLinesVisibility.None,AlternatingRowBackground=Brushes.AliceBlue,
        Background=Brushes.White,BorderBrush=Brushes.LightSteelBlue,ColumnHeaderHeight=30,MinRowHeight=30};
    readonly ObservableCollection<WeekLabStep> trail=[];
    WeekLabResult? result;
    CancellationTokenSource? pending;
    bool exporting,closeAfter,closed;
    string worker=Path.Combine(AppContext.BaseDirectory,"worker","Xuji.Worker.exe");
    public string WorkerPath {
        get=>worker;
        set{
            if(worker==value||pending!=null||result!=null)return;
            worker=value;Reset();
        }
    }
    static TextBlock Label(string name)=>new(){Name="WeekLab"+name,TextWrapping=TextWrapping.Wrap};
    static Button ButtonFor(string key,string label)=>new(){Name="WeekLab"+key,Content=label,
        Padding=new Thickness(14,6,14,6),Margin=new Thickness(0,3,8,3)};
    static CheckBox Choice(string key,string label)=>new(){Name="WeekLab"+key,IsChecked=false,
        Content=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,6,0,3)};

    public WeekLabWindow(){
        Title="整周追番 · 离线演练";
        Width=Math.Min(970,SystemParameters.WorkArea.Width);Height=Math.Min(680,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(720,Width);MinHeight=Math.Min(510,Height);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var el in new FrameworkElement[]{pick,encoder,consent,simulate,start,cancel,open,export,close,summary,status,rows})
            RegisterName(el.Name,el);
        var root=new DockPanel{Margin=new Thickness(18,14,18,14)};Content=root;
        void Put(UIElement el,Dock side=Dock.Top){DockPanel.SetDock(el,side);root.Children.Add(el);}
        var heading=new StackPanel();
        heading.Children.Add(new TextBlock{Text="整周收件演练   /   星港与云帆 · 第 3 集",
            FontSize=20,FontWeight=FontWeights.SemiBold,Foreground=Brushes.MidnightBlue});
        heading.Children.Add(new TextBlock{Margin=new Thickness(0,6,0,0),TextWrapping=TextWrapping.Wrap,
            Text="用内置快照联搜、核对缺集，再用合成片分批交接和拼接。不连接网站，不登录账号，不使用当前番库的媒体。"});
        heading.Children.Add(new TextBlock{Margin=new Thickness(0,4,0,0),TextWrapping=TextWrapping.Wrap,
            Text="演练使用独立目录，正式版保存在出片盘。结束后关闭演练后台，保留测试库和样片供核对。"});
        Put(new Border{Background=Brushes.AliceBlue,CornerRadius=new CornerRadius(8),Padding=new Thickness(14,10,14,10),
            Margin=new Thickness(0,0,0,10),Child=heading});
        Put(new DockPanel{Children={pick,encoder}});
        Put(consent);Put(simulate);
        summary.Margin=new Thickness(0,10,0,7);summary.FontWeight=FontWeights.SemiBold;
        Put(summary);
        Put(new WrapPanel{Margin=new Thickness(0,5,0,0),Children={start,cancel,open,export,close}},Dock.Bottom);
        status.Margin=new Thickness(0,7,0,0);
        Put(new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=64},Dock.Bottom);
        Put(busy,Dock.Bottom);
        void Column(string label,string field,DataGridLength width){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(6,5,6,5)));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
            rows.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(field),Width=width,ElementStyle=style});
        }
        Column("阶段",nameof(WeekLabStep.Stage),138);
        Column("番剧",nameof(WeekLabStep.Show),115);
        // The rehearsal uses its own isolated library. Never look up its keys
        // in the user's account. The step contains the verified title first.
        ((DataGridTextColumn)rows.Columns[1]).Binding=new Binding{Mode=BindingMode.OneWay,
            Converter=new SourceUi.Display<WeekLabStep>(step=>step.Show==""?"全部":
                step.Detail.IndexOf(" · ",StringComparison.Ordinal) is >0 and var split?step.Detail[..split]:"演练作品")};
        Column("核对结果",nameof(WeekLabStep.Detail),new DataGridLength(1,DataGridLengthUnitType.Star));
        rows.FrozenColumnCount=1;
        rows.ItemsSource=trail;
        root.Children.Add(rows);
        encoder.Text=ReadDefault();
        encoder.TextChanged+=(_,_)=>Reset();
        consent.Checked+=(_,_)=>Controls();
        consent.Unchecked+=(_,_)=>{simulate.IsChecked=false;Controls();};
        simulate.Checked+=(_,_)=>{if(!simulate.IsEnabled)simulate.IsChecked=false;Controls();};
        simulate.Unchecked+=(_,_)=>Controls();
        pick.Click+=(_,_)=>Pick();
        start.Click+=async (_,_)=>await Run();
        cancel.Click+=(_,_)=>Cancel();
        export.Click+=async (_,_)=>await Export();
        open.Click+=(_,_)=>OpenFolder();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{
            if(pending==null&&!exporting)return;
            closeAfter=true;e.Cancel=true;
            if(exporting)status.Text="正在保存报告，完成后关闭。";else Cancel();
        };
        Closed+=(_,_)=>closed=true;
        Reset();
    }

    // Store.ConfiguredEncoder lazily creates the settings table. The lab must never
    // initialise or change the current workspace, even if it has no settings yet.
    static string ReadDefault(){
        try{
            var file=RuntimePaths.Database;
            if(!File.Exists(file))return "";
            _=Store.InstalledVersion;
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=1}.ToString());
            db.Open();
            using var q=db.CreateCommand();
            q.CommandText="PRAGMA trusted_schema=OFF;SELECT encoder FROM tool_settings WHERE id=1";
            return q.ExecuteScalar() as string??"";
        }catch(Exception){return "";}
    }

    string? Issue(){
        try{
            if(!EnvironmentCheck.Pair(encoder.Text))
                return "请选择可信的本机 ffmpeg.exe，确认同目录有 ffprobe.exe。只在本窗口使用，不保存设置。";
            if(!File.Exists(worker))return "缺少演练后台，请使用包含独立后台的完整发布目录。";
            return null;
        }catch(Exception){return "请核对本机工具的完整路径。";}
    }
    void Reset(){
        if(pending!=null||result!=null||closed)return;
        consent.IsChecked=simulate.IsChecked=false;
        status.Text=Issue()??"工具已定位。请核对来源并确认演练范围；默认只出片。";
        Controls();
    }
    void Controls(){
        bool idle=pending==null&&!exporting&&!closed;
        bool edit=idle&&result==null;
        pick.IsEnabled=encoder.IsEnabled=edit;
        consent.IsEnabled=edit&&Issue()==null;
        start.IsEnabled=simulate.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        cancel.IsEnabled=pending is {IsCancellationRequested:false};
        close.IsEnabled=idle;
        open.IsEnabled=export.IsEnabled=idle&&result!=null;
        busy.IsIndeterminate=pending!=null||exporting;
        busy.Visibility=busy.IsIndeterminate?Visibility.Visible:Visibility.Hidden;
        if(edit)summary.Text=simulate.IsEnabled&&simulate.IsChecked==true?
            "计划：两份成片 · 仅星港模拟投稿 · 无线上操作":"计划：两份成片 · 不模拟投稿";
    }
    void Pick(){
        if(!pick.IsEnabled)return;
        try{
            var dialog=new OpenFileDialog{Title="选择本机可信的 ffmpeg.exe",Filter="FFmpeg|ffmpeg.exe",
                CheckFileExists=true,AddToRecent=false,DereferenceLinks=false};
            if(dialog.ShowDialog(this)==true){encoder.Text=dialog.FileName;Reset();}
        }catch(Exception){Reset();status.Text="选择失败，请检查文件路径和读取权限。";}
    }
    void Cancel(){
        if(pending==null||pending.IsCancellationRequested)return;
        pending.Cancel();Controls();
        status.Text="正在取消演练，等待本次后台退出…";
    }
    async Task Run(){
        if(pending!=null||result!=null||!start.IsEnabled||consent.IsChecked!=true)return;
        if(Issue()!=null){Reset();return;}
        using var work=MediaWorkScope.Link();
        var path=encoder.Text;
        bool allow=simulate.IsEnabled&&simulate.IsChecked==true;
        pending=work;Controls();
        trail.Clear();
        summary.Text=allow?"演练中 · 仅星港模拟投稿":"演练中 · 只出片";
        status.Text="正在准备独立测试库…";
        var progress=new Progress<WeekLabStep>(step=>{
            if(pending!=work||closed||work.IsCancellationRequested)return;
            trail.Add(step);rows.ScrollIntoView(step);
            status.Text=step.Stage+" · "+step.Detail;
        });
        try{
            var done=await WeekLab.RunAsync(worker,path,allow,progress,work.Token);
            result=done;
            rows.ItemsSource=done.Steps;
            if(done.Steps.Length>0)rows.ScrollIntoView(done.Steps[^1]);
            summary.Text=$"完成 · {done.Clips.Length} 份成片 · "+(done.Simulated?"仅星港模拟投稿并回查":"未模拟投稿")+" · 演练后台已停";
            status.Text="已保留结果，可打开目录或导出报告。要重新演练，请关闭后重开此窗口。"+Environment.NewLine+done.Root;
        }catch(OperationCanceledException){
            status.Text="演练已取消。临时文件可能已保留，再次开始将使用新库。";
        }catch(Exception ex){
            status.Text="演练未完成。"+(ex is InvalidOperationException or InvalidDataException?ex.Message:
                "请核对媒体工具、独立后台、磁盘空间和本机临时目录权限。")+" 请核对步骤后重新确认。";
        }finally{
            consent.IsChecked=simulate.IsChecked=false;
            pending=null;Controls();
            if(closeAfter)Close();
        }
    }
    void OpenFolder(){
        if(!open.IsEnabled||result==null)return;
        try{
            var directory=ShelfFiles.Folder(result.Root);
            using var shell=Process.Start(new ProcessStartInfo(directory){UseShellExecute=true});
        }catch(Exception){status.Text="结果目录不可用，请检查目录是否已移动或权限发生变化。";}
    }
    async Task Export(){
        if(!export.IsEnabled||result is not {} done)return;
        exporting=true;Controls();
        try{
            var dialog=new SaveFileDialog{Title="导出演练报告（不覆盖原文件）",DefaultExt=".csv",Filter="CSV 文件|*.csv",
                FileName=$"整周演练-{DateTime.Now:yyyyMMdd-HHmmss}.csv",OverwritePrompt=false,AddToRecent=false,DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=true){status.Text="已取消导出。";return;}
            var path=dialog.FileName;
            status.Text="正在核对结果并导出报告…";
            await Task.Run(()=>WeekLabReport.Export(path,done));
            status.Text="已导出离线演练报告，未写入当前番库。";
        }catch(Exception){status.Text="报告未导出。请核对成片是否完整，并选择本机可写目录下的新 CSV 文件名。";}
        finally{exporting=false;Controls();if(closeAfter)Close();}
    }
}

