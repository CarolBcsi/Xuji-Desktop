using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Xuji.Desktop;

public partial class MainWindow {
    // Search opens existing views. Never dispatch an upload, a deletion or
    // an authorization just because a user typed an action in the sidebar.
    sealed record Destination(string Id,string Name,string Section,string Words,Action<MainWindow> Open);
    static readonly Destination[] directTools=[
        new("Review","打码审阅","投稿与回查","马赛克 审阅 贴纸 表情包 遮挡 打码模型 双模型 重做预览",w=>w.CustomTool("preview")),
        new("Holds","停投与恢复","投稿与回查","投稿黑名单 停止投稿 恢复投稿 拉黑 单集停投 整部停投 换素材",w=>w.PostTool(5,true)),
        new("Parts","分 P 设置","自定义设置","分P 分P上传 分批 分段时长 波动 逐P设置 整部分P 分P名单 分批设置 分P投稿",w=>w.CustomTool("parts")),
        new("Tails","更换加长视频","自定义设置","片尾 尾片 尾段 拼接顺序 加长素材 快速版 最长档 第一档 第二档",w=>w.EditEndings(w)),
        new("Plan","查看上传顺序","排片与投稿","手动调整 排队顺序 排片顺序 手动排序 队列顺序 下一集 先上传 整部优先 单集优先 这集优先 管理优先 优先上传 取消上传优先 取消优先上传 恢复自动排序",w=>w.CustomTool("ordering")),
        new("Presets","排片方案与封面","自定义设置","排片方案 模板 保存方案 上传优先级 封面设置 封面偏好 同番顺序",w=>w.ShowCustomSettings()),
        new("CollectionCovers","按合集选封面","排片与投稿","合集封面 合集取帧 单独设置封面 按合集设置封面 自动取帧",w=>w.CustomTool("collectionCovers")),
        new("Inspect","广告与字幕检查","我的追番","广告 字幕 查广告 扫码下载 画面抽检 博彩 OCR 简中 繁中 字幕组",PlaybackInspectionWindow.ShowLatest),
        new("Sources","来源顺序","我的追番","源站 来源 线路黑名单 受限站点 换网 站点暂停 优先来源 来源管理 屏蔽线路",w=>w.CustomTool("sources")),
        new("Space","空间管理","设置与维护","缓存 垃圾 硬盘 磁盘占用 自动清理 回收空间 按作品占用 分集占用 工作区占用 下载工作区",w=>w.CustomTool("storage")),
        new("Progress","逐集进度","我的追番","本番进度 查看选源 选源 缺原片 缺集 未见原片 缺片 补下载 下载进度 缺集清单 单集选源 来源记录 优先下载 优先下载此集 先下载 取消优先 取消下载优先 取消优先下载",w=>w.ShowCurrentEpisodes()),
        new("Add","添加追番","我的追番","添加番剧 搜番 搜索番剧 追新番 番剧日历 新番时间表 Bangumi",w=>w.ShowBangumi()),
        new("Receipts","本机回执","投稿与回查","本机记录 投稿回执 回执 核序结果 受理记录",w=>w.OpenJournalShortcut("all",true)),
        new("PartReceipts","分 P 回执","回执与核序","分P明细 断点 分P进度 合并待核 分P传输 每个P 续传 分段状态",w=>w.OpenJournalShortcut("parts",true)),
        new("Pending","提交待核","本机回执","待核 结果不明 提交结果未知 投稿待核 重复投稿",w=>w.OpenJournalShortcut("pending",true)),
        new("Interrupted","提交前中断","本机回执","406 中断 未提交 传输中断 未提交待复核",w=>w.OpenJournalShortcut("interrupted",true)),
        new("Missing","目录未见","本机回执","稿件消失 目录待核 缺失待回查 找不到稿件",w=>w.OpenJournalShortcut("missing",true)),
        new("Protected","原稿保护","本机回执","原稿受限 版权待核 受限待核 版权投诉 权利限制 删除后保护",w=>w.OpenJournalShortcut("protected",true)),
        new("RemovedRevision","移除后待修订","本机回执","删除后修订 已删除待修订 原稿已移除 接续修订",w=>w.OpenJournalShortcut("revision",true)),
        new("Restricted","退回或受限","本机回执","锁定 限流 退稿 退回 仅自己可见",w=>w.OpenJournalShortcut("restricted",true)),
        new("InReview","审核中","本机回执","审核进度 待审核 审核结果",w=>w.OpenJournalShortcut("audit",true)),
        new("AccountIncidents","合集与锁定","回执与核序","合集解散 合集消失 账号入集查漏 原合集未见 异常稿件 批量锁定 权利投诉 版权限制",w=>w.OpenIncidentShortcut()),
        new("Membership","待核入集","本机回执","回查入集 等待入集 未入集 缺失合集",w=>w.OpenJournalShortcut("membership",true)),
        new("ReviewLog","审核与修订","投稿与回查","修订 编辑旧稿 加长修订 审核记录 复审",w=>w.PostTool(5)),
        new("CaptionLabels","字幕标注核对","稿件与合集","字幕标注 字幕差异 合集字幕 标题不一致 简繁不一致 合集展示名 单集展示名 合集总名",w=>w.OpenCaptionLabels()),
        new("Collections","管理合集","投稿与回查","合集管理 合集名称 合集成员 绑定稿件",w=>w.PostTool(9)),
        new("Order","合集核序","投稿与回查","合集顺序 排序重复 缺话 集号顺序",w=>w.PostTool(8)),
        new("Batch","批量投稿","投稿与回查","批量上传 多集上传 多P上传 多文件",w=>w.PostTool(10)),
        new("Compare","名单对照","投稿与回查","账号对照 全名单 找遗漏 名单核对",w=>w.PostTool(2)),
        new("Repair","补档与复核","投稿与回查","补档 旧稿清理 原片复核",w=>w.PostTool(3))
    ];
    readonly StackPanel directResults=new(){Name="DirectResults"};
    readonly Dictionary<string,Button> directButtons=new(StringComparer.Ordinal);
    static string ToolQuery(string value){
        // Pasting text can leave an incomplete UTF-16 pair at MaxLength.
        try{value=value.Normalize(System.Text.NormalizationForm.FormKC);}
        catch(ArgumentException){return "";}
        return value.Replace(" ","",StringComparison.Ordinal).Replace("分批上传","分P",StringComparison.Ordinal);
    }
    static int Relevance(Destination item,string query,string[] terms){
        const StringComparison comparison=StringComparison.OrdinalIgnoreCase;
        var name=ToolQuery(item.Name);
        if(name.Equals(query,comparison))return 0;
        var aliases=item.Words.Split(' ');
        if(aliases.Contains(query,StringComparer.OrdinalIgnoreCase))return 1;
        if(name.Contains(query,comparison))return 2;
        if(aliases.Any(word=>word.Contains(query,comparison)))return 3;
        if(terms.Length<2)return -1;
        var words=$"{name} {item.Words} {item.Section}";
        return terms.All(t=>words.Contains(t,comparison))?4:-1;
    }
    bool AddToolResults(string search,string[] terms){
        directResults.Children.Clear();
        if(search.Length==0)return false;
        string query=ToolQuery(search);
        if(query.Length<2)return false;
        var results=directTools.Select(t=>(Tool:t,Score:Relevance(t,query,terms)))
            .Where(r=>r.Score>=0).OrderBy(r=>r.Score).Take(6);
        foreach(var (tool,_) in results){
            if(!directButtons.TryGetValue(tool.Id,out var button)){
                var label=new TextBlock{Text=tool.Name,FontWeight=FontWeights.SemiBold,FontSize=13};
                var path=new TextBlock{Text=tool.Section,FontSize=12,Margin=new(0,2,0,0)};
                var lines=new StackPanel{Children={label,path}};
                button=new Button{Name="Direct_"+tool.Id,Style=(Style)FindResource("NavButton"),Content=lines,
                    ToolTip=tool.Section+"  ›  "+tool.Name,Padding=new(10,6,8,6)};
                AutomationProperties.SetName(button,tool.Name);
                AutomationProperties.SetHelpText(button,"打开"+tool.Section+"中的"+tool.Name);
                button.Click+=(_,_)=>OpenDirectTool(tool);
                directButtons.Add(tool.Id,button);
            }
            button.Foreground=RailInk;
            button.Background=directResults.Children.Count==0?ActivePage:Brushes.Transparent;
            ((TextBlock)((StackPanel)button.Content).Children[1]).Foreground=RailHint;
            directResults.Children.Add(button);
        }
        if(directResults.Children.Count==0)return false;
        Navigation.Children.Add(new TextBlock{Text="功能直达",FontSize=12,Foreground=ActiveInk,
            FontWeight=FontWeights.SemiBold,Margin=new(10,7,0,3)});
        Navigation.Children.Add(directResults);
        return true;
    }
    void SearchKeys(object sender,KeyEventArgs e){
        if(Keyboard.Modifiers!=ModifierKeys.None)return;
        bool inBox=ReferenceEquals(sender,PageFilter);
        if(!inBox&&PageFilter.Text.Length==0)return;
        if(e.Key==Key.Escape){
            PageFilter.Clear();
            PageFilter.Focus();
            e.Handled=true;
            return;
        }
        if(e.Key is not (Key.Enter or Key.Down or Key.Up))return;
        var results=directResults.Children.OfType<Button>().Concat(navButtons.Values)
            .Where(b=>b.Visibility==Visibility.Visible&&b.IsEnabled).ToArray();
        int current=inBox?-1:Array.IndexOf(results,e.OriginalSource as Button);
        if(results.Length==0||(!inBox&&current<0))return;
        e.Handled=true;
        if(e.Key==Key.Enter){
            if(!e.IsRepeat)results[Math.Max(0,current)].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return;
        }
        int next=e.Key==Key.Down?Math.Min(results.Length-1,current+1):current-1;
        if(next<0){PageFilter.Focus();return;}
        results[next].Focus();
        results[next].BringIntoView();
    }
    void OpenDirectTool(Destination tool){
        PageFilter.Clear();
        try{tool.Open(this);}
        catch(Exception ex)when(DeskError(ex)||ex is ArgumentException or FormatException){
            Status.Text=tool.Name+"暂时无法打开，请核对账号或本机资料。";
        }
    }
    void OpenCaptionLabels(){
        ShowCreator();
        var pane=EnsureCreator();
        if(!pane.TryBrowsePostPage(1,false)||!pane.ShowCaptionLabels())
            Status.Text="请先登录并同步账号目录，再查看合集和单集的字幕标注。";
    }
    void OpenIncidentShortcut(){
        ShowCreator();
        if(!EnsureCreator().OpenAccountIncidents())Status.Text="正在核对账号，稍后可查看合集与锁定。";
    }
    void OpenJournalShortcut(string state,bool localOnly){
        ShowCreator();
        if(!EnsureCreator().OpenReceiptFilter(state,localOnly))
            Status.Text="回执暂时无法打开，请等待本轮操作结束。";
    }
    void PostTool(int index,bool holds=false){
        ShowCreator();
        if(!EnsureCreator().TryBrowsePostPage(index,holds))
            Status.Text="当前工作页正在处理任务，请稍后再打开。";
    }
}

public sealed partial class CreatorWorkspace {
    internal bool ShowCaptionLabels()=>HasCurrentDirectory&&library.OpenCaptions();
    internal bool TryBrowsePostPage(int index,bool holds){
        if(!CanOpenPostPage(index))return false;
        OpenPostPage(index);
        if(!CanOpenPostPage(index)||tabs.SelectedIndex!=index)return false;
        if(holds)OpenPostingHolds();
        else if(index==5)switchHoldPage?.Invoke(false);
        return true;
    }
}
