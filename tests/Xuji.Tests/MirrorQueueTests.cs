using Xuji.Core;

public static class MirrorQueueTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"本机附件守卫 · "+label);
        static bool Denied(Action act){
            try{act();return false;}
            catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException or ArgumentException){return true;}
        }
        const string show="Guard35";
        var root=Path.Combine(temp,"mirror-guard-"+Guid.NewGuid().ToString("N"));
        string Folder(string sub)=>Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
        var path=Path.Combine(Folder("store"),"offline.db");
        var inbox=Folder("inbox");
        var source=Path.Combine(Folder("media"),"星港 第3集.mp4");
        var tail=Path.Combine(Folder("ending"),"尾段.mp4");
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var ct=deadline.Token;
        async Task Clip(string file,string color)=>await MediaEngine.Run(ffmpeg,[
            "-nostdin","-v","error","-n","-f","lavfi","-i",$"color=c={color}:s=1920x1080:r=24",
            "-f","lavfi","-i","sine=frequency=440:sample_rate=48000","-t","1",
            "-c:v","libx264","-pix_fmt","yuv420p","-c:a","aac",file],ct);
        await Clip(source,"red");
        await Clip(tail,"blue");
        using var db=new Store(path);
        var stamp=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,"星港",1,"日本",2,"ok",[1,2,3,4],[1],[],[],[]);
        db.RecordScan(new("FSDM","main",stamp,[1,2,3,4,5,6,7],[detail]),stamp);
        db.ConfirmDiscovery("FSDM",show,1,stamp);
        db.ConfigureEncoder(ffmpeg);
        db.SetPermission(show,"tracking",true);
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",false);
        db.ImportSourcePage("FSDM",show,1,"""[{"title":"星港","link":"https://fixture.invalid/watch/35"}]""");
        db.ImportSourcePage("AniCh",show,1,"""{"data":[{"id":35,"title":"星港"}]}""");
        foreach(var candidate in db.SourceCandidates(show,1))db.BindSource(candidate,true);
        SourceCandidate Hit(string id)=>db.SourceCandidates(show,1).Single(h=>h.Source==id);
        db.ImportSourceEpisodes(Hit("FSDM"),"""
            <html><body><h1>星港</h1><a href="/vodplay/Guard35-1-2.html">第2话</a></body></html>
            """,false);
        db.ImportSourceEpisodes(Hit("AniCh"),"""
            <rss version="2.0"><channel><title>星港</title>
              <item><title>第3话</title><enclosure type="video/mp4" url="https://fixture.invalid/e3.mp4"/></item>
              <item><title>第4话</title><enclosure type="video/mp4" url="https://fixture.invalid/e4.mp4"/></item>
            </channel></rss>
            """,true);
        SourceRoute Route(int n)=>db.SourceRoutes(show,1).Single(x=>x.Episode==n);
        var route=Route(3);
        var observation=Route(2);
        long Start(){
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("无法启动隔离队列");
            return db.Control().Generation;
        }
        async Task<bool> Refused(SourceRoute pick,string ending){
            try{await db.PreviewMirror(pick,source,ending,ct);return false;}
            catch(Exception ex)when(ex is InvalidOperationException or InvalidDataException){return true;}
        }
        MirrorJob Row(long id)=>db.MirrorJobs().Single(m=>m.Id==id);
        Test(await Refused(route,tail),"已见附件不能在停机时授权");
        var gen=Start();
        Test(!observation.Attachment&&db.DiscoveryQueue(DateTimeOffset.UtcNow).Any(x=>x.Episode==2)&&
             await Refused(observation,tail)&&await Refused(observation with{Attachment=true},tail),
             "有缺集但仅观察，伪造附件标记仍不可预检");
        Test(await Refused(route with{Revision="stale"},tail)&&await Refused(route,source),
             "过期来源凭据及正尾同一文件均拒绝");
        var offer=await db.PreviewMirror(route,source,tail,ct);
        Test(Denied(()=>db.QueueMirror(offer,true))&&Denied(()=>db.QueueMirror(offer with{Route=Route(4)},false))&&
             Denied(()=>db.QueueMirror(offer with{Ticket=offer.Ticket with{Revision=999}},false))&&db.MirrorJobs().Length==0,
             "不能越权模拟投稿、串集或替换缺集凭证");
        var first=db.QueueMirror(offer,false);
