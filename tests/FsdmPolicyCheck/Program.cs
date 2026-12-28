using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Xuji.Core;

RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-Fsdm-").FullName;
using var db=new Store(RuntimePaths.Database);
var entry=new BangumiEntry(123456,"星港","星港",1,2026);
db.SaveBangumiCalendar([entry]);
var show=db.TrackBangumi(entry);
db.PinSource(show,1,"FSDM");
db.SetPermission(show,"download",true);
db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
const string site="www.fsdm03.com";
const string week="/label/week.html";
const string detail="/voddetail/Example12.html";
const string day="""<div class="module-main tab-list"><a href="/voddetail/Example12.html" title="星港">星港</a></div>""";
const string html="""<html><body><h1>星港</h1><a href="/vodplay/Example12-3-8.html">第1集</a></body></html>""";
const string gate="""<script src="/_guard/html.js?slider_html"></script>""";
string Week(int days)=>"<html><body>"+string.Concat(Enumerable.Repeat(day,days))+"</body></html>";
int passed=0;
void Check(bool ok,string name){
    if(!ok)throw new Exception(name);
    Console.WriteLine($"PASS {++passed} {name}");
}
{
    var current=db.Shows().Single(s=>s.Id==show);
    var candidates=Enumerable.Range(1,22).Select(i=>"source-"+i).ToArray();
    var seen=new List<string>();int left=0;
    var at=DateTimeOffset.UtcNow;
    for(int batch=0;batch<6;batch++){
        var part=db.ScheduleDiscoveries(current,entry.Id,1,candidates,n=>left=n,at);
        Check(part.Count<=4&&part.Count!=0&&!part.Intersect(seen).Any(),"同一轮最多四个新目录，不反复查首批");
        foreach(var p in part)db.RememberDiscovery(current,entry.Id,1,p,at);
        seen.AddRange(part);
    }
    Check(left==0&&seen.SequenceEqual(candidates),"22 个目录全覆盖且顺序不变");
    Check(db.ScheduleDiscoveries(current,entry.Id,1,candidates,null,at.AddHours(1)).Count==0,"同名同季未到冷却不反复搜索");
    Check(db.ScheduleDiscoveries(current,entry.Id,1,candidates,null,at.AddHours(4)).Count==4&&
        db.ScheduleDiscoveries(current,entry.Id,2,candidates,null,at).Count==4,"冷却到期继续，新季不共用旧记录");
    seen.Clear();
    for(int batch=1;batch<=6;batch++){
        var visit=at.AddHours(5*batch);
        var part=db.ScheduleDiscoveries(current,entry.Id,1,candidates,null,visit);
        foreach(var id in part)db.RememberDiscovery(current,entry.Id,1,id,visit);
        seen.AddRange(part);
    }
    Check(seen.Take(22).SequenceEqual(candidates)&&seen.Skip(22).SequenceEqual(candidates.Take(2)),
        "每五小时才轮到本番时，已查站点按最久未查轮转，不反复只查首四站");
    Check(db.ScheduleDiscoveries(current,entry.Id,1,[..candidates,"new-site"],null,at.AddHours(35)).First()=="new-site",
        "新增目录仍优先于到期的已查站点");
}
async Task Refused(Func<Task> step,string text,string name){
    try{await step();}
    catch(Exception e)when(e is InvalidOperationException or InvalidDataException&&e.Message.Contains(text)){
        Check(true,name);return;
    }
    throw new Exception(name);
}
async Task<OnlineSourceResult> Search(Fake page)=>(await db.SearchOnlineCoreAsync(show,1,page,onlySource:"FSDM")).Single();
foreach(int n in new[]{0,6,8}){
    var result=await Search(new Fake(week,Week(n)));
    Check(result.Status.Contains($"实际识别到 {n} 个")&&!result.Status.Contains("验证")&&result.Count==0,$"日期分组 {n} 不误判、不写入");
}
var empty=await Search(new Fake(week,Week(7).Replace("href","data-missing")));
Check(empty.Status.Contains("作品链接")&&!empty.Status.Contains("验证"),"完整周表无链接只报结构");
var denied=await Search(new Fake(week,Week(7),HttpStatusCode.Forbidden));
Check(denied.Status.Contains("403")&&!denied.Status.Contains("滑块"),"403 不臆测滑块");
var broken=await Search(new Fake(week,"",fail:true));
Check(broken.Status.Contains("传输中断")&&!broken.Status.Contains("验证"),"连接中断不当作站点验证");
var partial=await Search(new Fake(week,Week(6),truncated:true));
Check(partial.Status.Contains("传输中断"),"长度不符优先识别为传输中断");
var guard=await Search(new Fake(week,gate));
Check(guard.Status.Contains("滑块验证")&&guard.Status.Contains("完成验证并读取当前搜索结果"),"双标记的站点提示指明读回动作");
var ambiguous=await Search(new Fake(week,Week(7)+"<script src='/_guard/html.js'></script>"));
Check(ambiguous.Count==0&&!ambiguous.Status.Contains("滑块")&&ambiguous.Status.Contains("验证"),"单标记暂停且不指定挑战类型");
var blocked=await Search(new Fake(week,"<title>Just a moment</title>"));
Check(blocked.Status.Contains("验证")&&!blocked.Status.Contains("滑块"),"其他站点限制独立识别");
Check(db.SourceCandidates(show,1).Length==0,"异常页不能生成候选");
async Task Auto(string body){
    var handler=new Fake(week,body);
    db.StartDrill();
    try{await db.BindWatchSources(show,1,()=>{},null,default,id=>id=="FSDM"?handler:throw new Exception("非预期来源"));}
    finally{db.Stop();}
    Check(handler.Calls==1,"仅一次模拟周表读取");
}
await Auto(Week(6));
Check(db.OnlineWatchHolds().Length==0,"周表分组不全不产生持久暂停");
await Auto(gate);
Check(db.OnlineWatchHolds().SequenceEqual([site]),"自动追踪收到验证页后持久暂停");
Check(db.Events().Single(x=>x.Kind=="ONLINE_WATCH_HOLD").Detail==site+" · 站点要求滑块验证",
    "首条暂停事件保存域名和具体原因");
