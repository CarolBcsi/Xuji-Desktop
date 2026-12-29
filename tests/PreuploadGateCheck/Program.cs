using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xuji.Core;

if(args.Length!=0||!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("仅限 E 盘隔离临时目录，无参数。");
var root=Directory.CreateTempSubdirectory("Xuji-Preupload-").FullName;
MediaEngine.RejectLinks(root);
RuntimePaths.TestDirectory=root;
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
var token=timeout.Token;
using var left=new Store(RuntimePaths.Database);
using var right=new Store(RuntimePaths.Database);
string path=Path.Combine(root,"fixture.mp4");
File.WriteAllBytes(path,new byte[1048577]);
var clock=new VirtualPreuploadSchedule();
var progress=new TicketUpdates();
void Check(bool valid,string message){
    if(!valid)throw new Exception(message);
    Console.WriteLine("PASS "+message);
}
async Task<T> Refused<T>(Task action)where T:Exception{
    try{await action;}
    catch(T error){return error;}
    throw new Exception("预期拦截 "+typeof(T).Name);
}
async Task<string> Upload(long uid,Store db,Peer peer,VirtualPreuploadSchedule schedule,CancellationToken ct,
    Action? prefix=null){
    using var creator=new NativeCreator(peer,peer){FixtureSchedule=schedule};
    typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(uid,"隔离账号"));
    using var stream=File.OpenRead(path);
    return await creator.Transfer(stream,()=>{},progress,ct,checkCompletedPrefix:prefix,preuploadStore:db);
}
var put=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var a=new Peer(clock){Put=async ct=>{put.TrySetResult();await release.Task.WaitAsync(ct);}};
var b=new Peer(clock);
var first=Upload(71,left,a,clock,token);
await put.Task.WaitAsync(token);
await Upload(71,right,b,clock,token);
Check(!first.IsCompleted&&b.Starts.Single()-a.Starts.Single()==TimeSpan.FromSeconds(30)&&b.Merges==1,
    "同账号两个实例的 GET 间隔 30 秒，第二路可在第一路 PUT 阻塞时完成");
release.TrySetResult();
await first;
Check(progress.Steps.TakeLast(3).SequenceEqual(new[]{"间隔","申请","建连"}),"本地等待结束后切换申请与建连状态，无滞留倒计时");
var reboot=new VirtualPreuploadSchedule{Now=clock.Now};
var next=new Peer(reboot);
using(var reopened=new Store(RuntimePaths.Database))await Upload(71,reopened,next,reboot,token);
Check(next.Starts.Single()-b.Starts.Single()==TimeSpan.FromSeconds(30),"重开库和重建调度器均不能跳过间隔");
reboot.Advance(TimeSpan.FromSeconds(47));
var slow=new Peer(reboot);
await Upload(71,left,slow,reboot,token);
Check(slow.Starts.Single()-next.Starts.Single()==TimeSpan.FromSeconds(47),"慢传输已占用间隔，不额外串行等待");

var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var deny=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var body=new BrokenBody();
var refused=new Peer(clock){Ticket=async ct=>{
    entered.TrySetResult();
    await deny.Task.WaitAsync(ct);
    var result=new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=body};
    result.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(37));
    return result;
}};
var began=DateTimeOffset.UtcNow;
var refusedTask=Upload(72,left,refused,clock,token);
await entered.Task.WaitAsync(token);
var sibling=new Peer(clock);
var queued=Upload(72,right,sibling,clock,token);
Check(progress.Steps.Last()=="排队","等待另一条申请的回复时明示账号队列，不冒充已经传输");
using(var cancel=new CancellationTokenSource()){
    var cancelled=Upload(72,right,new Peer(clock),clock,cancel.Token);
    cancel.Cancel();
    await Refused<OperationCanceledException>(cancelled);
}
var independent=new Peer(clock);
await Upload(73,right,independent,clock,token);
Check(!queued.IsCompleted&&sibling.Starts.Count==0&&independent.Merges==1,"同账号等回复，排队取消不发请求，不同账号独立推进");
deny.TrySetResult();
var refusal=await Refused<NativeTransferException>(refusedTask);
var local=await Refused<NativePreuploadWait>(queued);
Check(refusal.PreuploadRefused406&&refusal.RetryAfter>=began.AddMinutes(37)&&local.InnerException==null&&
    local.Until==refusal.RetryAfter&&sibling.Starts.Count==0&&refused.Starts.Count==1&&body.Disposed&&!body.Read,
    "HTTP 406 只读响应头，正文断线也不重试，排队中的另一路看见持久冷却");
