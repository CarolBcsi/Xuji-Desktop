using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using Xuji.Core;

int passed=0;
void Check(bool ok,string name){
    if(!ok)throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {++passed} {name}");
}
static HttpRequestException Tls(Exception? cause)=>new(HttpRequestError.SecureConnectionError,"SSL handshake",cause);
static SocketException Socket(SocketError error)=>new((int)error);
static async Task<Exception> ReadFailure(Func<string,string> fetch){
    try{await CreatorDirectory.ReadAsync((kind,_,_,_)=>Task.FromResult(fetch(kind)));}
    catch(Exception e){return e;}
    throw new InvalidOperationException("Expected a failed directory read");
}
var samples=new (bool Retry,string Name,Exception Error)[]{
    (true,"TLS EOF",Tls(new IOException("Received an unexpected EOF or 0 bytes from the transport stream."))),
    (true,"TLS transport closed",Tls(new IOException("无法从传输连接中读取数据。"))),
    (true,"TLS stream ended",Tls(new EndOfStreamException())),
    (true,"TLS nested reset",Tls(new IOException("read failed",Socket(SocketError.ConnectionReset)))),
    (true,"DNS",new HttpRequestException(HttpRequestError.NameResolutionError,"DNS")),
    (true,"network loss",new HttpRequestException(HttpRequestError.ConnectionError,"offline")),
    (true,"read send failed",new HttpRequestException("An error occurred while sending the request.")),
    (true,"unclassified wrapped transport EOF",new HttpRequestException("send failed",new IOException("unexpected EOF"))),
    (false,"unclassified proxy login",new HttpRequestException("proxy authentication required")),
    (false,"unclassified certificate error",new HttpRequestException("send failed",new IOException("certificate check failed"))),
    (true,"HTTP response interrupted",new HttpRequestException(HttpRequestError.ResponseEnded,"truncated",
        new HttpIOException(HttpRequestError.ResponseEnded,"response ended",Socket(SocketError.ConnectionAborted)))),
    (true,"timeout",new TimeoutException()),
    (true,"HTTP timeout",new TaskCanceledException("timeout",new TimeoutException())),
    (false,"caller cancelled",new OperationCanceledException()),
    (false,"cancelled task",new TaskCanceledException()),
    (false,"certificate",Tls(new AuthenticationException("certificate"))),
    (false,"certificate wrapping EOF",Tls(new AuthenticationException("bad chain",new EndOfStreamException()))),
    (false,"certificate in IO",Tls(new IOException("certificate could not be checked: EOF"))),
    (false,"unknown handshake",Tls(null)),
    (false,"local file",new FileNotFoundException("missing configuration")),
    (false,"file EOF",new EndOfStreamException()),
    (false,"configuration",new InvalidDataException("invalid configuration")),
    (false,"disk IO",Tls(new IOException("disk full"))),
    (false,"nested file error",Tls(new FileNotFoundException("unexpected EOF"))),
    (false,"denied connection",new HttpRequestException(HttpRequestError.ConnectionError,"connection",Socket(SocketError.ConnectionRefused))),
    (false,"refused handshake",Tls(new IOException("transport stream",Socket(SocketError.ConnectionRefused)))),
    (false,"proxy challenge",new HttpRequestException(HttpRequestError.ProxyTunnelError,"proxy authentication challenge")),
    (false,"blocked connection",new HttpRequestException(HttpRequestError.ConnectionError,"访问受限")),
    (false,"HTTP unauthorized",new HttpRequestException("denied",null,HttpStatusCode.Unauthorized)),
    (false,"HTTP forbidden",new HttpRequestException("denied",null,HttpStatusCode.Forbidden)),
    (false,"HTTP challenge",new HttpRequestException("challenge",null,HttpStatusCode.PreconditionFailed)),
    (false,"HTTP rate limit",new HttpRequestException("slow down",null,HttpStatusCode.TooManyRequests)),
    (false,"HTTP explicit response",new HttpRequestException("unavailable",null,HttpStatusCode.ServiceUnavailable)),
    (false,"credentials",new HttpRequestException(HttpRequestError.UserAuthenticationError,"login",new EndOfStreamException())),
    (false,"validation required",new InvalidDataException("需本人验证"))
};
foreach(var (retry,name,error) in samples){
    Check(CreatorReadRecovery.Temporary(error)==retry,name);
    var wrapped=await ReadFailure(_=>throw error);
    Check(CreatorReadRecovery.Temporary(wrapped)==retry,"directory / "+name);
}
Check(CreatorReadRecovery.Temporary(Socket(SocketError.TimedOut)),"socket timeout");
Check(!CreatorReadRecovery.Temporary(Socket(SocketError.ConnectionRefused)),"explicitly refused socket");
Check(!CreatorReadRecovery.Temporary(new OperationCanceledException(new CancellationToken(true))),"cancelled caller");
int page=0;
var changed=await ReadFailure(kind=>kind=="videos"?
    System.Text.Json.JsonSerializer.Serialize(new{code=0,total=1,rows=new[]{new{aid=12,bvid="BV0000000012",title="示例",state=page++}}}):
    """{"code":0,"total":0,"rows":[]}""");
