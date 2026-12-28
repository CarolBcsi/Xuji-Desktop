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
        public int Writes;
        public string Mode="";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken token){
            object response;
            var section=new{id=8,title=Mode=="chapter"?"预告":"正片",type=1,seasonId=72,mid=99,epCount=3,state=0};
            var season=new{id=72,title=Title,mid=99,state=0,epCount=3};
            var episodes=Episodes.Select(n=>new{id=n+100,aid=n,sectionId=8,title=Label(n),archive=new{aid=n,
                mid=Mode=="owner"?100:99,bvid=Code(n),title=Mode=="rename"?Label(n)+"续":Label(n)}}).ToArray();
            switch(r.RequestUri!.AbsolutePath){
                case "/x/web-interface/nav":response=new{mid=99,isLogin=true,uname="fixture"};break;
                case "/x/web/archives":response=new{page=new{count=3},arc_audits=new[]{1,2,10}.Select(n=>new{Archive=new{
                    aid=n,mid=99,title=Label(n),state=Mode=="rejected"?-2:0,bvid=Code(n),videos=1,
                    ptime=Mode=="date"?0:DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()}})};break;
                case "/x2/creative/web/seasons":response=new{total=1,seasons=new[]{new{season}}};break;
                case "/x2/creative/web/season":response=new{season,sections=new[]{new{section,episodes}}};break;
                case "/x2/creative/web/season/section":response=new{section,episodes=new{episodes}};break;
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
    static async Task Run(string mode){
        var tmp=Directory.CreateTempSubdirectory("XujiOrder-").FullName;
        var path=Path.Combine(tmp,"test.db");
        using var db=new Store(path);
        db.UpsertLibraryShow("a",Name,Name,[],"72");
        db.SaveBangumiCalendar([new(101,Name,Name,2,2026)]);
        db.BindBangumi("a",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("a",key,true);
        var fake=new Platform{Mode=mode};
        using var client=new NativeCreator(fake,fake);
        await client.RestoreRemembered(new Profile(),default);
        var d=await client.Sync(null,default);
        var row=ExistingOrder.Audit(d,db).Single();
        Assert(row.CanRepair&&row.Current=="10 · 2 · 1"&&row.Desired=="1 · 2 · 10","plan "+row.Protection);
        if(mode=="ok"){
            foreach(string title in new[]{Label(1),Label(10)+" 2026年4月9日",Label(10)+" PV","第10话【星港 第三季】","第10话 第11话","03"}){
                var test=d with{Videos=d.Videos.Select(v=>v.Aid==10?v with{Title=title}:v).ToArray()};
                Assert(!ExistingOrder.Audit(test,db).Single().CanRepair,"reject "+title);
            }
            var other=d.Seasons.Single() with{Id=73};
            Assert(ExistingOrder.Audit(d with{Seasons=[..d.Seasons,other]},db).All(x=>!x.CanRepair),"ambiguous");
        }
        bool Confirm(string name){
            Assert(name=="正片","chapter");
            if(mode=="changed")fake.Episodes=[2,10,1];
            if(mode=="permission")db.SetPermission("a","upload",false);
            if(mode=="review")fake.Mode="rejected";
            return mode!="cancel";
        }
        string message;
        try{
            message=await client.RepairExistingOrder(path,d,72,Confirm,default);
            Assert(mode is "ok" or "cancel","unexpected acceptance "+mode);
        }catch(Exception e)when(e is InvalidDataException or HttpRequestException){
            Assert(mode is not ("ok" or "cancel"),e.Message);
            message=e.Message;
        }
        Assert(fake.Writes==(mode is "ok" or "disconnect" or "stale"?1:0),mode+" writes");
        if(mode=="ok")Assert(Directory.GetFiles(tmp,"*.verified").Length==1&&message.Contains("回读核实"),"verified");
        if(mode is "disconnect" or "stale"){
            Assert(Directory.GetFiles(tmp,"*.pending").Length==1,"pending");
            try{await client.RepairExistingOrder(path,d,72,Confirm,default);throw new Exception("retry");}
            catch(InvalidDataException e){Assert(e.Message.Contains("禁止重发")&&fake.Writes==1,"no retry");}
        }
        Console.WriteLine($"PASS {mode} edits={fake.Writes} {message}");
    }
    static async Task Main(string[] args){
        if(args is ["--part-report",var name]){
            ReplayPartOutlines(name);
            return;
        }
        if(args is ["--part-outlines"]){
            await RunPartOutlineTests();
            return;
        }
        if(args is ["--duplicates"]){
            await RunDuplicateTests();
            return;
        }
        if(args is ["--report",var path,var output]){
            using var file=JsonDocument.Parse(File.ReadAllBytes(path));
            var d=file.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
            var rows=ExistingOrder.Audit(d);
            Console.WriteLine($"{d.Captured:u} videos={d.Videos.Length} seasons={rows.Length}");
            foreach(var g in rows.GroupBy(r=>r.Status))Console.WriteLine($"{g.Key}={g.Count()}");
            foreach(var r in rows.Where(x=>x.Status!="已升序"))Console.WriteLine($"{r.Title} {r.Status} {r.Current} {r.Protection}");
            using var result=new FileStream(output,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(result,new{d.Captured,rows},new JsonSerializerOptions{WriteIndented=true,
                Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
            return;
        }
        await Task.WhenAll(new[]{"ok","chapter","owner","rename","date","permission","review","cancel","changed","disconnect","stale"}.Select(Run));
    }
}
