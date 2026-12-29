using Xuji.Core;
internal static class CadenceChecks {
    internal static async Task Run(Store db,IProgress<NativeProgress> progress,Action<bool,string> check,CancellationToken token){
        var clock=new VirtualPreuploadSchedule();
        var chain=new NativePartCadence();
        var starts=new List<DateTimeOffset>();
        async Task Send(long uid,NativePartCadence? sequence,bool confirm=true){
            await clock.Request(db,uid,()=>{},()=>{
                starts.Add(clock.Now);
                return Task.FromResult(1);
            },progress,token,sequence!=null,sequence);
            if(confirm)sequence?.Confirmed();
        }
        await Send(306,chain);
        clock.Advance(TimeSpan.FromSeconds(4));
        await Send(306,chain);
        check(starts[1]-starts[0]==TimeSpan.FromSeconds(4),"同集第一段合并且账号稀疏，第二段不追加固定等待");
        for(int i=2;i<12;i++){
            clock.Advance(TimeSpan.FromSeconds(4));
            await Send(306,chain);
        }
        var total=starts[^1]-starts[0];
        check(total<TimeSpan.FromSeconds(970)&&starts.All(start=>starts.Count(t=>t>start.AddMinutes(-10)&&t<=start)<=7),
            $"12 P 短传首末取址相隔 {total.TotalSeconds:F0} 秒，任意十分钟不集中申请八次");
        starts.Clear();
        chain=new();
        clock=new VirtualPreuploadSchedule();
        for(int i=0;i<12;i++){
            await Send(307,chain);
            clock.Advance(TimeSpan.FromSeconds(90));
        }
        check(starts[^1]-starts[0]==TimeSpan.FromSeconds(990),"每段已用 90 秒时合并完直接接续，不额外等 20 秒");
        starts.Clear();
        clock=new VirtualPreuploadSchedule();
        chain=new();
        await Send(308,chain,false);
        clock.Advance(TimeSpan.FromSeconds(1));
        await Send(308,chain);
        check(starts[1]-starts[0]==NativePreuploadSchedule.Gap,"未确认合并的取址不传递连续资格");
        clock.Advance(TimeSpan.FromSeconds(1));
        await Send(308,new NativePartCadence());
        clock.Advance(TimeSpan.FromSeconds(1));
        await Send(308,chain);
        check(starts[^1]-starts[^2]>=NativePreuploadSchedule.Gap,"同账号另一个稿件已取址，不插队抢下一段");
        starts.Clear();
        clock=new VirtualPreuploadSchedule();
        chain=new();
        await Send(309,chain);
        var item=new NativePost(309,311,10,"模拟第十集",new string('C',64),10,"","已受理",DateTimeOffset.UtcNow);
        db.RememberPartRefusal(item,1,1,null);
        clock.Advance(TimeSpan.FromSeconds(5));
        await Send(309,chain);
        check(starts[^1]-starts[0]>=TimeSpan.FromSeconds(90),"明确存在近期拒绝时保持放缓，不能用多 P 资格越过");
        var now=DateTimeOffset.UtcNow;
        db.HoldPreupload(309,now,now.AddMinutes(30));
        try{await Send(309,chain);throw new Exception("平台等待未拦截");}
        catch(NativePreuploadWait){check(starts.Count==2,"连续分 P 仍遵守平台指定等待时间");}
    }
}
