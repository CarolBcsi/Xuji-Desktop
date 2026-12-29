using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class NativeArchivePanel:UserControl {
    internal event Action<NativeArchiveItem[]>? DeleteRequested;
    internal Func<long,int,long?,CancellationToken,Task<ProcessingReport>>? ReadProcessing{get;set;}
    readonly DockPanel listing;
    readonly Button processing=new(){Content="处理进度",Name="InspectCreatorProcessing",Margin=new(5,0,0,0),
        Padding=new(9,4,9,4),ToolTip="选择一条稿件，查看各分 P、清晰度转码及审核状态"};
    void CloseProcessing(){
        if(Content is CaptionOverview){Content=listing;return;}
        if(Content is not CreatorProcessingPanel pane)return;
        pane.Cancel();
        Content=listing;
    }
    internal async Task ShowProcessing(){
        if(!processing.IsEnabled||ReadProcessing is not {} read||Content!=listing)return;
        var aid=tabs.SelectedIndex==1?(members.SelectedItem as NativeArchiveMember)?.Aid:(videos.SelectedItem as NativeArchiveItem)?.Aid;
        if(aid is not >0||data.Videos.Where(x=>x.Aid==aid).Take(2).ToArray() is not [var target])return;
        var pane=new CreatorProcessingPanel(aid.Value,target.Bvid,target.Title,read,CreatorWorkspace.ProcessingError,CloseProcessing);
        Content=pane;
        await pane.Load(1,null);
    }
    readonly Button remove=new(){Name="DeleteSelectedSubmissions",Content="删除所选稿件…",Padding=new Thickness(10,4,10,4),Margin=new Thickness(8,0,0,0)};
    readonly Button all,clear,copyAid,copyBvid;
    readonly Button review;
    bool live,allowRemoval;
    internal bool AllowRemoval {
        set{if(allowRemoval!=value){allowRemoval=value;Details();}}
    }
    readonly TextBlock source=Text(),summary=Text(),status=Text();
    readonly TextBox query=new(){Name="CreatorArchiveQuery",Width=215,MaxLength=256,Padding=new Thickness(6,4,6,4),
        ToolTip="搜索标题、原因、编号、状态或合集。多个条件用空格隔开。"};
    readonly ComboBox filter=new(){Name="CreatorArchiveFilter",Width=128,
        ItemsSource=new[]{"全部状态","锁定","退回","审核中","仅自见","处理中","公开","公开限流","有原因","疑似漏集","归属待核","需复核","未入集公开"},SelectedIndex=0};
    readonly ComboBox groupFilter=new(){Name="CreatorGroupFilter",Width=128,Visibility=Visibility.Collapsed,
        ItemsSource=new[]{"全部合集","成员待核","空合集","含需复核稿件","已核对","名称不一致","展示名未知"},SelectedIndex=0};
    readonly TextBlock stateLabel=Text("稿件筛选");
    bool updating;
    string counts="";
    HashSet<long> reviewIds=[],assigned=[];
    internal static bool NeedsReview(int? state,string reason)=>state is -4 or -2||state==0&&NativeReview.TrafficAffected(0,reason);
    readonly DataGrid videos=Table(("稿件标题","Title",278),("状态","Status",140),("合集归属","Membership",211),
        ("AID","Aid",118),("BVID","Bvid",132),("原因","Reason",255),("资源编号","ResourceId",150));
    readonly DataGrid seasons=Table(("合集标题","Title",298),("合集编号","Id",130),("成员数","Size",120),("核对","Check",88),("状态码","State",90));
    readonly DataGrid members=Table(("顺序","Position",60),("合集展示名","DisplayLabel",290),("状态","Status",108),("AID","Aid",130),("BVID","Bvid",133));
    readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        MinHeight=42,MaxHeight=108,Margin=new Thickness(0,4,0,4),Padding=new Thickness(6),BorderThickness=new Thickness(0)};
    readonly TabControl tabs=new();
    NativeArchive data=new([],[]);
    static TextBlock Text(string text="")=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,4,3,4),
        FontSize=13,Foreground=CreatorVisual.Muted,VerticalAlignment=VerticalAlignment.Center};
    static DataGrid Table(params (string Caption,string Property,int Width)[] fields){
        var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,HeadersVisibility=DataGridHeadersVisibility.Column,
            CanUserAddRows=false,CanUserDeleteRows=false,RowHeight=31,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
            SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true,EnableColumnVirtualization=true,
            AlternatingRowBackground=Brushes.AliceBlue,ClipboardCopyMode=DataGridClipboardCopyMode.None};
        foreach(var (caption,key,width) in fields){
            var cell=new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            cell.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            cell.Setters.Add(new Setter(ToolTipProperty,new Binding(key)));
            grid.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=cell,Binding=new Binding(key){Mode=BindingMode.OneWay}});
        }
        return grid;
    }
    static Button Act(string text,Action click){
        var b=new Button{Content=text,Padding=new Thickness(10,4,10,4),Margin=new Thickness(5,0,0,0)};
        b.Click+=(_,_)=>click();return b;
    }

    public NativeArchivePanel():this(false){}
    internal void Browse(bool group,string state="全部状态",string text=""){
        CloseProcessing();
        updating=true;
        try{
            tabs.SelectedIndex=group&&data.Groups.Length>0?1:0;
            filter.SelectedItem=state;
            groupFilter.SelectedIndex=0;
            query.Text=text;
        }finally{updating=false;}
        Filter();
    }
    internal void Locate(string id){
        Browse(false,text:id);
        var rows=videos.Items.OfType<NativeArchiveItem>().Where(x=>id.Length>0&&(x.Bvid==id||x.Aid?.ToString()==id)).Take(2).ToArray();
        if(rows.Length==1){videos.SelectedItem=rows[0];videos.ScrollIntoView(rows[0]);}
    }
    internal bool LocateOriginal(CreatorEpisodeTarget target){
        var post=target.Post;
        if(!live||post.Aid<=0||post.Bvid.Length!=12||target.Video.State!=0||
            target.Video.Aid!=post.Aid||target.Video.Bvid!=post.Bvid||target.Video.Title!=post.Title||
            data.Videos.Where(v=>v.Aid==post.Aid||v.Bvid==post.Bvid).Take(2).ToArray() is not [var exact]||
            exact.Aid!=post.Aid||exact.Bvid!=post.Bvid||exact.Title!=post.Title||exact.State!=0)return false;
        Locate(post.Bvid);
        if(videos.SelectedItems.Count!=1||!ReferenceEquals(videos.SelectedItem,exact))return false;
        detail.Text=$"已定位原稿 av{post.Aid} · {post.Bvid}。可查看公开状态和合集归属，平台简介未更改。\n"+detail.Text;
        return true;
    }
    NativeArchivePanel(bool history){
        var root=new DockPanel{Margin=new Thickness(8)};
        listing=root;
        var reset=Act("重置",()=>Browse(tabs.SelectedIndex==1));
        reset.Name="ResetArchiveFilter";
        reset.ToolTip="重置本页筛选并取消稿件选择";
        query.ToolTip+=" Ctrl+F 定位搜索，Esc 清空搜索框。";
        summary.Foreground=CreatorVisual.Ink;summary.FontWeight=FontWeights.SemiBold;
        var tools=new WrapPanel{Margin=new Thickness(0,4,0,4),Children={CreatorVisual.Search(query,"标题、编号、合集…"),stateLabel,filter,groupFilter,reset}};
        review=Act("需复核",()=>filter.SelectedItem=filter.SelectedItem as string=="需复核"?"全部状态":"需复核");
        review.Name="FilterArchiveReview";
        review.ToolTip="快速切换需复核与全部状态，保留搜索词。数量为完整目录中的锁定、退回和公开限流稿件。";
        tools.Children.Add(review);
        all=Act("全选筛选结果",()=>{if(live&&tabs.SelectedIndex==0)videos.SelectAll();});
        clear=Act("清空选择",videos.UnselectAll);
        clear.Name="ClearArchiveSelection";clear.ToolTip="取消全部选中项，保留筛选条件（Esc）";
        all.Name="SelectArchiveResults";
        copyAid=Act("复制 AID",()=>Copy(true));copyBvid=Act("复制 BVID",()=>Copy(false));
        var old=Act("查看本机历史",History);
        if(!history){
            remove.ToolTip="从账号删除所选稿件，可能无法撤销。仅调整合集请使用移出成员或解散合集。";
            filter.ToolTip="需复核包含锁定、退回和公开限流。未入集公开仅显示合集成员已完整核对的结果。";
            videos.SelectionMode=DataGridSelectionMode.Extended;
            videos.ToolTip="按住 Ctrl 多选，按住 Shift 连选。更改筛选后重新选择。";
            tools.Children.Add(old);tools.Children.Add(all);tools.Children.Add(clear);
            tools.Children.Add(processing);
            tools.Children.Add(captions);
            captions.Click+=(_,_)=>OpenCaptions();
            processing.Click+=async(_,_)=>await ShowProcessing();
            System.Windows.Automation.AutomationProperties.SetName(all,"全选筛选结果");
            System.Windows.Automation.AutomationProperties.SetName(clear,"清空选择");
            remove.Click+=(_,_)=>{
                if(allowRemoval&&live&&tabs.SelectedIndex==0&&videos.SelectedItems.Count>0)
                    DeleteRequested?.Invoke(videos.SelectedItems.Cast<NativeArchiveItem>().ToArray());
            };
        }
        else source.Foreground=CreatorVisual.Danger;
        var header=new StackPanel{Children={source,tools,summary}};
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var copies=new WrapPanel{Children={copyAid,copyBvid,status},VerticalAlignment=VerticalAlignment.Center};
        CreatorVisual.HideEmpty(status,TextBlock.TextProperty);
        status.Foreground=CreatorVisual.Accent;
        detail.Background=Brushes.Transparent;
        var actions=new DockPanel{LastChildFill=false,VerticalAlignment=VerticalAlignment.Center};
        actions.Children.Add(copies);
        if(!history)actions.Children.Add(remove);
        DockPanel.SetDock(actions,Dock.Right);
        var foot=CreatorVisual.Card(new DockPanel{Children={actions,detail}},3,CreatorVisual.Surface);
        foot.Margin=new(0,4,0,0);
        DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var pair=new Grid();
        pair.ColumnDefinitions.Add(new(){Width=new(2,GridUnitType.Star)});pair.ColumnDefinitions.Add(new(){Width=new(3,GridUnitType.Star)});
        var memberTable=CreatorVisual.Table(members,"选择有成员的合集后显示稿件");
        Grid.SetColumn(memberTable,1);memberTable.Margin=new Thickness(8,0,0,0);
        ((DataGridTextColumn)videos.Columns[2]).Binding=CreatorLabels.Display<NativeArchiveItem>(r=>CreatorTableLayout.WithoutId(r.Membership));
        videos.Columns[2].SortMemberPath="Membership";
        CreatorTableLayout.Fit<NativeArchiveItem>(videos,
            [(-4,0),(116,0),(-3,0),(144,1140),(142,970),(-2,820),(152,1540)],
            (i,r)=>i switch{3=>r.Aid>0,4=>!string.IsNullOrWhiteSpace(r.Bvid),5=>CreatorTableLayout.Meaningful(r.Reason),
                6=>CreatorTableLayout.Meaningful(r.ResourceId)&&r.ResourceId!=r.Aid?.ToString(),_=>true});
        CreatorTableLayout.Fit<NativeArchiveGroup>(seasons,[(-1,0),(118,500),(78,0),(84,392),(80,720)]);
        CreatorTableLayout.Fit<NativeArchiveMember>(members,[(56,0),(-1,0),(92,0),(142,720),(136,536)]);
        pair.Children.Add(CreatorVisual.Table(seasons,"暂无可显示的合集"));pair.Children.Add(memberTable);
        remove.IsEnabledChanged+=(_,_)=>CreatorVisual.SetAction(remove,remove.IsEnabled,true);
        tabs.Items.Add(new TabItem{Header="全部稿件",Content=CreatorVisual.Table(videos,"暂无符合条件的稿件")});
        tabs.Items.Add(new TabItem{Header="合集与成员",Content=pair});
        root.Children.Add(tabs);Content=root;
        PreviewKeyDown+=(_,e)=>{
            if(Content is CaptionOverview)return;
            if(Content is CreatorProcessingPanel){
                if(e.Key==Key.Escape){CloseProcessing();e.Handled=true;}
                return;
            }
            if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){
                query.Focus();query.SelectAll();e.Handled=true;
            }else if(e.Key==Key.Escape&&clear.IsEnabled&&!filter.IsDropDownOpen&&
                !(query.IsKeyboardFocusWithin&&query.Text.Length>0)){
                videos.UnselectAll();e.Handled=true;
            }
        };
        foreach(var note in new[]{summary,source}){
            note.TextTrimming=TextTrimming.CharacterEllipsis;
            note.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=note});
        }
        SizeChanged+=(_,e)=>{
            bool small=e.NewSize.Width<950||e.NewSize.Height<440;
            root.Margin=small?new(3):new(8);
            stateLabel.Visibility=small?Visibility.Collapsed:Visibility.Visible;
            query.Width=small?Math.Clamp(e.NewSize.Width-505,112,226):240;
            filter.Width=groupFilter.Width=small?108:140;
            processing.Content=e.NewSize.Width<550?"进度":"处理进度";
            old.Content=small?"历史":"查看本机历史";
            all.Content=small?"全选":"全选筛选结果";all.ToolTip="全选当前筛选结果";
            clear.Content=small?"清空":"清空选择";
            tools.Margin=small?new(0):new(0,4,0,4);
            detail.MaxHeight=small?52:108;
            detail.Margin=small?new(0):new(0,3,0,3);
            detail.Padding=small?new(4,2,4,2):new(6);
            detail.FontSize=small?13:14;
            foot.Padding=small?new(3):new(6);
            copies.MaxWidth=small?168:245;
            foreach(var button in tools.Children.OfType<Button>().Concat([copyAid,copyBvid,remove]))
                button.Padding=small?new(5,3,5,3):new(10,4,10,4);
            foreach(var note in new[]{summary,source}){
                note.Margin=small?new(2,1,2,2):new(3,4,3,4);
                note.MaxHeight=small?22:double.PositiveInfinity;
            }
        };
        videos.SelectionChanged+=(_,_)=>Details();
        members.SelectionChanged+=(_,_)=>Details();
        seasons.SelectionChanged+=(_,_)=>{
            members.ItemsSource=(seasons.SelectedItem as NativeArchiveGroup)?.Members;
            if(members.Items.Count>0)SelectMember();
            Details();
        };
        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource==tabs)Filter();};
        query.TextChanged+=(_,_)=>Filter();
        filter.SelectionChanged+=(_,_)=>Filter();
        groupFilter.SelectionChanged+=(_,_)=>Filter();
        SetDirectory(null);
    }
    internal void SetAccountDirectory(CreatorDirectory directory,long uid){
        // An exact report can outlive an account switch. Never expose an old
        // account's labels, selected row or actions to the next one.
        SetDirectory(uid<=0||NativeMemberTitles.BoundToDifferentAccount(directory,uid)?null:directory);
    }
    public void SetDirectory(CreatorDirectory? directory){
        captionDirectory=directory;
        if(directory==null)Show(new([],[]),"尚未同步。这里只显示账号可见的稿件、状态及平台返回的原因。");
        else Show(NativeArchive.Directory(directory),$"目录快照 · {directory.Captured.ToLocalTime():yyyy-MM-dd HH:mm}   稿件 {directory.Videos.Length} 条  ·  合集 {directory.Seasons.Length} 个   审核状态以同步时为准",true);
    }
    public void SetVideos(DirectoryVideo[] rows)=>Show(NativeArchive.List(rows),"已同步账号可见稿件，未返回合集关系。");
    public void SetOpenVideos(CreatorOpenVideo[] rows)=>Show(NativeArchive.Open(rows),"开放平台 · 只显示账号可见稿件，未返回合集关系；编号缺失仍保留该行。");
    void Show(NativeArchive next,string caption,bool full=false){
        if(Content is CreatorProcessingPanel pane&&(!full||!next.Videos.Any(x=>x.Aid==pane.Aid&&x.Bvid==pane.Bvid)))CloseProcessing();
        if(Content is CaptionOverview)Content=listing;
        if(!full)captionDirectory=null;
        captions.IsEnabled=full&&next.Groups.Length>0;
        live=full;
        source.Text=caption;data=next;
        reviewIds=data.Videos.Where(x=>x.Aid>0&&NeedsReview(x.State,x.Reason)).Select(x=>x.Aid!.Value).ToHashSet();
        review.Content=$"需复核 {data.Videos.Count(x=>NeedsReview(x.State,x.Reason))}";
        review.IsEnabled=data.Videos.Length>0;
        assigned=data.Groups.SelectMany(x=>x.Members.Select(m=>m.Aid)).ToHashSet();
        int Count(string key)=>data.Videos.Count(x=>x.Matches(key,""));
        counts=$"锁定 {Count("锁定")}   退回 {Count("退回")}   审核中 {Count("审核中")}   公开限流 {Count("公开限流")}   "+
            (data.Groups.Length==0?"归属未知":$"疑似漏集 {Count("疑似漏集")}   归属待核 {Count("归属待核")}");
        updating=true;
        try{
            videos.ItemsSource=seasons.ItemsSource=members.ItemsSource=null;
            if(data.Groups.Length==0)tabs.SelectedIndex=0;
            ((TabItem)tabs.Items[1]).IsEnabled=data.Groups.Length!=0;
            if(data.Videos.Length==0&&data.Groups.Length==0){filter.SelectedIndex=groupFilter.SelectedIndex=0;query.Clear();}
        }finally{updating=false;}
        Filter();
    }
    void SelectMember(){
        var rows=members.Items.Cast<NativeArchiveMember>();
        var words=CreatorVisual.Terms(query.Text);
        var match=rows.FirstOrDefault(m=>words.Any(w=>w.Equals(m.Bvid,StringComparison.OrdinalIgnoreCase)||
            w.Equals("av"+m.Aid,StringComparison.OrdinalIgnoreCase)))??
            rows.FirstOrDefault(m=>words.Any(w=>m.MemberTitle?.Contains(w,StringComparison.OrdinalIgnoreCase)==true||
                m.Title.Contains(w,StringComparison.OrdinalIgnoreCase)))??
            rows.FirstOrDefault(m=>groupFilter.SelectedIndex==5&&m.TitleMismatch||groupFilter.SelectedIndex==6&&m.MemberTitle==null);
        if(match!=null){members.SelectedItem=match;members.ScrollIntoView(match);}
        else if(members.Items.Count>0)members.SelectedIndex=0;
    }
    void Filter(){
        if(updating)return;
        bool groupsPage=tabs.SelectedIndex==1;
        bool complete=data.Groups.Length>0&&data.Groups.All(g=>g.Complete);
        var words=CreatorVisual.Terms(query.Text);
        string choice=filter.SelectedItem as string??"全部状态";
        bool Matches(NativeArchiveItem v)=>choice switch{
            "需复核"=>NeedsReview(v.State,v.Reason),
            "未入集公开"=>complete&&v.State==0&&v.Aid is >0&&!v.Uncertain&&!assigned.Contains(v.Aid.Value),
            _=>v.Matches(choice,"")
        };
        bool GroupMatches(NativeArchiveGroup g)=>groupFilter.SelectedIndex switch{
            1=>!g.Complete,2=>g.Complete&&g.Members.Length==0,3=>g.Members.Any(m=>reviewIds.Contains(m.Aid)),
            4=>g.Complete,5=>g.Members.Any(m=>m.TitleMismatch),6=>g.Members.Any(m=>m.MemberTitle==null),_=>true
        };
        stateLabel.Text=groupsPage?"合集筛选":"稿件筛选";
        review.Visibility=groupsPage?Visibility.Collapsed:Visibility.Visible;
        review.Foreground=choice=="需复核"?CreatorVisual.Accent:CreatorVisual.Ink;
        review.Background=choice=="需复核"?CreatorVisual.AccentSurface:Brushes.White;
        filter.Visibility=all.Visibility=clear.Visibility=remove.Visibility=groupsPage?Visibility.Collapsed:Visibility.Visible;
        groupFilter.Visibility=groupsPage?Visibility.Visible:Visibility.Collapsed;
        videos.UnselectAll();
        if(groupsPage){
            var groups=data.Groups.Where(s=>GroupMatches(s)&&words.All(word=>s.Matches(word)||
                s.Members.Any(m=>("av"+m.Aid).Equals(word,StringComparison.OrdinalIgnoreCase)))).ToArray();
            seasons.ItemsSource=groups;
            members.ItemsSource=null;
            if(groups.Length>0){
                seasons.SelectedIndex=0;
                if(seasons.SelectedItem is NativeArchiveGroup first){
                    members.ItemsSource=first.Members;
                    SelectMember();
                }
            }
            summary.Text=$"合集 {groups.Length}/{data.Groups.Length}   已核对 {groups.Count(x=>x.Complete)}   成员待核 {groups.Count(x=>!x.Complete)}"+
                $"   名称不一致 {groups.Sum(g=>g.Members.Count(m=>m.TitleMismatch))} 条   展示名未知 {groups.Sum(g=>g.Members.Count(m=>m.MemberTitle==null))} 条";
        }else{
            var results=data.Videos.Where(v=>Matches(v)&&words.All(word=>v.Matches("",word))).ToArray();
            videos.ItemsSource=results;
            if(results.Length>0&&!live)videos.SelectedIndex=0;
            summary.Text=$"稿件 {results.Length}/{data.Videos.Length}   全部目录 · {counts}";
        }
        Details();
    }
    void Details(){
        int count=videos.SelectedItems.Count;
        remove.Content=count>1?$"批量删除 {count} 条…":"删除所选稿件…";
        var canSelect=live&&tabs.SelectedIndex==0&&videos.Items.Count>0;
        all.IsEnabled=canSelect&&count!=videos.Items.Count;
        clear.IsEnabled=canSelect&&count>0;
        remove.IsEnabled=allowRemoval&&canSelect&&count>0;
        processing.IsEnabled=live&&ReadProcessing!=null&&(tabs.SelectedIndex==1?
            members.SelectedItem is NativeArchiveMember{Aid:>0}:count==1&&videos.SelectedItem is NativeArchiveItem{Aid:>0});
        var selected=videos.SelectedItems.Cast<NativeArchiveItem>();
        copyAid.IsEnabled=tabs.SelectedIndex==1?members.SelectedItem is NativeArchiveMember{Aid:>0}:count>0&&selected.All(x=>x.Aid>0);
        copyBvid.IsEnabled=tabs.SelectedIndex==1?members.SelectedItem is NativeArchiveMember m0&&m0.Bvid.Length>0:
            count>0&&selected.All(x=>!string.IsNullOrWhiteSpace(x.Bvid));
        copyAid.ToolTip=count>1?"复制全部选中稿件的 AID，每行一个":"复制当前稿件的 AID";
        copyBvid.ToolTip=count>1?"复制全部选中稿件的 BVID，每行一个":"复制当前稿件的 BVID";
        status.Text="";
        detail.Foreground=CreatorVisual.Ink;
        if(tabs.SelectedIndex==1){
            var chosen=seasons.SelectedItem as NativeArchiveGroup;
            detail.Text=members.SelectedItem is NativeArchiveMember m?$"{chosen?.Title} · 第 {m.Position} 项 · {m.Status} · {m.TitleCheck}\n"+
                $"合集展示名　{m.MemberTitle??"未核实"}\n稿件标题　{m.Title}\n合集 {chosen?.Id} · av{m.Aid} · {m.Bvid}":
                chosen is {} group?$"{group.Title} · {group.Check} · 成员 {group.Size} · 合集 {group.Id}":"没有匹配的合集。";
            return;
        }
        if(count>1){
            int online=selected.Count(x=>x.State==0);
            int locked=selected.Count(x=>x.State==-4),returned=selected.Count(x=>x.State==-2);
            detail.Text=$"已选 {count} 条 · 公开 {online} · 退回 {returned} · 锁定 {locked} · 其他 {count-online-returned-locked}\n"+
                (online>0?"包含公开稿件，删除会从账号移除视频。":"复制编号会包含全部选中稿件，删除前需逐项核对。");
            detail.Foreground=online>0?CreatorVisual.Danger:CreatorVisual.Ink;
            return;
        }
        if(videos.SelectedItem is NativeArchiveItem selectedItem&&live&&selectedItem.State==0)
            detail.Foreground=CreatorVisual.Danger;
        detail.Text=videos.SelectedItem is NativeArchiveItem v?$"{(live&&v.State==0?"删除将移除公开稿件 · ":"")}{v.Label} · {v.Membership} · {v.Title}\n"+
            (string.IsNullOrWhiteSpace(v.Reason)?"":"平台说明："+v.Reason+" · ")+
            string.Join(" · ",new[]{v.Aid>0?$"av{v.Aid}":"",v.Bvid,
                CreatorTableLayout.Meaningful(v.ResourceId)&&v.ResourceId!=v.Aid?.ToString()?"资源 "+v.ResourceId:""}.Where(CreatorTableLayout.Meaningful)):
            videos.Items.Count>0?"选择稿件查看详情。Ctrl 多选，Shift 连选，Esc 清空选择。":
            data.Videos.Length==0?"暂无可显示的稿件。":"没有匹配的稿件，请调整筛选。";
    }
    internal string[] SelectedCodes(bool aid){
        if(tabs.SelectedIndex==1)return members.SelectedItem is NativeArchiveMember m?[aid?m.Aid.ToString():m.Bvid]:[];
        return videos.SelectedItems.Cast<NativeArchiveItem>().Select(x=>aid?x.Aid?.ToString()??"":x.Bvid).ToArray();
    }
    void Copy(bool aid){
        var codes=SelectedCodes(aid);
        if(codes.Length==0||codes.Any(string.IsNullOrWhiteSpace)){status.Text="未选稿件或该编号未返回。";return;}
        try{Clipboard.SetText(string.Join(Environment.NewLine,codes));status.Text=$"已复制 {codes.Length} 个编号";}
        catch(System.Runtime.InteropServices.ExternalException){status.Text="剪贴板正忙，请稍后再试。";}
    }

    // Open read-only history separately; a local file never replaces the live data.
    void History()=>BuildHistoryWindow(NativeArchiveHistory.Reports,NativeArchiveHistory.Load).ShowDialog();
    internal Window BuildHistoryWindow(Func<string[]> reports,Func<string,NativeArchiveHistory> load){
        var panel=new NativeArchivePanel(true);
        var box=new ComboBox{MinWidth=270,Margin=new Thickness(12,4,12,0)};
        var layout=new DockPanel();DockPanel.SetDock(box,Dock.Top);
        layout.Children.Add(box);layout.Children.Add(panel);
        var window=new Window{Title="仅查看 · 本机历史目录（非实时）",Owner=Window.GetWindow(this),
            Width=1030,Height=660,MinWidth=580,MinHeight=420,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=layout};
        CreatorVisual.WindowStyle(window);
        int request=0;
        window.Closed+=(_,_)=>request++;
        window.Loaded+=async (_,_)=>{
            panel.source.Text="正在查找本机历史目录…";
            try{
                var names=await Task.Run(reports);
                if(!window.IsVisible)return;
                box.ItemsSource=names;
                if(names.Length!=0)box.SelectedIndex=0;
                else panel.source.Text="暂无本机历史目录。";
            }catch(Exception){panel.source.Text="本机历史目录暂不可用。";}
        };
        box.SelectionChanged+=async (_,_)=>{
            if(box.SelectedItem is not string name)return;
            int current=++request;
            panel.Show(new([],[]),"正在核对历史报告…");
            try{
                var report=await Task.Run(()=>load(name));
                if(current!=request)return;
                panel.Show(report.View,$"本机历史 · 非实时 · UID {report.Uid} · {report.Captured.ToLocalTime():yyyy-MM-dd HH:mm} · 不参与自动排片");
            }catch(Exception){if(current==request)panel.source.Text="报告不可读或未通过校验，未载入。";}
        };
        return window;
    }
}
