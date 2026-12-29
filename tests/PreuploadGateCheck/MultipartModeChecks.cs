using Xuji.Core;

internal static class MultipartModeChecks {
    internal static async Task Run(Store db,Action<bool,string> check,CancellationToken ct){
        const long uid=46001;
        var now=DateTimeOffset.UtcNow;
        var clock=new VirtualPreuploadSchedule{Now=now};
        var progress=new TicketUpdates();
        async Task Reject(long account,Exception problem,bool multipart=true){
            int sends=0;
            try{
                await clock.Request(db,account,()=>{},()=>{
                    sends++;
                    return Task.FromException<int>(problem);
                },progress,ct,multipart);
                throw new Exception("未保留拒绝");
            }catch(Exception actual)when(ReferenceEquals(actual,problem)&&sends==1){}
        }
        NativeTransferException Deny(DateTimeOffset? until=null)=>
            new(NativeTransferFailure.PreuploadNotConfirmed,406){RetryAfter=until};
        check(db.MultipartPreference(uid)==default&&!db.MultipartPreference(uid).ExclusiveAt(now),
            "未设置时自动模式保留普通及分 P 并行");
        await Reject(uid,Deny());
        var auto=db.MultipartPreference(uid);
        var end=now.AddMinutes(60);
        check(auto.Mode==MultipartMode.Automatic&&auto.Until==end&&auto.ExclusiveAt(now)&&
              auto.ExclusiveAt(end.AddTicks(-1))&&!auto.ExclusiveAt(end)&&!db.PostingHoldActive(uid,now),
            "分 P 单集 406 触发一小时独占，不生成投稿暂停或延长单集冷却");
        using var other=new Store(RuntimePaths.Database);
        check(other.MultipartPreference(uid)==auto&&other.MultipartPreference(uid+1)==default,
            "重开资料库仍保留本账号独占期限，其他账号互不影响");
        await Reject(uid+1,Deny(),false);
        await Reject(uid+2,Deny(now.AddHours(2)));
        await Reject(uid+3,new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,406,1));
        await Reject(uid+4,new NativeTransferException(NativeTransferFailure.PreuploadNotConfirmed,500));
        await Reject(uid+5,new NativePreuploadWait(uid+5,now.AddMinutes(10),Deny(),true));
        check(Enumerable.Range(1,5).All(i=>other.MultipartPreference(uid+i)==default)&&
            other.PreuploadUntil(uid+2,now)==now.AddHours(2),
            "普通稿、明确平台等待、文件块 406、取址 500 和本地等待都不触发自动独占");
        var allow=other.SetMultipartPreference(uid,MultipartMode.Parallel);
        db.RecordMultipartRefusal(uid,now.AddMinutes(3));
        db.RecordMultipartRefusal(uid,now.AddMinutes(1));
        var after=other.MultipartPreference(uid);
        check(!allow.ExclusiveAt(now)&&!after.ExclusiveAt(now.AddMinutes(4))&&after.Mode==MultipartMode.Parallel&&
            after.Until==end.AddMinutes(3),"选择允许并行后保留手动设置，旧观察不能覆盖最近一次实际拒绝");
        check(db.SetMultipartPreference(uid,MultipartMode.Automatic)==new MultipartPolicy(MultipartMode.Automatic,end.AddMinutes(3))&&
            db.SetMultipartPreference(uid+1,MultipartMode.Exclusive).ExclusiveAt(end.AddDays(1))&&
            db.MultipartPreference(uid+1).Until==null&&!db.PostingHoldActive(uid+1,now),
            "切回自动保留有效期限，始终独占不依赖触发记录且不暂停普通投稿");
    }
}
