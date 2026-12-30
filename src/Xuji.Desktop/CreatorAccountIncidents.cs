using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Xuji.Core;

namespace Xuji.Desktop;

// An episode can be locked while its original collection is still present.
// Keep these facts separate. Nothing in this view authorizes a platform write.
public sealed partial class CreatorWorkspace {
    internal static string LockCode(NativePost? post,NativeReview? review){
        if(post==null||review==null||!SameReceiptReview(post,review))return "lock_check";
        if(review.PendingEdit!=null)return "edit_check";
        if(review.Action==NativeReview.SexualHold)return "sexual_hold";
        if(NativeReview.RightsComplaint(review.Reason))return "rights_complaint";
        if(review.Reason==NativeReview.OriginalCopyrightRestriction)return "copyright_restricted";
        if(NativeReview.SubmissionForbidden(review.Reason))return "publication_restricted";
        return "lock_check";
    }
    internal static string LockStep(string code)=>code switch{
        "rights_complaint"=>"核对权利投诉","copyright_restricted"=>"核对版权授权",
        "publication_restricted"=>"查看投稿限制","sexual_hold"=>"查看单集停投",
        "edit_check"=>"核对编辑结果",_=>"核对锁定原因"
    };
    internal static string LockHint(string code)=>code switch{
        "rights_complaint"=>"权利投诉 · 保留原稿，请在创作中心核对投诉与申诉结果",
        "copyright_restricted"=>"版权限制 · 核对授权，暂不重投",
        "publication_restricted"=>"投稿受限 · 等待平台解除限制",
        "sexual_hold"=>"单集停投 · 到「停投与恢复」核对原片",
        "edit_check"=>"编辑结果待核 · 先核实原稿，暂不重投",
        _=>"已锁定 · 先核对本人稿件详情，暂不重投"
    };
    sealed record IncidentSeries(long CollectionId,string Name,bool Missing,int Locked,int PublicOutside,
        int Complaints,int Copyright,int OtherHolds,int Checking,int[] Episodes){
        internal bool NoVisibleMembers {get;init;}
        internal int WaitingForPublic {get;init;}
        internal string Action=>NoVisibleMembers?"本轮未见原合集和关联稿件，保留回执，等待核对":
            !Missing?"保留原合集和现有顺序，分集核对":
            PublicOutside>0?"核实原合集和稿件归属，优先补回公开原稿":
            WaitingForPublic>0?$"跟进 {WaitingForPublic} 条原稿，重新公开后核对原合集":
            "本轮未见原合集，没有可直接补回的公开稿，保留关联";
        internal string Overview{
            get{
                var parts=new List<string>();
                if(Episodes.Length>0)parts.Add("锁定第 "+string.Join("、",Episodes.Take(12))+(Episodes.Length>12?" 等":"")+" 话");
                if(Copyright>0)parts.Add($"版权限制 {Copyright}");
                if(Complaints>0)parts.Add($"权利投诉 {Complaints}");
                if(OtherHolds>0)parts.Add($"其他保护 {OtherHolds}");
                if(Checking>0)parts.Add($"待核 {Checking}");
                if(PublicOutside>0)parts.Add($"公开未入集 {PublicOutside}");
                return parts.Count==0?Action:string.Join(" · ",parts)+"\n"+Action;
            }
        }
        internal string Detail{
            get{
                string episode=Episodes.Length==0?"":" · 第 "+string.Join("、",Episodes.Take(24))+
                    (Episodes.Length>24?" 等":"")+" 话";
                return $"{Name} · {(Missing?"原合集未见":"合集仍在")} · 锁定 {Locked} 条{episode}"+
                    $"\n版权限制 {Copyright} · 权利投诉 {Complaints} · 其他保护 {OtherHolds} · 待核对 {Checking} · {Action}";
            }
        }
        public override string ToString()=>CollectionId<0?"仅看异常稿件":CollectionId==0?"全部作品":
            NoVisibleMembers?$"{Name}  ·  关联稿件未见":$"{Name}  ·  "+(Missing?"原合集未见  ·  ":"")+$"锁定 {Locked} 条";
    }
    static IncidentSeries[] GroupIncidents(MembershipAuditDisplay[] rows,IReadOnlyDictionary<long,string> names,
        IReadOnlySet<long> missingWithReceipts){
        var visible=rows.Select(r=>r.Collection).ToHashSet();
        var empty=missingWithReceipts.Where(id=>!visible.Contains(id)&&names.ContainsKey(id))
            .Select(id=>new IncidentSeries(id,names[id],true,0,0,0,0,0,0,[]){NoVisibleMembers=true});
        return rows.Where(r=>r.Collection>0&&names.ContainsKey(r.Collection)).GroupBy(r=>r.Collection).Select(group=>{
            var locks=group.Where(r=>r.Video.State==-4).ToArray();
            var missing=group.Any(r=>r.CollectionMissing);
            int Count(string code)=>locks.Count(r=>r.LockDecision==code);
            int checking=Count("lock_check")+Count("edit_check");
            int complaints=Count("rights_complaint"),copyright=Count("copyright_restricted");
            return new IncidentSeries(group.Key,names[group.Key],missing,locks.Length,group.Count(r=>r.PublicUnassigned),
                complaints,copyright,locks.Length-checking-complaints-copyright,checking,
                locks.Select(r=>r.Episode).Where(ep=>ep>0).Distinct().Order().ToArray());
        }).Where(group=>group.Missing||group.Locked>0).Concat(empty).OrderByDescending(group=>group.Missing)
          .ThenByDescending(group=>group.Locked).ThenBy(group=>group.CollectionId).ToArray();
    }
    // A missing collection alone does not mean the active run can recover it.
    // Count only original identities still on this run's approved watch list.
    IncidentSeries[] WithRecoveryWatches(MembershipAuditCache cache,NativeAutoSlot? grant){
        if(grant==null||approvedRestores.Count==0)return cache.Incidents;
        var approved=grant.Approved;
        return cache.Incidents.Select(group=>{
            if(!group.Missing||group.NoVisibleMembers||
               !approvedRestores.TryGetValue(group.CollectionId,out var plan)||!plan.WaitingForPublic||
               !approved.Contains((plan.Show,plan.Subject,plan.CurrentId.ToString())))return group;
            var known=plan.Watched!.ToHashSet();
            var count=cache.Rows.Count(row=>row.Collection==group.CollectionId&&row.Actual<=0&&
                row.Video.State is -4 or -2 or -1 or -30 or -60 or -6&&
                known.Contains(new(row.Video.Aid,row.Bvid,row.Title,row.Episode)));
            return group with{WaitingForPublic=count};
        }).ToArray();
    }
    static object IncidentSummary(IncidentSeries[] groups)=>new{
        affectedSeries=groups.Length,missingCollections=groups.Count(x=>x.Missing),trackedLocks=groups.Sum(x=>x.Locked),
        complaints=groups.Sum(x=>x.Complaints),copyright=groups.Sum(x=>x.Copyright),checking=groups.Sum(x=>x.Checking),
        waitingForPublic=groups.Sum(x=>x.WaitingForPublic),otherHolds=groups.Sum(x=>x.OtherHolds),truncated=groups.Length>12,
        groups=groups.Take(12).Select(x=>new{collectionId=x.CollectionId,title=SafeLabel(x.Name,72),missing=x.Missing,noVisibleMembers=x.NoVisibleMembers,
            locked=x.Locked,waitingForPublic=x.WaitingForPublic,publicOutside=x.PublicOutside,complaints=x.Complaints,copyright=x.Copyright,
            checking=x.Checking,otherHolds=x.OtherHolds,episodes=x.Episodes.Take(24),episodesTruncated=x.Episodes.Length>24})
    };

