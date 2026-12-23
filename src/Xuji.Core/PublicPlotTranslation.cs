using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

// Plain translation endpoint. Never send a creator session, a user-written draft,
// video title, file name, or account metadata. Only public Bangumi plots reach here.
internal static class PublicPlotTranslation {
    static readonly Lazy<Endpoint> Online=new(()=>new(new HttpClient(new HttpClientHandler{
        UseCookies=false,UseDefaultCredentials=false,AllowAutoRedirect=false
    }){MaxResponseContentBufferSize=65536,Timeout=TimeSpan.FromSeconds(5)}));
    internal static Task<string> RequestAsync(string source,CancellationToken ct)=>
        Online.Value.TranslateAsync(source,ct);

    internal sealed class Endpoint(HttpClient http) {
        long resume,nextStart;
        readonly SemaphoreSlim limit=new(1,1);
        internal async Task<string> TranslateAsync(string source,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(source.Length is 0 or >3000||!ChineseMachineTranslation.Accepts(source)||Interlocked.Read(ref resume)>Environment.TickCount64)return "";
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(4));
            var token=budget.Token;
            try{
                await limit.WaitAsync(token).ConfigureAwait(false);
                try{
                    if(Interlocked.Read(ref resume)>Environment.TickCount64)return "";
                    long delayStart=nextStart-Environment.TickCount64;
                    if(delayStart>0)await Task.Delay((int)delayStart,token).ConfigureAwait(false);
                    nextStart=Environment.TickCount64+1600;
                    using var request=new HttpRequestMessage(HttpMethod.Post,"https://uapis.cn/api/v1/translate/text"){
                        Content=JsonContent.Create(new{to_lang="zh",text=source})
                    };
                    request.Headers.UserAgent.ParseAdd("XujiStudio/XujiDesktop");
                    using var response=await http.SendAsync(request,token).ConfigureAwait(false);
                    if(response.StatusCode!=HttpStatusCode.OK){
                        var hint=response.Headers.RetryAfter;
                        var asked=hint?.Delta??hint?.Date-DateTimeOffset.UtcNow;
                        long delay=response.StatusCode switch{
                            HttpStatusCode.PaymentRequired or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden=>86400000L,
                            HttpStatusCode.TooManyRequests=>600000L,
                            _=>60000L
                        };
                        if(response.StatusCode==HttpStatusCode.TooManyRequests){
                            var bodyText=await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                            if(bodyText.Contains("VISITOR_MONTHLY_",StringComparison.OrdinalIgnoreCase)){
                                var now=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
                                delay=(long)(new DateTimeOffset(now.Year,now.Month,1,0,0,0,now.Offset).AddMonths(1)-now).TotalMilliseconds;
                            }
                        }
                        Interlocked.Exchange(ref resume,Environment.TickCount64+Math.Max(delay,(long)(asked?.TotalMilliseconds??0)));
                        return "";
                    }
                    using var body=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                        new JsonDocumentOptions{MaxDepth=12,AllowDuplicateProperties=false});
                    var root=body.RootElement;
                    if(root.ValueKind!=JsonValueKind.Object||root.TryGetProperty("error",out _)||
                        root.TryGetProperty("code",out _)||!root.TryGetProperty("text",out var original)||
                        original.GetString()!=source||!root.TryGetProperty("translate",out var translated))return "";
                    var value=translated.GetString()?.Trim();
                    ct.ThrowIfCancellationRequested();
                    if(value==null||value.Length>4000||source.Trim()==value||!ChineseMachineTranslation.Accepts(value)
                        ||!ChineseMachineTranslation.IsChinese(value)||value.Count(ChineseMachineTranslation.Han)<Math.Max(1,source.Length/10))return "";
                    return value;
                }finally{limit.Release();}
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return "";}
            catch(Exception ex)when(ex is HttpRequestException or IOException or JsonException or InvalidOperationException or FormatException){
                ct.ThrowIfCancellationRequested();
                return "";
            }
        }
    }
}
