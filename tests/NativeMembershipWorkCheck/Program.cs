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
        public string Mode="";
        public string MissingEndpoint="";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token){
            object response;
            if(r.RequestUri!.AbsolutePath==MissingEndpoint)
                return new(HttpStatusCode.OK){Content=new StringContent("{\"code\":-404,\"message\":\"not found\"}")};
            var section=new{id=8,title=Mode=="chapter"?"预告":"正片",type=1,seasonId=72,mid=99,epCount=Episodes.Length,state=0};
            var season=new{id=72,title=Title,mid=99,state=0,epCount=Episodes.Length};
            var episodes=Episodes.Select(n=>new{id=n+100,aid=n,sectionId=8,title=Label(n),archive=new{aid=n,
                mid=Mode=="owner"?100:99,bvid=Code(n),title=Mode=="rename"?Label(n)+"续":Label(n)}}).ToArray();
            switch(r.RequestUri!.AbsolutePath){
                case "/x/web-interface/nav":response=new{mid=99,isLogin=true,uname="fixture"};break;
                case "/x/web-interface/view":response=new{aid=2,bvid=Code(2),title=Label(2),state=0,cid=22,owner=new{mid=99},pages=new[]{new{cid=22}},season_id=Episodes.Contains(2)?72:0};break;
                case "/x/web/archives":ArchiveReads++;response=new{page=new{count=3},arc_audits=new[]{1,2,10}.Select(n=>new{Archive=new{
                    aid=n,mid=99,title=Label(n),state=Mode=="rejected"?-2:0,bvid=Code(n),videos=1,
                    ptime=Mode=="date"?0:Mode=="missing-publish-time"?(long?)null:DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds()}})};break;
                case "/x2/creative/web/seasons":response=new{total=1,seasons=new[]{new{season}}};break;
                case "/x2/creative/web/season":response=new{season,sections=new[]{new{section,episodes}}};break;
                case "/x2/creative/web/season/section":response=new{section,episodes=new{episodes}};break;
                case "/x2/creative/web/season/section/episodes/add": AddWrites++; Episodes=[..Episodes,2]; if(Mode=="add-disconnect")throw new HttpRequestException("mock accepted then disconnect"); response=new{};break;
                case "/x2/creative/web/season/section/edit":
                    var body=JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(token));
                    var order=body.GetProperty("sorts").EnumerateArray().ToArray();
                    Assert(++Writes==1&&r.Method==HttpMethod.Post&&body.GetProperty("section").GetProperty("title").GetString()=="正片"&&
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
        var reads=fake.ArchiveReads;
        var result=await client.ReconcileMembership(path,item,grant,default);
        Assert(fake.Writes==1&&result.Contains("已请求"),"one sort write");
        Assert(fake.ArchiveReads==reads,"no full archive rescan");
        Assert(result.Contains("已请求"),"optional publication timestamp does not block live public verification");
        Assert(ReferenceEquals(snapshot,client.Directory),"directory stable");
        Assert(NativeMembershipWork.Pending(path,99).Single().Stage=="排序待核","durable pending");
        snapshot=await client.Sync(null,default);
        item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
        result=await client.ReconcileMembership(path,item,grant,default);
        Assert(fake.Writes==1&&result.Contains("确认"),"independent recovery no resend");
        Assert(NativeMembershipWork.Pending(path,99).Length==0,"fence cleared");
        Assert(NativeMembershipWork.Completed(path,item,snapshot),"completed identity");
        var sibling=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==10);
        Assert(NativeMembershipWork.Completed(path,sibling,snapshot),"whole collection dedup");
        Assert(!NativeMembershipWork.Completed(path,item,snapshot with{Videos=snapshot.Videos.Select(v=>v.Aid==1?v with{Title="changed"}:v).ToArray()}),"rename invalidates completion");
        Assert(db.NativePosts(99).Length==0,"no fabricated upload receipt");
        var pending=NativeMembershipWork.PathFor(path,99,72);
        File.WriteAllText(pending,"{\"uid\":99,\"collection\":72}");
        Assert(NativeMembershipWork.Pending(path,99).Length==0&&!NativeMembershipWork.Completed(path,item,snapshot),"foreign fence blocked");
        File.Delete(pending);
        fake.Episodes=[10,1];fake.Writes=0;fake.Mode="add-disconnect";
        snapshot=await client.Sync(null,default);item=NativeMembershipAudit.Plan(db,99,snapshot).Single(x=>x.Video.Aid==2);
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
        Console.WriteLine("PASS persisted daily-quota and frequency gates allow membership add, readback and numeric sorting without changing either gate");
        Console.WriteLine("PASS membership execution, independent readback, collection dedup, foreign fence, receipt isolation, fresh publication");
    }
}

