using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

// This identity is sufficient only for a read-only episode lookup. A receipt
// without confirmed membership must never be reported as a collection member.
internal sealed record CreatorEpisodeTarget(NativeDetail Video,NativePost Post,string ShowId,int Subject,
    string CollectionTitle,bool Pending,DateTimeOffset Captured){
    internal static string OnlineText(NativeDetail video)=>!video.DescriptionReceived?"平台未返回简介字段，无法确认当前内容。":
        string.IsNullOrWhiteSpace(video.Description)?"平台已返回简介字段，内容为空。":video.Description;

    internal static Dictionary<long,CreatorEpisodeTarget> Index(long uid,CreatorDirectory directory,NativeDetail[] details,
        NativePost[] posts,ShowRow[] shows,Dictionary<string,int> subjects,Dictionary<string,string[]> aliases){
        var result=new Dictionary<long,CreatorEpisodeTarget>();
        if(uid<=0||posts.Length==0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Any(s=>!s.Complete||s.Count!=s.Members.Length)||
            directory.Seasons.DistinctBy(s=>s.Id).Count()!=directory.Seasons.Length)return result;
        var own=posts.Where(p=>p.Uid==uid).ToArray();
        foreach(var post in own){
            if(post.Aid<=0||post.Bvid.Length!=12||!post.Bvid.StartsWith("BV",StringComparison.Ordinal)||
                !post.Bvid.All(char.IsAsciiLetterOrDigit)||post.Collection<=0||post.Episode<=0||
                post.Stage is not ("已受理" or "入集待核" or "等待排序" or "排序待核" or "已公开入集并核序")||
                own.Count(p=>p.Aid==post.Aid||p.Bvid==post.Bvid||p.Collection==post.Collection&&p.Episode==post.Episode)!=1)continue;
            var videos=directory.Videos.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).Take(2).ToArray();
            var rows=details.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).Take(2).ToArray();
            if(videos.Length!=1||rows.Length!=1)continue;
            var video=rows[0];var archive=videos[0];
            if(video.Aid!=post.Aid||video.Bvid!=post.Bvid||video.Title!=post.Title||video.State!=archive.State||
                archive.Aid!=post.Aid||archive.Bvid!=post.Bvid||archive.Title!=post.Title)continue;
            var group=directory.Seasons.SingleOrDefault(s=>s.Id==post.Collection);
            if(group==null||group.State is <0||group.Members.Count(a=>a==post.Aid)>1||
                directory.Seasons.Any(s=>s.Id!=post.Collection&&s.Members.Contains(post.Aid)))continue;
            bool pending=!group.Members.Contains(post.Aid);
            if(pending&&post.Stage=="已公开入集并核序")continue;
            string id=post.Collection.ToString(CultureInfo.InvariantCulture);
            var owners=shows.Where(s=>s.Season==id).Take(2).ToArray();
            if(owners.Length!=1||!subjects.TryGetValue(owners[0].Id,out int subject)||subject<=0||
                subjects.Values.Count(v=>v==subject)!=1||!aliases.TryGetValue(id,out var names))continue;
            var identity=new NativeAlias.Names(owners[0].Site,names);
            if(!identity.Usable||!identity.Exact(group.Title)||post.Title.Length>1024)continue;
            var title=post.Title.Normalize(NormalizationForm.FormKC);
            var labels=NativeOrder.Labels.Matches(title);
            if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out int episode)||episode!=post.Episode||
                !identity.Exact(title.Remove(labels[0].Index,labels[0].Length)))continue;
            result.Add(post.Aid,new(video,post,owners[0].Id,subject,group.Title,pending,directory.Captured));
        }
        return result;
    }

    internal bool StillBound(Store db){
        var owners=db.Shows().Where(s=>s.Season==Post.Collection.ToString(CultureInfo.InvariantCulture)).Take(2).ToArray();
        var subjects=db.NativeSubjectsFor(Post.Uid);
        return owners.Length==1&&owners[0].Id==ShowId&&subjects.GetValueOrDefault(ShowId)==Subject&&
            subjects.Values.Count(v=>v==Subject)==1&&db.NativePosts(Post.Uid).Contains(Post);
    }
}