using(var reopened=new Store(RuntimePaths.Database)){
    var held=reopened.HoldPreupload(72,DateTimeOffset.UtcNow,refusal.RetryAfter);
    Check(held==local.Until&&reopened.Events().Count(e=>e.Kind=="NATIVE_PREUPLOAD_WAIT")==1&&
        reopened.UploadQuotaUntil(72,began)==null&&reopened.SubmissionFrequencyUntil(72,began)==null,
        "重开后同一拒绝重复通知不叠加，预上传与日限及投稿频率独立");
    var again=new Peer(clock);
    await Refused<NativePreuploadWait>(Upload(72,reopened,again,new VirtualPreuploadSchedule(),token));
    Check(again.Starts.Count==0&&reopened.HoldPreupload(72,held!.Value,null)==null,
        "重新启动不能抢跑，明确等待到期后独立 406 不能再挂起账号");
}
var singleClock=new VirtualPreuploadSchedule();
for(int episode=1;episode<=3;episode++){
    var denied=new Peer(singleClock){Ticket=_=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotAcceptable))};
    var item=new NativePost(81,82,episode,"隔离稿"+episode,episode.ToString("X64"),episode,"","已受理",DateTimeOffset.UtcNow);
    Task<string> TryEdit(Store db)=>NativePreuploadGate.RunAsync(db,81,()=>Upload(81,db,denied,singleClock,token),item);
    var once=await Refused<NativePreuploadWait>(TryEdit(left));
    using var restart=new Store(RuntimePaths.Database);
    var same=await Refused<NativePreuploadWait>(TryEdit(restart));
    var other=new Peer(singleClock);
    await Upload(81,right,other,singleClock,token);
    Check(other.Starts.Single()-denied.Starts.Single()>=TimeSpan.FromSeconds(episode==1?90:120),
        $"第 {episode} 次预上传被拒后只放缓申请节奏，不占用日限或拒绝其他稿件");
    Check(once.EpisodeOnly&&same.EpisodeOnly&&same.Until==once.Until&&same.InnerException==null&&
        denied.Starts.Count==1&&other.Merges==1&&other.Starts.Single()-denied.Starts.Single()>=NativePreuploadSchedule.Gap&&
        !restart.PostingHoldActive(81,DateTimeOffset.UtcNow)&&restart.PartRefusalUntil(item)==once.Until,
        $"第 {episode} 个不同稿件收到无等待指令的 406，仅阻止该稿重试，其他稿按共享间隔继续");
}
// A second refusal is first retried after 30 minutes. An observation-only
// lookback otherwise forgets the refusal exactly as the uploader resumes.
var heldItem=new NativePost(85,86,9,"复核后续传",new string('C',64),0,"","未提交，待复核",DateTimeOffset.UtcNow);
left.RememberPartRefusal(heldItem,3,12,null);
left.RememberPartRefusal(heldItem,4,12,null);
var resumeClock=new VirtualPreuploadSchedule{Now=left.PartRefusalUntil(heldItem)!.Value.AddSeconds(90)};
var afterWait=new Peer(resumeClock);
await Upload(85,left,afterWait,resumeClock,token);
var freshClock=new VirtualPreuploadSchedule{Now=resumeClock.Now};
var afterRestart=new Peer(freshClock);
using(var reopened=new Store(RuntimePaths.Database))await Upload(85,reopened,afterRestart,freshClock,token);
Check(afterRestart.Starts.Single()-afterWait.Starts.Single()==TimeSpan.FromSeconds(120)&&
    !left.PostingHoldActive(85,freshClock.Now),"两次 406 等满半小时后重启，首段可以立即申请，下一段保留放缓节奏");
