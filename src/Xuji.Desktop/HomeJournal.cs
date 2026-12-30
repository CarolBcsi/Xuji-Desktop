using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Only the last complete, account-bound journal can describe the current
    // online outcome. Never infer it from the last locally saved stage.
    internal sealed record HomeJournal(long Generation,WeakReference<CreatorDirectory> Source,
        DateTimeOffset Captured,IReadOnlyDictionary<string,int> Counts);
    HomeJournal? homeJournal;
    internal const string RemovedRevisionLabel="原稿已移除 · 待修订";
    internal static string RemovedRevisionMessage(NativeReview review)=>review.NewSplitSubmission?
        (review.Output==""?"原分 P 已删除，正按确认方案准备新稿。":"原分 P 已删除，新稿已出片。提交前将再次核对本人稿件与各分段。"):
        review.Action switch{
        NativeReview.First or NativeReview.Second or NativeReview.Repair=>
            $"保留原审核记录，接续{review.Action}前仍须核对投稿设置和素材。",
        _=>"保留原审核记录，按已选方案核对替换原片和投稿设置。"
    };
    internal static NativeReceiptView RemovedRevisionView(NativeReceiptView view,NativeReview review)=>
        view with{Online=RemovedRevisionLabel,Message=RemovedRevisionMessage(review)};
    internal const string MissingEpisodeHold="目录未见 · 单集停投",DeletedEpisodeHold="已删除 · 单集停投",
        MissingRightsHold="目录未见 · 权利限制",DeletedRightsHold="已删除 · 权利限制",
        MissingPublicationHold="目录未见 · 投稿受限",DeletedPublicationHold="已删除 · 投稿受限";
    internal static bool IsMissingReviewProtection(string online)=>online is
        MissingEpisodeHold or DeletedEpisodeHold or MissingRightsHold or DeletedRightsHold or
        MissingPublicationHold or DeletedPublicationHold;
    static bool SameReceiptReview(NativePost post,NativeReview review)=>
        post.Uid>0&&post.Collection>0&&post.Episode>0&&post.Aid>0&&
        post.Bvid is {Length:12}&&post.Bvid.StartsWith("BV",StringComparison.Ordinal)&&
        post.Bvid.All(char.IsAsciiLetterOrDigit)&&!string.IsNullOrWhiteSpace(post.Title)&&
        (review.Uid,review.Collection,review.Episode,review.Aid,review.Bvid,review.Title)==
        (post.Uid,post.Collection,post.Episode,post.Aid,post.Bvid,post.Title);
    // Caller supplies the current, complete account directory. Local review
    // protection is independent of removal evidence and grants no permission.
    internal static NativeReceiptView? MissingReviewProtection(NativePost post,NativeReceiptIndex index,
        NativeReview? review,MissingReceiptDiagnostic? missing=null){
        if(review==null||!SameReceiptReview(post,review)||!index.NoTrace(post))return null;
        bool stopped=review.Action==NativeReview.SexualHold;
        bool recorded=missing is {Result:"Protected",Code:"Copyright",ConfirmedRights:true}&&missing.Describes(post);
        bool restricted=recorded||NativeReview.SubmissionForbidden(review.Reason);
        if(!stopped&&!restricted)return null;
        var view=index.View(post);
        if(view.Online!="等待回查")return null;
        bool rights=recorded||restricted&&(NativeReview.RightsComplaint(review.Reason)||review.Reason.Contains("版权")||
            review.Reason.Contains("侵权")||review.Reason.Contains("未经授权")||review.Reason.Contains("未获授权"));
        // Only a current, verified protection record can add deletion evidence.
        if(missing is {Result:"Protected",Code:not ("OwnerMismatch" or "AccountMismatch" or "DeletionConflict")}&&
           missing.Evidence is not {Deleted:true} or {ApiCode:0,ArchiveState:-100,Status:"Deleted" or "OwnerDeleted"})
            view=ApplyAbsence(view,post,index,missing);
        bool deleted=view.Online is "已删除 · 版权待核" or "已删除 · 受限待核";
        string online=stopped?(deleted?DeletedEpisodeHold:MissingEpisodeHold):
            rights?(deleted?DeletedRightsHold:MissingRightsHold):(deleted?DeletedPublicationHold:MissingPublicationHold);
        string message=stopped?"涉色情单集停投。":"";
        if(restricted)message+=NativeReview.RightsComplaint(review.Reason)?"权利投诉，保留原审核记录。":
            rights?"版权限制，请核对原稿授权。":
            review.Reason.Contains("禁止投稿")?"原稿审核记录明确禁止投稿。":"原稿有投稿限制。";
        message+=stopped?"请在「停投与恢复」核对，暂不重发。":"请在「审核与修订」核对，暂不重发。";
        if(view.Message.Length>0)message+=" "+view.Message;
        return view with{Online=online,Message=message};
    }
    internal static string HomeReceiptKey(NativeReceiptView row)=>row.Online switch{
        "已公开 · 已入集"=>"published",
        "未确认受理"=>"pending",
        "未提交，待复核"=>"interrupted",
        "尚未提交"=>"transfer",
        "等待回查" or "缺失待回查"=>"missing",
        RemovedRevisionLabel=>"revision",
        "锁定" or "退回" or "仅自见"=>"restricted",
        "原稿受限待核" or "已删除 · 版权待核" or "已删除 · 受限待核"=>"protected",
        _ when IsMissingReviewProtection(row.Online)=>"protected",
        "审核中"=>"audit",
        "处理中" or "转码中"=>"transcoding",
        _ when row.Online.StartsWith("公开限流",StringComparison.Ordinal)=>"restricted",
        _=>"verify"
    };
    // Supply diagnostics only with a complete, current account directory.
    internal static NativeReceiptView ApplyAbsence(NativeReceiptView view,NativePost post,NativeReceiptIndex index,
        MissingReceiptDiagnostic info){
        if(view.Online!="等待回查"||!index.NoTrace(post)||!info.Describes(post))return view;
        bool held=info.Result=="Protected";
        string online=held?"原稿受限待核":"缺失待回查";
        if(info.Evidence is {Deleted:true,ArchiveState:-100} evidence){
            bool rights=info.Code is "Copyright" or "RightsComplaint"||evidence.Reasons.Any(r=>r.Code is
                "CopyrightMention" or "CopyrightRestriction" or "RightsComplaint" or "AuthorizationRequired");
            online=rights?"已删除 · 版权待核":held?"已删除 · 受限待核":"已删除 · 待核补投";
        }
        return view with{Online=online,Message=info.Message+(info.Checked is {} at?$" · {at.ToLocalTime():MM-dd HH:mm} 核对":"")};
    }
    void ReviewHomeJournal(CreatorDirectory? observed,bool complete){
        homeJournal=null;
        if(!complete||observed==null||CurrentReceiptCount is not {} count)return;
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var row in receiptRows.AsSpan(0,count)){
            string key=HomeReceiptKey(row);
            counts[key]=counts.GetValueOrDefault(key)+1;
        }
        homeJournal=new(journalGeneration,new(observed),observed.Captured,counts);
    }
    internal HomeJournal? CurrentHomeJournal(int total,DateTimeOffset now){
        if(homeJournal is not {} snapshot||snapshot.Generation!=journalGeneration||
            CurrentReceiptCount!=total||!snapshot.Source.TryGetTarget(out var directory)||
            !ReferenceEquals(directory,client?.ObservedDirectory)||snapshot.Captured>now||
            now-snapshot.Captured>TimeSpan.FromMinutes(40))return null;
        return snapshot;
    }
}

