using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static partial class Program {
    sealed partial class Fixture {
        internal bool ReverseMode;
        internal List<int> Accepted=[];
        static int MemberId(int ep)=>ep==1?904:517;
        internal async Task<HttpResponseMessage?> ReverseRequest(HttpRequestMessage request,CancellationToken ct){
            var path=request.RequestUri!.AbsolutePath;
            object data;
            var season=new{id=72,title=Title,state=0,desc="本季简介",cover=Cover,mid=99,epCount=Episodes.Length};
            var section=new{id=8,type=1,seasonId=72,title="正片",epCount=Episodes.Length};
            var episodes=Episodes.Select(n=>new{id=MemberId(n),aid=n,sectionId=8,title=Label(n)}).ToArray();
            switch(path){
                case "/x/vu/web/add/v3":
                    var answer=await PublishRequest(request,ct);
                    Assert(SubmitEpisode==2-Accepted.Count&&Submits==Accepted.Count+1,"unexpected submission order");
                    Accepted.Add(SubmitEpisode);State=-30;
                    return answer;
                case "/x/web/archives":
                    data=new{page=new{count=Accepted.Count},arc_audits=Accepted.Select(n=>new{
                        Archive=new{mid=99,aid=n,bvid=Code(n),title=Label(n),state=n==Accepted[^1]?State:0}})};
                    break;
                case "/x/web-interface/view":
                    int aid=int.Parse(System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["aid"]!);
                    Assert((aid==Accepted[^1]||Accepted.Contains(aid)&&Episodes.Contains(aid))&&State==0,"public view");
                    data=new{aid,bvid=Code(aid),title=Label(aid),owner=new{mid=99},cid=500+aid,pages=new[]{new{cid=500+aid}}};
                    break;
                case "/x2/creative/web/season":
                    data=new{season,sections=new{sections=new[]{new{section,episodes}}}};
                    break;
                case "/x2/creative/web/season/section":
                    data=new{section,episodes=new{episodes}};
                    break;
                case "/x2/creative/web/season/section/episodes/add":
                case "/x2/creative/web/season/section/edit":
                    Assert(request.Method==HttpMethod.Post&&State==0,"only public members");
                    var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
                    if(path.EndsWith("add")){
                        var e=body.GetProperty("episodes").EnumerateArray().Single();
                        var ep=Accepted[^1];
                        Assert(body.GetProperty("sectionId").GetInt32()==8&&e.GetProperty("aid").GetInt32()==ep&&
                            e.GetProperty("title").GetString()==Label(ep)&&e.GetProperty("cid").GetInt32()==500+ep&&
                            e.GetProperty("charging_pay").GetInt32()==0&&e.GetProperty("member_first").GetInt32()==0&&
                            !e.GetProperty("limited_free").GetBoolean()&&!Episodes.Contains(ep)&&++Added==Accepted.Count,"join payload");
                        Episodes=[..Episodes,ep];
                    }else{
                        var sec=body.GetProperty("section");
                        var sorts=body.GetProperty("sorts").EnumerateArray().ToArray();
                        Assert(++Sorted==1&&Episodes.SequenceEqual([2,1])&&sec.GetProperty("id").GetInt32()==8&&
                            sec.GetProperty("seasonId").GetInt32()==72&&sec.GetProperty("title").GetString()=="正片"&&
                            sorts.Select(s=>s.GetProperty("sort").GetInt32()).SequenceEqual([1,2])&&
                            sorts.Select(s=>s.GetProperty("id").GetInt32()).SequenceEqual([904,517]),"order by member id");
                        Episodes=sorts.Select(s=>Episodes.Single(n=>MemberId(n)==s.GetProperty("id").GetInt32())).ToArray();
                    }
                    data=new{};
                    break;
                default:return null;
            }
            return Answer(new{code=0,data});
        }
    }

    static async Task Reverse(string ffmpeg){
        var folder=Directory.CreateTempSubdirectory("Xuji-Reverse-").FullName;
        RuntimePaths.TestDirectory=folder;
        Console.WriteLine(folder);
        var path=RuntimePaths.Database;
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct=timeout.Token;
        async Task<string> Clip(int n){
            var file=Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"media")).FullName,$"clip-{n}.mp4");
            await MediaEngine.Run(ffmpeg,["-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=25",
                "-f","lavfi","-i",$"sine=frequency={330+n*220}:sample_rate=48000","-t",(5+n).ToString(),"-pix_fmt","yuv420p",
                ..NvencPipeline.Encode(19),"-c:a","aac",file],ct);
            return file;
        }
        var tail=await Clip(0);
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
        var gen=db.Control().Generation;
        var fixture=new Fixture{NewAccount=true,ReverseMode=true};
        using var client=new NativeCreator(fixture,fixture);
        await client.RestoreRemembered(new Profile(),ct);
        var current=await client.Sync(null,ct);
        await client.LoadCategories(ct);
        Assert(current.Videos.Length==0&&current.Seasons.Length==0&&current.Pages==1,"new account");
        var slot=NativeAutoSlot.Arm(db,99,client.Categories.Single(),true,DateTimeOffset.UtcNow,continuous:true);
        void Guard()=>Assert(slot.SameScope(db,99,DateTimeOffset.UtcNow),"scope");
        var hit=db.SourceCandidates(show,1).Single();
        var hashes=new Dictionary<int,string>();
        foreach(int ep in new[]{1,2}){
            var file=await Clip(ep);
            var page="<html><body><h1>测试番季</h1>"+string.Concat(Enumerable.Range(1,ep).Select(n=>
                $"<a href=\"/vodplay/Guard36-1-{8+n}.html\">第{n}话</a>"))+"</body></html>";
            await db.RefreshOnlineEpisodesCoreAsync(hit,true,new WatchEndpoint(page,null),ct,gen);
            var route=db.SourceRoutes(show,1).Single(x=>x.Episode==ep);
            var all=Enumerable.Range(1,ep).ToArray();
            db.SaveProof(db.Shows().Single(),1,entry.Id,all.Select(n=>new CalendarEpisode(n,n,n==1?"2025-01-01":"2025-01-08")).ToArray(),
                [new(route.Provider,"匹配","完成",ep){Numbers=all,Selected=all,ExactTitle=route.Title,Line=route.Line}]);
            int count=0;
            Task<PlayMedia> Resolve(PlayPageRequest r,CancellationToken token){
                Assert(++count==1&&r.Page.AbsolutePath==$"/vodplay/Guard36-1-{8+ep}.html","playback route");
                return Task.FromResult(new PlayMedia(new Uri($"https://example.com/episode{ep}.mp4"),"GET"));
            }
            var report=await db.WatchDownloadCore(tail,Resolve,ct,()=>new WatchEndpoint(page,file),(_,_)=>Task.FromResult(page));
            Assert(count==1&&db.Intakes().Count==ep&&await db.ProcessIntake(ct,gen),report);
            var job=db.Intakes().Single(x=>x.Episode==ep);
            Assert(job.State=="ready"&&db.WatchPlayVerified(job,route,entry.Id)&&db.PreferencesForRender(job.RenderId).Route==RenderRoute.Nvenc,"verified route");
            Assert(await RenderQueueRunner.RunOne(path,ct,gen),"render");
            var render=db.RenderJobs().Single(x=>x.Id==job.RenderId);
            Assert(render.State=="completed"&&new FileInfo(job.Output).Length>1048576,render.Error);
            var proof=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence)!;
            Assert(proof.Route==RenderRoute.Nvenc&&proof.RouteDetail.Contains("NVENC"),"hardware proof");
            hashes.Add(ep,MediaEngine.Hash(job.Output));
            Console.WriteLine($"PASS E{ep} {proof.RouteDetail} {new FileInfo(job.Output).Length} bytes");
        }
        Assert(hashes[1]!=hashes[2]&&db.FirstSeasonItem(show,99,ct)?.FreshSha256==hashes[2]&&
            db.FirstSeasonItem(show,99,ct,ascending:true)?.FreshSha256==hashes[1],"two selectable proofs");
        int checks=0;
        var created=await client.EnsureFirstSeasonAsync(path,99,slot.Pending,Guard,(store,key,uid,token)=>{
            var item=store.FirstSeasonItem(key,uid,token);
            Assert(item?.Episode==2&&item.FreshSha256==hashes[2],"newest on both checks");checks++;
            return item;
        },(subject,token)=>{
            Assert(subject==entry.Id,"cover subject");
            return Task.FromResult<byte[]>([0xff,0xd8,0xff,1,0xff,0xd9]);
        },ct);
        Assert(created==(show,72L)&&checks>=2&&fixture.Created==1,"new season");
        slot.Bound(db,99,show,72,DateTimeOffset.UtcNow);
        Guard();
        current=await client.Sync(null,ct);
        await client.LoadCategories(ct);
        Assert(current.Seasons is [{Id:72,Count:0,Complete:true}],"new season readback");
        Console.WriteLine("PASS 无合集、两份可选成片，默认第 2 话、升序第 1 话，二次核实建集一次");
