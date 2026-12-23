using System.Net;
using System.Text.Json;
using Xuji.Core;

static class Program {
    static void Check(bool ok,string message){
        if(!ok)throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static string Title(int id)=>id%10==1?"冬日星港":"夏季旅途";
    static string Video(int aid)=>$"第{aid%10}话【{Title(aid/10)}】【简中字幕】";
    static string BV(int aid)=>"BV"+aid.ToString("D10");
    const string Cover="https://archive.biliimg.com/bfs/archive/fixture.jpg";
    sealed class Profile:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="mock-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class Fake:HttpMessageHandler,IBangumiSynopsis {
        internal readonly Dictionary<int,List<int>> Groups=new(){{71,[12,11]},{72,[21]}};
        internal readonly List<int> Deleted=[],Created=[],Added=[];
        internal int Covers,Sorted;
        internal string Mode="";
        public Task<string> LookupAsync(int subject,int? episode,CancellationToken ct)=>
            Task.FromResult(subject==102&&Mode=="summary"?"":"这是中文剧情简介。");
        object Season(int id)=>new{id,mid=99,title=Title(id),cover=Cover,desc="这是中文剧情简介。",
            state=Groups.ContainsKey(id)?0:-100,epCount=Groups.GetValueOrDefault(id)?.Count??0};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            var uri=request.RequestUri!;
            int Arg()=>int.Parse(uri.Query.Split('=').Last());
            object data;
            switch(uri.AbsolutePath){
                case "/x/web-interface/nav":data=new{isLogin=true,mid=99,uname="测试用户"};break;
                case "/x/web/archives":
                    data=new{page=new{count=3},arc_audits=new[]{11,12,21}.Select(aid=>new{Archive=new{
                        mid=99,aid,bvid=BV(aid),title=Video(aid),state=0,state_desc="开放浏览"}})};break;
                case "/x2/creative/web/seasons":
                    data=new{total=Groups.Count,seasons=Groups.Keys.Select(id=>new{season=Season(id)})};break;
                case "/x2/creative/web/season":
                case "/x2/creative/web/season/section":{
                    var detail=uri.AbsolutePath.EndsWith("section");
                    int id=detail?Arg()-100:Arg(),sid=id+100;
                    var season=Season(id);
                    var items=Groups.GetValueOrDefault(id)??[];
                    var section=new{id=sid,seasonId=id,order=1,type=1,state=0,title="正片",epCount=items.Count};
                    var episodes=items.Select(a=>new{id=a+300,aid=a,sectionId=sid,title=Video(a)}).ToArray();
                    data=detail?new{section,episodes=new{episodes}}:new{season,sections=new{total=1,sections=new[]{new{section,episodes}}}};
                    break;
                }
                case "/x/web-interface/view":{
                    int aid=Arg(),cid=500+aid;
                    var season=Groups.FirstOrDefault(p=>p.Value.Contains(aid)).Key;
                    data=new{aid,bvid=BV(aid),title=Video(aid),state=0,owner=new{mid=99},cid,
                        pages=new[]{new{cid},new{cid=cid+1}}.Take(Mode=="parts"&&aid==21?2:1),
                        season_id=Mode=="foreign"&&aid==21?83:season};break;
                }
                case "/x/vu/web/cover/up":Covers++;data=new{url=Cover};break;
                default:{
                    if(request.Method!=HttpMethod.Post||request.Content==null)throw new Exception("意外请求 "+uri.AbsolutePath);
                    var body=JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(token));
                    if(uri.AbsolutePath.EndsWith("/season/del")){
                        int id=body.GetProperty("id").GetInt32();
                        if(body.EnumerateObject().Count()!=1||!Groups.Remove(id))throw new Exception("非预期解散");
                        Deleted.Add(id);
                        if(Mode=="lost")throw new HttpRequestException();
                    }else if(uri.AbsolutePath.EndsWith("/season/add")){
                        int id=body.GetProperty("title").GetString()==Title(71)?81:82;
                        Groups.Add(id,[]);Created.Add(id);data=id;
                        if(Mode=="create")throw new HttpRequestException();
                        break;
                    }else if(uri.AbsolutePath.EndsWith("/section/episodes/add")){
                        int id=body.GetProperty("sectionId").GetInt32()-100;
                        var entry=body.GetProperty("episodes")[0];
                        int aid=entry.GetProperty("aid").GetInt32();
                        if(entry.GetProperty("cid").GetInt32()!=aid+500||Groups.Any(g=>g.Value.Contains(aid)))throw new Exception("成员冲突");
                        Groups[id].Insert(0,aid);Added.Add(aid);
                        if(Mode=="add")throw new HttpRequestException();
                    }else if(uri.AbsolutePath.EndsWith("/section/edit")){
                        Sorted++;
                        int id=body.GetProperty("section").GetProperty("seasonId").GetInt32();
                        Groups[id]=body.GetProperty("sorts").EnumerateArray().Select(x=>x.GetProperty("id").GetInt32()-300).ToList();
                    }else throw new Exception("禁止其他模拟操作 "+uri.AbsolutePath);
                    data=new{};break;
                }
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }
    static async Task Main(){
        if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new Exception("仅限 E 盘隔离测试");
        foreach(var mode in new[]{"ok","lost","add","create"})await Run(mode);
    }
    static async Task Run(string mode){
        var folder=Directory.CreateTempSubdirectory("Xuji-Rebuild-");
        RuntimePaths.TestDirectory=folder.FullName;
        using var db=new Store(RuntimePaths.Database);
        for(int n=1;n<=2;n++){
            string show="test"+n;
            db.UpsertLibraryShow(show,Title(n),Title(n),[],(70+n).ToString());
            db.SaveBangumiCalendar([new(100+n,Title(n),Title(n),3,2026)]);
            db.BindBangumi(show,100+n);
            foreach(var key in new[]{"tracking","download","upload"})db.SetPermission(show,key,true);
        }
        using var fake=new Fake();
        using var client=new NativeCreator(fake,fake);
        using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(2));var ct=stop.Token;
        await client.RestoreRemembered(new Profile(),ct);
        var live=await client.Sync(null,ct);
        Task<byte[]> Jpeg(int id,CancellationToken token)=>Task.FromResult<byte[]>([255,216,255,0,255,217]);
        int confirmations=0;
        Task<string> Try(bool yes)=>client.RebuildSeasonsAsync(RuntimePaths.Database,live,99,[71,72],async preview=>{
            await Task.Yield();
            if(!preview.Contains(BV(11))||!preview.Contains(BV(21)))throw new Exception("预览缺少原成员");
            confirmations++;
            return yes;
        },()=>{},Jpeg,null,ct);
        if(mode=="ok"){
            foreach(var problem in new[]{"summary","parts","foreign"}){
                fake.Mode=problem;
                try{await Try(true);throw new Exception("不应进入确认");}
                catch(InvalidDataException e){Check(e.Message.Contains("72")&&confirmations==0&&fake.Covers==0&&fake.Deleted.Count==0,
                    "第二组预演异常时两组均不写入 "+problem+" "+e.Message);}
            }
            fake.Mode="";
            await Try(false);
            Check(confirmations==1&&fake.Covers==0&&fake.Deleted.Count==0,"用户取消无写请求");
            var result=await Try(true);
            Check(result.Contains("重建 2 个")&&fake.Deleted.SequenceEqual([71,72])&&fake.Created.SequenceEqual([81,82])&&
                fake.Added.SequenceEqual([11,12,21])&&fake.Sorted==1&&fake.Groups[81].SequenceEqual([11,12])&&
                fake.Groups[82].SequenceEqual([21])&&db.ManualSeasonEdits(99).Length==0&&db.RepairBindings(99).All(x=>x.Done),
                "串行恢复两组，只解散一次，保留稿件并核准回填顺序");
            return;
        }
        fake.Mode=mode;
        try{await Try(true);throw new Exception("忽略未知回执");}
        catch(InvalidDataException e){Check(fake.Deleted.SequenceEqual([71])&&fake.Groups[72].SequenceEqual([21])&&
            db.ReadReturn(99,"test1")!=null,"第一组中断只保留第一组计划 "+mode+" "+e.Message);}
        fake.Mode="";
        live=await client.Sync(null,ct);
        if(mode=="lost")await client.ManageSeasonInteractiveAsync(RuntimePaths.Database,live,99,71,ManualSeasonAction.Release,0,
            _=>Task.FromResult<long?>(0),ct);
        var row=MissingSeasons.Preview(db,99,live).Single();
        if(mode=="create"){
            Check(!row.Ready&&fake.Created.Count==1,"创建响应丢失不重复创建");
            return;
        }
        Check(row.Ready,"使用持久化证据恢复 "+mode+" "+row.Reason);
        var done=await client.RestoreMissingAsync(RuntimePaths.Database,99,new HashSet<(string,int,string)>{("test1",101,row.CurrentId.ToString())},
            ()=>{},(_,_,_)=>{},Jpeg,ct,row);
        Check(done!=null&&fake.Created.Count==1&&fake.Covers==1&&fake.Added.SequenceEqual([11,12])&&
            fake.Groups[81].SequenceEqual([11,12])&&fake.Deleted.SequenceEqual([71]),"从解散或入集临界点恢复，无重复写入 "+mode);
    }
}
