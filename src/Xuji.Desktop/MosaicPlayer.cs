using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Xuji.Core;

namespace Xuji.Desktop;

internal static class MosaicPlayer {
    const string RangePattern=@"(?<start>\d{2}:[0-5]\d:[0-5]\d\.\d)\s*[–—-]\s*(?<end>\d{2}:[0-5]\d:[0-5]\d\.\d)";
    static IEnumerable<(string Label,double Seconds)> Ranges(string text,bool platform){
        foreach(Match match in Regex.Matches(text,(platform?@"原片\s*":"")+RangePattern)){
            var first=match.Groups["start"].Value;
            var last=match.Groups["end"].Value;
            if(TimeSpan.TryParseExact(first,@"hh\:mm\:ss\.f",CultureInfo.InvariantCulture,out var start)&&
               TimeSpan.TryParseExact(last,@"hh\:mm\:ss\.f",CultureInfo.InvariantCulture,out var end)&&end>=start)
                yield return (first+"–"+last,start.TotalSeconds);
        }
    }

    internal static Task<bool> ReviewAsync(Window? owner,string title,string reviewReason,
        AnimeMosaicResult copy,string block,bool rejoin,CancellationToken ct,MosaicPostingPlan? plan=null)=>
        ShowAsync(owner,title,reviewReason,copy,block,rejoin,ct,false,plan);

    // A previous copy is available for comparison only. No approval result
    // is returned to the caller, even after the entire video has been watched.
    internal static Task CompareAsync(Window owner,string title,string reviewReason,AnimeMosaicResult copy,CancellationToken ct)=>
        ShowAsync(owner,title,reviewReason,copy,"上次副本仅供对照。请回到清单审阅当前副本。",false,ct,true);

