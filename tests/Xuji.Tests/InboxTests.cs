using Xuji.Core;
using System.Diagnostics;
static class InboxTests {
    public static async Task Run(string[] args,string temp,Action<bool,string> check){
        var dir=Directory.CreateDirectory(Path.Combine(temp,"inbox-run")).FullName;
        var drop=Directory.CreateDirectory(Path.Combine(dir,"drop")).FullName;
        var db=Path.Combine(dir,"work.db");
        using var store=new Store(db);
        var main=Path.Combine(temp,"fixtures","source.mp4");
        var tail=Path.Combine(drop,"ending.mp4");
        // use two distinct segments, unlike the resume fixtures
        await MediaEngine.Run(args[2],["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=blue:size=320x180:rate=24","-f","lavfi","-i","sine=frequency=880:sample_rate=48000","-t","1","-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",Path.Combine(drop,"ending.mp4")]);
        var now=DateTimeOffset.UtcNow.AddMinutes(-2);
        const string show="InboxSeries";
        SiteDetail info=new(show,"自制验收",2,"日本",2,"ok",[1,2,3,4,5,6],[1,2],[],[],[]);
        var scan=new SiteScan("MockCatalog","main",now,[1,2,3,4,5,6,7],[info]);
        store.RecordScan(scan,now);store.ConfirmDiscovery(scan.Site,show,2,now);
        store.ConfigureEncoder(args[2]);
        foreach(var key in new[]{"tracking","download"})store.SetPermission(show,key,true);
        store.StartDrill();
        var gaps=store.DiscoveryQueue(DateTimeOffset.UtcNow).OrderBy(x=>x.Episode).ToArray();
        long[] Arm(DiscoveryEpisode[] items,bool bind=false)=>store.WatchInbox(items,drop,tail,bind,store.Control().Generation);
        static bool Block(Action a){try{a();return false;}catch(InvalidOperationException){return true;}}
        check(gaps.Length==4&&Block(()=>Arm(gaps,true))&&store.Inbox().Count==0,"inbox rejects binding without third permission");
        var ids=Arm([gaps[1]]);
        check(Block(()=>Arm([gaps[0],gaps[1]]))&&store.Inbox().Count==1,"inbox overlapping batch rolls back completely");
        check(store.CancelInbox(ids[0])&&!store.CancelInbox(ids[0]),"inbox cancellation is idempotent");
        Arm([gaps[0]]);
        store.SetScopePaused("preparation","",true);
        await store.PollInbox(default);
        check(store.Inbox()[0].Status=="等待"&&store.Intakes().Count==0,"inbox respects pause");
        store.SetScopePaused("preparation","",false);store.Stop();store.StartDrill();
        check(store.Inbox()[0].Status=="已失效"&&!await store.PollInbox(default),"inbox does not rearm on restart");
        store.SetPermission(show,"upload",true);
        var first=Arm([gaps[0]],true).Single();
        var other=Arm([gaps[2],gaps[3]]);
        var src=Path.Combine(drop,InboxItem.NameFor(gaps[0]));
        var extra=Path.Combine(drop,InboxItem.NameFor(gaps[1]));
        File.Copy(main,extra);
        var launch=new ProcessStartInfo(Path.GetFullPath(args[1])){UseShellExecute=false,CreateNoWindow=true};
        launch.ArgumentList.Add("--db");launch.ArgumentList.Add(db);
        using var worker=Process.Start(launch)!;
        async Task Until(Func<bool> test){
            var deadline=DateTime.UtcNow.AddSeconds(40);
            while(!test()&&DateTime.UtcNow<deadline&&!worker.HasExited)await Task.Delay(120);
            if(!test())throw new Exception("inbox timeout: "+string.Join(",",store.Inbox().Select(x=>x.Status+" "+x.Note)));
        }
        InboxItem Item(long id)=>store.Inbox().Single(x=>x.Id==id);
        try{
            await RuntimePaths.Send(db,"status");
            await Until(()=>Item(first).Due!=0);
            check(!store.Intakes().Any()&&Item(first).Status=="等待","inbox missing file and unselected episodes do not auto-enroll");
            check(store.DownloadWaitStatus(DateTimeOffset.UtcNow).Rows.Any(x=>x.Episode==3&&x.State=="收件等待"&&x.RetryAt!=null),"wait page reflects inbox due and state");
            File.Copy(main,src);
            File.Copy(main,Item(other[0]).ExpectedPath);
            await Until(()=>Item(first).Status=="复检"&&Item(other[0]).Status=="复检");
            check(store.CancelInbox(other[0]),"inbox revoke during stability interval");
            await Until(()=>store.Deliveries().Any(x=>x.State=="回读一致"));
            var job=store.Intakes().Single();
            check(Item(first).IntakeId==job.Id&&job.Episode==3&&job.State=="ready"&&job.FirstSeen==gaps[0].FirstSeen&&
                MediaEngine.Hash(src)==job.Digest&&store.RenderJobs().Single().State=="completed","inbox Worker stable handoff to real ffmpeg retains original wait");
            check(store.Submissions().Single().State=="accepted"&&store.Submissions().Single().Episode==3&&
                !store.CancelInbox(first),"inbox independent worker exactly one durable simulated acceptance");
            await RuntimePaths.Send(db,"stop");
            await RuntimePaths.Send(db,"run-queue");
            check(Item(other[1]).Status=="已失效","inbox stop fence survives queue resume");
            await RuntimePaths.Send(db,"shutdown");check(worker.WaitForExit(6000),"inbox independent worker exits");
        }finally{
            if(!worker.HasExited){try{await RuntimePaths.Send(db,"shutdown");}catch{}if(!worker.WaitForExit(5000))worker.Kill();}
        }
        store.StartDrill();
        var last=Arm([gaps[3]]).Single();
        store.RecordScan(scan with{Captured=DateTimeOffset.UtcNow,Entries=[info with{Published=[6]}]},DateTimeOffset.UtcNow);
        await store.PollInbox(default);
        check(Item(last).Status=="已关闭"&&store.Intakes().Count==1,"inbox no duplicate work after publication");
    }
}
