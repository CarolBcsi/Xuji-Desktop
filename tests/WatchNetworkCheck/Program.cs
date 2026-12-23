using System.Net;
using System.Net.Sockets;
using System.Text;
using Xuji.Core;
using Change=Xuji.Core.WatchNetworkChange;

int checks=0;
void Check(bool value,string description){
    if(!value)throw new Exception(description);
    Console.WriteLine($"PASS {++checks} {description}");
}
var root=Directory.CreateTempSubdirectory("Xuji-WatchNetwork-").FullName;
RuntimePaths.TestDirectory=root;
await CatalogPolicyChecks.Run(Check);
var proxy=new WatchNetworkState(true,true);
var direct=new WatchNetworkState(true,false);
var offline=new WatchNetworkState(false,null);
var monitor=new WatchNetworkRecovery();
Check(monitor.Observe(proxy,0)==Change.Starting&&!monitor.Waiting,"初始代理状态只显示，不触发切网操作");
Check(monitor.Observe(direct,100)==Change.None&&monitor.Observe(proxy,150)==Change.None,"瞬时代理切换不触发检查");
Check(monitor.Observe(direct,1000)==Change.None&&monitor.Observe(direct,5999)==Change.None&&
      monitor.Observe(direct,6000)==Change.Direct&&monitor.Observe(direct,9000)==Change.None,"直连稳定后只触发一次");
Check(monitor.Observe(offline,11000)==Change.Offline&&monitor.Waiting&&monitor.Observe(offline,20000)==Change.None,"离线阶段不重复报告");
Check(monitor.Observe(direct,21000)==Change.None&&monitor.Waiting&&monitor.Observe(direct,26000)==Change.Restored&&!monitor.Waiting,
      "普通断网恢复与关闭代理分别处理");
Check(monitor.Observe(proxy,27000)==Change.None&&monitor.Observe(proxy,34000)==Change.Proxy&&
      monitor.Observe(offline,35000)==Change.Offline&&monitor.Observe(direct,36000)==Change.None&&
      monitor.Observe(direct,42000)==Change.Direct&&!monitor.Waiting,"关闭代理时临时断网仍只判定一次直连");
var disconnected=new WatchNetworkRecovery();
Check(disconnected.Observe(offline,0)==Change.Offline&&disconnected.Observe(direct,6000)==Change.None&&
      disconnected.Observe(direct,12000)==Change.Restored,"离线启动后可继续原循环");
var unknown=new WatchNetworkRecovery();
Check(unknown.Observe(new(true,null),0)==Change.Starting&&unknown.Observe(direct,10000)==Change.None,
      "无法判断系统代理的初始状态不误报直连切换");
foreach(var error in new[]{HttpRequestError.ConnectionError,HttpRequestError.NameResolutionError,HttpRequestError.ResponseEnded,HttpRequestError.ProxyTunnelError})
    Check(WatchNetworkRecovery.Temporary(new IOException("连接",new HttpRequestException(error))),"识别可恢复传输故障 "+error);
Check(WatchNetworkRecovery.Temporary(new HttpIOException(HttpRequestError.ResponseEnded))&&
    WatchNetworkRecovery.Temporary(new IOException("传输中断",new SocketException((int)SocketError.ConnectionReset)))&&
    WatchNetworkRecovery.Temporary(new TimeoutException()),"读取分段中断、连接重置和连接超时");
const string refused="由于目标计算机积极拒绝，无法连接。";
var socket=new SocketException((int)SocketError.ConnectionRefused);
foreach(var err in new Exception[]{socket,new HttpRequestException(HttpRequestError.ConnectionError,refused),
    new HttpRequestException(refused,socket),new IOException(refused,new HttpRequestException(HttpRequestError.ConnectionError,refused,socket))})
    Check(WatchNetworkRecovery.Temporary(err)&&!Store.WatchHold(err),"套接字被拒绝只作临时连接失败 "+err.GetType().Name);
foreach(var err in new Exception[]{new HttpRequestException(HttpRequestError.ConnectionError,"站点拒绝访问",socket),
    new HttpRequestException(HttpRequestError.ProxyTunnelError,"",socket,HttpStatusCode.ProxyAuthenticationRequired),
    new InvalidDataException("媒体被拒绝"),new InvalidDataException("站点要求验证"),new InvalidDataException("已暂停"),
    new PlayRateLimitedException(TimeSpan.FromMinutes(2)),new IOException("失败",new InvalidDataException("拒绝访问"))})
    Check(Store.WatchHold(err),"明确的拒绝、暂停、验证和限流仍然阻断 "+err.GetType().Name);
foreach(var error in new Exception[]{new IOException("文件不可用"),new HttpRequestException(HttpRequestError.SecureConnectionError),
    new HttpRequestException(HttpRequestError.ConnectionError,statusCode:HttpStatusCode.Forbidden),
    new InvalidDataException("站点要求验证"),new PlayRateLimitedException(TimeSpan.FromMinutes(1)),
    new UnauthorizedAccessException(),new OperationCanceledException()})
    Check(!WatchNetworkRecovery.Temporary(error),"不提前重查 "+error.GetType().Name);
