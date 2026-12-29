using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xuji.Core;

internal static class PreuploadEvidenceChecks {
    const string Fast="您上传视频过快，请您稍作休息后再继续";
    const string Secret="fixture-private-proof";
    static HttpResponseMessage Json(string raw,int status=406)=>new((HttpStatusCode)status){
        Content=new StringContent(raw,Encoding.UTF8,"application/json")
    };
    static HttpResponseMessage Body(object data,int status=406)=>Json(JsonSerializer.Serialize(data),status);

    internal static async Task Run(Store db,
        Func<long,Store,Peer,VirtualPreuploadSchedule,CancellationToken,Action?,Task<string>> upload,
        Action<bool,string> check,CancellationToken ct){
        long uid=2000;
        async Task<Exception> Reject(HttpResponseMessage response,Action? afterHeaders=null,CancellationToken? token=null){
            var clock=new VirtualPreuploadSchedule();
            var peer=new Peer(clock){Ticket=_=>{
                afterHeaders?.Invoke();
                return Task.FromResult(response);
            }};
            try{await upload(++uid,db,peer,clock,token??ct,()=>{});}
            catch(Exception error){
                var detail=error.ToString()+new CreatorFlowIssue("预上传").Details(error)+
                    string.Join("|",error.Data.Values.Cast<object>());
                if(peer.Starts.Count!=1||peer.Sessions!=0||peer.Merges!=0||
                   detail.Contains(Secret)||detail.Contains("voucher")||detail.Contains("https://")||
                   db.Events().Any(e=>e.Detail.Contains(Secret)||e.Detail.Contains("voucher")))
                    throw new Exception("拒绝回复不得重发 GET、建立上传会话或泄露未清理的数据");
                return error;
            }
            throw new Exception("应拒绝测试用预上传响应");
        }
        bool OnlyThis(Exception error)=>error is NativeTransferException{PreuploadRefused406:true,PreuploadTooFast:false}&&
            error.Message.Contains("未提供明确原因")&&!db.PostingHoldActive(uid,DateTimeOffset.UtcNow)&&
            !NativeCreator.RequiresPause(error)&&!NativeCreator.NeedsLogin(error);
        var fast=await Reject(Body(new{code=601,message=Fast,data=new{v_voucher=Secret,url="https://"+Secret}}));
        check(fast is NativeTransferException{PreuploadRefused406:true,PreuploadTooFast:true,RetryAfter:null}&&
            fast.Message.Contains("上传视频过快")&&!db.PostingHoldActive(uid,DateTimeOffset.UtcNow)&&
            db.Events().Any(e=>e.Kind=="NATIVE_PREUPLOAD_SPEED"&&e.Detail.Contains("406")&&e.Detail.Contains("上传视频过快")),
            "406 上传过快需明确文案，保留本集占位与固定诊断，无账号暂停");
        var afterSpeed=new VirtualPreuploadSchedule();
        using(var restarted=new Store(RuntimePaths.Database)){
            var independentPeer=new Peer(afterSpeed);
            var independent=afterSpeed.Now;
            await upload(uid+5000,restarted,independentPeer,afterSpeed,ct,null);
            check(independentPeer.Starts.Single()==independent,"明确上传过快只影响同账号的后续取址");
            var cancelledPeer=new Peer(afterSpeed);
            using(var stopping=CancellationTokenSource.CreateLinkedTokenSource(ct)){
                afterSpeed.Waiting=stopping.Cancel;
                try{await upload(uid,restarted,cancelledPeer,afterSpeed,stopping.Token,null);}
                catch(OperationCanceledException)when(stopping.IsCancellationRequested){}
                check(stopping.IsCancellationRequested&&cancelledPeer.Starts.Count==0,"明确限速的取址间隔可立即取消");
                afterSpeed.Waiting=null;
            }
            var spaced=new Peer(afterSpeed);
            await upload(uid,restarted,spaced,afterSpeed,ct,null);
            check(spaced.Starts.Single()-independent>=TimeSpan.FromSeconds(295)&&
                spaced.Starts.Single()-independent<=TimeSpan.FromSeconds(300)&&
                !restarted.PostingHoldActive(uid,independent),"明确限速后同账号下次取址留出五分钟，重启、取消不冲销");
            var normal=new Peer(afterSpeed);
            await upload(uid,restarted,normal,afterSpeed,ct,null);
            check(normal.Starts.Single()-spaced.Starts.Single()==NativePreuploadSchedule.Gap,
                "限速缓冲结束恢复通常节奏，不重复等待五分钟");
        }
        var delayed=Body(new{code=601,msg=Fast+"。"});
        delayed.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(37));
        var received=DateTimeOffset.UtcNow;
        var limited=await Reject(delayed);
        check(limited is NativeTransferException{PreuploadTooFast:true} refusal&&refusal.RetryAfter>=received.AddMinutes(37)&&
            db.PreuploadUntil(uid,received)==refusal.RetryAfter&&db.UploadQuotaUntil(uid,received)==null,
            "406 上传过快保留平台指定的等待时间，未计作日限");
        foreach(var unknown in new[]{
            Body(new{code=601}),Body(new{code=601,message="请稍后重试"}),Body(new{code=1,message=Fast}),
            Body(new{code="601",message=Fast}),Body(new{code=601,message=Fast+Secret}),
            Body(new{code=601,message=Fast,msg="不同的说明"}),Body(new{code=601,Message=Fast}),
            Json("""{"code":601,"code":601,"message":"您上传视频过快，请您稍作休息后再继续"}"""),
            Json("""{"code":601,"message":"无","message":"您上传视频过快，请您稍作休息后再继续"}"""),
            Json("""{"code":601,"message":"您上传视频过快，请您稍作休息后再继续" """),
            Json("""{"code":-101,"Code":0}"""),
            new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=new StringContent(JsonSerializer.Serialize(new{code=601,message=Fast}))},
            Body(new{code=601,message=Fast,padding=new string('X',20000)})
        })check(OnlyThis(await Reject(unknown)),"无完整一致的明确 JSON 证据，406 只影响本集");
        var cut=Body(new{code=601,message=Fast});
        cut.Content.Headers.ContentLength+=4;
        check(OnlyThis(await Reject(cut)),"声明长度和正文不符时不认领截断内容");
        var broken=new FaultBody();
        var bad=new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=broken};
        bad.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(7));
        check(await Reject(bad) is NativeTransferException{PreuploadRefused406:true,RetryAfter:not null}&&broken.Read&&
            db.PreuploadUntil(uid,DateTimeOffset.UtcNow)!=null,"读取 JSON 时连接重置不掩盖 406 或等待头，不重发 GET");
        var disposal=new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=new FaultBody(failDispose:true)};
        disposal.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(9));
        check(await Reject(disposal) is NativeTransferException{PreuploadRefused406:true,RetryAfter:not null}&&
            db.PreuploadUntil(uid,DateTimeOffset.UtcNow)!=null,"丢弃拒绝正文时连接异常仍保留 406 和截止时间，不重发 GET");
        var stall=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var elapsed=Stopwatch.StartNew();
        try{
            var stalled=new FaultBody(stall.Task);
            check(OnlyThis(await Reject(new(HttpStatusCode.NotAcceptable){Content=stalled}).WaitAsync(TimeSpan.FromSeconds(4)))&&
                stalled.Read&&elapsed.Elapsed<TimeSpan.FromSeconds(4),"即使正文不响应取消，诊断超时仍保留 406");
        }finally{stall.TrySetResult();}
        using(var cancelled=CancellationTokenSource.CreateLinkedTokenSource(ct)){
            var unread=new FaultBody();
            var response=new HttpResponseMessage(HttpStatusCode.NotAcceptable){Content=unread};
            response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(8));
            check(await Reject(response,cancelled.Cancel,cancelled.Token) is NativeTransferException{PreuploadRefused406:true}&&
                !unread.Read&&db.PreuploadUntil(uid,DateTimeOffset.UtcNow)!=null,
                "已获 406 后取消不继续读取正文，也不丢失 Retry-After");
        }
        var header=Body(new{code=601,message=Fast});
        header.Headers.TryAddWithoutValidation("X-Bili-Status-Code","-101");
        check(NativeCreator.NeedsLogin(await Reject(header)),"明确登录失效响应头优先，不把 406 当作可以自行续传");
        var challenge=Body(new{code=601,message=Fast});
        challenge.Headers.TryAddWithoutValidation("X-Bili-Status-Code","-352");
        challenge.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(35));
        var verification=await Reject(challenge);
        check(NativeCreator.VerificationRequired(verification)&&NativeCreator.VerificationDeadline(verification)>=received.AddMinutes(35)&&
            !NativeCreator.DailyQuotaReached(verification),"明确验证头优先，验证截止不早于平台等待时间");
        var numeric=Body(new{message=Secret});
        numeric.Headers.TryAddWithoutValidation("X-Bili-Status-Code","601");
        check(OnlyThis(await Reject(numeric)),"单独的 601 响应头不能解释为上传过快");
        var prompt=await Reject(Body(new{code=601,message="请完成安全验证",data=new{v_voucher=Secret}}));
        check(NativeCreator.VerificationRequired(prompt)&&!NativeCreator.DailyQuotaReached(prompt),"明确验证转入平台复核，不记录凭证");
        check(NativeCreator.NeedsLogin(await Reject(Body(new{code=-101,message=Secret}))),"明确未登录转入登录保护");
        var quota=await Reject(Body(new{code=-1,message="今日投稿次数已达上限",url="https://"+Secret}));
        check(NativeCreator.DailyQuotaReached(quota)&&NativeCreator.ResponseEndpoint(quota)=="/preupload"&&
            db.UploadQuotaUntil(uid,DateTimeOffset.UtcNow)!=null&&db.PreuploadUntil(uid,DateTimeOffset.UtcNow)==null,
            "明确今日投稿额度用尽，保留预上传来源，不误当最终提交拒绝");
        var temporary=await Reject(Body(new{code=601,message=Fast,data=new{token=Secret}},200));
        var delay=new VerificationWindow().Extend(received,NativeCreator.VerificationDeadline(temporary));
        check(NativeCreator.VerificationRequired(temporary)&&!NativeCreator.DailyQuotaReached(temporary)&&
            !NativeCreator.SubmissionFrequencyRestricted(temporary)&&!db.PostingHoldActive(uid,DateTimeOffset.UtcNow)&&
            delay.Until==received.AddMinutes(5)&&temporary.Message.Contains("上传视频过快")&&!temporary.Message.Contains("406")&&
            db.Events().Any(e=>e.Kind=="NATIVE_PREUPLOAD_SPEED"&&e.Detail.Contains("200")&&!e.Detail.Contains("406")),
            "HTTP 200 明确上传过快按临时限速复核，不套用 406 或 24 小时等待");
        var speedWait=Body(new{code=601,msg=Fast},200);
        speedWait.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.FromMinutes(36));
        var speed=await Reject(speedWait);
        check(NativeCreator.PreuploadSpeedWait(speed)&&NativeCreator.VerificationDeadline(speed)>=received.AddMinutes(36)&&
            !speed.Message.Contains("406")&&!db.PostingHoldActive(uid,DateTimeOffset.UtcNow),
            "HTTP 200 精确限速收到更晚的 Retry-After，复核时间服从平台要求");
        var other=await Reject(Body(new{code=601,message=Secret},200));
        check(!NativeCreator.RequiresPause(other)&&!other.Message.Contains("406")&&!db.PostingHoldActive(uid,DateTimeOffset.UtcNow),
            "HTTP 200 只给 601 和非标准文案不推断限速，不泄露原消息");
    }

    sealed class FaultBody:HttpContent {
        readonly Task? stall;
        readonly bool failDispose;
        internal bool Read;
        internal FaultBody(Task? stall=null,bool failDispose=false){
            this.stall=stall;
            this.failDispose=failDispose;
            Headers.ContentType=new("application/json");
        }
        static HttpRequestException Reset()=>new(HttpRequestError.ConnectionError,Secret,
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset));
        protected override void Dispose(bool disposing){
            base.Dispose(disposing);
            if(disposing&&failDispose)throw Reset();
        }
        protected override bool TryComputeLength(out long length){length=32;return true;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context){
            Read=true;
            return stall??Task.FromException(Reset());
        }
    }
}
