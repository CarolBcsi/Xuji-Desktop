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
    }
}
