using System.Net;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    static readonly object archiveLimitKey=new();
    internal static bool SingleArchiveLimit(Exception error)=>error.Data.Contains(archiveLimitKey);

    // An account's daily edit quota is not the same thing as one video's
    // edit count. Only a complete, target-specific sentence may be isolated.
    static bool IsSingleArchiveLimit(string message){
        if(message.Length is 0 or >256)return false;
        var text=string.Concat(message.Where(c=>!char.IsWhiteSpace(c)));
        return Regex.IsMatch(text,
            @"^(?:您(?:的)?)?(?:今天|今日|当日|当天|每日|每天|单日)?"+
            @"(?:(?:该|本|此|单个|每个|单条)(?:稿件|视频|投稿)|单稿|该稿|此稿|本稿)"+
            @"(?:的)?(?:今天|今日|当日|当天|每日|每天|单日)?(?:的)?"+
            @"(?:投稿|上传|编辑|修改|替换|换源|提交)(?:操作)?次数(?:已经|已)?"+
            @"(?:达(?:到)?(?:每日|今日|当天)?上限|超过上限|超限|用完|用尽|已满|满)"+
            @"(?:[，,。](?:请)?(?:明天|明日|次日|稍后)(?:再试|重试))?[。！!.]*$",RegexOptions.CultureInvariant);
    }

    // The transport buffers these site responses before handing them over.
    // Keep the method and a query-free endpoint, never the body or request.
    // A POST with the same status is uncertain and cannot enter GET retry.
    sealed class GatewayFailure(HttpStatusCode status,HttpMethod method,string endpoint)
        :HttpRequestException($"平台 HTTP {(int)status}，响应未确认。",null,status){
        internal bool Read=>method==HttpMethod.Get;
        internal bool Submission=>method==HttpMethod.Post&&endpoint=="/x/vu/web/add/v3";
    }
    internal static bool TemporarySiteRead(Exception error)=>error is GatewayFailure {Read:true};
    internal static bool UncertainSubmission(Exception error)=>error is GatewayFailure {Submission:true}||
        SingleArchiveLimit(error)&&ResponseEndpoint(error)=="/x/vu/web/add/v3";
    internal static bool GatewayResponse(Exception error)=>error is GatewayFailure;

    static async Task<bool> TemporaryGateway(HttpResponseMessage response,CancellationToken ct){
        if((int)response.StatusCode is not (408 or 500 or 502 or 503 or 504)||
           new[]{"Retry-After","WWW-Authenticate","Proxy-Authenticate","Location","cf-mitigated","X-Bili-Status-Code"}
               .Any(response.Headers.Contains)||response.Content.Headers.ContentLength>16384)return false;
        static bool Denied(string value)=>new[]{"captcha","challenge","risk","too many","rate limit","denied","forbidden",
            "authenticat","unauthorized","retry-after","login","sign in","access control","token","登录","频率","限流","验证","风控","限制","权限","拒绝","额度",
            "上限","401","403","407","412","429"}.Any(x=>value.Contains(x,StringComparison.OrdinalIgnoreCase));
        if(Denied(response.ReasonPhrase??""))return false;
        if(response.Content.Headers.ContentLength==0)return true;
        var type=response.Content.Headers.ContentType?.MediaType;
        if(type!=null&&!type.StartsWith("text/",StringComparison.OrdinalIgnoreCase))return false;
        try{
            await response.Content.LoadIntoBufferAsync(16384,ct).ConfigureAwait(false);
            var body=(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
            if(body.Length==0)return true;
            if(body[0] is '{' or '['||Denied(body))return false;
            return new[]{"Request Timeout","Internal Server Error","Bad Gateway","Service Unavailable","Gateway Timeout",
                "Gateway Time-out","网关超时","网关错误"}.Any(x=>body.Contains(x,StringComparison.OrdinalIgnoreCase));
        }catch(Exception e)when(!ct.IsCancellationRequested&&e is HttpRequestException or IOException or
            InvalidOperationException or ArgumentException){return false;}
    }
}
