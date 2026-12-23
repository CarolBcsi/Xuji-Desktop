using System.Net;
using System.Text;
using Xuji.Core;

const string source="Two friends discover a mysterious island and begin a new adventure.";
const string chinese="两位朋友发现了一座神秘的小岛，并开始了一段新的冒险。";
static void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);}
static HttpResponseMessage Reply(string value,HttpStatusCode status=HttpStatusCode.OK)=>new(status){Content=new StringContent(value,Encoding.UTF8,"application/json")};
static string Edge(string value)=>System.Text.Json.JsonSerializer.Serialize(new[]{new{translations=new[]{new{text=value,to="zh-Hans"}}}});
int calls=0;
var handler=new Handler(async(r,ct)=>{
    calls++;
    Check(!r.Headers.Contains("Cookie")&&!r.Headers.Contains("Authorization"),"no session headers");
    Check(r.RequestUri!.Host=="edge.microsoft.com","fixed Edge host");
    Check(await r.Content!.ReadAsStringAsync(ct)==System.Text.Json.JsonSerializer.Serialize(new[]{source}),"Edge string array payload");
    return Reply(Edge(chinese));
});
var endpoint=new WebPlotTranslation.Endpoint(new HttpClient(handler));
Check(await endpoint.TranslateAsync(source,default)==chinese,"Edge translation");
Check(await endpoint.TranslateAsync(source,default)==chinese&&calls==1,"cache");
Check(await endpoint.TranslateAsync("token=private",default)==""&&calls==1,"unsafe source rejected");
int edgeCalls=0,googleCalls=0;
endpoint=new(new HttpClient(new Handler((r,ct)=>{
    if(r.RequestUri!.Host=="edge.microsoft.com"){edgeCalls++;var result=Reply("{}",HttpStatusCode.TooManyRequests);result.Headers.RetryAfter=new(TimeSpan.FromHours(1));return Task.FromResult(result);}
    googleCalls++;return Task.FromResult(Reply("[[[\""+chinese+"\",\"original\",null,null]],null,\"en\"]"));
})));
Check(await endpoint.TranslateAsync(source,default)==chinese,"429 Google fallback");
Check(await endpoint.TranslateAsync(source+" Again.",default)==chinese&&edgeCalls==1&&googleCalls==2,"Edge cooldown");
endpoint=new(new HttpClient(new Handler((r,ct)=>Task.FromResult(Reply(Edge("翻译失败"))))));
Check(await endpoint.TranslateAsync(source,default)=="","invalid output rejected");
int blockedCalls=0;
endpoint=new(new HttpClient(new Handler((r,ct)=>{
    blockedCalls++;return Task.FromResult(Reply("<html>captcha</html>",HttpStatusCode.Forbidden));
})));
Check(await endpoint.TranslateAsync(source,default)==""&&blockedCalls==2,"forbidden fails closed");
Check(await endpoint.TranslateAsync(source+" Again.",default)==""&&blockedCalls==2,"both providers cooldown");
endpoint=new(new HttpClient(new Handler(async(r,ct)=>{
    if(r.RequestUri!.Host=="edge.microsoft.com"){await Task.Delay(10000,ct);return Reply("{}");}
    return Reply("[[[\""+chinese+"\",\"original\",null,null]],null,\"en\"]");
})));
var budgetWatch=System.Diagnostics.Stopwatch.StartNew();
Check(await endpoint.TranslateAsync(source,default)==chinese&&budgetWatch.ElapsedMilliseconds<4500,"timeout fallback within total budget");
endpoint=new(new HttpClient(new Handler(async(r,ct)=>{await Task.Delay(10000,ct);return Reply("{}");})));
using(var cancel=new CancellationTokenSource(40)){
    try{await endpoint.TranslateAsync(source,cancel.Token);throw new Exception("cancellation swallowed");}
    catch(OperationCanceledException){Console.WriteLine("PASS active cancellation");}
}
if(args.Contains("--live")){
    using var http=new HttpClient(ChineseMachineTranslation.Transport()){Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=65536};
    var watch=System.Diagnostics.Stopwatch.StartNew();
    var value=await new WebPlotTranslation.Endpoint(http).TranslateAsync(source,default);
    Console.WriteLine($"LIVE elapsed={watch.ElapsedMilliseconds}ms chinese={ChineseMachineTranslation.IsChinese(value)} text={value}");
}
sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request,ct);
}
