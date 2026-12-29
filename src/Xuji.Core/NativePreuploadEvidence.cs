using System.Text.Json;

namespace Xuji.Core;

// Only the ticket GET uses this classifier. Never hand a refusal body to
// the generic API formatter: its text may contain signed URLs or credentials.
public sealed partial class NativeCreator {
    const int PreuploadEvidenceLimit=16*1024;
    const string PreuploadPath="/preupload";
    const string UploadTooFast="您上传视频过快，请您稍作休息后再继续";
    static readonly object preuploadSpeedKey=new();
    internal static bool PreuploadSpeedWait(Exception error)=>error.Data.Contains(preuploadSpeedKey);

    static DateTimeOffset? TicketRetryAfter(HttpResponseMessage response){
        var wait=response.Headers.RetryAfter;
        if(wait?.Delta is not {} delta)return wait?.Date;
        var now=DateTimeOffset.UtcNow;
        return delta>=DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delta;
    }
    static Exception? TicketHeaderProtection(HttpResponseMessage response,DateTimeOffset? due){
        string? Single(string name)=>response.Headers.NonValidated.TryGetValues(name,out var values)&&
            values.Count==1?values.Single():null;
        // Only exact, known control values. Header contents never leave this method.
        if(Single("cf-mitigated")=="challenge")return Verification(0,due);
        return Single("X-Bili-Status-Code") switch{
            "-101"=>Expired(),
            "-352"=>Verification(-352,due),"-412"=>Verification(-412,due),
            "-429"=>Verification(-429,due),"-509"=>Verification(-509,due),"-702"=>Verification(-702,due),
            "403"=>Verification(403,due),"412"=>Verification(412,due),"429"=>Verification(429,due),
            "137022"=>TicketFrequency(),
            _=>null
        };
    }
    static InvalidDataException TicketFrequency()=>new("预上传收到明确的投稿频率限制，未提交，到期后重新核对。"){
        Data={[holdKey]=true,[submissionFrequencyKey]=true,[responseEndpointKey]=PreuploadPath}
    };
    static NativeTransferException Ticket406(DateTimeOffset? due,bool fast=false)=>
        new(NativeTransferFailure.PreuploadNotConfirmed,406,preuploadTooFast:fast){RetryAfter=due};
    static Exception? TicketProtection(JsonElement root,bool refused,DateTimeOffset? due){
        if(root.ValueKind!=JsonValueKind.Object||AmbiguousField(root,"code")||N(root,"code") is not long code||code==0)
            return null;
        if(code==-101)return Expired();
        if(code is -352 or -412 or -429 or -509 or -702 or 403 or 412 or 429)return Verification(code,due);
        if(code==137022)return TicketFrequency();
        if(code is -403 or -111 or 401)return null;
        bool Ambiguous(string key)=>AmbiguousField(root,key)||Field(root,key).ValueKind is not
            (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.String);
        if(Ambiguous("message")||Ambiguous("msg"))return null;
        var message=S(root,"message").Trim();
        var alternate=S(root,"msg").Trim();
        if(RequiresVerificationText(message)||RequiresVerificationText(alternate))return Verification(0,due);
        if(message.Length>0&&alternate.Length>0&&message!=alternate)return null;
        if(message.Length==0)message=alternate;
        if(code==601&&(message==UploadTooFast||message==UploadTooFast+"。")){
            // A real 406 must keep its exact episode and multipart journal.
            // A successful HTTP envelope with this API error instead enters
            // the existing bounded temporary platform backoff, never a day hold.
            if(refused)return Ticket406(due,true);
            return new InvalidDataException("预上传时平台明确提示上传视频过快，稍后自动复核，未提交。"){
                Data={[holdKey]=true,[verificationKey]=(object?)due??true,[preuploadSpeedKey]=true,
                    [responseCodeKey]=601L,[responseEndpointKey]=PreuploadPath}
            };
        }
        if(!refused&&IsSubmissionFrequencyLimit(message))return TicketFrequency();
        if(!IsDailyUploadLimit(message))return null;
        var quota=new InvalidDataException("平台明确提示今日投稿额度已满，未提交，等待复核。"){
            Data={[holdKey]=true,[uploadQuotaKey]=true,[responseEndpointKey]=PreuploadPath}
        };
        var received=DateTimeOffset.UtcNow;
        var reset=DailyRetryAt(message,received);
        if(due>(reset??received.AddHours(24)))reset=due;
        if(reset!=null)quota.Data[quotaDeadlineKey]=reset;
        return quota;
    }
    static async Task<Exception> TicketRefusal(HttpResponseMessage response,CancellationToken ct){
        DateTimeOffset? due=null;
        try{
            due=TicketRetryAfter(response);
            if(TicketHeaderProtection(response,due) is {} protection)return protection;
            var fallback=Ticket406(due);
            if(ct.IsCancellationRequested)return fallback;
            var content=response.Content;
            var type=content.Headers.ContentType;
            if(!string.Equals(type?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)||
               type?.CharSet?.Trim('"') is {Length:>0} charset&&!charset.Equals("utf-8",StringComparison.OrdinalIgnoreCase)||
               content.Headers.ContentEncoding.Count!=0)return fallback;
            var size=content.Headers.ContentLength;
            if(size is <=0 or >PreuploadEvidenceLimit)return fallback;
            // Automatic decompression may remove Content-Length. Bound the
            // actual buffered bytes and the elapsed wait, even for a peer
            // ignoring cancellation. A timeout must never enter GET recovery.
            using var window=CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(TimeSpan.FromSeconds(1));
            await content.LoadIntoBufferAsync(PreuploadEvidenceLimit,window.Token).WaitAsync(window.Token).ConfigureAwait(false);
            var bytes=await content.ReadAsByteArrayAsync(window.Token).ConfigureAwait(false);
            if(bytes.Length is 0 or >PreuploadEvidenceLimit||size.HasValue&&size!=bytes.Length||window.IsCancellationRequested)
                return fallback;
            using var document=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=12});
            return TicketProtection(document.RootElement,true,due)??fallback;
        }catch(Exception){
            // Diagnostics are optional after the definitive HTTP refusal.
            // Do not propagate any content exception, including cancellation,
            // into transport retry or retain it as an inner exception.
            return Ticket406(due);
        }finally{
            // Disposing a failing content stream can itself throw a connection
            // reset. The server has already answered: no second ticket GET.
            try{response.Dispose();}catch(Exception){}
        }
    }
    static async Task<JsonElement> PreuploadReply(HttpResponseMessage response,CancellationToken ct){
        var due=TicketRetryAfter(response);
        if(TicketHeaderProtection(response,due) is {} protection)throw protection;
        // The transport already buffered successful tickets. Retain the
        // original success schema and limit only error classification.
        var bytes=await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        try{
            using var json=JsonDocument.Parse(bytes,new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=48});
            var root=json.RootElement;
            if(root.ValueKind==JsonValueKind.Object&&!AmbiguousField(root,"code")&&
                (Field(root,"code").ValueKind==JsonValueKind.Undefined||N(root,"code")==0))return root.Clone();
            if(bytes.Length<=PreuploadEvidenceLimit&&TicketProtection(root,false,due) is {} failure)throw failure;
            throw new InvalidDataException("预上传未获确认，平台未提供明确原因，未提交。");
        }catch(Exception error)when(error is JsonException or InvalidOperationException){
            throw new JsonException("预上传回复无法核实，未提交。");
        }
    }
}

public sealed partial class Store {
    internal void RecordPreuploadSpeed(long uid,DateTimeOffset received,bool refused){
        try{
            // One bounded spacing rule for ticket requests only. No episode,
            // credential, response body or account-wide pause is stored here.
            Exec("CREATE TABLE IF NOT EXISTS native_ticket_slow(uid INTEGER PRIMARY KEY,observed INTEGER NOT NULL)");
            Exec("""
                INSERT INTO native_ticket_slow(uid,observed) VALUES($0,$1)
                ON CONFLICT(uid) DO UPDATE SET observed=MAX(observed,excluded.observed)
                """,uid,received.UtcTicks);
            Event("NATIVE_PREUPLOAD_SPEED",refused?
                "预上传 HTTP 406，平台明确提示上传视频过快，保留本集占位，按等待时间复核。":
                "预上传 HTTP 200，平台明确提示上传视频过快，按临时限速复核。");
        }catch(Exception error)when(error is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or IOException){
            // A diagnostic must never replace the actual refusal or its deadline.
        }
    }
}
