using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class CreatorCutWindow:Window {
    internal bool ReturnToPicker {get;init;}
    public string? FinishedFile {get;private set;}
    readonly TextBox input=Box("Source"),tail=Box("Tail"),output=Box("Output"),tool=Box("Encoder"),
        start=Box("Start"),end=Box("End");
    readonly ComboBox quality=new(){Name="CutCrf",Width=132,ItemsSource=new object[]{"自动 24–26",24,25,26,18,20,22,28},SelectedIndex=0};
    readonly ComboBox speed=new(){Name="CutSpeed",Width=120,ItemsSource=Enum.GetValues<RenderSpeed>().Select(s=>s.Label()).ToArray(),
        SelectedIndex=0,Margin=new Thickness(8,0,0,0),ToolTip="本次显卡编码的速度。长期默认值可在出片设置中修改。"};
    readonly ComboBox coding=new(){Name="CutRoute",Width=216,ItemsSource=new[]{"NVIDIA NVENC 显卡 · CQ","CPU x264 · CRF"},SelectedIndex=0};
    readonly CheckBox consent=new(){Name="CutConsent",Margin=new Thickness(0,10,0,8),
        Content=new TextBlock{Text="我有权编辑所选素材，且已核对时间范围、输出位置和媒体工具来源。",TextWrapping=TextWrapping.Wrap}};
    readonly Button run=Btn("Run","开始出片"),cancel=Btn("Cancel","取消处理"),
        folder=Btn("Folder","打开输出文件夹"),copy=Btn("Copy","复制成片路径"),use=Btn("Use","回到选片");
    readonly StackPanel fields=new();
    readonly ProgressBar progress=new(){Height=4,Margin=new Thickness(0,5,0,6),Visibility=Visibility.Collapsed,Foreground=MediaSurface.Primary};
    readonly TextBlock status=Note(""),summary=Note("");
    CancellationTokenSource? active;
    string? rendered;
    readonly ComboBox mode=new(){Name="CutTimeMode",Width=119,ItemsSource=new[]{"保留区间","去掉头尾"},SelectedIndex=0};
    readonly TextBlock inputInfo=Note(""),tailInfo=Note(""),expected=Note(""),leftTitle=Note("开始"),rightTitle=Note("结束");
    readonly Button sourceFolder=Btn("SourceFolder","位置"),tailFolder=Btn("TailFolder","位置"),
        inspect=Btn("Inspect","重新读取"),resetRange=Btn("Full","完整正片"),first30=Btn("First30","前 30 秒"),
        trim90=Btn("Trim90","各去 90 秒");
    readonly Grid timeline=new(){Name="CutTimeline",Height=8,Margin=new Thickness(0,8,0,4),ClipToBounds=true};
    readonly TextBlock rangeHint=Note("");
    CancellationTokenSource? checking;
    MediaCutInfo? sourceInfo,endingInfo;
    string trusted="",problem="";
    bool batching,closed,trimMode;
    static string ShortTime(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
    static void Named(FrameworkElement element,string label)=>System.Windows.Automation.AutomationProperties.SetName(element,label);


    static TextBox Box(string id)=>new(){Name="Cut"+id,Padding=new Thickness(5,4,5,4),
        VerticalContentAlignment=VerticalAlignment.Center,IsUndoEnabled=false};
    static Button Btn(string id,string title)=>new(){Name="Cut"+id,Content=title,
        Padding=new Thickness(12,5,12,5),Margin=new Thickness(5,2,0,2)};
    static TextBlock Note(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5),
        FontSize=13,Foreground=MediaSurface.Muted,VerticalAlignment=VerticalAlignment.Center};

    public CreatorCutWindow(string source="",string encoder=""){
        Title="序集 · 剪辑与拼接";
        Width=868;Height=Math.Min(805,SystemParameters.WorkArea.Height-26);MinWidth=580;MinHeight=498;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        MediaSurface.Setup(this);
        MediaSurface.Highlight(run);MediaSurface.Highlight(use);
        var page=new DockPanel{Margin=new Thickness(14),MaxWidth=1040,VerticalAlignment=VerticalAlignment.Center};
        var actions=new StackPanel{Margin=new Thickness(0,6,0,0)};
        DockPanel.SetDock(actions,Dock.Bottom);page.Children.Add(actions);
        page.Children.Add(new ScrollViewer{Content=fields,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=page;
        StackPanel Group(string title,string glyph,UIElement? action=null){
            var panel=new StackPanel();
            var top=new DockPanel();
            if(action!=null){DockPanel.SetDock(action,Dock.Right);top.Children.Add(action);}
            var heading=MediaSurface.Heading(title,glyph);heading.VerticalAlignment=VerticalAlignment.Center;
            top.Children.Add(heading);panel.Children.Add(top);
            var card=MediaSurface.Card(panel,14);
            card.Margin=new Thickness(0,fields.Children.Count==0?0:10,0,0);
            fields.Children.Add(card);return panel;
        }
        void Row(StackPanel parent,string title,FrameworkElement editor,params Button[] buttons){
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            row.Children.Add(new Label{Content=title,Target=editor,Width=87,Padding=new Thickness(0),
                VerticalAlignment=VerticalAlignment.Center,Foreground=MediaSurface.Ink});
            if(editor is TextBox box){
                box.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=box});
                box.HorizontalScrollBarVisibility=ScrollBarVisibility.Hidden;
                void ShowName(){if(!box.IsKeyboardFocusWithin)box.ScrollToHorizontalOffset(box.ExtentWidth);}
                box.SizeChanged+=(_,_)=>ShowName();
                box.LostKeyboardFocus+=(_,_)=>ShowName();
                box.TextChanged+=(_,_)=>{if(!box.IsKeyboardFocusWithin)box.CaretIndex=box.Text.Length;};
            }
            foreach(var button in buttons.Reverse()){
                DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
            }
            row.Children.Add(editor);
            parent.Children.Add(row);
        }
        Button Pick(TextBox box,string title,bool executable=false){
            var button=Btn(box.Name+"Pick","选择…");
            Named(button,title);
            button.Click+=(_,_)=>{
                var dialog=new OpenFileDialog{Title=title,AddToRecent=false,DereferenceLinks=false,
                    Filter=executable?"FFmpeg 程序|ffmpeg.exe":"MP4 视频|*.mp4",CheckFileExists=true};
                if(box==input)dialog.InitialDirectory=MediaToolDefaults.Folder(false);
                if(dialog.ShowDialog(this)!=true)return;
                if(executable)trusted=dialog.FileName;
                if(box.Text==dialog.FileName)BeginProbe(true);else box.Text=dialog.FileName;
            };
            return button;
        }
        input.Text=source;trusted=MediaToolDefaults.Encoder();
        tool.Text=string.IsNullOrWhiteSpace(encoder)?trusted:encoder;
        var media=Group("正片与尾段","\uE714",inspect);
        inputInfo.Name="CutSourceInfo";tailInfo.Name="CutTailInfo";expected.Name="CutExpected";
        foreach(var text in new[]{inputInfo,tailInfo})text.Margin=new Thickness(0,1,0,5);
        Named(sourceFolder,"打开原片所在文件夹");Named(tailFolder,"打开尾段所在文件夹");
        sourceFolder.ToolTip="打开原片所在文件夹";tailFolder.ToolTip="打开尾段所在文件夹";
        sourceFolder.Click+=(_,_)=>OpenLocation(input);tailFolder.Click+=(_,_)=>OpenLocation(tail);
        Row(media,"正片",input,Pick(input,"选择授权正片"),sourceFolder);
        media.Children.Add(inputInfo);
        var clear=Btn("ClearTail","移除");
        clear.Click+=(_,_)=>tail.Clear();
        Row(media,"追加尾段",tail,Pick(tail,"选择授权尾段"),tailFolder,clear);
        media.Children.Add(tailInfo);
        var presets=new WrapPanel{Children={resetRange,first30,trim90}};
        var clip=Group("截取范围","\uE8C6",presets);
        start.Text="0";start.Width=end.Width=105;start.MaxLength=end.MaxLength=24;
        Named(mode,"截取方式");Named(coding,"视频编码器");Named(quality,"画质参数");Named(speed,"显卡速度");
        var times=new WrapPanel{Margin=new Thickness(0,5,0,1)};
        void Field(TextBlock caption,TextBox editor){
            caption.Margin=new Thickness(12,0,6,0);
            times.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Children={caption,editor}});
        }
        times.Children.Add(mode);Field(leftTitle,start);Field(rightTitle,end);
        clip.Children.Add(times);
        for(int i=0;i<3;i++){
            timeline.ColumnDefinitions.Add(new ColumnDefinition());
            var strip=new Border{Background=i==1?MediaSurface.Primary:MediaSurface.Edge};
            Grid.SetColumn(strip,i);timeline.Children.Add(strip);
        }
        clip.Children.Add(timeline);
        clip.Children.Add(rangeHint);
        resetRange.Click+=(_,_)=>SetRange(false,"0","");
        first30.Click+=(_,_)=>{if(sourceInfo is {} m)SetRange(false,"0",ShortTime(Math.Min(30,m.Media.Duration)));};
        trim90.Click+=(_,_)=>SetRange(true,"90","90");
        trim90.ToolTip="从正片开头和结尾各去掉 90 秒，可继续修改";
        mode.SelectionChanged+=(_,_)=>{
            if(batching)return;
            bool now=mode.SelectedIndex==1;
            string to="";
            if(sourceInfo!=null){
                try{
                    var chosen=sourceInfo.Range(start.Text,end.Text,trimMode);
                    double value=now?sourceInfo.Media.Duration-chosen.End:chosen.End;
                    to=ShortTime(value);
                }catch(InvalidDataException){}
            }
            SetRange(now,start.Text,to);
        };
        var export=Group("出片设置","\uE74E");
        Row(export,"ffmpeg.exe",tool,Pick(tool,"选择可信的 FFmpeg 和同目录的 ffprobe",true));
        coding.Margin=new Thickness(0,0,8,0);speed.Margin=new Thickness(8,0,0,0);
        Row(export,"编码和质量",new WrapPanel{Children={coding,quality,speed}});
        try{
            var defaults=LocalEpisodeRender.AutomaticPreferences();
            speed.SelectedIndex=(int)defaults.Speed;
            if(defaults.Factor!=RenderPreferences.Default.Factor){
                int cq=RenderRoutes.NvencCq(defaults.Factor);
                if(!quality.Items.Contains(cq))quality.ItemsSource=quality.Items.Cast<object>().Append(cq).ToArray();
                quality.SelectedItem=cq;
            }
        }catch(Exception e)when(CreatorFreshProof.Rejected(e)){
            speed.ToolTip="未能读取出片偏好，本次使用均衡设置。";
        }
        coding.SelectionChanged+=(_,_)=>{
            speed.IsEnabled=coding.SelectedIndex==0;
            quality.ItemsSource=coding.SelectedIndex==1?new object[]{24,25,26,18,20,22,28}:new object[]{"自动 24–26",24,25,26,18,20,22,28};
            quality.SelectedIndex=0;
            Reset();
        };
        var save=Btn("SaveAs","另存为…");
        save.Click+=(_,_)=>{
            var dialog=new SaveFileDialog{Title="选择独立输出目录，已有文件不可覆盖",AddToRecent=false,
                InitialDirectory=MediaToolDefaults.Folder(true),
                FileName="序集成片-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".mp4",
                Filter="MP4 视频|*.mp4",DefaultExt=".mp4",CheckPathExists=true,OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=true)return;
            output.Text=dialog.FileName;
            if(File.Exists(output.Text)||Directory.Exists(output.Text)){
                output.Clear();status.Text="目标已存在，请另选新的成片文件名。";
            }
        };
        Row(export,"输出 MP4",output,save);
        export.Children.Add(Note("成片另存到 C 盘外的独立目录，原片和尾段保持不变。"));
        export.Children.Add(consent);
        status.Foreground=MediaSurface.Ink;summary.Foreground=MediaSurface.Success;
        summary.TextWrapping=TextWrapping.NoWrap;summary.TextTrimming=TextTrimming.CharacterEllipsis;
        expected.FontSize=15;expected.FontWeight=FontWeights.SemiBold;expected.Foreground=MediaSurface.Primary;
        expected.Margin=new Thickness(0,2,0,2);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(expected,System.Windows.Automation.AutomationLiveSetting.Polite);
        var controls=new WrapPanel{Children={run,cancel,folder,copy,use}};
        actions.Children.Add(expected);actions.Children.Add(progress);
        actions.Children.Add(status);actions.Children.Add(summary);actions.Children.Add(controls);
        foreach(var field in new[]{input,tail,tool})field.TextChanged+=(_,_)=>BeginProbe();
        foreach(var field in new[]{output,start,end})field.TextChanged+=(_,_)=>Reset();
        quality.SelectionChanged+=(_,_)=>Reset();speed.SelectionChanged+=(_,_)=>Reset();
        consent.Checked+=(_,_)=>Controls();consent.Unchecked+=(_,_)=>Controls();
        run.Click+=async (_,_)=>await Render();cancel.Click+=(_,_)=>Cancel();
        copy.Click+=(_,_)=>Use(copy);folder.Click+=(_,_)=>Use(folder);use.Click+=(_,_)=>Use(use);
        inspect.Click+=(_,_)=>{
            if(checking!=null){
                checking.Cancel();checking=null;
                problem="已取消读取，点击「重新读取」核对所选文件。";Reset();return;
            }
            trusted=tool.Text.Trim();
            BeginProbe(true);
        };
        Closing+=(_,e)=>{if(active!=null){e.Cancel=true;Cancel();}};
        Closed+=(_,_)=>{closed=true;checking?.Cancel();checking=null;};
        Loaded+=(_,_)=>{
            use.Visibility=ReturnToPicker&&Owner!=null?Visibility.Visible:Visibility.Collapsed;
            BeginProbe();
        };
        SetRange(false,"0","");
    }
    void SetRange(bool trim,string first,string last){
        batching=true;
        try{
            trimMode=trim;
            mode.SelectedIndex=trim?1:0;start.Text=first;end.Text=last;
            leftTitle.Text=trim?"去片头":"开始";rightTitle.Text=trim?"去片尾":"结束";
            Named(start,trim?"去掉片头时长":"开始时间");Named(end,trim?"去掉片尾时长":"结束时间");
            start.ToolTip=end.ToolTip="支持秒数、分:秒、时:分:秒，例如 90.5 或 01:30.5";
        }finally{batching=false;}
        Reset();
    }
    void OpenLocation(TextBox box){
        try{
            string path=MediaCutInfo.PathFor(box.Text.Trim());
            string folder=Path.GetDirectoryName(path)!;
            if(!File.Exists(path))throw new IOException();
            Process.Start(new ProcessStartInfo(folder){UseShellExecute=true});
        }catch(Exception){status.Text="无法打开所在目录，请确认文件仍在本机。";}
    }
    async void BeginProbe(bool force=false){
        if(!IsLoaded||closed||active!=null)return;
        checking?.Cancel();checking=null;
        var oldSource=force?null:sourceInfo;
        var oldTail=force?null:endingInfo;
        string file=input.Text.Trim(),extra=tail.Text.Trim(),encoder=tool.Text.Trim();
        sourceInfo=endingInfo=null;problem="";
        if(file==""||encoder==""){Reset();return;}
        // Never start an arbitrary program in response to typing a path.
        if(!encoder.Equals(trusted,StringComparison.OrdinalIgnoreCase)){
            problem="请核对媒体工具来源，再点「信任并读取」获取时长。";
            Reset();return;
        }
        using var job=MediaWorkScope.Link();
        checking=job;
        job.CancelAfter(TimeSpan.FromSeconds(20));
        Reset();
        string part="正片";
        try{
            if(!force)await Task.Delay(200,job.Token);
            var source=await Task.Run(()=>MediaCutInfo.ReadAsync(file,encoder,oldSource,job.Token),job.Token);
            if(closed||checking!=job)return;
            sourceInfo=source;
            if(extra!=""){
                part="尾段";
                if(extra.Equals(file,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("请另选一个文件，不能与正片相同。");
                var ending=await Task.Run(()=>MediaCutInfo.ReadAsync(extra,encoder,oldTail,job.Token),job.Token);
                if(closed||checking!=job)return;
                if(ending.FileName.Equals(source.FileName,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请另选一个文件，不能与正片相同。");
                endingInfo=ending;
            }
            job.Token.ThrowIfCancellationRequested();
        }catch(OperationCanceledException){
            if(checking==job)problem="读取已中止或超时，请点「重新读取」重试。";
        }catch(Exception ex){
            if(checking==job)problem=part+"读取失败。"+(ex is InvalidDataException?ex.Message:"请检查文件、读取权限和本机媒体工具。");
        }finally{
            if(checking==job&&!closed){checking=null;Reset();}
        }
    }
    bool ValidRange(out double begin,out double stop,out string error){
        begin=stop=0;
        error=problem;
        if(problem!=""||sourceInfo==null||checking!=null)return false;
        try{
            var limits=sourceInfo.Range(start.Text,end.Text,trimMode);
            begin=limits.Start;stop=limits.End;
            if(LocalProgrammeQuality.Resolution(sourceInfo.Media.Width,sourceInfo.Media.Height) is {} issue)error=issue;
            else if(!sourceInfo.Media.Audio)error="正片缺少音轨，请更换正片。";
            else if(tail.Text.Trim()!=""&&endingInfo==null)error="请重新读取尾段。";
            else if(endingInfo is {Media.Audio:false})error="尾段缺少音轨，请移除或更换。";
        }catch(InvalidDataException e){error=e.Message;}
        return error=="";
    }
    void Reset(){
        if(batching||active!=null||closed)return;
        rendered=null;consent.IsChecked=false;summary.Text="";
        bool reading=checking!=null;
        bool wantsTool=string.IsNullOrWhiteSpace(tool.Text);
        bool wantsSource=string.IsNullOrWhiteSpace(input.Text);
        bool needsTrust=!wantsTool&&!tool.Text.Trim().Equals(trusted,StringComparison.OrdinalIgnoreCase);
        inspect.Content=reading?"取消读取":needsTrust?"信任并读取":"重新读取";
        inspect.IsEnabled=!wantsTool&&!wantsSource;
        inputInfo.Text=sourceInfo?.Description()??(reading?"正在读取正片信息…":wantsSource?"选择本机 MP4 后显示时长、画幅和音轨，最低 1080p。":"正片信息待核对");
        tailInfo.Text=endingInfo?.Description()??(tail.Text.Trim()==""?"可选。截取正片后追加完整尾段。":reading?"正在读取尾段信息…":"尾段信息待核对");
        inputInfo.Foreground=sourceInfo==null?MediaSurface.Muted:
            !sourceInfo.Media.Audio||LocalProgrammeQuality.Resolution(sourceInfo.Media.Width,sourceInfo.Media.Height)!=null?
            MediaSurface.Danger:MediaSurface.Success;
        tailInfo.Foreground=endingInfo==null?MediaSurface.Muted:endingInfo.Media.Audio?MediaSurface.Success:MediaSurface.Danger;
        sourceFolder.IsEnabled=mode.IsEnabled=sourceInfo!=null;
        first30.IsEnabled=sourceInfo?.Media.Duration>30;
        tailFolder.IsEnabled=endingInfo!=null;
        trim90.IsEnabled=sourceInfo?.Media.Duration>=180.1;
        var valid=ValidRange(out double begin,out double stop,out string error);
        string tip=trimMode?"填要去掉的时长，留空保留该端。":"结束留空表示保留至片尾。";
        rangeHint.Text="可填秒数或时间码，例如 90.5 或 01:30.5。"+tip;
        if(valid){
            double extra=endingInfo?.Media.Duration??0;
            timeline.Visibility=Visibility.Visible;
            timeline.ColumnDefinitions[0].Width=new GridLength(begin,GridUnitType.Star);
            timeline.ColumnDefinitions[1].Width=new GridLength(stop-begin,GridUnitType.Star);
            timeline.ColumnDefinitions[2].Width=new GridLength(Math.Max(0,sourceInfo!.Media.Duration-stop),GridUnitType.Star);
            timeline.ToolTip="保留 "+MediaCutInfo.Time(begin)+" — "+MediaCutInfo.Time(stop);
            rangeHint.Text=$"保留 {MediaCutInfo.Time(begin)} — {MediaCutInfo.Time(stop)}   ·   可填秒数或时间码，例如 01:30.5。";
            expected.Text="预计成片  "+MediaCutInfo.Time(stop-begin+extra)+
                (extra>0?"    ·    正片 "+MediaCutInfo.Time(stop-begin)+"  +  尾段 "+MediaCutInfo.Time(extra):
                "    ·    "+timeline.ToolTip);
        }else{timeline.Visibility=Visibility.Collapsed;expected.Text="";}
        expected.Visibility=valid?Visibility.Visible:Visibility.Collapsed;
        status.Foreground=error==""?MediaSurface.Ink:MediaSurface.Danger;
        status.Text=error!=""?error:wantsTool?"请指定 FFmpeg，或到「环境与路径」保存媒体工具设置。":
            wantsSource?"请选择正片。":reading?"正在核对本机素材…":string.IsNullOrWhiteSpace(output.Text)?
            "请选择成片保存位置。":"请核对剪辑范围、输出位置和授权。";
        Controls();
    }
    void Controls(){
        fields.IsEnabled=active==null;
        consent.IsEnabled=active==null&&rendered==null&&ValidRange(out _,out _,out _)&&!string.IsNullOrWhiteSpace(output.Text);
        run.IsEnabled=consent.IsEnabled&&consent.IsChecked==true;
        cancel.IsEnabled=active is {IsCancellationRequested:false};
        cancel.Visibility=active==null?Visibility.Collapsed:Visibility.Visible;
        progress.IsIndeterminate=active!=null;
        progress.Visibility=active!=null?Visibility.Visible:Visibility.Collapsed;
        summary.Visibility=string.IsNullOrEmpty(summary.Text)?Visibility.Collapsed:Visibility.Visible;
        folder.Visibility=copy.Visibility=rendered==null?Visibility.Collapsed:Visibility.Visible;
        folder.IsEnabled=copy.IsEnabled=use.IsEnabled=active==null&&rendered!=null;
    }
    void Cancel(){
        if(active==null)return;
        active.Cancel();Controls();status.Text="正在停止处理，请等临时文件释放后再关闭。";
    }
    async Task Render(){
        if(!run.IsEnabled||active!=null||consent.IsChecked!=true||sourceInfo is not {} original||
            !ValidRange(out var from,out var to,out _))return;
        var ending=endingInfo;
        using var cts=new CancellationTokenSource();
        active=cts;Controls();
        try{
            var encoder=tool.Text.Trim();
            if(!EnvironmentCheck.Pair(encoder))throw new InvalidDataException("请指定本机可信的 ffmpeg.exe，且同目录需有 ffprobe.exe。");
            if(Path.GetPathRoot(output.Text.Trim())?.Equals(@"C:\",StringComparison.OrdinalIgnoreCase)==true)
                throw new InvalidDataException("请选择 C 盘以外的出片目录。");
            var req=new CutRequest(original.FileName,ending?.FileName??"",MediaCutInfo.PathFor(output.Text.Trim()),
                from,to,quality.SelectedItem is int manual?manual:25){
                    AutoQuality=coding.SelectedIndex==0&&quality.SelectedIndex==0,
                    Speed=(RenderSpeed)speed.SelectedIndex,
                    Route=coding.SelectedIndex==1?RenderRoute.Standard:RenderRoute.Nvenc};
            if(File.Exists(req.Output)||Directory.Exists(req.Output))throw new InvalidDataException("不覆盖已有目标，请另选新的成片文件名。");
            using var updates=new RenderStatusProgress(status,progress,()=>active==cts&&!cts.IsCancellationRequested);
            var result=await Task.Run(async ()=>{
                using var sourcePin=original.Pin();
                using var tailPin=ending?.Pin();
                return await CreatorCut.Render(req,encoder,cts.Token,updates).ConfigureAwait(false);
            },cts.Token);
            rendered=result.Output;
            expected.Text="实际成片  "+MediaCutInfo.Time(result.Media.Duration)+"    ·    "+result.Media.Width+" × "+result.Media.Height;
            status.Text=updates.Finish()+" · "+(ReturnToPicker&&Owner!=null?"出片完成，可将成片带回选片页核验。未进行上传。":"出片完成，可复制路径或打开文件夹。未上传。");
            summary.Text=$"{Path.GetFileName(result.Output)} · {req.Route.Label()} · SHA-256  {result.Sha256[..12]}…";
            summary.ToolTip=result.Output+"\nSHA-256  "+result.Sha256;
        }catch(OperationCanceledException){status.Text="已取消处理。请重新确认后再开始。";}
        catch(InvalidDataException e){status.Text=e.Message;}
        catch(GpuRenderException e){status.Text=e.Message;}
        catch(IOException){status.Text="请检查输入文件是否可读、目标是否已存在，并确认输出位于独立目录且有足够空间。";}
        catch(Exception){status.Text="出片失败，请核对媒体工具、输入音轨、时间范围与输出目录权限。";}
        finally{active=null;consent.IsChecked=false;Controls();}
    }
    void Use(Button action){
        if(rendered==null||active!=null)return;
        try{
            var path=MediaCutInfo.PathFor(rendered);
            if(!File.Exists(path))throw new IOException();
            if(action==use){if(!ReturnToPicker||Owner==null)return;FinishedFile=path;Close();}
            else if(action==folder)Process.Start(new ProcessStartInfo(Path.GetDirectoryName(path)!){UseShellExecute=true});
            else{Clipboard.SetText(path);status.Text="已复制成片路径，尚未上传。";}
        }catch(Exception){status.Text="操作未完成，请确认文件仍可用或稍后重试。";}
    }
}