#if UI_HANDOFF
        if(scenario=="--manual"){
            await ManualChoice(db,client,fixture,slot,current,ct);
            return;
        }
#endif
        CreatorPick Pick(Store store){
            var snapshot=NativeLibraryQueue.Build(store,current,99,ct).Snapshot;
            return CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
                directory:current,cancellation:ct,byCollection:NativeAlias.Index(store),receipts:store.NativePosts(99));
        }
        foreach(int ep in new[]{2,1}){
            var pick=Pick(db);
            var item=pick.Next??throw new Exception("pick: "+string.Join(",",pick.Excluded));
            Assert(pick.Eligible==ep&&item.Episode==ep&&item.Title==Label(ep)&&item.FreshSha256==hashes[ep]&&slot.Includes(item),"wrong episode");
            var category=client.Categories.Single();
            Artwork=(await VideoCoverFrames.SampleAsync(ffmpeg,item.File,ct))[0].Jpeg;
            using var source=File.OpenRead(item.File);
            fixture.Source=source;fixture.SubmitEpisode=ep;
            slot.Take(db,99,item,category,DateTimeOffset.UtcNow);
            var post=await client.PrepareSubmission(item,category,hashes[ep],true,"").SubmitAsync(path,new Progress<NativeProgress>(),ct,Artwork);
            slot.Complete(db,post);
            Assert(post.Aid==ep&&post.Bvid==Code(ep)&&post.Sha256==hashes[ep]&&post.Stage=="已受理"&&
                fixture.Submits==3-ep&&fixture.Merged&&fixture.Images==fixture.Submits,"receipt");
            current=await client.Sync(null,ct);
            await client.Reconcile(path,post,ct,slot);
            Assert(fixture.Added==2-ep,"premature join");
            fixture.State=0;
            current=await client.Sync(null,ct);
            var joined=await client.Reconcile(path,post,ct,slot);
            Assert(fixture.Added==3-ep&&db.NativePosts(99).Single(x=>x.Aid==ep).Stage=="等待排序",joined);
            current=await client.Sync(null,ct);
            await client.LoadCategories(ct);
            Assert(current.Seasons.Single().Members.SequenceEqual(fixture.Accepted.Select(n=>(long)n)),"append order");
            Console.WriteLine($"PASS E{ep} 自制 27/127、对应单集简介、封面、分片、回执、未审拦截、已审入集 [{string.Join(",",fixture.Episodes)}]");
        }
        Assert(fixture.Episodes.SequenceEqual([2,1])&&Pick(db).Next==null,"reverse order");
        using(var sql=new SqliteConnection("Data Source="+path)){
            sql.Open();using var q=sql.CreateCommand();
            q.CommandText="UPDATE native_posts SET updated=$t WHERE uid=99 AND season=72 AND ep=2 AND stage='等待排序'";
            q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.AddMinutes(-9).ToString("O"));
            Assert(q.ExecuteNonQuery()==1,"staggered admission");
        }
        Assert(fixture.Sorted==0&&db.NativePosts(99).All(x=>x.Stage=="等待排序"),"both admissions verified before independent sort");
        Console.WriteLine("PASS E2 入集九分钟、E1 刚入集，独立回读即可核序，不重置等待时间");
        foreach(int ep in new[]{1,2}){
            var row=db.NativePosts(99).Single(x=>x.Episode==ep);
            var result=await client.Reconcile(path,row,ct,slot);
            current=await client.Sync(null,ct);
            Assert(current.Seasons.Single().Members.SequenceEqual([1L,2L])&&db.NativePosts(99).Single(x=>x.Episode==ep).Stage=="已公开入集并核序",result);
        }
        using var reopened=new Store(path);
        foreach(var post in reopened.NativePosts(99))await client.Reconcile(path,post,ct,slot);
        Assert(Pick(reopened).Next==null&&fixture.Sorted==1&&fixture.Starts==2&&fixture.Submits==2&&fixture.Added==2&&
            fixture.Created==1&&slot.Accepted==2&&fixture.Accepted.SequenceEqual([2,1]),"unexpected repeat");
        db.Stop();
        Console.WriteLine("PASS 模拟等待六分钟，成员 ID 904、517，回读 [1,2]，重开库核实 1 次建集、2 次投稿、2 次入集、1 次排序");
    }
}
