using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class EventLogPanel : UserControl {
    sealed record Entry(EventRow Event,string Time,string Category,string Label,string Summary);
    sealed record Choice(string Code,string Label);
    static readonly Brush Ink=new SolidColorBrush(Color.FromRgb(22,59,82));
    static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(8,127,115));
    // A slash surrounded by spaces separates a source, episode or failure reason.
    // Conceal actual path prefixes without discarding that diagnostic suffix.
    static readonly Regex PathPattern=new(@"(?:[A-Za-z]:[\\/]|\\\\|file:/|(?<![\w:])/(?![/\s]))[^\r\n]*",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    readonly TextBox search=new(){Name="LogSearch",Width=153,MaxLength=160,ToolTip="按编号、说明、事件代码或摘要搜索"};
    readonly ComboBox category=new(){Name="LogCategory",Width=111};
    readonly ComboBox kind=new(){Name="LogKind",Width=161,DisplayMemberPath="Label",SelectedValuePath="Code"};
    readonly Button pause=new(){Name="LogPause",Content="暂停刷新",ToolTip="只暂停本页显示，不停止后台任务"};
    readonly Button latest=new(){Name="LogLatest",Content="回到最新",ToolTip="恢复刷新，清空筛选并定位最新记录"};
    readonly Button clear=new(){Name="LogClear",Content="清空筛选"};
    readonly Button copy=new(){Name="LogCopy",Content="复制详情"};
    readonly CheckBox reveal=new(){Name="LogReveal",Content="显示原文",ToolTip="原文可能包含本机路径，请勿对外分享"};
    readonly TextBox detail=new(){Name="LogDetail",IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Height=68,Padding=new Thickness(7)};
    readonly TextBlock summary=new(){Name="LogSummary",Margin=new Thickness(0,3,0,7),TextWrapping=TextWrapping.Wrap,Foreground=Accent};
    readonly TextBlock empty=new(){Name="LogEmpty",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(16,26,16,0),
        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Ink,IsHitTestVisible=false};
    readonly TextBlock hint=new(){TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly DataGrid grid=new(){
        Name="LogGrid",IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserSortColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Single,
        Background=Brushes.White,AlternatingRowBackground=new SolidColorBrush(Color.FromRgb(245,248,249)),
        GridLinesVisibility=DataGridGridLinesVisibility.None,RowHeight=31,ColumnHeaderHeight=32,MinHeight=88
    };
    EventRow[] incoming=[];
    Entry[] snapshot=[];
    bool paused,updating;

    public EventLogPanel(){
        FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=14;Foreground=Ink;Background=Brushes.White;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var control in new FrameworkElement[]{search,category,kind,pause,latest,clear,grid,reveal,detail,copy,summary,empty})RegisterName(control.Name,control);
        var root=new DockPanel{Margin=new Thickness(12,8,12,10)};
        var top=new StackPanel();
        var filters=new WrapPanel();
        bool? compact=null;
        filters.SizeChanged+=(_,_)=>{
            bool small=filters.ActualWidth<735;
            if(compact==small)return;
            compact=small;
            search.Width=small?119:153;category.Width=small?100:111;kind.Width=small?131:161;
        };
        filters.Children.Add(new TextBlock{Text="搜索  ",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,0,5)});
        foreach(var c in new Control[]{search,category,kind,clear,pause,latest}){
            c.Margin=new Thickness(0,0,6,5);c.Padding=new Thickness(6,4,6,4);c.VerticalContentAlignment=VerticalAlignment.Center;
            filters.Children.Add(c);
        }
        latest.Background=Accent;latest.Foreground=Brushes.White;latest.BorderBrush=Accent;
        top.Children.Add(filters);top.Children.Add(summary);
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        var bottom=new StackPanel();
        var actions=new DockPanel{Margin=new Thickness(0,7,0,5)};
        copy.Padding=new Thickness(8,4,8,4);reveal.VerticalAlignment=VerticalAlignment.Center;reveal.Margin=new Thickness(0,0,12,0);
        DockPanel.SetDock(copy,Dock.Right);DockPanel.SetDock(reveal,Dock.Right);
        actions.Children.Add(copy);actions.Children.Add(reveal);actions.Children.Add(hint);
        bottom.Children.Add(actions);bottom.Children.Add(detail);
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        foreach(var (label,path,width) in new[]{("本地时间","Time",157),("类别","Category",96),("事件说明","Label",166),("内容摘要","Summary",0)})
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(path),ElementStyle=MediaSurface.Cell(path),
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        grid.Columns[^1].MinWidth=180;
        var body=new Grid();body.Children.Add(grid);body.Children.Add(empty);root.Children.Add(body);Content=root;
        category.ItemsSource=new[]{"全部类别","队列运行","番库权限","追番与下载","发现接收","媒体出片","B 站投稿","模拟投稿","合集管理","系统设置","其他"};
        category.SelectedIndex=0;
        search.TextChanged+=(_,_)=>Filter();
        category.SelectionChanged+=(_,_)=>{if(!updating){RefreshKinds();Filter(true);}};
        kind.SelectionChanged+=(_,_)=>Filter();
        grid.SelectionChanged+=(_,_)=>{reveal.IsChecked=false;ShowDetail();};
        reveal.Checked+=(_,_)=>ShowDetail();reveal.Unchecked+=(_,_)=>ShowDetail();
        clear.Click+=(_,_)=>ResetFilters();
        pause.Click+=(_,_)=>{
            paused=!paused;pause.Content=paused?"继续刷新":"暂停刷新";
            if(paused)Counts();else Load();
        };
        latest.Click+=(_,_)=>{
            paused=false;pause.Content="暂停刷新";reveal.IsChecked=false;
            ResetFilters();Load(true);
        };
        copy.Click+=(_,_)=>{
            try{Clipboard.SetText(detail.Text);hint.Text=reveal.IsChecked==true?"已复制原文，请留意本机路径。":"已复制当前详情（隐藏路径）。";}
            catch(System.Runtime.InteropServices.ExternalException){hint.Text="剪贴板暂忙，请稍后重试。";}
        };
        Unloaded+=(_,_)=>reveal.IsChecked=false;
        Load();
    }

    public void Refresh(IReadOnlyList<EventRow> rows){
        var next=rows.OrderByDescending(r=>r.Id).Take(500).ToArray();
        if(incoming.SequenceEqual(next))return;
        incoming=next;
        if(paused)Counts();else Load();
    }
    void Load(bool first=false){
        snapshot=incoming.Select(r=>{
            var (group,label)=Describe(r.Kind);
            var time=DateTimeOffset.TryParse(r.At,out var at)?at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"时间未知";
            return new Entry(r,time,group,label,Summary(r));
        }).ToArray();
        RefreshKinds();
        Filter(first);
    }
    void RefreshKinds(){
        updating=true;
        var code=kind.SelectedValue as string;
        string? group=category.SelectedIndex<=0?null:category.SelectedItem as string;
        if(group!=null&&!string.IsNullOrEmpty(code)&&Describe(code).Item1!=group)code="";
        var kinds=snapshot.Where(e=>group==null||e.Category==group)
            .DistinctBy(e=>e.Event.Kind).OrderBy(e=>e.Label).Select(e=>new Choice(e.Event.Kind,e.Label)).ToList();
        kinds.Insert(0,new("","全部事件类型"));
        if(!string.IsNullOrEmpty(code)&&kinds.All(x=>x.Code!=code))kinds.Add(new(code,Describe(code).Item2));
        kind.ItemsSource=kinds;kind.SelectedValue=code??"";
        updating=false;
    }
    void ResetFilters(){
        updating=true;search.Clear();category.SelectedIndex=kind.SelectedIndex=0;updating=false;
        RefreshKinds();Filter(true);
    }
    void Filter(bool first=false){
        if(updating)return;
        var id=first?null:(grid.SelectedItem as Entry)?.Event.Id;
        var text=search.Text.Trim();
        bool Match(string value)=>value.Contains(text,StringComparison.OrdinalIgnoreCase);
        var rows=snapshot.Where(e=>(category.SelectedIndex<=0||e.Category==category.SelectedItem as string)&&
            (kind.SelectedIndex<=0||e.Event.Kind==kind.SelectedValue as string)&&
            (text==""||Match(e.Time)||Match(e.Label)||Match(e.Event.Kind)||Match(e.Category)||Match(e.Summary)||Match(e.Event.Id.ToString()))).ToArray();
        grid.ItemsSource=rows;
        grid.SelectedItem=rows.FirstOrDefault(e=>e.Event.Id==id)??rows.FirstOrDefault();
        if(grid.SelectedItem!=null&&first)grid.ScrollIntoView(grid.SelectedItem);
        empty.Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        Counts();ShowDetail();
    }
    void Counts(){
        empty.Text=snapshot.Length==0?(paused?"当前没有记录。点击「继续刷新」查看最新动态。":"还没有运行记录。操作后可在这里查看进展。"):
            "最近的记录中没有符合条件的内容。请更换关键词或清空筛选。";
        var pending=incoming.Count(r=>r.Id>(snapshot.FirstOrDefault()?.Event.Id??0));
        summary.Text=(paused?$"刷新已暂停 · 新到 {pending} 条（后台不受影响）":"自动刷新 · 最近 500 条")+
            $"    显示 {grid.Items.Count} / {snapshot.Length}    时间按本机时区显示";
    }
    void ShowDetail(){
        var row=grid.SelectedItem as Entry;
        copy.IsEnabled=reveal.IsEnabled=row!=null;
        var raw=reveal.IsChecked==true;
        hint.Text=row==null?"选中记录查看详情。":raw?"正在显示原文，复制时可能包含本机路径。":"默认隐藏路径，可按需查看原文。";
        detail.Text=row==null?"":$"#{row.Event.Id}  {row.Time}  {row.Label} · {row.Event.Kind}\n"+(raw?row.Event.Detail:row.Summary);
    }

    static string Summary(EventRow row){
        var text=PathPattern.Replace(row.Detail,"〔路径已隐藏〕");
        if(row.Kind=="STOP"&&text=="已停止离线演练；旧回调代次失效")return "本机任务已停止，旧任务不能继续执行。";
        if(row.Kind=="SCOPE_PAUSE"&&text.Split(" paused=") is [var scope,var value]&&bool.TryParse(value,out var held)){
            var label=scope switch{"preparation:"=>"准备","upload:"=>"上传",_ when scope.StartsWith("show:")=>"番剧 "+scope[5..],_=>scope};
            return label+(held?"已暂停":"已解除暂停");
        }
        if(row.Kind=="PERMISSION"&&text.Split(' ') is [var id,var flag]&&flag.Split('=') is [var key,var setting]&&bool.TryParse(setting,out var on)){
            var label=key switch{"tracking"=>"追踪","download"=>"下载","upload"=>"投稿",_=>key};
            return id+" · "+label+(on?"已开启":"已关闭");
        }
        return text;
    }
    internal static string Summarize(EventRow row)=>Describe(row.Kind).Item2+"    "+Summary(row);
    static (string,string) Describe(string code){
        var title=code switch{
            "SIMULATION_START"=>"本机队列已启动","STOP"=>"本机队列已停止","SIMULATION_SEED"=>"添加演练任务","SIMULATION_STEP"=>"推进演练进度",
            "STOP_PENDING"=>"停止后回执待查","WORKER_RECOVERY_WAIT"=>"等待恢复本机后台","WORKER_RECOVERY_ATTEMPT"=>"尝试恢复本机后台",
            "WORKER_RECOVERY_FAILED"=>"本机后台恢复失败","WORKER_RECOVERED"=>"本机后台已恢复",
            "CREATOR_PAUSE"=>"全流程暂停","CREATOR_DEFERRED"=>"任务延后","WATCH_DURATION"=>"分集时长核对",
            "CREATOR_REASON"=>"记录稿件反馈","NATIVE_RESERVED"=>"登记投稿请求","NATIVE_STATE"=>"投稿回执更新",
            "NATIVE_TRANSFER_RECOVERED"=>"中断任务已重新排片",
            "NATIVE_UPLOAD_STOP"=>"整部暂停投稿","NATIVE_REVISION_CANCELLED"=>"稿件修订已取消",
            "NATIVE_UPLOAD_RESUME"=>"恢复整部投稿","NATIVE_EPISODE_RESUMED"=>"恢复单集投稿",
            "NATIVE_SPLIT_RESTORED"=>"已恢复分 P 原稿回执","NATIVE_PARTS_READY"=>"分 P 成片已准备","NATIVE_ORIGIN_DEFERRED"=>"稍后核对原稿",
            "NATIVE_EDIT_CHECK"=>"核对原稿编辑状态","NATIVE_EDIT_CONFIRMED"=>"原稿编辑已确认",
            "NATIVE_MEMBER_TITLE_CONFIRMED"=>"合集展示名已核实","NATIVE_PART_RESUMED"=>"分 P 接续传输",
            "NATIVE_PREUPLOAD_WAIT"=>"预上传等待复核","NATIVE_PART_REFUSED"=>"分 P 预上传被拒",
            "NATIVE_PART_MERGED"=>"分 P 合并已确认","RENDER_RESUMED"=>"中断出片已接续",
            "NATIVE_EDIT_READBACK"=>"回查稿件编辑结果","NATIVE_EDIT_REJECTED"=>"平台未接受编辑",
            "NATIVE_EDIT_RESULT"=>"收到编辑结果","NATIVE_EDIT_SENT"=>"已发送稿件编辑请求",
            "NATIVE_EDIT_PAYLOAD_RECOVERED"=>"恢复原稿编辑内容","NATIVE_FREQUENCY_REVISION_RESTORED"=>"恢复受限修订任务",
            "NATIVE_DIRECTORY_CHANGES"=>"稿件目录变化",
            "NATIVE_FOCUSED_READ"=>"定点查稿","NATIVE_FOCUSED_REFRESH"=>"更新目标稿件状态",
            "MANUAL_UPLOAD_QUEUE"=>"更新投稿名单","MANUAL_UPLOAD_QUEUE_ORDER"=>"调整投稿顺序",
            "POSTING_PREFERENCES"=>"更新投稿偏好",
            "NATIVE_UPLOAD_QUOTA"=>"每日投稿额度已满","NATIVE_REVIEW_RENDER"=>"后台修订出片",
            "NATIVE_CLEANUP_PENDING"=>"旧稿处理待回查","NATIVE_CLEANUP_CONFIRMED"=>"旧稿处理已回查",
            "NATIVE_EDIT_PENDING"=>"稿件更换视频待核","NATIVE_EDIT_RESTORED"=>"恢复稿件编辑待办","NATIVE_EDIT_STATE"=>"稿件编辑状态更新",
            "NATIVE_MEMBER_SWITCH"=>"原合集成员移出待核","SEASON_PENDING"=>"登记新合集请求","SEASON_CREATED"=>"合集已创建待回查",
            "SEASON_BOUND"=>"完成新合集绑定","SEASON_RETURN"=>"恢复已有合集关联",
            "MANUAL_SEASON_PENDING"=>"合集编辑待核","MANUAL_SEASON_RELEASE"=>"解除合集编辑待核","MANUAL_SEASON_ADDED"=>"确认加入合集",
            "MANUAL_SEASON_DISSOLVED"=>"确认解散合集","MANUAL_SEASON_REMOVAL"=>"从合集移出稿件",
            "SOURCE_BIND"=>"关联播放来源","SHELF_MAP"=>"更新分集映射","SOURCE_ORDER"=>"调整来源顺序",
            "ANIMEFLOW_DIRECTORY"=>"同步来源目录","WATCH_DOWNLOAD_PAUSE"=>"下载暂缓","WATCH_DOWNLOAD"=>"分集下载",
            "WATCH_DOWNLOADED"=>"分集原片下载完成","WATCH_LINE_FAILED"=>"线路下载失败","WATCH_HANDOFF"=>"已交接至收件队列",
            "WATCH_HANDOFF_PAUSE"=>"收件交接暂缓","WATCH_DURATION_SKIP"=>"跳过异常时长线路","WATCH_TIMING"=>"修正分集时间戳","WATCH_UPGRADE"=>"更新原片画质",
            "ONLINE_WATCH_HOLD"=>"来源暂停","ONLINE_WATCH_RECHECK"=>"复查来源可用性","ONLINE_WATCH_WAKE"=>"提前复查缺集",
            "ONLINE_WATCH_REVIEW"=>"来源已复核","ONLINE_WATCH_CALENDAR"=>"日历同步未完成","ONLINE_SEARCH"=>"更新来源搜索结果",
            "ANICH_LOGIN"=>"登录 AniCh","ANICH_LOGOUT"=>"退出 AniCh","ANICH_RENDER"=>"AniCh 原片交接",
            "VOD_RENDER"=>"点播原片交接","PLAY_RENDER"=>"播放线路原片交接","PLAYBACK_CAPTION"=>"设置线路字幕",
            "SOURCE_RULES"=>"读取来源规则","SOURCE_ENABLE"=>"调整来源开关","SOURCE_DOWNLOAD"=>"修改下载授权",
            "SOURCE_PIN"=>"设置指定来源","SOURCE_BIND_MIGRATED"=>"确认原来源关联","SOURCE_SAMPLE"=>"手动配对素材","SOURCE_COVER"=>"生成视频封面候选",
            "ROUTE_ORDER"=>"调整当季线路顺序","EDITION_RULE"=>"设置正片筛选规则","EPISODE_SUBSCRIPTION"=>"更新分集订阅",
            "FEED_OBSERVED"=>"订阅发现新集","FEED_PAUSED"=>"暂停订阅来源","FEED_REVIEW"=>"订阅来源待核","FEED_PROBE"=>"复核订阅来源","FEED_RESUMED"=>"恢复订阅来源",
            "AUTO_FEED_ALTERNATE"=>"切换订阅来源","AUTO_FEED_START"=>"开始接收订阅附件","AUTO_FEED_PROGRESS"=>"订阅附件下载进度",
            "AUTO_FEED_STOP"=>"停止接收订阅附件","AUTO_FEED_HANDOFF"=>"订阅附件交接完成","AUTO_FEED_DEFER"=>"订阅附件延后",
            "AUTO_FEED_SUBSCRIBE"=>"添加自动订阅","AUTO_FEED_REVOKE"=>"撤销自动订阅","AUTO_FEED_BACKOFF"=>"自动订阅等待重试",
            "SHELF_DAY_CHANGED"=>"更新日期变化","SHELF_REPAIR"=>"修复本机分集映射","SHELF_ARM"=>"启动分集观察",
            "SHELF_CANCEL"=>"撤销分集观察","SHELF_POLL"=>"分集观察结果","SHELF_INBOX"=>"分集等待收件","SHELF_HANDOFF"=>"分集素材已交接",
            "SWEEP_APPLY"=>"更新本机来源","WEEK_ARM"=>"启动每周观察","WEEK_APPLY"=>"导入本周来源","WEEK_INBOX"=>"登记每周收件","WEEK_INBOX_CANCEL"=>"撤销每周待收件",
            "BANGUMI_LIBRARY_SYNC"=>"同步 Bangumi 关联","BANGUMI_UNBOUND"=>"解除 Bangumi 关联",
            "BANGUMI_BOUND"=>"关联 Bangumi 条目","BANGUMI_IMPORT"=>"更新 Bangumi 名单","BANGUMI_REVIEW"=>"核对 Bangumi 关联",
            "CATALOG_WATCH"=>"开始目录观察","CATALOG_STOP"=>"停止目录观察","CATALOG_HOLD"=>"目录观察待核","CATALOG_APPLIED"=>"更新目录快照","CATALOG_RETRY"=>"重试目录观察",
            "LEASE_ACQUIRED"=>"任务已被领取","LEASE_RELEASED"=>"已释放任务占用","SCOPE_PAUSE"=>"更新暂停范围","DISPATCH_SETTING"=>"修改调度设置",
            "LIBRARY_ADDED"=>"添加番剧","LIBRARY_EDITED"=>"修改番剧","LIBRARY_REMOVED"=>"移出番剧","LIBRARY_RESTORED"=>"恢复番剧","LIBRARY_FULL"=>"更新整部补全",
            "IMPORT"=>"导入追番名单","MIGRATION"=>"合并旧库副本","PERMISSION"=>"修改番剧权限",
            "MIGRATION_REVIEW"=>"复核旧库迁移","TITLE_EVIDENCE"=>"核对番剧名称","MATERIAL_PAUSED"=>"关闭本番权限","ASSET_COPY"=>"创建素材工作副本",
            "ARRIVAL_REVIEW"=>"复核到件记录","INBOX_ARMED"=>"等待本机收件","INBOX_HANDOFF"=>"本机收件已交接","INBOX_CANCEL"=>"撤销本机收件",
            "MIRROR_BATCH"=>"附件批量入队","MIRROR_BATCH_CANCEL"=>"撤销批量附件","MIRROR_QUEUE"=>"附件镜像入队",
            "MIRROR_CANCEL"=>"撤销附件镜像","MIRROR_RETRY"=>"重试附件镜像","MIRROR_HANDOFF"=>"镜像附件已交接",
            "CHUNK_PLAN"=>"设置分片缓存","CHUNK_RELEASE"=>"释放分片缓存","CHUNK_SWEEP"=>"定期清理分片",
            "OFFLINE_DISCOVERY"=>"读取离线目录","DISCOVERY_LINKED"=>"关联发现条目","INTAKE_FAILED"=>"接收素材失败","INTAKE_QUEUED"=>"素材接收排队",
            "INTAKE_READY"=>"素材已就绪","INTAKE_RETRY"=>"重新接收素材","RENDER_CANCEL_REQUEST"=>"申请取消出片","RENDER_CLAIMED"=>"开始出片",
            "RENDER_COMPLETED"=>"出片完成","RENDER_REVIEW"=>"出片待核实","RENDER_QUEUED"=>"出片任务排队","RENDER_RETRY"=>"重新出片","RENDER_PREFERENCES"=>"更新出片设置",
            "RENDER_LOCK"=>"锁定出片","RENDER_UNLOCK"=>"解除出片锁定","SHORT_BATCH"=>"批量出片入队",
            "RESOLVE_ONCE_ARM"=>"授权单次剪辑","RESOLVE_ONCE_TAKEN"=>"领取单次剪辑","RESOLVE_ONCE_REVOKE"=>"撤销单次剪辑",
            "GENERATED_SAMPLE"=>"生成本机样片","FIXTURE_OUTPUT_MOVE"=>"移动样片输出",
            "SAMPLE_BOUND"=>"绑定样片","SAMPLE_HOLD"=>"更新样片暂停状态","SAMPLE_RESULT"=>"记录模拟投稿结果","SAMPLE_TRANSFERRED"=>"样片模拟传输完成",
            "OFFLINE_SUBMISSION_ACCEPTED"=>"模拟投稿已受理","OFFLINE_SUBMISSION_REFUSED"=>"模拟投稿被拒绝","OFFLINE_SUBMISSION_UNKNOWN"=>"模拟投稿结果待核实",
            "OFFLINE_SUBMISSION_INTENT"=>"登记模拟投稿意图","OFFLINE_RETRY_INTENT"=>"登记模拟重试","OFFLINE_RECOVERY_DEFERRED"=>"延迟核对模拟结果",
            "OFFLINE_QUOTA_CONFIRMED"=>"模拟额度已恢复","OFFLINE_QUOTA_HOLD"=>"模拟额度受限","QUOTA_FIXTURE_CHANGED"=>"调整模拟额度","QUOTA_REQUEST"=>"申请复查额度",
            "OFFLINE_REVIEW"=>"模拟审核反馈","OFFLINE_REVIEW_BLOCK"=>"审核阻断","OFFLINE_REVIEW_RESTORE"=>"解除审核阻断",
            "SAMPLE_ORDER_SAVED"=>"保存模拟合集顺序","SAMPLE_ORDER_VERIFIED"=>"模拟顺序回读一致","SAMPLE_PUBLIC"=>"模拟稿件已公开",
            "SEASON_CHECK_REQUEST"=>"申请核对模拟合集","SEASON_CHECKED"=>"模拟合集巡检完成","SEASON_REPAIR_SAMPLE"=>"模拟修复合集","SEASON_RETRY"=>"模拟合集核对待重试",
            "SEASON_PAGE_BUSY"=>"模拟合集读取繁忙","SEASON_REPAIR_QUEUE"=>"模拟合集修复入队","SEASON_REPAIR_STEP"=>"模拟合集修复进度",
            "SEASON_REPAIR_HOLD"=>"模拟合集修复暂停","SEASON_REPAIR_RETRY"=>"模拟合集修复重试",
            "ORDER_QUEUED"=>"模拟排序入队","ORDER_CANCELLED"=>"撤销模拟排序","ORDER_STATUS"=>"模拟排序状态","DREAM_ORDER_COMMIT"=>"模拟排序提交",
            "SUBMISSION_SEND_BOUNDARY"=>"开始模拟提交","SUBMISSION_LOOKUP"=>"查找模拟回执","OFFLINE_READBACK_DEFERRED"=>"模拟回查延后","OFFLINE_RECEIPT_CHECK_REQUEST"=>"申请核对模拟回执",
            "REVISION_SOURCE_REQUEST"=>"模拟修订等待素材","REVISION_CANCEL"=>"撤销模拟修订","REVISION_CONFIRMED"=>"确认模拟修订",
            "REVISION_PROGRESS"=>"模拟修订进度","REVISION_RECEIVED"=>"模拟修订收到回执","REVIEW_RETIRE"=>"模拟审核停投",
            "REVIEW_DISPATCH"=>"模拟审核复核","REPAIR_PRIORITY_CLEARED"=>"模拟补档核对完成",
            "CLEANUP_DEMO"=>"模拟清理预览","CLEANUP_SKIPPED"=>"跳过模拟清理","CLEANUP_CONFIRMED"=>"确认模拟清理","CLEANUP_READBACK"=>"模拟清理回查",
            "ENCODER_SETTING"=>"修改编码器设置","RELEASE_STOP"=>"版本切换前停机",_=>"其他事件 · "+code
        };
        var group=code.Split('_')[0] switch{
            "SIMULATION" or "STOP" or "DISPATCH" or "LEASE" or "SCOPE" or "WORKER"=>"队列运行",
            "LIBRARY" or "IMPORT" or "MIGRATION" or "PERMISSION" or "MATERIAL" or "TITLE"=>"番库权限",
            "NATIVE" when code=="NATIVE_MEMBER_SWITCH"=>"合集管理",
            "CREATOR" or "NATIVE"=>"B 站投稿",
            "SOURCE" when code=="SOURCE_COVER"=>"媒体出片",
            "WATCH" or "SOURCE" or "SHELF" or "BANGUMI" or "ANIMEFLOW" or "ANICH" or "ONLINE" or "FEED" or "AUTO" or
                "PLAY" or "VOD" or "PLAYBACK" or "EDITION" or "ROUTE" or "EPISODE" or "SWEEP"=>"追番与下载",
            "INTAKE" or "DISCOVERY" or "ARRIVAL" or "INBOX" or "CHUNK" or "MIRROR" or "CATALOG" or "WEEK"=>"发现接收",
            "RENDER" or "SHORT" or "RESOLVE" or "ASSET" or "GENERATED" or "FIXTURE"=>"媒体出片",
            "SEASON" when code is "SEASON_BOUND" or "SEASON_CREATED" or "SEASON_PENDING" or "SEASON_RETURN"=>"合集管理",
            "MANUAL" when code.StartsWith("MANUAL_SEASON")=>"合集管理",
            "MANUAL" when code.StartsWith("MANUAL_UPLOAD")=>"B 站投稿",
            "POSTING"=>"B 站投稿",
            "OFFLINE" when code=="OFFLINE_DISCOVERY"=>"发现接收",
            "OFFLINE" or "QUOTA" or "SAMPLE" or "SEASON" or "ORDER" or "DREAM" or "REVIEW" or "REVISION" or
                "REPAIR" or "CLEANUP" or "SUBMISSION"=>"模拟投稿","ENCODER" or "RELEASE"=>"系统设置",_=>"其他"
        };
        return (group,title);
    }
}