#if !PRE_BATCH36
        db.SetScopePaused("show",show,true);
        var paused=db.PreviewDispatch(db.Dispatch()).Single(x=>x.Stage=="附件镜像");
        Test(paused.TaskId==first&&paused.Reason=="暂停中"&&!await db.ProcessMirror(ct,gen)&&
            Row(first) is {State:"等待",Failures:0},"单番暂停保留队列与等待时钟，不消耗尝试");
        db.SetScopePaused("show",show,false);
        Test(db.PreviewDispatch(new(WorkMode.Stock,PriorityMode.Normal)).Single(x=>x.Stage=="附件镜像").Reason=="模式不执行"&&
             db.PreviewDispatch(db.Dispatch()).Single(x=>x.Stage=="附件镜像").Reason=="可领取"&&Row(first).State=="等待",
             "只投库存预览不传输，恢复后正常模式可领且预览不改队列");
#endif
        using(var other=new Store(path)){
            Test(Denied(()=>other.QueueMirror(offer,false))&&other.MirrorJobs().Single().Id==first,
                 "另一个连接重复预约不能抢占同集");
            Test(Denied(()=>other.WatchSourceInbox([Route(4),route],inbox,tail,false,gen))&&other.Inbox().Count==0,
                 "批量投递第二集与镜像冲突时撤回第一集");
            Test(Denied(()=>other.AddIntake(offer.Gap,source,tail,false,gen))&&other.Intakes().Count==0,
                 "手工到件不能绕过镜像占用");
        }
        Test(db.CancelMirror(first)&&!db.CancelMirror(first)&&!await db.ProcessMirror(ct,gen)&&Row(first).State=="已撤销",
             "重复撤销幂等，消费者跳过已撤销项");
        var watcher=db.WatchInbox([offer.Gap],inbox,tail,false,gen).Single();
        Test(Denied(()=>db.QueueMirror(offer,false))&&db.CancelInbox(watcher),"反向冲突：投递先占用时不能登记镜像");
        var previous=db.QueueMirror(offer,false);
        db.Stop();
        var old=gen;
        gen=Start();
        db.RecoverMirrors(gen);
        Test(previous!=first&&old!=gen&&Row(previous).State=="已失效"&&!await db.ProcessMirror(ct,old)&&
             !db.RetryMirror(previous,gen)&&Denied(()=>db.QueueMirror(offer,false)),
             "撤销后可重排；停止再开不复用旧授权、旧队列或旧消费者");
        offer=await db.PreviewMirror(route,source,tail,ct);
        foreach(var target in new[]{tail,source}){
            var id=db.QueueMirror(offer,false);
            var original=File.ReadAllBytes(target);
            var changed=original.ToArray();changed[^1]^=1;
            File.WriteAllBytes(target,changed);
            try{
                Test(await db.ProcessMirror(ct,gen)&&Row(id) is {State:"待复核",IntakeId:0,Received:0}&&
                     !db.RetryMirror(id,gen)&&db.Intakes().Count==0,
                     (target==tail?"尾段":"正片")+"等长篡改须人工复核，不能重试或交接");
            }finally{File.WriteAllBytes(target,original);}
        }
        var revoked=db.QueueMirror(offer,false);
        db.SetPermission(show,"download",false);
        db.SetPermission(show,"download",true);
        Test(Row(revoked).State=="已失效"&&Denied(()=>db.QueueMirror(offer,false))&&!await db.ProcessMirror(ct,gen),
             "收回下载再开不复活旧预约或旧预检");
        offer=await db.PreviewMirror(route,source,tail,ct);
        var locked=db.QueueMirror(offer,false);
        using(var held=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.None)){
            Test(await db.ProcessMirror(ct,gen)&&Row(locked) is {State:"退避",Failures:1,Retry:not null}&&
                 !await db.ProcessMirror(ct,gen)&&!db.RetryMirror(locked,old),
                 "独占锁冲突安排退避，到期前不空转，旧代次不可催办");
        }
        var waiting=db.DownloadWaitStatus(DateTimeOffset.UtcNow).Rows.Single(x=>x.Episode==3);
        Test(waiting.State=="镜像退避"&&waiting.Failures==1&&waiting.RetryAt==Row(locked).Retry&&waiting.FirstSeen==offer.Gap.FirstSeen,
             "逐集等待账保留首次发现并同步退避时刻");
        using(var reopened=new Store(path)){
            Test(reopened.RetryMirror(locked,gen)&&!reopened.RetryMirror(locked,gen)&&Row(locked) is {State:"等待",Retry:null},
                 "释放锁后跨连接手动重试一次，不生成第二个任务");
            Test(await reopened.ProcessMirror(ct,gen)&&Row(locked) is {State:"已交接",Bind:false} completed&&
                 completed.IntakeId==db.Intakes().Single().Id&&completed.Received==offer.Bytes&&
                 !db.CancelMirror(locked)&&!await db.ProcessMirror(ct,gen)&&db.Submissions().Count==0,
                 "手动重试完成唯一交接，已交接不可撤销且不自动投稿");
        }
        db.Stop();
    }
}
