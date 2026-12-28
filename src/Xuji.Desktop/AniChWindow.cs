using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class AniChWindow:Window {
    readonly TextBox user=new(){MaxLength=128};
    readonly PasswordBox password=new(){MaxLength=128};
    readonly TextBox keyword=new(){MaxLength=120};
    readonly TextBlock accountState=new(){TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold};
    readonly TextBlock status=new(){TextWrapping=TextWrapping.Wrap,LineStackingStrategy=LineStackingStrategy.BlockLineHeight,LineHeight=18};
    readonly ListBox results=new(){DisplayMemberPath=nameof(SearchRow.Label)};
    readonly ListBox episodes=new(){DisplayMemberPath=nameof(EpisodeRow.Label)};
    readonly ListBox lines=new();
    static Button ActionButton(string caption)=>new(){Content=caption,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,4,6,4)};
    readonly Button login=ActionButton("登录"),logout=ActionButton("退出账号"),cancel=ActionButton("取消请求");
    readonly Button search=ActionButton("搜索"),loadEpisodes=ActionButton("读取所选作品分集"),loadLines=ActionButton("读取所选集线路");
    readonly Button more=ActionButton("加载更多");
    readonly List<AniChItem> searchItems=[];
    long nextCursor;
    readonly Button timings=ActionButton("测本集线路时长"),checkLines=ActionButton("检查本集全部线路"),saveEpisode=ActionButton("保存所选集…");
    readonly Button openFolder=ActionButton("打开保存目录");
    readonly Button saveAs=ActionButton("另存为…");
    readonly bool requireEncoder;
    string? savedFolder;
    AniChLine[] routes=[];
    sealed record SearchRow(AniChItem Item){
        public string Label=>$"{LabelText(Item.Title)}  ·  AniCh ID {Item.Id}"+
            (Item.Episode>0?$"  ·  更新至 {Item.Episode} 集":"")+
            (Item.DeclaredCount is {} count?$"  ·  共 {count} 集":"")+
            (Item.Status switch{"finale"=>"  ·  已完结","released"=>"  ·  已上映",_=>""});
    }
    sealed record EpisodeRow(AniChEpisode Item){
        public string Label=>$"第 {Item.Number} 集"+(Item.Issue(DateTimeOffset.UtcNow) is {Length:>0} issue?$"  ·  {issue}":"")+
            (Item.Title.Length==0?"":$"  ·  {LabelText(Item.Title)}")+
            (Item.Seconds is >0 and <86400?$"  ·  {TimeSpan.FromSeconds(Item.Seconds):hh\\:mm\\:ss}":"");
    }
    static string LabelText(string value,string fallback="未命名")=>
        string.IsNullOrWhiteSpace(value)||value.Length>160||value.Any(char.IsControl)||
        value.Contains("//")||value.Contains("token=",StringComparison.OrdinalIgnoreCase)?fallback:value.Trim();

    readonly Func<string,string,CancellationToken,Task<AniChLogin>> signIn;
    readonly Func<string,string?,CancellationToken,Task<AniChItem[]>> find;
    readonly Func<string,long,string?,CancellationToken,Task<AniChItem[]>>? findPage;
    readonly Func<long,string?,CancellationToken,Task<AniChEpisode[]>> readEpisodes;
    readonly Func<long,long,string?,CancellationToken,Task<AniChLine[]>> readLines;
    readonly Func<AniChLine,CancellationToken,Task<string>> checkLine;
    readonly Func<PlayMedia,CancellationToken,Task<double?>>? measure;
    readonly AniChCatalogSchedule? catalog;
    readonly Func<AniChLine,string,CancellationToken,Task<string>> saveLine;
    readonly Func<string?> pickFolder;
    CancellationTokenSource? active;
    string? token;
    bool temporary,unreadable,closed;

    public AniChWindow():this(AniChClient.LoginAsync,AniChClient.SearchAsync,AniChClient.EpisodesAsync,AniChClient.VodAsync,
        findPage:AniChClient.SearchPageAsync,catalog:Store.AniChRequests){}
    internal AniChWindow(string title):this(){
        keyword.Text=title;
        Loaded+=async (_,_)=>await Search();
    }
    internal AniChWindow(Func<string,string,CancellationToken,Task<AniChLogin>> signIn,
        Func<string,string?,CancellationToken,Task<AniChItem[]>> find,
        Func<long,string?,CancellationToken,Task<AniChEpisode[]>> readEpisodes,
        Func<long,long,string?,CancellationToken,Task<AniChLine[]>> readLines,
        Func<AniChLine,CancellationToken,Task<string>>? checkLine=null,
        Func<AniChLine,string,CancellationToken,Task<string>>? saveLine=null,
        Func<string?>? pickFolder=null,
        Func<string,long,string?,CancellationToken,Task<AniChItem[]>>? findPage=null,
        Func<PlayMedia,CancellationToken,Task<double?>>? measure=null,AniChCatalogSchedule? catalog=null){
        this.signIn=signIn;this.find=find;this.readEpisodes=readEpisodes;this.readLines=readLines;
        this.findPage=findPage;
        this.measure=measure;
        this.catalog=catalog;
        this.checkLine=checkLine??AniChLineCheck.CheckAsync;
        requireEncoder=saveLine==null;
        this.saveLine=saveLine??AniChLineCheck.SaveAsync;
        this.pickFolder=pickFolder??PickFolder;
        Title="序集 "+DesktopInstance.VersionLabel+" · AniCh 登录与线路";Width=780;Height=760;MinWidth=520;MinHeight=560;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SourceUi.Dialog(this);SourceUi.Primary(search);
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new StackPanel();
        DockPanel.SetDock(head,Dock.Top);
        root.Children.Add(head);
        accountState.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=accountState});
        head.Children.Add(accountState);
        var feedback=new ScrollViewer{Content=status,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=36,Margin=new Thickness(0,4,0,4)};
        status.SizeChanged+=(_,_)=>feedback.ScrollToTop();
        head.Children.Add(feedback);
        var fields=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        fields.Children.Add(Section("账号（邮箱或用户 ID）",user));
        fields.Children.Add(Section("密码（仅本次登录使用）",password));
        head.Children.Add(fields);
        head.Children.Add(new WrapPanel{Children={login,logout,cancel}});
        var query=new DockPanel();
        DockPanel.SetDock(search,Dock.Right);
        query.Children.Add(search);
        query.Children.Add(Section("搜索作品",keyword));
        head.Children.Add(query);
        var body=new System.Windows.Controls.Primitives.UniformGrid{Rows=2,Columns=1};
        var selection=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        selection.Children.Add(Section("搜索结果",results,new WrapPanel{Children={more,loadEpisodes}}));
        selection.Children.Add(Section("分集",episodes,loadLines));
        body.Children.Add(selection);
        saveAs.Visibility=MediaLibraryPaths.Enabled?Visibility.Visible:Visibility.Collapsed;
        if(MediaLibraryPaths.Enabled){saveEpisode.Content="保存所选集";saveEpisode.ToolTip="按番名保存到设置中的下载目录。";}
        timings.ToolTip="只读取公开清单或视频头，保留原线路号。时长相近仍可能有画面广告。";
        checkLines.ToolTip="读取首段或文件头，需要在「来源与分集」中允许下载。";
        var commands=new WrapPanel{Children={timings,checkLines,saveEpisode,saveAs,openFolder}};
        commands.SizeChanged+=(_,e)=>{
            if(!e.WidthChanged)return;
            bool compact=e.NewSize.Width<555;
            foreach(Button button in commands.Children){
                button.Padding=new Thickness(compact?4:10,5,compact?4:10,5);
                button.Margin=new Thickness(0,4,compact?3:6,4);
            }
        };
        body.Children.Add(Section("本集线路    来源  ·  线路名  ·  类型",lines,commands));
        root.Children.Add(body);
        Content=root;

        Loaded+=(_,_)=>Refresh();
        Closed+=(_,_)=>{closed=true;active?.Cancel();password.Clear();token=null;ClearLines();};
        login.Click+=async (_,_)=>await SignIn();
        logout.Click+=(_,_)=>SignOut();
        cancel.Click+=(_,_)=>{active?.Cancel();cancel.IsEnabled=false;};
        search.Click+=async (_,_)=>await Search();
        more.Click+=async (_,_)=>await LoadMore();
        loadEpisodes.Click+=async (_,_)=>await LoadEpisodes();
        loadLines.Click+=async (_,_)=>await LoadLines();
        timings.Click+=async (_,_)=>await MeasureLines();
        checkLines.Click+=async (_,_)=>await CheckLines();
        saveEpisode.Click+=async (_,_)=>await SaveEpisode();
        saveAs.Click+=async (_,_)=>await SaveEpisode(true);
        openFolder.Click+=(_,_)=>{
            try{
                if(!Directory.Exists(savedFolder))throw new DirectoryNotFoundException();
                using var shell=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(savedFolder){UseShellExecute=true});
            }catch(Exception){status.Text="无法打开保存目录，请确认目录仍然存在。";}
        };
        user.TextChanged+=(_,_)=>UpdateButtons();
        password.PasswordChanged+=(_,_)=>UpdateButtons();
        keyword.TextChanged+=(_,_)=>{ClearResults();UpdateButtons();};
        results.SelectionChanged+=(_,_)=>{episodes.ItemsSource=null;ClearLines();UpdateButtons();};
        episodes.SelectionChanged+=(_,_)=>{ClearLines();UpdateButtons();};
        lines.SelectionChanged+=(_,_)=>UpdateButtons();
        UpdateButtons();
    }

    static DockPanel Section(string label,Control control,UIElement? button=null){
        var panel=new DockPanel{Margin=new Thickness(0,4,6,4)};
        var caption=new TextBlock{Text=label,Margin=new Thickness(0,0,0,4)};
        DockPanel.SetDock(caption,Dock.Top);panel.Children.Add(caption);
        if(button!=null){DockPanel.SetDock(button,Dock.Bottom);panel.Children.Add(button);}
        panel.Children.Add(control);
        return panel;
    }

    void UpdateButtons(){
        bool idle=active==null&&!closed;
        user.IsEnabled=password.IsEnabled=keyword.IsEnabled=results.IsEnabled=episodes.IsEnabled=lines.IsEnabled=idle;
        using var secret=password.SecurePassword;
        login.IsEnabled=idle&&secret.Length>0&&!string.IsNullOrWhiteSpace(user.Text);
        logout.IsEnabled=idle&&(token!=null||unreadable);
        logout.Content=unreadable?"清除失效登录":"退出账号";
        cancel.IsEnabled=active is {IsCancellationRequested:false};
        search.IsEnabled=idle&&token!=null&&!string.IsNullOrWhiteSpace(keyword.Text);
        more.IsEnabled=idle&&token!=null&&findPage!=null&&nextCursor>0;
        loadEpisodes.IsEnabled=idle&&token!=null&&results.SelectedItem is SearchRow;
        loadLines.IsEnabled=loadEpisodes.IsEnabled&&episodes.SelectedItem is EpisodeRow selected&&selected.Item.Issue(DateTimeOffset.UtcNow)=="";
        timings.IsEnabled=checkLines.IsEnabled=loadLines.IsEnabled&&routes.Length>0;
        saveEpisode.IsEnabled=checkLines.IsEnabled&&lines.SelectedIndex>=0&&lines.SelectedIndex<routes.Length;
        saveAs.IsEnabled=saveEpisode.IsEnabled;
        openFolder.IsEnabled=idle&&savedFolder!=null;
    }

    void ClearLines(){routes=[];savedFolder=null;lines.ItemsSource=null;}
    void ClearResults(){searchItems.Clear();nextCursor=0;results.ItemsSource=null;episodes.ItemsSource=null;ClearLines();}

    void Refresh(){
        ClearResults();
        token=null;temporary=false;unreadable=false;
        try{
            using var db=new Store(RuntimePaths.Database);
            try{
                if(db.AniChAccount() is {} saved){
                    token=saved.Token;
                    accountState.Text=$"已读取本机登录信息 · {LabelText(saved.User)}";
                    status.Text=catalog!=null&&db.AniChCatalogPause() is {Length:>0} why?why:"输入作品名搜索，再选择作品和分集查看线路。";
                }else{accountState.Text="尚未登录";status.Text="登录后可搜索作品，按集查看聚合线路。";}
            }catch(InvalidDataException){
                unreadable=true;
                accountState.Text="本机登录记录失效";
                status.Text="请重新登录，或点击「清除失效登录」。";
            }
        }catch(Exception){
            accountState.Text="暂时无法读取本机登录信息";
            status.Text="可先登录查询。若资料库仍不可写，登录仅在本窗口有效。";
        }
        UpdateButtons();
    }

    async Task SignIn(){
        if(!login.IsEnabled)return;
        try{
            await Request("登录",ct=>signIn(user.Text.Trim(),password.Password,ct),result=>{
                if(!result.Ok||string.IsNullOrWhiteSpace(result.Token)){
                    status.Text=result.Message.StartsWith("登录接口返回 HTTP ",StringComparison.Ordinal)&&result.Message.Length<=24
                        ?result.Message:"登录失败，请核对账号和密码，或稍后重试。";
                    return;
                }
                ClearResults();
                unreadable=false;
                token=result.Token;
                try{
                    using var db=new Store(RuntimePaths.Database);
                    db.SaveAniChAccount(result.Token,result.User);
                    temporary=false;
                    accountState.Text=$"已登录 · {LabelText(result.User)}";
                    status.Text="登录成功，已保存到本机。输入作品名即可搜索。";
                }catch(Exception){
                    temporary=true;
                    accountState.Text="登录成功 · 仅本窗口有效";
                    status.Text="本机资料库未能保存登录信息，仍可查询分集和线路。关闭窗口后需重新登录。";
                }
            });
        }finally{password.Clear();}
    }

    void SignOut(){
        if(!logout.IsEnabled)return;
        password.Clear();user.Clear();keyword.Clear();ClearResults();
        if(!temporary){
            try{
                using var db=new Store(RuntimePaths.Database);
                bool clear;
                try{
                    var current=db.AniChAccount();
                    clear=!unreadable&&current?.Token==token;
                }catch(InvalidDataException){clear=unreadable;}
                if(clear)db.ClearAniChAccount();
                else{Refresh();status.Text="本机登录信息已变更，未清除其他账号。";return;}
            }catch(Exception){status.Text="未能清除本机登录信息，请确认资料库可写后重试退出。";return;}
        }
        token=null;unreadable=false;
        accountState.Text="尚未登录";
        status.Text=temporary?"已退出本窗口的临时登录，未更改本机原有登录信息。":"已退出并清除本机登录信息。";
        temporary=false;
        UpdateButtons();
    }

    bool SessionReady(bool metadata=false){
        if(active!=null||closed||token==null)return false;
        if(temporary&&(!metadata||catalog==null))return true;
        try{
            using var db=new Store(RuntimePaths.Database);
            if(metadata&&catalog!=null&&db.AniChCatalogPause() is {Length:>0} pause){status.Text=pause;return false;}
            if(temporary||db.AniChAccount()?.Token==token)return true;
            Refresh();status.Text="本机登录信息已变更，请重新搜索。";
        }catch(Exception){status.Text="暂时无法核对本机登录与站点暂停记录，未发送请求。";}
        return false;
    }

    Task Catalog<T>(string operation,Func<string?,CancellationToken,Task<T>> request,Action<T> apply){
        string? session=token;
        bool transient=temporary;
        return Request(operation,async ct=>{
            if(catalog==null)return await request(session,ct);
            status.Text=$"正在{operation}，与自动查集共用站点请求间隔，可随时取消。";
            using var db=new Store(RuntimePaths.Database);
            return await db.ReadManualAniChMetadata(()=>request(session,ct),transient?null:session,ct,schedule:catalog);
        },apply);
    }

    async Task Search(){
        if(!search.IsEnabled||!SessionReady(true))return;
        string title=keyword.Text.Trim();
        ClearResults();
        await Catalog("搜索",(login,ct)=>find(title,login,ct),rows=>{
            searchItems.AddRange(rows);nextCursor=rows.LastOrDefault()?.Id??0;
            results.ItemsSource=rows.Select(x=>new SearchRow(x)).ToArray();
            status.Text=rows.Length==0?"没有搜索结果，请换一个作品名。":$"搜索到 {rows.Length} 条。请选择作品后读取分集。";
        });
    }

    async Task LoadMore(){
        if(!more.IsEnabled||!SessionReady(true)||findPage==null)return;
        string title=keyword.Text.Trim();
        var cursor=nextCursor;
        await Catalog("加载更多",(login,ct)=>findPage(title,cursor,login,ct),rows=>{
            var known=searchItems.Select(x=>x.Id).ToHashSet();
            var added=rows.Where(x=>known.Add(x.Id)).ToArray();
            searchItems.AddRange(added);
            var last=rows.LastOrDefault()?.Id??0;
            nextCursor=added.Length==0||last==cursor?0:last;
            results.ItemsSource=searchItems.Select(x=>new SearchRow(x)).ToArray();
            status.Text=added.Length==0?"没有更多搜索结果。":$"新增 {added.Length} 条，共 {searchItems.Count} 条。";
        });
    }

    async Task LoadEpisodes(){
        if(results.SelectedItem is not SearchRow selected||!SessionReady(true))return;
        episodes.ItemsSource=null;ClearLines();
        await Catalog("读取分集",(login,ct)=>readEpisodes(selected.Item.Id,login,ct),rows=>{
            if(!ReferenceEquals(results.SelectedItem,selected))return;
            var catalog=AniChEpisode.Index(rows,DateTimeOffset.UtcNow);
            episodes.ItemsSource=catalog.Rows.Select(x=>new EpisodeRow(x)).ToArray();
            status.Text=catalog.Rows.Length==0?"该作品暂无分集。":
                $"已读取 {catalog.Rows.Length} 集，可查线路 {catalog.Numbers.Length} 集。"+catalog.Summary;
        });
    }

    async Task LoadLines(){
        if(results.SelectedItem is not SearchRow work||episodes.SelectedItem is not EpisodeRow selected||
           selected.Item.Issue(DateTimeOffset.UtcNow)!=""||!SessionReady(true))return;
        ClearLines();
        long number=selected.Item.Number;
        await Catalog("读取线路",(login,ct)=>readLines(work.Item.Id,number,login,ct),rows=>{
            if(!ReferenceEquals(results.SelectedItem,work)||!ReferenceEquals(episodes.SelectedItem,selected))return;
            bool mixed=rows.Any(x=>x.Episode!=0&&x.Episode!=number);
            var matching=AniChLine.ForEpisode(rows,number)
                .Where(x=>(!mixed||x.Episode!=0)&&(x.WorkTitle==""||x.WorkTitle==work.Item.Title)).ToArray();
            routes=matching;
            lines.ItemsSource=new ObservableCollection<string>(matching.Select((line,i)=>LineLabel(line,i)));
            int count=matching.Select(x=>LabelText(x.Source,"")).Where(x=>x!="").Distinct(StringComparer.OrdinalIgnoreCase).Count();
            status.Text=matching.Length==0?$"第 {number} 集未返回匹配的线路。":
                $"第 {number} 集共 {matching.Length} 条线路，{count} 个具名来源。按字幕标注简中优先，保留原线路号。";
        });
    }

    static string LineLabel(AniChLine line,int index,string state="未检查")=>
        $"{(line.LineIndex>0?line.LineIndex:index+1)}. [{state}] [{line.SubtitleLabel()}] {LabelText(line.Source,"未标注来源")}  ·  {LabelText(line.Caption,"未命名线路")}  ·  {LabelText(line.Type,"未知类型")}";

    async Task MeasureLines(){
        if(!timings.IsEnabled||!SessionReady()||lines.ItemsSource is not ObservableCollection<string> labels||
            episodes.SelectedItem is not EpisodeRow episode)return;
        var snapshot=routes;
        int selected=lines.SelectedIndex,done=0,measured=0,different=0;
        double expected=episode.Item.Seconds;
        await Request("读取线路时长",async ct=>{
            for(int i=0;i<snapshot.Length;i++)labels[i]=LineLabel(snapshot[i],i);
            await AniChTiming.ReadAsync(snapshot,row=>{
                if(closed||snapshot!=routes||ct.IsCancellationRequested)return;
                string state=row.Status;
                if(row.Seconds is double seconds){
                    measured++;
                    if(EpisodeDurationConsensus.Valid(expected)&&!EpisodeDurationConsensus.Close(expected,seconds)){
                        different++;state+=" · 与分集标注不同";
                    }
                }
                labels[row.Index]=LineLabel(snapshot[row.Index],row.Index,state);
                status.Text=$"核对线路 {++done}/{snapshot.Length}，已测到 {measured} 条时长。";
            },ct,measure);
            return measured;
        },count=>status.Text=$"{snapshot.Length} 条中测到 {count} 条时长。"+
            (different>0?$"其中 {different} 条与分集标注不同。":"")+"未保存视频。时长相近也可能含有画面广告。");
        if(!closed&&routes==snapshot)lines.SelectedIndex=selected;
    }

    async Task CheckLines(){
        if(!checkLines.IsEnabled||!SessionReady()||lines.ItemsSource is not ObservableCollection<string> labels)return;
        var snapshot=routes;
        int selected=lines.SelectedIndex;
        await Request("检查线路首段",async ct=>{
            for(int i=0;i<snapshot.Length;i++)labels[i]=LineLabel(snapshot[i],i);
            int next=0,done=0,readable=0;
            // All three asynchronous loops resume on the window dispatcher.
            async Task CheckNext(){
                while(next<snapshot.Length){
                    ct.ThrowIfCancellationRequested();
                    int i=next++;
                    string state;
                    try{
                        var result=await checkLine(snapshot[i],ct);
                        if(result.StartsWith("可读",StringComparison.Ordinal)){
                            state=result.Contains("MP4 文件头",StringComparison.Ordinal)?"MP4 文件头可读":"首段可读";
                            readable++;
                        }else state=result.StartsWith("未通过",StringComparison.Ordinal)?LabelText(result,"未通过"):"未通过";
                    }catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
                    catch(OperationCanceledException){state="超时";}
                    catch(Exception){state="未通过";}
                    ct.ThrowIfCancellationRequested();
                    if(routes!=snapshot)return;
                    labels[i]=LineLabel(snapshot[i],i,state);
                    status.Text=$"检查进度 {++done}/{snapshot.Length}，文件头或首段可读 {readable} 条。未下载整集。";
                }
            }
            await Task.WhenAll(CheckNext(),CheckNext(),CheckNext());
            return readable;
        },readable=>status.Text=$"已检查 {snapshot.Length} 条线路，文件头或首段可读 {readable} 条。完整下载请选中线路并点击「保存所选集」。");
        if(!closed&&routes==snapshot)lines.SelectedIndex=selected;
    }

    string? PickFolder(){
        var dialog=new Microsoft.Win32.OpenFolderDialog{Title="选择本集保存目录",AddToRecent=false,Multiselect=false};
        return dialog.ShowDialog(this)==true?dialog.FolderName:null;
    }

    async Task<bool> EnsureEncoder(CancellationToken ct){
        status.Text="正在检查 FFmpeg 和 ffprobe…";
        var (saved,pairs)=await Task.Run(()=>{
            using var db=new Store(RuntimePaths.Database);
            var prior=db.ConfiguredEncoder();
            return (prior,Store.DetectEncoderPairs(prior));
        },ct);
        ct.ThrowIfCancellationRequested();
        if(pairs.Any(p=>string.Equals(p.Encoder,saved,StringComparison.OrdinalIgnoreCase)))return true;
        EncoderCandidate? chosen=null;
        if(pairs.Length==1){
            var answer=MessageBox.Show(this,$"检测到 FFmpeg 和 ffprobe。请确认来源可信后再保存配置并运行。\n\n{pairs[0].Folder}\n\n是：使用此目录　否：手动选择",
                "配置媒体工具",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
            if(answer==MessageBoxResult.Cancel)return false;
            if(answer==MessageBoxResult.Yes)chosen=pairs[0];
        }
        if(chosen==null){
            var dialog=new Microsoft.Win32.OpenFileDialog{Title="请选择可信的 ffmpeg.exe（同目录需有 ffprobe.exe）",
                Filter="FFmpeg|ffmpeg.exe",CheckFileExists=true,AddToRecent=false};
            if(dialog.ShowDialog(this)!=true)return false;
            chosen=Store.DetectEncoderPairs(dialog.FileName).FirstOrDefault(p=>string.Equals(p.Encoder,dialog.FileName,StringComparison.OrdinalIgnoreCase));
            if(chosen==null)throw new InvalidDataException("请选择本机 ffmpeg.exe，并确认同目录有 ffprobe.exe。");
            if(MessageBox.Show(this,$"确认信任此目录的 FFmpeg 和 ffprobe，保存配置并运行？\n\n{chosen.Folder}",
                "配置媒体工具",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return false;
        }
        status.Text="正在核验媒体工具并保存配置…";
        await Task.Run(async ()=>{
            using var db=new Store(RuntimePaths.Database);
            await db.AdoptEncoderPair(chosen,saved,true,ct);
        },ct);
        return true;
    }

    async Task SaveEpisode(bool choose=false){
        if(results.SelectedItem is not SearchRow work||!saveEpisode.IsEnabled||episodes.SelectedItem is not EpisodeRow selected)return;
        int index=lines.SelectedIndex;
        var snapshot=routes;
        if(requireEncoder){
            try{AniChLineCheck.RequireDownload(snapshot[index]);}
            catch(InvalidDataException ex){status.Text=ex.Message;return;}
            catch(Exception){status.Text="无法核对 AniCh 下载授权，请检查本机资料库。";return;}
        }
        string? folder;
        bool useLibrary=!choose&&MediaLibraryPaths.Enabled;
        try{folder=useLibrary?"":pickFolder();}
        catch(Exception){status.Text="无法打开目录选择窗口，请重试。";return;}
        if(folder==null||!useLibrary&&string.IsNullOrWhiteSpace(folder)||routes!=snapshot||!SessionReady())return;
        savedFolder=null;
        string action=$"下载第 {selected.Item.Number} 集（线路 {snapshot[index].LineIndex}）";
        await Request<string?>(action,async ct=>{
            if(requireEncoder){
                try{if(!await EnsureEncoder(ct))return null;}
                catch(OperationCanceledException){throw;}
                catch(InvalidDataException){throw;}
                catch(Exception){throw new InvalidDataException("媒体工具配置失败，请检查工具来源、资料库和队列停机状态。");}
            }
            ct.ThrowIfCancellationRequested();
            status.Text=$"正在{action}…";
            try{
                var line=snapshot[index] with{Episode=selected.Item.Number,WorkTitle=work.Item.Title};
                return requireEncoder?await AniChLineCheck.SaveSelectedAsync(work.Item.Id,line,folder,ct):
                    await saveLine(line,folder,ct);
            }
            catch(OperationCanceledException){throw;}
            catch(InvalidDataException ex)when(AniChLineCheck.IsPolicyMessage(ex.Message)){throw;}
            catch(UnauthorizedAccessException){throw new InvalidDataException("保存目录无法写入，请更换目录。");}
            catch(Exception){throw new InvalidDataException("未能保存整集，请检查目录空间或更换线路后重试。");}
        },path=>{
            if(path==null){status.Text="已取消配置媒体工具，未开始下载。";return;}
            savedFolder=Path.GetDirectoryName(path)??folder;
            status.Text=$"第 {selected.Item.Number} 集已保存到 {LabelText(path,"所选目录")}。";
        });
    }

    async Task Request<T>(string name,Func<CancellationToken,Task<T>> send,Action<T> apply){
        if(active!=null||closed)return;
        using var request=new CancellationTokenSource();
        active=request;UpdateButtons();status.Text=$"正在{name}…";
        try{
            var response=await send(request.Token);
            request.Token.ThrowIfCancellationRequested();
            if(!closed)apply(response);
        }catch(OperationCanceledException){
            if(!closed)status.Text=request.IsCancellationRequested?$"{name}已取消。":$"{name}超时，请重试。";
        }catch(UnauthorizedAccessException){
            if(!closed)status.Text="AniCh 登录已过期或无权查询，请重新登录。";
        }catch(InvalidDataException ex){
            if(!closed)status.Text=$"{name}失败。"+LabelText(ex.Message,"请重新登录后重试。");
        }catch(Exception){
            if(!closed)status.Text=$"{name}失败，请检查网络后重试。";
        }finally{active=null;if(!closed)UpdateButtons();}
    }
}
