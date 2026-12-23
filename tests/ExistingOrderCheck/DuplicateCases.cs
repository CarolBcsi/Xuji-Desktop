using System.Net;
using System.Text.Json;
using Xuji.Core;

static partial class Program {
    sealed class DuplicateServer(string scenario):HttpMessageHandler {
        public List<int> Members=[1,2,3,4];
        public List<int> Requested=[];
        public bool Confirmed;
        public string VideoTitle(int n)=>n switch{2 or 3=>Label(2),4=>scenario=="three"?Label(2):Label(4),_=>Label(1)};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            object data;
            bool changed=Confirmed;
            var season=new{id=72,title=Title,state=0,mid=99,epCount=Members.Count,is_pay=scenario=="paid"};
            var section=new{id=8,type=1,title="正片",seasonId=72,mid=99,state=0,epCount=Members.Count};
            var episodes=Members.Select(n=>new{id=500+n+(changed&&scenario=="id"?40:0),sectionId=8,aid=n,title=VideoTitle(n),
                archive=new{aid=n,bvid=Code(n),title=VideoTitle(n),mid=changed&&scenario=="owner"?100:99}}).ToArray();
            switch(request.RequestUri!.AbsolutePath){
                case "/x/web-interface/nav":data=new{mid=changed&&scenario=="account"?100:99,isLogin=true,uname="test"};break;
                case "/x/web/archives":
                    var aids=new[]{1,2,3,4}.Where(n=>n!=3||scenario!="lost"||Requested.Count==0).ToArray();
                    data=new{page=new{count=aids.Length},arc_audits=aids.Select(n=>new{Archive=new{
                        aid=n,mid=99,bvid=Code(n),state=changed&&scenario=="review"?-2:0,title=VideoTitle(n),videos=1,
                        ptime=DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()}})};break;
                case "/x2/creative/web/seasons":data=new{total=1,seasons=new[]{new{season}}};break;
                case "/x2/creative/web/season":data=new{season,sections=new[]{new{section,episodes}},checkin=new{status=scenario=="task"?2:0}};break;
                case "/x2/creative/web/season/section":data=new{section,episodes=new{episodes}};break;
                case "/x2/creative/web/season/section/episode/del":
                    Assert(changed&&request.Method==HttpMethod.Post&&request.RequestUri.Query=="","confirmed POST");
                    var content=request.Content!;
                    Assert(content.Headers.ContentType?.MediaType=="application/x-www-form-urlencoded","form");
                    int aid=scenario=="other"?2:Requested.Count+3;
                    var body=await content.ReadAsStringAsync(token);
                    Assert(body==$"id={500+aid}&csrf=offline-only"&&Members.Contains(aid),"only section episode id");
                    Requested.Add(aid);
                    if(scenario=="disconnect")throw new HttpRequestException("mock offline");
                    if(scenario=="mistarget")Members.Remove(2);
                    else if(scenario!="stale")Members.Remove(aid);
                    data=new{};break;
                default:throw new Exception("unexpected request");
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
        }
    }
    static async Task DuplicateCase(string scenario){
        var dir=Directory.CreateTempSubdirectory("XujiSeasonRemoval-").FullName;
        var path=Path.Combine(dir,"isolated.db");
        using var db=new Store(path);
        var server=new DuplicateServer(scenario);
        using var client=new NativeCreator(server,server);
        await client.RestoreRemembered(new Profile(),default);
        var data=await client.Sync(null,default);
        var rows=ExistingDuplicates.List(data);
        Assert(rows.Length==(scenario=="three"?3:2)&&rows[0].Episode==2,"duplicate list");
        var keeper=rows[scenario=="other"?1:0];
        var plan=ExistingDuplicates.Choose(data,keeper);
        var target=plan.Remove[0];
        var receipt=new NativePost(99,72,2,target.Title,new string('b',64),0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(receipt);
        db.AdvancePost(receipt,"已受理",target.Aid,target.Bvid);
        var snap=data;
        if(scenario=="old"){
            snap=data with{Captured=DateTimeOffset.UtcNow.AddHours(-1)};
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,snap);
        }
        if(scenario=="tamper")plan=plan with{Remove=[keeper]};
        string message;
        bool Confirm(string preview){
            Assert(preview.Contains("保留")&&preview.Contains("移出")&&preview.Contains(keeper.Bvid)&&preview.Contains(target.Bvid),"preview");
            server.Confirmed=scenario!="cancel";
            return server.Confirmed;
        }
        var success=scenario is "ok" or "other" or "three";
        var uncertain=scenario is "stale" or "disconnect" or "mistarget" or "lost";
        try{
            message=await client.SubmitSeasonChoice(path,snap,plan,Confirm,default);
            Assert(success||scenario=="cancel","unexpected success "+scenario);
        }catch(Exception e)when(e is InvalidDataException or HttpRequestException){
            Assert(!success&&scenario!="cancel",e.Message);
            message=e.Message;
        }
        int writes=success?plan.Remove.Length:uncertain?1:0;
        Assert(server.Requested.Count==writes,"writes "+scenario);
        var exclusions=db.ManualSeasonExclusions(99);
        Assert(exclusions.Count==writes&&!exclusions.Contains((72,keeper.Aid))&&db.ManualSeasonExclusions(100).Count==0,"scope");
        Assert(db.NativePosts(99).Single().Stage==(success?"已手动移出":uncertain?"手动移出待核":"已受理"),"receipt");
        if(success){
            Assert(server.Members.Contains((int)keeper.Aid)&&plan.Remove.All(x=>!server.Members.Contains((int)x.Aid)&&
                exclusions.Contains((72,x.Aid)))&&Directory.GetFiles(dir,"*.verified").Length==1,"verified");
        }
        if(success||uncertain){
            try{await client.SubmitSeasonChoice(path,snap,plan,Confirm,default);throw new Exception("replay");}
            catch(InvalidDataException e){Assert(e.Message.Contains("禁止重发")&&server.Requested.Count==writes,"retry");}
        }
        Console.WriteLine($"PASS {scenario} edits={writes} {message}");
    }
    static async Task RunDuplicateTests(){
        await Task.WhenAll(new[]{"ok","other","three","old","owner","account","id","cancel","paid","task",
            "review","disconnect","mistarget","stale","lost","tamper"}.Select(DuplicateCase));
    }
}
