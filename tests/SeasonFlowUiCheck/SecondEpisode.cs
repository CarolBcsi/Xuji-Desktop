using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;
static partial class Program {
    static async Task NextEpisode(CreatorWorkspace panel,Store db,Fixture fixture,NativeAutoSlot permit,string ffmpeg,CancellationToken ct){
        string Text(string name)=>Read<TextBlock>(panel,name).Text;
        fixture.FirstOnly=true;
        bool longFile=scenario=="--next-long";
        fixture.State=scenario switch{"--next-public"=>0,"--next-pending" or "--next-fast" or "--next-long" or "--next-warm" or "--next-synopsis"=>-30,_=>-2};
        if(fixture.State==0){
            Write(panel,"nextAfterReceipt",DateTimeOffset.UtcNow.AddMinutes(-1));
            await Invoke(panel,"CheckLocal",true,true);
            Console.WriteLine(Text("result"));
            Assert(fixture.Added==1&&db.NativePosts(99).Single().Stage=="等待排序","join first");
            using(var sql=new SqliteConnection("Data Source="+RuntimePaths.Database)){
                sql.Open();
                using var q=sql.CreateCommand();
                q.CommandText="UPDATE native_posts SET updated=$t";
                q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.AddMinutes(-6).ToString("O"));
                q.ExecuteNonQuery();
            }
            await Invoke(panel,"CheckLocal",true,true);
            Assert(db.NativePosts(99).Single().Stage=="已公开入集并核序","verify first");
            Console.WriteLine(Text("result"));
        }
        var show=db.Shows().Single();
        var path=RuntimePaths.Database;
        var dir=Path.Combine(RuntimePaths.Data,"media");
        var second=Path.Combine(dir,"episode2.mp4");
        await MediaEngine.Run(ffmpeg,["-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=25",
            "-f","lavfi","-i","sine=frequency=880:sample_rate=48000","-t","7","-pix_fmt","yuv420p",
            ..NvencPipeline.Encode(19),"-c:a","aac",second],ct);
        var hit=db.SourceCandidates(show.Id,1).Single();
        const string page="""<html><body><h1>测试番季</h1><a href="/vodplay/Guard36-1-9.html">第1话</a><a href="/vodplay/Guard36-1-10.html">第2话</a></body></html>""";
        var gen=db.Control().Generation;
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,new WatchEndpoint(page,null),ct,gen);
        var route=db.SourceRoutes(show.Id,1).Single(x=>x.Episode==2);
        db.SaveProof(show,1,123456,[new(1,1,"2025-01-01"),new(2,2,"2025-01-08")],
            [new(route.Provider,"匹配","完成",2){Numbers=[1,2],Selected=[1,2],ExactTitle=route.Title,Line=route.Line}]);
        int fetched=0;
        Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken token){
            Assert(request.Page.AbsolutePath=="/vodplay/Guard36-1-10.html","second play");
            fetched++;
            return Task.FromResult(new PlayMedia(new Uri("https://example.com/episode2.mp4"),"GET"));
        }
        var report=await db.WatchDownloadCore(Path.Combine(dir,"tail.mp4"),Resolve,ct,
            ()=>new WatchEndpoint(page,second),(_,_)=>Task.FromResult(page));
        Console.WriteLine(report);
        Assert(fetched==1&&db.Intakes().Count==2,"second intake");
        Assert(await db.ProcessIntake(ct,gen),"process");
        var job=db.Intakes().Single(x=>x.Episode==2);
        Assert(job.State=="ready"&&db.WatchPlayVerified(job,route,123456),job.Error);
        Assert(await RenderQueueRunner.RunOne(path,ct,gen),"render");
        var info=await new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")).Probe(job.Output,ct);
        Assert(info is {Width:1920,Height:1080,Audio:true}&&Math.Abs(info.Duration-13)<.15,
            $"second 1080p episode and tail {info.Width}x{info.Height} {info.Duration:F3}s");
        using var media=File.OpenRead(job.Output);
        fixture.Source=media;
        fixture.SubmitEpisode=2;
        var covers=Read<VideoCoverPanel>(panel,"covers");
        var queue=Read<AutoQueuePanel>(panel,"queue");
        fixture.CaptureSelection=async ()=>await panel.Dispatcher.InvokeAsync(()=>{
            Assert(queue.Current is {Episode:2}&&queue.Current.Title==Label(2),"second choice");
            Artwork=covers.Selected(job.Output,queue.Current!.FreshSha256!)!;
            Assert(Artwork!=null,"cover");
        });
        if(scenario=="--next-warm"){
            // Emulate a fresh login after the first episode, then immediately
            // start the workflow with the reviewed local scope.
            Write(panel,"slot",null!);
            Read<HashSet<long>>(panel,"acceptedThisSession").Clear();
            fixture.DetailedState=true;
            await Invoke(panel,"ReadOnlySync",ct);
            Assert(ReferenceEquals(Read<CreatorDirectory>(panel,"recentlyChecked"),Read<NativeCreator>(panel,"client").Directory),
                "完整只读同步后未保留本账户目录");
            Write(panel,"slot",permit);
            queue.Scope=permit;
            var active=Read<NativeCreator>(panel,"client");
            var start=panel.GetType().GetMethod("CanStartFromSnapshot",Fields)!;
            bool Valid()=>(bool)start.Invoke(panel,[active,active.Account!,permit,active.Directory!])!;
            Assert(Valid(),"刚完成的同步应支持启动复用");
            var original=Read<DateTimeOffset>(panel,"checkedAt");
            Write(panel,"checkedAt",DateTimeOffset.UtcNow.AddMinutes(-3));
            Assert(!Valid(),"过期的同步不能启动复用");
            Write(panel,"checkedAt",original);
        }
        var archives=fixture.ArchivePages;
        var lists=fixture.SeasonLists;
        if(scenario=="--next-synopsis"){
            fixture.FailSynopsis=true;
            await Invoke(panel,"CheckLocal",true,false);
            var now=DateTimeOffset.UtcNow;
            Assert(Read<bool>(panel,"quickHandoff")&&Read<DateTimeOffset?>(panel,"nextAfterReceipt")<=now.AddSeconds(2)&&
                permit.SynopsisReady("72",1,now)&&!permit.SynopsisReady("72",2,now)&&permit.SynopsisReady("72",3,now)&&
                permit.SynopsisReady("72",2,now.AddMinutes(11))&&fixture.Starts==1&&fixture.Submits==1&&
                permit.Accepted==1&&panel.ContinuousRunning&&fixture.ArchivePages==archives&&fixture.SeasonLists==lists,
                "简介中断不得造成整条队列停等或写入");
            Console.WriteLine("PASS 第二集简介临时断线，只有本集暂缓 10 分钟，2 秒内接续排片，无传输和重复查目录");
            return;
        }
        if(scenario=="--next-warm"){
            await Invoke(panel,"ScanQueue",true,true,true);
            Console.WriteLine($"启动接续 {Text("status")} {Text("result")}");
            Assert(fixture.ArchivePages-archives==1&&fixture.SeasonLists==lists&&fixture.SingleReviews==1,
                $"启动重复全查：稿件 {fixture.ArchivePages-archives} 页 / 合集 {fixture.SeasonLists-lists} 页 / 详情 {fixture.SingleReviews}");
            Console.WriteLine("PASS 完整同步后启动只查 1 条待审稿、提交前 1 页防重，0 次重复合集列表，过期目录不可复用");
        }else if(scenario is "--next-fast" or "--next-long"){
            fixture.Overlap=true;
            if(longFile)Write(panel,"reviewRefreshInterval",TimeSpan.FromSeconds(1));
            fixture.OnFirstPart=async ()=>{
                fixture.SecondTransfer.TrySetResult();
                await fixture.FirstReview.Task.WaitAsync(TimeSpan.FromSeconds(8),ct);
                if(longFile)await fixture.SecondRead.Task.WaitAsync(TimeSpan.FromSeconds(10),ct);
            };
            await Invoke(panel,"CheckLocal",true,false);
            Assert(fixture.SingleReviews==(longFile?2:1)&&fixture.ArchivePages-archives==1&&fixture.SeasonLists==lists&&
                fixture.SecondTransfer.Task.IsCompletedSuccessfully&&fixture.FirstReview.Task.IsCompletedSuccessfully,
                $"未按目标回查。单稿 {fixture.SingleReviews}，目录页 {fixture.ArchivePages-archives}，合集列表 {fixture.SeasonLists-lists}");
            Console.WriteLine(longFile?"PASS 缩短回查间隔模拟长传，传输中同一待审稿回读 2 次，首屏 1 次，合集列表 0 次":
                "PASS 未调整计时器，前一集审核中，第二集与单稿回查并行。仅 1 次单稿详情、1 次增量首屏、0 次合集列表");
        }else{
            Write(panel,"nextAfterReceipt",DateTimeOffset.UtcNow.AddMinutes(-1));
            await Invoke(panel,"CheckLocal",true,true);
        }
        Console.WriteLine($"{scenario} {Text("status")} {Text("result")} {Text("automaticHint")} {Read<TextBlock>(queue,"summary").Text} {Read<TextBlock>(queue,"excluded").Text}");
        var rows=db.NativePosts(99);
        Assert(permit.Accepted==2&&fixture.Created==1&&fixture.Starts==2&&fixture.Submits==2&&
            rows.Length==2&&rows.Single(x=>x.Episode==2).Bvid==Code(2),"second submission");
        Assert(fixture.Added==(fixture.State==0?1:0),"unapproved join");
        if(scenario is "--next-fast" or "--next-long"){
            var active=Read<NativeCreator>(panel,"client");
            var stamp=active.Directory!.Captured;
            var preview=Read<NativeDirectoryPrefetch?>(panel,"prefetched");
            Assert(preview is {NeedsFullSync:false}&&preview.CheckedAids.SequenceEqual([1L])&&preview.CheckedGroup(72),
                preview?.Reason??"缺少单稿预读");
            await Task.Delay(1250,ct);
            await Invoke(panel,"CheckLocal",true,false);
            Assert(active.Directory?.Captured==stamp&&active.Directory.Videos.Any(v=>v.Aid==1&&v.State==(longFile?-1:-30)&&v.Reason=="审核中")&&
               fixture.SingleReviews==(longFile?2:1)&&fixture.ArchivePages-archives==1&&fixture.SeasonLists==lists&&
               Read<NativeDirectoryPrefetch?>(panel,"prefetched")==null,"单稿回查未合并或额外全查");
            Console.WriteLine("PASS 受理后自动接续时单稿回查已合并，未更新全量时间、未额外翻页、未重复投稿");
        }else await Invoke(panel,"CheckLocal",true,false);
        Assert(fixture.Submits==2&&fixture.Starts==2&&Read<DataGrid>(panel,"journal").Items.Count==2,"receipt");
        Console.WriteLine($"PASS {scenario} 首集状态 {fixture.State}，第2话受理、两条回执、一次建集");
    }
}