internal sealed class CreatorEpisodeWindow:Window {
    readonly CreatorEpisodeTarget target;
    readonly Func<bool> current;
    readonly Func<int,int,CancellationToken,Task<string>>? lookup;
    readonly Action<string> copyText;
    readonly Func<CreatorEpisodeTarget,bool>? locateOriginal;
    readonly Button editOriginal=new(){Content="查看原稿",Name="OpenOriginalEpisode",Margin=new Thickness(0,0,8,0),
        ToolTip="在「稿件与合集」定位这条原稿，查看平台状态和合集归属。不会自动修改简介或投稿。"};
    readonly Button retry=new(){Content="重试",Name="RetryEpisodeLookup",Margin=new Thickness(0,0,8,0)};
    readonly Button terms=new(){Content="本作译名…",Name="EditEpisodeTerms",Margin=new Thickness(0,0,8,0),
        ToolTip="调整本作的机翻用词，只在本机保存，不改线上稿件。"};
    readonly Button copy=new(){Content="复制中文简介",Name="CopyEpisodeChinese",Margin=new Thickness(0,0,8,0)};
    readonly TextBox online=Field("上次同步的稿件简介"),candidate=Field("单集中文预览");
    readonly TextBlock status=CreatorVisual.Text("");
    CancellationTokenSource? reading;
    bool closed;