freshClock.Advance(TimeSpan.FromMinutes(16));
await Upload(85,left,afterRestart,freshClock,token);
await Upload(85,right,afterRestart,freshClock,token);
Check(afterRestart.Starts[^1]-afterRestart.Starts[^2]==NativePreuploadSchedule.Gap,
    "复核后已平稳且申请稀疏，恢复常规间隔");
var dense=new VirtualPreuploadSchedule();
var tickets=new List<DateTimeOffset>();
for(int i=0;i<12;i++){
    var scheduleForTicket=i%2==0?dense:new VirtualPreuploadSchedule{Now=dense.Now};
    var video=new Peer(scheduleForTicket);
    using var session=new Store(RuntimePaths.Database);
    await Upload(83,session,video,scheduleForTicket,token);
    tickets.Add(video.Starts.Single());
    if(!ReferenceEquals(scheduleForTicket,dense))dense.Advance(scheduleForTicket.Now-dense.Now);
}
Check(tickets[3]-tickets[0]==TimeSpan.FromSeconds(90)&&
      tickets.Skip(4).Zip(tickets.Skip(3),(next,prior)=>next-prior).All(gap=>gap>=TimeSpan.FromSeconds(110))&&
      tickets[10]-tickets[0]>=TimeSpan.FromMinutes(14)&&left.PreuploadUntil(83,dense.Now)==null,
    "12 次申请在重建调度器和重开库后仍分散，避免短时间集中请求");
var quiet=new Peer(dense);
dense.Advance(TimeSpan.FromMinutes(31));
await Upload(83,left,quiet,dense,token);
await Upload(83,right,quiet,dense,token);
Check(quiet.Starts[1]-quiet.Starts[0]==NativePreuploadSchedule.Gap,"近期申请稀疏后恢复常规间隔");
var independentAccount=new Peer(dense);
var atStart=dense.Now;
await Upload(84,left,independentAccount,dense,token);
Check(independentAccount.Starts.Single()==atStart,"不同账号的申请次数互不影响");
var small=DateTimeOffset.UtcNow;
Check(left.HoldPreupload(82,small,small.AddSeconds(18))==small.AddSeconds(18)&&
    right.HoldPreupload(82,small,small.AddSeconds(2))==small.AddSeconds(18)&&
    left.HoldPreupload(82,small.AddSeconds(20),small)==null,"明确 18 秒不膨胀为十分钟，不缩短也不跨期");

var interrupted=new Peer(clock){LoseFirst=true};
int checkedPrefix=0;
await Upload(74,left,interrupted,clock,token,()=>checkedPrefix++);
Check(interrupted.Starts.Count==2&&interrupted.Starts[1]-interrupted.Starts[0]==TimeSpan.FromSeconds(30)&&
    checkedPrefix>=2&&interrupted.Merges==1,"断线补读同一 GET 也遵守间隔并复核已传前缀");
foreach(var (uid,mode) in new[]{(75,"cancel"),(76,"day"),(77,"frequency"),(78,"manual"),(79,"cooldown")}){
    var localClock=new VirtualPreuploadSchedule();
    await Upload(uid,left,new Peer(localClock),localClock,token);
    using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
    localClock.Waiting=()=>{
        switch(mode){
            case "cancel":stop.Cancel();break;
            case "day":right.StartUploadQuota(uid,DateTimeOffset.UtcNow);break;
            case "frequency":right.StartSubmissionFrequencyHold(uid,DateTimeOffset.UtcNow);break;
            case "manual":right.SetScopePaused("upload","",true);break;
            case "cooldown":right.HoldPreupload(uid,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddMinutes(5));break;
        }
    };
    var blocked=new Peer(localClock);
    var error=await Refused<Exception>(Upload(uid,left,blocked,localClock,stop.Token));
    Check(blocked.Starts.Count==0&&(mode switch{
        "cancel"=>error is OperationCanceledException,
        "day"=>error is UploadQuotaWaitException,
        "frequency"=>NativeCreator.SubmissionFrequencyRestricted(error)&&NativeCreator.ResponseEndpoint(error)==null,
        "manual"=>error is InvalidDataException,
        _=>error is NativePreuploadWait {InnerException:null}
    }),"等待期间重新核对 "+mode);
    if(mode=="manual")right.SetScopePaused("upload","",false);
}
var loginClock=new VirtualPreuploadSchedule();
var loginPeer=new Peer(loginClock);
using(var relogged=new NativeCreator(loginPeer,loginPeer){FixtureSchedule=loginClock}){
    void Login()=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(relogged,new NativeIdentity(86,"同 UID 新会话"));
    Login();
    loginPeer.AfterTicket=Login;
    using var stream=File.OpenRead(path);
    var changed=await Refused<InvalidDataException>(relogged.Transfer(stream,()=>{},progress,token,preuploadStore:left));
    Check(changed.Message.Contains("账号已变化")&&loginPeer.Starts.Count==1&&loginPeer.Sessions==0&&loginPeer.Merges==0,
        "取得地址前发生同 UID 重登，旧授权不建存储会话");
}
var day=new Peer(clock){Ticket=_=>Task.FromResult(Peer.Json(new{code=-1,message="今日投稿次数已达上限"}))};
var daily=await Refused<InvalidDataException>(Upload(80,left,day,clock,token));
Check(NativeCreator.DailyQuotaReached(daily)&&right.UploadQuotaUntil(80,DateTimeOffset.UtcNow)!=null&&
    right.PreuploadUntil(80,DateTimeOffset.UtcNow)==null,"预上传回复明确日限时先持久化，不混作 406");
