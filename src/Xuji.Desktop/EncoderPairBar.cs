using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class EncoderPairBar:StackPanel {
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,FontSize=13};
    readonly ComboBox folders=new(){DisplayMemberPath=nameof(EncoderCandidate.Folder),MinWidth=80,VerticalContentAlignment=VerticalAlignment.Center};
    readonly Button use=new(){Content="信任并采用",Margin=new Thickness(6,0,0,0),Padding=new Thickness(8,4,8,4),
        ToolTip="核验所选文件格式和指纹，保存为本机工具。不会运行程序或启动队列。"};
    readonly Button refresh=new(){Content="重新检测",Margin=new Thickness(6,0,0,0),Padding=new Thickness(8,4,8,4)};
    CancellationTokenSource? operation;
    string? prior;
    public event RoutedEventHandler? Adopted;

    public EncoderPairBar(){
        var row=new DockPanel{Margin=new Thickness(0,4,0,0)};
        foreach(var button in new[]{refresh,use}){
            DockPanel.SetDock(button,Dock.Right);
            row.Children.Add(button);
        }
        row.Children.Add(folders);
        Children.Add(note);Children.Add(row);
        Loaded+=(_,_)=>RefreshPairs();
        Unloaded+=(_,_)=>operation?.Cancel();
        refresh.Click+=(_,_)=>RefreshPairs();
        use.Click+=(_,_)=>Run(true);
        folders.SelectionChanged+=(_,_)=>Enable();
    }
    public void RefreshPairs()=>Run(false);
    void Enable(){
        var item=folders.SelectedItem as EncoderCandidate;
        folders.ToolTip=item?.Folder;
        folders.IsEnabled=refresh.IsEnabled=operation==null;
        use.IsEnabled=operation==null&&item!=null&&!string.Equals(item.Encoder,prior,StringComparison.OrdinalIgnoreCase);
    }
    async void Run(bool adopt){
        if(!IsLoaded)return;
        var item=folders.SelectedItem as EncoderCandidate;
        if(adopt&&(operation!=null||item==null))return;
        operation?.Cancel();
        using var cts=new CancellationTokenSource();
        operation=cts;
        Enable();
        note.Text=adopt?"正在核验工具对和同目录依赖，不执行程序…":"正在查找本机同目录的 FFmpeg 和 ffprobe…";
        var expected=prior;
        try{
            if(adopt){
                var proof=await Task.Run(async ()=>{
                    using var db=new Store(RuntimePaths.Database);
                    return await db.AdoptEncoderPair(item!,expected,true,cts.Token);
                },cts.Token);
                if(cts.IsCancellationRequested)return;
                prior=proof.Encoder;
                note.Text="已采用 FFmpeg 与 ffprobe。未执行程序；如需实测，请到「环境与路径」选择媒体工具诊断。";
                note.ToolTip=$"SHA-256\nFFmpeg：{proof.EncoderHash}\nffprobe：{proof.ProbeHash}";
                Adopted?.Invoke(this,new RoutedEventArgs());
            }else{
                var result=await Task.Run(()=>{
                    using var db=new Store(RuntimePaths.Database);
                    string? saved=null;
                    db.ReadHome(()=>saved=db.ConfiguredEncoder());
                    return (saved,pairs:Store.DetectEncoderPairs(saved));
                },cts.Token);
                if(cts.IsCancellationRequested)return;
                prior=result.saved;
                folders.ItemsSource=result.pairs;
                folders.SelectedItem=result.pairs.FirstOrDefault();
                note.ToolTip=null;
                bool valid=result.pairs.Any(p=>string.Equals(p.Encoder,prior,StringComparison.OrdinalIgnoreCase));
                note.Text=valid?"已指定 FFmpeg 与 ffprobe。更换前请停止队列，仅采用可信目录。":
                    result.pairs.Length==0?"未发现配套 FFmpeg 与 ffprobe，请到「环境与路径」手动指定工具。":
                    (prior==null?"尚未设置":"原设置不可用")+$" · 找到 {result.pairs.Length} 组 FFmpeg 与 ffprobe。请核对目录再采用，不会自动运行。";
            }
        }catch(OperationCanceledException){}
        catch(Exception ex){
            if(cts.IsCancellationRequested)return;
            if(!adopt)folders.ItemsSource=null;
            note.Text=ex is BadImageFormatException?"工具格式异常，请重新选择可信的 Windows 工具对。":ex.Message;
        }finally{
            if(operation==cts){operation=null;Enable();}
        }
    }
}
