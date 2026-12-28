using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("Xuji-Watch429-");
const string ani="ani.emmmm.eu.org",site="www.fsdm03.com",cdn="v-cdn.emmmm.eu.org";
const string player="next.xifanacg.com",riceApi="api.xifanacg.com";
const string session="catalog-only-test-token";
const string valid="""[{"title":"星港","id":99}]""";
const string day="""<div class="module-main tab-list"><a href="/voddetail/Test.html" title="星港">星港</a></div>""";
var week="<html>"+string.Concat(Enumerable.Repeat(day,7))+"</html>";
var schedule=new AniChCatalogSchedule(TimeSpan.Zero);
int passed=0;
void Check(bool ok,string message){
    if(!ok)throw new Exception(message);
    Console.WriteLine($"PASS {++passed} {message}");
}
void Sql(string statement,params object[] args){
    using var cx=new SqliteConnection("Data Source="+RuntimePaths.Database);
    cx.Open();using var cmd=cx.CreateCommand();cmd.CommandText=statement;
    for(int i=0;i<args.Length;i++)cmd.Parameters.AddWithValue("$"+i,args[i]);
    cmd.ExecuteNonQuery();
}
void Age(int seconds)=>Sql("""
    UPDATE online_watch_hold SET since=since-$0;
    UPDATE online_watch_probe SET since=since-$0,due=due-$0;
    UPDATE online_watch_catalog_limit SET since=since-$0;
    UPDATE online_watch_public_review SET since=since-$0;
    UPDATE online_watch_rice_catalog SET since=since-$0;
    UPDATE online_watch_review_turn SET due=due-$0 WHERE id=1;
    """,seconds);
Store Seed(out string show,bool authorized=true,bool login=true){
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,Guid.NewGuid().ToString("N"))).FullName;
    var db=new Store(RuntimePaths.Database);
    var entry=new BangumiEntry(11111,"星港","星港",2,2026);
    db.SaveBangumiCalendar([entry]);
    show=db.TrackBangumi(entry);
    db.SetPermission(show,"download",true);
    if(authorized)db.SetSourceDownload("AniCh",true);
    if(login)db.SaveAniChAccount(session,"fixture");
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    return db;
}
Task<SourceHoldReview?> Due(Store db,Probe probe,bool integrated=true,AniChCatalogSchedule? clock=null)=>
    db.ReviewDueCatalogAsync(integrated,db.Control(),default,probe,clock??schedule);