    internal CreatorEpisodeWindow(CreatorEpisodeTarget target,Func<bool> current,
        Func<int,int,CancellationToken,Task<string>>? lookup=null,Action<string>? copyText=null,Func<CreatorEpisodeTarget,bool>? locateOriginal=null){
        this.target=target;this.current=current;this.lookup=lookup;this.copyText=copyText??Clipboard.SetText;
        this.locateOriginal=locateOriginal;
        CreatorVisual.WindowStyle(this);
        Title="核对中文简介";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=850;Height=496;MinWidth=470;MinHeight=468;
        var body=new DockPanel{Margin=new Thickness(18)};
        var head=new StackPanel{Margin=new Thickness(0,0,0,8)};
        var title=CreatorVisual.Text(target.Video.Title,CreatorVisual.Ink,17,true);
        title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;
        title.ToolTip=target.Video.Title;
        head.Children.Add(title);
        head.Children.Add(CreatorVisual.Text($"{target.CollectionTitle} · 第 {target.Post.Episode} 话 · "+
            (target.Pending?"回执已匹配，尚未确认入集":"已核对合集成员")));
        head.Children.Add(CreatorVisual.Text($"{target.Video.Bvid} · Bangumi {target.Subject} · 合集 {target.Post.Collection}",CreatorVisual.Muted,12));
        DockPanel.SetDock(head,Dock.Top);body.Children.Add(head);
        var close=new Button{Content="关闭",IsCancel=true};
        var footer=new StackPanel{Margin=new Thickness(0,10,0,0)};
        footer.Children.Add(status);
        footer.Children.Add(new WrapPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
            Margin=new Thickness(0,10,0,0),Children={terms,retry,copy,editOriginal,close}});
        DockPanel.SetDock(footer,Dock.Bottom);body.Children.Add(footer);
        var left=Card($"平台简介  ·  {target.Captured.ToLocalTime():MM-dd HH:mm} 同步",online);
        var right=Card("单集中文预览  ·  仅供复制",candidate);
        var columns=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=2,Children={left,right}};
        columns.SizeChanged+=(_,e)=>{
            bool narrow=e.NewSize.Width<620;
            columns.Rows=narrow?2:1;columns.Columns=narrow?1:2;
            left.Margin=narrow?new Thickness(0,0,0,5):new Thickness(0,0,6,0);
            right.Margin=narrow?new Thickness(0,5,0,0):new Thickness(6,0,0,0);
        };
        body.Children.Add(columns);Content=body;
        online.Text=CreatorEpisodeTarget.OnlineText(target.Video);
        terms.Click+=(_,_)=>{
            if(reading!=null||!CheckCurrent())return;
            var editor=CreateTermEditor();
            editor.Owner=this;editor.ShowDialog();
        };
        retry.Click+=async(_,_)=>await RefreshAsync();
        copy.Click+=(_,_)=>Copy();
        editOriginal.Click+=(_,_)=>{
            if(!editOriginal.IsEnabled||this.locateOriginal==null||!CheckCurrent())return;
            try{
                if(this.locateOriginal(target)){Close();return;}
                State("当前目录无法唯一匹配原稿，请同步后再查看。");
            }catch(Exception e)when(e is not OutOfMemoryException){
                State("原稿暂时无法核对，未更改稿件。");
            }
        };
        Loaded+=async(_,_)=>await RefreshAsync();
        Closed+=(_,_)=>{closed=true;reading?.Cancel();};
    }
    internal CreatorTermWindow CreateTermEditor(){
        var editor=new CreatorTermWindow(target.Subject,target.CollectionTitle,CheckCurrent);
        editor.Saved+=async()=>await RefreshAsync(true);
        return editor;
    }
    static TextBox Field(string name){
        var field=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Padding=new Thickness(0),BorderThickness=new Thickness(0),Background=Brushes.Transparent,VerticalContentAlignment=VerticalAlignment.Top};
        System.Windows.Automation.AutomationProperties.SetName(field,name);
        return field;
    }
    static Border Card(string label,TextBox field){
        var title=CreatorVisual.Text(label,CreatorVisual.Muted,13,true);title.Margin=new Thickness(0,0,0,9);
        DockPanel.SetDock(title,Dock.Top);
        return CreatorVisual.Card(new DockPanel{Children={title,field}});
    }
    void State(string message,bool canCopy=false,bool canRetry=false){
        status.Text=message;
        status.Foreground=canRetry?CreatorVisual.Danger:canCopy?CreatorVisual.Success:CreatorVisual.Muted;
        copy.IsEnabled=canCopy;CreatorVisual.SetAction(copy,canCopy);
        editOriginal.IsEnabled=locateOriginal!=null&&(canCopy||canRetry)&&target.Video.State==0&&target.Post.Aid>0&&
            target.Post.Aid==target.Video.Aid&&target.Post.Bvid==target.Video.Bvid&&target.Post.Title==target.Video.Title;
        editOriginal.Visibility=editOriginal.IsEnabled?Visibility.Visible:Visibility.Collapsed;
        retry.IsEnabled=canRetry;retry.Visibility=canRetry?Visibility.Visible:Visibility.Collapsed;
    }
    bool CheckCurrent(){
        if(closed)return false;
        try{if(current())return true;}catch(Exception ex)when(ex is not OutOfMemoryException){}
        online.Clear();candidate.Clear();terms.IsEnabled=false;
        State("账号、目录或本机回执待重新核对，请关闭后同步再试。");
        return false;
    }
    internal async Task RefreshAsync(bool saved=false){
        if(reading!=null||!CheckCurrent())return;
        using var operation=new CancellationTokenSource();
        reading=operation;terms.IsEnabled=false;
        string prefix=saved?"本作译名已保存。":"";
        candidate.Clear();State(prefix+"正在查询本集简介并核对中文，关闭窗口可取消。");
        try{
            var text=lookup==null
                ?await BangumiSynopsis.EpisodeAsync(target.Subject,target.Post.Episode,operation.Token)
                :await lookup(target.Subject,target.Post.Episode,operation.Token);
            if(!CheckCurrent())return;
            terms.IsEnabled=true;
            string clean=BangumiSynopsis.ChineseEpisodeText(text);
            if(clean.Length==0){
                State(prefix+(string.IsNullOrWhiteSpace(text)?"本集暂无可用简介，可稍后重试。":"本集简介待译，可稍后重试。"),canRetry:true);
                return;
            }
            candidate.Text=clean;
            State(prefix+(target.Video.DescriptionReceived&&target.Video.Description.Trim()==clean?
                "本集中文与上次同步的简介一致。":"中文预览已准备好，复制不会更改平台稿件。"),true);
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            if(!CheckCurrent())return;
            terms.IsEnabled=true;
            State(prefix+(ex is IOException?"本集简介待译或暂时无法读取，请稍后重试。":
                "本集简介查询失败，请检查网络后重试。"),canRetry:true);
        }finally{reading=null;}
    }
    void Copy(){
        if(!copy.IsEnabled||!CheckCurrent()||candidate.Text.Length==0)return;
        try{copyText(candidate.Text);State("中文简介已复制。平台稿件未更改。",true);}
        catch(System.Runtime.InteropServices.ExternalException){State("剪贴板暂不可用，请重新复制。",true);}
    }
}
