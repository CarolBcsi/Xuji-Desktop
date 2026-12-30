using System.Net;
using System.Text.Json;
using Xuji.Core;

static partial class Program {
    const string Name="星港 第二季",Title=Name+" 周二更新";
    static string Label(int n)=>n==2?Name+" 第二集":$"第{n}话【{Name}】【简中字幕】";
    static string Code(int n)=>"BV"+n.ToString("D10");
    static void Assert(bool ok,string name){
        if(!ok)throw new Exception(name);
    }
    sealed class Profile:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="offline-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class Platform:HttpMessageHandler {
        public int[] Episodes=[10,2,1];
        public int Writes; public int AddWrites; public int ArchiveReads;
        public int Views;
        public int Requests;
        public Action? DuringView;
        public bool Custom;
        public string Mode="";
        public string MissingEndpoint="";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token){
            Requests++;
            object response;
            string Display(int n)=>Mode=="occupied"&&n==1?Label(2):Label(n);
            if(r.RequestUri!.AbsolutePath==MissingEndpoint)
                return new(HttpStatusCode.OK){Content=new StringContent("{\"code\":-404,\"message\":\"not found\"}")};
            var section=new{id=8,title=Mode=="chapter"?"预告":"正片",type=1,seasonId=72,mid=99,epCount=Episodes.Length,state=0};
            var season=new{id=72,title=Title,mid=99,state=0,epCount=Episodes.Length};
            int Media(int n)=>n==2&&Mode=="replaced"?222:n==1&&Mode=="sibling"?111:n*11;
            var episodes=Episodes.Select(n=>new{id=n+(Mode=="member-id"?200:100),aid=n,cid=Media(n),sectionId=8,
                title=n==1&&Custom?"序章 第1话":Display(n),archive=new{aid=n,
                mid=Mode=="owner"?100:99,bvid=Code(n),title=Mode=="rename"?Display(n)+"续":Display(n)}}).ToArray();
            switch(r.RequestUri!.AbsolutePath){
                case "/x/web-interface/nav":response=new{mid=99,isLogin=true,uname="fixture"};break;
                case "/x/web-interface/view":
                    Views++;
                    DuringView?.Invoke();
                    var cid=Mode=="drift"&&Views==2?888:Media(2);
                    response=new{aid=2,bvid=Code(2),title=Label(2),state=Mode=="returned-view"?-2:Mode=="locked-view"?-4:0,
                        videos=Mode=="partial-view"?2:1,cid,owner=new{mid=99},
                        pages=new[]{new{cid}},season_id=Mode=="other-season"?73:Episodes.Contains(2)?72:0};break;
                case "/x/web/archives":ArchiveReads++;response=new{page=new{count=3},arc_audits=new[]{1,2,10}.Select(n=>new{Archive=new{
                    aid=n,mid=99,title=Display(n),state=Mode=="rejected"?-2:0,bvid=Code(n),videos=1,
                    ptime=Mode=="date"?0:Mode=="missing-publish-time"?(long?)null:DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds()}})};break;
                case "/x2/creative/web/seasons":response=new{total=1,seasons=new[]{new{season}}};break;
                case "/x2/creative/web/season":response=new{season,sections=new[]{new{section,episodes}}};break;
                case "/x2/creative/web/season/section":
                    if(Mode=="sequence")Array.Reverse(episodes);
                    response=new{section,episodes=new{episodes}};break;
                case "/x2/creative/web/season/section/episodes/add": AddWrites++; Episodes=[..Episodes,2]; if(Mode=="add-disconnect")throw new HttpRequestException("mock accepted then disconnect"); response=new{};break;
                case "/x2/creative/web/season/section/edit":
                    var body=JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(token));
                    var order=body.GetProperty("sorts").EnumerateArray().ToArray();
                    Assert(++Writes==1&&r.Method==HttpMethod.Post&&order.All(e=>!e.TryGetProperty("title",out _))&&
                        body.GetProperty("section").GetProperty("title").GetString()=="正片"&&
                        order.Select(x=>x.GetProperty("id").GetInt32()).SequenceEqual([101,102,110])&&
                        order.Select(x=>x.GetProperty("sort").GetInt32()).SequenceEqual([1,2,3]),"sort payload");
                    if(Mode=="disconnect")throw new HttpRequestException("mock disconnect");
                    if(Mode!="stale")Episodes=[1,2,10];
                    response=new{};break;
                default:throw new Exception("Unexpected request "+r.RequestUri.AbsolutePath);
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data=response}))};
        }
    }

    static async Task Main(){
        try{await Run();}
        catch(Exception error){Console.Error.WriteLine(error);Environment.ExitCode=1;}
    }
    static async Task Run(){
        var root=System.IO.Directory.CreateTempSubdirectory("XujiMembership-").FullName;
        RuntimePaths.TestDirectory=root;
        var path=Path.Combine(root,"test.db");
        using var db=new Store(path);
        var entry=new BangumiEntry(101,Name,Name,2,2026);
        db.SaveBangumiCalendar([entry]);
        var show=db.TrackBangumi(entry);
        db.UpsertLibraryShow(show,Name,Name,[],"72");
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        var fake=new Platform();
        using var client=new NativeCreator(fake,fake);
        fake.Mode="missing-publish-time";
        await client.RestoreRemembered(new Profile(),default);
        var snapshot=await client.Sync(null,default);
        var item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        Assert(item.Ready,"ready "+item.Blocked);
        var grant=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow);
        var now=DateTimeOffset.UtcNow;
        var quota=db.StartUploadQuota(99,now);
        var frequency=db.StartSubmissionFrequencyHold(99,now);
        Assert(db.PostingHoldActive(99,now),"persisted posting gates are active before membership execution");
        await MissingReads(client,fake,path,item,grant,"before write");
        await RejectMembershipDrift(client,fake,path,item,grant);
        fake.Custom=true;
        snapshot=await client.Sync(null,default);
        item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        var reads=fake.ArchiveReads;
        var result=await client.ReconcileMembership(path,item,grant,default);
        Assert(fake.Writes==1&&result.Contains("已请求"),"one sort write");
        Assert(fake.ArchiveReads==reads,"no full archive rescan");
        Assert(result.Contains("已请求"),"optional publication timestamp does not block live public verification");
        Assert(ReferenceEquals(snapshot,client.Directory),"directory stable");
        Assert(NativeMembershipWork.Pending(path,99).Single().Stage=="排序待核","durable pending");
        await ChangedDuringReadback(client,fake,path,db,grant);
        snapshot=await client.Sync(null,default);
        item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        result=await client.ReconcileMembership(path,item,grant,default);
        Assert(fake.Writes==1&&result.Contains("确认"),"independent recovery no resend");
        Assert(NativeMembershipWork.Pending(path,99).Length==0,"fence cleared");
        Assert(NativeMembershipWork.Completed(path,item,snapshot),"completed identity");
        Assert(NativeMemberTitles.Read(snapshot,snapshot.Seasons.Single(),snapshot.Videos.Single(v=>v.Aid==1),99)=="序章 第1话",
            "an unchanged same-episode custom label is preserved");
        var sibling=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==10);
        Assert(NativeMembershipWork.Completed(path,sibling,snapshot),"whole collection dedup");
        Assert(!NativeMembershipWork.Completed(path,item,snapshot with{Videos=snapshot.Videos.Select(v=>v.Aid==1?v with{Title="changed"}:v).ToArray()}),"rename invalidates completion");
        Assert(db.NativePosts(99).Length==0,"no fabricated upload receipt");
        var pending=NativeMembershipWork.PathFor(path,99,72);
        File.WriteAllText(pending,"{\"uid\":99,\"collection\":72}");
        Assert(NativeMembershipWork.Pending(path,99).Length==0&&!NativeMembershipWork.Completed(path,item,snapshot),"foreign fence blocked");
        File.Delete(pending);
        fake.Custom=false;fake.Episodes=[10,1];fake.Writes=0;fake.Mode="drift";fake.Views=0;
        snapshot=await client.Sync(null,default);item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        try{await client.ReconcileMembership(path,item,grant,default);throw new Exception("add ignored changed CID");}
        catch(ArchiveRefreshRequiredException ex){
            Assert(ex.Explanation.Contains("补入前复查")&&ex.Explanation.Contains("video.cid")&&fake.AddWrites==0&&
                !File.Exists(pending),"target CID changed between add checks");
        }
        fake.Mode="add-disconnect";
        try{await client.ReconcileMembership(path,item,grant,default);throw new Exception("expected disconnect");}catch(HttpRequestException){}
        Assert(fake.AddWrites==1&&NativeMembershipWork.Pending(path,99).Single().Stage=="入集待核","uncertain add durable");
        await MissingReads(client,fake,path,item,grant,"pending add");
        fake.Mode="";snapshot=await client.Sync(null,default);item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        await client.ReconcileMembership(path,item,grant,default);
        Assert(fake.AddWrites==1&&fake.Writes==1,"accepted add resumes sort without readd");
        snapshot=await client.Sync(null,default);item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        await client.ReconcileMembership(path,item,grant,default);
        Assert(System.IO.Directory.GetFiles(root,"*.verified").Length==1,"bounded latest receipt");
        await UncertainSort(client,fake,db,path,grant);
        Assert(db.UploadQuotaUntil(99,DateTimeOffset.UtcNow)==quota&&db.SubmissionFrequencyUntil(99,DateTimeOffset.UtcNow)==frequency,
            "membership add/readback/sort neither clears nor extends posting gates");
        Assert(db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0,"membership work does not create posting or review receipts");
        await ReceiptReadback(client,fake,db,path,grant);
        await PausedMembershipChecks(root);
        await MemberTitleWorkChecks(root);
        Console.WriteLine("PASS persisted daily-quota and frequency gates allow membership add, readback and numeric sorting without changing either gate");
        Console.WriteLine("PASS membership execution, independent readback, collection dedup, foreign fence, receipt isolation, fresh publication");
    }
    static async Task ReceiptReadback(NativeCreator client,Platform fake,Store db,string path,NativeAutoSlot grant){
        fake.Episodes=[1,10];fake.AddWrites=0;fake.Writes=0;fake.Mode="";
        var baseline=await client.Sync(null,default);
        var reservation=new NativePost(99,72,2,Label(2),new string('B',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(reservation);
        var accepted=db.AdvancePost(reservation,"已受理",2,Code(2));
        long? Ordinary(object answer)=>NativeCreator.PublicReceiptCid(accepted,null,JsonSerializer.SerializeToElement(answer));
        var owner=new{mid=99};
        var pages=new[]{new{cid=22}};
        Assert(Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages})==22,
            "older view with an exact single page may omit state and videos");
        Assert(Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages,state=(int?)null})==null&&
            Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages,state=1})==null&&
            Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages,videos="1"})==null&&
            Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages,season_id=0,seasonId=73})==null&&
            Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages=new[]{new{cid=22,page=2}}})==null&&
            Ordinary(new{aid=2,bvid=Code(2),title=Label(2),owner,cid=22,pages=new[]{new{cid=22,aid=1}}})==null,
            "explicit state, page identity and ownership conflicts must not use legacy fallback");
        var withoutTarget=baseline with{Videos=baseline.Videos.Where(v=>v.Aid!=2).ToArray(),Captured=accepted.Updated.AddSeconds(-1)};
        Assert(NativeMembershipAudit.ReceiptPriority(db,99,withoutTarget).Contains(72),
            "a directory from before acceptance cannot release this collection");
        var rejected=baseline with{Videos=baseline.Videos.Select(v=>v.Aid==2?v with{State=-2}:v).ToArray(),
            Captured=accepted.Updated.AddSeconds(1)};
        Assert(!NativeMembershipAudit.ReceiptPriority(db,99,rejected).Contains(72),
            "a subsequent rejected receipt does not monopolize unrelated membership work");
        async Task CheckExclusive(CreatorDirectory view){
            Assert(NativeMembershipAudit.ReceiptPriority(db,99,view).SetEquals([72L]),"receipt owns its collection");
            int oldViews=fake.Views;
            foreach(var candidate in NativeMembershipAudit.Plan(db,99,view).Where(p=>p.Video.Aid is 1 or 2)){
                try{await client.ReconcileMembership(path,candidate,grant,default);throw new Exception("receipt raced account audit");}
                catch(ArchiveRefreshRequiredException e){Assert(e.Explanation.Contains("任务交接"),"safe handoff");}
            }
            Assert(fake.Views==oldViews&&NativeMembershipWork.Pending(path,99).Length==0,"no audit read or reservation during receipt");
        }
        await CheckExclusive(baseline);
        fake.Mode="occupied";
        var duplicate=await client.Sync(null,default);
        int prior=fake.Requests;
        for(int pass=0;pass<2;pass++){
            var blocked=await client.Reconcile(path,accepted,default);
            Assert(blocked.Contains("同集")&&fake.Requests==prior&&fake.Writes==0&&fake.AddWrites==0&&
                db.NativePosts(99).Single()==accepted&&duplicate.Seasons.Single().Members.SequenceEqual([1L,10L]),
                "confirmed episode conflict must not re-read the section, emit a write or consume the receipt");
        }
        fake.Mode="";
        baseline=await client.Sync(null,default);
        Assert(baseline.Videos.Single(v=>v.Aid==1).Title==Label(1),"a new directory clears the observed conflict");
        foreach(string issue in new[]{"returned-view","locked-view","partial-view","other-season"}){
            fake.Mode=issue;
            await client.Reconcile(path,accepted,default);
            Assert(fake.AddWrites==0&&fake.Writes==0&&db.NativePosts(99).Single()==accepted,
                "stale public directory must not authorize receipt add: "+issue);
        }
        fake.Mode="";
        async Task ManualAddPending(NativePost row,long aid){
            var pending=new ManualSeasonEdit(99,72,Title,aid,Code((int)aid),8,false,DateTimeOffset.UtcNow.ToString("O"));
            db.ReserveManualEdit(pending);
            int views=fake.Views,adds=fake.AddWrites,sorts=fake.Writes;
            try{
                var reason=await client.Reconcile(path,row,default);
                Assert(db.NativePosts(99).Single()==row&&fake.AddWrites==adds&&fake.Writes==sorts&&fake.Views==views&&
                    db.ManualSeasonEdits(99).Contains(pending),
                    $"a pending manual add owns this collection before receipt {row.Stage}: {reason}");
            }finally{db.CompleteManualEdit(pending,true);}
        }
        await ManualAddPending(accepted,2);
        var intervened=new ManualSeasonEdit(99,72,Title,2,Code(2),8,false,DateTimeOffset.UtcNow.ToString("O"));
        fake.DuringView=()=>db.ReserveManualEdit(intervened);
        try{
            try{await client.Reconcile(path,accepted,default);}
            catch(InvalidDataException error)when(error.Message.Contains("手动加入待核")){}
            Assert(db.ManualSeasonEdits(99).Contains(intervened)&&db.NativePosts(99).Single()==accepted&&
                fake.AddWrites==0&&fake.Writes==0,"a manual claim during public read must block the final write");
        }finally{
            fake.DuringView=null;
            if(db.ManualSeasonEdits(99).Contains(intervened))db.CompleteManualEdit(intervened,true);
        }
        var reads=fake.ArchiveReads;
        var other=new ManualSeasonEdit(99,73,"无关合集",77,Code(77),8,false,DateTimeOffset.UtcNow.ToString("O"));
        var foreign=new ManualSeasonEdit(101,72,Title,2,Code(2),8,false,DateTimeOffset.UtcNow.ToString("O"));
        db.ReserveManualEdit(other);
        db.ReserveManualEdit(foreign);
        string added;
        try{added=await client.Reconcile(path,accepted,default);}
        finally{db.CompleteManualEdit(foreign,true);db.CompleteManualEdit(other,true);}
        Assert(fake.AddWrites==1&&db.NativePosts(99).Single().Stage=="等待排序",added);
        Assert(ReferenceEquals(client.Directory,baseline)&&baseline.Seasons.Single().Members.SequenceEqual([1L,10L])&&
            client.ObservedDirectory!.Seasons.Single().Members.SequenceEqual([1L,10L,2L]),"observed add leaves publication snapshot immutable");
        Task<NativeDirectoryPrefetch> Read()=>client.PrefetchDirectoryAsync(client.Directory!,99,new HashSet<long>{72},[],null,default);
        Assert(client.AdoptPrefetch(await Read(),default),"focused member read after add");
        baseline=client.Directory!;
        await CheckExclusive(baseline);
        var waiting=db.NativePosts(99).Single();
        await ManualAddPending(waiting,1);
        Console.WriteLine("PASS manual add exclusive within this collection only, including sibling sorts; unrelated account/collection continue");
        var current=baseline.Seasons.Single();
        foreach(string issue in new[]{"returned-view","locked-view","partial-view","other-season","sequence","owner","rename","member-id","replaced"}){
            fake.Mode=issue;
            int views=fake.Views;
            var reason=await client.Reconcile(path,waiting,default);
            var actual=db.NativePosts(99).Single();
            Assert(fake.AddWrites==1&&fake.Writes==0&&actual==waiting,
                $"blocked receipt sort must not mutate or confirm: {issue}, view={fake.Views-views}, add={fake.AddWrites}, sort={fake.Writes}, stage={actual.Stage}, {reason}");
        }
        fake.Mode="";
        foreach(var changed in new[]{current with{Members=[1,2,10]},current with{State=null},current with{State=1}}){
            baseline.Seasons[0]=changed;
            try{
                await client.Reconcile(path,waiting,default);
                Assert(fake.AddWrites==1&&fake.Writes==0&&db.NativePosts(99).Single()==waiting,
                    "directory and cached members must agree before receipt sort");
            }finally{baseline.Seasons[0]=current;}
        }
        var stale=await Read();
        var sorted=await client.Reconcile(path,db.NativePosts(99).Single(),default);
        Assert(fake.Writes==1&&db.NativePosts(99).Single().Stage=="已公开入集并核序",sorted);
        Assert(ReferenceEquals(client.Directory,baseline)&&baseline.Seasons.Single().Members.SequenceEqual([1L,10L,2L])&&
            client.ObservedDirectory!.Captured==baseline.Captured&&client.ObservedDirectory.Seasons.Single().Members.SequenceEqual([1L,2L,10L]),
            "independent section read becomes visible during upload without replacing or extending publication snapshot");
        Assert(!client.AdoptPrefetch(stale,default)&&client.ObservedDirectory!.Seasons.Single().Members.SequenceEqual([1L,2L,10L]),
            "prefetch begun before sort cannot roll the confirmed order back");
        Assert(client.AdoptPrefetch(await Read(),default)&&ReferenceEquals(client.ObservedDirectory,client.Directory)&&
            client.Directory!.Seasons.Single().Members.SequenceEqual([1L,2L,10L])&&client.ObservedCollections.Count==0&&
            fake.ArchiveReads==reads&&fake.Writes==1&&fake.AddWrites==1,
            "new focused read settles order with no duplicate writes or full archive reads");
        Assert(!NativeMembershipAudit.ReceiptPriority(db,99,client.Directory!).Contains(72),"completed receipt releases collection");
        Console.WriteLine("PASS independent receipt add and sort visible during upload; stale prefetch discarded; targeted handoff preserved");
    }
}

