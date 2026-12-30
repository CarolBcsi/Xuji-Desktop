using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    sealed class SiteGateway(HttpStatusCode status,string body,string? header):HttpMessageHandler {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;
            var reply=new HttpResponseMessage(status){Content=new StringContent(body)};
            if(header!=null)reply.Headers.TryAddWithoutValidation(header,"60");
            return Task.FromResult(reply);
        }
    }
    static Exception PostingResponses(Func<Exception,bool> defer){
        var parse=typeof(NativeCreator).GetMethod("Data",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<JsonElement,string,JsonElement>>();
        const string add="/x/vu/web/add/v3",edit="/x/vu/web/edit",membership="/x2/creative/web/season/section/edit";
        Exception Failure(string endpoint,string message,int code=1000,string? msg=null){
            try{parse(JsonSerializer.SerializeToElement(new{code,message,msg}),endpoint);}
            catch(InvalidDataException error){return error;}
            throw new Exception("应拒绝模拟响应");
        }
        const string limited="该稿件今日上传次数已满";
        var target=Failure(add,limited);
        Check(NativeCreator.SingleArchiveLimit(target)&&defer(target)&&!NativeCreator.RequiresPause(target)&&
            !NativeCreator.DailyQuotaReached(target)&&!CreatorWorkspace.IsEpisodeScopedPublishValidation((InvalidDataException)target),
            "单稿次数已满只允许按原占位待核，不进入普通释放或账户暂停");
        var original=Failure(edit,"本视频今日修改次数已达上限，请明日再试。");
        Check(NativeCreator.SingleArchiveLimit(original)&&!defer(original)&&!NativeCreator.RequiresPause(original)&&
            !NativeCreator.DailyQuotaReached(original),"同稿编辑次数限制留在原编辑回读链");
        foreach(var bad in new[]{Failure(add,limited,-101),Failure(add,limited,137022),Failure(add,limited,429),
            Failure(add,limited,-403),Failure(add,"今日投稿次数已满"),Failure(edit,"今日投稿修改次数已达上限"),
            Failure(edit,"该稿件今日修改次数已达上限，请验证"),Failure(membership,limited),
            Failure(edit,limited,msg:"该稿件不可编辑"),Failure(edit,"该稿件不可编辑",msg:limited),
            Failure(edit,"该稿件不可编辑",401,limited),
            Failure(add,limited,msg:"账号需验证"),Failure(add,"今日投稿次数已满",msg:limited)}){
            Check(!NativeCreator.SingleArchiveLimit(bad)&&!defer(bad)&&
                (NativeCreator.RequiresPause(bad)||NativeCreator.NeedsLogin(bad)),"账号限制、其他接口、混合消息不降级");
        }

        var send=typeof(NativeCreator).GetMethod("Send",BindingFlags.Static|BindingFlags.NonPublic)!
            .CreateDelegate<Func<NativeCreatorTransport.Endpoint,HttpRequestMessage,CancellationToken,bool,Task<JsonElement>>>();
        Exception Exchange(HttpMethod method,string endpoint,int code,string body="",string? header=null){
            using var service=new SiteGateway((HttpStatusCode)code,body,header);
            using var transport=new NativeCreatorTransport(new CookieContainer(),service,service);
            using var request=new HttpRequestMessage(method,"https://example.test"+endpoint+"?secret=PRIVATE_VALUE");
            try{send(transport.Site,request,default,false).GetAwaiter().GetResult();}
            catch(Exception ex)when(ex is HttpRequestException or InvalidDataException){
                Check(service.Calls==1&&!ex.ToString().Contains("PRIVATE_VALUE"),"网关无内部重发且错误不含查询参数");
                return ex;
            }
            throw new Exception("应收到网关故障");
        }
        foreach(int status in new[]{408,500,502,503,504}){
            var get=Exchange(HttpMethod.Get,"/x/web/archives",status);
            Check(CreatorReadRecovery.Temporary(get)&&CreatorWorkspace.DeferredMembershipRead(get),
                "只读网关故障可退避 "+status);
            try{
                CreatorDirectory.ReadAsync((_,_,_,_)=>Task.FromException<string>(get)).GetAwaiter().GetResult();
                throw new Exception("不应返回部分目录");
            }catch(InvalidDataException wrapped){
                Check(CreatorReadRecovery.Temporary(wrapped),"目录封装后保留只读故障类型 "+status);
            }
            var post=Exchange(HttpMethod.Post,add,status);
            Check(!CreatorReadRecovery.Temporary(post)&&defer(post)&&NativeCreator.UncertainSubmission(post),
                "投稿网关响应只回查原占位 "+status);
        }
        var order=Exchange(HttpMethod.Post,membership,502,"<html>502 Bad Gateway</html>");
        Check(CreatorWorkspace.DeferredMembershipRead(order)&&!CreatorReadRecovery.Temporary(order)&&!defer(order)&&
            CreatorWorkspace.DeferredMembershipRead(new TaskCanceledException("超时",new TimeoutException()))&&
            !CreatorWorkspace.DeferredMembershipRead(new OperationCanceledException())&&
            !CreatorWorkspace.DeferredMembershipRead(Failure(add,limited,429)),"入集或核序断线保留单集待核，取消和账号风控仍停");
        foreach(var error in new[]{Exchange(HttpMethod.Get,add,502,"Bad Gateway: captcha challenge"),
            Exchange(HttpMethod.Get,add,503,"Service Unavailable","Retry-After"),
            Exchange(HttpMethod.Get,add,504,"Gateway Timeout","WWW-Authenticate"),
            Exchange(HttpMethod.Get,add,500,"{\"code\":-101}"),Exchange(HttpMethod.Get,add,429),
            Exchange(HttpMethod.Get,add,401),Exchange(HttpMethod.Get,add,403),
            new HttpRequestException("Bad Gateway",null,HttpStatusCode.BadGateway)})
            Check(!CreatorReadRecovery.Temporary(error)&&!defer(error),"认证、明确重试期限及不明响应不走网关重试");
        var now=DateTimeOffset.UtcNow;
        var delayed=Exchange(HttpMethod.Get,add,429,"","Retry-After");
        Check(NativeCreator.VerificationRequired(Failure(add,"请先完成账号验证",-400))&&
            NativeCreator.VerificationRequired(Failure(add,limited,-400,"请完成安全验证"))&&
            NativeCreator.VerificationRequired(Failure(add,"今日额度已满",-400))&&
            !NativeCreator.VerificationRequired(Failure(add,"权限不足，需验证",-403))&&
            !NativeCreator.VerificationRequired(Failure(add,"无需验证")),"区分未知码验证、未明确额度、权限和否定文案");
        Check(NativeCreator.VerificationRequired(delayed)&&NativeCreator.VerificationDeadline(delayed)>=now.AddSeconds(59)&&
            !NativeCreator.VerificationRequired(Failure(add,"需登录",-101))&&
            !NativeCreator.VerificationRequired(Failure(add,"投稿频率受限",137022))&&
            !NativeCreator.VerificationRequired(Failure(add,"今日投稿次数已满"))&&
            !NativeCreator.VerificationRequired(NativeCreator.AutomationPause("授权变化")),
            "验证保留服务器指定复查时刻，登录失效、投稿限制和授权变化不进入自动复查");
        foreach(int code in new[]{-352,-412,-429,-509,-702,403,412,429}){
            var problem=Failure(add,"fixture",code);
            Check(NativeCreator.VerificationRequired(problem)&&NativeCreator.RequiresPause(problem)&&
                NativeCreator.ResponseCode(problem)==code&&!CreatorReadRecovery.Temporary(problem),"平台限制码单独门控 "+code);
        }
        const string archive="/x/vupre/web/archive/view";
        var hold=Exchange(HttpMethod.Get,archive,412);
        Check(NativeCreator.ResponseEndpoint(hold)==archive&&
            NativeCreator.ResponseEndpoint(Failure(archive+"?token=private","", -412))==archive&&
            NativeCreator.ResponseEndpoint(Exchange(HttpMethod.Get,"/x/private/123456789",412))==null&&
            !new CreatorFlowIssue("核查",0,0).Details(hold).Contains("PRIVATE_VALUE"),
            "验证日志只标出固定接口，排除账号、查询参数和未知路径");
        using(var service=new SiteGateway(HttpStatusCode.OK,"{}",null))
        using(var transport=new NativeCreatorTransport(new CookieContainer(),service,service)){
            transport.WaitForVerification(DateTimeOffset.UtcNow.AddSeconds(-1),412);
            using var one=new HttpRequestMessage(HttpMethod.Get,"https://member.bilibili.com"+archive);
            using var two=new HttpRequestMessage(HttpMethod.Get,"https://member.bilibili.com/x2/creative/web/season");
            using var put=new HttpRequestMessage(HttpMethod.Put,"https://example.test/part");
            using var sent=transport.Site.SendAsync(one,default).GetAwaiter().GetResult();
            var pending=transport.Site.SendAsync(two,default);
            Check(!pending.IsCompleted&&service.Calls==1,"刚恢复的账号读取分散执行，连续核查不突发");
            using var part=transport.Storage.SendAsync(put,default).GetAwaiter().GetResult();
            Check(service.Calls==2&&!pending.IsCompleted,"账号查询间隔不阻塞上传分片");
            var until=DateTimeOffset.UtcNow.AddMinutes(10);
            transport.WaitForVerification(until,412);
            try{using var unexpected=pending.GetAwaiter().GetResult();throw new Exception("在等待期间不应再发送请求");}
            catch(InvalidDataException error){
                Check(service.Calls==2&&NativeCreator.VerificationDeadline(error)==until,
                    "等待中遇到新的平台限制，请求发出前重新校验，不重试");
            }
        }
        var state=default(VerificationWindow);
        foreach(int minutes in new[]{5,10,20,30,30}){
            var at=state==default?now:state.Until;
            state=state.Extend(at,null);
            Check(state.Until==at.AddMinutes(minutes)&&state.Extend(at,null)==state,
                "同一轮并发失败只计一次，退避 "+minutes+" 分钟");
        }
        Check(state.Extend(now,now.AddDays(5)).Until==now.AddDays(5)&&
            state.Extend(now,now.AddDays(5)).WakeIn(now)==TimeSpan.FromMinutes(30),"长复查期限不缩短，定时器分段等待");
        Check(state.Extend(state.Until.AddMinutes(61),null).Attempts==1,"长时间正常运行后的独立限制重新计时");
        return target;
    }
}
