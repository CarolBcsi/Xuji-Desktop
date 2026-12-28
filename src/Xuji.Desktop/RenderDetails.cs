using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class RenderDetails : Window {
    static readonly Brush Ink=new SolidColorBrush(Color.FromRgb(22,59,82));
    static readonly Brush Teal=new SolidColorBrush(Color.FromRgb(8,127,115));
    static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(84,109,124));
    static readonly Brush Warning=new SolidColorBrush(Color.FromRgb(165,65,18));
    readonly TextBlock feedback=Label("",14,Muted);
    readonly Button verify=Command("验证本机成片");
    readonly StackPanel body=new();
    CancellationTokenSource? pending;

    static TextBlock Label(string text,int size=14,Brush? brush=null,bool bold=false)=>new(){
        Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,Foreground=brush??Ink,
        FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center
    };
    static Button Command(string text)=>new(){
        Content=text,Padding=new Thickness(13,7,13,7),Margin=new Thickness(0,4,9,4),Foreground=Ink
    };
    static string Known(string? value)=>string.IsNullOrWhiteSpace(value)?"未记录":value;
    static string State(string state)=>state switch{
        "queued"=>"排队中","running"=>"正在渲染","cancelled"=>"已取消",
        "needs_review"=>"待核实","completed"=>"已完成",_=>"状态未知"
    };
    static string Error(string error)=>error switch{
        "CANCEL_REQUESTED"=>"已申请取消，等待后台确认",
        "CANCELLED_OR_STOPPED"=>"任务取消或后台停止",
        "SOURCE_FINGERPRINT_CHANGED"=>"源文件或尾段已变化，不能沿用旧指纹",
        "IOException"=>"读写异常，请检查文件占用、路径及剩余空间",
        "InvalidDataException"=>"媒体内容或格式未通过检查",
        _=>error
    };
    static string Duration(double seconds){
        if(!double.IsFinite(seconds)||seconds<=0||seconds>TimeSpan.MaxValue.TotalSeconds-1)return "未记录";
        var time=TimeSpan.FromSeconds(seconds);
        return $"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds:000}";
    }
    void Section(string title,params (string Caption,string Value)[] fields){
        var card=new StackPanel();
        var heading=Label(title,16,Ink,true);
        heading.Margin=new Thickness(0,0,0,6);
        card.Children.Add(heading);
        foreach(var (caption,value) in fields){
            var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
            var key=Label(caption,14,Muted);key.Width=108;key.VerticalAlignment=VerticalAlignment.Top;
            row.Children.Add(key);
            row.Children.Add(new TextBox{
                IsReadOnly=true,Text=Known(value),TextWrapping=TextWrapping.Wrap,
                Background=Brushes.Transparent,Foreground=Ink,Padding=new Thickness(0),
                BorderThickness=new Thickness(0),IsReadOnlyCaretVisible=false
            });
            card.Children.Add(row);
        }
        body.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(8),
            Padding=new Thickness(16,12,16,12),Margin=new Thickness(0,0,4,12),Child=card});
    }
    void Message(string text,Brush? color=null){feedback.Foreground=color??Muted;feedback.Text=text;}

    void BridgePanel(RenderJob job){
        if(job.State!="queued")return;
        using var db=new Store(RuntimePaths.Database);
        if(!db.RenderJobs().Contains(job)||db.PreferencesForRender(job.Id).Route!=RenderRoute.Resolve)return;
        var card=new StackPanel();
        card.Children.Add(Label("Resolve · 仅本任务一次",16,Ink,true));
        card.Children.Add(Label("仅在隔离测试库操作。先停止队列，授权后按下方名称自行新建并打开空白工程，保持本软件运行，再启动队列。不会代你启动 Resolve。未授权、工程不符或非标素材走 FFmpeg。",14,Muted));
        var consent=new CheckBox{Content=new TextBlock{Text="我允许此任务向指定空白工程导入上述两个文件并渲染",TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,10,0,6)};
        var name=new TextBox{IsReadOnly=true,Padding=new Thickness(5),ToolTip="选中可复制到独立测试工程名称"};
        var arm=Command("一次授权");
        var revoke=Command("撤销授权");
        var state=Label("",14,Muted);
        void Refresh(Store store){
            var project=store.ResolveProjectName(job.Id);
            var available=store.Control().Intent=="stopped"&&store.RenderJobs().Contains(job);
            name.Text=project??"未授权";
            consent.IsChecked=false;consent.IsEnabled=project==null&&available;
            arm.IsEnabled=false;revoke.IsEnabled=project!=null;
            state.Text=project!=null?"30 分钟内仅供下一次启动领取。领取后请取消任务；撤销不会移除已导入的素材。":
                available?"设置处理方式不等于授权。":"请先全部停止并重新打开任务详情。";
        }
        consent.Checked+=(_,_)=>arm.IsEnabled=consent.IsEnabled;
        consent.Unchecked+=(_,_)=>arm.IsEnabled=false;
        void Change(bool enable){
            try{
                using var live=new Store(RuntimePaths.Database);
                if(enable){
                    if(consent.IsChecked!=true||!live.RenderJobs().Contains(job))throw new InvalidOperationException("请刷新任务后重新确认。");
                    live.ArmResolveBridge(job.Id,true);
                }else live.RevokeResolveBridge(job.Id);
                Refresh(live);
            }catch(Exception ex){
                consent.IsChecked=false;
                state.Text="操作未完成，请刷新详情："+ex.Message;
            }
        }
        arm.Click+=(_,_)=>Change(true);revoke.Click+=(_,_)=>Change(false);
        Refresh(db);
        card.Children.Add(consent);card.Children.Add(name);
        card.Children.Add(new WrapPanel{Children={arm,revoke}});card.Children.Add(state);
        body.Children.Add(new Border{Background=Brushes.White,Padding=new Thickness(16,12,16,12),Margin=new Thickness(0,0,4,12),Child=card});
    }

    public RenderDetails(RenderJob job){
        Title=$"渲染详情 · 任务 #{job.Id}";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=Math.Min(SystemParameters.WorkArea.Width,790);Height=Math.Min(SystemParameters.WorkArea.Height,750);
        MinWidth=Math.Min(510,Width);MinHeight=Math.Min(430,Height);
        FontFamily=new FontFamily("Microsoft YaHei UI, Microsoft JhengHei UI");FontSize=14;
        Background=new SolidColorBrush(Color.FromRgb(245,248,250));ShowInTaskbar=false;
        var root=new DockPanel{Margin=new Thickness(20,16,16,12)};
        Content=new Border{Background=Background,Child=root};
        var heading=Label($"渲染任务 #{job.Id}   ·   {State(job.State)}",22,Ink,true);
        heading.Margin=new Thickness(0,0,0,12);DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);
        var bottom=new StackPanel();DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var notice=MediaSurface.Notice(feedback);
        notice.Margin=new Thickness(0,8,0,8);bottom.Children.Add(notice);
        var buttons=new WrapPanel();bottom.Children.Add(buttons);
        var copy=Command("复制成片路径");copy.IsEnabled=!string.IsNullOrWhiteSpace(job.Output);
        copy.Click+=(_,_)=>{
            try{Clipboard.SetText(job.Output);Message("已复制成片路径。",Teal);}
            catch(System.Runtime.InteropServices.ExternalException){Message("剪贴板正忙，可在文件路径栏手动选取并复制。",Warning);}
        };
        var close=Command("关闭");close.IsCancel=true;
        close.Click+=(_,_)=>Close();
        verify.Background=Teal;verify.Foreground=Brushes.White;verify.IsEnabled=false;
        var reuse=Command("复核复用条件");reuse.IsEnabled=false;
        var inspect=Command("深度验片");inspect.IsEnabled=false;
        inspect.ToolTip="使用已配置的 FFmpeg 全片解码、复核配方和指纹、比对正片和尾段抽样。关闭可取消。";
        var toggle=Command("锁定渲染");
        toggle.ToolTip="锁定仅拦截本任务的渲染与重试，运行中将请求取消；不影响投稿或已完成的文件。";
        var locked=false;
        void ShowLock(bool value){
            locked=value;
            toggle.Content=value?"解除渲染锁":"锁定渲染";
            heading.Text=$"渲染任务 #{job.Id}   ·   {State(job.State)}"+(value?"   ·   已锁定":"");
        }
        try{
            using var store=new Store(RuntimePaths.Database);
            if(!store.RenderJobs().Contains(job))toggle.IsEnabled=false;
            else ShowLock(store.RenderLocked(job.Id));
        }catch(Exception){toggle.IsEnabled=false;}
        toggle.Click+=(_,_)=>{
            if(pending!=null)return;
            try{
                using var store=new Store(RuntimePaths.Database);
                store.SetRenderLock(job,!locked);ShowLock(!locked);
                if(job.State=="running"&&locked){
                    toggle.IsEnabled=false;
                    Message("已锁定并申请取消运行中的渲染，请刷新后查看结果。",Teal);
                }else Message(locked?"已锁定渲染和重试，不影响投稿或文件。":"已解除渲染锁，不会重试已取消任务或启动后台。",Teal);
            }catch(Exception ex){Message("无法调整锁定："+ex.Message,Warning);}
        };
        buttons.Children.Add(copy);buttons.Children.Add(verify);buttons.Children.Add(reuse);buttons.Children.Add(inspect);buttons.Children.Add(toggle);buttons.Children.Add(close);
        root.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        Closed+=(_,_)=>pending?.Cancel();

        RenderEvidence? evidence=null;
        string issue="";
        bool legacy=false;
        if(!string.IsNullOrWhiteSpace(job.Evidence)){
            try{
                using var json=JsonDocument.Parse(job.Evidence);
                evidence=json.RootElement.Deserialize<RenderEvidence>();
                if(evidence!=null)legacy=!json.RootElement.TryGetProperty("Recipe",out _)&&!json.RootElement.TryGetProperty("Factor",out _);
            }catch(JsonException){issue="完成证据格式异常，请保留文件并核实任务记录。";}
        }
        Section("本机文件",("番剧 ID",job.Show),("成片路径",job.Output),("源文件",job.Source),("尾段",job.Tail));
        try{BridgePanel(job);}catch(Exception ex){Message("无法读取单次授权："+ex.Message,Warning);}
        if(!string.IsNullOrWhiteSpace(job.Error))Section("任务提示",("原因",Error(job.Error)));
        if(evidence?.Media is {} media){
            var recipe=legacy?"标准化软编（旧版默认）":Known(evidence.Recipe);
            var factor=legacy?"26（旧版默认）":evidence.Factor.ToString();
            Section("成片规格",("时长",Duration(media.Duration)),
                ("画幅",media.Width>0&&media.Height>0?$"{media.Width} × {media.Height}":"未记录"),
                ("帧率",Known(media.FrameRate)),("视频编码",Known(media.VideoCodec)),
                ("像素格式",media.PixelFormat),("音频",media.Audio?"有音轨 · "+Known(media.AudioCodec):"未检测到音轨"),
                ("时间线",evidence.Timeline.Name()),("首选处理",evidence.Route.Label()),
                ("实际路径",Known(evidence.RouteDetail)),("出片验片",Known(evidence.Integrity)),("渲染配方",recipe),("质量 Factor",factor),
                ("参数说明",evidence.Route==RenderRoute.Nvenc
                    ?"实际 CQ 见上方处理路径。快速拼接只重编码尾段，正片画质保持不变。"
                    :"x264 的 CRF 值越小，编码质量越高。快速拼接时仅对重编码的尾段生效。"));
        }
        Section("完成证据   ·   SHA-256",("源文件",job.SourceHash),("尾段",job.TailHash),("成片",Known(evidence?.OutputHash)));
        if(issue==""){
            if(job.State!="completed")issue="任务尚未确认为完成，不能验证成片。";
            else if(evidence?.Media==null||!ValidHash(evidence.OutputHash)||!ValidHash(job.SourceHash)||!ValidHash(job.TailHash))
                issue="缺少媒体信息或有效指纹，无法核实成片。";
            else if(!string.Equals(job.Output,evidence.Output,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(job.SourceHash,evidence.SourceHash,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(job.TailHash,evidence.TailHash,StringComparison.OrdinalIgnoreCase))
                issue="任务与完成证据不一致，已停止验证。请核对成片路径、源文件和尾段指纹。";
        }
        if(issue!=""){Message(issue,Warning);return;}
        Message("尚未复验。点击验证将只读计算当前成片的 SHA-256，不调用媒体程序。");
        verify.IsEnabled=true;
        verify.Click+=async (_,_)=>{
            inspect.IsEnabled=reuse.IsEnabled=false;
            try{await Verify(job.Output,evidence!.OutputHash);}finally{inspect.IsEnabled=reuse.IsEnabled=true;}
        };
        inspect.IsEnabled=reuse.IsEnabled=true;
        inspect.Click+=async (_,_)=>await Review(true);
        reuse.Click+=async (_,_)=>await Review(false);
        async Task Review(bool deep){
            if(pending!=null)return;
            using var cancel=MediaWorkScope.Link();
            pending=cancel;verify.IsEnabled=inspect.IsEnabled=reuse.IsEnabled=false;
            Message(deep?"正用本机 FFmpeg 全片解码并抽样比对，关闭可取消。":"正在核对版本、配方、源文件、尾段与成片，关闭可取消。");
            try{
                await Task.Run(async ()=>{
                    using var store=new Store(RuntimePaths.Database);
                    if(deep)await store.InspectRender(job,store.ConfiguredEncoder()??"",cancel.Token);
                    else await store.VerifyRenderReuse(job,cancel.Token);
                },cancel.Token);
                Message(deep?"验片通过："+MediaEngine.SampleProof+"。":"复核通过：可复用本版成片，无需重新渲染。此检查不启动任务或投稿。",Teal);
            }catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
            catch(Exception ex){Message((deep?"深度验片失败：":"暂不可复用：")+ex.Message,Warning);}
            finally{pending=null;verify.IsEnabled=inspect.IsEnabled=reuse.IsEnabled=true;}
        }
    }
    static bool ValidHash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    static async Task<string> HashLocal(string path,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':'))
            throw new IOException("只可验证本机绝对路径的成片。");
        var full=Path.GetFullPath(path);
        if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("只可验证本机磁盘中的成片。");
        var chain=new Stack<string>();
        for(string? p=full;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
        foreach(var item in chain){
            token.ThrowIfCancellationRequested();
            if((File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)throw new IOException("文件或上级目录包含链接，请人工核实。");
        }
        await using var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
    }
    async Task Verify(string path,string expected){
        if(pending!=null)return;
        using var cancel=MediaWorkScope.Link();pending=cancel;verify.IsEnabled=false;
        Message("正在只读核对成片，关闭窗口可取消。");
        try{
            var actual=await Task.Run(()=>HashLocal(path,cancel.Token),cancel.Token);
            if(cancel.IsCancellationRequested)return;
            if(string.Equals(actual,expected,StringComparison.OrdinalIgnoreCase))
                Message("验证通过：成片与完成时的 SHA-256 一致。",Teal);
            else Message("验证未通过：成片指纹已变化，请勿沿用旧证据。当前 SHA-256："+actual,Warning);
        }catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or CryptographicException){
            Message(ex is FileNotFoundException or DirectoryNotFoundException?"未找到成片，请检查路径和磁盘。":"无法验证："+ex.Message,Warning);
        }finally{pending=null;verify.IsEnabled=true;}
    }
}
