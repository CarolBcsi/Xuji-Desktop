using System.Net;
using System.Text;
using Xuji.Core;

internal static class CatalogPolicyChecks {
    sealed class Clock:TimeProvider{
        internal DateTimeOffset Now=new(2026,5,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    sealed class Local:HttpMessageHandler{
        internal TaskCompletionSource<bool> Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        internal int Status=200;
        internal int Seconds;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Calls++;
            await Release.Task.WaitAsync(token);
            var message=new HttpResponseMessage((HttpStatusCode)Status){
                RequestMessage=request,Content=new StringContent("<html>星港</html>",Encoding.UTF8,"text/html")
            };
            if(Seconds>0)message.Headers.RetryAfter=new(TimeSpan.FromSeconds(Seconds));
            return message;
        }
    }
    internal static async Task Run(Action<bool,string> check){
        var clock=new Clock();
        var policy=new CatalogRequestPolicy(clock);
        var host=new Uri("https://lookup.example.org/shows/27");
        var local=new Local();
        using var client=new CatalogClient(new CatalogTransport(local,policy));
        Task<string> Load(CancellationToken token=default)=>Store.ReadLookupAsync(client,host,false,token);
        var one=Load();
        using var token=new CancellationTokenSource();
        var two=Load(token.Token);
        var three=Load();
        check(local.Calls==1&&policy.Active==1,"同一公开查询合并，仅发一次");
        token.Cancel();
        try{await two;throw new Exception("joined cancellation");}
        catch(OperationCanceledException){check(!one.IsCompleted&&!three.IsCompleted,"取消加入查询不影响原请求");}
        local.Release.SetResult(true);
        check((await one)==(await three)&&policy.Active==0,"同请求共用解析文本，结束释放");
        await Load();
        check(local.Calls==2&&policy.Active==0,"结束后再次刷新不使用陈旧正文");
        local.Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var owner=new CancellationTokenSource();
        one=Load(owner.Token);
        two=Load();
        owner.Cancel();
        try{await one;throw new Exception("owner cancellation");}catch(OperationCanceledException){}
        local.Release.SetResult(true);
        check((await two).Contains("星港")&&local.Calls==4&&policy.Active==0,"发起人取消，其他调用方仍可按自身期限查一次");
        using var post=new HttpRequestMessage(HttpMethod.Post,host);
        using var custom=new HttpRequestMessage(HttpMethod.Get,host);
        custom.Headers.TryAddWithoutValidation("X-Test","isolate");
        foreach(var req in new[]{post,custom}){
            int requests=0;
            var done=new TaskCompletionSource<string>();
            Task<string> Read(){requests++;return done.Task;}
            var a=policy.Read(req,false,"",Read,default);
            var b=policy.Read(req,false,"",Read,default);
            done.SetResult("");
            await Task.WhenAll(a,b);
            check(requests==2&&policy.Active==0,req.Method+" 非公开或附加请求头不共享");
        }
        local.Status=503;
        local.Seconds=90;
        try{await Load();throw new Exception("503 allowed");}catch(InvalidDataException){}
        clock.Now=clock.Now.AddSeconds(89);
        try{await Load();throw new Exception("early retry");}
        catch(InvalidDataException e){check(e.Message.Contains("暂缓")&&local.Calls==5&&policy.Active==0,"遵守 Retry-After，暂缓期间不发请求");}
        clock.Now=clock.Now.AddSeconds(1);
        local.Status=200;local.Seconds=0;
        await Load();
        check(local.Calls==6&&policy.Remaining(host)==0,"到期后下一次请求可恢复，不主动重放");
        using var limited=new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter=new(clock.Now.AddMinutes(4));
        policy.Observe(host,limited);
        check(policy.Remaining(host)==240&&policy.Remaining(new Uri("https://other.example.org/"))==0,"HTTP 日期形式的等待只影响当前服务");
        clock.Now=clock.Now.AddMinutes(4);
        using var success=new HttpResponseMessage(HttpStatusCode.OK);
        policy.Observe(host,success);
        foreach(int delay in new[]{5,10,20,40,80,80}){
            policy.Failed(host);
            check(policy.Remaining(host)==delay,"连续失败退避 "+delay+" 秒");
            clock.Now=clock.Now.AddSeconds(delay);
        }
        policy.Observe(host,success);
        policy.Failed(host);
        check(policy.Remaining(host)==5,"服务恢复重置失败次数");
    }
}
