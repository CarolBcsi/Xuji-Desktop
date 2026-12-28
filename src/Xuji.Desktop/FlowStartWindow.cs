using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Xuji.Desktop;

// A launch is a single decision. The choice is read only from this dialog instance.
internal sealed class FlowStartWindow:Window {
    readonly CheckBox cleanup=new(){Name="CleanupReplacedDraft",
        Content="新稿正常公开、入集并核序后，自动删除已替换的旧稿",
        FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,2)
    };
    internal bool AllowCleanup=>DialogResult==true&&cleanup.IsEnabled&&cleanup.IsChecked==true;
    readonly CheckBox resume=new(){Name="ResumeInterruptedFlow",Content="异常退出后，下次打开工作台时接续一次",Margin=new Thickness(0,10,0,2)};
    internal bool AllowResume=>DialogResult==true&&resume.IsEnabled&&resume.IsChecked==true;
    internal FlowStartWindow(string identity,int intake,int allowed,int pending,int unbound,string recovery,
        bool manager,string[] titles,string postingPreferences="",int singleSplits=0){
        Title="确认启动全流程";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ShowInTaskbar=false;Width=708;Height=724;MinHeight=440;MinWidth=465;
        MaxHeight=Math.Max(390,SystemParameters.WorkArea.Height-35);
        CreatorVisual.WindowStyle(this);
        var ink=CreatorVisual.Ink;
        var accent=CreatorVisual.Accent;
        var hint=CreatorVisual.Muted;
        TextBlock Text(string value,Brush color,int size=14,bool strong=false)=>new(){
            Text=value,Foreground=color,FontSize=size,TextWrapping=TextWrapping.Wrap,
            FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,4,0,4)};
        var shell=new DockPanel{Margin=new Thickness(20,15,20,15)};Content=shell;
        var head=new StackPanel();DockPanel.SetDock(head,Dock.Top);shell.Children.Add(head);
        head.Children.Add(CreatorVisual.Heading("\uE768","启动 Bangumi 全流程"));
        head.Children.Add(Text(identity,ink,14,true));
        var bottom=new StackPanel{Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(bottom,Dock.Bottom);shell.Children.Add(bottom);
        cleanup.IsEnabled=manager;cleanup.IsChecked=false;
        cleanup.Margin=new Thickness(0,0,0,3);
        var cleanupNote=Text("",hint,13);
        var caution=CreatorVisual.Card(new StackPanel{Children={cleanup,cleanupNote}},11);
        void DescribeCleanup(){
            bool enabled=manager&&cleanup.IsChecked==true;
            caution.Background=enabled?CreatorVisual.DangerSurface:Brushes.White;
            cleanupNote.Foreground=enabled?CreatorVisual.Danger:hint;
            cleanupNote.Text=enabled?"删除不可撤销。仅限同账号、同一集且有明确替换关系的锁定、退回或仍受限稿件。其他重复稿件由你决定。":
                manager?"本次保留所有旧稿，之后可在「稿件与合集」手动处理。":"当前投稿账号未核验，本次不自动删除。";
        }
        cleanup.Checked+=(_,_)=>DescribeCleanup();
        cleanup.Unchecked+=(_,_)=>DescribeCleanup();
        DescribeCleanup();
        bottom.Children.Add(caution);
        bottom.Children.Add(Text("确认所选作品的自制及发布权后，序集会向这个账号公开投稿。",ink,14,true));
        var actions=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content="取消",IsCancel=true,Padding=new Thickness(18,8,18,8)};
        var start=new Button{Content="确认并启动",Background=accent,BorderBrush=accent,Foreground=Brushes.White,
            Padding=new Thickness(18,8,18,8),Margin=new Thickness(7,2,0,2)};
        AutomationProperties.SetAutomationId(start,"ConfirmBangumiStart");
        AutomationProperties.SetAutomationId(cleanup,"AllowReplacedRemoval");
        start.Click+=(_,_)=>DialogResult=true;
        actions.Children.Add(cancel);actions.Children.Add(start);bottom.Children.Add(actions);
        var body=new StackPanel{Margin=new Thickness(0,0,8,0)};
        resume.IsEnabled=manager&&CreatorProfile.Exists&&!CreatorProfile.Paused;
        body.Children.Add(resume);
        body.Children.Add(Text("须记住登录。90 天内重新核对同一账号、准备队列、分区和名单后才继续投稿。正常退出、停止或暂停投稿会取消接续。原稿自动删除权限不会延续。",hint,13));
        shell.Children.Add(CreatorVisual.Card(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}));
        var counts=new UniformGrid{Columns=3};
        foreach(var (label,n) in new[]{("追踪下载",intake),("公开投稿",allowed),("待建合集",pending)}){
            counts.Children.Add(new StackPanel{Margin=new Thickness(5,0,5,0),Children={
                Text(label,hint,13),Text($"{n} 部",accent,18,true)}});
        }
        body.Children.Add(new Border{Background=CreatorVisual.AccentSurface,
            CornerRadius=new CornerRadius(9),Padding=new Thickness(10,4,10,4),Child=counts});
        if(singleSplits>0)body.Children.Add(Text($"另有 {singleSplits} 集由你单独指定分 P。仅提交所选集，其余集仍停投。",accent,14,true));
        if(unbound>0)body.Children.Add(Text($"跳过 {unbound} 部已开启三项开关但未关联 Bangumi 的作品。",hint));
        body.Children.Add(new Expander{Header="查看本次投稿名单",Content=new ListBox{ItemsSource=titles,MaxHeight=168},Margin=new Thickness(0,6,0,6)});
        body.Children.Add(Text("下载、出片与投稿",ink,15,true));
        if(postingPreferences.Length>0)body.Children.Add(Text("本次排片  ·  "+postingPreferences,accent,13,true));
        var media=Text(AutoTailOverview.Summary(),accent,13,true);
        media.ToolTip=AutoTailOverview.Summary(true);
        body.Children.Add(media);
        body.Children.Add(Text("本机准备队列会同时接续已排队的收件和渲染。只允许上方名单中的作品公开投稿。",hint));
        body.Children.Add(Text("接续已核验的本地原片、成片和新下载。按自制类型投稿，用正片抽帧作封面。先查重，缺合集时使用 Bangumi 封面和中文简介创建。公开后入集，按集号升序核对。",hint));
        body.Children.Add(Text("补档与回查",ink,15,true));
        body.Children.Add(Text(recovery.Trim(),hint));
        body.Children.Add(Text("退回稿按修订条件处理。已标记流量受影响的本机稿件优先换源，30 分钟后回查，仍受限或不支持换源时最多再提交一条关联修订。",hint));
        body.Children.Add(Text("最小化后继续运行。停止、退出或账号失效会结束本次授权。",hint));
        Loaded+=(_,_)=>cancel.Focus();
    }
}