var now=DateTimeOffset.UtcNow;
var waiting=new OnlineWatchStatus("Test",401,1,now.AddHours(2),WatchNetworkRecovery.Retry+" · 暂缓复查",3);
Check(WatchNetworkRecovery.Recoverable(waiting,now)&&!WatchNetworkRecovery.Recoverable(waiting with{Due=now},now),"只唤醒未来有明确连接故障的任务");
var pass=new WatchOutcome();
const string complete="读集 1/1 源 · 新观察 12 条";
const string legacyMatch="没有精确匹配的已授权来源。 番薯、AniCh 暂停待复核。";
Check(WatchOutcome.Present(WatchNetworkRecovery.Retry+" · "+complete).StartsWith(complete)&&
    WatchOutcome.Present(WatchNetworkRecovery.Retry+" · "+legacyMatch).StartsWith(legacyMatch),"旧记录先显示分集结果或匹配状态，不推断具体失败来源");
pass.Interrupted("api.bgm.tv","超时");
var partial=pass.Summary(complete,pass.FailedHosts,h=>h);
Check(partial.StartsWith(complete)&&partial.Contains("Bangumi 排期 超时")&&WatchNetworkRecovery.Recoverable(waiting with{Status=partial},now),"读集成功、排期超时分别呈现，保留自动复查");
var heldOnly=pass.Summary(complete,[],h=>h);
Check(heldOnly==complete&&!WatchNetworkRecovery.Recoverable(waiting with{Status=heldOnly},now),"已暂停的站点不触发切网提前唤醒");
var none=new WatchOutcome();
none.Note("原站 FSDM","站点需要验证，未尝试其他名称");
none.Note("AniCh","暂停待复核");
none.Note("xfdmnext","无可识别候选");
var verdict=none.Summary("当前没有可用的精确匹配",[],h=>h);
Check(verdict.Contains("番薯 站点验证待复核")&&verdict.Contains("AniCh 暂停待复核")&&verdict.Contains("稀饭 未找到候选")&&
    !WatchNetworkRecovery.Recoverable(waiting with{Status=verdict},now),"验证、暂停、无候选互不混淆，无传输失败时不加速");
none.Interrupted("api.xifanacg.com","HTTP 503");
var unavailable=none.Summary("当前没有可用的精确匹配",none.FailedHosts,h=>h);
Check(!unavailable.Contains("未找到候选")&&unavailable.Contains("稀饭 HTTP 503")&&WatchNetworkRecovery.Recoverable(waiting with{Status=unavailable},now),
    "单站故障按实际 HTTP 状态显示，不误判为搜索无结果");
var safe=new WatchOutcome();
safe.Note("AniCh",new InvalidOperationException("未登录，请访问 https://example.invalid/private"));
safe.Note("xfdmnext",new HttpRequestException(HttpRequestError.NameResolutionError));
var safeStatus=safe.Summary(complete,[],h=>h);
Check(safeStatus.Contains("登录待核对")&&safeStatus.Contains("域名解析失败")&&!safeStatus.Contains("example.invalid"),"保存诊断类别，不保存原始异常地址");
Check(Store.WatchReason(new TimeoutException()).Contains("超时")&&
    Store.WatchReason(new HttpRequestException("https://example.invalid/private",null,HttpStatusCode.NotFound))=="媒体请求 HTTP 404"&&
    Store.WatchReason(new UnauthorizedAccessException()).Contains("本机")&&
    Store.WatchReason(new InvalidDataException("站点要求滑块验证")).Contains("验证"),"线路超时、媒体 404、本机访问受限、站点验证分开报告");
Check(!Store.WatchHold(new UnauthorizedAccessException("拒绝访问本机目录")),"本机目录拒绝访问不会暂停远端站点");
foreach(string state in new[]{"正在查询","站点要求验证","HTTP 403","限频等待","成功","季号或年份冲突，未联网"})
    Check(!WatchNetworkRecovery.Recoverable(waiting with{Status=state},now),"保留原排期 "+state);
Check(Enumerable.Range(1,7).Select(WatchNetworkRecovery.DelayMinutes).SequenceEqual([2,4,8,16,30,30,30]),"连续网络故障采用受限退避");
monitor.ReserveCalendar(401);
Check(!monitor.CalendarReady(401,now.AddDays(1)),"普通日历预约不触发自动重试");
Check(monitor.RetryCalendar(now)&&!monitor.CalendarReady(401,now)&&monitor.CalendarReady(401,now.AddMinutes(2)),
    "临时断网后仅为本次日历启用延迟复查");
monitor.WakeCalendar(now);
Check(monitor.CalendarReady(401,now)&&!monitor.CalendarReady(402,now),"网络恢复可提前唤醒同日临时失败");
monitor.ReserveCalendar(401);
Check(monitor.RetryCalendar(now)&&!monitor.CalendarReady(401,now.AddMinutes(14))&&monitor.CalendarReady(401,now.AddMinutes(15)),
    "再次断网延长日历重试间隔");