Check(CreatorDirectory.Refreshable(changed)&&CreatorReadRecovery.Temporary(changed),"changed review state");
static string VideoPage(int page,int total=51,bool overlap=false,bool replaceTitle=false,bool samePage=false,bool otherBv=false){
    var rows=Enumerable.Range((page-1)*50+1,Math.Min(50,total-(page-1)*50)).Select(n=>{
        int i=overlap&&n==51?50:samePage&&n==2?1:n;
        return new{aid=i,bvid=$"BV{(otherBv&&n==51?1:i):D10}",title=replaceTitle&&n==51?"变动":$"第{i}话",state=0};
    });
    return System.Text.Json.JsonSerializer.Serialize(new{code=0,total,rows});
}
async Task<Exception> Drifting(Func<int,int,string> pageFactory){
    int count=0;
    try{
        await CreatorDirectory.ReadAsync((kind,n,_,_)=>Task.FromResult(kind=="videos"?pageFactory(n,++count):
            """{"code":0,"total":0,"rows":[]}"""));
    }catch(InvalidDataException e){return e;}
    throw new InvalidOperationException("不得接收不一致的账号目录");
}
var boundary=await Drifting((n,_)=>VideoPage(n,overlap:true));
Check(CreatorReadRecovery.Temporary(boundary),"相邻两页同一稿件重叠时只读重试，不接收缺行目录");
Check(new CreatorFlowIssue("同步").Explain(boundary).Contains("目录分页"),"回执区区分分页变动和网络中断");
Check(CreatorReadRecovery.Temporary(await Drifting((n,i)=>VideoPage(n,overlap:i==4))),"复核时相邻页漂移");
Check(CreatorReadRecovery.Temporary(await Drifting((n,_)=>VideoPage(n,n==1?51:52))),"分页中总数增加");
Check(CreatorReadRecovery.Temporary(await Drifting((n,i)=>VideoPage(n,i>2?50:51))),"两次目录之间总数变化");
Check(CreatorReadRecovery.Temporary(await Drifting((n,_)=>VideoPage(n,n==1?51:50))),"用户删稿后末页清空，丢弃前页重查");
Check(CreatorReadRecovery.Temporary(await Drifting((n,_)=>n==2?"""{"code":0,"total":51,"rows":[]}""":VideoPage(n))),
    "删除期间计数尚未同步且末页缺行，只读复查");
Check(CreatorReadRecovery.Temporary(await Drifting((n,i)=>i==4?
    """{"code":0,"total":51,"rows":[{"aid":99,"bvid":"BV0000000099","title":"新稿","state":0}]}""":VideoPage(n))),
    "删一增一导致总数相同，整批重查");
Check(!CreatorReadRecovery.Temporary(await Drifting((n,i)=>i==4?
    """{"code":0,"total":51,"rows":[{"aid":99,"bvid":"BV0000000051","title":"新稿","state":0}]}""":VideoPage(n))),
    "复核时不同 AID 复用旧 BV 号仍拦截");
int seasonReads=0;
var changedCount=await ReadFailure(kind=>kind switch{
    "videos"=>VideoPage(1,1),
    "members"=>"""{"code":0,"id":73,"title":"测试","count":1,"members":[1]}""",
    _=>System.Text.Json.JsonSerializer.Serialize(new{code=0,total=1,rows=new[]{new{id=73,title="测试",state=0,count=1-seasonReads++}}})
});
Check(CreatorReadRecovery.Temporary(changedCount),"删稿使同一合集成员数变化，未接受旧成员快照");
Check(!CreatorReadRecovery.Temporary(await Drifting((n,_)=>VideoPage(n,samePage:true))),"同页重复仍须拦截");
Check(!CreatorReadRecovery.Temporary(await Drifting((n,_)=>VideoPage(n,otherBv:true))),"异稿复用 BV 号仍须拦截");
Check(!CreatorReadRecovery.Temporary(await Drifting((n,_)=>VideoPage(n,overlap:true,replaceTitle:true))),"相同编号但标题冲突仍须拦截");
foreach(var code in new[]{-101,-352,-412,-509,-702,401,429}){
    var error=await ReadFailure(_=>"{\"code\":"+code+"}");
    Check(!CreatorReadRecovery.Temporary(error),"refusal "+code);
}
foreach(var (attempt,expected) in new[]{(int.MinValue,2),(0,2),(1,2),(2,4),(3,8),(4,16),(5,30),(6,30),(int.MaxValue,30)})
    Check(CreatorReadRecovery.Delay(attempt)==TimeSpan.FromMinutes(expected),"retry "+attempt);
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
using var api=new DriftingPages();
using var client=new NativeCreator(api,api);
typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(99,"offline"));
var stable=await client.Sync(null,timeout.Token);
Check(api.Pages.SequenceEqual([1,2,1,2,1,2])&&stable.Videos.Length==51&&stable.Pages==2&&
    stable.Videos.Select(v=>v.Aid).SequenceEqual(Enumerable.Range(1,51).Select(n=>(long)n))&&
    client.Details.Length==51&&ReferenceEquals(client.Directory,stable),
    "首次跨页重叠，自动丢弃后完整重读并二次核验，51 条唯一，未发送写请求");

sealed class DriftingPages:HttpMessageHandler {
    public List<int> Pages{get;}=[];
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        if(request.Method!=HttpMethod.Get)throw new Exception("禁止写入");
        object data;
        var uri=request.RequestUri!;
        switch(uri.AbsolutePath){
            case "/x/web-interface/nav": data=new{isLogin=true,mid=99,uname="offline"};break;
            case "/x2/creative/web/seasons": data=new{total=0,seasons=Array.Empty<object>()};break;
            case "/x/web/archives":
                int page=uri.Query.Contains("pn=2&")?2:1;
                Pages.Add(page);
                var ids=page==1?Enumerable.Range(1,50):new[]{Pages.Count==2?50:51};
                data=new{page=new{count=51},arc_audits=ids.Select(n=>new{Archive=new{
                    aid=n,bvid=$"BV{n:D10}",mid=99,title=$"第{n}话",state=-1,state_desc="审核中"}})};
                break;
            default:throw new Exception("非预期调用");
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(System.Text.Json.JsonSerializer.Serialize(new{code=0,data}))});
    }
}
