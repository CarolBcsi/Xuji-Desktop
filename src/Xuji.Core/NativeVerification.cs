namespace Xuji.Core;

// A challenge fences creator requests, including side tasks, but never
// supplies a posting permit or changes the user's explicit pause flag.
internal readonly record struct VerificationWindow(DateTimeOffset Until,int Attempts) {
    internal VerificationWindow Extend(DateTimeOffset now,DateTimeOffset? platform){
        bool pending=Until>now;
        int attempts=pending?Attempts:now-Until>TimeSpan.FromHours(1)?1:Math.Clamp(Attempts+1,1,4);
        var delay=TimeSpan.FromMinutes(attempts switch{1=>5,2=>10,3=>20,_=>30});
        var due=pending?Until:now+delay;
        return new(platform>due?platform.Value:due,attempts);
    }
    internal TimeSpan WakeIn(DateTimeOffset now){
        var delay=Until-now;
        return delay<=TimeSpan.Zero?TimeSpan.FromMilliseconds(250):
            delay>TimeSpan.FromMinutes(30)?TimeSpan.FromMinutes(30):delay;
    }
}

public sealed partial class NativeCreator {
    static readonly object verificationKey=new();
    static bool RequiresVerificationText(string message){
        if(message.Length is 0 or >512)return false;
        var text=string.Concat(message.Where(c=>!char.IsWhiteSpace(c)));
        bool Has(params string[] words)=>words.Any(x=>text.Contains(x,StringComparison.OrdinalIgnoreCase));
        return !Has("未登录","登录失效","重新登录","封禁","无权","权限不足","无需验证","不需要验证")&&
            Has("账号验证","安全验证","请验证","请完成验证","需验证","需要验证","验证码","滑块验证","人机验证","captcha","临时限流");
    }
    internal static bool VerificationRequired(Exception error)=>error.Data.Contains(verificationKey);
    internal static DateTimeOffset? VerificationDeadline(Exception error)=>error.Data[verificationKey] as DateTimeOffset?;
    internal static InvalidDataException Verification(long code,DateTimeOffset? until=null){
        var error=AutomationPause("账号接口暂时要求验证或限流，等待复核。若平台要求本人操作，请在官方页面完成验证。");
        error.Data[verificationKey]=(object?)until??true;
        error.Data[responseCodeKey]=code;
        return error;
    }
    // Log only fixed, known routes. Dynamic path components may include a
    // media key. Never persist the address, query string or request content.
    static InvalidDataException WithVerificationRoute(InvalidDataException error,string? path){
        if(path is "/x/web/archives" or "/x2/creative/web/seasons" or "/x2/creative/web/season" or
            "/x2/creative/web/season/section" or "/x2/creative/web/season/section/edit" or
            "/x/vupre/web/archive/view" or "/x/vupre/web/archive/pre" or "/x/vupre/web/archive/human/type2/list" or
            "/x/vu/web/add/v3" or EditRoute or "/x/web-interface/nav" or "/preupload")
            error.Data[responseEndpointKey]=path;
        return error;
    }
    static bool Challenge(HttpResponseMessage response)=>(int)response.StatusCode is 403 or 412 or 429||
        (int)response.StatusCode is 408 or 500 or 502 or 503 or 504&&
        (response.Headers.Contains("Retry-After")||response.Headers.Contains("cf-mitigated"));
    static InvalidDataException VerificationResponse(HttpResponseMessage response){
        var wait=response.Headers.RetryAfter;
        DateTimeOffset? due=wait?.Date;
        if(wait?.Delta is {} delta){
            var now=DateTimeOffset.UtcNow;
            due=delta>=DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delta;
        }
        return Verification((int)response.StatusCode,due);
    }
    internal void WaitForVerification(DateTimeOffset until,long code)=>transport.WaitForVerification(until,code);
}

internal sealed partial class NativeAutoSlot {
    // Called only by the foreground owner after its write task has ended.
    // Neither a POST fence nor a pending revision is a disposable claim.
    internal void DeferVerification(Store db,long user,CreatorQueueItem? original,DateTimeOffset now){
        if(!Continuous||!SameWorkflow(db,user,now))throw Changed();
        if(Volatile.Read(ref claiming) is {} item){
            if(original==null||!ReferenceEquals(item,Claimed(original)))throw Changed();
            if(!TryDeferReserved(db,user,original,now)&&
               !ReferenceEquals(Interlocked.CompareExchange(ref claiming,null,item),item))throw Changed();
        }
        editUnavailable=null;
    }
}