monitor.ReserveCalendar(401);
Check(!monitor.RetryCalendar(now)&&!monitor.CalendarReady(401,now.AddDays(1))&&
      !new WatchNetworkRecovery().CalendarReady(401,now.AddDays(1)),"最多两次临时重试，不跨进程恢复预约");

const string host="www.fsdm03.com";
const string fixture="<div class='module-main tab-list'><a href='/voddetail/Star.html' title='星港'>星港</a></div>";
var html="<html><body>"+string.Concat(Enumerable.Repeat(fixture,7))+"</body></html>";
using(var rejected=new Reply(-407,""))
using(var other=new Reply(200,html,true))
using(var client=new HttpClient(new SourceNetwork(rejected,other))){
    try{
        await client.GetAsync("https://www.fsdm03.com/label/week.html");
        throw new Exception("代理要求认证时不应换路");
    }catch(HttpRequestException e)when(e.StatusCode==HttpStatusCode.ProxyAuthenticationRequired){
        Check(rejected.Calls==1&&other.Calls==0,"代理隧道抛出 HTTP 407 后不尝试其他连接");
    }
}
async Task Scenario(string name,Reply reply,bool pause,bool permit=true,bool allow=true,bool authorize=true){
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
    using var db=new Store(RuntimePaths.Database);
    var entry=new BangumiEntry(401,"星港","星港",1,2026);
    db.SaveBangumiCalendar([entry]);
    var show=db.TrackBangumi(entry);
    db.SetPermission(show,"download",permit);
    db.SetSourceDownload("FSDM",authorize);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
    db.StartDrill();
    if(!allow)db.SetScopePaused("show",show,true);
    var before=db.Control();
    var row=db.Shows().Single(x=>x.Id==show);
    var current=waiting with{Show=show};
    var result=await db.CheckFsdmAfterSwitch(row,current,default,reply);
    bool eligible=permit&&allow&&authorize;
    Check(reply.Calls==(eligible?1:0)&&db.OnlineWatchHolds().Contains(host)==pause&&
        result.Contains(eligible?(pause?"待复核":reply.Valid?"周表可读":"暂未核实"):"未获"),name+" · "+result);
    Check(db.Control()==before&&db.Shows().Single(x=>x.Id==show)==row&&db.SourceCandidates(show,1).Length==0&&
        !db.Events().Any(x=>x.Kind is "SOURCE_BIND" or "PUBLISH" or "ONLINE_WATCH_REVIEW"),
        name+" 未改变代次、授权、绑定或触发投稿");
    if(pause){
        using var second=new Reply(200,html,true);
        var notice=await db.CheckFsdmAfterSwitch(row,current,default,second);
        Check(second.Calls==0&&notice.Contains("待复核")&&db.OnlineWatchHolds().Contains(host),
            name+" 再次切换不会解封或请求暂停站点");
    }
    using var stop=new CancellationTokenSource();
    stop.Cancel();
    try{
        await db.CheckFsdmAfterSwitch(row,current,stop.Token,reply);
        throw new Exception("取消后仍继续");
    }catch(OperationCanceledException){
        Check(reply.Calls==(eligible?1:0),name+" 用户停止后不重试");
    }
}
await Scenario("未授权下载",new(200,html,true),false,permit:false);
await Scenario("作品已暂停",new(200,html,true),false,allow:false);
await Scenario("未授权来源",new(200,html,true),false,authorize:false);
await Scenario("有效的完整周表",new(200,html,true),false);
await Scenario("六天残缺不误认成功",new(200,string.Concat(Enumerable.Repeat(fixture,6))),false);
await Scenario("验证页",new(200,"<html><title>Just a moment</title></html>"),true);
await Scenario("拒绝访问",new(403,html),true);
await Scenario("站点限流",new(429,html),true);
await Scenario("代理隧道认证",new(-407,""),true);
await Scenario("服务端要求等待",new(503,html,delay:true),true);
await Scenario("DNS 暂时不可用",new(0,""),false);
Console.WriteLine($"全部通过 {checks} 项，HTTP 仅使用离线处理器。");

sealed class Reply(int status,string html,bool valid=false,bool delay=false):HttpMessageHandler {
    internal int Calls;
    internal bool Valid=>valid;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(++Calls!=1||request.Method!=HttpMethod.Get||request.RequestUri?.AbsoluteUri!="https://www.fsdm03.com/label/week.html"||
           request.Content!=null||request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))
            throw new Exception("只允许一次不含账号和认证的公开周表请求");
        if(status==0)throw new HttpRequestException(HttpRequestError.NameResolutionError);
        if(status==-407)throw new HttpRequestException(HttpRequestError.ProxyTunnelError,statusCode:HttpStatusCode.ProxyAuthenticationRequired);
        var response=new HttpResponseMessage((HttpStatusCode)status){
            RequestMessage=request,Content=new StringContent(html,Encoding.UTF8,"text/html")
        };
        if(delay)response.Headers.RetryAfter=new(TimeSpan.FromMinutes(20));
        return Task.FromResult(response);
    }
}
