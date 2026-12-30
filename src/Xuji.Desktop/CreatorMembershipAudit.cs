using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly TextBlock membershipAuditNote=Note("账号入集查漏将在完整同步后显示，与上传队列独立。");
    readonly DataGrid membershipAuditGrid=new(){Name="AccountMembershipAudit",AutoGenerateColumns=false,
        IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,RowHeight=30,SelectionMode=DataGridSelectionMode.Single,
        EnableRowVirtualization=true,EnableColumnVirtualization=true};
    CreatorDirectory? membershipAuditDirectory;
    NativeAutoSlot? membershipAuditGrant;
    NativeAutoSlot? MaintenanceGrant=>!closed&&slot is {Continuous:true} permit&&permit.ValidAt(DateTimeOffset.UtcNow)&&
        !CreatorProfile.Paused&&!VerificationPending&&rights.SelectedIndex==0&&follow.IsChecked==true&&
        flowOwner?.PreparingFlow==true?permit:null;
    bool membershipAuditLoading;
    bool membershipAuditOutstanding;
    DateTimeOffset nextMembershipAudit;
    readonly Dictionary<long,DateTimeOffset> membershipAuditAfter=new();
    // A write blocker may be caused by a *different* member. Keep actual
    // placement, numeric order, pending receipt and permission separate.
    sealed record MembershipAuditDisplay(DirectoryVideo Video,int Episode,long Collection,long Actual,int Position,
        string ActualTitle,string Order,string Code,string Reason,string Blocked,string Receipt,bool PlanReady,bool DuplicateEpisode){
        public string Title=>Video.Title;
        public string Bvid=>Video.Bvid;
        public string EpisodeLabel=>Episode>0?Episode.ToString():"—";
        internal string TargetTitle {get;init;}="";
        internal bool TitleCandidate {get;init;}
        internal bool CollectionMissing {get;init;}
        internal string? LockDecision {get;init;}
        static string Name(string text,long id)=>string.IsNullOrWhiteSpace(text)||text==id.ToString()?"未取得合集名":text;
        string ActualName=>Name(ActualTitle,Actual);
        string TargetName=>Name(TargetTitle,Collection);
        public string Placement=>CollectionMissing&&Actual<=0?$"原合集未见 · {TargetName}":Actual<=0?Collection>0?$"目标 · {TargetName}":"未入集":
            Collection>0&&Actual!=Collection?(ActualName==TargetName?$"{ActualName} · 同名不同合集":$"{ActualName} → {TargetName}"):
            $"{ActualName} · 第 {Position} 位";
        public string PlacementDetail=>(Actual>0?$"实际合集 · {ActualName}（{Actual}），第 {Position} 位":"未观察到入集")+
            (Collection>0?$"\n目标合集 · {TargetName}（{Collection}）":"\n无已绑定目标");
        public string State=>Code=="not_public"&&Video.State==-4?"已锁定":MembershipLabel(Code);
        public string Detail=>Blocked.Length==0||Reason==Blocked?Reason:$"{Reason}\n自动操作限制 · {Blocked}";
        internal bool PublicUnassigned=>Video.State==0&&Actual<=0;
        internal bool Matches(string word)=>Title.Contains(word,StringComparison.OrdinalIgnoreCase)||
            Bvid.Contains(word,StringComparison.OrdinalIgnoreCase)||ActualTitle.Contains(word,StringComparison.OrdinalIgnoreCase)||
            TargetTitle.Contains(word,StringComparison.OrdinalIgnoreCase)||
            Reason.Contains(word,StringComparison.OrdinalIgnoreCase)||Video.Aid.ToString()==word||
            Episode.ToString()==word||Collection.ToString()==word||Actual.ToString()==word;
    }
    sealed record MembershipAuditCache(NativeIdentity Owner,CreatorDirectory Directory,string Version,string DirectoryStatus,
        DateTimeOffset At,MembershipAuditDisplay[] Rows,int PendingOutsideDirectory,int PublicUnassigned,
        IReadOnlyDictionary<string,int> StateCounts,IReadOnlyDictionary<string,int> ReasonCounts,IncidentSeries[] Incidents);
    static Dictionary<string,int> EmptyAuditCounts()=>CreatorControlProtocol.MembershipAuditStates()
        .Where(s=>s is not ("public_unassigned" or "all")).ToDictionary(s=>s,_=>0);
    MembershipAuditCache? membershipAuditCache;
    readonly ComboBox membershipAuditFilter=new(){Name="MembershipAuditFilter",Width=119,Margin=new(0,0,7,0),
        VerticalContentAlignment=VerticalAlignment.Center,Padding=new(6,1,4,1),ToolTip="按入集状态筛选，公开未入集包含未绑定作品"};
    readonly Expander membershipAuditSection=new(){Header="账号入集查漏 · 独立于上传队列",Margin=new Thickness(0,2,0,5),
        VerticalContentAlignment=VerticalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly Button membershipAuditBack=Button("返回投稿回执");
    readonly TextBox membershipAuditQuery=new(){Name="MembershipAuditQuery",MaxLength=128,Padding=new(7,4,7,4),
        ToolTip="搜索标题、集号、实际或目标合集、AID、BVID 和原因，多个关键词用空格隔开"};
    readonly TextBlock membershipAuditDetail=CreatorVisual.Text("");
    readonly string[] membershipAuditStates=CreatorControlProtocol.MembershipAuditStates();
    static string MembershipLabel(string code)=>code switch{
        "all"=>"全部稿件","needs_add"=>"待补入合集","needs_order"=>"待核序","membership_check"=>"入集待核",
        "review"=>"需核对","public_unassigned"=>"公开未入集","ordered"=>"已归位","not_public"=>"未公开",
        "readonly_member"=>"已在集 · 只读","duplicate_episode"=>"重复集号",
        "not_target"=>"非目标作品","not_authorized"=>"未授权","excluded"=>"手动排除",_=>"目录待更新"
    };
    static bool AuditMatches(MembershipAuditDisplay row,string state)=>state switch{
        "all"=>true,"public_unassigned"=>row.Code!="unverified"&&row.PublicUnassigned,_=>row.Code==state
    };

    Expander BuildMembershipAudit(){
        membershipAuditGrid.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        membershipAuditNote.MaxHeight=22;
        membershipAuditNote.Margin=new(0,3,0,4);
        membershipAuditNote.TextTrimming=TextTrimming.CharacterEllipsis;
        membershipAuditNote.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=membershipAuditNote});
        membershipAuditFilter.ItemsSource=membershipAuditStates.Select(MembershipLabel).ToArray();
        membershipAuditFilter.SelectedIndex=0;
        membershipAuditFilter.SelectionChanged+=(_,_)=>FilterMembershipAudit();
        membershipAuditQuery.TextChanged+=(_,_)=>FilterMembershipAudit();
        membershipAuditBack.Name="MembershipAuditBack";
        membershipAuditBack.Margin=new(6,0,0,0);
        membershipAuditBack.Padding=new(11,4,11,4);
        membershipAuditBack.Click+=(_,_)=>membershipAuditSection.IsExpanded=false;
        DockPanel.SetDock(membershipAuditBack,Dock.Right);
        var toolbar=new DockPanel{Margin=new(0,3,0,0),Children={membershipAuditBack,membershipAuditFilter,
            CreatorVisual.Search(membershipAuditQuery,"标题、合集、集号或 BV…")}};
        var summary=new StackPanel{Children={IncidentControls(),toolbar,membershipAuditNote}};
        CreatorLabels.CopyDetails<MembershipAuditDisplay>(membershipAuditGrid,"复制所选稿件和合集编号",row=>
            $"{row.Title}\nav{row.Video.Aid} · {row.Bvid}\n{row.State} · {row.Detail}\n{row.PlacementDetail}");
        foreach(var (label,key,width) in new[]{("稿件",nameof(MembershipAuditDisplay.Title),260),
            ("集",nameof(MembershipAuditDisplay.EpisodeLabel),42),("实际 / 目标合集",nameof(MembershipAuditDisplay.Placement),145),
            ("状态",nameof(MembershipAuditDisplay.State),96),("原因 / 下一步",nameof(MembershipAuditDisplay.Reason),270),
            ("BVID",nameof(MembershipAuditDisplay.Bvid),135)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(MarginProperty,new Thickness(5,0,4,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(ToolTipProperty,new Binding(key switch{
                nameof(MembershipAuditDisplay.Placement)=>nameof(MembershipAuditDisplay.PlacementDetail),
                nameof(MembershipAuditDisplay.Reason)=>nameof(MembershipAuditDisplay.Detail),_=>key})));
            style.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            membershipAuditGrid.Columns.Add(new DataGridTextColumn{Header=label,Width=width,ElementStyle=style,Binding=new Binding(key),
                SortMemberPath=key==nameof(MembershipAuditDisplay.EpisodeLabel)?nameof(MembershipAuditDisplay.Episode):key});
        }
        membershipAuditDetail.Margin=new(0,4,0,1);
        membershipAuditDetail.MaxHeight=42;
        membershipAuditDetail.TextTrimming=TextTrimming.CharacterEllipsis;
        CreatorVisual.HideEmpty(membershipAuditDetail,TextBlock.TextProperty);
        membershipAuditGrid.SelectionChanged+=(_,_)=>{
            var row=membershipAuditGrid.SelectedItem as MembershipAuditDisplay;
            membershipAuditDetail.Text=row==null?"":$"{row.State} · {row.Placement} · {row.Reason}\n"+
                $"{row.Title} · av{row.Video.Aid} · {row.Bvid}";
            membershipAuditDetail.ToolTip=row==null?null:$"{row.Title}\nav{row.Video.Aid} · {row.Bvid}\n{row.PlacementDetail}\n{row.Detail}";
        };
        DockPanel.SetDock(summary,Dock.Top);DockPanel.SetDock(membershipAuditDetail,Dock.Bottom);
        membershipAuditSection.Content=new DockPanel{Children={summary,membershipAuditDetail,
            CreatorVisual.Table(membershipAuditGrid,"当前筛选暂无入集查漏记录")}};
        return membershipAuditSection;
    }
    void FilterMembershipAudit(){
        if(membershipAuditCache is not {} cache||membershipAuditFilter.SelectedIndex<0)return;
        string filter=membershipAuditStates[membershipAuditFilter.SelectedIndex];
        var words=CreatorVisual.Terms(membershipAuditQuery.Text);
        var collection=(incidentPicker.SelectedItem as IncidentSeries)?.CollectionId??0;
        var matching=cache.Rows.Where(r=>
            (collection<0?r.CollectionMissing||r.LockDecision!=null:collection==0||r.Collection==collection)&&
            AuditMatches(r,filter)&&words.All(r.Matches));
        // Keep a series together, even when some episodes are still public.
        if(collection!=0)matching=matching.OrderByDescending(r=>r.CollectionMissing).ThenBy(r=>r.Collection)
            .ThenBy(r=>r.Episode>0?r.Episode:int.MaxValue).ThenBy(r=>r.Video.Aid);
        var rows=collection==0&&filter=="all"&&words.Length==0?cache.Rows:matching.ToArray();
        if(membershipAuditGrid.ItemsSource is MembershipAuditDisplay[] previous&&previous.SequenceEqual(rows))return;
        var selected=membershipAuditGrid.SelectedItem as MembershipAuditDisplay;
        membershipAuditGrid.ItemsSource=rows;
        if(selected!=null)membershipAuditGrid.SelectedItem=rows.FirstOrDefault(r=>r.Video.Aid==selected.Video.Aid&&r.Bvid==selected.Bvid);
    }
    static Dictionary<long,bool> MembershipOrderStates(CreatorDirectory data){
        var videos=data.Videos.ToDictionary(v=>v.Aid);
        return data.Seasons.ToDictionary(g=>g.Id,g=>{
            var numbers=g.Members.Select(a=>videos.TryGetValue(a,out var v)?ExistingOrder.Episode(v.Title):0).ToArray();
            return !numbers.SequenceEqual(numbers.Order());
        });
    }
    static bool MembershipHasPending(NativeMembershipItem item)=>
        File.Exists(NativeMembershipWork.PathFor(RuntimePaths.Database,item.Uid,item.Collection));

    // Membership maintenance runs beside the transfer. Its completion must
    // never replace a live upload's state, progress, or quota message.
    void ScheduleMembershipReadback(long collection){
        membershipChangedAt=DateTimeOffset.UtcNow;
        changedCollections.Add(collection);
        var due=membershipChangedAt.AddSeconds(1);
        if(nextAfterReceipt==null||nextAfterReceipt>due)nextAfterReceipt=due;
        if(!closed&&slot is {Continuous:true}&&running==null&&!controlling)
            ScheduleDirectoryRetry(NextReadAt??due);
    }

    void RefreshMembershipViews(NativeCreator active,NativeIdentity user){
        if(closed||client!=active||active.Account!=user)return;
        membershipAuditDirectory=null;
        UpdateJournal();
        if(ReferenceEquals(active.ObservedDirectory,active.Directory))return;
        dirtyViews.UnionWith(loadedViews);
        PopulateSelectedView();
    }
    void ClearMembershipAudit(){
        membershipAuditDirectory=null;membershipAuditGrant=null;membershipAuditCache=null;membershipAuditOutstanding=false;
        ShowIncidents([]);
        membershipAuditGrid.ItemsSource=null;membershipAuditFilter.SelectedIndex=0;
        membershipAuditQuery.Clear();membershipAuditDetail.Text="";membershipAuditSection.IsExpanded=false;
        membershipAuditNote.Text="等待完整账号同步，尚未核验遗漏入集。";
    }
    // Permission and scope changes do not replace ObservedDirectory. Invalidate
    // their local projection immediately without refreshing the platform, or
    // starting a dormant workflow. An in-flight read coalesces further changes.
    internal void InvalidateMembershipAudit(){
        membershipAuditDirectory=null;
        if(closed||client?.Account==null||client.ObservedDirectory==null)return;
        UpdateMembershipAudit();
    }
    static bool AuditExpired(CreatorDirectory data){
        var age=DateTimeOffset.UtcNow-data.Captured;
        return age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40);
    }
    void UpdateMembershipAudit(){
        if(closed||client?.Account is not {} user||client.ObservedDirectory is not {} data){
            ClearMembershipAudit();return;
        }
        if(membershipAuditCache is {} prior&&!ReferenceEquals(prior.Owner,user))ClearMembershipAudit();
        if(membershipAuditLoading)return;
        var grant=MaintenanceGrant;
        if(ReferenceEquals(membershipAuditDirectory,data)&&ReferenceEquals(membershipAuditGrant,grant)&&
           (membershipAuditCache==null||(membershipAuditCache.DirectoryStatus=="stale")==AuditExpired(data)))return;
        membershipAuditLoading=true;membershipAuditDirectory=data;membershipAuditGrant=grant;
        _=LoadMembershipAudit(data,user);
    }
    static MembershipAuditCache BuildMembershipAuditCache(Store db,NativeIdentity user,CreatorDirectory data)=>
        BuildMembershipAuditFor(db,user,data,null);
    static MembershipAuditCache BuildMembershipAuditFor(Store db,NativeIdentity user,CreatorDirectory data,NativeAutoSlot? grant){
        var uid=user.Uid;
        string directoryState=DirectoryState(data);
        var plan=NativeMembershipAudit.InspectForWorkflow(db,uid,data,grant,out var restoredReceipts);
        var posts=db.NativePosts(uid).Where(p=>p.Uid==uid&&p.Aid>0).ToArray();
        var byIdentity=posts.ToLookup(p=>(p.Aid,p.Bvid,p.Title));
        var seen=plan.Select(p=>(p.Video.Aid,p.Video.Bvid,p.Video.Title)).ToHashSet();
        static bool Pending(NativePost p)=>p.Stage is "入集待核" or "等待排序" or "排序待核";
        int outside=posts.Count(p=>Pending(p)&&!seen.Contains((p.Aid,p.Bvid,p.Title)));
        var videos=plan.DistinctBy(p=>p.Video.Aid).ToDictionary(p=>p.Video.Aid);
        var actual=data.Seasons.SelectMany(g=>g.Members.Select((aid,i)=>(aid,g.Id,g.Title,Position:i+1)))
            .ToLookup(m=>m.aid);
        // Match the numeric order used in the collection inspector. A locked
        // title still has an observable position; unknown identities do not.
        int Number(long aid,long collection){
            if(!videos.TryGetValue(aid,out var p))return 0;
            var known=byIdentity[(aid,p.Video.Bvid,p.Video.Title)].Where(x=>x.Collection==collection&&x.Episode>0)
                .Select(x=>x.Episode).Distinct().Take(2).ToArray();
            if(known.Length==0)return p.Episode;
            return known.Length==1&&(p.Episode<=0||known[0]==p.Episode)?known[0]:0;
        }
        var misplaced=new HashSet<long>();
        var duplicates=new HashSet<long>();
        string Order(DirectorySeason group){
            if(directoryState!="current")return "unverified";
            var ep=group.Members.Select(a=>Number(a,group.Id)).ToArray();
            var repeated=ep.Where(e=>e>0).GroupBy(e=>e).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
            if(repeated.Count>0)
                for(int i=0;i<ep.Length;i++)if(repeated.Contains(ep[i]))duplicates.Add(group.Members[i]);
            if(ep.Any(e=>e<=0))return "unverified";
            var sorted=ep.Order().ToArray();
            for(int i=0;i<ep.Length;i++)if(ep[i]!=sorted[i])misplaced.Add(group.Members[i]);
            return repeated.Count>0?"duplicate_episodes":ep.SequenceEqual(sorted)?"ascending":"out_of_order";
        }
        var order=data.Seasons.DistinctBy(s=>s.Id).ToDictionary(s=>s.Id,Order);
        var pendingLabels=data.Seasons.Select(s=>NativeMemberTitleWork.Read(
            NativeMembershipWork.PathFor(RuntimePaths.Database,uid,s.Id)))
            .Where(w=>w!=null&&w.Item.Uid==uid).Select(w=>(w!.Item.Collection,w.Item.Video.Aid)).ToHashSet();
        var targetTitles=data.Seasons.GroupBy(s=>s.Id).Where(g=>g.Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().Title);
        var names=db.Shows().Where(s=>ArchiveCapture.Id(s.Season)).GroupBy(s=>long.Parse(s.Season))
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.First().Site);
        bool inspect=directoryState=="current"&&data.Videos.Any(v=>v.State==-4);
        var reviews=inspect?LatestReviews(db.NativeReviews(uid)):new Dictionary<long,NativeReview>();
        // When the last visible member disappears, retain an account-bound
        // notice. Never add synthetic rows or infer a deletion from absence.
        var missingWithReceipts=new HashSet<long>();
        bool absent=directoryState=="current"&&names.Keys.Any(id=>!targetTitles.ContainsKey(id));
        var evidence=inspect||absent?db.HistoricalProhibitions(uid):null;
        var historical=inspect?evidence!.ToLookup(x=>x.Aid):null;
        if(absent){
            var manual=db.ManualSeasonEdits(uid).Where(e=>e.Aid==0).Select(e=>e.Collection).ToHashSet();
            foreach(var id in posts.Select(p=>p.Collection).Concat(evidence!.Select(p=>p.Collection)))
                if(names.ContainsKey(id)&&!targetTitles.ContainsKey(id)&&!manual.Contains(id))missingWithReceipts.Add(id);
        }
        MembershipAuditDisplay Observe(NativeMembershipItem p){
            var video=p.Video;
            var placed=actual[video.Aid].FirstOrDefault();
            var receipts=byIdentity[(video.Aid,video.Bvid,video.Title)].Take(2).ToArray();
            var post=receipts.Length==1?receipts[0]:null;
            long target=p.Collection>0?p.Collection:post?.Collection??0;
            int episode=p.Episode>0?p.Episode:post?.Episode??0;
            string sorted=order.GetValueOrDefault(placed.Id,"unverified");
            bool missing=directoryState=="current"&&target>0&&names.ContainsKey(target)&&!targetTitles.ContainsKey(target);
            string? decision=null;
            if(directoryState=="current"&&video.State==-4&&target>0&&names.ContainsKey(target)){
                decision=LockCode(post,reviews.GetValueOrDefault(video.Aid));
                if(receipts.Length==0&&historical!=null)
                    foreach(var prior in historical[video.Aid]){
                        if(prior.Collection!=target||prior.Episode!=episode||prior.Proof.Observed>DateTimeOffset.UtcNow)continue;
                        if(prior.Proof.SourceCollection>0&&(prior.ShowId!=p.ShowId||prior.Subject!=p.Subject))continue;
                        long original=prior.Proof.SourceCollection>0?prior.Proof.SourceCollection:target;
                        var item=new NativeRepairItem(uid,prior.ShowId,prior.Subject,prior.Season,original,episode,video,original,"","","");
                        if(prior.Proof.Identity==HistoricalRepairEvidence.Key(item)){decision=prior.Proof.Code;break;}
                    }
            }
            MembershipAuditDisplay Row(string code,string reason)=>new(video,episode,target,placed.Id,placed.Position,
                placed.Title??"",sorted,code,reason,p.Blocked,post?.Stage??"",p.Ready,duplicates.Contains(video.Aid)){
                    TargetTitle=targetTitles.GetValueOrDefault(target,names.GetValueOrDefault(target,"")),
                    CollectionMissing=missing,LockDecision=decision,
                    TitleCandidate=pendingLabels.Contains((p.Collection,p.Video.Aid))||
                        NativeMemberTitleWork.Candidate(RuntimePaths.Database,p,data)};
            if(directoryState!="current")return Row("unverified",directoryState=="stale"?"账号目录已过期":"账号目录尚不完整");
            if(decision!=null)return Row("not_public",LockHint(decision));
            if(video.State!=0)return Row("not_public",video.State switch{
                -2=>"稿件已退回",-4=>"稿件已锁定",-50=>"稿件仅自己可见",-1 or -30=>"稿件审核中",-60=>"稿件转码中",
                -6=>"稿件处理中",_=>"平台尚未确认公开"});
            if(p.Blocked=="用户已手动移出或正在核实")return Row("excluded",p.Blocked);
            if(p.Blocked is "合集恢复尚未完成" or "原合集有待核操作" or "历史恢复记录的目标合集不唯一" or "历史恢复记录与当前归属冲突")
                return Row("review",p.Blocked);
            if(receipts.Length>1||post!=null&&(post.Collection!=target&&!restoredReceipts.Contains(video.Aid)||post.Episode!=episode))
                return Row("review","回执与目标合集或集号不一致");
            if(placed.Id>0&&target>0&&placed.Id!=target)return Row("review","稿件已在其他合集，不自动移动");
            if(post!=null&&Pending(post))return post.Stage=="入集待核"||placed.Id==0?
                Row("membership_check","等待确认合集成员"):
                Row("needs_order",post.Stage=="排序待核"?"排序已提交，等待顺序回读":"已入集，等待核序");
            if(p.Blocked=="番名或季号未知"&&target==0)return Row("not_target","未匹配本机追踪的番剧");
            if(p.Blocked=="不在当前账号上传授权名单")return Row("not_authorized",p.Blocked);
            if(p.Blocked=="目标合集存在手动操作或已手动解散")
                return Row("excluded",p.Blocked);
            // An older upload can have an observed membership without a
            // local target. Never infer a binding, grant or deletion decision
            // from a matching name, or a second copy of the same episode.
            if(placed.Id>0&&target==0&&p.Blocked=="缺少已绑定的目标合集"){
                if(duplicates.Contains(video.Aid))return Row("duplicate_episode","不同稿件同集号，未绑定，只读");
                if(sorted=="unverified")return Row("review","已在集，集号未确认，只读");
                if(misplaced.Contains(video.Aid))return Row("readonly_member","本稿顺序异常，未绑定，只读");
                return Row("readonly_member",sorted=="ascending"?"已按集号升序，未绑定，只读":"本稿位置正确，其他集号重复");
            }
            if(placed.Id>0&&placed.Id==target){
                if(duplicates.Contains(video.Aid))return Row("duplicate_episode","不同稿件同集号，保留全部稿件");
                if(sorted=="duplicate_episodes"&&!misplaced.Contains(video.Aid))
                    return Row("ordered","本稿位置正确，其他集号重复");
                if(sorted=="ascending")return Row("ordered","已入目标合集，集号升序");
                if(sorted=="out_of_order")return !misplaced.Contains(video.Aid)?Row("ordered","本稿已归位，合集其他成员待调整"):
                    Row("needs_order",p.Ready?"按集号升序调整":p.Blocked);
                return Row("review",sorted=="duplicate_episodes"?"合集内存在重复集号":"部分成员集号尚未确认");
            }
            return p.Ready?Row("needs_add","公开稿件将自动补入并核序"):Row("review",p.Blocked);
        }
        int Priority(MembershipAuditDisplay r)=>r.Code switch{
            "needs_add"=>0,"membership_check"=>1,"needs_order"=>2,"review" or "duplicate_episode"=>3,"ordered"=>4,_=>5};
        var rows=plan.Select(Observe).OrderBy(Priority).ThenBy(r=>r.Collection).ThenBy(r=>r.Episode).ThenBy(r=>r.Video.Aid).ToArray();
        // Compute totals once in the background. Reading further pages or
        // filtering a large archive must not rebuild the summary on the UI thread.
        var counts=EmptyAuditCounts();
        var reasons=new Dictionary<string,int>(StringComparer.Ordinal);
        int publicUnassigned=0;
        foreach(var row in rows){
            counts[row.Code]++;
            reasons[row.Reason]=reasons.GetValueOrDefault(row.Reason)+1;
            if(row.PublicUnassigned)publicUnassigned++;
        }
        return new(user,data,DirectoryVersion(uid,data),directoryState,DateTimeOffset.UtcNow,rows,outside,publicUnassigned,
            counts,reasons,directoryState=="current"?GroupIncidents(rows,names,missingWithReceipts):[]);
    }
    async Task LoadMembershipAudit(CreatorDirectory data,NativeIdentity user){
        var grant=membershipAuditGrant;
        bool Current()=>!closed&&ReferenceEquals(client?.Account,user)&&ReferenceEquals(client.ObservedDirectory,data)&&
            ReferenceEquals(membershipAuditDirectory,data)&&ReferenceEquals(grant,MaintenanceGrant);
        try{
            var cache=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return BuildMembershipAuditFor(db,user,data,grant);
            });
            if(!Current())return;
            cache=cache with{Incidents=WithRecoveryWatches(cache,grant)};
            membershipAuditCache=cache;
            ShowIncidents(cache.Incidents);
            var rows=cache.Rows;
            membershipAuditOutstanding=cache.PendingOutsideDirectory>0||rows.Any(r=>
                r.TitleCandidate||r.Code is "needs_add" or "membership_check"||r.Code=="needs_order"&&(r.PlanReady||r.Receipt is "等待排序" or "排序待核"));
            FilterMembershipAudit();
            int Count(string code)=>cache.StateCounts[code];
            membershipAuditNote.Text=cache.DirectoryStatus!="current"?"目录不完整或已过期，等待同步后重新核验。":
                (cache.Incidents.Length==0?"":$"原合集未见 {cache.Incidents.Count(g=>g.Missing)} · 锁定 {cache.Incidents.Sum(g=>g.Locked)} · ")+
                $"待补入 {Count("needs_add")} · 入集待核 {Count("membership_check")} · 待核序 {Count("needs_order")} · "+
                $"需核对 {Count("review")} · 重复 {Count("duplicate_episode")} · 已归位 {Count("ordered")} · 共 {rows.Length} 稿"+
                (cache.PendingOutsideDirectory>0?$" · 另有 {cache.PendingOutsideDirectory} 条回执待目录匹配":"");
        }catch(Exception ex)when(ex is IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or
            UnauthorizedAccessException or ArgumentException or InvalidDataException or FormatException or System.Text.Json.JsonException){
            if(Current()){
                membershipAuditCache=null;membershipAuditGrid.ItemsSource=null;ShowIncidents([]);
                membershipAuditNote.Text="账号入集查漏暂未完成，将在下次同步重查。";
            }
        }finally{
            membershipAuditLoading=false;
            if(!closed&&!Current()&&client?.ObservedDirectory!=null){
                membershipAuditDirectory=null;
                UpdateMembershipAudit();
            }
        }
    }

    async Task<bool> ReconcileAccountMembership(NativeCreator active,NativeIdentity user,NativeAutoSlot grant,
        CreatorDirectory data,CancellationToken ct){
        if(DateTimeOffset.UtcNow<nextMembershipAudit)return false;
        CheckTargetScope(active,user,grant,ct);
        using var db=new Store(RuntimePaths.Database);
        var now=DateTimeOffset.UtcNow;
        var orderStates=MembershipOrderStates(data);
        var jobs=NativeMembershipWork.Pending(RuntimePaths.Database,user.Uid).ToDictionary(w=>w.Item.Collection);
        var receiptPriority=NativeMembershipAudit.ReceiptPriority(db,user.Uid,data);
        var observed=active.ObservedCollections;
        var eligible=NativeMembershipAudit.PlanForWorkflow(db,user.Uid,data,grant).Where(p=>(p.Ready||p.TitleReady)&&grant.HasCollection(p.Collection)&&
            !observed.Contains(p.Collection)).ToArray();
        var titleJobs=eligible.Select(p=>p.Collection).Distinct().Where(id=>!jobs.ContainsKey(id))
            .Select(id=>(id,job:NativeMemberTitleWork.Read(NativeMembershipWork.PathFor(RuntimePaths.Database,user.Uid,id))))
            .Where(x=>x.job!=null&&x.job.Item.Uid==user.Uid&&x.job.Item.Collection==x.id).ToDictionary(x=>x.id,x=>x.job!);
        var titles=eligible.Where(p=>titleJobs.TryGetValue(p.Collection,out var job)?job.Item.Video.Aid==p.Video.Aid:
            !receiptPriority.Contains(p.Collection)&&NativeMemberTitleWork.Candidate(RuntimePaths.Database,p,data)).ToArray();
        var titleCollections=titles.Select(p=>p.Collection).ToHashSet();
        var candidates=eligible.Where(p=>p.Ready&&!titleCollections.Contains(p.Collection)&&!titleJobs.ContainsKey(p.Collection)&&
            (!receiptPriority.Contains(p.Collection)||jobs.ContainsKey(p.Collection))&&
            (!jobs.TryGetValue(p.Collection,out var job)||job.Item.Video.Aid==p.Video.Aid)&&
            (!p.Member||orderStates.GetValueOrDefault(p.Collection)||MembershipHasPending(p)))
            .ToArray();
        membershipAuditOutstanding=candidates.Length>0||titles.Length>0;
        var pending=candidates.Concat(titles).Where(p=>membershipAuditAfter.GetValueOrDefault(p.Video.Aid)<=now)
            .OrderByDescending(MembershipHasPending).ThenBy(p=>p.Member).ThenBy(p=>membershipAuditAfter.GetValueOrDefault(p.Video.Aid))
            .ThenBy(p=>p.Video.Aid).FirstOrDefault();
        nextMembershipAudit=now.AddSeconds(30);
        if(pending==null)return false;
        membershipAuditAfter[pending.Video.Aid]=now.AddSeconds(30);
        bool titleEdit=titleCollections.Contains(pending.Collection);
        try{
            Task VerifyWorkspace()=>Dispatcher.InvokeAsync(()=>CheckTargetScope(active,user,grant,ct)).Task;
            var message=await TrackMembershipWrite(titleEdit?"核实合集单集展示名":"合集入集与核序",()=>
                Task.Run(()=>titleEdit?active.ReconcileMemberTitle(RuntimePaths.Database,pending,grant,VerifyWorkspace,ct):
                    active.ReconcileMembership(RuntimePaths.Database,pending,grant,ct),ct));
            CheckTargetScope(active,user,grant,ct);
            var target=data.Seasons.FirstOrDefault(s=>s.Id==pending.Collection)?.Title;
            membershipAuditNote.Text=$"{pending.Video.Title} · {(string.IsNullOrWhiteSpace(target)?"目标合集":"《"+target+"》")} · {message}";
            ScheduleMembershipReadback(pending.Collection);
            RefreshMembershipViews(active,user);
            return true;
        }catch(Exception ex)when(titleEdit&&!ct.IsCancellationRequested&&
            (NativeCreator.RequiresPause(ex)||NativeCreator.NeedsLogin(ex))){
            if(closed||client!=active||active.Account!=user||slot!=grant)return false;
            if(NativeCreator.DailyQuotaReached(ex)||NativeCreator.SubmissionFrequencyRestricted(ex)){
                RememberPostingLimit(db,user.Uid,ex);
                membershipAuditAfter[pending.Video.Aid]=DateTimeOffset.UtcNow.AddMinutes(10);
            }else if(!WaitForPlatform(ex)){
                if(NativeCreator.RequiresPause(ex))try{profile.Pause();}catch(IOException){}
                StopAutomaticRun("账号登录已失效或平台要求验证，停止修改合集展示名及继续提交。");
            }
            db.RecordCreatorIssue(new CreatorFlowIssue("合集单集展示名核对",pending.Subject,pending.Episode),ex,true);
            return false;
        }catch(Exception ex)when(!ct.IsCancellationRequested&&NativeCreator.RetryMembershipItem(ex)){
            db.RecordCreatorIssue(new CreatorFlowIssue($"{(titleEdit?"合集单集展示名":"账号入集查漏")} · 合集 {pending.Collection} · AID {pending.Video.Aid}",pending.Subject,pending.Episode),ex,true);
            membershipAuditAfter[pending.Video.Aid]=DateTimeOffset.UtcNow.AddSeconds(titleEdit&&MembershipHasPending(pending)?300:60);
            membershipAuditNote.Text=ex is ArchiveRefreshRequiredException {Explanation.Length:>0} mismatch?
                $"{pending.Video.Title} · {mismatch.Explanation}，60 秒后重查。":titleEdit&&MembershipHasPending(pending)?
                $"{pending.Video.Title} · 展示名写入待核，只回读，不重复修改。":
                $"{pending.Video.Title} · 单稿资料暂缺或接口待复核，60 秒后重查；其他任务继续。";
            if(ex is ArchiveRefreshRequiredException&&!MembershipHasPending(pending))ScheduleMembershipReadback(pending.Collection);
            return MembershipHasPending(pending);
        }finally{
            // The remote write can succeed just before cancellation or a lost reply.
            if(!closed&&client==active&&active.Account==user&&slot==grant&&MembershipHasPending(pending)&&
               !changedCollections.Contains(pending.Collection))ScheduleMembershipReadback(pending.Collection);
        }
    }
}
