using System.Reflection;
using System.Text.Json;
using Xuji.Core;

internal static partial class DeletedReceiptChecks {
    sealed class ReadClock:TimeProvider {
        long ticks;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>ticks;
        internal void Advance(int ms)=>ticks+=ms*TimeSpan.TicksPerMillisecond;
    }
    internal static async Task LockReview(string path,Action<bool,string> check){
        if(string.IsNullOrEmpty(RuntimePaths.TestDirectory)||Path.GetDirectoryName(Path.GetFullPath(path))!=RuntimePaths.TestDirectory||
           File.Exists(path))throw new InvalidOperationException("仅限隔离资料库");
        using var db=new Store(path);
        const string generic="已锁定 · 稿件中发现问题。";
        db.UpsertLibraryShow("90312","星港","星港",[],"72");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026)]);
        db.BindBangumi("90312",100);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("90312",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        var now=DateTimeOffset.UtcNow;
        for(int ep=1;ep<=7;ep++){
            var claim=new NativePost(Uid,72,ep,Title(ep),ep.ToString("X64"),0,"","传输中",now.AddMinutes(-10));
            db.ClaimPost(claim);
            db.AdvancePost(claim,"已受理",ep,Code(ep));
        }
        var videos=Enumerable.Range(1,7).Select(i=>new DirectoryVideo(i,Code(i),Title(i),0,"开放浏览")).ToArray();
        var group=new DirectorySeason(72,"全7集【星港】【简中字幕】",0,7,videos.Select(v=>v.Aid).ToArray(),true);
        var first=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[group],1);
        db.ObserveReviews(Uid,first);
        var data=first with{Captured=DateTimeOffset.UtcNow,Videos=videos.Select(v=>v with{State=-4,Reason=generic}).ToArray()};
        db.ObserveReviews(Uid,data);
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
        LockReviewTarget[] Scan(CreatorDirectory directory,params long[] delayed)=>
            db.LockChecks(Uid,directory,grant,delayed.ToHashSet(),DateTimeOffset.UtcNow);
        check(Scan(data).Length==7&&Scan(data,2,4).Select(t=>t.Post.Episode).SequenceEqual([1,3,5,6,7]),
            "锁定回读不受上传位置限制，逐集独立退避");
        check(Scan(data with{Seasons=[]}).Length==7&&Scan(data with{Pages=2}).Length==0&&
            Scan(data with{Captured=data.Captured.AddHours(-2)}).Length==0,
            "合集缺失仍核对本人原稿，目录缺页或过期不处理");
        check(Scan(data with{Videos=data.Videos.Select(v=>v.Aid==1?v with{Title="同编号新标题"}:v).ToArray()}).Length==6,
            "原稿标题发生变化时不沿用旧回执");
        using var host=new Probe();
        using var client=new NativeCreator(host,host);
        void Set(string property,object value)=>typeof(NativeCreator).GetProperty(property,
            BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!.SetValue(client,value);
        Set("Account",new NativeIdentity(Uid,"隔离"));
        Set("Directory",data);
        NativeReview Review(int ep)=>db.NativeReviews(Uid).Single(r=>r.Aid==ep);
        var clock=new ReadClock();
        var pacing=new OwnerReadPace(clock);
        var held=pacing.TryBegin();
        clock.Advance(5000);
        check(held!=null&&pacing.TryBegin()==null,"慢请求超过间隔也不能被另一个核查入口插队");
        held!.Dispose();
        Task<bool> Fast(int ep)=>client.ReviewBeforePreparationAsync(db,Review(ep),data,()=>true,pacing,default);
        Task<bool> Ready(int ep){clock.Advance(4000);return Fast(ep);}
        host.Answer=ep=>new{code=0,data=new{
            archive=new{mid=Uid,aid=ep,bvid=Code(ep),title=Title(ep),state=ep==5?0:-4,state_desc="已锁定",tid=27,
                copyright=1,can_edit=1,reject_reason=ep switch{
                    1=>"涉及侵权，权利人享有著作权 · internal-private",2=>"权利人投诉侵权",3=>"稿件中发现问题。",
                    4=>"色情",5=>"著作权",7=>"请修改字幕错误",_=>"禁止投稿"}},
            replace_check=new{can_replace=true},videos=new[]{new{cid=ep+100,aid=ep,mid=Uid}}}};
        foreach(string info in new[]{"版权声明","版权类型待确认","无版权问题","权利人已撤回投诉","著作权投诉已撤销","侵权投诉申诉通过"}){
            var read=new NativeArchiveReadback(Uid,1,Code(1),Title(1),-4,"已锁定",info,1,100,101,27,1,null,false){OwnerConfirmed=true};
            check(NativeCreator.ReturnHoldCode(true,read)==""&&!NativeCreator.LockedRevisionReason(data.Videos[0],read),
                "中性或已撤销的说明既不算权利处罚也不直接放行 "+info);
        }
        check(Review(1).HadPublicReceipt&&Review(1).Action==NativeReview.Repair,"公开后锁定需要先核实原稿");
        check(!await Ready(1)&&host.Reads.SequenceEqual([1])&&Review(1).Reason==NativeReview.OriginalCopyrightRestriction,
            "列表只写锁定且技术上可替换，出片前发现著作权限制，停止该集");
        clock.Advance(3999);
        check(!await Fast(2)&&host.Reads.SequenceEqual([1])&&pacing.Remaining>TimeSpan.Zero,
            "出片核查与列表核查共用账号间隔，未轮到的集不发请求");
        clock.Advance(1);
        check(pacing.Remaining==TimeSpan.Zero&&!await Fast(2)&&NativeReview.RightsComplaint(Review(2).Reason),"明确投诉的单集不进入出片");
        check(!await Ready(3)&&!await Ready(3)&&host.Reads.Count(x=>x==3)==1,"详情仍泛化不能自动放行，短时复查不重复请求");
        check(!await Ready(4)&&Review(4).Action==NativeReview.SexualHold,"锁定原因为色情时单集转入停投");
        check(!await Ready(5)&&!NativeReview.SubmissionForbidden(Review(5).Reason),"单稿与列表状态不一致，丢弃旧结论");
        check(!await Ready(6)&&NativeReview.SubmissionForbidden(Review(6).Reason),"明确禁止投稿独立于版权投诉处理");
        check(await Ready(7)&&Review(7).HadPublicReceipt,"单稿明确要求修正字幕才可继续备片，提交仍须核实本次编辑权限");
        db.ObserveReviews(Uid,data with{Captured=DateTimeOffset.UtcNow});
        check(new[]{1,2,6}.All(ep=>NativeReview.SubmissionForbidden(Review(ep).Reason))&&
            !JsonSerializer.Serialize(db.NativeReviews(Uid)).Contains("internal-private"),"重复通用锁定不抹去详情保护，不保存审核原文");
        check(Scan(data).Select(t=>t.Post.Episode).SequenceEqual([3,5,7]),"已有权利限制或内容停投的原稿不再重复核查或出片");
        grant.Cancel();
        check(Scan(data).Length==0,"全流程已停时锁定核查一起结束");
        db.ObserveReviews(Uid,first with{Captured=DateTimeOffset.UtcNow});
        check(Review(1).Action==NativeReview.Public&&!NativeReview.SubmissionForbidden(Review(1).Reason),
            "本人原稿重新公开后解除对应保护");
    }
}