    readonly Button incidentHome=HoldAction("OpenAccountIncidents","合集与锁定");
    internal bool OpenAccountIncidents(){
        if(!TryBrowsePostPage(4,false))return false;
        membershipAuditSection.IsExpanded=true;
        membershipAuditFilter.SelectedIndex=0;
        membershipAuditQuery.Clear();
        if(incidentPicker.Items.Contains(AffectedOnly))incidentPicker.SelectedItem=AffectedOnly;
        FilterMembershipAudit();
        membershipAuditSection.BringIntoView();
        return true;
    }
    readonly ComboBox incidentPicker=new(){Name="AffectedShows",MinWidth=130,MaxWidth=350,
        HorizontalAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center,
        Padding=new(7,3,6,3),Visibility=Visibility.Collapsed,ToolTip="按作品查看锁定、退回和原合集状态"};
    readonly TextBlock incidentHint=CreatorVisual.Text("");
    bool bindingIncidents;
    static readonly IncidentSeries AllSeries=new(0,"",false,0,0,0,0,0,0,[]);
    static readonly IncidentSeries AffectedOnly=AllSeries with{CollectionId=-1};
    string incidentTotals="";
    const string AuditHeading="账号入集查漏";
    UIElement IncidentControls(){
        incidentHome.Visibility=Visibility.Collapsed;
        incidentHome.Foreground=CreatorVisual.Accent;
        incidentHome.FontWeight=FontWeights.SemiBold;
        incidentHome.Click+=(_,_)=>OpenAccountIncidents();
        AutomationProperties.SetName(incidentPicker,"按异常作品查看稿件和合集");
        incidentHint.TextTrimming=TextTrimming.CharacterEllipsis;
        incidentHint.TextWrapping=TextWrapping.NoWrap;
        incidentHint.LineHeight=20;
        incidentHint.MaxHeight=40;
        incidentHint.VerticalAlignment=VerticalAlignment.Center;
        incidentHint.Margin=new(10,0,0,0);
        incidentHint.Visibility=Visibility.Collapsed;
        incidentPicker.SelectionChanged+=(_,_)=>{
            if(bindingIncidents)return;
            if(incidentPicker.SelectedItem is IncidentSeries {CollectionId:not 0}){
                membershipAuditFilter.SelectedIndex=0;
                membershipAuditQuery.Clear();
            }
            DisplayIncidentHint();
            FilterMembershipAudit();
        };
        var panel=new Grid();
        panel.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(2,GridUnitType.Star)});
        panel.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(3,GridUnitType.Star)});
        Grid.SetColumn(incidentHint,1);
        panel.Children.Add(incidentPicker);
        panel.Children.Add(incidentHint);
        return panel;
    }
    void DisplayIncidentHint(){
        var selected=incidentPicker.SelectedItem as IncidentSeries;
        var hint=selected is {CollectionId:>0}?selected.Detail:"选择作品查看锁定集数和处理方式。原合集未见时先核对，已有稿件不重复上传。";
        incidentHint.Text=selected is {CollectionId:>0}?selected.Overview:
            selected==AffectedOnly?incidentTotals:"选择作品查看锁定集数、原因和处理方式";
        incidentPicker.ToolTip=incidentHint.ToolTip=hint;
    }
    void ShowIncidents(IncidentSeries[] groups){
        var selected=(incidentPicker.SelectedItem as IncidentSeries)?.CollectionId;
        bindingIncidents=true;
        try{
            bool show=groups.Length>0;
            incidentPicker.Visibility=incidentHint.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            int absent=groups.Count(g=>g.NoVisibleMembers);
            incidentTotals=show?(absent==0?"":$"关联稿件未见 {absent} 部 · ")+
                $"版权限制 {groups.Sum(g=>g.Copyright)} · 权利投诉 {groups.Sum(g=>g.Complaints)}"+
                (groups.Sum(g=>g.OtherHolds)>0?$" · 其他保护 {groups.Sum(g=>g.OtherHolds)}":"")+
                $" · 待核 {groups.Sum(g=>g.Checking)}":"";
            incidentHome.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            incidentHome.Content=show?$"合集与锁定 · {groups.Length} 部":"合集与锁定";
            incidentHome.ToolTip=show?$"原合集未见 {groups.Count(g=>g.Missing)} · 锁定 {groups.Sum(g=>g.Locked)} 条\n"+
                incidentTotals+"\n查看受影响作品和分集原因":null;
            incidentPicker.ItemsSource=show?new[]{AllSeries,AffectedOnly}.Concat(groups).ToArray():null;
            if(show)incidentPicker.SelectedItem=selected<0?AffectedOnly:groups.FirstOrDefault(g=>g.CollectionId==selected)??AllSeries;
            membershipAuditSection.Header=show?
                $"{AuditHeading}  ·  {groups.Length} 部需核对  ·  原合集未见 {groups.Count(g=>g.Missing)}  ·  锁定 {groups.Sum(g=>g.Locked)} 条":
                AuditHeading+" · 独立于上传队列";
            membershipAuditSection.ToolTip=show?string.Join("\n",groups.Take(8).Select(g=>g.Detail)):null;
            DisplayIncidentHint();
        }finally{bindingIncidents=false;}
    }
}