async Task Limited(Store db,Probe response,string? saved=session){
    try{
        await db.ReadManualAniChMetadata(
            ()=>AniChClient.ReadSearchPageAsync("星港",0,saved,default,response),saved,default,schedule:schedule);
        throw new Exception("未记录目录限频");
    }catch(InvalidDataException e)when(e.Message.Contains("暂停")){}
    if(response.Calls!=1||!db.OnlineWatchHolds().Contains(ani))throw new Exception("目录拒绝未保存");
}
try{
    string localShow;
    using(var db=Seed(out localShow)){
        var before=DateTimeOffset.UtcNow;
        await Limited(db,new(ani,"",429,"7200"));
        var state=db.WatchHostStatuses().Single();
        Check(state is {Held:true,Reason:"HTTP 429",CatalogReview:"pending"}&&state.ReviewAfter>=before.AddHours(2),
              "AniCh 实际 HTTP 429 的秒数保留到本机复核期限");
        var probe=new Probe(ani,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0,"未满一小时不发送复核");
        Age(3700);
        Check(await Due(db,probe)==null&&probe.Calls==0,"超过一小时但仍处于服务端等待时间不发送复核");
        long held=db.WatchHostStatuses().Single().HeldSinceUnix!.Value;
        try{
            await db.ReviewSourceHoldAsync("AniCh",ani,held,default,probe);
            throw new Exception("人工读取提前解除冷却");
        }catch(InvalidOperationException){Check(probe.Calls==0,"手动复核也必须遵守同一等待时间");}
    }
    using(var db=new Store(RuntimePaths.Database)){
        var probe=new Probe(ani,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0,"库重新打开后保留等待时间");
        Age(3650);
        Check(await Due(db,probe,false)==null&&probe.Calls==0,"仅自动查集未启动全流程时不复核");
        db.SetScopePaused("preparation","",true);
        Check(await Due(db,probe)==null&&probe.Calls==0,"准备阶段手动暂停时不复核");
        db.SetScopePaused("preparation","",false);
        db.SetScopePaused("show",localShow,true);
        Check(await Due(db,probe)==null&&probe.Calls==0,"唯一授权作品已暂停时不复核");
        db.SetScopePaused("show",localShow,false);
        Sql("INSERT INTO feed_pause VALUES($0,'AniCh','fixture',0,0,'test',-1,'all')",ani);
        Check(await Due(db,probe)==null&&probe.Calls==0,"订阅暂停独立生效");
        Sql("DELETE FROM feed_pause");
        var before=db.Control();
        db.Stop();
        Check(await Due(db,probe)==null&&probe.Calls==0,"主流程停止时不复核");
        db.StartDrill();
        Check(await db.ReviewDueCatalogAsync(true,before,default,probe,schedule)==null&&probe.Calls==0,
              "旧代次不能发起查询");
        db.SetScopePaused("upload","",true);
        Sql("""
            INSERT INTO online_watch VALUES($0,11111,1,$1,'当前没有可用的精确匹配 · AniCh 站点限频待复核',6);
            INSERT INTO online_watch VALUES($0,11111,2,$1,'当前没有可用的精确匹配 · 番薯 暂停待复核',5);
            """,localShow,DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds());
        db.PauseCatalogResponse(cdn,new(429,true,false,null));
        Check(await Due(db,probe) is {Resumed:true,Scheduled:1}&&probe.Calls==1&&
              db.OnlineWatchHolds().SequenceEqual([cdn])&&db.Pauses().Any(x=>x.Scope=="upload"&&x.Paused),
              "仅暂停投稿时可查集，目录恢复不清除 CDN 暂停或投稿开关");
        var states=db.WatchStatuses();
        Check(states.Single(x=>x.Season==1) is {Failures:0} due&&due.Due<=DateTimeOffset.UtcNow&&
              states.Single(x=>x.Season==2).Failures==5&&db.Events().Count(e=>e.Kind=="ONLINE_WATCH_WAKE")==1,
              "只提前唤醒本站受影响的作品，不更改其余查集计划");
        Check(await Due(db,probe)==null&&probe.Calls==1&&db.Events().All(x=>!x.Detail.Contains(session)),
              "已解除的记录不再轮询，事件无登录信息");
    }
    using(var db=Seed(out var show)){
        var row=db.Shows().Single(s=>s.Id==show);
        var state=new OnlineWatchStatus(show,11111,1,DateTimeOffset.UtcNow,"",0);
        var first=new Probe(site,"",429,DateTimeOffset.UtcNow.AddMinutes(85).ToString("r"));
        _=await db.CheckFsdmAfterSwitch(row,state,default,first);
        Check(first.Calls==1&&db.WatchHostStatuses().Single().ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(84),
              "普通目录 WatchHandler 持久保存 HTTP 日期形式的 Retry-After");
        Age(5200);
        var second=new Probe(site,"",429,"8100");
        Check(await Due(db,second) is {Resumed:false}&&second.Calls==1&&
              db.WatchHostStatuses().Single().ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(134),
              "复核再次 429 以新响应为起点延长冷却");
        Age(4000);
        var third=new Probe(site,week);
        Check(await Due(db,third)==null&&third.Calls==0,"重复限频不会退回最初的一小时");
        Age(4200);
        Check(await Due(db,third) is {Resumed:true}&&third.Calls==1&&!db.OnlineWatchHolds().Contains(site),
              "重新到期后仅一次完整的周表匹配可以恢复");
    }
    foreach(var (status,catalog,header) in new (int,bool,string?)[]{
        (401,true,null),(403,false,"9000"),(407,true,null),(412,true,null),(456,false,null),
        (451,true,null),(403,true,"invalid"),
        (503,false,"4500"),(503,true,"bad"),(429,true,"bad"),(429,false,"3600")}){
        using var db=Seed(out _);
        var uri=new Uri("https://"+site+"/label/week.html");
        using var response=new HttpResponseMessage((HttpStatusCode)status);
        if(header!=null)response.Headers.TryAddWithoutValidation("Retry-After",header);
        db.PauseCatalogResponse(site,WatchCatalogBackoff.Measure(response,uri,catalog));
        Age(12000);
        var probe=new Probe(site,week);
        Check(await Due(db,probe)==null&&probe.Calls==0&&db.OnlineWatchHolds().Contains(site),
              $"不恢复 HTTP {status}，目录={catalog}，等待头={header??"无"}");
    }
    using(var db=Seed(out _)){
        db.PauseCatalogResponse(site,new(503,true,true,DateTimeOffset.UtcNow.AddHours(2)));
        Age(3700);
        var good=new Probe(site,week);
        Check(await Due(db,good)==null&&good.Calls==0,"已知公开目录暂时不可用沿用 Retry-After");
        Age(3700);
        Check(await Due(db,good) is {Resumed:true}&&good.Calls==1,"服务端等待结束后公开目录仍可复查");
    }
    void RiceHold(Store db,string category,bool enable=true){
        db.Stop();
        db.SetSourceDownload(Store.FlowId("xfdmnext"),enable);
        db.StartDrill();
        db.WatchStatuses();
        var held=DateTimeOffset.UtcNow.AddHours(-2);
        Sql("""
            INSERT INTO online_watch_hold VALUES($0,$1);
            INSERT INTO events(at,kind,detail) VALUES($2,'ONLINE_WATCH_HOLD',$3);
            """,player,held.ToUnixTimeSeconds(),held.ToString("O"),player+" · "+category);
    }
    using(var db=Seed(out _)){
        RiceHold(db,"HTTP 403");
        var first=new Probe(riceApi,"",403,"8100");
        Check(await Due(db,first) is {Resumed:false}&&first.Calls==1&&
            db.WatchHostStatuses().Single(x=>x.Host==player) is {Held:true,CatalogReview:"pending",CatalogPolicy:"metadataOnly"}&&
            db.MetadataHolds().Contains(player),"稀饭播放站点旧 403 只能核实公开目录，目录仍拒绝时保留全部暂停");
        Age(3700);
        var good=new Probe(riceApi,valid);
        Check(await Due(db,good)==null&&good.Calls==0,"稀饭目录遵守更长服务端期限");
        Age(4500);
        using var restart=new Store(RuntimePaths.Database);
        Check(await Due(restart,good) is {Resumed:false}&&good.Calls==1&&
            restart.WatchHostStatuses().Single(x=>x.Host==player) is {Held:true,CatalogReview:"metadataOnly"}&&
            !restart.MetadataHolds().Contains(player)&&restart.OnlineWatchHolds().Contains(player)&&
            Store.WatchHostPaused(restart.OnlineWatchHolds(),player),"重启后可恢复查集，目录可读绝不推断播放站点恢复");
        Age(86500);
        var again=new Probe(riceApi,valid);
        Check(await Due(restart,again)==null&&again.Calls==0&&restart.Events().Where(e=>e.Kind.StartsWith("ONLINE_WATCH_")).All(e=>
            !e.Detail.Contains("Bearer")&&!e.Detail.Contains("apikey")&&!e.Detail.Contains("星港")),
            "无新目录故障不再探测，事件不含请求头或查询词");
    }
    using(var db=Seed(out _)){
        RiceHold(db,"HTTP 403");
        db.PauseCatalogResponse(riceApi,new(429,true,true,DateTimeOffset.UtcNow.AddHours(3)));
        var good=new Probe(riceApi,valid);
        Check(await Due(db,good)==null&&good.Calls==0,"同服目录和播放均暂停，播放器已到期不能抢跑目录时限");
        Age(10900);
        Check(await Due(db,good) is {Resumed:true}&&good.Calls==1&&db.MetadataHolds().Length==0&&
            db.OnlineWatchHolds().SequenceEqual([player]),"双重暂停只用一次 API 查询恢复目录，保留播放器暂停");
    }
    using(var db=Seed(out _)){
        var later=new BangumiEntry(22222,"银河航线","银河航线",2,2026);
        db.Stop();
        db.SaveBangumiCalendar([new(11111,"星港","星港",2,2026),later]);
        db.SetPermission(db.TrackBangumi(later),"download",true);
        db.StartDrill();
        db.PauseCatalogResponse(site,new(403,true,true,null));
        Age(3700);
        var otherWeek=week.Replace("星港","银河航线");
        var miss=new Probe(site,otherWeek);
        Check(await Due(db,miss) is {Resumed:false}&&miss.Calls==1,"周表不含首部时不误认其他番为成功");
        Age(3700);
        using var restart=new Store(RuntimePaths.Database);
        var found=new Probe(site,otherWeek);
        Check(await Due(restart,found) is {Resumed:true}&&found.Calls==1,"下次到期轮到另一部已授权作品，重新取得精确直证");
    }
    foreach(var reason in new[]{"HTTP 401","HTTP 451","登录或账号权限待核实","来源不明","未授权"}){
        using var db=Seed(out _);
        RiceHold(db,reason=="未授权"?"HTTP 403":reason,reason!="未授权");
        var probe=new Probe(riceApi,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0&&db.MetadataHolds().Contains(player),
            "稀饭保留原暂停，不推断目录授权 "+reason);
    }
    using(var db=Seed(out _)){
        db.Stop();db.SetSourceDownload(Store.FlowId("xfdmnext"),true);db.StartDrill();
        db.PauseCatalogResponse(riceApi,new(403,true,true,null));
        Age(3700);
        var good=new Probe(riceApi,valid);
        Check(await Due(db,good) is {Resumed:true}&&good.Calls==1&&db.OnlineWatchHolds().Length==0,
            "稀饭目录自身的拒绝按原始适配接口核实后可直接恢复");
        using var fake=new HttpRequestMessage(HttpMethod.Post,"https://"+riceApi+"/rest/v1/rpc/search_animes");
        fake.Headers.Authorization=new("Bearer","fixture-account");
        fake.Headers.TryAddWithoutValidation("apikey","fixture-key");
        Check(!Store.BuiltInPublicSearch(fake),"不能把账户授权或替换的请求头识别成内置公开目录");
    }
    foreach(var invalid in new[]{
        new Probe(ani,valid,403),new Probe(ani,"unauthorized"),
        new Probe(ani,"""[{"title":"其他作品","id":99}]"""),
        new Probe(ani,"""[{"title":"星港","id":1},{"title":"星港","id":2}]"""),
        new Probe(ani,"""[{"title":"星港","id":99},{"title":"异名冲突","id":99}]"""),
        new Probe(ani,valid,200,"120"),new Probe(ani,"",502),
        new Probe(site,week,302),new Probe(site,week,401),new Probe(site,"<title>请先登录</title>"+week)}){
        using var db=Seed(out _);
        db.PauseCatalogResponse(invalid.Host,new(429,true,true,null));
        Age(3610);
        var reply=await Due(db,invalid);
        Check(reply is {Resumed:false}&&invalid.Calls==1&&db.WatchHostStatuses().Single() is {Held:true,CatalogReview:null},
              $"复核未得到唯一匹配时保留暂停，HTTP {invalid.Code}");
        Age(86400);
        using var restart=new Store(RuntimePaths.Database);
        var another=new Probe(invalid.Host,valid);
        Check(await Due(restart,another)==null&&another.Calls==0,"没有新 429 的已消费资格跨重启不重试");
    }

    using(var db=Seed(out _)){
        var before=DateTimeOffset.UtcNow;
        db.PauseCatalogResponse(site,new(403,true,true,before.AddHours(3)));
        var gate=new Probe(site,week+"<script src='/_guard/html.js?slider_html'></script>");
        Age(7200);
        Check(await Due(db,gate)==null&&gate.Calls==0,"公开目录 403 仍遵守服务端时限");
        Age(3700);
        Check(await Due(db,gate) is {Resumed:false}&&gate.Calls==1&&
            db.WatchHostStatuses().Single() is {Held:true,CatalogPolicy:"publicCatalog",CatalogFailures:1,
                CatalogReview:"pending",CheckReason:"站点要求滑块验证"},"复查只读一页，滑块验证保留暂停和下次时间");
        Age(3700);
        var refuse=new Probe(site,"",456);
        Check(await Due(db,refuse) is {Resumed:false}&&refuse.Calls==1&&
            db.WatchHostStatuses().Single().ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(119),"重复受限退避到两小时");
        Age(7300);
        var partial=new Probe(site,week.Replace("星港","其他作品"));
        Check(await Due(db,partial) is {Resumed:false}&&partial.Calls==1&&
            db.WatchHostStatuses().Single().ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(239),"不相关作品不能解除暂停，退避到四小时");
        Age(14500);
        using var restart=new Store(RuntimePaths.Database);
        var good=new Probe(site,week);
        Check(await Due(restart,good) is {Resumed:true}&&good.Calls==1&&restart.OnlineWatchHolds().Length==0,
            "跨重启等到下一次完整核实后恢复");
    }
    using(var db=Seed(out _)){
        db.PauseCatalogResponse(site,new(456,true,true,null));
        db.PauseCatalogResponse(ani,new(429,true,true,null));
        Age(3700);
        Sql("UPDATE online_watch_probe SET due=since+3605 WHERE host=$0",site);
        var first=new Probe(ani,valid);
        var other=new Probe(site,week);
        Check(await Due(db,first) is {Resumed:true}&&first.Calls==1,"已有 429 资格仍按到期顺序复查");
        using var parallel=new Store(RuntimePaths.Database);
        Check(await Due(parallel,other)==null&&other.Calls==0,"跨连接全站共用每分钟一次限额");
        Age(65);
        Check(await Due(parallel,other) is {Resumed:true}&&other.Calls==1,"下一分钟轮到其他公开目录");
    }
    using(var db=Seed(out _)){
        var source=new Uri("https://"+site+"/label/week.html");
        using var response=new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.TryAddWithoutValidation("WWW-Authenticate","Basic realm=fixture");
        db.PauseCatalogResponse(site,WatchCatalogBackoff.Measure(response,source,true));
        Age(7300);
        var good=new Probe(site,week);
        Check(await Due(db,good)==null&&good.Calls==0,"带认证要求的 403 不授予公开目录复查资格");
    }
    using(var db=Seed(out _)){
        db.PauseCatalogResponse(site,new(403,true,true,null));
        Age(3700);
        var transient=new Probe(site,"",503,"8100");
        Check(await Due(db,transient) is {Resumed:false}&&transient.Calls==1&&
            db.WatchHostStatuses().Single() is {CatalogReview:"pending"} item&&
            item.ReviewAfter>DateTimeOffset.UtcNow.AddMinutes(134),"已知公开目录短暂中断延后，服从服务端更长期限");
    }
    foreach(var evidence in new[]{"verified","manual","mismatch","oldMedia","expired"}){
        using var db=Seed(out _);
        var reviewed=DateTimeOffset.UtcNow.AddHours(evidence=="expired"?-30:-2);
        var since=reviewed.AddHours(-2).ToUnixTimeSeconds();
        db.PauseCatalogResponse(site,new(403,true,false,null));
        Sql("""
            UPDATE online_watch_hold SET since=$0;
            UPDATE online_watch_probe SET since=$0,due=$1;
            INSERT INTO events(at,kind,detail) VALUES($2,'ONLINE_WATCH_RECHECK',$3)
            """,since,reviewed.ToUnixTimeSeconds()+3601,reviewed.ToString("O"),
            evidence=="oldMedia"?site+" · 站点暂停":
                $"{site} · 站点暂停 · HTTP 403 · {(evidence=="mismatch"?since-1:since)}");
        if(evidence=="manual")Sql("UPDATE online_watch_probe SET due=due+90");
        var good=new Probe(site,week);
        var result=await Due(db,good);
        Check(evidence=="verified"?result is {Resumed:true}&&good.Calls==1:
            result==null&&good.Calls==0&&db.OnlineWatchHolds().Contains(site),
            "仅近期人工目录复查、同一暂停和期限能够迁移自动资格 "+evidence);
    }
    using(var db=Seed(out _)){
        db.PauseCatalogResponse(site,new(403,true,true,null));
        Age(3700);
        using var parallel=new Store(RuntimePaths.Database);
        var conflict=new Probe(site,week,during:()=>{
            parallel.PauseCatalogResponse(site,new(403,true,false,null));
            return Task.CompletedTask;
        });
        Check(await Due(db,conflict)==null&&conflict.Calls==1&&
            db.WatchHostStatuses().Single() is {Held:true,CatalogReview:null},
            "同主机媒体拒绝撤销目录资格，先前在途成功不得解除暂停");
        Age(3800);
        var manual=new Probe(site,"",403);
        var since=db.WatchHostStatuses().Single().HeldSinceUnix!.Value;
        Check(!(await db.ReviewSourceHoldAsync("FSDM",site,since,default,manual)).Resumed&&manual.Calls==1&&
            db.WatchHostStatuses().Single() is {CatalogPolicy:"publicCatalog",CatalogReview:"pending"},
            "人工核实本次拒绝确来自当前授权目录后，才安排后续限时复核");
    }
    using(var db=Seed(out _)){
        db.OnlineWatchHolds();
        Sql("INSERT INTO online_watch_hold VALUES($0,$1)",site,DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds());
        db.PauseCatalogResponse(site,new(429,true,true,null));
        Age(4500);
        var probe=new Probe(site,week);
        Check(await Due(db,probe)==null&&probe.Calls==0,"旧版或手动暂停不会因另一个 429 变成自动候选");
    }
    using(var db=Seed(out _,authorized:false)){
        await Limited(db,new(ani,"",429));
        db.Stop();db.SetSourceDownload("AniCh",true);db.StartDrill();Age(4500);
        var probe=new Probe(ani,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0,"发生限频时尚未授权，事后授权不追认");
    }
    using(var db=Seed(out _)){
        await Limited(db,new(ani,"",429),saved:null);
        Age(4500);
        var probe=new Probe(ani,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0,"临时浏览会话不能替本机账号授予自动复核资格");
    }
    using(var db=Seed(out _)){
        await Limited(db,new(ani,"",429));
        db.Stop();db.ClearAniChAccount();db.StartDrill();Age(4500);
        var probe=new Probe(ani,valid);
        Check(await Due(db,probe)==null&&probe.Calls==0,"退出登录后保留暂停");
        db.Stop();db.SaveAniChAccount("other-session","other");db.StartDrill();
        Check(await Due(db,probe)==null&&probe.Calls==0,"更换登录后不继承旧账号复核资格");
    }
    using(var db=Seed(out _)){
        await Limited(db,new(ani,"",429));Age(4500);
        using var parallel=new Store(RuntimePaths.Database);
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var one=new Probe(ani,valid,during:()=>{ready.TrySetResult();return release.Task;});
        var first=Due(db,one);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try{
            var two=new Probe(ani,valid);
            Check(await Due(parallel,two)==null&&two.Calls==0&&parallel.WatchHostStatuses().Single().CatalogReview=="claimed",
                  "另一个库连接显示已领取且不能重复复核");
            var since=parallel.WatchHostStatuses().Single().HeldSinceUnix!.Value;
            try{
                await parallel.ReviewSourceHoldAsync("AniCh",ani,since,default,two);
                throw new Exception("人工复核重复请求");
            }catch(InvalidOperationException){Check(two.Calls==0,"人工和自动复核互斥");}
            parallel.PauseCatalogResponse(ani,new(429,true,true,DateTimeOffset.UtcNow.AddHours(4)));
        }finally{release.TrySetResult();}
        Check(await first==null&&one.Calls==1&&db.WatchHostStatuses().Single().ReviewAfter>DateTimeOffset.UtcNow.AddHours(3),
              "新的限频使旧成功响应失效");
    }
    using(var db=Seed(out _)){
        await Limited(db,new(ani,"",429));Age(4500);
        Sql("UPDATE online_watch_catalog_limit SET reserved=1");
        Sql("UPDATE online_watch_probe SET due=$0",DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds());
        var current=db.WatchHostStatuses().Single();
        Check(current.CatalogReview=="claimed"&&current.ReviewLabel(DateTimeOffset.UtcNow.AddMinutes(2)).Contains("可复查"),
            "复核窗口过后旧快照不会一直显示正在复查");
        Age(31*86400);
        using var restart=new Store(RuntimePaths.Database);
        var status=restart.WatchHostStatuses().Single();
        var probe=new Probe(ani,valid);
        Check(status is {Held:true,CatalogReview:null}&&status.ReviewLabel(DateTimeOffset.UtcNow).Contains("可复查")&&
              await Due(restart,probe)==null&&probe.Calls==0,"跨月重开保留中断后的暂停，不误报运行，不重发已领取请求");
        Check((await restart.ReviewSourceHoldAsync("AniCh",ani,status.HeldSinceUnix!.Value,default,probe,schedule:schedule)).Resumed&&
              probe.Calls==1,"明确手动复核后仍须取得唯一精确匹配才能解除暂停");
    }
    using(var db=Seed(out _)){
        await Limited(db,new(ani,"",429));Age(4500);
        var gate=new AniChCatalogSchedule(TimeSpan.Zero);
        var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var occupied=gate.Read(()=>release.Task,()=>{},_=>{},default);
        var probe=new Probe(ani,valid);
        var attempt=Due(db,probe,true,gate);
        Check(!attempt.IsCompleted&&probe.Calls==0,"AniCh 复核同查询和读取分集共用请求闸门");
        db.SetScopePaused("preparation","",true);
        release.SetResult(true);await occupied;
        Check(await attempt is not {Resumed:true}&&probe.Calls==0&&db.OnlineWatchHolds().Contains(ani),
              "排队期间新增手动暂停，发请求前重新校验");
        db.SetScopePaused("preparation","",false);
        Check(db.WatchHostStatuses().Single().CatalogReview=="pending"&&await Due(db,probe)==null&&probe.Calls==0,
              "完全未发送的保留复核资格，并遵守本机一分钟退避");
        Age(65);
        Check(await Due(db,probe) is {Resumed:true}&&probe.Calls==1,"恢复后首次实际读取仍可生效");
    }
    void BatchSeed(Store db){
        db.PauseCatalogResponse(ani,new(403,true,true,null));
        db.PauseCatalogResponse(site,new(403,true,true,null));
        Age(3700);
        // Deterministically allow AniCh first, independent of the local clock.
        Sql("UPDATE online_watch_probe SET due=due-5 WHERE host=$0",ani);
    }
    using(var db=Seed(out _)){
        BatchSeed(db);
        db.PauseCatalogResponse(cdn,new(429,true,false,null));
        Age(3700);
        var before=db.Control();
        var requests=new List<string>();
        var responses=new List<SourceHoldReview>();
        var a=new Probe(ani,valid,403);
        var b=new Probe(site,week);
        Check(db.ReviewableSourceHoldCount()==2,"手动复查只选唯一授权的已到期目录，不选媒体主机");
        var report=await db.ReviewSourceHoldsAsync(default,new Immediate(responses.Add),host=>{
            if(responses.Count!=requests.Count)throw new Exception("并行发送了多个目录请求");
            requests.Add(host);
            return host==ani?a:host==site?b:throw new Exception("媒体地址不应被访问");
        },schedule);
        Check(requests.SequenceEqual([ani,site])&&a.Calls==1&&b.Calls==1&&responses.SequenceEqual(report.Results)&&
            report is {Held:3,Eligible:2,Resumed:1,Skipped:1,Interrupted:false}&&report.Results[0].Resumed==false&&
            db.OnlineWatchHolds().Order().SequenceEqual(new[]{ani,cdn}.Order())&&db.Control()==before,
            "手动逐站串行，每站只读一次，首站拒绝不影响下一站，仅解除验证成功的目录");
        var never=new Probe(site,week);
        var second=await db.ReviewSourceHoldsAsync(default,transport:_=>never,schedule:schedule);
        Check(second.Eligible==0&&never.Calls==0&&db.Events().All(e=>!e.Detail.Contains(session))&&
            !report.Message.Contains(session),"重复点击遵守拒绝后的等待时限且摘要没有登录信息");
        Age(4000);
        Check(await Due(db,never)==null&&never.Calls==0,"手动复查拒绝不增加任何 403 自动请求");
    }
    using(var db=Seed(out _,authorized:false)){
        BatchSeed(db);
        _=db.FeedPauses();
        Sql("INSERT INTO feed_pause VALUES($0,'FSDM','fixture',0,0,'test',-1,'all')",site);
        var probe=new Probe(site,week);
        var result=await db.ReviewSourceHoldsAsync(default,transport:_=>probe,schedule:schedule);
        Check(result.Eligible==0&&probe.Calls==0&&db.FeedPauses().Count==1,"未授权来源和订阅暂停不进入批量复查");
        Sql("DELETE FROM feed_pause");
        Sql("INSERT INTO online_watch_hold VALUES($0,$1)",site.ToUpperInvariant(),DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds());
        Check(db.ReviewableSourceHoldCount()==0,"同一主机有冲突的暂停记录时不推断身份");
        Sql("DELETE FROM online_watch_hold WHERE host=$0",site.ToUpperInvariant());
        db.Stop();
        db.EnableSource("FSDM",false);
        Check(db.ReviewableSourceHoldCount()==0,"关闭来源不发复查请求");
    }
    using(var db=Seed(out _,login:false)){
        BatchSeed(db);
        db.PauseCatalogResponse(site,new(429,true,true,DateTimeOffset.UtcNow.AddHours(3)));
        var held=new Probe(site,week);
        Check((await db.ReviewSourceHoldsAsync(default,transport:_=>held,schedule:schedule)).Eligible==0&&
            held.Calls==0,"未登录的 AniCh 和未到 Retry-After 的站点均跳过");
    }
    foreach(var reason in new[]{"代次","网络策略","追踪授权","取消","新的等待期"}){
        using var db=Seed(out var work);
        BatchSeed(db);
        using var cancel=new CancellationTokenSource();
        var first=new Probe(ani,valid);
        var second=new Probe(site,week);
        var progress=new Immediate(_=>{
            switch(reason){
                case "代次": db.Stop();db.StartDrill();break;
                case "网络策略": SourceNetwork.Mode="直连";break; // only the isolated test folder
                case "追踪授权": db.SetPermission(work,"download",false);break;
                case "取消": cancel.Cancel();break;
                case "新的等待期": db.PauseCatalogResponse(site,new(429,true,true,DateTimeOffset.UtcNow.AddHours(2)));break;
            }
        });
        try{
            var report=await db.ReviewSourceHoldsAsync(cancel.Token,progress,host=>host==ani?first:second,schedule);
            Check(reason!="取消"&&report.Interrupted==(reason!="新的等待期")&&report.Results.Length==1&&
                first.Calls==1&&second.Calls==0&&db.OnlineWatchHolds().Contains(site),reason+"变化后不发送剩余旧请求");
        }catch(OperationCanceledException)when(reason=="取消"&&cancel.IsCancellationRequested){
            Check(first.Calls==1&&second.Calls==0&&db.OnlineWatchHolds().Contains(site),"退出取消不继续访问下一站");
        }
    }
    using(var db=Seed(out _)){
        BatchSeed(db);
        var first=new Probe(ani,valid,during:()=>{db.Stop();return Task.CompletedTask;});
        var second=new Probe(site,week);
        var report=await db.ReviewSourceHoldsAsync(default,transport:host=>host==ani?first:second,schedule:schedule);
        Check(report.Interrupted&&report.Resumed==0&&first.Calls==1&&second.Calls==0&&db.OnlineWatchHolds().Length==2,
            "站点返回成功前运行代次变化，保留暂停且不访问第二站");
    }
    Console.WriteLine($"PASS {passed} 项，隔离数据库、模拟目录响应，未请求站点或媒体。");
}finally{
    RuntimePaths.TestDirectory=null;
    SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName.TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\')&&
       root.Name.StartsWith("Xuji-Watch429-",StringComparison.Ordinal)&&!root.Attributes.HasFlag(FileAttributes.ReparsePoint))
        root.Delete(true);
}

sealed class Immediate(Action<SourceHoldReview> report):IProgress<SourceHoldReview>{
    public void Report(SourceHoldReview value)=>report(value);
}
sealed class Probe(string host,string body,int code=200,string? header=null,Func<Task>? during=null):HttpMessageHandler{
    internal string Host=>host;
    internal int Code=>code;
    internal int Calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        bool rice=host=="api.xifanacg.com";
        if(++Calls!=1||request.RequestUri is not {Scheme:"https",IsDefaultPort:true} uri||uri.IdnHost!=host||
           (rice?!Store.BuiltInPublicSearch(request)||request.Headers.Contains("Cookie"):
            request.Method!=HttpMethod.Get||uri.AbsolutePath!=(host=="www.fsdm03.com"?"/label/week.html":"/bangumi/search")))
            throw new Exception("禁止额外请求或改换端点");
        if(during!=null)await during().WaitAsync(ct);
        var result=new HttpResponseMessage((HttpStatusCode)code){
            RequestMessage=request,
            Content=new StringContent(body,Encoding.UTF8,host=="www.fsdm03.com"?"text/html":"application/json")
        };
        if(header!=null)result.Headers.TryAddWithoutValidation("Retry-After",header);
        return result;
    }
}