    static async Task<bool> ShowAsync(Window? owner,string title,string reviewReason,
        AnimeMosaicResult copy,string block,bool rejoin,CancellationToken ct,bool comparison,MosaicPostingPlan? plan=null){
        if(ct.IsCancellationRequested)return false;
        var area=SystemParameters.WorkArea;
        var window=new Window{
            Title=(comparison?"对照上次副本 · ":"复核打码副本 · ")+title,Owner=owner,
            WindowStartupLocation=owner==null?WindowStartupLocation.CenterScreen:WindowStartupLocation.CenterOwner,
            Width=Math.Min(1150,area.Width),Height=Math.Min(790,area.Height),
            MinWidth=Math.Min(720,area.Width),MinHeight=Math.Min(520,area.Height)
        };
        CreatorVisual.WindowStyle(window);
        System.Windows.Automation.AutomationProperties.SetAutomationId(window,
            comparison?"MosaicComparisonWindow":"MosaicPlayerWindow");
        NameScope.SetNameScope(window,new NameScope());
        T Named<T>(string name,T element) where T:FrameworkElement{
            element.Name=name;
            window.RegisterName(name,element);
            return element;
        }
        Button ButtonFor(string name,string text)=>Named(name,new Button{Content=text,MinHeight=32});
        var player=Named("MosaicVideo",new MediaElement{LoadedBehavior=MediaState.Manual,
            UnloadedBehavior=MediaState.Close,Stretch=Stretch.Uniform,ScrubbingEnabled=true});
        var play=ButtonFor("PreviewMosaic","播放");
        var start=ButtonFor("StartMosaicPreview","▶  播放打码副本");
        start.HorizontalAlignment=HorizontalAlignment.Center;
        start.VerticalAlignment=VerticalAlignment.Center;
        start.Padding=new(24,12,24,12);
        start.FontSize=16;
        CreatorVisual.SetAction(start,true);
        var back=ButtonFor("MosaicBack","后退 5 秒");
        var forward=ButtonFor("MosaicForward","前进 5 秒");
        var timeline=Named("MosaicTimeline",new Slider{
            Minimum=0,Maximum=0,SmallChange=1,LargeChange=5,IsMoveToPointEnabled=true,
            ToolTip="拖动或点击进度条定位，方向键逐秒查看",Margin=new(0,8,0,8)});
        var time=CreatorVisual.Text("00:00:00.0 / --:--:--.-",CreatorVisual.Ink);
        time.Margin=new(6,0,0,0);
        var external=ButtonFor("MosaicExternal","用系统播放器播放");
        var folder=ButtonFor("MosaicFolder","打开副本目录");
        folder.ToolTip=copy.File;
        var status=CreatorVisual.Text("点击播放打码副本，或直接播放右侧时间段。");
        status.Margin=new(0,6,0,0);
        var reviewed=Named("ReviewedMosaic",new CheckBox{IsEnabled=false,Margin=new(0,8,0,4),
            Content=CreatorVisual.Text("我已完整检查打码副本，确认所有需要遮挡的画面都已处理。",CreatorVisual.Ink,14,true)});
        var apply=ButtonFor("ApplyMosaic",plan!=null?"备份换片并恢复"+plan.Mode:"备份并替换原片");
        var keep=ButtonFor("KeepMosaicHold",comparison?"关闭对照":"保留副本，暂不替换");
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var indexLife=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var indexToken=indexLife.Token;
        Action<double>? loadSegments=null;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(150)};
        bool opening=false,opened=false,playing=false,ended=false,updating=false,previewed=false,confirmed=false,closed=false;
        double pending=0,lastPosition=0;
        bool CanReview()=>!comparison&&!closed&&!ct.IsCancellationRequested&&block.Length==0&&copy.Regions>0&&previewed;
        void UpdateConfirmation(){
            reviewed.IsEnabled=CanReview();
            if(!reviewed.IsEnabled&&reviewed.IsChecked==true)reviewed.IsChecked=false;
            apply.IsEnabled=CanReview()&&reviewed.IsChecked==true;
            CreatorVisual.SetAction(apply,apply.IsEnabled);
        }
        void Controls(){
            play.IsEnabled=!opening;
            play.Content=opening?"打开中…":playing?"暂停":ended?"重播":"播放";
            start.Visibility=opened||opening?Visibility.Collapsed:Visibility.Visible;
            timeline.IsEnabled=back.IsEnabled=forward.IsEnabled=opened;
        }
        static string Clock(double value)=>TimeSpan.FromSeconds(value).ToString(@"hh\:mm\:ss\.f");
        void Display(double value){
            updating=true;
            try{timeline.Value=Math.Clamp(value,0,timeline.Maximum);}
            finally{updating=false;}
            time.Text=Clock(timeline.Value)+" / "+(opened?Clock(timeline.Maximum):"--:--:--.-");
        }
        void Release(){
            timer.Stop();
            opening=opened=playing=ended=false;
            try{player.Close();}
            finally{player.Source=null;}
        }
        void Failed(){
            if(closed)return;
            Release();
            previewed=false;
            UpdateConfirmation();
            Controls();
            Display(0);
            status.Text="无法在窗口中播放。请尝试用系统播放器播放副本，原片已保留。";
        }
        void Guard(Action action){
            if(closed||ct.IsCancellationRequested)return;
            try{action();}
            catch(Exception ex)when(ex is not OutOfMemoryException){Failed();}
        }
        void Seek(double seconds){
            if(!opened)return;
            lastPosition=Math.Clamp(seconds,0,timeline.Maximum);
            player.Position=TimeSpan.FromSeconds(lastPosition);
            ended=false;
            Display(lastPosition);
            Controls();
        }
        void Pause(){
            timer.Stop();
            if(opened&&playing)player.Pause();
            playing=false;
            Controls();
            status.Text="已暂停，可拖动进度条检查画面。";
        }
        void CheckFile(){
            // The caller pins the digest-verified local copy for this window.
            if(!Path.IsPathFullyQualified(copy.File)||copy.File[0] is '\\' or '/'||
                !Path.GetExtension(copy.File).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
                !File.Exists(copy.File))throw new InvalidDataException("打码副本不可用。");
        }
        void Play(double? seconds=null){
            if(!opened){
                pending=seconds??0;
                if(opening)return;
                CheckFile();
                opening=true;
                Controls();
                status.Text="正在打开打码副本…";
                player.Source=new Uri(copy.File,UriKind.Absolute);
                player.Play();
                return;
            }
            if(seconds!=null||ended)Seek(seconds??0);
            lastPosition=player.Position.TotalSeconds;
            player.Play();
            playing=true;
            Controls();
            status.Text="正在播放打码副本。请检查整集和平台反馈的片段。";
            timer.Start();
        }
        player.MediaOpened+=(_,_)=>Guard(()=>{
            if(!opening)return;
            if(!player.HasVideo||!player.NaturalDuration.HasTimeSpan||player.NaturalDuration.TimeSpan<=TimeSpan.Zero){
                Failed();return;
            }
            opening=false;
            opened=true;
            timeline.Maximum=player.NaturalDuration.TimeSpan.TotalSeconds;
            loadSegments?.Invoke(timeline.Maximum);
            loadSegments=null;
            Play(pending);
        });
        player.MediaFailed+=(_,_)=>{if(opening||opened)Failed();};
        player.MediaEnded+=(_,_)=>{
            if(closed||!opened)return;
            timer.Stop();
            playing=false;
            ended=true;
            Controls();
            Display(timeline.Maximum);
            status.Text=comparison?"上次副本播放结束。":"播放已结束。确认整集检查完毕后再勾选。";
        };
        timer.Tick+=(_,_)=>Guard(()=>{
            if(!playing||timeline.IsMouseCaptureWithin)return;
            var seconds=player.Position.TotalSeconds;
            // Opening a file, dragging the slider or jumping to the end is
            // not proof that the player actually started decoding video.
            if(!previewed&&seconds>lastPosition){
                previewed=true;
                UpdateConfirmation();
            }
            Display(seconds);
        });
        timeline.ValueChanged+=(_,_)=>{if(!updating&&opened)Guard(()=>Seek(timeline.Value));};
        back.Click+=(_,_)=>Guard(()=>Seek(timeline.Value-5));
        forward.Click+=(_,_)=>Guard(()=>Seek(timeline.Value+5));
        play.Click+=(_,_)=>Guard(()=>{if(playing)Pause();else Play();});
        start.Click+=(_,_)=>Guard(()=>Play());
        void OpenExternal(bool video){
            if(closed||ct.IsCancellationRequested)return;
            try{
                CheckFile();
                if(video){
                    Release();
                    Controls();
                    Display(0);
                    reviewed.IsChecked=false;
                    previewed=false;
                    UpdateConfirmation();
                }
                using var process=Process.Start(new ProcessStartInfo(video?copy.File:Path.GetDirectoryName(copy.File)!){
                    UseShellExecute=true});
                if(!video)return;
                if(process==null){status.Text="无法确认系统播放器已启动，请使用窗口内播放。";return;}
                previewed=true;
                UpdateConfirmation();
                status.Text=comparison?"已打开上次副本，仅供对照。":"请在系统播放器中完整检查副本，关闭播放器后再确认。";
            }catch(Exception ex)when(ex is not OutOfMemoryException){
                status.Text=video?"无法打开系统播放器。请检查本机 MP4 播放设置。":"无法打开副本目录。";
            }
        }
        external.Click+=(_,_)=>OpenExternal(true);
        folder.Click+=(_,_)=>OpenExternal(false);