public sealed partial class HomePanel {
    static readonly (string Key,string Hint,string Color)[] journalGroups=[
        ("published","当前目录已确认公开且属于目标合集。排序另查合集核序。","#087963"),
        ("audit","平台仍在审核，等待审核结果。","#414ABF"),
        ("transcoding","平台正在处理或转码。","#414ABF"),
        ("transfer","有本机传输记录，尚未确认平台受理。","#414ABF"),
        ("pending","提交结果不明确，等待核实，不能重复投稿。","#935713"),
        ("interrupted","中断发生在提交前，恢复前需核实当前任务及平台限制。","#935713"),
        ("restricted","包括退回、锁定、仅自己可见和公开限流。","#A33C4A"),
        ("protected","单集停投、投稿限制或权利记录仍需核对。目录未见或原稿已删除时也保留保护。","#A33C4A"),
        ("revision","已核实原稿移除，保留原审核记录。接续修订仍须核对投稿设置和素材。","#414ABF"),
        ("missing","本次目录没有匹配稿件，不能仅凭缺失判为已删除。","#935713"),
        ("verify","核对身份、入集状态或已移除的原稿。","#935713")
    ];
    readonly WrapPanel journalLinks=new(){Margin=new(0,6,0,0)};
    readonly Border journalCard=new(){Background=Brushes.White,BorderBrush=Line,BorderThickness=new(1),
        CornerRadius=new(10),Margin=new(5),Padding=new(14,8,14,10),Visibility=Visibility.Collapsed};
    CreatorWorkspace.HomeJournal? displayedJournal;

    void BuildJournalCard(Button all){
        var head=new DockPanel();
        all.Padding=new(6,3,6,3);
        all.Margin=new(0);
        all.BorderThickness=new(0);
        DockPanel.SetDock(all,Dock.Right);
        head.Children.Add(all);
        stageTitle.Margin=new(0,0,12,0);
        head.Children.Add(stageTitle);
        head.Children.Add(stageSummary);
        journalCard.Child=new StackPanel{Children={head,journalLinks}};
    }
    void DisplayHomeJournal(CreatorWorkspace.HomeJournal? summary,bool visible,int total,int unresolved){
        journalCard.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        if(!visible){displayedJournal=null;journalLinks.Children.Clear();stageSummary.Text="";return;}
        if(summary==null){
            if(displayedJournal!=null)journalLinks.Children.Clear();
            displayedJournal=null;
            journalLinks.Visibility=Visibility.Collapsed;
            stageSummary.Text=$"共 {total} 条，{unresolved} 条尚无受理编号。平台状态待核实。";
            return;
        }
        if(ReferenceEquals(displayedJournal,summary))return;
        displayedJournal=summary;
        stageSummary.Text=$"按 {summary.Captured.ToLocalTime():MM-dd HH:mm} 目录核对 · 选择状态查看明细";
        journalLinks.Children.Clear();
        journalLinks.Visibility=Visibility.Visible;
        foreach(var (key,hint,color) in journalGroups){
            if(summary.Counts.GetValueOrDefault(key) is not >0)continue;
            var title=CreatorWorkspace.ReceiptTitle(key);
            int n=summary.Counts[key];
            var label=new StackPanel{Orientation=Orientation.Horizontal};
            var value=Text(n.ToString("N0"),15,BrushOf(color),true);
            value.FontFamily=Digits;
            value.Margin=new(8,0,0,0);
            label.Children.Add(Text(title,13,Ink));
            label.Children.Add(value);
            var button=Link("receipt:"+key,label,BrushOf("#F5F7FC"));
            button.Name="HomeReceipt_"+key;
            button.ToolTip=hint;
            button.Padding=new(9,5,9,5);
            button.Margin=new(0,0,6,3);
            AutomationProperties.SetName(button,$"{title} {n} 条，查看回执");
            AutomationProperties.SetHelpText(button,hint);
            journalLinks.Children.Add(button);
        }
    }
}
