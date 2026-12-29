using Xuji.Core;

static partial class Program {
    static async Task PausedMembershipChecks(string root){
        var path=Path.Combine(root,"membership-pause.db");
        using var db=new Store(path);
        var entry=new BangumiEntry(101,Name,Name,2,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.UpsertLibraryShow(show,Name,Name,[],"72");
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var fake=new Platform{Episodes=[10,1]};
        using var client=new NativeCreator(fake,fake);
        await client.RestoreRemembered(new Profile(),default);
        var data=await client.Sync(null,default);
        NativeAutoSlot Grant(long uid=99,bool full=true)=>NativeAutoSlot.Arm(db,uid,null,true,DateTimeOffset.UtcNow,full);
        var active=Grant();
        var other=Grant(100);
        var solo=Grant(full:false);
        db.SetScopePaused("upload","",true);
        NativeMembershipItem Planned(NativeAutoSlot? permit)=>
            NativeMembershipAudit.PlanForWorkflow(db,99,data,permit).Single(x=>x.Video.Aid==2);
        var requested=Planned(active);
        Assert(requested is {Ready:true,Member:false}&&!Planned(null).Ready&&!Planned(other).Ready&&!Planned(solo).Ready&&
            !active.SameScope(db,99,DateTimeOffset.UtcNow),"only the existing account's full grant keeps membership work");
        async Task Block(NativeAutoSlot permit){
            try{await client.ReconcileMembership(path,requested,permit,default);throw new Exception("inactive workflow admitted");}
            catch(InvalidDataException){}
            Assert(fake.AddWrites==0&&fake.Writes==0&&NativeMembershipWork.Pending(path,99).Length==0,
                "no write after stop or unrelated grant");
        }
        await Block(solo);
        await Block(other);
        fake.DuringView=()=>{fake.DuringView=null;db.Stop();};
        await Block(active);
        Assert(db.Control().Intent=="stopped"&&!Planned(active).Ready,"stop all during verification cancels membership");
        db.SetScopePaused("upload","",false);
        db.StartDrill();
        var resumed=Grant();
        db.SetScopePaused("upload","",true);
        Assert(!Planned(active).Ready&&Planned(resumed).Ready,"an old generation never revives");
        for(int i=0;i<3;i++){
            if(i!=0)data=await client.Sync(null,default);
            await client.ReconcileMembership(path,Planned(resumed),resumed,default);
        }
        Assert(fake.AddWrites==1&&fake.Writes==1&&NativeMembershipWork.Pending(path,99).Length==0&&
            db.ManualUploadPaused()&&!resumed.SameScope(db,99,DateTimeOffset.UtcNow)&&db.NativePosts(99).Length==0,
            "membership add, numeric sort and independent readback leave the upload pause and receipts intact");
        Console.WriteLine("PASS 暂停新投稿期间仅原账号的活跃完整流程可补入、核序和独立回读，停全部与旧代次零写入");
    }
}