await PreuploadEvidenceChecks.Run(left,Upload,Check,token);
await CadenceChecks.Run(left,progress,Check,token);
await MultipartModeChecks.Run(left,Check,token);
await AheadChecks.Run(root,left,Check,token);
LeaseChecks.Run(root,Check,token);

sealed class BrokenBody:HttpContent {
    internal bool Read,Disposed;
    protected override void Dispose(bool disposing){Disposed=true;base.Dispose(disposing);}
    protected override bool TryComputeLength(out long length){length=0;return false;}
    protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context){
        Read=true;throw new IOException("模拟拒绝正文中断");
    }
}
sealed class Peer(VirtualPreuploadSchedule clock):HttpMessageHandler {
    internal readonly List<DateTimeOffset> Starts=[];
    internal Func<CancellationToken,Task>? Put;
    internal Func<CancellationToken,Task<HttpResponseMessage>>? Ticket;
    internal bool LoseFirst;
    internal int Merges,Sessions;
    internal Action? AfterTicket;
    internal static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var uri=request.RequestUri!;
        if(uri.AbsolutePath=="/preupload"&&request.Method==HttpMethod.Get){
            if(request.Headers.UserAgent.ToString()!=$"XujiStudio/{typeof(NativeCreator).Assembly.GetName().Version?.ToString(3)}")
                throw new Exception("取址使用当前程序版本标识");
            Starts.Add(clock.Now);
            if(LoseFirst&&Starts.Count==1)throw new HttpRequestException(HttpRequestError.ConnectionError,"offline",
                new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
            if(Ticket!=null)return await Ticket(ct);
            AfterTicket?.Invoke();
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://offline/example.mp4",
                auth="test",chunk_size=2097152,biz_id=111});
        }
        if(uri.Host!="fixture.bilivideo.com")throw new Exception("意外请求");
        if(request.Method==HttpMethod.Put){
            if(Put!=null)await Put(ct);
            await request.Content!.CopyToAsync(Stream.Null,ct);
            return Json(new{});
        }
        if(uri.Query.StartsWith("?uploads=&")){Sessions++;return Json(new{upload_id="test"});}
        Merges++;
        return Json(new{OK=1});
    }
}

sealed class TicketUpdates:IProgress<NativeProgress>{
    public readonly System.Collections.Concurrent.ConcurrentQueue<string> Steps=new();
    public void Report(NativeProgress update){
        var label=update.Step switch{
            "等待同账号上一条上传地址请求返回"=>"排队",
            "正在向平台申请上传地址"=>"申请",
            "已取得上传地址，正在建立传输"=>"建连",
            _ when update.Step.StartsWith("账号预上传间隔")=>"间隔",
            _=>null
        };
        if(label==null)return;
        if(update.Bytes!=0||update.NewBytes!=0)throw new Exception("申请地址时不应报告新传字节");
        Steps.Enqueue(label);
    }
}
