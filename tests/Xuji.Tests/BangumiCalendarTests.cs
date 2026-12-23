using Xuji.Core;
using System.Text.Json;

static class BangumiCalendarTests {
    sealed class SubjectHandler:HttpMessageHandler {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            const string entry="""{"id":123,"name":"星河","date":"2026-04-03","type":2}""";
            var result=entry;
            if(request.Method==HttpMethod.Post){
                using var data=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var dates=data.RootElement.GetProperty("filter").GetProperty("air_date");
                if(dates[0].GetString()!=">=2026-04-01"||dates[1].GetString()!="<2026-07-01")throw new Exception("季度范围错误");
                result="""{"total":2,"data":["""+entry+""",{"id":124,"name":"其他季度","date":"2026-07-01","type":2}]}""";
            }else if(request.RequestUri!.AbsoluteUri!="https://api.bgm.tv/v0/subjects/123")throw new Exception("条目地址错误");
            return new(System.Net.HttpStatusCode.OK){Content=new StringContent(result,System.Text.Encoding.UTF8,"application/json")};
        }
    }
    public static async Task Run(string temp,Action<bool,string> check){
        static bool Fails<T>(Action action) where T:Exception {
            try{action();return false;}catch(T){return true;}
        }
        void Invalid(string json,string test)=>check(Fails<InvalidDataException>(()=>BangumiCalendar.Parse(json)),"Bangumi "+test);
        var calendar=BangumiCalendar.Parse("""
            [{"weekday":{"id":7},"items":[{"id":42,"name":" 日曜 ","name_cn":"周日","type":2,"air_date":"2024-03-03","air_weekday":7,"extra":"ignored-marker"}]},
             {"weekday":{"id":1},"items":[{"id":"15","name_cn":"周一","air_date":"0000-00-00"}]}]
            """);
        check(calendar.SequenceEqual([new BangumiEntry(42,"日曜","周日",7,2024),new(15,"","周一",1,0)]),"Bangumi 日历分组、双语名称、年份和缺失日期");
        var chosen=BangumiCalendar.Parse("""
            {"data":[{"subject_id":9,"subject_type":1,"subject":{"name":"图书"}},
                     {"subject_id":20,"subject_type":2,"type":3,"subject":{"id":20,"name":"選択","name_cn":"自选","date":"2024-02-29"}}]}
            """);
        check(chosen.Single()==new BangumiEntry(20,"選択","自选",0,2024),"Bangumi 收藏状态不作媒体类型，过滤非动画");
        check(BangumiCalendar.Parse("\uFEFF"+JsonSerializer.Serialize(calendar.Concat(calendar))).SequenceEqual(calendar),"Bangumi 本地脱敏名单往返、相同条目去重");
        Invalid("""[{"id":1,"id":2,"name":"A"}]""","重复 JSON 键");
        Invalid("""[{"id":1,"Id":2,"name":"A"}]""","ID 别名冲突");
        Invalid("""[{"subject_id":1,"subject":{"id":2,"name":"A"}}]""","收藏与条目 ID 冲突");
        Invalid("""[{"id":1,"name":"A"},{"id":1,"name":"B"}]""","同批重名冲突");
        Invalid("""[{"id":1,"name":"\u0001"}]""","标题控制字符");
        Invalid("""[{"id":1,"name":"A","date":"2025-02-29"}]""","无效放送日期");
        Invalid("""[{"weekday":{"id":3},"items":[{"id":1,"name":"A","air_weekday":5}]}]""","星期与分组冲突");
        Invalid("""[{"id":1,"name":"A","weekday":8}]""","星期越界");
        Invalid("""[{"id":1,"name_cn":"  "}]""","标题为空");
        Invalid("""{"data":null}""","非法名单结构");
        Invalid("[]","空名单不覆盖");
        var path=Path.Combine(temp,Guid.NewGuid().ToString("N")+".db");
        using(var s=new Store(path)){
            s.UpsertLibraryShow("demo","日曜","周日",[],"");
            s.UpsertLibraryShow("other","其他","其他",[],"");
            s.SetPermission("demo","tracking",true);
            var prior=s.Shows();
            s.SaveBangumiCalendar(calendar);
            s.SaveBangumiCalendar(chosen);
            s.SaveBangumiCalendar(calendar);
            check(s.BangumiEntries().Select(x=>x.Id).SequenceEqual([15,42,20])&&s.Events().Count(x=>x.Kind=="BANGUMI_IMPORT")==2,"Bangumi 增量不清库、周一开始排序、未知置后、重导幂等");
            check(s.BangumiFor("demo")==null&&s.Events().All(x=>!x.Detail.Contains("ignored-marker")),"Bangumi 同名不自动绑定、事件不保存导入原文");
            s.SaveBangumiCalendar([new(15,"月曜","",0,2025)]);
            check(s.BangumiEntries()[0]==new BangumiEntry(15,"月曜","周一",1,2025),"Bangumi 补全资料不丢失已知信息");
            check(Fails<InvalidOperationException>(()=>s.SaveBangumiCalendar([new(99,"新番","",1,0),calendar[0] with{Year=2023}]))&&s.BangumiEntries().Length==3,"Bangumi 跨批冲突整批回滚");
            check(Fails<InvalidOperationException>(()=>s.BindBangumi("demo",99))&&Fails<InvalidOperationException>(()=>s.BindBangumi("unknown",42)),"Bangumi 拒绝未知名单条目");
            s.BindBangumi("demo",42);
            s.BindBangumi("demo",42);
            check(s.Events().Count(x=>x.Kind=="BANGUMI_BOUND")==1&&s.Shows().SequenceEqual(prior)&&s.Jobs().Count==0,"Bangumi 绑定幂等、不改权限和追番、不派发任务");
            check(Fails<InvalidOperationException>(()=>s.BindBangumi("demo",15))&&Fails<InvalidOperationException>(()=>s.BindBangumi("other",42)),"Bangumi 双向唯一冲突须确认解绑");
            s.RemoveLibraryShow("other");
            check(Fails<InvalidOperationException>(()=>s.BindBangumi("other",15)),"Bangumi 已移出条目禁绑");
            s.RestoreLibraryShow("other");
            s.StartDrill();
            check(Fails<InvalidOperationException>(()=>s.BindBangumi("other",15))&&Fails<InvalidOperationException>(()=>s.UnbindBangumi("demo")),"Bangumi 运行中禁止改绑定");
            s.Stop();
        }
        using(var s=new Store(path)){
            check(s.BangumiFor("demo")==42&&s.BangumiEntries().Length==3,"Bangumi 重开保留名单和绑定");
            s.UnbindBangumi("demo");
            s.UnbindBangumi("demo");
            s.BindBangumi("other",42);
            check(s.BangumiFor("demo")==null&&s.BangumiFor("other")==42&&s.Events().Count(x=>x.Kind=="BANGUMI_UNBOUND")==1,"Bangumi 幂等解绑后手动改绑");
        }
        using var client=new HttpClient(new SubjectHandler());
        var one=await SubjectSearch.Read(client,"https://bgm.tv/subject/123?from=share",0,0,0,default);
        var quarter=await SubjectSearch.Read(client,"",2026,2,0,default);
        check(one.Items.Single()==quarter.Items.Single(),"Bangumi 条目网址与季度筛选命中同一动画，排除下一季");
        using(var roster=new Store(Path.Combine(temp,"manual-tracking.sqlite"))){
            var ids=roster.TrackManualTitles("星河\r\n夏风");
            check(ids.Length==2&&roster.BangumiWatchlist().All(x=>x.Tracking&&!x.Download&&!x.Upload&&x.Subject==0),
                "手填名单仅开启追踪，不代填 Bangumi 归属");
            check(Fails<InvalidOperationException>(()=>roster.TrackManualTitles("新作\n星河"))&&roster.Shows().Count==2,
                "手填冲突整批撤销");
            var owner=roster.AcceptSubjectSearch(one.Items.Single().Entry,roster.Shows().Single(x=>x.Id==ids[0]));
            check(owner==ids[0]&&roster.BangumiFor(owner)==123&&roster.Shows().Count==2,"手填关联 Bangumi 后保留同一名单行");
        }
    }
}
