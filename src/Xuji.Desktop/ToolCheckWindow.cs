using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class ToolCheckWindow:Window {
    readonly Button pick=new(){Content="临时选择 FFmpeg"};
    readonly Button refresh=new(){Content="重新核对"};
    readonly Button run=new(){Content="开始离线诊断",IsEnabled=false};
    readonly Button stop=new(){Content="取消诊断",IsEnabled=false};
    readonly CheckBox trust=new(){Content="我确认这两项工具来自可信来源，仅做离线诊断",IsEnabled=false,Margin=new Thickness(0,12,0,10)};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
    readonly TextBox tools=Display(),evidence=Display();
    static TextBox Display()=>new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(8),Margin=new Thickness(0,4,0,4)};
    ToolPair? current;
    string? selected;
    CancellationTokenSource? active;
    bool closeAfter;

    public ToolCheckWindow(){
        Title="本机媒体工具诊断";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(790,SystemParameters.WorkArea.Width);Height=Math.Min(695,SystemParameters.WorkArea.Height);
        MinWidth=Math.Min(490,Width);MinHeight=Math.Min(370,Height);
        var panel=new StackPanel{Margin=new Thickness(18)};
        panel.Children.Add(new TextBlock{Text="FFmpeg 与 ffprobe",FontSize=21,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(new TextBlock{Text="只核对手动指定的工具，不运行 PATH 搜索结果。确认后创建 1 秒合成片，验证编码、探测及双轨解码，随后回收临时片。最长 45 秒。不读取原媒体，不修改工具设置，不启动队列。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,10)});
        panel.Children.Add(new WrapPanel{Children={pick,refresh}});
        panel.Children.Add(tools);panel.Children.Add(trust);
        panel.Children.Add(new WrapPanel{Children={run,stop}});
        panel.Children.Add(status);
        panel.Children.Add(new TextBlock{Text="最近一次诊断 · 不代表平台验证结果",FontSize=16,FontWeight=FontWeights.SemiBold});
        panel.Children.Add(evidence);
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=panel};
        Loaded+=async (_,_)=>await Perform(false);
        refresh.Click+=async (_,_)=>await Perform(false);
        pick.Click+=async (_,_)=>{
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="指定可信工具目录中的 ffmpeg.exe",Filter="FFmpeg|ffmpeg.exe",CheckFileExists=true,DereferenceLinks=false};
            if(dialog.ShowDialog(this)!=true)return;
            selected=dialog.FileName;
            await Perform(false);
        };
        run.Click+=async (_,_)=>await Perform(true);
        trust.Checked+=(_,_)=>Controls();trust.Unchecked+=(_,_)=>Controls();
        stop.Click+=(_,_)=>Cancel();
        Closing+=(_,e)=>{
            if(active==null)return;
            closeAfter=true;e.Cancel=true;Cancel();
        };
    }
    void Cancel(){
        if(active==null)return;
        stop.IsEnabled=false;status.Text="正在取消并回收临时样片…";active.Cancel();
    }
    void Controls(){
        bool idle=active==null;
        pick.IsEnabled=refresh.IsEnabled=idle;
        stop.IsEnabled=!idle;
        trust.IsEnabled=idle&&current!=null;
        run.IsEnabled=trust.IsEnabled&&trust.IsChecked==true;
    }
    void ShowResult(ToolCheckResult? item){
        evidence.Text=item==null?"尚无诊断结果。":$"{item.Time.LocalDateTime:yyyy-MM-dd HH:mm:ss} · {item.StatusFor(current)} · {item.Stage}\n"+
            $"上次路径：{item.Pair.Encoder}\nFFmpeg：{item.EncoderVersion}    ffprobe：{item.ProbeVersion}\n"+
            (item.SampleHash==""?"":"样片 SHA-256："+item.SampleHash+"\n")+
            (item.Tracks==""?"":item.Tracks+"\n")+(item.Frames==0?"":$"双轨全片解码：{item.Frames} 帧\n")+
            (item.Pair==current?item.Advice:"历史记录仅供查阅，请核对当前工具后重新诊断。");
    }
    async Task Perform(bool execute){
        if(active!=null||execute&&!run.IsEnabled)return;
        var reviewed=current;
        using var stopWork=MediaWorkScope.Link();
        var token=stopWork.Token;
        active=stopWork;trust.IsChecked=false;Controls();
        status.Text=execute?"正在复核已确认的指纹…":"正在只读核对工具位置及 SHA-256…";
        if(!execute){current=null;tools.Text="";evidence.Text="";}
        try{
            if(execute){
                var progress=new Progress<string>(stage=>{if(active==stopWork&&!token.IsCancellationRequested)status.Text="诊断中 · "+stage;});
                var report=await Task.Run(async ()=>{
                    using var store=new Store(RuntimePaths.Database);
                    return await store.RunToolCheck(reviewed!,true,token,progress:progress);
                });
                ShowResult(report);
                status.Text=report.State+" · "+report.Stage+"。"+(report.State=="离线通过"?"未更改配置。":"再次执行前请重新核对。");
                if(report.State!="离线通过")current=null;
            }else{
                var result=await Task.Run(()=>{
                    using var store=new Store(RuntimePaths.Database);
                    return (Path:selected??store.ConfiguredEncoder(),Last:store.LastToolCheck());
                },token);
                ShowResult(result.Last);
                if(result.Path==null){
                    tools.Text="未指定工具。请临时选择可信的 ffmpeg.exe，同目录须有 ffprobe.exe。";
                    status.Text="未执行程序。临时选择仅用于本窗口。";return;
                }
                var probe=Path.Combine(Path.GetDirectoryName(result.Path)!,"ffprobe.exe");
                tools.Text=result.Path+"\n"+probe;
                var pair=await Task.Run(()=>Store.InspectToolPair(result.Path,probe,token),token);
                token.ThrowIfCancellationRequested();
                current=pair;
                tools.Text=$"FFmpeg：{pair.Encoder}\nSHA-256：{pair.EncoderHash}\nffprobe：{pair.Probe}\nSHA-256：{pair.ProbeHash}\n同目录依赖 {pair.Libraries} 项 · SHA-256：{pair.LibrariesHash}";
                ShowResult(result.Last);
                status.Text="尚未执行。指纹用于识别变化，不能证明工具来源，请自行核实。";
            }
        }catch(OperationCanceledException){current=null;status.Text="核对已取消，未确认通过。";}
        catch(Exception e){current=null;status.Text="未能核对，请检查路径、依赖及访问权限后重试："+e.Message;}
        finally{
            active=null;Controls();
            if(closeAfter)Close();
        }
    }
}
