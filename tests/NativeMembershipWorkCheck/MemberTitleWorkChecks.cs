using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

static partial class Program {
    sealed class TitlePlatform:HttpMessageHandler {
        internal string Current=Label(1).Replace("简中字幕","中文字幕"),Mode="";
        internal int Writes,ViewReads,SectionReads,Cid=101;
        internal bool Legacy,Full;
        internal JsonElement Detail;
        string ArchiveTitle(int n)=>!Legacy?Label(n):n switch{
            1=>"Vertex Force 至高之力 - 第一集",2=>"Vertex Force 至高之力 - 第二集",3=>"『至高之力 Vertex Force』第3话",
            _=>$"第{n}话『至高之力』【繁中字幕】"};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            var url=request.RequestUri!;
            bool sectionRead=url.AbsolutePath=="/x2/creative/web/season/section";
            if(sectionRead)SectionReads++;
            int[] members=Full?Enumerable.Range(1,12).ToArray():Legacy?[1,2,3,4,5,7,8,9,10,11,12]:[10,1];
            int target=Legacy?10:1;
            var section=new{id=8,title="正片",type=1,seasonId=72,mid=99,epCount=members.Length,state=0};
            var season=new{id=72,title=Legacy?"至高之力":Title,mid=99,state=0,epCount=members.Length};
            var episodes=members.Select(n=>new{id=n+400,aid=n,cid=n==target?Cid:Mode=="otherCid"&&sectionRead&&n==2?999:100+n,sectionId=8,
                title=n!=target?(Legacy?ArchiveTitle(n):Mode=="sibling"&&sectionRead?"临时编辑 第10话":"单集自定义 第十集"):sectionRead&&Mode=="custom"&&SectionReads==2?"自定义 第1话":Current,
                charging_pay=Mode=="paid"?1:0,
                archive=new{aid=n,mid=99,bvid=Code(n),state=0,title=ArchiveTitle(n)}}).ToArray();
            object response;
            switch(url.AbsolutePath){
                case "/x/web-interface/nav":response=new{mid=99,isLogin=true,uname="fixture"};break;
                case "/x/web-interface/view":
                    ViewReads++;
                    response=new{aid=target,bvid=Code(target),title=ArchiveTitle(target),state=Mode=="reject"?-2:0,cid=Cid,
                        owner=new{mid=Mode=="owner"?100:99},pages=new[]{new{cid=Cid}},season_id=72};break;
                case "/x/web/archives":response=new{page=new{count=members.Length},arc_audits=members.Select(n=>new{Archive=new{
                    aid=n,mid=99,title=ArchiveTitle(n),state=0,bvid=Code(n),videos=1}})};break;
                case "/x2/creative/web/seasons":response=new{total=1,seasons=new[]{new{season}}};break;
                case "/x2/creative/web/season":response=new{season,sections=new[]{new{section,episodes}}};break;
                case "/x2/creative/web/season/section":{
                    var detail=JsonSerializer.SerializeToNode(new{section,episodes=new{episodes}})!;
                    var info=detail["section"]!;
                    var sibling=detail["episodes"]!["episodes"]![0]!;
                    var archive=sibling["archive"]!;
                    switch(Mode){
                        case "placeholder":
                            detail["mid"]=0;info["mid"]=null;info["epCount"]=0;info["season_id"]=0;
                            sibling["mid"]="";sibling["sectionId"]=0;sibling["season_id"]=0;
                            archive["section_id"]=null;archive["seasonId"]=0;archive["mid"]=0;
                            break;
                        case "wrongOwner":archive["mid"]=123456789;break;
                        case "wrongSection":sibling["section_id"]=19;break;
                        case "wrongSeason":info["season_id"]=73;break;
                        case "wrongCount":info["epCount"]=13;break;
                        case "wrongState":archive["state"]=-2;break;
                        case "nonzero":sibling["state"]=1;break;
                        case "badMid":info["mid"]="untrusted-token";break;
                        case "badTitle":archive["title"]="untrusted-token";break;
                        case "missingCid":sibling["cid"]=0;break;
                        case "targetCustom":detail["episodes"]!["episodes"]![9]!["title"]="我的自定义 第10话";break;
                    }
                    response=Detail=JsonSerializer.SerializeToElement(detail);
                    break;
                }
                case "/x2/creative/web/season/section/episode/edit":
                    Writes++;
                    var body=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
                    var sorts=body.GetProperty("sorts").EnumerateArray().ToArray();
                    int Number(string field)=>body.GetProperty(field).GetInt32();
                    Assert(request.Method==HttpMethod.Post&&url.Query=="?csrf=offline-only"&&
                        body.EnumerateObject().Count()==8&&Number("id")==400+target&&Number("aid")==target&&Number("cid")==Cid&&
                        Number("sectionId")==8&&Number("seasonId")==72&&Number("order")==Array.IndexOf(members,target)+1&&
                        body.GetProperty("title").GetString()==ArchiveTitle(target)&&
                        sorts.Select(x=>x.GetProperty("id").GetInt32()).SequenceEqual(members.Select(x=>x+400))&&
                        sorts.Select(x=>x.GetProperty("sort").GetInt32()).SequenceEqual(Enumerable.Range(1,members.Length)),
                        "exact episode edit payload keeps the original unsorted order");
                    if(Mode!="stale")Current=ArchiveTitle(target);
                    if(Mode=="disconnect")throw new HttpRequestException("accepted then disconnected");
                    response=new{};break;
                default:throw new Exception("unexpected title operation "+url.AbsolutePath);
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data=response}))};
        }
    }
    static async Task MemberTitleWorkChecks(string root){
        await LegacyTitleWork(root);
        var database=Path.Combine(root,"titles.db");
        using var db=new Store(database);
        db.SaveBangumiCalendar([new(101,Name,Name,2,2026)]);
        db.UpsertLibraryShow("titlefixture",Name,Name,[],"72");
        db.BindBangumi("titlefixture",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("titlefixture",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var fake=new TitlePlatform();
        using var client=new NativeCreator(fake,fake);
        await client.RestoreRemembered(new Profile(),default);
        async Task<NativeMembershipItem> Sync(){
            var directory=await client.Sync(null,default);
            return NativeMembershipAudit.Plan(db,99,directory).Single(i=>i.Video.Aid==1);
        }
        var item=await Sync();
        var grant=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
        var solo=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow);
        var path=NativeMembershipWork.PathFor(database,99,72);
        Task<string> Run(NativeAutoSlot? scope=null,Func<Task>? verify=null)=>
            client.ReconcileMemberTitle(database,item,scope??grant,verify??(()=>Task.CompletedTask),default);
        async Task Block(Func<Task<string>> work){
            int writes=fake.Writes;
            try{await work();throw new Exception("unsafe title operation was not blocked: "+fake.Mode);}
            catch(InvalidDataException){}
            Assert(writes==fake.Writes,"unexpected title POST: "+fake.Mode);
        }
        Assert(NativeMemberTitleWork.Candidate(database,item,client.Directory!),"eligible label-only member "+item.Blocked);
        Assert(!NativeMemberTitleWork.CaptionOnly("我的自定义 第1话",Label(1))&&
            !NativeMemberTitleWork.CaptionOnly(Label(10),Label(1))&&!NativeMemberTitleWork.CaptionOnly(Label(1),"第1话【中文字幕】")&&
            NativeMemberTitleWork.CaptionOnly(Label(1),Label(1).Replace("简中","繁中")),"preserve custom title, episode and unknown caption");
        await Block(()=>Run(solo));
        foreach(var mode in new[]{"reject","owner","paid","custom","sibling"}){
            fake.Mode=mode;fake.SectionReads=0;
            await Block(()=>Run());
        }
        fake.Mode="";
        await Block(()=>Run(verify:()=>{db.SetScopePaused("preparation","",true);return Task.CompletedTask;}));
        db.SetScopePaused("preparation","",false);
        Assert(!File.Exists(path)&&fake.Writes==0,"all preflight failures preserve the collection");
        db.SetScopePaused("upload","",true);
        Assert(!NativeMembershipAudit.Plan(db,99,client.Directory!).Any(i=>i.TitleReady)&&
            NativeMembershipAudit.PlanForWorkflow(db,99,client.Directory!,grant).Single(i=>i.Video.Aid==1)==item,
            "a paused upload does not grant title edits to a standalone session");
        await Block(()=>Run(solo));
        fake.Mode="disconnect";
        try{await Run();throw new Exception("disconnect not observed");}catch(HttpRequestException){}
        Assert(fake.Writes==1&&NativeMemberTitleWork.Read(path)!=null,"uncertain response leaves durable title fence");
        var pending=NativeMemberTitleWork.Read(path)!;
        File.WriteAllText(path,JsonSerializer.Serialize(pending with{
            MemberCids=null,Item=pending.Item with{Action="仅核展示名",Blocked="旧版待核"}}));
        fake.Mode="";
        item=NativeMembershipAudit.PlanForWorkflow(db,99,await client.Sync(null,default),grant).Single(i=>i.Video.Aid==1);
        Assert((await Run()).Contains("回读")&&!File.Exists(path)&&fake.Writes==1&&db.ManualUploadPaused()&&
            !grant.SameScope(db,99,DateTimeOffset.UtcNow),"independent recovery never repeats POST or resumes posting");
        db.SetScopePaused("upload","",false);
        fake.Current=Label(1).Replace("简中字幕","中文字幕");
        item=await Sync();
        await Block(()=>Run());
        fake.Cid++;
        item=await Sync();
        fake.SectionReads=fake.ViewReads=0;
        Assert((await Run()).Contains("回读")&&fake.Writes==2&&fake.SectionReads==3&&fake.ViewReads==3&&
            db.NativePosts(99).Length==0,"new CID receives separate proof, before/after reads and no posting receipt");
        fake.Cid++;
        fake.Mode="stale";
        fake.Current=Label(1).Replace("简中字幕","中文字幕");
        item=await Sync();
        try{await Run();throw new Exception("missing stale verification");}catch(InvalidDataException){}
        Assert(fake.Writes==3&&File.Exists(path),"stale readback preserved");
        await Block(()=>Run());
        Assert(fake.Writes==3&&File.Exists(path),"pending title never auto-retried");
        Console.WriteLine("PASS member title identity, workspace holds, original member order, CID changes and durable response-loss recovery");
    }
    static async Task LegacyTitleWork(string root){
        var database=Path.Combine(root,"legacy-titles.db");
        using var db=new Store(database);
        db.SaveBangumiCalendar([new(101,"至高之力","至高之力",2,2026)]);
        db.UpsertLibraryShow("legacyfixture","至高之力","至高之力",[],"72");
        db.BindBangumi("legacyfixture",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("legacyfixture",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var fake=new TitlePlatform{Legacy=true,Cid=110,Current="第10话『至高之力』【简中字幕】"};
        using var client=new NativeCreator(fake,fake);
        await client.RestoreRemembered(new Profile(),default);
        var directory=await client.Sync(null,default);
        var plan=NativeMembershipAudit.Plan(db,99,directory);
        var target=plan.Single(p=>p.Video.Aid==10);
        Assert(plan.Length==11&&plan.All(p=>!p.Ready)&&target.TitleReady&&
            plan.Where(p=>p.Video.Aid<=3).All(p=>!p.TitleReady)&&
            plan.Count(p=>NativeMemberTitleWork.Candidate(database,p,directory))==1,
            "legacy bilingual siblings never enable adding or sorting: "+target.Blocked);
        var grant=NativeAutoSlot.Arm(db,99,null,true,DateTimeOffset.UtcNow,true);
        Task<string> Edit()=>client.ReconcileMemberTitle(database,target,grant,()=>Task.CompletedTask,default);
        fake.Mode="otherCid";
        try{await Edit();throw new Exception("sibling CID drift accepted");}catch(InvalidDataException){}
        Assert(fake.Writes==0,"untouched sibling CID is checked");
        fake.Mode="";
        Assert((await Edit()).Contains("回读")&&fake.Writes==1&&fake.Current=="第10话『至高之力』【繁中字幕】",
            "episode ten corrected in position nine without filling the missing episode");
        fake.Full=true;fake.Current="第10话『至高之力』【简中字幕】";fake.Cid=910;
        directory=await client.Sync(null,default);
        target=NativeMembershipAudit.Plan(db,99,directory).Single(i=>i.Video.Aid==10);
        Assert(target.TitleReady&&!target.Ready&&directory.Seasons.Single().Count==12,"full legacy series is title-only");
        foreach(var (mode,field,classification) in new[]{
            ("wrongOwner","archive.mid","不一致"),("wrongSection","member.section_id","不一致"),
            ("wrongSeason","section.season_id","不一致"),("wrongCount","section.epCount","不一致"),
            ("wrongState","archive.state","非零状态"),("nonzero","member.state","非零状态"),
            ("badMid","section.mid","格式异常"),("badTitle","archive.title","不一致"),
            ("missingCid","member.cid","不一致"),("targetCustom","member.title","自定义名称")}){
            fake.Mode=mode;
            try{await Edit();throw new Exception("unsafe section accepted: "+mode);}
            catch(InvalidDataException ex){
                var diagnostic=new CreatorFlowIssue("合集单集展示名",101,10).Details(ex);
                Assert(diagnostic.Contains(field)&&diagnostic.Contains(classification)&&!diagnostic.Contains("123456789")&&
                    !diagnostic.Contains("untrusted-token")&&!diagnostic.Contains("我的自定义")&&fake.Writes==1,
                    "safe field-specific diagnostic "+mode+" "+diagnostic);
            }
        }
        fake.Mode="placeholder";
        Assert((await Edit()).Contains("回读")&&fake.Writes==2,"verified twelve-member legacy owner sentinels are display-only");
        var season=directory.Seasons.Single();
        try{
            NativeCreator.ExistingSection(fake.Detail,8,99,season,directory.Videos.ToDictionary(x=>x.Aid),season.Members);
            throw new Exception("placeholder exception leaked to ordinary order");
        }catch(InvalidDataException){}
    }
}