        var markers=new StackPanel();
        void AddJump(StackPanel target,string name,(string Label,double Seconds) point,bool priority){
            var jump=ButtonFor(name,"▶  "+point.Label);
            jump.Margin=new(0,3,0,3);
            jump.ToolTip="从 "+Clock(point.Seconds)+" 开始播放";
            if(priority)CreatorVisual.SetAction(jump,true);
            jump.Click+=(_,_)=>Guard(()=>Play(point.Seconds));
            target.Children.Add(jump);
        }
        var feedback=Ranges(reviewReason,true).Take(12).ToArray();
        markers.Children.Add(CreatorVisual.Heading("\uE823",feedback.Length>0?"平台反馈时间":"平台反馈"));
        for(int i=0;i<feedback.Length;i++)AddJump(markers,"MosaicFeedback"+i,feedback[i],true);
        var reason=CreatorVisual.Text(reviewReason.Length>0?reviewReason:"平台未提供具体时间，请检查整集。",CreatorVisual.Ink);
        reason.Margin=new(0,4,0,16);
        markers.Children.Add(reason);
        markers.Children.Add(CreatorVisual.Heading("\uE8B2","逐段检查"));
        markers.Children.Add(CreatorVisual.Text(MosaicTimeIndex.Describe(copy)));
        var summary=new StackPanel();
        var segmentHost=new ContentControl{Content=summary,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        markers.Children.Add(segmentHost);
        var ranges=Ranges(copy.Summary,false).Take(12).ToArray();
        var hint=CreatorVisual.Text("此副本仅显示摘要时间，仍需检查整集。");
        hint.Name="MosaicIndexHint";
        summary.Children.Add(hint);
        if(MosaicTimeIndex.Supported(copy)){
            hint.Text="在本窗口播放后加载全部遮挡段和疑似漏遮线索。";
            async Task LoadSegments(double duration){
                // Playback duration is unavailable before MediaOpened. Geometry
                // records have frame numbers but contain no frame rate.
                hint.Text="正在读取本机片段记录…";
                try{
                    var data=await Task.Run(()=>MosaicTimeIndex.Read(copy,duration,indexToken));
                    if(closed||indexToken.IsCancellationRequested)return;
                    if(data!=null){
                        segmentHost.Content=new MosaicSegmentList(data,seconds=>Guard(()=>Play(seconds)));
                        return;
                    }
                }catch(Exception error)when(error is not OutOfMemoryException){
                    Trace.TraceWarning("片段定位不可用 {0}",error.GetType().Name);
                }
                if(!closed)hint.Text="未取得完整定位记录，仅显示摘要时间。";
            }
            loadSegments=duration=>_ = LoadSegments(duration);
        }
        if(ranges.Length>0&&copy.Summary.IndexOf('\n') is int end&&end>0)
            summary.Children.Add(CreatorVisual.Text(copy.Summary[..end].Trim()));
        summary.Children.Add(CreatorVisual.Text(ranges.Length==0?copy.Summary:
            $"摘要含 {ranges.Length} 段。点击时间播放。"));
        for(int i=0;i<ranges.Length;i++)AddJump(summary,"MosaicRange"+i,ranges[i],false);
        var side=CreatorVisual.Card(new ScrollViewer{Content=markers,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},12);
        side.Width=262;
        side.Margin=new(10,0,0,0);
        DockPanel.SetDock(side,Dock.Right);
        var screen=new Grid{Background=Brushes.Black,Children={player,start}};
        var commands=new StackPanel{Children={timeline,new WrapPanel{Children={play,back,forward,time}},status}};
        DockPanel.SetDock(commands,Dock.Bottom);
        var videoCard=CreatorVisual.Card(new DockPanel{Children={commands,screen}},10);
        var heading=CreatorVisual.Heading("\uE8B2",title,new WrapPanel{Children={external,folder}});
        DockPanel.SetDock(heading,Dock.Top);
        var note=CreatorVisual.Text("自动识别可能漏检或遮错。请完整检查整集，尤其是平台指出的片段。",CreatorVisual.Danger);
        var decision=CreatorVisual.Text(block.Length>0?block+"  副本已保留，本集仍停投。":
            plan!=null?"确认后保留原件备份，以本副本作为本集新原片。"+plan.Description+
                (rejoin?"全流程会接续排片。":"不会启动全流程。")+
                (plan.Deletion!=null?"旧稿已删除。投稿前会再次核对，确认没有同集稿件后另投新稿。":"投稿前先核对原稿编辑权限。"):
                "确认后备份并替换原片。本集继续停投，需另行确认恢复。",block.Length>0?CreatorVisual.Danger:CreatorVisual.Muted);
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Children={keep}};
        var footerContent=new StackPanel{Children={note}};
        if(!comparison){actions.Children.Add(apply);footerContent.Children.Add(reviewed);}
        footerContent.Children.Add(decision);footerContent.Children.Add(actions);
        var footer=CreatorVisual.Card(footerContent,12);
        footer.Margin=new(0,10,0,0);
        DockPanel.SetDock(footer,Dock.Bottom);
        window.Content=new DockPanel{Margin=new(14),Children={heading,footer,side,videoCard}};
        reviewed.Checked+=(_,_)=>UpdateConfirmation();
        reviewed.Unchecked+=(_,_)=>UpdateConfirmation();
        Controls();
        UpdateConfirmation();
        keep.Click+=(_,_)=>window.Close();
        apply.Click+=(_,_)=>{
            if(!CanReview()||reviewed is not {IsEnabled:true,IsChecked:true})return;
            confirmed=true;
            window.Close();
        };
        window.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;window.Close();}};
        window.Closed+=(_,_)=>{
            closed=true;
            indexLife.Cancel();
            try{Release();}
            finally{result.TrySetResult(!comparison&&confirmed&&!ct.IsCancellationRequested);}
        };
        using var registration=ct.Register(()=>window.Dispatcher.InvokeAsync(()=>{if(!closed)window.Close();}));
        if(ct.IsCancellationRequested)return false;
        window.Show();
        return await result.Task;
    }
}
