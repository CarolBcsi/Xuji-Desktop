using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

// A read-only crosswalk. Even a unique ID link is not a title match, ownership
// declaration, missing-episode inference or authority to edit a platform record.
public sealed class NativeMapPanel:UserControl {
    sealed record Row(NativeDetail Video,string Group,string Owner,string Names,string Switches,string Result,bool Linked){
        public CreatorEpisodeTarget? Target{get;init;}
        public string Work{get;init;}="";
        public string DescriptionState=>!Video.DescriptionReceived?"未返回":string.IsNullOrWhiteSpace(Video.Description)?"已确认空白":"已返回";
        public string State=>string.IsNullOrWhiteSpace(Video.Status)?$"状态码 {Video.State}":$"{Video.Status} ({Video.State})";
        public string StateText=>string.IsNullOrWhiteSpace(Video.Status)?CreatorLabels.State(Video.State.ToString()):Video.Status;
        public string GroupName=>string.Join(" / ",Group.Split(" / ").Select(CreatorTableLayout.WithoutId));
        public string Category=>Text(Video.Category);
        public string Rights=>Video.Copyright switch{1=>"自制",2=>"转载",3=>"未选择",null=>"—",_=>"类型 "+Video.Copyright};
        public string Duration=>Video.Duration is long n and >=0?$"{n/3600}:{n/60%60:00}:{n%60:00}":"—";
        public string Created=>At(Video.Created);
        public string Published=>At(Video.Published);
        public string Scheduled=>At(Video.Scheduled);
        public bool Blocked=>Video.State is -4 or -2||Video.Status.Contains("退回")||
            Video.Status.Contains("锁定")&&!Video.Status.Contains("未锁定");
        public bool Match(string query)=>query==""||
            new[]{Video.Title,Video.Bvid,"av"+Video.Aid,Group,Owner,Names,Result,State,Video.Reason,Category,
                Rights,Video.Description,Switches}.Any(value=>value.Contains(query,StringComparison.OrdinalIgnoreCase));
        public string Summary(){
            var lines=new List<string>{$"{Video.Title} · {StateText} · {Result}"};
            void Line(params (string Label,string? Value)[] fields){
                var line=string.Join("　",fields.Where(f=>CreatorTableLayout.Meaningful(f.Value)).Select(f=>$"{f.Label} {f.Value}"));
                if(line!="")lines.Add(line);
            }
            Line(("平台原因",Video.Reason));
            Line(("稿件简介",CreatorEpisodeTarget.OnlineText(Video)));
            Line(("合集",Group),("名单",Owner),("流程",Switches));
            Line(("可用名称",Names));
            Line(("分区",Category),("版权声明",Rights),("分 P",Video.Parts?.ToString()),("时长",Duration));
            Line(("创建",Created),("发布",Published),("定时",Scheduled));
            Line(("播放",Video.Views?.ToString("N0")),("点赞",Video.Likes?.ToString("N0")));
            Line(("AID",Video.Aid>0?Video.Aid.ToString():null),("BVID",Video.Bvid),("状态码",Video.State.ToString()));
            return string.Join("\n",lines);
        }
    }
    static string Text(string value)=>string.IsNullOrWhiteSpace(value)?"—":value;
    static string At(long? timestamp)=>timestamp is >0 and <=253402300799
        ?DateTimeOffset.FromUnixTimeSeconds(timestamp.Value).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"—";
    readonly DataGrid table=new(){IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
        RowHeight=32,HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
        EnableColumnVirtualization=true,EnableRowVirtualization=true,SelectionMode=DataGridSelectionMode.Single,
        AlternatingRowBackground=Brushes.AliceBlue};
    readonly TextBox search=new(){Padding=new Thickness(6,4,6,4),MaxLength=200,
        ToolTip="可查标题、异名、番库编号、稿件编号、分区、状态、原因、简介、合集和开关"};
    readonly ComboBox filter=new(){Width=138,SelectedIndex=0,ItemsSource=new[]{
        "全部数据","同编号对照","待核对","锁定或退回","多名称","统计未返回","可核对中文简介","简介未返回","简介已确认空白"}};
    readonly Button preview=new(){Name="PreviewEpisodeChinese",Content="核对中文简介…",IsEnabled=false,Margin=new Thickness(8,0,0,0)};
    Func<CreatorEpisodeTarget,bool>? current,locateOriginal;
    CreatorEpisodeWindow? dialog;
    readonly TextBlock note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,8,4,8)};
    readonly TextBox detail=new(){IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Height=154,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new Thickness(0,8,0,0),Padding=new Thickness(8)};
    Row[] rows=[];
    string source="等待登录并同步。";
    public NativeMapPanel(){
        var panel=new DockPanel{Margin=new Thickness(10)};
        var controls=new DockPanel();
        ToolTipService.SetShowOnDisabled(preview,true);
        DockPanel.SetDock(preview,Dock.Right);controls.Children.Add(preview);
        filter.Margin=new Thickness(8,0,0,0);filter.Width=168;
        System.Windows.Automation.AutomationProperties.SetName(filter,"对照范围");
        DockPanel.SetDock(filter,Dock.Right);controls.Children.Add(filter);
        controls.Children.Add(CreatorVisual.Search(search,"查标题、BV 号、合集或简介…"));
        var header=new StackPanel{Children={controls,note}};
        DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
        DockPanel.SetDock(detail,Dock.Bottom);panel.Children.Add(detail);
        foreach(var (caption,key,width) in new[]{
            ("稿件标题","Video.Title",252),("平台状态","StateText",126),("稿件简介","DescriptionState",104),("档案对照","Result",152),("本地名单","Work",174),
            ("所属合集","GroupName",218),("开关","Switches",144),("可用名称","Names",225),("分区","Category",125),
            ("版权字段","Rights",85),("播放","Video.Views",94),("点赞","Video.Likes",86),("分 P","Video.Parts",64),
            ("时长","Duration",90),("创建时间","Created",166),("发布时间","Published",166),("定时","Scheduled",166),
            ("原因","Video.Reason",220),("AID","Video.Aid",125),("BVID","Video.Bvid",141)}){
            table.Columns.Add(new DataGridTextColumn{Header=caption,Width=width,ElementStyle=CreatorLabels.Cell(),Binding=new Binding(key){
                Mode=BindingMode.OneWay,TargetNullValue="—"}});
        }
        CreatorTableLayout.Fit<Row>(table,
            [(-4,0),(120,0),(100,0),(138,0),(-3,778),(-3,1000),(148,1300),(-3,1900),
             (115,1650),(90,1760),(98,1425),(93,1530),(64,935),(92,1175),(166,2400),(166,2100),
             (166,2300),(-3,2680),(144,2820),(141,3000)],
            (i,r)=>i switch{4=>CreatorTableLayout.Meaningful(r.Work),5=>CreatorTableLayout.Meaningful(r.Group),
                6=>CreatorTableLayout.Meaningful(r.Switches),7=>CreatorTableLayout.Meaningful(r.Names),
                8=>CreatorTableLayout.Meaningful(r.Category),9=>r.Video.Copyright.HasValue,10=>r.Video.Views.HasValue,
                11=>r.Video.Likes.HasValue,12=>r.Video.Parts>1,13=>r.Video.Duration>0,14=>r.Video.Created>0,
                15=>r.Video.Published>0,16=>r.Video.Scheduled>0,17=>CreatorTableLayout.Meaningful(r.Video.Reason),_=>true});
        CreatorLabels.CopyDetails<Row>(table,"复制当前稿件详情与编号",r=>r.Summary());
        panel.Children.Add(CreatorVisual.Table(table,"暂无可对照的稿件详情"));Content=panel;
        note.FontSize=13;note.Foreground=CreatorVisual.Muted;
        SizeChanged+=(_,e)=>{
            detail.Height=Math.Clamp(e.NewSize.Height*.22,48,154);
            panel.Margin=e.NewSize.Height<400?new(4):new(10);
        };
        detail.Visibility=Visibility.Collapsed;
        preview.Click+=(_,_)=>OpenPreview();
        table.SelectionChanged+=(_,_)=>ShowSelection();
        filter.SelectionChanged+=(_,_)=>Filter();
        search.TextChanged+=(_,_)=>Filter();
        Filter();
    }
    void ShowSelection(){
        var row=table.SelectedItem as Row;
        detail.Text=row?.Summary()??"";
        detail.Visibility=row==null?Visibility.Collapsed:Visibility.Visible;
        preview.IsEnabled=row?.Target!=null&&current!=null;
        preview.ToolTip=preview.IsEnabled?"仅查询本集中文简介，支持复制。不会修改稿件。":
            "需在当前账号目录中核对本机投稿回执、合集、集号与 Bangumi 绑定。";
        CreatorVisual.SetAction(preview,preview.IsEnabled);
    }
    internal CreatorEpisodeTarget? SelectedTarget=>(table.SelectedItem as Row)?.Target;
    void OpenPreview(){
        if(dialog!=null||SelectedTarget is not {} target||current==null)return;
        bool Current()=>ReferenceEquals(SelectedTarget,target)&&current?.Invoke(target)==true;
        dialog=new CreatorEpisodeWindow(target,Current,locateOriginal:locateOriginal){Owner=Window.GetWindow(this)};
        try{dialog.ShowDialog();}finally{dialog=null;}
    }
    public void SetData(NativeDetail[] details,CreatorDirectory? directory,ShowRow[] shows,Dictionary<string,string[]> aliases)
        =>SetData(details,directory,shows,aliases,0,[],new(),null);
    internal void SetData(NativeDetail[] details,CreatorDirectory? directory,ShowRow[] shows,Dictionary<string,string[]> aliases,
        long uid,NativePost[] posts,Dictionary<string,int> subjects,Func<CreatorEpisodeTarget,bool>? isCurrent,
        Func<CreatorEpisodeTarget,bool>? locate=null){
        dialog?.Close();
        current=isCurrent;locateOriginal=locate;
        var archive=(directory?.Videos??[]).ToLookup(v=>v.Aid);
        var members=(directory?.Seasons??[]).SelectMany(g=>g.Members.Select(a=>(Aid:a,Group:g))).ToLookup(g=>g.Aid,g=>g.Group);
        var owners=shows.Where(s=>s.Season!="").ToLookup(s=>s.Season);
        var ids=details.ToLookup(v=>v.Aid);
        bool full=directory is {Pages:>0,Seasons.Length:>0}&&directory.Seasons.All(g=>g.Complete&&g.Count==g.Members.Length)
            &&directory.Seasons.DistinctBy(g=>g.Id).Count()==directory.Seasons.Length;
        Row Map(NativeDetail v){
            var groups=members[v.Aid].ToArray();
            var groupText=Text(string.Join(" / ",groups.Select(g=>$"{g.Title} · {g.Id}")));
            Row Unknown(string reason)=>new(v,groupText,"—","—","—",reason,false);
            if(directory==null)return Unknown("未同步完整目录");
            if(v.Aid<1||archive[v.Aid].Count()!=1||ids[v.Aid].Count()!=1)return Unknown("编号缺失或重复");
            var a=archive[v.Aid].Single();
            if(a.Bvid!=v.Bvid||a.Title!=v.Title||v.State!=a.State)return Unknown("两份数据不一致");
            if(groups.Length>1)return Unknown("归属冲突");
            if(!full)return Unknown("合集目录待核");
            if(groups.Length==0)return Unknown("未见合集归属");
            var group=groups[0];
            if(group.State is <0)return Unknown("合集状态异常");
            var id=group.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if(!owners.Contains(id))return Unknown("本地无同编号合集");
            if(owners[id].Count()!=1)return Unknown("多个本地条目");
            var s=owners[id].Single();
            var names=aliases.GetValueOrDefault(id)??[];
            string flags=!s.Tracking?"未追踪":!s.Download?"仅追踪":!s.Upload?"追踪 · 下载":"追踪 · 下载 · 投稿";
            var name=new[]{s.Local,s.Site,group.Title}.FirstOrDefault(x=>CreatorTableLayout.Meaningful(x)&&!long.TryParse(x,out _))??"番名待核";
            return new(v,groupText,$"{Text(name)} · {s.Id}",Text(string.Join("、",names)),
                flags,names.Length==0?"名称待核":"同编号对照",names.Length>0){Work=name};
        }
        var targets=full&&isCurrent!=null?CreatorEpisodeTarget.Index(uid,directory!,details,posts,shows,subjects,aliases):[];
        rows=details.Select(v=>{
            var row=Map(v);
            if(!targets.TryGetValue(v.Aid,out var target))return row;
            return target.Pending?row with{Target=target,Result="回执待核入集",Group=$"回执指向 {target.CollectionTitle} · {target.Post.Collection}"}:
                row with{Target=target};
        }).ToArray();
        int missing=archive.Count(a=>!ids.Contains(a.Key));
        source=directory==null?"目录不完整，仅展示返回字段。":
            $"目录 {directory.Captured.ToLocalTime():MM-dd HH:mm} · 缺详情 {missing} 条。"+(full?"":"合集成员待核。");
        Filter();
    }
    void Filter(){
        string q=search.Text.Trim();
        var visible=rows.Where(r=>r.Match(q)&&(filter.SelectedIndex switch{
            1=>r.Linked,2=>!r.Linked,3=>r.Blocked,4=>r.Names.Contains('、'),
            5=>r.Video.Views==null||r.Video.Likes==null,6=>r.Target!=null,7=>!r.Video.DescriptionReceived,
            8=>r.Video.DescriptionReceived&&string.IsNullOrWhiteSpace(r.Video.Description),_=>true})).ToArray();
        detail.Clear();
        table.ItemsSource=visible;
        if(visible.Length>0)table.SelectedIndex=0;
        ShowSelection();
        note.Text=$"{source} 显示 {visible.Length:N0} / {rows.Length:N0}  ·  可核对中文简介 {visible.Count(r=>r.Target!=null):N0} 条";
        note.ToolTip="时间为本地时间，— 表示未返回或不适用。编号与别名只供核对，不代表内容一致。";
    }
}
