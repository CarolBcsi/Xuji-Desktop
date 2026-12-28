using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class HomePanel : UserControl {
    public event Action<string>? Navigate;
    static SolidColorBrush BrushOf(string color){
        var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();return brush;
    }
    static readonly Brush Ink=BrushOf("#19253D"),Accent=BrushOf("#414ABF"),Soft=BrushOf("#586982"),
        Line=BrushOf("#E1E6F2"),Success=BrushOf("#087963"),Tint=BrushOf("#EDF0FF"),Warning=BrushOf("#935713");
    static readonly FontFamily Icons=new("Segoe MDL2 Assets"),Digits=new("Segoe UI Variable Display, Segoe UI");
    static TextBlock Text(string value,int size=14,Brush? color=null,bool strong=false)=>new(){
        Text=value,FontSize=size,Foreground=color??Ink,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
        TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center
    };
    static TextBlock Glyph(string key,Brush color,int size=17){
        var symbol=Text(key,size,color);symbol.FontFamily=Icons;
        symbol.HorizontalAlignment=HorizontalAlignment.Center;return symbol;
    }
    readonly TextBlock status=Text("",13,Accent,true),current=Text("",21,Ink,true),
        next=Text("",14,Accent,true),account=Text("",13,Soft);
    readonly TextBlock tracking=Text("—",27,Ink,true),downloads=Text("—",27,Ink,true),
        publishing=Text("—",27,Ink,true),receipts=Text("—",27,Ink,true);
    readonly TextBlock[] news=Enumerable.Range(0,4).Select(_=>Text("",13,Ink)).ToArray();
    readonly TextBlock[] stamps=Enumerable.Range(0,4).Select(_=>Text("",12,Soft)).ToArray();
    readonly Button taskLink,nextLink;
    readonly TextBlock stateIcon=Glyph("\uE9D2",Accent,15);
    readonly UniformGrid stats=new(){Columns=4,Margin=new Thickness(0,4,0,2)};
    readonly UniformGrid steps=new(){Columns=3};
    readonly WrapPanel quickTools=new(){Margin=new(0,2,0,0)};
    readonly TextBlock quickReview=Text("打码审阅",13,Ink,true);
    internal Func<CreatorWorkspace>? PostingTools {get;set;}
    readonly DockPanel shortcut=new(){Margin=new Thickness(5,8,5,3)};
    readonly TextBlock stageTitle=Text("本机投稿回执",14,Ink,true);
    readonly TextBlock stageSummary=Text("",13,Soft);
    readonly Grid meter=new(){Height=6,Margin=new Thickness(0,10,0,2)};
    readonly Button logLink,summaryLink;
    readonly DockPanel hero=new();
    readonly List<TextBlock> highlights=[];
    readonly TextBlock more=Text("全部记录  ›",13,Accent,true);
    Brush accent=Accent;
    bool showSummary=true,isCompact;
    internal void SetCompact(bool compact,bool spacious){
        isCompact=compact;
        taskLink.Padding=compact?new Thickness(17,9,17,9):new Thickness(22,15,22,15);
        current.FontSize=compact?19:21;
        current.Margin=compact?new(0,5,0,4):new(0,7,0,6);
        logLink.Padding=compact?new(12,8,12,8):new(14,12,14,12);
        SizeArt();
        foreach(var button in stats.Children.OfType<Button>().Concat(steps.Children.OfType<Button>()))
            button.Padding=compact?new Thickness(12,8,12,8):spacious?new Thickness(18,16,18,16):new Thickness(14,12,14,12);
    }
    void SizeArt(){
        var art=hero.Children[0];
        art.Visibility=ActualWidth is >0 and <635?Visibility.Collapsed:Visibility.Visible;
        if(art is Image image){
            image.Width=isCompact?104:149;
            image.Height=isCompact?68:102;
        }
    }
    internal void Configure(DeskOptions settings,DeskPalette palette){
        var fill=new LinearGradientBrush(DeskPalette.Parse(palette.Surface),DeskPalette.Parse(palette.Active),6);
        fill.Freeze();taskLink.Background=fill;
        accent=DeskPalette.Paint(palette.Ink);
        status.Foreground=next.Foreground=more.Foreground=accent;
        foreach(var glyph in highlights)glyph.Foreground=accent;
        nextLink.Background=DeskPalette.Paint(palette.Surface);
        var art=Illustration(palette);
        DockPanel.SetDock(art,Dock.Right);hero.Children.RemoveAt(0);hero.Children.Insert(0,art);
        SizeArt();
        stats.Visibility=settings.ShowStats?Visibility.Visible:Visibility.Collapsed;
        showSummary=settings.ShowStatus;
        summaryLink.Visibility=showSummary&&stageSummary.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        logLink.Visibility=settings.ShowNews?Visibility.Visible:Visibility.Collapsed;
        steps.Visibility=shortcut.Visibility=settings.ShowShortcuts?Visibility.Visible:Visibility.Collapsed;
        quickTools.Visibility=settings.ShowShortcuts?Visibility.Visible:Visibility.Collapsed;
    }

    Button Link(string page,UIElement content,Brush? fill=null){
        var button=new Button{Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,
            VerticalContentAlignment=VerticalAlignment.Center,Background=fill??Brushes.White,
            BorderBrush=Line,BorderThickness=new Thickness(1),Padding=new Thickness(14,12,14,12),
            Margin=new Thickness(5),Cursor=System.Windows.Input.Cursors.Hand};
        Target(button,page);
        button.Click+=(_,_)=>Navigate?.Invoke((string)button.Tag);
        return button;
    }
    static void Target(Button button,string page){
        if(Equals(button.Tag,page))return;
        button.Tag=page;
        var title=page switch{
            "B站投稿与扫码登录"=>"B 站投稿与回查","多源追番与自动下载"=>"我的追番",
            "实际逐集进度"=>"逐集进度","Bangumi"=>"添加追番",_=>page
        };
        button.ToolTip="打开"+title;
        AutomationProperties.SetName(button,title);
    }
    Button Guide(string icon,string title,string tip,string page){
        var stack=new StackPanel();
        var row=new DockPanel();
        var arrow=Glyph("\uE76C",Soft,11);DockPanel.SetDock(arrow,Dock.Right);row.Children.Add(arrow);
        var symbol=Glyph(icon,Accent);symbol.Margin=new Thickness(0,0,9,0);row.Children.Add(symbol);
        highlights.Add(symbol);
        row.Children.Add(Text(title,15,Ink,true));stack.Children.Add(row);
        var detail=Text(tip,13,Soft);detail.Margin=new Thickness(0,7,0,0);stack.Children.Add(detail);
        return Link(page,stack);
    }
    Button Metric(string label,string icon,TextBlock count,string page,string shade,string color){
        var stack=new StackPanel();
        var row=new DockPanel();
        var badge=new Border{Width=27,Height=27,CornerRadius=new CornerRadius(8),
            Background=BrushOf(shade),Child=Glyph(icon,BrushOf(color),15)};
        DockPanel.SetDock(badge,Dock.Right);
        row.Children.Add(badge);row.Children.Add(Text(label,13,Soft));stack.Children.Add(row);
        count.FontFamily=Digits;
        count.Margin=new Thickness(0,3,0,0);stack.Children.Add(count);
        var link=Link(page,stack);
        AutomationProperties.SetName(link,label);
        link.SetBinding(AutomationProperties.HelpTextProperty,new System.Windows.Data.Binding(nameof(TextBlock.Text)){
            Source=count,StringFormat=label+" {0}，"+link.ToolTip});
        return link;
    }
    static FrameworkElement Illustration(DeskPalette? palette=null){
        // A single frozen drawing, with no render loop, bitmap or shadow cache.
        var drawing=new DrawingGroup();
        using(var dc=drawing.Open()){
            foreach(var (x,y,w,c) in new[]{(94,31,88,BrushOf(palette?.Active??"#CCCDD4FF")),(67,20,93,DeskPalette.Paint(palette?.Glow??"#ABB3FD",138)),(40,12,96,BrushOf(palette?.Accent??"#FF626AE2"))}){
                var r=new Rect(x,y,w,65);
                dc.PushTransform(new RotateTransform(-9,x+46,y+32));
                dc.DrawRoundedRectangle(c,null,r,13,13);
                if(x==40){
                    dc.DrawGeometry(Brushes.White,null,Geometry.Parse("M 80,30 Q 78,29 78,32 L 78,57 Q 78,60 81,58 L 101,46 Q 103,44 100,42 Z"));
                    dc.DrawRoundedRectangle(BrushOf("#99FFFFFF"),null,new Rect(52,67,49,2.5),1,1);
                }
                dc.Pop();
            }
        }
        drawing.Freeze();
        return new Image{Source=new DrawingImage(drawing),Width=149,Height=102,
            HorizontalAlignment=HorizontalAlignment.Right,IsHitTestVisible=false,Margin=new Thickness(18,0,8,0)};
    }
    public HomePanel(){
        Background=Brushes.Transparent;
        var body=new StackPanel{MaxWidth=1480,Margin=new Thickness(0,0,0,8)};
        KeyboardNavigation.SetDirectionalNavigation(body,KeyboardNavigationMode.Local);
        SizeChanged+=(_,_)=>SizeArt();
        Content=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=body};
        var art=Illustration();DockPanel.SetDock(art,Dock.Right);hero.Children.Add(art);
        var flow=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var head=new StackPanel{Orientation=Orientation.Horizontal};
        stateIcon.Margin=new Thickness(0,0,7,0);
        head.Children.Add(stateIcon);head.Children.Add(status);
        flow.Children.Add(head);
        current.Margin=new Thickness(0,7,0,6);flow.Children.Add(current);
        flow.Children.Add(account);hero.Children.Add(flow);
        var fill=new LinearGradientBrush(Color.FromRgb(246,248,255),Color.FromRgb(223,228,255),6);fill.Freeze();
        taskLink=Link("B站投稿与扫码登录",hero,fill);
        taskLink.Name="HomeFlowStatus";
        taskLink.Padding=new Thickness(22,15,22,15);
        body.Children.Add(taskLink);
        stats.Children.Add(Metric("已追踪","\uE8F1",tracking,"多源追番与自动下载","#ECEEFF","#5158D6"));
        stats.Children.Add(Metric("开启下载","\uE896",downloads,"多源追番与自动下载","#E0F5F0","#087963"));
        stats.Children.Add(Metric("开启投稿","\uE898",publishing,"多源追番与自动下载","#FFF0DE","#A76122"));
        stats.Children.Add(Metric("账号回执","\uE8EF",receipts,"B站投稿与扫码登录","#F0EBFF","#8060CC"));
        ((Button)stats.Children[3]).ToolTip="本机已记录 AID 和 BVID 的当前账号回执。打开投稿与回查。";
        body.Children.Add(stats);
        var stageLine=new DockPanel();
        stageTitle.Margin=new Thickness(0,0,16,0);
        stageLine.Children.Add(stageTitle);stageLine.Children.Add(stageSummary);
        foreach(string color in new[]{"#11977F","#D49326","#CC5468","#ADB8D1"}){
            meter.ColumnDefinitions.Add(new ColumnDefinition());
            var band=new Border{CornerRadius=new CornerRadius(3),Margin=new Thickness(0,0,2,0),Background=BrushOf(color)};
            Grid.SetColumn(band,meter.Children.Count);meter.Children.Add(band);
        }
        summaryLink=Link("B站投稿与扫码登录",new StackPanel{Children={stageLine,meter}});
        summaryLink.Visibility=Visibility.Collapsed;
        body.Children.Add(summaryLink);
        nextLink=Link("环境与路径",next,Tint);nextLink.Padding=new Thickness(10,5,10,5);
        nextLink.Margin=new Thickness(4,0,0,0);nextLink.BorderThickness=new Thickness(0);
        DockPanel.SetDock(nextLink,Dock.Right);shortcut.Children.Add(nextLink);
        shortcut.Children.Add(Text("常用操作",16,Ink,true));body.Children.Add(shortcut);
        steps.Children.Add(Guide("\uE710","添加追番","搜索 Bangumi，核对季度","Bangumi"));
        steps.Children.Add(Guide("\uE9D5","核对分集","对照原片、成片和合集","实际逐集进度"));
        steps.Children.Add(Guide("\uE713","环境与路径","设置工具和存储位置","环境与路径"));
        body.Children.Add(steps);
        void Quick(string label,string hint,Action<CreatorWorkspace> open,TextBlock? content=null){
            var button=new Button{Content=content??Text(label,13,Ink,true),Margin=new(5,2,2,6),ToolTip=hint,
                Padding=new(12,6,12,6),BorderBrush=Line,Background=Brushes.White};
            AutomationProperties.SetName(button,label);
            button.Click+=(_,_)=>{
                Navigate?.Invoke("B站投稿与扫码登录");
                if(PostingTools?.Invoke() is {} desk)open(desk);
            };
            quickTools.Children.Add(button);
        }
        Quick("停投与恢复","核对退回原因，调整普通或分 P 投稿",s=>s.OpenDailyHolds());
        Quick("打码审阅","查看整集打码副本并选择遮挡样式",s=>s.OpenMosaicReview(),quickReview);
        Quick("批量投稿","核对多集或多 P 成片",s=>s.OpenDailyBatch());
        Quick("空间管理","查看磁盘占用与自动回收记录",s=>s.OpenStorage());
        body.Children.Add(quickTools);
        var log=new StackPanel();
        var caption=new DockPanel{Margin=new Thickness(0,0,0,9)};
        DockPanel.SetDock(more,Dock.Right);caption.Children.Add(more);
        var clock=Glyph("\uE81C",Accent,15);clock.Margin=new(0,0,7,0);
        highlights.Add(clock);caption.Children.Add(clock);
        caption.Children.Add(Text("最近动态",16,Ink,true));log.Children.Add(caption);
        for(int i=0;i<news.Length;i++){
            var row=new DockPanel{Margin=new Thickness(0,4,0,4)};
            stamps[i].FontFamily=new FontFamily("Segoe UI");stamps[i].MinWidth=110;
            row.Children.Add(stamps[i]);
            var line=news[i];line.TextWrapping=TextWrapping.NoWrap;line.TextTrimming=TextTrimming.CharacterEllipsis;
            row.Children.Add(line);log.Children.Add(row);
        }
        logLink=Link("运行记录",log);body.Children.Add(logLink);
        PreviewKeyDown+=(_,e)=>{
            if(Keyboard.Modifiers!=ModifierKeys.None||e.Key is not (Key.Home or Key.End))return;
            var target=e.Key==Key.Home?taskLink:logLink.IsVisible?logLink:
                steps.IsVisible?(Button)steps.Children[steps.Children.Count-1]:summaryLink.IsVisible?summaryLink:
                stats.IsVisible?(Button)stats.Children[stats.Children.Count-1]:taskLink;
            if(target.Focus()){target.BringIntoView();e.Handled=true;}
        };
    }
    internal void Refresh(Store store,CreatorWorkspace? studio){
        // Use the same current binding and switch definitions as 我的追番. A legacy
        // library row without a calendar entry cannot grant upload permission.
        quickTools.Visibility=shortcut.Visibility;
        quickReview.Text=studio?.DailyMosaicLabel??"打码审阅";
        var directory=studio?.CurrentDirectory;
        var uid=studio?.CurrentUid??0;
        bool suggest=shortcut.Visibility==Visibility.Visible;
        bool metrics=stats.Visibility==Visibility.Visible;
        int bound=0,watched=0,allowed=0,missing=0;
        if(metrics||suggest){
            var calendar=store.BangumiEntries().Select(x=>x.Id).ToHashSet();
            var links=store.BangumiOwners().Where(x=>calendar.Contains(x.Key)).Select(x=>x.Value).ToHashSet();
            foreach(var show in store.Shows()){
                if(!show.Tracking||Store.IsOfflineSample(show))continue;
                if(!links.Contains(show.Id)){missing++;continue;}
                bound++;
                if(!show.Download)continue;
                watched++;
                if(show.Upload)allowed++;
            }
        }
        var posts=uid>0&&(metrics||suggest||showSummary)?store.NativePosts(uid):[];
        var unresolved=posts.Count(p=>p.Aid<=0||string.IsNullOrEmpty(p.Bvid));
        var live=studio?.ContinuousRunning==true;
        var stage=studio?.StageLabel;
        bool preparing=Window.GetWindow(this) is MainWindow {PreparingFlow:true};
        bool paused=stage?.Contains("暂停")==true;
        bool active=live||preparing||studio?.IsSyncing==true;
        status.Text=live?studio!.ActiveFlowLabel:preparing?"追番下载与准备中":
            studio?.IsSyncing==true?"投稿工作台处理中":paused?"投稿流程暂停":
            store.Control().Intent=="simulation"?LocalState(store):"全流程未启动";
        bool heldState=paused||status.Text.Contains("暂停");
        stateIcon.Text=heldState?"\uE769":active?"\uE768":"\uE9D2";
        stateIcon.Foreground=status.Foreground=heldState?Warning:active?Success:accent;
        if(showSummary&&posts.Length>0){
            int done=0,pending=0,held=0;
            foreach(var post in posts){
                if(post.Aid<=0||string.IsNullOrEmpty(post.Bvid))continue;
                if(post.Stage=="已公开入集并核序")done++;
                else if(post.Stage is "已受理" or "等待排序" or "入集待核" or "排序待核")pending++;
                else held++;
            }
            stageSummary.Text=$"已公开核序 {done}    ·    回查中 {pending}    ·    其他状态 {held}    ·    待确认 {unresolved}";
            int n=0;
            foreach(int count in new[]{done,pending,held,unresolved}){
                var column=meter.ColumnDefinitions[n++];
                if(column.Width.Value!=count)column.Width=new GridLength(count,GridUnitType.Star);
            }
            summaryLink.ToolTip="按当前账号的本机投稿回执统计，点击查看稿件与回查记录。";
        }else stageSummary.Text="";
        summaryLink.Visibility=showSummary&&posts.Length>0?Visibility.Visible:Visibility.Collapsed;
        tracking.Text=bound.ToString("N0");
        downloads.Text=watched.ToString("N0");
        publishing.Text=allowed.ToString("N0");
        receipts.Text=uid>0?(posts.Length-unresolved).ToString("N0"):"—";
        account.Text=uid<=0?"可先添加追番、核对本地素材，登录后同步账号目录。":
            directory==null?"账号已登录，正在等待完整目录。":
            $"账号目录   {directory.Videos.Length:N0} 条稿件    ·    {directory.Seasons.Length:N0} 个合集    ·    {directory.Captured.ToLocalTime():MM-dd HH:mm} 同步";
        current.Text=stage is null or "待登录"?"登录 B 站，核对稿件和合集":stage;
        AutomationProperties.SetHelpText(taskLink,status.Text+"，"+current.Text);
        void Suggest(string message,string page){next.Text=message+"  ›";Target(nextLink,page);}
        if(suggest){
            if(unresolved>0)Suggest($"有 {unresolved} 条投稿待核实回执","B站投稿与扫码登录");
            else if(store.ConfiguredEncoder()==null)Suggest("配置 FFmpeg 与原片目录","环境与路径");
            else if(missing>0)Suggest($"有 {missing} 部已追踪作品待关联 Bangumi","多源追番与自动下载");
            else if(bound==0)Suggest("从 Bangumi 选择追番","Bangumi");
            else Suggest("按番剧核对分集与素材","实际逐集进度");
        }
        if(logLink.Visibility!=Visibility.Visible)return;
        var events=store.RecentEvents(news.Length);
        for(int i=0;i<news.Length;i++){
            var row=events.ElementAtOrDefault(i);
            var line=news[i];
            ((DockPanel)line.Parent).Visibility=row==null&&i>0?Visibility.Collapsed:Visibility.Visible;
            var stamp=DateTimeOffset.TryParse(row?.At,out var at)?at.ToLocalTime().ToString("MM-dd HH:mm:ss"):"";
            stamps[i].Text=stamp;stamps[i].Visibility=row==null?Visibility.Collapsed:Visibility.Visible;
            line.Text=row==null?"暂无动态。加入追番或执行任务后，最新记录会显示在这里。":EventLogPanel.Summarize(row);
            line.ToolTip=line.Text;
        }
    }
    static string LocalState(Store store){
        var mode=store.Dispatch();
        var holds=store.Pauses();
        bool prep=(mode.Receive||mode.Render)&&holds.Any(x=>x.Paused&&x.Scope=="preparation");
        bool upload=mode.Upload&&holds.Any(x=>x.Paused&&x.Scope=="upload");
        return $"本地队列已启用 · {mode.Label}"+((prep,upload) switch{
            (true,true)=>" · 准备与上传已暂停",(true,false)=>" · 准备已暂停",
            (false,true)=>" · 上传已暂停",_=>""});
    }
}
