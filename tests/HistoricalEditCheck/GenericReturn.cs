using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;

static class GenericReturn {
    internal static async Task Run(Store db,NativeRepairItem target,CreatorDirectory directory,string ff,string tail,
        CancellationToken ct,Action<bool,string> check){
        var category=new NativeCategory(27,"动画","综合动画");
        using var fixture=new ArchiveFixture(target.Original){Status="退回仅自见",Explanation="稿件中存在露点。",
            Neutral=true,HadPassed=true,Source="",Copyright=3,Statement=new{id=4},ExpectedStatement=4,
            ReplaceCheck=new{can_replace=true}};
        using var creator=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
        typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(99,"测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(creator,directory);
        typeof(NativeCreator).GetProperty("Categories")!.SetValue(creator,new[]{category});
        var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(creator)!;
        jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
        var (post,review)=target.InspectionKeys();
        async Task<NativeCreator.EditInspection> Read()=>await creator.InspectOriginalAsync(post,review,ct);
        bool Save(NativeCreator.EditInspection result)=>db.SaveHistoricalInspection(target,directory,result);
        NativeQueuePlan Queue()=>NativeLibraryQueue.Build(db,directory,99,ct);
        var inspected=await Read();
        check(inspected is {ReasonMatches:false,ReasonTags:["露点"],ConfirmedEditCategory:27,Cid:11,
                Rights:{Copyright:3,ReplacePermission:"allowed",HasPriorPass:true},RepostCategory:null}&&
            Save(inspected)&&db.HistoricalRepairTargets(99,directory) is [{Ready:true,Episode:1,Traffic:null}],
            "已公开同稿、单 P、明确许可和单一露点详情可按短版纠正，不把文案判为一致");
        check(!NativeCreator.EquivalentArchiveReason(-2,target.Original.Reason,"退回仅自见 · 露点"),
            "普通回执和其他原稿不放宽文案一致性");
        async Task Block(string label){
            var read=await Read();
            check(read.ConfirmedEditCategory==null&&Save(read)&&db.HistoricalRepairTargets(99,directory).Length==0&&
                Queue() is {Pending.Length:0,HistoricalEdits.Length:0,HistoricalReposts.Length:0}&&fixture.Transfers==0,label);
        }
        foreach(var reason in new[]{"色情，露点","露点 · 版权限制","露点，禁止投稿","涉及露点及其他问题",
                     "露点，清晰度不符","露点 · 需验证","露点 · 待申诉","露点，已锁定","并未露点","未经授权","露点与涉黄","露点，其他限制"}){
            fixture.Explanation=reason;
            await Block("其他拒绝与未知说明不取得修订资格 · "+reason);
        }
        fixture.Explanation="稿件中存在露点。";
        fixture.ReplaceCheck=new{can_replace=false};await Block("明确禁止换源");
        fixture.ReplaceCheck=null;await Block("缺少换源许可");
        fixture.ReplaceCheck=new{can_replace=true};
        fixture.HadPassed=false;await Block("定点详情从未通过");
        fixture.HadPassed=null;await Block("定点详情未声明曾通过");
        fixture.HadPassed=true;
        check(Save(await Read())&&db.DisplayRepair(target).Reason.Contains("露点"),"修订计划说明目录占位与原稿详情差异");
        var local=Queue().Pending.Single();
        await LocalEpisodeRender.PrepareAsync(local.Raw.Path,local.Output,ff,tail,null,ct,ct.ThrowIfCancellationRequested);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
        var item=Queue().HistoricalEdits.Single();
        check(item is {Historical:not null,HistoricalRepost:null,Revision.Action:NativeReview.Repair}&&
            grant.Includes(item)&&Queue().Snapshot.Queue.Items.Length==0,"成片只分配原稿短版编辑，无法作为普通新投稿");
        fixture.BeforeEdit=()=>db.PendingHistoricalEdits(99) is [{Receipt.Cid:22,Receipt.BeforeCid:11}];
        Task<NativeEditOutcome> Run()=>db.RunHistoricalEditAsync(creator,grant,item,ct.ThrowIfCancellationRequested,
            new Progress<NativeProgress>(),ct);
        fixture.Cid=12;
        check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Transfers==0,"定点 CID 漂移不传输");
        fixture.Cid=11;
        async Task Restore(){
            fixture.Explanation="稿件中存在露点。";
            if(!Save(await Read()))throw new InvalidOperationException("不能恢复定点核对");
            item=Queue().HistoricalEdits.Single();
        }
        await Restore();
        fixture.Explanation="露点";
        check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Transfers==0,"即使同类文案发生变化也先复查");
        await Restore();
        fixture.Transferred=()=>fixture.Explanation="稿件中出现露点。";
        check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Edits==0&&fixture.Transfers==1,
            "传输之后详情漂移不提交编辑");
        fixture.Transferred=null;
        await Restore();
        check(await Run()==NativeEditOutcome.Submitted&&fixture.Edits==1&&fixture.Adds==0&&
            db.PendingHistoricalEdits(99) is [{Receipt.Cid:22,Receipt.BeforeCid:11}]&&db.NativePosts(99).Length==0,
            "同一原稿同一 CID 详情完全稳定，仅发一次编辑，未收到新 CID 前不记发布");
    }
}
