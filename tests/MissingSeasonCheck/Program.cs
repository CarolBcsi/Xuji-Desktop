using System.Net;
using System.Text.Json;
using Xuji.Core;

static class Program {
    const string Show="日历测试番季",Title=Show+" 周三更新",Cover="https://archive.biliimg.com/bfs/archive/recover.jpg";
    static DirectoryVideo V(int n)=>new(n,"BV"+n.ToString("D10"),$"第{n}话【{Show}】【简中字幕】",0,"");
    static void Assert(bool pass,string label){
        if(!pass)throw new Exception(label);
        Console.WriteLine("PASS "+label);
    }
    sealed class Dummy:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="mock-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class Service:HttpMessageHandler,IBangumiSynopsis {
        public int Created,Sorted,Added,OldReads,Covers;
        public Action? CancelRead;
        public int[] Members=[];
        public string Failure="";
        public Task<string> LookupAsync(int subject,int? episode,CancellationToken token)=>
            Task.FromResult(subject==101&&episode==null?"离线简介":throw new Exception("摘要身份不符"));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            var season=new{id=72,mid=99,title=Title,state=0,cover=Cover,epCount=Members.Length,desc="离线简介"};
            var section=new{id=17,seasonId=72,title="正片",type=1,epCount=Members.Length};
            var episodes=Members.Select(n=>new{id=n+100,aid=n,sectionId=17,title=V(n).Title}).ToArray();
            var uri=request.RequestUri!;
            object data;
            switch(uri.AbsolutePath){
                case "/x/web-interface/nav":data=new{isLogin=true,mid=99,uname="test"};break;
                case "/x/web/archives":
                    data=new{page=new{count=3},arc_audits=new[]{1,2,3}.Select(n=>new{Archive=new{
                        mid=99,aid=n,bvid=V(n).Bvid,title=V(n).Title,state=n==3?-2:0}})};break;
                case "/x2/creative/web/seasons":
                    int visible=Failure=="create"?0:Created;
                    data=new{total=visible,seasons=new[]{new{season}}.Take(visible)};break;
                case "/x2/creative/web/season" when uri.Query=="?id=71"&&request.Method==HttpMethod.Get:
                    OldReads++;
                    if(Failure=="limited")return new(HttpStatusCode.TooManyRequests);
                    if(Failure=="unavailable")throw new HttpRequestException();
                    if(Failure=="cancel")CancelRead!();
                    int? state=Failure switch{"present"=>0,"unknown"=>null,"restricted"=>-4,_=>-100};
                    data=new{season=new{id=Failure=="wrong-id"?73:71,mid=Failure=="wrong-owner"?98:99,
                        title=Failure switch{"renamed"=>"另一部番", "readback"=>"",_=>Title},state,epCount=0},
                        sections=new{sections=Array.Empty<object>()}};
                    break;
                case "/x2/creative/web/season" when uri.Query=="?id=72"&&Created==1:
                    if(Failure=="readback"){Failure="";throw new HttpRequestException();}
                    data=new{season,sections=new{sections=new[]{new{section,episodes}}}};break;
                case "/x2/creative/web/season/section":data=new{section,episodes=new{episodes}};break;
                case "/x/web-interface/view":
                    var id=int.Parse(uri.Query.Split('=').Last());
                    data=new{aid=id,bvid=V(id).Bvid,title=V(id).Title,owner=new{mid=99},cid=id+500,pages=new[]{new{cid=id+500}},
                        season_id=Failure=="occupied"?71:0};break;
                case "/x/vu/web/cover/up":Covers++;data=new{url=Cover};break;
                default:
                    var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
                    if(uri.AbsolutePath.EndsWith("/season/add")){
                        Assert(body.GetProperty("title").GetString()==Title&&body.GetProperty("desc").GetString()=="离线简介"&&
                            body.GetProperty("cover").GetString()==Cover&&++Created==1,"唯一创建请求使用 Bangumi 封面及简介");
                        if(Failure=="create")throw new HttpRequestException();
                        data=72;
                    }else if(uri.AbsolutePath.EndsWith("/section/episodes/add")){
                        var entry=body.GetProperty("episodes")[0];
                        int aid=entry.GetProperty("aid").GetInt32();
                        Assert(++Added==aid&&entry.GetProperty("cid").GetInt32()==aid+500&&entry.GetProperty("title").GetString()==V(aid).Title&&
                            body.GetProperty("sectionId").GetInt32()==17,"按原 AID/CID 只补回一次 "+aid);
                        Members=[aid,..Members];
                        if(Failure=="add"){Failure="";throw new HttpRequestException();}
                        data=new{};
                    }else if(uri.AbsolutePath.EndsWith("/section/edit")){
                        Assert(++Sorted==1&&body.GetProperty("sorts").EnumerateArray().Select(s=>s.GetProperty("id").GetInt32())
                            .SequenceEqual([101,102]),"使用小节条目 ID 升序");
                        Members=[1,2];data=new{};
                        if(Failure=="sort")throw new HttpRequestException();
                    }else throw new Exception("非预期模拟请求 "+uri.AbsolutePath);
                    break;
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }
    sealed record Envelope(long Uid,CreatorDirectory Snapshot);
    static async Task Main(string[] args){
        if(args is ["--preview",var seed,var current,var legacy]){
            var folder=Directory.CreateTempSubdirectory("Xuji-MissingCheck-").FullName;
            RuntimePaths.TestDirectory=folder;
            if(Path.GetFileName(seed)!="initial.db"||File.Exists(seed+"-wal"))throw new InvalidOperationException("需要独立离线初始快照");
            File.Copy(seed,RuntimePaths.Database);
            File.Copy(legacy,Path.Combine(folder,LegacyReceipts.Name));
            var envelope=JsonSerializer.Deserialize<Envelope>(File.ReadAllText(current))!;
            using(var stream=File.OpenRead(current))NativeArchiveHistory.Read(stream,envelope.Uid);
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorReports");
            var dest=Directory.CreateDirectory(Path.Combine(folder,"CreatorReports"));
            foreach(var name in NativeArchiveHistory.Reports().Where(n=>n.StartsWith(envelope.Uid+"-"))){
                NativeArchiveHistory.Load(name);
                File.Copy(Path.Combine(root,name),Path.Combine(dest.FullName,name));
            }
            using var db=new Store(RuntimePaths.Database);
            foreach(var plan in MissingSeasons.Preview(db,envelope.Uid,envelope.Snapshot)){
                Console.WriteLine(plan.Label+" · Bangumi "+plan.Subject);
                foreach(var m in plan.Members)Console.WriteLine($"{(m.Legacy?"同番回执":"历史成员")} · 第{m.Episode}话 · {m.Title}");
            }
            return;
        }
        if(args.Length!=0)throw new ArgumentException();
        foreach(var scenario in new[]{"detail","add","create","occupied","sort","readback"})await Run(scenario);
    }
    static async Task Run(string scenario){
        string folder=Directory.CreateTempSubdirectory("Xuji-SeasonReturn-").FullName;
        RuntimePaths.TestDirectory=folder;
        using var db=new Store(RuntimePaths.Database);
        db.UpsertLibraryShow("test",Show,Show,[],"71");
        db.SaveBangumiCalendar([new(101,Show,Show,3,2026)]);
        db.BindBangumi("test",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
        using var service=new Service{Failure=scenario};
        using var client=new NativeCreator(service,service);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(2));var ct=stop.Token;
        await client.RestoreRemembered(new Dummy(),ct);
        var current=await client.Sync(null,ct);
        var directory=Directory.CreateDirectory(Path.Combine(folder,"CreatorReports"));
        var prior=new CreatorDirectory(DateTimeOffset.UtcNow.AddDays(-1),[V(1),V(2),V(3)],[new(71,Title,0,3,[2,3,1],true)],1);
        void Snapshot(CreatorDirectory data)=>File.WriteAllText(Path.Combine(directory.FullName,$"99-{Guid.NewGuid():N}.json"),JsonSerializer.Serialize(new{Uid=99,Snapshot=data}));
        MissingSeasonPlan Preview(CreatorDirectory data)=>MissingSeasons.Preview(db,99,data).Single();
        var permit=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
        var active=client;
        var store=db;
        void Guard(){if(!permit.SameScope(store,99,DateTimeOffset.UtcNow))throw new Exception("授权失效");}
        Task<string?> Go()=>active.RestoreMissingAsync(RuntimePaths.Database,99,permit.Approved,Guard,
            (show,old,id)=>permit.Rebound(store,99,show,old,id,DateTimeOffset.UtcNow),
            (id,_)=>Task.FromResult<byte[]>(id==101?[255,216,255,0,255,217]:throw new Exception()),ct);
        if(scenario=="add"){
            Assert(!Preview(current).Ready,"未取得原报告不创建");
            Snapshot(prior with{Captured=prior.Captured.AddMinutes(-1),Seasons=[prior.Seasons[0] with{Complete=false}]});
            Assert(!Preview(current).Ready,"历史成员不完整不创建");
        }
        Snapshot(prior);
        var ready=Preview(current);
        Assert(ready.Ready&&ready.Count==2&&ready.Held.Length==1,"完整历史与现行目录，仅允许两条公开原稿 "+ready.Reason);
        if(scenario=="add"){
            var locked=current with{Videos=current.Videos.Select(x=>x with{State=-4,Reason="已锁定"}).ToArray()};
            var watch=Preview(locked);
            Assert(!watch.Ready&&watch.WaitingForPublic&&watch.Members.Length==0&&
                watch.Watched!.Select(m=>m.Episode).SequenceEqual([1,2,3])&&!watch.CanResume(watch),
                "启动时整部锁定，只登记原成员，不能建空合集或充当可执行计划");
            Assert(watch.CanResume(ready)&&!watch.Matches(ready)&&ready.Matches(ready),
                "仅同账号原稿恢复公开后可进入二次平台核验，不能替代本轮精确成员确认");
            var justOne=Preview(locked with{Videos=[V(1),..locked.Videos.Skip(1)]});
            Assert(justOne.Ready&&justOne.Count==1&&watch.CanResume(justOne),"原成员部分解锁时只选重新公开的原稿");
            var first=justOne.Members[0];
            foreach(var altered in new[]{first with{Aid=91},first with{Bvid="BV0000000091"},first with{Title="改名"},
                first with{Episode=2},first with{Legacy=true}})Assert(!watch.CanResume(justOne with{Members=[altered]}),
                    "启动观察不能授权另一稿、另一集、改名或外加回执");
            Assert(!watch.CanResume(justOne with{Subject=111})&&!watch.CanResume(justOne with{OldId=700})&&
                !watch.CanResume(justOne with{CurrentId=799})&&!watch.CanResume(justOne with{Title="新番"})&&
                !watch.CanResume(justOne with{Members=[first,first]}),"绑定或目标变化、同集重复不接续");
            var collision=current with{Videos=[..current.Videos,V(8) with{Title=V(1).Title}]};
            Assert(Preview(collision).Members.All(v=>v.Episode!=1),"当前目录同集有另一条公开原稿时禁止自动取舍");
            Assert(!Preview(locked with{Pages=2}).WaitingForPublic&&
                !Preview(locked with{Seasons=[new(123,Title,0,0,[],true)]}).WaitingForPublic&&
                !Preview(locked with{Videos=[]}).WaitingForPublic&&!MissingSeasons.Preview(db,98,locked).Single().WaitingForPublic,
                "缺页、同名合集、原稿未见和换号不建立观察授权");
            var file=Path.Combine(folder,LegacyReceipts.Name);
            LegacyReceipt receipt=new(4,V(4).Bvid,V(4).Title,Show,4);
            File.WriteAllText(file,JsonSerializer.Serialize(new[]{receipt}));
            var plus=current with{Videos=[..current.Videos,V(4)]};
            Assert(Preview(plus).Receipts==1&&Preview(plus).Count==3,"唯一同番公开回执单列");
            Assert(Preview(plus with{Videos=[..plus.Videos,V(5) with{Title=V(4).Title}]}).Receipts==0,"同集多稿不收");
            File.WriteAllText(file,JsonSerializer.Serialize(new[]{receipt with{Collection=27}}));
            Assert(Preview(plus).Receipts==0,"回执指向另一合集不收");
            Assert(!Preview(current with{Pages=2}).Ready,"当前缺页");
            Assert(!Preview(current with{Seasons=[new(888,"无关",0,1,[],false)]}).Ready,"他集成员未同步");
            Assert(!Preview(current with{Seasons=[new(999,Title,0,0,[],true)]}).Ready,"同名合集");
            Assert(!Preview(current with{Seasons=[new(888,"无关",0,2,[1,2],true)]}).Ready,"已进其他合集");
            Assert(!Preview(current with{Videos=[V(1) with{Title=Show},V(2) with{Bvid=V(4).Bvid}]}).Ready,"标题或 BV 变化");
            Assert(!MissingSeasons.Preview(db,98,current).Single().Ready,"不同账号");
            db.SetPermission("test","upload",false);
            Assert(!Preview(current).Ready,"暂停授权");
            db.SetPermission("test","upload",true);
        }
        if(scenario=="detail"){
            service.CancelRead=stop.Cancel;
            foreach(string reason in new[]{"present","unknown","restricted","renamed","wrong-id","wrong-owner","limited","unavailable","cancel"}){
                service.Failure=reason;
                int reads=service.OldReads;
                try{
                    var result=await Go();
                    if(result!=null||reason is not ("present" or "unknown" or "restricted" or "renamed"))
                        throw new Exception("旧合集详情未阻断 "+reason);
                }catch(InvalidDataException ex)when(reason is "wrong-id" or "wrong-owner"||reason=="limited"&&NativeCreator.RequiresPause(ex)){}
                catch(HttpRequestException)when(reason=="unavailable"){}
                catch(OperationCanceledException)when(reason=="cancel"&&ct.IsCancellationRequested){}
                Assert(service.OldReads==reads+1&&service.Created==0&&service.Covers==0&&service.Added==0&&service.Sorted==0&&
                    db.ReadReturn(99,"test")==null&&db.Shows().Single().Season=="71","只读复查旧编号，禁止重建 "+reason);
            }
        }else if(scenario=="occupied"){
            var removed=new ExistingDuplicate(71,Title,1,1,1,V(1).Bvid,V(1).Title,"公开","","","");
            db.RecordSeasonRemoval(99,removed,100,17,101,false);
            Assert(Preview(current).Members is [{Episode:2}],"已确认手动移出的稿件不补回");
            Assert(await Go()==null&&service.Created==0,"公开接口仍显示原合集，禁止重建");
        }else{
            try{await Go();throw new Exception("应模拟断线");}catch(HttpRequestException){}
            Assert(service.OldReads==1&&service.Created==1&&service.Covers==1,"明确已解散后只创建一次 "+scenario);
            using var reopened=new Store(RuntimePaths.Database);
            using var restarted=new NativeCreator(service,service);
            active=restarted;store=reopened;
            await active.RestoreRemembered(new Dummy(),ct);
            permit=NativeAutoSlot.Arm(store,99,null,true,DateTimeOffset.UtcNow,true);
            await active.Sync(null,ct);
            if(scenario is "add" or "sort" or "readback"){
                if(scenario=="readback")
                    Assert(store.ReadReturn(99,"test")?.Target==72&&store.Shows().Single().Season=="71","创建后回读中断，重启保留新编号和原绑定");
                else Assert(store.Shows().Single().Season=="72"&&permit.HasCollection(72),"重绑后更新正式授权范围");
                if(scenario=="sort"){
                    var latest=active.Directory!;
                    Assert(!Preview(latest with{Seasons=[new(72,Title,0,1,[1],true)]}).Ready,"已确认成员后来被移出不补回");
                }
                var result=await Go();
                Assert(result!=null&&service.Created==1&&service.Added==2&&service.Sorted==1&&
                    service.Members.SequenceEqual([1,2])&&store.ReadReturn(99,"test")==null&&store.Shows().Single().Season=="72",
                    (scenario switch{"sort"=>"排序","readback"=>"创建回读",_=>"入集"})+"中断后重启并接续");
                await active.Sync(null,ct);
                Assert(await Go()==null,"第三次同步无重复请求");
            }else Assert(store.ReadReturn(99,"test")?.Target==0&&await Go()==null&&service.Created==1&&store.Shows().Single().Season=="71",
                "建集响应丢失且目录仍未返回目标，重启不重建、不擅自改绑");
            Assert(service.OldReads==1&&service.Covers==1&&service.Created==1,"重启只依已有回执接续，不重复走创建流程 "+scenario);
        }
        db.Stop();
    }
}
