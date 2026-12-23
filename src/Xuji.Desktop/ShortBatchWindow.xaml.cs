using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class ShortBatchWindow : Window {
    string[] sources=[];
    string tail="",folder="";
    ShortBatchPlan? plan;
    CancellationTokenSource? pending;

    public ShortBatchWindow(){
        InitializeComponent();
        MediaSurface.Highlight(PreviewButton);MediaSurface.Highlight(QueueButton);
        SizeChanged+=(_,_)=>BatchOptions.MaxHeight=Math.Clamp(ActualHeight-335,154,330);
        foreach(var column in Lines.Columns.OfType<DataGridTextColumn>())
            if(column.Binding is System.Windows.Data.Binding {Path.Path:{} path})column.ElementStyle=MediaSurface.Cell(path);
        System.Windows.Automation.AutomationProperties.SetName(Timeline,"时间线配方");
        System.Windows.Automation.AutomationProperties.SetName(Prefix,"投稿名前缀");
        Timeline.ItemsSource=Enum.GetValues<TimelineRecipe>().Select(x=>x.Name());
        Timeline.SelectedIndex=0;
        Timeline.SelectionChanged+=(_,_)=>{
            Reset();
            Ending.ToolTip=null;
            Ending.Text="为本配方重新指定尾段";tail="";
            ConfirmTimeline.Visibility=Current==TimelineRecipe.Short?Visibility.Collapsed:Visibility.Visible;
            ConfirmTimeline.Content=$"本批明确使用「{Current.Name()}」及以上尾段，不设为默认。";
            PreviewButton.Content="预览"+Current.Name();
        };
        Rights.Checked+=(_,_)=>UpdateConfirmation();
        Rights.Unchecked+=(_,_)=>UpdateConfirmation();
        ConfirmTimeline.Checked+=(_,_)=>UpdateConfirmation();
        ConfirmTimeline.Unchecked+=(_,_)=>UpdateConfirmation();
        Closing+=(_,e)=>{if(pending!=null){pending.Cancel();e.Cancel=true;}};
    }
    TimelineRecipe Current=>(TimelineRecipe)Timeline.SelectedIndex;
    bool Confirmed=>Rights.IsChecked==true&&(Current==TimelineRecipe.Short||ConfirmTimeline.IsChecked==true);
    void UpdateConfirmation()=>QueueButton.IsEnabled=pending==null&&plan!=null&&Confirmed;
    void Reset(){
        ConfirmTimeline.IsChecked=false;
        plan=null;Lines.ItemsSource=null;QueueButton.IsEnabled=false;Rights.IsChecked=false;
        Notice.Text="先预览核对每集，再确认入队。";
    }
    void PrefixChanged(object sender,TextChangedEventArgs e){if(IsInitialized)Reset();}
    static OpenFileDialog Pick(bool many)=>new(){Multiselect=many,Filter="本机授权样片|*.mp4",AddToRecent=false,
        InitialDirectory=many?MediaToolDefaults.Folder(false):"",
        Title=many?"选择同一番季的正片":"选择本配方尾段"};
    void PickInputs(object sender,RoutedEventArgs e){
        var picker=Pick(true);
        if(picker.ShowDialog(this)==true){
            ChooseInputs(picker.FileNames);
        }
    }
    public void SetBatchFiles(string[] inputs,string ending,string destination){
        if(pending!=null||inputs.Length==0)throw new InvalidOperationException("请先结束核对并选择正片。");
        ChooseInputs(inputs.ToArray());
        Ending.ToolTip=Ending.Text=tail=ending;
        Target.ToolTip=Target.Text=folder=destination;
    }
    void ChooseInputs(string[] inputs){
            Reset();sources=inputs;
            Sources.Text=$"{sources.Length} 个文件 · {sources[0]}";
            Sources.ToolTip=string.Join(Environment.NewLine,sources);
    }
    void PickTail(object sender,RoutedEventArgs e){
        var picker=Pick(false);
        if(picker.ShowDialog(this)==true){Reset();Ending.ToolTip=Ending.Text=tail=picker.FileName;}
    }
    void PickFolder(object sender,RoutedEventArgs e){
        var picker=new OpenFolderDialog{Title="选择独立输出目录",InitialDirectory=MediaToolDefaults.Folder(true),AddToRecent=false};
        if(picker.ShowDialog(this)==true){Reset();Target.ToolTip=Target.Text=folder=picker.FolderName;}
    }
    async void PreviewClick(object sender,RoutedEventArgs e)=>await Execute(false);
    async void QueueClick(object sender,RoutedEventArgs e)=>await Execute(true);
    void CancelClick(object sender,RoutedEventArgs e)=>pending?.Cancel();
    void Dismiss(object sender,RoutedEventArgs e)=>Close();
    async Task Execute(bool enqueue){
        if(pending!=null)return;
        if(sources.Length==0||tail==""||folder==""){Notice.Text="请选择正片、尾段和独立输出目录。";return;}
        if(enqueue&&(plan==null||!Confirmed)){Notice.Text="请先预览并勾选授权确认。";return;}
        if(!enqueue)Reset();
        var prefix=Prefix.Text;var selected=Current;
        using var work=pending=MediaWorkScope.Link();
        Settings.IsEnabled=ConfirmTimeline.IsEnabled=Rights.IsEnabled=PreviewButton.IsEnabled=QueueButton.IsEnabled=false;
        CancelButton.IsEnabled=true;
        Notice.Text=enqueue?"正在复核输入指纹与输出路径…":"正在读取帧率、音轨和文件指纹…";
        try{
            if(!enqueue){
                plan=await Task.Run(async ()=>{
                    using var store=new Store(RuntimePaths.Database);
                    return await store.PreviewShortBatch(sources,tail,folder,prefix,work.Token,selected);
                });
                Lines.ItemsSource=plan.Lines;
                Notice.Text=$"{selected.Name()} · {plan.Lines.Count} 集 · 尾段 {plan.TailMedia.Duration:F1} 秒 · "+
                    plan.Recipe.Description();
            }else{
                var snapshot=plan!;
                var ids=await Task.Run(async ()=>{
                    using var store=new Store(RuntimePaths.Database);
                    return await store.QueueShortBatch(snapshot,true,work.Token,selected);
                });
                plan=null;ConfirmTimeline.IsChecked=Rights.IsChecked=false;
                Notice.Text=$"已入队 {ids.Length} 集，首个任务 #{ids[0]}。关闭窗口后，到“本地队列设置”启动已保存的离线队列。";
            }
        }catch(OperationCanceledException){Reset();Notice.Text="已取消，请重新预览。";}
        catch(Exception ex){Reset();Notice.Text="未完成："+ex.Message.Split('\n')[0];}
        finally{
            pending=null;Settings.IsEnabled=ConfirmTimeline.IsEnabled=Rights.IsEnabled=PreviewButton.IsEnabled=true;
            UpdateConfirmation();CancelButton.IsEnabled=false;
        }
    }
}
