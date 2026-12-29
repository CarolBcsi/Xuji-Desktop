using System.Net;
using System.Text.Json;
using Xuji.Core;

sealed class GatewayCases(string scenario,byte[] bytes) : HttpMessageHandler,IProgress<NativeProgress> {
    const int Block=196608;
    int ticket,opened,merged;
    readonly List<int> puts=[];
    readonly List<NativeProgress> updates=[];
    readonly DateTimeOffset serverDeadline=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()+900);
    string? sixth;
    Action? change;
    public void Report(NativeProgress value){
        updates.Add(value);
        if(value.Step.Contains("重试"))change?.Invoke();
    }
    static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
    static HttpResponseMessage Gateway(int code)=>new((HttpStatusCode)code){Content=new StringContent(code==502?"502 Bad Gateway":"<html><h1>504 Gateway Time-out</h1></html>")};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        var uri=req.RequestUri!;
        if(uri.AbsolutePath=="/preupload"&&req.Method==HttpMethod.Get){
            ticket++;
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://upload/fixture.mp4",auth="test",biz_id=5,chunk_size=Block});
        }
        if(uri.Host!="fixture.bilivideo.com"||req.Headers.GetValues("X-Upos-Auth").Single()!="test")throw new Exception("Wrong storage identity");
        if(req.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&output=json&")){
            opened++;
            return scenario=="start"?Gateway(504):Json(new{upload_id="fixed"});
        }
        if(req.Method==HttpMethod.Post){
            merged++;
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            var tags=doc.RootElement.GetProperty("parts").EnumerateArray().Select(p=>p.GetProperty("eTag").GetString());
            if(!tags.SequenceEqual(Enumerable.Range(1,7).Select(i=>"ok"+i)))throw new Exception("错误合并成员");
            return scenario=="finish"?Gateway(504):Json(new{OK=1});
        }
        if(req.Method!=HttpMethod.Put||!uri.Query.StartsWith("?uploadId=fixed&"))throw new Exception("Unexpected request");
        int part=int.Parse(uri.Query.Split("partNumber=")[1].Split('&')[0]);
        puts.Add(part);
        int start=(part-1)*Block;
        var actual=await req.Content!.ReadAsByteArrayAsync(ct);
        if(!actual.AsSpan().SequenceEqual(bytes.AsSpan(start,Math.Min(Block,bytes.Length-start))))throw new Exception("Wrong PUT bytes");
        if(part==6){
            if((sixth??=uri.AbsoluteUri)!=uri.AbsoluteUri)throw new Exception("Changed URL");
            int attempt=puts.Count(n=>n==6);
            if(attempt==1&&scenario.StartsWith("server-")){
                var failure=new HttpResponseMessage(HttpStatusCode.InternalServerError){Content=new StringContent(scenario switch{
                    "server-empty"=>"",
                    "server-json"=>"{\"code\":-101,\"message\":\"error\"}",
                    "server-unknown"=>"UPOS 后端返回未知状态",
                    "server-verify"=>"500 Internal Server Error · 需要验证",
                    _=>"500 Internal Server Error"
                })};
                if(scenario=="server-wait")failure.Headers.TryAddWithoutValidation("Retry-After","45");
                if(scenario=="server-deadline")failure.Headers.RetryAfter=new(serverDeadline);
                if(scenario=="server-limit")failure.Headers.TryAddWithoutValidation("X-Bili-Status-Code","-101");
                return failure;
            }
            if(scenario=="exhausted"||attempt==1&&scenario is "504" or "twice" or "guard" or "account" or "cancel" or "changed")
                return Gateway(504);
            if(attempt==1&&scenario=="502"||attempt==2&&scenario=="twice")return Gateway(502);
            if(scenario=="retry-after"){
                var response=Gateway(504);response.Headers.TryAddWithoutValidation("Retry-After","45");return response;
            }
            if(scenario=="risk")return new(HttpStatusCode.BadGateway){Content=new StringContent("502 Bad Gateway: captcha challenge 风控")};
            if(scenario=="auth")return new(HttpStatusCode.GatewayTimeout){Content=new StringContent("{\"code\":-101,\"message\":\"请登录\"}")};
        }
        var reply=Json(new{});reply.Headers.ETag=new($"\"ok{part}\"");return reply;
    }
    internal static async Task Run(string file,Action<bool,string> check){
        var data=new byte[6*Block+131];new Random(9855).NextBytes(data);
        foreach(var mode in new[]{"server-plain","server-empty","server-json","server-unknown","server-verify","server-wait","server-limit",
            "server-deadline",
            "504","502","twice","exhausted","retry-after","auth","risk","cancel","account","guard","changed","start","finish"}){
            File.WriteAllBytes(file,data);
            using var handler=new GatewayCases(mode,data);
            using var client=new NativeCreator(handler,handler);
            void Login()=>typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(7,"fixture"));
            Login();
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,mode=="changed"?FileShare.ReadWrite:FileShare.Read);
            bool suspended=false;
            handler.change=()=>{
                if(mode=="cancel")cancel.Cancel();
                if(mode=="account")Login();
                if(mode=="guard")suspended=true;
                if(mode=="changed")File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-5));
            };
            string? result=null;Exception? error=null;
            var began=DateTimeOffset.UtcNow;
            try{result=await client.Transfer(stream,()=>{if(suspended)throw new InvalidOperationException("已停止");},handler,cancel.Token);}
            catch(Exception e){error=e;}
            if(mode is "server-wait" or "server-deadline"){
                var now=DateTimeOffset.UtcNow;
                var deadline=error==null?null:NativeCreator.VerificationDeadline(error);
                var blocked=default(VerificationWindow).Extend(now,deadline);
                check(error!=null&&NativeCreator.VerificationRequired(error)&&NativeCreator.ResponseCode(error)==500&&
                    deadline!=null&&(mode=="server-wait"?deadline>=began.AddSeconds(45)&&blocked.Until>=now.AddMinutes(5):
                        deadline==handler.serverDeadline&&blocked.Until==handler.serverDeadline),
                    mode+" · PUT 500 保留平台指定截止时间，取平台等待与本地复查较晚者");
            }
            bool accepted=mode is "504" or "502" or "twice" or "server-plain" or "server-empty";
            int attempts=mode is "exhausted" or "twice"?3:accepted?2:1;
            int[] expected=mode=="start"?[]:[1,2,3,4,5,..Enumerable.Repeat(6,attempts),..(accepted||mode=="finish"?new[]{7}:Array.Empty<int>())];
            check(handler.ticket==1&&handler.opened==1&&handler.merged==(accepted||mode=="finish"?1:0)&&handler.puts.SequenceEqual(expected)&&
                (accepted?result=="fixture"&&error==null:result==null&&error!=null),mode+" · 仅第 6 块复用上传会话，禁止重复 POST");
            check(handler.updates.Select(x=>x.Bytes).SequenceEqual(handler.updates.Select(x=>x.Bytes).Order())&&
                handler.updates.Where(x=>x.Step.Contains("重试")).All(x=>x.Bytes==5*Block)&&
                (mode!="exhausted"||error is NativeTransferException{CanDefer:true}&&error.Message.Contains("504")&&error.Message.Contains("第 6 分片")),
                mode+" · 进度不倒退，不确认失败块");
        }
    }
}
