using System.Net;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static class Reposts {
    internal static async Task Run(Store db,NativeRepairItem plan,CreatorDirectory directory,string ff,string tail,
        string scenario,CancellationToken ct,Action<bool,string> check){
        var old=plan.Original;
        using var fixture=new ArchiveFixture(old);
        using var creator=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
        typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(99,"测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(creator,directory);
        var category=new NativeCategory(27,"动画","综合动画");
        typeof(NativeCreator).GetProperty("Categories")!.SetValue(creator,new[]{category});
        var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(creator)!;
        jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
        var members=(Dictionary<long,NativeMembers>)typeof(NativeCreator).GetField("members",
            BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(creator)!;
        members[73]=new(73,directory.Seasons.Single().Title,1,[17],74);
        var keys=plan.InspectionKeys();
        NativeQueuePlan Queue()=>NativeLibraryQueue.Build(db,directory,99,ct);
        foreach(var (status,reason) in new[]{(-2,"已退回"),(-2,"已退回 · 素材缺失"),(-2,"已退回 · 音量不符 · 版权投诉"),
            (-2,"已退回 · 音量不符 · 不得重投"),(-4,"已锁定"),(-4,"已锁定 · 音量不符"),
            (-4,"已锁定 · 不允许重新投稿"),(-4,"已锁定 · 稿件中发现问题 · 允许重新投稿")}){
            check(!NativeRepairPlan.HistoricalRepostReason(old with{State=status,Reason=reason}),"另投条件排除 "+reason);
        }
        var editable=await creator.InspectOriginalAsync(keys.Post,keys.Review,ct);
        check(editable.RepostCategory==null&&db.SaveHistoricalInspection(plan,directory,editable)&&
            db.HistoricalEvidence(plan) is {Code:"edit_attempt"}&&Queue().HistoricalReposts.Length==0,
            "有编辑权限优先编辑，不能另投");
        fixture.EditFlag=0;
        var disabled=await creator.InspectOriginalAsync(keys.Post,keys.Review,ct);
        check(disabled.RepostCategory==27&&db.SaveHistoricalInspection(plan,directory,disabled)&&
            db.HistoricalEvidence(plan) is {Code:"repost_allowed",Cid:11},
            "单P、本人、明确禁编、允许投稿和技术原因得到独立核实");
        var task=Queue().Pending.Single();
        var render=await LocalEpisodeRender.PrepareAsync(task.Raw.Path,task.Output,ff,tail,null,ct,ct.ThrowIfCancellationRequested);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
        var q=Queue();
        check(q is {HistoricalReposts.Length:1,HistoricalEdits.Length:0,Pending.Length:0}&&q.Snapshot.Queue.Items.Length==0,
            "另投候选不进入普通或原稿编辑通道");
        var item=q.HistoricalReposts.Single();
        NativeEditStatus Journal(NativeEditLive live=default)=>db.ReadEditJournal(99,17,73,directory,_=>live,
            DateTimeOffset.UtcNow).Rows.Single();
        check(Journal(new(null,false,true,false,false,3)) is {ManualOrigin:true,Repost:true,State:"queued",
            EditSequence:null,Executable:true}&&Journal(new("transmitting",false,false,false,false,3)) is
            {Active:true,State:"transmitting",Repost:true,EditSequence:null},"另投监控与原稿编辑顺序隔离");
        var rejected=false;
        try{grant.Take(db,99,item,category,DateTimeOffset.UtcNow);}
        catch(InvalidDataException){rejected=true;}
        check(rejected&&grant.Includes(item),"禁止普通新稿通道领取此项");
        fixture.BeforeNew=()=>db.PendingHistoricalReposts(99) is [{Cid:22,BeforeCid:11,Aid:0}]&&db.NativePosts(99).Length==0;
        Task<NativePost> Run()=>db.RunHistoricalReplacementAsync(creator,grant,item,ct.ThrowIfCancellationRequested,
            new Progress<NativeProgress>(),ct);
        async Task EnsureBlocked(string why){
            bool denied=false;
            try{await Run();}
            catch(InvalidDataException){denied=true;}
            check(denied&&fixture.Transfers==0&&fixture.Adds==0,why);
        }
        db.SaveManualUploadQueueState(99,[],"73",1,true,item,grant,directory);
        await EnsureBlocked("已移出名单无法执行之前的另投候选");
        db.SaveManualUploadQueueState(99,[("73",1)],"73",1,false,item,grant,directory);
        using(var connection=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            connection.Open();
            foreach(int n in new[]{1,0}){
                using var sql=connection.CreateCommand();
                sql.CommandText="INSERT INTO review_blocks VALUES('test','星港巡旅',$0,$0,'离线停投测试',$1)";
                sql.Parameters.AddWithValue("$0",n);
                sql.Parameters.AddWithValue("$1",DateTimeOffset.UtcNow.ToString("O"));
                sql.ExecuteNonQuery();
                check(Queue().HistoricalReposts.Length==0&&Journal().State=="review_hold","停投优先于另投准备");
                await EnsureBlocked(n==0?"整部停投后不另投":"本集停投后不另投");
                sql.CommandText="DELETE FROM review_blocks WHERE show_id='test' AND season=$0 AND episode=$0";
                sql.ExecuteNonQuery();
            }
        }
        fixture.ChangeMembers=true;
        bool mismatch=false;
        try{await Run();}
        catch(InvalidDataException){mismatch=true;}
        check(mismatch&&fixture.Transfers==1&&fixture.Adds==0&&db.PendingHistoricalReposts(99).Length==0,
            "传输时合集成员变化，不提交且不遗留发送占位");
        fixture.ChangeMembers=false;
        fixture.RestoreAfterTransfer=true;
        fixture.Transfers=0;
        mismatch=false;
        try{await Run();}
        catch(InvalidDataException){mismatch=true;}
        check(mismatch&&fixture.Transfers==1&&fixture.Adds==0&&db.HistoricalEvidence(plan) is {Code:"edit_attempt"},
            "传输后编辑权限恢复，自动撤回另投候选并回归编辑");
        fixture.RestoreAfterTransfer=false;
        check(db.SaveHistoricalInspection(plan,directory,disabled),"再次独立确认禁编条件");
        item=Queue().HistoricalReposts.Single();
        fixture.LoseAnswer=scenario=="lost";
        fixture.Quota=scenario=="quota";
        try{
            var submitted=await Run();
            check(!fixture.LoseAnswer&&!fixture.Quota&&submitted is {Aid:117,Bvid:"BV0000000117",Stage:"已受理"}&&
                grant.Accepted==1,"独立受理返回真实新 AID，登记至授权轮次");
        }catch(HistoricalRepostUnconfirmedException)when(fixture.LoseAnswer){
            check(db.NativePosts(99).Length==0&&grant.Accepted==0,"未收到受理回包不能伪造新 AID");
        }catch(UploadQuotaWaitException)when(fixture.Quota){
            check(db.UploadQuotaUntil(99,DateTimeOffset.UtcNow)>DateTimeOffset.UtcNow.AddHours(23)&&
                db.PendingHistoricalReposts(99).Length==0&&db.NativePosts(99).Length==0&&grant.Accepted==0,
                "明确额度拒绝，持久化 24 小时冷却并仅解除当次占位");
            return;
        }
        check(fixture.Edits==0&&fixture.Adds==1&&Queue().HistoricalReposts.Length==0,"不重复修订、领取或另投");
        using var restarted=new Store(RuntimePaths.Database);
        var pending=restarted.PendingHistoricalReposts(99).Single();
        check(Journal() is {Repost:true,ConfirmedCid:null,ExpectedCid:22,BeforeCid:11,Executable:false} waiting&&
            waiting.State==(fixture.LoseAnswer?"unconfirmed":"accepted")&&waiting.AcceptanceRecorded==!fixture.LoseAnswer&&
            waiting.ReplacementAid==(fixture.LoseAnswer?(long?)null:117),"另投已登记与明确受理分别显示，不显示编辑已完成");
        var current=directory with{Captured=DateTimeOffset.UtcNow,Videos=[old,new DirectoryVideo(117,"BV0000000117",old.Title,0,"开放浏览")]};
        var candidate=pending.ReadTarget(current)!;
        check(candidate.Aid==117&&pending.Cid==22,"重启只拿新稿身份发起单稿回读");
        var read=await creator.ReadOwnArchiveAsync(candidate,ct);
        check(!restarted.MatchHistoricalRepost(pending,read with{Cid=11})&&
            !restarted.MatchHistoricalRepost(pending,read with{Cid=44})&&
            !restarted.MatchHistoricalRepost(pending,read with{OwnerConfirmed=false})&&
            !restarted.MatchHistoricalRepost(pending,read with{Aid=17})&&
            !restarted.MatchHistoricalRepost(pending,read with{Bvid=old.Bvid})&&
            !restarted.MatchHistoricalRepost(pending,read with{Parts=2}),"同名、旧稿和错误 CID 不能接管补档");
        check(restarted.MatchHistoricalRepost(pending,read)&&!restarted.MatchHistoricalRepost(pending,read)&&
            restarted.NativePosts(99) is [{Aid:117} actual]&&actual.Sha256==render.OutputHash&&
            restarted.NativeReviews(99) is [{Aid:117,PreviouslyPublic:true,Passed:false}]&&
            restarted.PendingHistoricalReposts(99).Length==0&&restarted.PreviousForCleanup(99).Length==0,
            "精确 CID 只确认一次，保留手工旧稿且不伪造旧稿历史回执");
        check(Journal() is {Repost:true,State:"confirmed",ReplacementAid:117,ConfirmedCid:22} result&&
            result.AcceptanceRecorded==!fixture.LoseAnswer,"精确回读只确认新稿，不补写未收到的受理回包");
        var vacant=current with{Seasons=[current.Seasons.Single() with{Count=0,Members=[]}]};
        var filed=current with{Seasons=[current.Seasons.Single() with{Count=1,Members=[117]}]};
        check(restarted.HistoricalPredecessors(99,current).Count==0&&
            restarted.HistoricalPredecessors(99,vacant).SetEquals([17])&&
            restarted.HistoricalPredecessors(99,filed).SetEquals([17])&&
            restarted.HistoricalPredecessors(99,vacant with{Videos=[old with{State=0},vacant.Videos.Last()]}).Count==0,
            "只过滤已核实且仍退回且不在任何合集的旧 AID，保留已归位新稿");
        check(NativeMembershipAudit.Plan(restarted,99,vacant).Single(x=>x.Video.Aid==117).Ready&&
            NativeMembershipAudit.Plan(restarted,99,filed).Single(x=>x.Video.Aid==117) is {Member:true,Ready:true},
            "精确旧稿不阻断新稿入集与核序");
    }
}
