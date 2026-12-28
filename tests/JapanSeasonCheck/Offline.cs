using System.Net;
using System.Text;
using System.Text.Json;
using Xuji.Core;

static partial class Program {
    static JsonElement Subject(int id=1,int type=2,string date="2026-10-01",string[]? tags=null,object? box=null,
        string format="剧场版",int eps=1)=>JsonSerializer.SerializeToElement(new{
            id,type,date,platform=format,name="テスト",name_cn="测试",meta_tags=tags??[],eps,
            infobox=box??Array.Empty<object>(),tags=new[]{new{name="日本"}},nsfw=true
        });
    sealed class Fixture(Func<int,JsonElement> response):HttpMessageHandler {
        public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            int i=Count++;
            if(request.Method==HttpMethod.Post){
                var uri=request.RequestUri!;
                if(uri.AbsolutePath!="/v0/search/subjects"||uri.Query!="?limit=20&offset="+(i==1?20:0))throw new Exception("wrong path");
                using var body=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                var filter=body.RootElement.GetProperty("filter");
                if(filter.GetProperty("type")[0].GetInt32()!=(i==2?6:2)||filter.GetProperty("air_date")[0].GetString()!=">=2026-10-01"||
                   filter.GetProperty("air_date")[1].GetString()!="<2027-01-01"||filter.EnumerateObject().Count()!=2)throw new Exception("unexpected search filters");
            }else if(request.RequestUri!.AbsolutePath!="/v0/subjects/1")throw new Exception("wrong id");
            return new(HttpStatusCode.OK){RequestMessage=request,Content=new StringContent(response(i).GetRawText(),Encoding.UTF8,"application/json")};
        }
    }
    static async Task Offline(){
        var edge=new DateTimeOffset(2026,12,31,16,0,0,TimeSpan.Zero);
        Check(JapanSeason.Quarter(edge.AddTicks(-1))==(2026,4)&&JapanSeason.Quarter(edge)==(2027,1),"北京时间跨年");
        Check(JapanSeason.Quarter(new DateTimeOffset(2026,3,31,16,0,0,TimeSpan.Zero))==(2026,2),"北京时间季度切换");
        JsonElement Japanese(int n)=>Subject(id:n,tags:["日本","剧场版"]);
        Check(JapanSeason.Parse(Japanese(1)).IsJapan,"动画剧场版单集不按题材或长度过滤");
        Check(JapanSeason.Parse(Subject(type:6,tags:["日本","特摄"],format:"电影")).Format=="特摄 · 电影","单集特摄电影");
        var info=new object[]{new{key="国家／地区",value=new[]{new{v="日本"}}},new{key="放送星期",value="水曜日"}};
        var drama=JapanSeason.Parse(Subject(type:6,format:"日剧",box:info));
        Check(drama.IsJapan&&drama.Entry.Weekday==3&&drama.Evidence.Contains("infobox"),"三次元与结构化国家数组、放送星期");
        Check(JapanSeason.Parse(Subject(tags:["日本"],eps:0)).IsJapan,"集数未知保留");
        Check(JapanSeason.Parse(Subject(tags:["中国"])).Origin==JapanOrigin.Other,"非日本单列");
        Check(JapanSeason.Parse(Subject(tags:["中国"],box:info)).Origin==JapanOrigin.Unknown,"相互矛盾的地区信息待核");
        Check(JapanSeason.Parse(Subject(tags:["日本","美国"])).Origin==JapanOrigin.Unknown,"多重地区标记不可自行认定");
        Check(JapanSeason.Parse(Subject(box:new[]{new{key="制片国家/地区",value="日本 / 美国"}})).IsJapan,"明确出品国含日本");
        Check(JapanSeason.Parse(Subject(type:6,format:"日剧",box:new[]{new{key="语言",value="日语"},new{key="放送地区",value="日本"}}))
            .Origin==JapanOrigin.Unknown,"日文、日语、平台、普通标签及播映地区不能证明产地");
        Check(JapanSeason.Parse(Subject(tags:["日本动画","日本語","非日本"])).Origin==JapanOrigin.Unknown,"非精确标记待核");
        static async Task Reject(Func<Task> action,string why){
            try{await action();throw new Exception("accepted "+why);}
            catch(InvalidDataException){Check(true,why);}
        }
        using var mismatch=new HttpClient(new Fixture(_=>Japanese(2)));
        await Reject(()=>JapanSeason.Verify(mismatch,1,default),"详情错号拒绝");
        using var cancel=new CancellationTokenSource();
        cancel.Cancel();
        try{await JapanSeason.Discover(mismatch,2026,4,null,cancel.Token);throw new Exception("cancel");}
        catch(OperationCanceledException){Check(true,"取消传播");}
        JsonElement Page(int total,params JsonElement[] data)=>JsonSerializer.SerializeToElement(new{total,data});
        var fixture=new Fixture(i=>i switch{
            0=>Page(21,Enumerable.Range(1,20).Select(Japanese).ToArray()),
            1=>Page(21,Subject(21,date:"2026-09-30")),
            2=>Page(4,Subject(22,6,"2026-12-31",["日本"]),Subject(23,6,"2027-01-01"),Subject(24,6,"0000-00-00"),Subject(25,6)),
            _=>throw new Exception("unexpected page")
        });
        using var search=new HttpClient(fixture);
        var all=await JapanSeason.Discover(search,2026,4,null,default);
        Check(fixture.Count==3&&all.Length==22&&all.Count(x=>x.IsJapan)==21&&all.Single(x=>x.Id==25).Origin==JapanOrigin.Unknown&&
            all.Any(x=>x.Id==22)&&all.All(x=>x.Id is not (21 or 23 or 24)),"完整翻页、季度闭开区间、未知日期排除及产地待核保留");
        using var missing=new HttpClient(new Fixture(_=>Page(2,Japanese(1))));
        await Reject(()=>JapanSeason.Discover(missing,2026,4,null,default),"不采用残缺名单");
        using var duplicate=new HttpClient(new Fixture(_=>Page(2,Japanese(1),Japanese(1))));
        await Reject(()=>JapanSeason.Discover(duplicate,2026,4,null,default),"不采用重复 ID 名单");
        await ManualTracking();
    }
    static async Task ManualTracking(){
        foreach(string input in new[]{"123","#123"," https://bgm.tv/subject/123?from=share ",
            "http://bangumi.tv/subject/123/#summary","https://chii.in/subject/123"})
            Check(JapanSeason.TrySubjectId(input,out var id)&&id==123,"备选条目识别 "+input);
        Check(new[]{"0","#-1","2147483648","123/abc","https://bgm.tv.evil.example/subject/123",
            "https://bgm.tv@evil.example/subject/123","https://bgm.tv/character/123","https://bgm.tv/subject/123/ep"}
            .All(x=>!JapanSeason.TrySubjectId(x,out _)),"编号溢出、非条目及伪造域名不识别");
        var fixture=new Fixture(_=>Subject(tags:["中国"],box:new[]{new{key="放送星期",value="星期三"}}));
        using var client=new HttpClient(fixture);
        var target=(await SubjectSearch.Read(client,"1",2025,3,0,default)).Items.Single();
        Check(fixture.Count==1&&target.Candidate is {Id:1,Type:2,Origin:JapanOrigin.Other,Entry.Weekday:3},
            "输入数字直查详情，不因产地或首播季度丢失");
        var foreign=target.Candidate!;
        var unrated=JapanSeason.Parse(Subject(2,6,"",eps:0)) with{Entry=new(2,"未定作品","",0,0)};
        static bool Denied(Action change){
            try{change();return false;}catch(InvalidOperationException){return true;}
        }
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-Manual-").FullName;
        string unbound,created;
        using(var db=new Store(RuntimePaths.Database)){
            unbound=db.TrackManualTitles(foreign.Title).Single();
            db.SetPermission(unbound,"download",true);
            db.SetPermission(unbound,"upload",true);
            var prior=db.Shows().Single();
            Check(db.TrackManualSubject(foreign,prior)==unbound&&db.Shows().Single()==prior&&
                db.BangumiFor(unbound)==1&&db.BangumiEntries().Single().Weekday==3,"非日本作品关联原名单，保留开关和放送星期");
            Check(db.TrackManualSubject(foreign)==unbound&&db.Shows().Single()==prior,"重复添加不更改原有开关");
            Check(Denied(()=>db.TrackManualSubject(foreign with{Entry=foreign.Entry with{Year=2023}}))&&
                Denied(()=>db.TrackManualSubject(foreign with{Entry=foreign.Entry with{Chinese="其他作品"}}))&&
                Denied(()=>db.TrackManualSubject(unrated with{Type=1}))&&db.Shows().Count==1,"拒绝错年、错题名和不支持的媒体");
            created=db.TrackManualSubject(unrated);
            Check(db.Shows().Single(x=>x.Id==created) is {Tracking:true,Download:false,Upload:false}&&
                db.BangumiFor(created)==2&&db.Jobs().Count==0,"产地、首播和集数未定时仍能手动追踪，不提升权限");
            db.StartDrill();
            try{Check(Denied(()=>db.TrackManualSubject(unrated with{Entry=new(3,"新作品","",0,0)})),
                "运行中沿用现有名单写保护");}finally{db.Stop();}
        }
        using var restored=new Store(RuntimePaths.Database);
        Check(restored.BangumiFor(unbound)==1&&restored.BangumiFor(created)==2&&restored.Shows().Count==2,
            "重开保留两条手动追踪记录");
    }
}
