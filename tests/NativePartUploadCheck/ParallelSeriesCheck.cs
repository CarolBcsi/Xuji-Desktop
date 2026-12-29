using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;

// Real, verified media and the ordinary publishing path on both lanes.
// The two HTTP handlers are the same in-memory peer. No network fallback.
static class ParallelSeriesCheck {
    const int Uid=983;
    internal static async Task Run(Store db,MediaFolders dirs,string encoder,string tail,
        Action<bool,string> check,CancellationToken token,bool changeTarget){
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=stop.Token;
        using var scanner=ProgrammeAdGuard.WithScanner((_,_,_,_,_,_)=>Task.FromResult(
            new ProgrammeAdReport(ProgrammeAdState.NoEvidence,"隔离双路测试",100000,[],TimeSpan.Zero){Caption="简中"}));
        const string name="蓝鲸",show="90561";
        db.UpsertLibraryShow(show,name,name,[],"82");
        db.SaveBangumiCalendar([new(100,"星港","星港",3,2026),new(101,name,name,3,2026)]);
        db.BindBangumi(show,101);
        foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission(show,flag,true);
        var raw=MediaLibraryPaths.EpisodePath(dirs.Download,name,3);
        var output=MediaLibraryPaths.EpisodePath(dirs.Output,name,3);
        File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",
            title=name,output=raw,playUrl="https://www.fsdm03.com/vodplay/90561-1-3.html",media=new{duration=1440}}));
        await LocalEpisodeRender.PrepareAsync(raw,output,encoder,tail,null,ct,ct.ThrowIfCancellationRequested);

        var clock=new VirtualPreuploadSchedule();
        using var peer=new DualPeer(Uid,clock);
        using var client=new NativeCreator(peer,peer){FixtureSchedule=clock};
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(Uid,"offline"));
        var jar=new CookieContainer();
        jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
        typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(client,jar);
        var initial=await client.Sync(null,ct);
        await client.LoadCategories(ct);
        var category=client.Categories.Single();
        var recipe=new EpisodeSplit(0,AutoTailKind.Quick){Seconds=2,NoTail=true};
        db.SetSeriesSplit(Uid,"90312",100,72,initial,recipe);
        var plan=NativeLibraryQueue.Build(db,initial,Uid,ct);
        var queue=plan.Snapshot.Queue.Items;
        check(queue.Length==2&&queue.Select(x=>x.FreshSha256).Distinct().Count()==2,
            $"两个独立节目各一份有效成片，候选 {queue.Length}、待制作 {plan.Pending.Length}，{string.Join("；",plan.Notes)}");
        var ordinary=queue.Single(x=>x.Collection=="82"&&x.Episode==3);
        var original=queue.Single(x=>x.Collection=="72"&&x.Episode==2);
        var request=SeriesPartRequest.For(db,Uid,original)!;
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var permit=NativeAutoSlot.Arm(db,Uid,category,true,DateTimeOffset.UtcNow,true);
        using var batch=new PreparedSeriesParts(request,permit.PreparedSeries);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(!request.Allowed(db,permit))throw new InvalidDataException("预制权限变化");
        }
        await NativePartRender.RenderFreshAsync(RuntimePaths.Database,Uid,original,recipe,null,ct,Guard,batch);
        check(batch.Parts.Length==2&&permit.PreparedSeries.Offer(batch)&&permit.PreparedSeries.Take(request)==batch&&
            await batch.VerifyAsync(db,request,ct),"隔离原片、普通成片及两段分 P 通过实际核验");
        peer.Expect(ordinary,original,batch.Parts);
        permit.Take(db,Uid,ordinary,category,DateTimeOffset.UtcNow);
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<NativePost> Send(CreatorQueueItem item,Recorder progress){
            var row=item with{ContinuousReview=(permit,permit.AcceptedThisRun)};
            return client.PrepareSubmission(row,category,NativePartUpload.ReceiptDigest(row)!,true,"")
                .SubmitAsync(RuntimePaths.Database,progress,ct);
        }
        async Task Until(Task signal,Task<NativePost> upload,string step){
            if(await Task.WhenAny(signal,upload).WaitAsync(TimeSpan.FromSeconds(45),ct)!=signal){
                await upload;
                throw new InvalidOperationException("未经过"+step+"已提交");
            }
            await signal;
        }
        NativeSeriesTransfer? staged=null;
        var normalProgress=new Recorder();
        var splitProgress=new Recorder();
        Task<NativePost>? normal=null,split=null;
        try{
            normal=Send(ordinary,normalProgress);
            await Until(peer.Normal.Entered.Task,normal,"普通稿首段");
            staged=permit.StageSeries(db,Uid,request,batch,category,()=>ready.TrySetResult());
            batch.HandOff();
            split=Send(staged.Item,splitProgress);
            await Until(peer.Series.Entered.Task,split,"分 P 首段");
            check(!normal.IsCompleted&&!split.IsCompleted&&peer.Writes==0&&
                db.NativePosts(Uid) is [{Stage:"传输中"},{Stage:"传输中"}]&&
                permit.IsClaiming(82,3)&&permit.IsClaiming(72,2),
                "两路 HTTP PUT 均已写入部分真实字节，同时持有不同集的传输凭据");
            peer.Normal.Release.TrySetResult();
            var accepted=await normal.WaitAsync(TimeSpan.FromSeconds(45),ct);
            permit.Complete(db,accepted);
            check(accepted.Aid==201&&permit.AcceptedThisRun.SequenceEqual([accepted])&&peer.Writes==1&&
                !split.IsCompleted&&!staged.Waiting,"分 P 传输期间普通稿先提交且独立受理");
            var refreshed=await client.Sync(null,ct);
            await client.LoadCategories(ct);
            check(!ReferenceEquals(initial,refreshed)&&refreshed.Videos.Any(x=>x.Aid==accepted.Aid&&
                x.Bvid==accepted.Bvid&&x.Title==accepted.Title)&&client.Categories.Contains(category),
                "普通稿受理后在同一账号完整重读目录、成员与分区");
            peer.Series.Release.TrySetResult();
            await Until(ready.Task,split,"分 P 提交交接");
            check(staged.Waiting&&!split.IsCompleted&&peer.Writes==1&&peer.Merges==3&&
                peer.Tickets.Count==3&&peer.Tickets[1]-peer.Tickets[0]>=NativePreuploadSchedule.Gap&&
                peer.Tickets[2]-peer.Tickets[1]==TimeSpan.FromSeconds(1)&&peer.SecondPartPrefetched&&
                peer.Sessions.SequenceEqual([1,1,1]),
                "不同稿共用预上传间隔，同集第二段仅提前取址，三份文件逐一确认后分 P 等候前台提交权");
            int priorReads=peer.ArchiveReads,priorSeason=peer.SeriesReads;
            peer.ChangeTarget=changeTarget;
            check(permit.AllowSeriesCommit(staged),"允许本轮唯一的分 P 最终提交");
            if(changeTarget){
                try{
                    await split.WaitAsync(TimeSpan.FromSeconds(45),ct);
                    throw new Exception("目标合集已变化仍提交分 P");
                }catch(PreSubmitInterruption failure)when(failure.InnerException is ArchiveRefreshRequiredException){
                    permit.EndSeries(staged);
                    var saved=db.NativePosts(Uid);
                    check(saved.Length==2&&saved.Contains(accepted)&&saved.Single(x=>x.Collection==72)==failure.Reservation&&
                        failure.Reservation is {Stage:"未提交，待复核",Aid:0,Episode:2}&&peer.Writes==1&&
                        peer.ArchiveReads>priorReads&&peer.SeriesReads>priorSeason&&permit.Accepted==1&&
                        permit.AcceptedHere(accepted)&&!permit.IsClaiming(72,2)&&!permit.AllowSeriesCommit(staged)&&
                        batch.Parts.All(p=>File.Exists(p.File)),
                        "分 P 最后重读发现合集变更，不发第二个 POST，保留未提交凭据、已合并切片和普通稿回执");
                    return;
                }
            }
            var result=await split.WaitAsync(TimeSpan.FromSeconds(45),ct);
            permit.FinishSeries(db,staged,result);
            check(result.Aid==202&&peer.Writes==2&&peer.ArchiveReads>priorReads&&peer.SeriesReads>priorSeason&&
                permit.Accepted==2&&permit.AcceptedHere(result)&&permit.AcceptedHere(accepted)&&
                !permit.IsClaiming(72,2)&&!permit.IsClaiming(82,3)&&
                db.NativePosts(Uid).ToHashSet().SetEquals([accepted,result]),
                "分 P 重新核对最新目录、已受理稿件和目标合集，最终两份独立回执各一次");
            check(normalProgress.Bytes.Last()==new FileInfo(ordinary.File).Length&&
                splitProgress.Bytes.Last()==batch.Parts.Sum(p=>new FileInfo(p.File).Length),
                "两路实际字节与各自成片一致，未串用文件或进度");
        }finally{
            stop.Cancel();
            if(staged!=null)permit.EndSeries(staged);
            permit.Cancel();
            foreach(var task in new[]{normal,split})if(task!=null)try{await task;}catch{ /* keep original failure */ }
        }
    }
}
