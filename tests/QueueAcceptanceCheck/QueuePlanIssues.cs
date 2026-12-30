using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;
using Workflow=Xuji.Core.CreatorQueueWorkflowStates;

static partial class Program {
    static async Task PlanIssues(){
        var previous=RuntimePaths.TestDirectory;
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(previous!,"plan-issues")).FullName;
        try{
            const long uid=882733;
            const string collection="847211",show="匿名排片夹具",secret=@"E:\私人目录\sid=NO_EXPORT";
            using var db=new Store(RuntimePaths.Database);
            NativePlannedEpisode Row(int n,string state,string stage,string? reason=null,bool review=false)=>
                new(collection,"local-private-name",1725,1,show,n,"标题"+secret,state,stage,reason??secret,review);
            var rows=new[]{
                Row(1,Workflow.WaitingDownload,"待下载","字幕与线路"),
                Row(2,Workflow.MetadataWait,"等待播出","待下载 权利限制 审阅"),
                Row(3,Workflow.Membership,"已公开待入集"),
                Row(4,Workflow.AwaitingReceipt,"审核中"),
                Row(5,Workflow.Blocked,"权利限制",review:true),
                Row(6,Workflow.WaitingDownload,"下载待复查"),
                Row(7,Workflow.Blocked,"停投·涉色情",review:true),
                Row(8,Workflow.Completed,"已公开入集"),
                Row(9,Workflow.Ready,AutoQueuePanel.PriorityWaitStage),
                Row(10,Workflow.WaitingRender,"待出片"),
                Row(11,Workflow.Blocked,"目录未见",review:true),
                Row(12,Workflow.MetadataWait,"集数待核","待下载 受限 待审阅"),
                Row(13,Workflow.Downloading,"下载中"),
                Row(14,Workflow.Parked,"暂停"),
                Row(15,Workflow.AwaitingReceipt,"提交待核"),
                Row(16,Workflow.Blocked,"平台限制"),
                Row(17,Workflow.Blocked,"修改审核中",review:true),
                Row(18,Workflow.Blocked,"原稿暂缓",review:true),
                Row(19,Workflow.Blocked,CreatorWorkspace.MissingRightsHold,review:true),
                Row(20,Workflow.Blocked,CreatorWorkspace.DeletedRightsHold,review:true),
                Row(21,Workflow.Blocked,CreatorWorkspace.MissingPublicationHold,review:true),
                Row(22,Workflow.Blocked,CreatorWorkspace.DeletedPublicationHold,review:true),
                Row(23,Workflow.Blocked,CreatorWorkspace.MissingEpisodeHold,review:true),
                Row(24,Workflow.Blocked,CreatorWorkspace.DeletedEpisodeHold,review:true)
            };
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[],[new(847211,show,0,0,[],true)],1);
            var panel=new AutoQueuePanel();
            Set(panel,"uid",uid);Set(panel,"directory",directory);
            var index=new CreatorQueueIndex([]);
            var plan=new NativeQueuePlan(new(DateTimeOffset.UtcNow,index,new([],[])),[],0,0,0,[]){Schedule=rows};
            typeof(AutoQueuePanel).GetProperty(nameof(AutoQueuePanel.NativePlan),Flags)!.SetValue(panel,plan);
            var pick=new CreatorPick(null,"",0,new());
            Invoke(panel,"ShowFullPlan",index,pick);Invoke(panel,"ShowManualQueue",pick);
            panel.PublishWorkflowSnapshot();
            panel.OpenOrdering();
            Button Button(string field)=>Read<Button>(panel,field);
            void Click(string field){
                var button=Button(field);
                if(!button.IsEnabled||button.Visibility!=Visibility.Visible)throw new InvalidOperationException(field+" 不可点");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
            }
            Click("planTab");
            var main=Read<DataGrid>(panel,"planRows");
            var mode=Read<ComboBox>(panel,"planScope");
            var search=Read<TextBox>(panel,"findPlan");
            var toggle=Read<CheckBox>(panel,"onlyIssues");
            void Toggle(){
                toggle.IsChecked=toggle.IsChecked!=true;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,toggle));
            }
            int[] Episodes()=>main.Items.Cast<object>().Select(x=>Cell<int>(x,"Episode")).Order().ToArray();
            Check(main.Items.Count==rows.Length&&Button("planCheck").Visibility==Visibility.Collapsed&&
                mode.Items[7].ToString()=="已完成","默认显示原完整计划，保留既有筛选位置");
            mode.SelectedIndex=7;Toggle();
            Check(Episodes().SequenceEqual([1,3,5,6,7,11,15,16,18,19,20,21,22,23,24])&&toggle.IsChecked==true,
                "只看问题排除未播、未知、审核、正常出片、已移出、优先等待与完成项");
            Toggle();
            Check(mode.SelectedIndex==7&&Episodes().SequenceEqual([8]),"退出问题视图恢复原筛选");
            Toggle();
            main.SelectedItem=main.Items.Cast<object>().Single(x=>Cell<int>(x,"Episode")==5);
            search.Text="字幕与线路";
            Check(Episodes().SequenceEqual([1])&&main.SelectedItem==null&&!Button("prioritySeries").IsEnabled,
                "问题与原因搜索联动，隐藏选中任务后不残留优先操作");
            search.Clear();mode.SelectedItem="缺原片";
            Check(Episodes().SequenceEqual([1]),"缺片仅按明确计划证据归类，不用提示、标题或无播期占位猜测");
            main.SelectedIndex=0;
            Check(Read<TextBlock>(panel,"rowInfo").Text.Contains("查看选源"),"选中问题行可见下一步入口，不改变原有选择操作");
            mode.SelectedItem="待审阅";
            Check(main.Items.Count==0&&Button("planCheck").Visibility==Visibility.Collapsed,
                "停投原因不等于已有可审阅副本，空组隐藏清单操作");
            mode.SelectedItem="入集核序";Check(Episodes().SequenceEqual([3]),"补入集与核序独立于普通审核");
            mode.SelectedItem="临时延后";Check(Episodes().SequenceEqual([6,18]),"来源重试、原稿暂缓与权利限制分开");
            mode.SelectedItem="受限保护";Check(Episodes().SequenceEqual([5,16,19,20,21,22]),"目录变化和确认删除均保留原权利与投稿限制分组");
            mode.SelectedItem="停投复核";Check(Episodes().SequenceEqual([7,23,24]),"单集停投在原稿消失和确认删除后保持可查");
            mode.SelectedItem="回执待核";Check(Episodes().SequenceEqual([11,15]),"目录未见及提交待核均不作为缺原片");
            mode.SelectedItem="只看问题";search.Text="临时延后";
            Check(Episodes().SequenceEqual([6,18]),"问题类别可直接搜索");
            search.Clear();Click("planCheck");
            var report=Read<TextBox>(panel,"reportText");
            Check(report.Text.Contains("当前筛选 15 项")&&report.Text.Contains("无法核对回执")&&
                !new[]{show,collection,uid.ToString(),"NO_EXPORT","私人目录","sid=","标题","local-private-name","涉色情"}
                    .Any(x=>report.Text.Contains(x,StringComparison.Ordinal)),
                "匿名清单限本次筛选，不带片名、账号、路径、原始原因或凭据");
            var card=(Border)Read<Popup>(panel,"planReport").Child;
            card.Width=288;card.Measure(new Size(288,double.PositiveInfinity));
            card.Arrange(new Rect(0,0,288,card.DesiredSize.Height));
            Check(report.ActualWidth>=240&&Button("copyPlanReport").ActualWidth>=75,"小窗口可阅读匿名清单，复制按钮可达");
            search.Text="字幕与线路";
            Check(report.Text==""&&!Button("copyPlanReport").IsEnabled,"筛选变化立即释放旧清单，不写入剪贴板");
            Click("planCheck");Check(report.Text.Contains("当前筛选 1 项")&&report.Text.Contains("查看选源"),
                "重新核对只包含当前命中项及下一步入口");
            Click("orderTab");
            Check(report.Text==""&&!Button("copyPlanReport").IsEnabled,"离开完整计划时清除弹层内容");
            Check(db.NativePosts(uid).Length==0&&db.ManualUploadQueue(uid).Count()==0&&!db.UploadPriorities(uid).Any&&
                panel.WorkflowSnapshot.ExecutableCount==0,"筛选与核对不创建回执、改顺序、放行或授权投稿");
            panel.EndSession();
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            IssueProofChecks(uid);
        }finally{RuntimePaths.TestDirectory=previous;}
    }

    static void IssueProofChecks(long uid){
        var now=DateTimeOffset.UtcNow;
        var post=new NativePost(uid,791,2,"仅夹具稿件",new string('a',64),21,"BV0000000021","入集待核",now.AddMinutes(-1));
        var video=new DirectoryVideo(post.Aid,post.Bvid,post.Title,0,"私密说明");
        var data=new CreatorDirectory(now,[video],[new(791,"夹具",0,1,[21],true)],1);
        var view=new NativeReceiptIndex(data).View(post);
        PlanIssueEvidence? Proof(CreatorDirectory d,params NativeReceiptView[] views)=>
            PlanIssueEvidence.Read(uid,d,[post],views,[post],true);
        string Compare(PlanIssueEvidence proof)=>proof.Compare("791",2,post.Title);
        var current=Proof(data,view)!;
        Check(Compare(current).Contains("顺序另核")&&current.PreviewReady("791",2,post.Title)&&
            !current.PreviewReady("791",3,post.Title)&&!current.PreviewReady("792",2,post.Title),
            "精确匹配本机回执、合集、集号和副本，列入目录不代替核序");
        Check(Proof(data with{Captured=now.AddHours(-1)},view)==null&&
            Proof(data with{Videos=[video,video]},view)==null,"完整性不足或过期目录无法核对");
        Check(Compare(Proof(data,view with{LocalReceipt=null})!).Contains("无匹配")&&
            Compare(Proof(data,view with{LocalReceipt=post with{Uid=uid+1}})!).Contains("无匹配")&&
            Compare(Proof(data,view,view)!).Contains("不唯一"),"试投、跨账号及多回执不推定为原稿");
        Check(Compare(Proof(data,view with{LocalReceipt=post with{Sha256=new string('b',64)}})!).Contains("已变化")&&
            Compare(Proof(data with{Videos=[video with{Title="不同标题"}]},view)!).Contains("身份待核"),
            "同集改稿或目录身份冲突不采纳旧结论");
        var absent=data with{Videos=[],Seasons=[new(791,"夹具",0,0,[],true)]};
        Check(Compare(Proof(absent,view)!).Contains("目录未见，保留回执"),"目录少一稿不推断删除或补投");
        Check(AutoQueuePanel.PreviewStage(CreatorWorkspace.MissingEpisodeHold)&&
            AutoQueuePanel.PreviewStage(CreatorWorkspace.DeletedEpisodeHold)&&
            !AutoQueuePanel.PreviewStage(CreatorWorkspace.MissingRightsHold)&&
            Proof(absent,view)!.PreviewReady("791",2,post.Title)&&
            !Proof(absent,view with{LocalReceipt=null})!.PreviewReady("791",2,post.Title),
            "单集停投的原稿消失后，已核实的审阅副本仍可查，缺少同稿回执则不显示");
        var pending=post with{Aid=0,Bvid="",Stage="提交待核"};
        var pendingView=new NativeReceiptIndex(data).View(pending);
        Check(Compare(PlanIssueEvidence.Read(uid,data,[pending],[pendingView],[],true)!).Contains("受理未确认"),
            "无受理编号不冒充回执核对成功");
        var interrupted=pending with{Stage="未提交，待复核"};
        var delayed=new NativeReceiptIndex(data).View(interrupted) with{PreuploadReviewAt=now.AddMinutes(5)};
        Check(PlanIssueEvidence.Read(uid,data,[interrupted],[delayed],[],false)!.Deferred("791",2,post.Title)&&
            !PlanIssueEvidence.Read(uid,data,[interrupted],[delayed with{PreuploadReviewAt=now.AddMinutes(-1)}],[],false)!
                .Deferred("791",2,post.Title)&&
            !PlanIssueEvidence.Read(uid,data,[pending],[pendingView with{PreuploadReviewAt=now.AddMinutes(5)}],[],false)!
                .Deferred("791",2,post.Title),"仅准确的提交前拒绝且复查时间未到才归入临时延后，提交待核始终受保护");
        Check(Compare(Proof(data with{Captured=now.AddMinutes(-2)},view)!).Contains("待同步"),
            "目录早于本机回执时不声称已核实当前归属");
    }
}
