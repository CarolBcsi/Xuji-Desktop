using System.Net;
using Xuji.Core;

static partial class Program {
    sealed class WatchEndpoint(string html,string? media):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            HttpContent body=media==null?new StringContent(html):new StreamContent(File.OpenRead(media));
            body.Headers.ContentType=new(media==null?"text/html":"video/mp4");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=r,Content=body});
        }
    }
    static async Task Handoff(string ffmpeg,bool drop,string? actualVideo=null,string? actualTail=null){
        var folder=Directory.CreateTempSubdirectory("Xuji-SeasonHandoff-").FullName;
        RuntimePaths.TestDirectory=folder;
        Console.WriteLine(folder);
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(actualVideo==null?5:90));
        var ct=timeout.Token;
        async Task<string> Clip(string file,int hz){
            var dest=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"media")).FullName,file+".mp4");
            await MediaEngine.Run(ffmpeg,["-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=25",
                "-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000","-t","6","-pix_fmt","yuv420p",
                ..NvencPipeline.Encode(19),"-c:a","aac",dest],ct);
            return dest;
        }
        var primary=actualVideo??await Clip("primary",440);
        var tail=actualTail??await Clip("tail",620);
        var tools=new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe"));
        var original=await tools.Probe(primary,ct);
        var ending=await tools.Probe(tail,ct);
        Console.WriteLine($"INPUT {original.Width}x{original.Height} {original.Duration:F3}s + {ending.Duration:F3}s");
        var path=RuntimePaths.Database;
        using var db=new Store(path);
        var entry=new BangumiEntry(123456,Show,Show,3,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.ConfigureEncoder(ffmpeg);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.SetPermission(show,"download",true);
        db.SetPermission(show,"upload",true);
        db.ImportSourcePage("FSDM",show,1,"""[{"title":"测试番季","link":"https://www.fsdm03.com/voddetail/Guard36.html"}]""");
        db.BindSource(db.SourceCandidates(show,1).Single(),true);
        db.StartDrill();
        var fixture=new Fixture{NewAccount=true};
        using var creator=new NativeCreator(fixture,fixture);
        await creator.RestoreRemembered(new Profile(),ct);
        var empty=await creator.Sync(null,ct);
        await creator.LoadCategories(ct);
        Assert(empty.Videos.Length==0&&empty.Seasons.Length==0&&empty.Pages==1,"empty directory");
        var slot=NativeAutoSlot.Arm(db,99,creator.Categories.Single(),true,DateTimeOffset.UtcNow,continuous:true);
        void Guard()=>Assert(slot.SameScope(db,99,DateTimeOffset.UtcNow),"batch scope");
        Guard();
        Assert(slot.Pending.SetEquals([show]),"unbound permission");
        var hit=db.SourceCandidates(show,1).Single();
        const string page="""<html><body><h1>测试番季</h1><a href="/vodplay/Guard36-1-9.html">第1话</a></body></html>""";
        await db.RefreshOnlineEpisodesCoreAsync(hit,true,new WatchEndpoint(page,null),ct,db.Control().Generation);
        var route=db.SourceRoutes(show,1).Single();
        Assert(route.Episode==1,"episode");
        int calls=0;
        Task<PlayMedia> Resolve(PlayPageRequest request,CancellationToken token){
            Assert(request.Page.AbsolutePath=="/vodplay/Guard36-1-9.html","playback route");
            calls++;
            return Task.FromResult(new PlayMedia(new Uri("https://example.com/episode.mp4"),"GET"));
        }
        Task<string> Tick()=>db.WatchDownloadCore(tail,Resolve,ct,()=>new WatchEndpoint(page,primary),(_,_)=>Task.FromResult(page));
        db.SaveProof(db.Shows().Single(),1,entry.Id,[new(1,1,"2025-01-01")],
            [new(route.Provider,"匹配","完成",1){Numbers=[1],Selected=[1],ExactTitle=route.Title,Line=route.Line}]);
        Console.WriteLine(await Tick());
        Assert(calls==1&&db.Intakes().Count==1&&!db.Intakes().Single().Bind,"download");
        Assert(await db.ProcessIntake(ct,db.Control().Generation),"intake");
        var job=db.Intakes().Single();
        Assert(job.State=="ready"&&db.WatchPlayVerified(job,route,entry.Id),job.Error);
        Assert(db.FirstSeasonItem(show,99,ct)==null,"premature creation");
        var chosen=db.PreferencesForRender(job.RenderId);
        Console.WriteLine("RENDER "+chosen.Description());
        if(actualVideo!=null)Assert(chosen.Route==RenderRoute.Nvenc,"hardware only for full episodes");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        Assert(await RenderQueueRunner.RunOne(path,ct,db.Control().Generation),"render");
        var render=db.RenderJobs().Single();
        Assert(render.State=="completed"&&new FileInfo(job.Output).Length>1048576,render.Error);
        var proof=System.Text.Json.JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
        Console.WriteLine($"RECIPE {proof.Recipe} {proof.RouteDetail} {proof.Integrity} {elapsed.Elapsed.TotalSeconds:F2}s");
        if(actualVideo!=null)Assert(proof.Route==RenderRoute.Nvenc&&proof.RouteDetail.Contains("NVENC"),"NVENC proof");
        var info=await new MediaEngine(ffmpeg,Path.Combine(Path.GetDirectoryName(ffmpeg)!,"ffprobe.exe")).Probe(job.Output,ct);
        var expected=actualVideo==null?12:original.Duration+ending.Duration;
        Assert(Math.Abs(info.Duration-expected)<(actualVideo==null?.12:.5)&&info.VideoCodec=="h264"&&info.AudioCodec=="aac",
            $"timeline {info.Duration:F3}/{expected:F3}");
        Console.WriteLine($"PASS {original.Duration:F3}s + {ending.Duration:F3}s → {info.Duration:F3} 秒 H.264 / AAC {info.Width}x{info.Height}");
        Console.WriteLine("OUTPUT "+job.Output);
        var fresh=db.FirstSeasonItem(show,99,ct)??throw new Exception("missing fresh proof");
        Assert(fresh.Episode==1&&fresh.Title==Label(1)&&fresh.File==job.Output,"fresh identity");
        Console.WriteLine($"PASS Bangumi {entry.Id} → 线路分集 → 下载 → 入库 → {info.Height}p 出片 → 首集待建 {fresh.Title}");
#if UI_HANDOFF
        await DesktopHandoff(db,creator,fixture,slot,fresh,ffmpeg,drop,ct);
#else
        var created=await creator.EnsureFirstSeasonAsync(path,99,slot.Pending,Guard,
            (store,id,user,token)=>store.FirstSeasonItem(id,user,token),
            (subject,token)=>{
                Assert(subject==entry.Id,"cover subject");
                return Task.FromResult<byte[]>([0xff,0xd8,0xff,1,0xff,0xd9]);
            },ct);
        Assert(created==(show,72L),"season creation");
        slot.Bound(db,99,show,72,DateTimeOffset.UtcNow);
        Guard();
        var current=await creator.Sync(null,ct);
        await creator.LoadCategories(ct);
        Assert(current.Videos.Length==0&&current.Seasons is [{Count:0,Id:72,Complete:true}],"empty season");
        CreatorPick Pick(){
            var snapshot=NativeLibraryQueue.Build(db,current,99,ct).Snapshot;
            return CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                directory:current,cancellation:ct,byCollection:NativeAlias.Index(db),receipts:db.NativePosts(99),ascending:true);
        }
        var pick=Pick();
        var item=pick.Next??throw new Exception("pick: "+string.Join(",",pick.Excluded));
        Assert(item.File==job.Output&&item.FreshSha256==fresh.FreshSha256&&item.Title==fresh.Title&&slot.Includes(item),"grant");
        Console.WriteLine("PASS 零稿账号 → 建集 → 绑定 → 空集回读 → 原授权重排入选");
        var frames=await VideoCoverFrames.SampleAsync(ffmpeg,item.File,ct);
        Artwork=frames[0].Jpeg;
        var category=creator.Categories.Single();
        var beforeTranslation=DateTimeOffset.UtcNow;
        slot.Take(db,99,item,category,beforeTranslation);
        slot.DeferSynopsis(db,99,item,beforeTranslation.AddMinutes(-11));
        Assert(slot.Includes(item)&&slot.Accepted==0&&!db.NativePosts(99).Any(),"translation before transfer");
        slot.Take(db,99,item,category,beforeTranslation);
        slot.DeferSynopsis(db,99,item,beforeTranslation);
        Assert(!slot.Includes(item)&&slot.SynopsisReady(item.Collection,item.Episode+1,beforeTranslation)&&
            !slot.SynopsisReady(item.Collection,item.Episode,beforeTranslation.AddMinutes(9))&&
            slot.SynopsisReady(item.Collection,item.Episode,beforeTranslation.AddMinutes(10)),"episode cooldown");
        slot.ClearExpiredSynopses(beforeTranslation.AddMinutes(11));
        Console.WriteLine("PASS 译文失败只推迟当前集，未占回执，其他集照常，冷却到期后可继续");
        slot.Take(db,99,item,category,DateTimeOffset.UtcNow);
        using var source=File.OpenRead(item.File);
        fixture.Source=source;
        var digest=item.FreshSha256!;
        var submission=creator.PrepareSubmission(item,category,digest,true,"");
        async Task RejectRepeat(){
            int uploads=fixture.Starts,posts=fixture.Submits;
            try{
                await creator.PrepareSubmission(item,category,digest,true,"")
                    .SubmitAsync(path,new Progress<NativeProgress>(),ct,Artwork);
                throw new Exception("submission replayed");
            }catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException){}
            Assert(fixture.Starts==uploads&&fixture.Submits==posts,"duplicate network transfer");
        }
        if(drop){
            fixture.Disconnect=true;
            try{
                await submission.SubmitAsync(path,new Progress<NativeProgress>(),ct,Artwork);
                throw new Exception("expected missing response");
            }catch(HttpRequestException){}
            slot.Cancel();
            using var reopened=new Store(path);
            var retry=NativeAutoSlot.Arm(reopened,99,category,true,DateTimeOffset.UtcNow,continuous:true);
            var pending=reopened.NativePosts(99).Single();
            Assert(pending.Stage=="提交待核"&&pending.Aid==0&&pending.Sha256==digest,"lost response");
            await RejectRepeat();
            var snapshot=NativeLibraryQueue.Build(reopened,current,99,ct).Snapshot;
            var repeat=CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                directory:current,cancellation:ct,byCollection:NativeAlias.Index(reopened),receipts:reopened.NativePosts(99));
            Assert(retry.Pending.Count==0&&repeat.Next==null&&fixture.Starts==1&&fixture.Submits==1,"duplicate after disconnect");
            Assert((await Tick()).Length>0&&calls==1&&db.Intakes().Count==1,"no repeat download after disconnect");
            db.Stop();
            Console.WriteLine("PASS 模拟最终提交响应丢失，重开数据库及新授权后未重复下载、创建、传输、投稿");
            return;
        }
        var post=await submission.SubmitAsync(path,new Progress<NativeProgress>(),ct,Artwork);
        slot.Complete(db,post);
        Assert(slot.Accepted==1&&post.Sha256==digest&&fixture.Submits==1&&fixture.Merged&&fixture.Images==1,"receipt");
        Assert(Pick().Next==null,"receipt suppression");
        await RejectRepeat();
        using(var reopened=new Store(path)){
            var snapshot=NativeLibraryQueue.Build(reopened,current,99,ct).Snapshot;
            var repeat=CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                directory:current,cancellation:ct,byCollection:NativeAlias.Index(reopened),receipts:reopened.NativePosts(99));
            Assert(repeat.Next==null&&slot.SameScope(reopened,99,DateTimeOffset.UtcNow),"restart duplicate");
        }
        Console.WriteLine($"PASS 候选封面 {frames.Length} 张 → 选图 {Artwork.Length} 字节 → {fixture.Parts} 片 {source.Length} 字节 → 自制投稿回执 → 数据库重开防重");
        await Review(creator,fixture,db,path,post);
        Assert((await Tick()).Length>0&&calls==1&&db.Intakes().Count==1&&fixture.Submits==1,"repeat");
        db.Stop();
        Console.WriteLine("PASS 已入集后重复调度未再次下载或投稿");
#endif
    }
}
