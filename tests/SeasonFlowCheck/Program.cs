using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static partial class Program {
    const string Show="测试番季",Title="测试番季 周三更新",Cover="https://archive.biliimg.com/bfs/archive/season.jpg";
    static string Label(int n)=>$"第{n}话【{Show}】【简中字幕】";
    static string Code(int n)=>"BV"+n.ToString("D10");
    static void Assert(bool condition,string label){
        if(!condition)throw new Exception(label);
    }
    static void Reject(Action action){
        try{action();}catch(InvalidDataException){return;}
        throw new Exception("expected rejection");
    }
    sealed class Profile:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="offline-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed partial class Fixture:HttpMessageHandler,IBangumiSynopsis {
        public Task<string> LookupAsync(int subject,int? episode,CancellationToken token){
            token.ThrowIfCancellationRequested();
            Assert(subject==(NewAccount?123456:100),"exact Bangumi subject");
            if(episode!=null)Assert(episode==SubmitEpisode,"exact Bangumi episode");
            if(FailSynopsis&&episode==2)throw new EpisodeSynopsisException(EpisodeSynopsisProblem.Network){Subject=subject};
            return Task.FromResult(episode==null?"本季简介":$"本季第{episode}话简介");
        }
        public int State=-30,Created,Added,Sorted;
        public int ArchivePages,SeasonLists,SingleReviews;
        public readonly TaskCompletionSource SecondTransfer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FirstReview=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource SecondRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Overlap=false;
        public bool DetailedState=false;
        public bool FailSynopsis=false;
        public bool LimitedState=false;
        public bool DelayedSeason;
        public int UnstableReads;
        public int[] Episodes=[];
        public bool Visible;
        public bool NewAccount;
        public int SubmitEpisode=1;
        public bool FirstOnly=false;
        public bool BadCid;
        public bool DelayOrder;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token){
            if(ReverseMode&&await ReverseRequest(r,token) is {} response)return response;
            var path=r.RequestUri!.AbsolutePath;
            if(path=="/x/web/archives")ArchivePages++;
            if(path=="/x2/creative/web/seasons")SeasonLists++;
            var season=new{id=72,title=Title,state=0,desc="本季简介",cover=Cover,mid=99,epCount=Episodes.Length};
            var section=new{id=8,type=1,seasonId=72,title="正片",epCount=Episodes.Length};
            var episodes=Episodes.Select(n=>new{id=100+n,aid=n,sectionId=8,title=Label(n)}).ToArray();
            var archive=Visible?(FirstOnly?new[]{1}:new[]{1,2,3}):NewAccount?Array.Empty<int>():new[]{3};
            object data;
            switch(path){
                case "/x/vupre/web/archive/view":
                    Assert(r.RequestUri.Query.Contains(Code(1)),"只查第 1 集");
                    SingleReviews++;
                    FirstReview.TrySetResult();
                    if(Overlap&&SingleReviews==2){State=-1;SecondRead.TrySetResult();}
                    if(Overlap)await SecondTransfer.Task.WaitAsync(TimeSpan.FromSeconds(12),token);
                    data=new{archive=new{mid=99,aid=1,bvid=Code(1),title=Label(1),state=State,
                        state_desc=State switch{0=>"开放浏览",-2=>"退回仅自见",_=>"审核中"},tid=27},
                        videos=new[]{new{cid=501}}};
                    break;
                case "/preupload":
                case "/x/vu/web/add/v3":
                case "/mock/episode.mp4":return await PublishRequest(r,token);
                case "/x/web-interface/nav":data=new{isLogin=true,mid=99,uname="test"};break;
                case "/x/vupre/web/archive/pre":data=new{typelist=new[]{new{id=1,name="动画",children=new[]{new{id=27,name="综合动画"}}}}};break;
                case "/x/vupre/web/archive/human/type2/list":data=new{type_list=new[]{new{id=127,name="动画"}}};break;
                case "/x/web/archives":data=new{page=new{count=archive.Length},arc_audits=archive.Select(n=>
                    new{Archive=new{mid=99,aid=n,bvid=Code(n),title=n==3?"无关作品":Label(n),state=n==1?State:0,
                        state_desc=LimitedState&&n==1?"稿件流量受影响":(Overlap||DetailedState)&&n==1?"审核中":""}})};break;
                case "/x2/creative/web/seasons":data=new{total=Created,seasons=new[]{new{season}}.Take(Created)};break;
                case "/x2/creative/web/season":
                    if(DelayedSeason&&Created==1&&UnstableReads<2){
                        UnstableReads++;
                        data=new{season=new {id=72,mid=99,title=Title,state=-1,cover="",desc=""}};
                    }else data=new{season,sections=new{sections=new[]{new{section,episodes}}}};
                    break;
                case "/x2/creative/web/season/section":data=new{section,episodes=new{episodes}};break;
                case "/x/web-interface/view":{
                    int aid=int.Parse(System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query)["aid"]!);
                    Assert(aid==1||aid==2&&Episodes.Contains(aid),"only query this receipt or a confirmed season member");
                    data=new{aid,bvid=Code(aid),title=Label(aid),owner=new{mid=99},cid=500+aid,pages=new[]{new{cid=(BadCid?501:500)+aid}}};
                    break;
                }
                case "/x/vu/web/cover/up":
                    var form=WebUtility.UrlDecode(await r.Content!.ReadAsStringAsync(token));
                    Assert(form.Contains("cover=data:image/jpeg;base64,")&&form.Contains("csrf=offline-only"),"cover");
                    if(Created==0)data=new{url=Cover};
                    else{
#if UI_HANDOFF
                        await CaptureSelection();
#endif
                        Assert(form.Contains(Convert.ToBase64String(Artwork)),"selected video image");
                        data=new{url=VideoCover};Images++;
                    }
                    break;
                default:
                    Assert(r.Method==HttpMethod.Post,"method");
                    var body=JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(token));
                    if(path.EndsWith("/season/add")){
                        Assert(body.GetProperty("title").GetString()==Title&&body.GetProperty("desc").GetString()=="本季简介"&&
                            body.GetProperty("cover").GetString()==Cover&&body.GetProperty("season_price").GetInt32()==0&&
                            body.GetProperty("isEnd").GetInt32()==0&&++Created==1,"create");
                        data=72;
                    }else if(path.EndsWith("/section/episodes/add")){
                        var row=body.GetProperty("episodes")[0];
                        Assert(State==0&&body.GetProperty("sectionId").GetInt32()==8&&row.GetProperty("aid").GetInt32()==1&&
                            row.GetProperty("cid").GetInt32()==501&&!row.GetProperty("limited_free").GetBoolean()&&
                            row.GetProperty("member_first").GetInt32()==0&&++Added==1,"membership");
                        Episodes=[..Episodes,1];data=new{};
                    }else if(path.EndsWith("/section/edit")){
                        var order=body.GetProperty("sorts").EnumerateArray().ToArray();
                        Assert(++Sorted==1&&order.Select(x=>x.GetProperty("id").GetInt32()).SequenceEqual([101,102])&&
                            order.Select(x=>x.GetProperty("sort").GetInt32()).SequenceEqual([1,2]),"order");
                        if(DelayOrder)throw new HttpRequestException("模拟排序响应丢失");
                        Episodes=[1,2];data=new{};
                    }else throw new Exception(path);
                    break;
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }
    static async Task Main(string[] args){
        if(args is ["--publish-quality",var qualityEncoder]){
            await PublishQuality(Path.GetFullPath(qualityEncoder));return;
        }
        if(args is ["--reverse",var reverseEncoder]){
            await Reverse(Path.GetFullPath(reverseEncoder));return;
        }
        if(args is ["--handoff-file",var tool,var input,var ending]){
            await Handoff(Path.GetFullPath(tool),false,Path.GetFullPath(input),Path.GetFullPath(ending));return;
        }
        if(args is ["--handoff" or "--handoff-disconnect",var encoder]){
            await Handoff(Path.GetFullPath(encoder),args[0]=="--handoff-disconnect");return;
        }
        var folder=Directory.CreateTempSubdirectory("xuji-season-check-").FullName;
        RuntimePaths.TestDirectory=folder;
        var file=Path.Combine(folder,"video.mp4");
        if(args.Length>0)File.Copy(args[0],file,false);
        else using(var media=File.Create(file))media.SetLength(1024*1024+1);
        try{await Run(args,folder,file);}
        finally{File.Delete(file);}
    }
    static async Task Run(string[] args,string folder,string file){
        var path=Path.Combine(folder,"test.db");
        using var db=new Store(path);
        db.UpsertLibraryShow("test",Show,Show,[],"");
        db.SaveBangumiCalendar([new(100,Show,Show,3,2026)]);
        db.BindBangumi("test",100);
        var candidate=db.UnboundSeasons().Single();
        Assert(candidate.Title==Title,"schedule");
        foreach(var permission in new[]{"tracking","download","upload"}){
            Reject(()=>db.GuardSeasonPermission(candidate));
            db.SetPermission("test",permission,true);
        }
        db.GuardSeasonPermission(candidate);
        var prior=new CreatorDirectory(DateTimeOffset.UtcNow,[],[],1);
        if(args.Length>1)Artwork=File.ReadAllBytes(args[1]);
        var raw=new CreatorQueueItem(1,"",Show,1,Label(1),file,"done","pending",false,false,false,false,null,true);
        var item=raw with{Fresh=new(path,"test",100,1,1,1,"mock",raw,"简中")};
        Assert(NativeCreator.FirstSeasonTarget(prior,candidate,item)==null,"new");
        var empty=new DirectorySeason(72,Title,0,0,[],true);
        var present=prior with{Seasons=[empty]};
        Assert(NativeCreator.FirstSeasonTarget(present,candidate,item)==empty,"reuse");
        Reject(()=>NativeCreator.FirstSeasonTarget(prior,candidate,raw));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior,candidate,item with{Fresh=item.Fresh! with{Caption="繁中"}}));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior,candidate,item with{Fresh=item.Fresh! with{Subject=101}}));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior with{Captured=prior.Captured.AddDays(-1)},candidate,item));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior with{Seasons=[empty,empty with{Id=73}]},candidate,item));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior with{Videos=[new(1,Code(1),Label(1),-2,"")]},candidate,item));
        Reject(()=>NativeCreator.FirstSeasonTarget(prior with{Seasons=[empty with{State=-100}]},candidate,item));
        db.ReserveSeason(98,candidate,true);
        Reject(()=>db.ReserveSeason(98,candidate,true));
        db.RecordSeasonResult(98,candidate,new SeasonResult(83,candidate.Title,"本季简介","season.jpg"));
        using(var freshStore=new Store(path)){
            Assert(freshStore.PendingSeasonResult(98,candidate) is {Id:83,Cover:"season.jpg"},"receipt lost after reopen");
            Reject(()=>freshStore.BindNewSeason(candidate,82,98));
        }
        NativeOrder.RequireEmpty(JsonSerializer.SerializeToElement(new{section=new{epCount=0},episodes=new{episodes=Array.Empty<int>()}}));
        Reject(()=>NativeOrder.RequireEmpty(JsonSerializer.SerializeToElement(new{section=new{epCount=1}})));
        Console.WriteLine("PASS 开关、更新日、字幕与条目、空集复用、相同/异常合集、重复稿、超时、未决写入、嵌套空小节");
        var fixture=new Fixture{DelayedSeason=true};
        using var creator=new NativeCreator(fixture,fixture);
        await creator.RestoreRemembered(new Profile(),default);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var control=db.Control();
        await creator.Sync(null,default);
        var scope=new HashSet<string>{"test"};
        int guards=0,reads=0,covers=0;
        Task<byte[]> CoverBytes(int subject,CancellationToken token){
            Assert(subject==100,"subject");
            covers++;
            return Task.FromResult<byte[]>([0xff,0xd8,0xff,1,0xff,0xd9]);
        }
        Assert(await creator.EnsureFirstSeasonAsync(path,99,scope,()=>{},(_,_,_,_)=>null,CoverBytes,default)==null&&
            covers==0&&fixture.Created==0,"waiting for file");
        var created=await creator.EnsureFirstSeasonAsync(path,99,scope,()=>guards++,(_,_,_,_)=>{reads++;return item;},CoverBytes,default);
        Assert(created==("test",72L)&&guards>=5&&reads==2&&covers==1&&db.Shows().Single().Season=="72","binding");
        Assert(fixture.Created==1&&fixture.UnstableReads==2&&db.PendingSeasonResult(99,candidate)==null,"transient receipt handling");
        Console.WriteLine("PASS 合集前两次读取未稳定，第三次回读成功，仅创建一次。跨重启保留未核准编号，拒绝绑定其他同名编号。");
        Assert(control.Intent=="simulation"&&control==db.Control()&&db.Dispatch().Mode==WorkMode.Prepare,"dispatch");
        var current=await creator.Sync(null,default);
        await creator.LoadCategories(default);
        Assert(creator.Categories is [{Tid:27,ModernId:127}]&&current.Seasons is [{Id:72,Count:0,Complete:true}],"sync empty");
        Console.WriteLine("PASS Prepare 批次、空合集同步与分区重读");
        Console.WriteLine("PASS 模拟封面上传、合集创建、回读和绑定");
        await CheckRetiredQueue(creator,fixture,db,path,raw with{Collection="72"});
        // Isolate order reconciliation from the GPU-driven positive submission cases in Handoff.
        var draft=new NativePost(99,72,1,Label(1),new string('A',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(draft);
        var post=db.AdvancePost(draft,"已受理",1,Code(1));
        await Review(creator,fixture,db,path,post);
        await DelayedOrderCheck(folder);
    }
    static async Task DelayedOrderCheck(string folder){
        string path=Path.Combine(folder,"delayed.db");
        using var db=new Store(path);
        db.UpsertLibraryShow("test",Show,Show,[],"72");
        db.SaveBangumiCalendar([new(100,Show,Show,3,2026)]);
        db.BindBangumi("test",100);
        foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission("test",permission,true);
        var fixture=new Fixture{State=0,Visible=true,Created=1,Episodes=[2,1],DelayOrder=true};
        using var client=new NativeCreator(fixture,fixture);
        await client.RestoreRemembered(new Profile(),default);
        await client.Sync(null,default);
        foreach(int episode in new[]{2,1}){
            var draft=new NativePost(99,72,episode,Label(episode),new string((char)('A'+episode),64),0,"","传输中",DateTimeOffset.UtcNow);
            db.ClaimPost(draft);
            db.AdvancePost(draft,episode==2?"等待排序":"入集待核",episode,Code(episode));
        }
        NativePost Row(int ep)=>db.NativePosts(99).Single(x=>x.Episode==ep);
        void Age(){
            using var sql=new SqliteConnection("Data Source="+path);
            sql.Open();using var q=sql.CreateCommand();
            q.CommandText="UPDATE native_posts SET updated=$t WHERE uid=99 AND season=72";
            q.Parameters.AddWithValue("$t",DateTimeOffset.UtcNow.AddMinutes(-8).ToString("O"));
            Assert(q.ExecuteNonQuery()==2,"two trial receipts");
        }
        Age();
        await client.Reconcile(path,Row(2),default);
        Assert(fixture.Sorted==0,"unconfirmed sibling membership blocks sort");
        await client.Reconcile(path,Row(1),default);
        Assert(fixture.Added==0&&fixture.Sorted==0&&Row(1).Stage=="等待排序"&&Row(1).Updated>DateTimeOffset.UtcNow.AddMinutes(-1),
            "delayed admission independently confirmed without duplicate add");
        Console.WriteLine("PASS 未确认入集阻断核序，新集独立回读后不重置旧集等待时间");
        string marker=path+".order-99-72.pending";
        File.WriteAllText(marker,"模拟手动排序待核");
        await client.Reconcile(path,Row(2),default);
        Assert(fixture.Sorted==0&&Row(2).Stage=="等待排序","manual pending order");
        File.Delete(marker);
        var prior=db.CollectionReceipts(Row(2));
        try{await client.Reconcile(path,Row(2),default);throw new Exception("expected disconnected response");}
        catch(HttpRequestException ex)when(ex.Message=="模拟排序响应丢失"){}
        Assert(fixture.Sorted==1&&Row(2).Stage=="排序待核","lost response");
        Assert(db.ReserveCollectionOrder(Row(1),prior)==null,"stale concurrent sibling reservation");
        using(var reopened=new Store(path)){
            foreach(var post in reopened.NativePosts(99))await client.Reconcile(path,post,default);
        }
        Assert(fixture.Sorted==1&&Row(2).Stage=="排序待核"&&Row(1).Stage=="等待排序","must not retry via sibling");
        fixture.Episodes=[1,2];
        await client.Sync(null,default);
        foreach(int ep in new[]{2,1})await client.Reconcile(path,Row(ep),default);
        Assert(fixture.Sorted==1&&db.NativePosts(99).All(p=>p.Stage=="已公开入集并核序"),"confirmed order must not restart wait");
        Console.WriteLine("PASS 手动排序待核阻断、模拟响应丢失、重开与并发旧快照不再写，回读确认后同轮完成两集");
    }
    static async Task Review(NativeCreator creator,Fixture fixture,Store db,string path,NativePost post){
        fixture.Visible=true;fixture.Episodes=[2];
        await creator.Sync(null,default);
        await creator.Reconcile(path,post,default);
        Assert(fixture.Added==0,"pending");
        fixture.State=0;fixture.BadCid=true;
        await creator.Sync(null,default);
        await creator.Reconcile(path,post,default);
        Assert(fixture.Added==0,"cid");
        fixture.BadCid=false;
        var added=await creator.Reconcile(path,post,default);
        Assert(fixture.Added==1&&db.NativePosts(99).Single().Stage=="等待排序",added);
        await creator.Sync(null,default);
        var sorted=await creator.Reconcile(path,db.NativePosts(99).Single(),default);
        Assert(fixture.Sorted==1&&db.NativePosts(99).Single().Stage=="已公开入集并核序",sorted);
        await creator.Reconcile(path,db.NativePosts(99).Single(),default);
        Assert(fixture.Added==1&&fixture.Sorted==1,"unexpected repeat");
        Console.WriteLine("PASS 未审拦截、CID 不符、已审入集后独立回读立即核序、按小节成员 ID 排序、回读与幂等");
    }
}
