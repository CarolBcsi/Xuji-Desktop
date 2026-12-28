using System.Net;
using System.Reflection;
using Xuji.Core;

internal static class Traffic {
    internal static async Task Run(Store db,NativeRepairItem target,CreatorDirectory directory,string ff,string quick,
        CancellationToken ct,Action<bool,string> check,bool neutral=false){
        var category=new NativeCategory(27,"动画","综合动画");
        using var fixture=new ArchiveFixture(target.Original){Duration=5,Status="开放浏览"};
        using var creator=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
        typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(99,"测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(creator,directory);
        typeof(NativeCreator).GetProperty("Categories")!.SetValue(creator,new[]{category});
        var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(creator)!;
        jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
        var (post,review)=target.InspectionKeys();
        NativeQueuePlan Queue()=>NativeLibraryQueue.Build(db,directory,99,ct);
        async Task<NativeCreator.EditInspection> Read()=>await creator.InspectOriginalAsync(post,review,ct);
        bool Save(NativeCreator.EditInspection result)=>db.SaveHistoricalInspection(target,directory,result);
        foreach(var (value,code) in new (object?,string)[]{(3,"copyright_type_3"),("3","copyright_type_3"),
            (null,"copyright_missing"),(7,"copyright_unsupported"),(" 1","copyright_invalid"),
            (4294967297L,"copyright_invalid")}){
            fixture.Copyright=value;
            var unsupported=await Read();
            check(unsupported is {HasCopyright:false,ConfirmedEditCategory:null,ConfirmedTrafficSeconds:null,RepostCategory:null}&&
                unsupported.ReasonCode==code&&Save(unsupported)&&db.HistoricalEvidence(target)?.Code==code&&
                db.HistoricalRepairTargets(99,directory).Length==0&&Queue() is
                    {HistoricalEdits.Length:0,HistoricalReposts.Length:0,Pending.Length:0},
                $"未确证的历史投稿类型 {code} 不推断自制、不出片、不另投");
        }
        fixture.Copyright="1";
        fixture.EditFlag=0;
        check(Save(await Read())&&db.HistoricalRepairTargets(99,directory).Length==0&&Queue() is
            {HistoricalEdits.Length:0,HistoricalReposts.Length:0,Pending.Length:0},"禁编期间不另投、不排第一档");
        check(db.HistoricalEvidence(target)?.Code=="inspect_edit_disabled"&&db.HistoricalInspectionTargets(99,directory).Contains(target),
            "历史流量限权仍可定点复查，不落入提交队列");
        fixture.EditFlag=1;
        fixture.Duration=0;
        check(Save(await Read())&&db.HistoricalEvidence(target)?.Code=="duration_missing"&&Queue().Pending.Length==0,
            "视频时长缺失时能指出具体原因且不开始出片");
        fixture.Duration=5;
        fixture.Status="稿件流量受影响 · 版权限制";
        check(Save(await Read())&&db.HistoricalEvidence(target)?.Prohibited==true&&Queue().Pending.Length==0,
            "详情版权拒绝不会被外层流量提示覆盖");
        fixture.Status="开放浏览";
        if(neutral){
            fixture.Neutral=true;
            fixture.ExpectedTitle=target.Original.Title.Replace("【简中字幕】","【繁中字幕】",StringComparison.Ordinal);
            fixture.Copyright=3;
            fixture.Source="https://source.invalid/not-in-logs";
            fixture.Statement=new{id=-1,content="原始显示值"};
            fixture.ReplaceCheck=new{can_replace=false,can_add_video=true,can_del_video=true};
            async Task Denied(string reason){
                var r=await Read();
                check(Save(r)&&r.ConfirmedEditCategory==null&&r.RepostCategory==null&&
                    db.HistoricalRepairTargets(99,directory).Length==0&&Queue() is
                        {Pending.Length:0,HistoricalEdits.Length:0,HistoricalReposts.Length:0}&&fixture.Transfers==0,
                    "投稿类型 3 不变更、不另投 · "+reason);
            }
            await Denied("允许加 P 但不允许换源");
            fixture.ReplaceCheck=new{can_replace="1"};
            await Denied("不明确的换源标记");
            fixture.ReplaceCheck=new{can_replace=true,can_add_video=false,can_del_video=false};
            fixture.Attrs=new{is_premiere=true,is_played=false};
            await Denied("未结束的首映");
            fixture.Attrs=null;
            fixture.Political=true;
            await Denied("尚未允许编辑的特殊内容");
            fixture.Political=false;
            fixture.ReplyState=1;
            await Denied("非普通评论设置");
            fixture.ReplyState=0;
            fixture.Coauthored=true;
            await Denied("联合投稿不能丢弃成员");
            fixture.Coauthored=false;
            fixture.Statement=new{id=-2};
            await Denied("转载声明与类型 3 冲突");
            fixture.Statement=null;
            await Denied("缺少本稿创作声明");
            fixture.Statement=new{id=-1,content="显示文案"};
        }
        var inspection=await Read();
        check(inspection is {ConfirmedTrafficSeconds:5,ConfirmedEditCategory:27,Cid:11}&&
            (neutral?inspection is {Rights.Copyright:3,OriginalCopyright:not true,RepostCategory:null}:
                inspection is {Rights:{Copyright:1,CopyrightKind:"string"}})&&Save(inspection)&&
            !db.ReadVerifiedPublished("test",1,1),"同稿原 CID、分区及时长核实后允许补查缺少的本地原片");
        var q=Queue();
        check(q is {Pending:[{Traffic.BeforeCid:11}],HistoricalEdits.Length:0,HistoricalReposts.Length:0}&&
            q.Snapshot.Queue.Items.Length==0,"只排历史限流第一档，不排普通短版或另投");
        var task=q.Pending[0];
        string longTail=Path.Combine(Path.GetDirectoryName(quick)!,"审核.mp4");
        await MediaEngine.Run(ff,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=orange:size=1920x1080:rate=24",
            "-f","lavfi","-i","sine=frequency=280:sample_rate=48000","-t","69",..NvencPipeline.Encode(26),"-c:a","aac","-ac","2",longTail],ct);
        var tails=AutoTailSettings.Read();
        await AutoTailSettings.SaveAsync(tails,tails with{Quick=[quick],First=[longTail]},ct);
        var media=await LocalEpisodeRender.PrepareAsync(task,ff,"",null,ct,ct.ThrowIfCancellationRequested);
        check(media.TailHash==MediaEngine.Hash(longTail)&&media.TailHash!=MediaEngine.Hash(quick)&&media.Media.Duration>65,
            "实际 NVENC 第一档出片，使用自定义第一档素材");
        check(LocalEpisodeRender.Read(task,out _)?.OutputHash==media.OutputHash&&
            LocalEpisodeRender.Read(task.Raw.Path,task.Output)==null,"独立凭据不被普通短版认领");
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
        q=Queue();
        var item=q.HistoricalEdits.Single();
        var members=(Dictionary<long,NativeMembers>)typeof(NativeCreator)
            .GetField("members",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(creator)!;
        members[target.Collection]=new NativeMembers(target.Collection,"测试",1,[target.Original.Aid],73);
        check(creator.SubmissionBlock(item,category,media.OutputHash,true,"")!=null&&
            creator.WorkflowSubmissionBlock(grant,item,category,media.OutputHash,out _)==null,
            "历史限流的第一档仅进入全流程原稿编辑，普通投稿仍被拦截");
        check(creator.WorkflowSubmissionBlock(grant,item,category,new string('0',64),out bool badFile)!=null&&badFile&&
            creator.WorkflowSubmissionBlock(grant,item with{Episode=2},category,media.OutputHash,out bool badEpisode)!=null&&badEpisode&&
            creator.WorkflowSubmissionBlock(grant,item,null,media.OutputHash,out bool categoryOnly)!=null&&!categoryOnly,
            "成片与集号异常只暂缓本集，授权分区失效仍禁止提交");
        if(neutral)check(item.Title==fixture.ExpectedTitle&&item.Title!=target.Original.Title&&
            item.Historical!.Local.Caption=="繁中"&&item.Revision!.Title==target.Original.Title,
            "繁中补档显示实际字幕，原稿检查仍使用未经更改的标题");
        check(grant.Includes(item)&&item.Revision is {Restricted:true,Action:NativeReview.First,Edit.BeforeCid:11}&&
            q.Pending.Length==0&&q.HistoricalReposts.Length==0&&q.Snapshot.Queue.Items.Length==0,
            "仅在原稿编辑队列可执行，原 CID 绑定正确");
        check(db.ReadEditJournal(99,17,73,directory,_=>new(null,false,true,false,false,4),DateTimeOffset.UtcNow).Rows is
            [{ManualOrigin:true,State:"queued",Revision:"first_extension",Executable:true,EditSequence:4}],
            "MCP 所读历史流量状态与可执行队列一致");
        fixture.BeforeEdit=()=>db.PendingHistoricalEdits(99) is [{Receipt.Cid:22,Receipt.BeforeCid:11,TrafficEdit.BeforeCid:11}];
        Task<NativeEditOutcome> Run()=>db.RunHistoricalEditAsync(creator,grant,item,ct.ThrowIfCancellationRequested,new Progress<NativeProgress>(),ct);
        fixture.Duration=12;
        check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Transfers==0&&fixture.Edits==0&&fixture.Adds==0,
            "编辑前原稿时长变化，禁止上传或另投");
        fixture.Duration=5;
        if(neutral){
            check(Save(await Read()),"确认类型 3 的声明与来源");
            item=Queue().HistoricalEdits.Single();
            var originalSource=fixture.Source;
            fixture.Source="https://source.invalid/change";
            check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Transfers==0&&fixture.Edits==0&&fixture.Adds==0,
                "入列后来源变化，传输前撤销");
            fixture.Source=originalSource;
            check(Save(await Read()),"恢复原稿原始来源");
            item=Queue().HistoricalEdits.Single();
            fixture.Transferred=()=>fixture.Statement=new{id=1};
            check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Transfers==1&&fixture.Edits==0&&fixture.Adds==0,
                "传输期间创作声明变化不提交编辑");
            fixture.Statement=new{id=-1};
            fixture.Transferred=null;
        }
        check(Save(await Read()),"重新读取原稿编辑权限");
        // Exercise an actual expiry between transfer and commit without changing
        // the OS clock or touching any production account or entitlement.
        bool cross=Environment.GetEnvironmentVariable("XUJI_HISTORY_CROSS_EXPIRY")=="1";
        var remaining=cross?TimeSpan.FromSeconds(12):TimeSpan.FromMinutes(5);
        using(var connection=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+RuntimePaths.Database)){
            connection.Open();
            foreach(var table in neutral?new[]{"native_repair_evidence","native_traffic_probe","native_web_origins"}:
                    new[]{"native_repair_evidence","native_traffic_probe"}){
                using var cmd=connection.CreateCommand();
                cmd.CommandText=$"UPDATE {table} SET observed=observed-$age WHERE uid=99 AND aid=17";
                cmd.Parameters.AddWithValue("$age",(TimeSpan.FromMinutes(30)-remaining).Ticks);
                if(cmd.ExecuteNonQuery()!=1)throw new InvalidDataException(table);
            }
        }
        item=Queue().HistoricalEdits.Single();
        var priorEvidence=item.Historical!.Inspection;
        check(priorEvidence.Due(DateTimeOffset.UtcNow.AddMinutes(6))&&!priorEvidence.Due(DateTimeOffset.UtcNow)&&
            !priorEvidence.SameDecision(priorEvidence with{Cid=999},DateTimeOffset.UtcNow),"进入传输时原凭据仍有效，旧凭据不能接受其他 CID");
        bool crossed=false;
        if(cross)fixture.BeforeMergeReply=async cancel=>{
            var wait=priorEvidence.Observed.AddMinutes(30).AddMilliseconds(100)-DateTimeOffset.UtcNow;
            if(wait>TimeSpan.Zero)await Task.Delay(wait,cancel);
            crossed=priorEvidence.Due(DateTimeOffset.UtcNow);
        };
        check(await Run()==NativeEditOutcome.Submitted&&fixture.Transfers==(neutral?2:1)&&fixture.Edits==1&&fixture.Adds==0&&
            Queue().HistoricalEdits.Length==0&&db.NativePosts(99).Length==0,"编辑端点只提交一次，成功响应不代替独立回读");
        check(db.HistoricalEvidence(target) is {} refreshed&&priorEvidence.SameDecision(refreshed,DateTimeOffset.UtcNow)&&
            refreshed.Observed>priorEvidence.Observed&&!refreshed.Due(DateTimeOffset.UtcNow.AddMinutes(6)),
            "传输后复用原稿详情续核原 CID 与权限，缓存计时不再导致重新传输");
        if(cross)check(crossed&&db.PendingHistoricalEdits(99).Single().Receipt.Sent>priorEvidence.Observed.AddMinutes(30),
            "存储合并时已满 30 分钟，重新核对同一原稿后只发一次编辑，无重传");
        using var reopened=new Store(RuntimePaths.Database);
        var pending=reopened.PendingHistoricalEdits(99).Single();
        fixture.Cid=22;
        var detail=await creator.ReadOwnArchiveAsync(pending.Post,ct);
        check(!reopened.MatchHistoricalEdit(pending,detail),"同 CID 但新时长未生效不能建立回执");
        fixture.Duration=HistoricalTrafficProof.Seconds(media);
        detail=await creator.ReadOwnArchiveAsync(pending.Post,ct);
        if(neutral){
            check(pending.Post.Title==fixture.ExpectedTitle&&pending.Target.Original.Title==target.Original.Title&&
                !reopened.MatchHistoricalEdit(pending,detail with{Title=target.Original.Title}),
                "重启后仅接纳已批准字幕标识的精确标题，保留原始标题");
            var originalSource=fixture.Source;
            fixture.Source=null;
            var modified=await creator.ReadOwnArchiveAsync(pending.Post,ct);
            fixture.Source=originalSource;
            check(!reopened.MatchHistoricalEdit(pending,modified)&&!reopened.MatchHistoricalEdit(pending,detail with{Copyright=1}),
                "新 CID 已生效但原声明、来源或投稿类型变化时不接管");
        }
        check(reopened.MatchHistoricalEdit(pending,detail)&&!reopened.MatchHistoricalEdit(pending,detail),
            "独立观测同稿新 CID 及第一档时长后只建立一次回执");
        var row=reopened.NativeReviews(99).Single();
        var current=reopened.NativePosts(99).Single();
        var proofs=reopened.ConfirmedTrafficParts(99,[current],new Dictionary<long,NativeReview>{{17,row}});
        check(row is {Edit.Phase:NativeTrafficEdit.Waiting,PendingEdit:null}&&proofs[17] is {Cid:22}&&
            current.Sha256==media.OutputHash&&Queue().HistoricalEdits.Length==0,
            "重启后首个本地真实成片和 CID 可供流量复查，保留 30 分钟观察间隔");
        if(neutral){
            var linked=row with{Action=NativeReview.Second,Digest=new string('A',64),
                Edit=row.Edit! with{Phase=NativeTrafficEdit.Alternate,Checked=DateTimeOffset.UtcNow}};
            check(current.Title==fixture.ExpectedTitle&&row.Title==current.Title&&row.WebOrigin!=null&&
                proofs[17].WebOrigin==row.WebOrigin&&!linked.CanSubmitLinked,
                "仅原稿编辑的类型 3 不授权另投，确认凭据保留修改后的字幕与声明");
        }
        var reject=directory with{Captured=DateTimeOffset.UtcNow,
            Videos=[target.Original with{State=-2,Reason="退回仅自见",Title=current.Title}]};
        if(neutral){
            // Simulate a completed post-edit observation. Reuse the real
            // confirmed CID evidence and do not advance the fixture's clock.
            var limited=(NativeReview)typeof(Store).GetMethod("ApplyEdit",BindingFlags.NonPublic|BindingFlags.Instance)!
                .Invoke(reopened,[row,row.Edit! with{Phase=NativeTrafficEdit.Alternate,Checked=DateTimeOffset.UtcNow}])!;
            check(limited.Edit?.Phase==NativeTrafficEdit.OriginalOnly&&!limited.CanSubmitLinked&&!limited.CanEdit,
                "原声明未选择，限流复查不转关联新稿");
            check(limited.Observe(0,"稿件流量受影响").Edit?.Phase==NativeTrafficEdit.OriginalOnly&&
                limited.Observe(-4,"已锁定 · 色情").Action==NativeReview.SexualHold,
                "继续限流不重复提交，明确色情停投");
            check(!limited.Observe(-4,"已锁定 · 版权投诉").CanSubmitRevision&&
                !limited.Observe(-2,"审核中").CanSubmitRevision,
                "版权限制或处理状态不激活修订");
            reopened.ObserveReviews(99,reject);
            row=reopened.NativeReviews(99).Single();
            check(row.Edit is {Phase:NativeTrafficEdit.Waiting,Checked:null}&&!row.CanEdit&&
                reopened.ConfirmedTrafficParts(99,[current],new Dictionary<long,NativeReview>{{17,row}}).GetValueOrDefault(17)?.Cid==22,
                "仅编辑原稿后又退回，先恢复只读核实，沿用原有独立 CID 证据");
            var read=detail with{State=-2,Status="退回仅自见",Pending=true,Auditing=false};
            check(reopened.CheckTrafficEdit(row,reject,read with{Cid=19})==row&&
                reopened.CheckTrafficEdit(row,reject,read with{Copyright=1})==row,
                "同稿退回时旧 CID 或声明不一致不激活修订");
        }
        var retry=reopened.CheckTrafficEdit(row,reject,detail with{State=-2,Status="退回仅自见",Pending=true,Auditing=false});
        check(retry is {Action:NativeReview.Repair,Edit:null}&&reopened.FindReviewMedia(retry,ct) is {} source&&
            source.Source==task.Raw.Path&&source.OutputDigest==media.OutputHash&&await reopened.VerifyReviewMedia(source,ff,ct),
            "限流修订退回可按历史公开证据找到真实原片继续修订");
    }
}
