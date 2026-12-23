using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// Only public plot text. A dedicated transport has no account cookies or credentials.
internal static class WebPlotTranslation {
    static readonly Lazy<Endpoint> Online=new(()=>new(new HttpClient(ChineseMachineTranslation.Transport()){
        Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=65536
    }));
    internal static Task<string> RequestAsync(string source,CancellationToken ct)=>Online.Value.TranslateAsync(source,ct);

    internal sealed class Endpoint(HttpClient http) {
        readonly SemaphoreSlim gate=new(1,1);
        readonly Dictionary<string,string> cache=new(StringComparer.Ordinal);
        readonly Queue<string> order=[];
        readonly long[] resume=new long[2];
        long nextStart;

        internal async Task<string> TranslateAsync(string source,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(source.Length is 0 or >3000||!ChineseMachineTranslation.Accepts(source))return "";
            if(ChineseMachineTranslation.IsChinese(source))return SourceMatching.Simplify(source);
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(4));
            var token=budget.Token;
            try{
                await gate.WaitAsync(token).ConfigureAwait(false);
                try{
                    if(cache.TryGetValue(source,out var saved))return saved;
                    for(int provider=0;provider<2;provider++){
                        if(resume[provider]>Environment.TickCount64)continue;
                        long delay=nextStart-Environment.TickCount64;
                        if(delay>0)await Task.Delay(TimeSpan.FromMilliseconds(delay),token).ConfigureAwait(false);
                        nextStart=Environment.TickCount64+1000;
                        using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);
                        attempt.CancelAfter(TimeSpan.FromMilliseconds(1800));
                        string result;
                        try{result=await Request(source,provider,attempt.Token).ConfigureAwait(false);}
                        catch(OperationCanceledException)when(!token.IsCancellationRequested){Pause(provider,60000);continue;}
                        catch(Exception e)when(e is HttpRequestException or IOException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException){
                            token.ThrowIfCancellationRequested();Pause(provider,60000);continue;
                        }
                        token.ThrowIfCancellationRequested();
                        if(!Valid(result,source)){Pause(provider,60000);continue;}
                        result=SourceMatching.Simplify(result);
                        if(order.Count>=128)cache.Remove(order.Dequeue());
                        order.Enqueue(source);cache[source]=result;
                        return result;
                    }
                    return "";
                }finally{gate.Release();}
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return "";}
        }

        static bool Valid(string value,string source)=>value.Length is >0 and <=4000&&
            value.Trim()!=source.Trim()&&ChineseMachineTranslation.Accepts(value)&&ChineseMachineTranslation.IsChinese(value)&&
            value.Count(ChineseMachineTranslation.Han)>=Math.Max(1,source.Length/10);
        void Pause(int provider,long delay)=>resume[provider]=Math.Max(resume[provider],Environment.TickCount64+delay);

        async Task<string> Request(string source,int provider,CancellationToken ct){
            using var request=provider==0
                ?new HttpRequestMessage(HttpMethod.Post,"https://edge.microsoft.com/translate/translatetext?api-version=3.0&to=zh-Hans"){
                    Content=JsonContent.Create(new[]{source})}
                :new HttpRequestMessage(HttpMethod.Get,"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=zh-CN&dt=t&q="+Uri.EscapeDataString(source));
            request.Headers.UserAgent.ParseAdd("XujiStudio/XujiDesktop");
            using var response=await http.SendAsync(request,ct).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK){
                var hint=response.Headers.RetryAfter;
                var retry=hint?.Delta??hint?.Date-DateTimeOffset.UtcNow;
                long delay=response.StatusCode switch{
                    HttpStatusCode.TooManyRequests=>600000,
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden=>86400000,
                    _=>60000
                };
                // Preserve long Retry-After without allowing untrusted overflow.
                Pause(provider,(long)Math.Clamp(Math.Max(delay,retry?.TotalMilliseconds??0),delay,TimeSpan.FromDays(365).TotalMilliseconds));
                return "";
            }
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
                new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
            var root=json.RootElement;
            if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()==0)return "";
            if(provider==0){
                if(root.GetArrayLength()!=1)return "";
                var rows=root[0].GetProperty("translations");
                if(rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=1||rows[0].GetProperty("to").GetString()!="zh-Hans")return "";
                return rows[0].GetProperty("text").GetString()?.Trim()??"";
            }
            var segments=root[0];
            if(segments.ValueKind!=JsonValueKind.Array)return "";
            var translated=new StringBuilder();
            foreach(var segment in segments.EnumerateArray()){
                if(segment.ValueKind!=JsonValueKind.Array||segment.GetArrayLength()<2||segment[0].ValueKind!=JsonValueKind.String)return "";
                translated.Append(segment[0].GetString());
            }
            return translated.ToString().Trim();
        }
    }
}
