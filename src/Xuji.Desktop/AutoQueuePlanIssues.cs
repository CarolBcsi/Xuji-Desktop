using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Xuji.Core;
using Workflow=Xuji.Core.CreatorQueueWorkflowStates;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    // Keep the original plan scope indices. Each issue gets one primary
    // category. A title, file name or free-form platform message is not evidence.
    const int FirstIssueScope=8;
    enum PlanIssue {None,Missing,Receipt,Preview,Restricted,Membership,Deferred,Hold}
    static readonly string[] PlanIssueNames=["只看问题","缺原片","回执待核","待审阅","受限保护","入集核序","临时延后","停投复核"];
    static readonly string[] IssueSteps=["","到我的追番查看选源","查看投稿回执，勿重复投稿","打开打码审阅",
        "先核对权限与保护原因","查看投稿回执中的入集查漏","按原计划等待复查","查看停投与恢复"];
    const string IssueHelp="只看当前计划中有明确记录的缺片、回执待核、打码待审阅、受限、入集核序、延后或停投复核。未播、在途、正常审核和已移出项不计。";
    readonly CheckBox onlyIssues=new(){Name="OnlyPlanIssues",Content="只看问题",ToolTip=IssueHelp,
        VerticalAlignment=VerticalAlignment.Center,Margin=new(0,1,6,1)};
    readonly Button planCheck=new(){Name="CheckPlanIssues",Content="核对清单…",FontSize=13,
        Margin=new(4,1,0,1),Padding=new(6,3,6,3),Visibility=Visibility.Collapsed,
        ToolTip="核对当前筛选的全部问题。仅看工作台已有目录与回执，不联网、不放行、不改排片。"};
    int previousPlanScope;
    Popup? planReport;
    TextBox reportText=null!;
    TextBlock reportNote=null!;
    Button copyPlanReport=null!;

    FrameworkElement BuildPlanIssueControls(){
        var bar=new DockPanel{Name="PlanIssuesBar"};
        DockPanel.SetDock(planCheck,Dock.Right);
        bar.Children.Add(planCheck);bar.Children.Add(onlyIssues);bar.Children.Add(planResult);
        onlyIssues.Click+=(_,_)=>planScope.SelectedIndex=onlyIssues.IsChecked==true?FirstIssueScope:previousPlanScope;
        planScope.ToolTip="按计划状态或问题类型筛选。"+IssueHelp;
        planCheck.Click+=(_,_)=>OpenPlanReport();
        planCheck.IsVisibleChanged+=(_,_)=>{if(!planCheck.IsVisible)HidePlanReport();};
        planPane.Unloaded+=(_,_)=>HidePlanReport();
        AutomationProperties.SetHelpText(onlyIssues,IssueHelp);
        return bar;
    }
    void RefreshPlanIssueControls(bool problems,int count){
        if(!problems)previousPlanScope=Math.Max(0,planScope.SelectedIndex);
        onlyIssues.IsChecked=problems;
        planCheck.Visibility=problems&&count>0?Visibility.Visible:Visibility.Collapsed;
        if(problems){
            planResult.Text=count==0?"没有匹配的问题，可清空筛选。":$"{count} / {projectedPlan.Length} 项";
            planResult.ToolTip=$"当前符合条件 {count} 项，计划共 {projectedPlan.Length} 项。"+IssueHelp;
        }else planResult.ToolTip=null;
    }

    PlanIssueEvidence? PlanEvidence(bool inspect){
        if(closed||uid<=0||ranking!=null||RankingFailed||recheckSnapshot!=null||directory==null)return null;
        for(DependencyObject? node=this;node!=null;node=VisualTreeHelper.GetParent(node))
            if(node is CreatorWorkspace host)return host.CurrentPlanEvidence(this,uid,directory,workflowPosts,inspect);
        return null;
    }

    internal static bool PreviewStage(string stage)=>stage is "停投·涉色情" or
        CreatorWorkspace.MissingEpisodeHold or CreatorWorkspace.DeletedEpisodeHold;

    PlanIssue IssueOf(PlanRow row,PlanIssueEvidence? evidence){
        var state=PlanStatus(row).State;
        if(row.Active||row.RemovedSequence!=null||row.Sequence>0||state is Workflow.Completed or Workflow.Parked or
            Workflow.Removed or Workflow.Ready or Workflow.Transmitting or Workflow.Editing or Workflow.Downloading or
            Workflow.Preparing or Workflow.Rendering or Workflow.WaitingRender)return PlanIssue.None;
        if(row.Stage is "等待播出" or "审核中" or "修改审核中" or "处理中" or "转码中" or "已受理" or "原片已在库" or
            "原稿可修订" or "短版另投" or
            "已排片待出片" or PriorityWaitStage)return PlanIssue.None;
        if(PreviewStage(row.Stage)&&row.ReceiptOnly&&evidence?.PreviewReady(row.Collection,row.Episode,row.Title)==true)
            return PlanIssue.Preview;
        if(row.Stage=="未提交，待复核"&&row.ReceiptOnly&&evidence?.Deferred(row.Collection,row.Episode,row.Title)==true)
            return PlanIssue.Deferred;
        if(row.Stage is CreatorWorkspace.MissingRightsHold or CreatorWorkspace.DeletedRightsHold or
            CreatorWorkspace.MissingPublicationHold or CreatorWorkspace.DeletedPublicationHold or
            "权利限制" or "平台限制" or "平台禁止换源" or "原稿不可编辑" or
            "稿件锁定" or "仅自见" or "公开限流" or "已删除·保留保护" or
            "原稿受保护" or "历史稿限流" or "历史稿锁定" or "仅查集")return PlanIssue.Restricted;
        if(row.Stage is "提交待核" or "未提交，待复核" or "编辑回执待核" or "目录未见" or "目录待同步" or
            "已删除·待复核" or "身份待核" or "状态待核" or "原稿待复核" or "历史稿待复核")return PlanIssue.Receipt;
        if(state==Workflow.Membership||row.Stage is "同集多稿" or "入集待核" or "已公开待入集" or "等待排序" or "排序待核" or
            "合集归属待核" or "合集待核")return PlanIssue.Membership;
        if(row.Stage is "等待复查" or "等待定点回查" or "下载待复查" or "来源暂停" or "来源待刷新" or
            "原稿暂缓" or "尚未开放编辑" or "首映未结束" or "状态缺失" or "原视频编号缺失" or "分区缺失" or
            "简中待查")return PlanIssue.Deferred;
        if(row.Episode>0&&state==Workflow.WaitingDownload&&(row.State=="等待原片"||
            row.Stage is "待下载" or "待补查来源" or "补档待下载"))return PlanIssue.Missing;
        if(row.Stage is CreatorWorkspace.MissingEpisodeHold or CreatorWorkspace.DeletedEpisodeHold or
            "单集停投" or "整部停投" or "本集停投" or "停投·涉色情" or "本集暂缓"||
            row.Review&&row.Episode>0&&state is Workflow.Blocked or Workflow.Unknown)return PlanIssue.Hold;
        return PlanIssue.None;
    }

    string PlanIssueHint(PlanRow row){
        if(planScope.SelectedIndex<FirstIssueScope)return "";
        var evidence=row.ReceiptOnly&&(PreviewStage(row.Stage)||row.Stage=="未提交，待复核")?PlanEvidence(false):null;
        var issue=IssueOf(row,evidence);
        return issue==PlanIssue.None?"":PlanIssueNames[(int)issue]+"  ·  "+IssueSteps[(int)issue];
    }

    // The copy is built from bounded numbers and fixed labels only. Nothing
    // from the title, reason, local path, account, archive ID or digest is copied.
    string IssueReportText(){
        if(closed||planPane.Visibility!=Visibility.Visible||planScope.SelectedIndex<FirstIssueScope||
            planRows.Items.Count==0)return "";
        var evidence=PlanEvidence(true);
        var labels=new Dictionary<string,int>(StringComparer.Ordinal);
        var result=new StringBuilder();
        int count=0;
        foreach(var row in planRows.Items.Cast<PlanRow>()){
            var issue=IssueOf(row,evidence);
            if(issue==PlanIssue.None||planScope.SelectedIndex!=FirstIssueScope&&
                planScope.SelectedIndex!=FirstIssueScope+(int)issue)return "";
            string group="作品待核";
            if(ArchiveCapture.Id(row.Collection)){
                labels.TryAdd(row.Collection,labels.Count+1);
                group=$"作品 {labels[row.Collection]}";
            }
            var number=row.Episode is >0 and <=100000?$"第 {row.Episode} 集":"集号待核";
            var verdict=!row.ReceiptOnly?"仅计划记录，无法核对回执":
                evidence?.Compare(row.Collection,row.Episode,row.Title)??"目录或回执待同步";
            result.AppendLine($"{++count}. {group} · {number} · {PlanIssueNames[(int)issue]} · {verdict} · {IssueSteps[(int)issue]}");
        }
        return $"完整计划 · 当前筛选 {count} 项 · 仅本机快照，未联网{Environment.NewLine}"+result.ToString().TrimEnd();
    }

    void OpenPlanReport(){
        var text=IssueReportText();
        if(text.Length==0){FilterPlan();return;}
        if(planReport==null)BuildPlanReport();
        reportText.Text=text;reportText.ScrollToHome();
        reportNote.Text="本次作品序号仅用于区分同名或同集。目录未见不代表已删除，尚未确认的稿件保留回执。";
        copyPlanReport.IsEnabled=true;
        ((Border)planReport!.Child).Width=Math.Clamp(planPane.ActualWidth,288,490);
        if(!planCheck.IsVisible||PresentationSource.FromVisual(planCheck)==null)return;
        planReport.IsOpen=true;
        reportText.Focus();
    }
    void HidePlanReport(){
        if(planReport==null)return;
        reportText.Clear();reportNote.Text="";
        copyPlanReport.IsEnabled=false;
        if(planReport.IsOpen)planReport.IsOpen=false;
    }
    void BuildPlanReport(){
        var back=new Button{Name="ClosePlanReport",Content="关闭",Padding=new(8,3,8,3)};
        copyPlanReport=new(){Name="CopyPlanReport",Content="复制匿名清单",Padding=new(8,3,8,3),Margin=new(0,0,6,0),
            ToolTip="仅含本次序号、集数、类别和核对结果。不会复制片名、账号、路径或平台原文。"};
        var actions=new WrapPanel{Children={copyPlanReport,back}};
        reportText=new(){Name="PlanReportText",IsReadOnly=true,IsReadOnlyCaretVisible=true,
            TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FontSize=13,
            Margin=new(0,5,0,5),Height=Math.Clamp(SystemParameters.WorkArea.Height*.3,110,240)};
        AutomationProperties.SetName(reportText,"筛选问题的匿名清单和本地核对结果");
        reportNote=CreatorVisual.Text("");
        reportNote.Margin=new(0,0,0,6);
        AutomationProperties.SetLiveSetting(reportNote,AutomationLiveSetting.Polite);
        var content=new StackPanel{Children={CreatorVisual.Text("本地核对 · 仅查看",CreatorVisual.Ink,15,true),
            CreatorVisual.Text("依据当前筛选、回执和已同步目录。不会恢复投稿或调整队列。"),reportText,reportNote,actions}};
        KeyboardNavigation.SetTabNavigation(content,KeyboardNavigationMode.Cycle);
        planReport=new Popup{PlacementTarget=planCheck,Placement=PlacementMode.Bottom,StaysOpen=false,
            AllowsTransparency=true,VerticalOffset=3,Child=CreatorVisual.Card(content,10)};
        planReport.Closed+=(_,_)=>{if(!planReport.IsOpen)HidePlanReport();};
        void Back(){HidePlanReport();planCheck.Focus();}
        back.Click+=(_,_)=>Back();
        content.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){Back();e.Handled=true;}};
        copyPlanReport.Click+=(_,_)=>{
            if(!planReport.IsOpen||!copyPlanReport.IsEnabled)return;
            var current=IssueReportText();
            if(current.Length==0||reportText.Text!=current){
                reportText.Clear();copyPlanReport.IsEnabled=false;reportNote.Text="计划或回执有变化，请关闭后重新核对。";
                return;
            }
            try{Clipboard.SetText(current);reportNote.Text="已复制匿名清单。";}
            catch(System.Runtime.InteropServices.ExternalException){reportNote.Text="剪贴板正忙，请稍后重试。";}
        };
    }
}