var normal=new Fake(week,Week(7));
var hold=await Search(normal);
Check(normal.Calls==0&&hold.Status.Contains("复核后恢复"),"暂停时不自动读回，显示恢复方式");
var since=db.WatchHostStatuses().Single(h=>h.Host==site).HeldSinceUnix!.Value;
await Refused(()=>db.ReviewSourceHoldAsync("FSDM",site,since,default,normal),"一小时","保留现有冷却期");
using(var connection=new SqliteConnection("Data Source="+RuntimePaths.Database)){
    connection.Open();
    using var command=connection.CreateCommand();
    command.CommandText="UPDATE online_watch_hold SET since=since-3601";
    if(command.ExecuteNonQuery()!=1)throw new Exception("临时库时间夹具异常");
    command.CommandText="""
        INSERT INTO online_watch VALUES($show,123456,1,$later,'当前没有可用的精确匹配 · 番薯 暂停待复核、稀饭 暂停待复核、AniCh 备选 暂停待复核',7);
        INSERT INTO online_watch VALUES($show,123456,2,$later,'当前没有可用的精确匹配 · 稀饭 暂停待复核',7);
        INSERT INTO online_watch VALUES($show,123456,3,$later,'网络连接中断，等待自动复查',4);
        """;
    command.Parameters.AddWithValue("$show",show);
    command.Parameters.AddWithValue("$later",DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds());
    command.ExecuteNonQuery();
}
Check((await Search(normal)).Status.Contains("暂停")&&normal.Calls==0,"冷却届满也需操作员复核");
var liveWeek=new Fake(week,Week(7));
var resumed=await db.ReviewSourceHoldAsync("FSDM",site,since-3601,default,liveWeek);
Check(resumed is {Resumed:true,Scheduled:1}&&liveWeek.Calls==1,"恢复必须取得本次完整周表");
var schedule=db.WatchStatuses();
Check(schedule.Single(x=>x.Season==1) is {Failures:0} reset&&reset.Due<=DateTimeOffset.UtcNow&&
    schedule.Where(x=>x.Season>1).All(x=>x.Failures>0&&x.Due>DateTimeOffset.UtcNow.AddHours(11))&&
    db.Events().Count(x=>x.Kind=="ONLINE_WATCH_WAKE")==1,"确认恢复后只唤醒该站点受阻条目，不再多等 12 小时");
Check(db.ManualSearchPage(show,1,"FSDM").AbsolutePath==week,"复核恢复原周表入口");
var good=await Search(normal);
Check(good.ExactLink=="https://"+site+detail&&normal.Calls==1,"显式读取正常周表后重新匹配");
db.BindSource(db.SourceCandidates(show,1).Single(),true);
var hit=db.SourceCandidates(show,1).Single();
await db.RefreshOnlineEpisodesCoreAsync(hit,true,new Fake(detail,html));
var route=db.SourceRoutes(show,1).Single();
Check(route.Line=="原站线路 3"&&route.Episode==1,"正常作品详情保留线路 3");
var target=await db.ResolvePlayPageAsync(route,default,(uri,_)=>uri.AbsolutePath==detail?Task.FromResult(html):throw new Exception("仅模拟详情"));
Check(target.AbsolutePath=="/vodplay/Example12-3-8.html","按实际集号匹配播放位置，不访问播放页");
await Refused(()=>db.RefreshOnlineEpisodesCoreAsync(hit,true,new Fake(detail,gate)),"滑块验证","详情提示不引导到未经证实的订阅");
await Refused(()=>db.RefreshOnlineEpisodesCoreAsync(hit,true,new Fake(detail,"<html>missing</html>")),"唯一的作品标题","详情缺标题按版式异常处理");
await Refused(()=>db.RefreshOnlineEpisodesCoreAsync(hit,true,new Fake(detail,"",fail:true)),"传输中断","详情响应中断单独说明");
var cancelled=new Fake(detail,html);
try{
    await db.RefreshOnlineEpisodesCoreAsync(hit,true,cancelled,new CancellationToken(true));
    throw new Exception("用户取消未正常传递");
}catch(OperationCanceledException){Check(cancelled.Calls==0,"主动取消不重试、不误报断网");}
await Search(new Fake(week,Week(4)));
Check(db.SourceRoutes(show,1).Single()==route&&db.SourceCandidates(show,1).Single()==hit,"异常后原绑定和分集映射稳定");
Console.WriteLine($"PASS {passed} 项，隔离临时库，零外网，未使用真实账号或媒体。");

sealed class Fake(string path,string body,HttpStatusCode code=HttpStatusCode.OK,bool fail=false,bool truncated=false):HttpMessageHandler{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(++Calls!=1||request.Method!=HttpMethod.Get||request.RequestUri?.AbsoluteUri!="https://www.fsdm03.com"+path)
            throw new Exception("不允许额外请求");
        if(fail)throw new HttpRequestException(HttpRequestError.ResponseEnded,"test");
        var content=new StringContent(body,Encoding.UTF8,"text/html");
        if(truncated)content.Headers.ContentLength=Encoding.UTF8.GetByteCount(body)+9;
        return Task.FromResult(new HttpResponseMessage(code){Content=content,RequestMessage=request});
    }
}
