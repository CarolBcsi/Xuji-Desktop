using System.Net.Sockets;

namespace Xuji.Core;

// Fixed diagnostic values only. Never retain upload credentials, response bodies,
// file paths or signed storage URLs in an event or monitoring response.
internal enum NativeTransferFailure {
    InvalidSource,InvalidStorageAddress,InvalidUploadParameters,MissingUploadId,
    PreuploadNotConfirmed,UploadStartNotConfirmed,ChunkNotConfirmed,MergeNotConfirmed,MissingMediaId,
    ChunkInterrupted,ChunkRouteChanged
}

internal sealed class NativeTransferException(NativeTransferFailure failure,int? httpStatus=null,int? part=null,bool preuploadTooFast=false)
    : IOException(ReasonFor(failure,httpStatus,part,preuploadTooFast)) {
    internal string DiagnosticCode=>failure switch{
        NativeTransferFailure.InvalidSource=>"invalidSource",
        NativeTransferFailure.InvalidStorageAddress=>"invalidStorageAddress",
        NativeTransferFailure.InvalidUploadParameters=>"invalidUploadParameters",
        NativeTransferFailure.MissingUploadId=>"missingUploadId",
        NativeTransferFailure.PreuploadNotConfirmed=>"preuploadNotConfirmed",
        NativeTransferFailure.UploadStartNotConfirmed=>"uploadStartNotConfirmed",
        NativeTransferFailure.ChunkNotConfirmed=>"chunkNotConfirmed",
        NativeTransferFailure.ChunkInterrupted=>"chunkInterrupted",
        NativeTransferFailure.ChunkRouteChanged=>"chunkRouteChanged",
        NativeTransferFailure.MergeNotConfirmed=>"mergeNotConfirmed",
        _=>"missingMediaId"
    };
    internal bool PreuploadRefused406=>failure==NativeTransferFailure.PreuploadNotConfirmed&&httpStatus==406;
    internal bool PreuploadTooFast=>PreuploadRefused406&&preuploadTooFast;
    internal DateTimeOffset? RetryAfter {get;init;}
    internal bool CanDefer=>failure==NativeTransferFailure.ChunkInterrupted||
        (failure is NativeTransferFailure.PreuploadNotConfirmed or NativeTransferFailure.UploadStartNotConfirmed or
        NativeTransferFailure.ChunkNotConfirmed or NativeTransferFailure.MergeNotConfirmed)&&httpStatus is 408 or 500 or 502 or 503 or 504;
    internal bool MediaSessionInterrupted=>CanDefer&&failure is NativeTransferFailure.UploadStartNotConfirmed or
        NativeTransferFailure.ChunkNotConfirmed or NativeTransferFailure.ChunkInterrupted or NativeTransferFailure.MergeNotConfirmed;
    string segment="";
    internal void Locate(int index,int count){
        if(index>0&&index<=count&&count>1)segment=$"第 {index}/{count} P · ";
    }
    internal string SafeReason=>segment+Message;
    static string ReasonFor(NativeTransferFailure failure,int? status,int? part,bool tooFast)=>failure switch{
        NativeTransferFailure.InvalidSource=>"成片长度或起始位置异常，未提交",
        NativeTransferFailure.InvalidStorageAddress=>"平台返回的存储地址不符合要求，未提交",
        NativeTransferFailure.InvalidUploadParameters=>"平台未返回有效的上传分片参数，未提交",
        NativeTransferFailure.MissingUploadId=>"平台未返回分片任务编号，未提交",
        NativeTransferFailure.PreuploadNotConfirmed when status==406=>tooFast?
            "预上传 HTTP 406，平台明确提示上传视频过快，未提交":"预上传 HTTP 406，平台未提供明确原因，未提交",
        NativeTransferFailure.PreuploadNotConfirmed=>$"平台预上传未获确认（HTTP {status}），未提交",
        NativeTransferFailure.UploadStartNotConfirmed=>$"创建分片任务未获确认（HTTP {status}），未提交",
        NativeTransferFailure.ChunkNotConfirmed=>$"第 {part} 分片未获确认（HTTP {status}），未提交",
        NativeTransferFailure.ChunkInterrupted=>$"第 {part} 分片连接中断，重试 2 次仍未获确认，未提交",
        NativeTransferFailure.ChunkRouteChanged=>$"第 {part} 分片的网络或代理已更改，未重发，未提交",
        NativeTransferFailure.MergeNotConfirmed when status!=null=>$"平台未确认分片合并（HTTP {status}），未提交",
        NativeTransferFailure.MergeNotConfirmed=>"平台未确认分片合并，未提交",
        _=>"上传结果缺少媒体编号，未提交"
    };
}

// Deliberately separate from read recovery. Only the same storage PUT, before
// any HTTP response, may use this narrow allow-list of transport failures.
internal static class NativePartRetry {
    static readonly string[] Refusals=["certificate","authentication","credential","ssl policy","forbidden","access denied",
        "refused","unauthorized","proxy","challenge","captcha","quota","rate limit","too many requests",
        "401","403","407","412","429","证书","认证","身份验证","拒绝","代理","登录","验证码","受限","限流","上限","权限","风控"];
    static readonly string[] Disconnects=["EOF","transport stream","transport connection","connection reset",
        "connection closed","传输流","传输连接","强迫关闭","连接重置","连接中断","连接已关闭"];
    static bool Refused(Exception e)=>NativeCreator.RequiresPause(e)||NativeCreator.NeedsLogin(e)||
        NativeCreator.DailyQuotaReached(e)||NativeCreator.SubmissionFrequencyRestricted(e)||NativeCreator.ResponseCode(e)!=null||
        Refusals.Any(term=>e.Message.Contains(term,StringComparison.OrdinalIgnoreCase));
    // Only the PUT loop owns an immutable upload ID, route, range and file
    // handle. A plain cancellation or an HTTP 408 is not a client timeout.
    internal static bool PutInterrupted(Exception error){
        if(error is not TaskCanceledException {InnerException:TimeoutException timeout})return Interrupted(error);
        if(Refused(error)||Refused(timeout))return false;
        if(timeout.InnerException==null)return true;
        if(timeout.InnerException is not OperationCanceledException canceled||Refused(canceled))return false;
        Exception? cause=canceled.InnerException;
        if(cause is IOException io&&io.GetType()==typeof(IOException)&&!Refused(io)&&io.InnerException!=null)
            cause=io.InnerException;
        return cause==null||cause is SocketException {InnerException:null,SocketErrorCode:SocketError.OperationAborted or
            SocketError.TimedOut or SocketError.Interrupted} socket&&!Refused(socket)||Interrupted(cause);
    }
    internal static bool Interrupted(Exception error){
        for(Exception? e=error;e!=null;e=e.InnerException){
            if(Refused(e))return false;
            switch(e){
                case HttpRequestException request:
                    if(request.StatusCode!=null||request.HttpRequestError is not (HttpRequestError.ResponseEnded or
                        HttpRequestError.SecureConnectionError or HttpRequestError.ConnectionError or HttpRequestError.Unknown))
                        return false;
                    if(request.InnerException==null)return request.HttpRequestError==HttpRequestError.ResponseEnded;
                    break;
                case HttpIOException http:
                    if(http.HttpRequestError!=HttpRequestError.ResponseEnded)return false;
                    if(http.InnerException==null)return true;
                    break;
                case SocketException socket:
                    return socket.InnerException==null&&socket.SocketErrorCode is SocketError.ConnectionAborted or
                        SocketError.ConnectionReset or SocketError.NetworkReset;
                case EndOfStreamException {InnerException:null}:
                    return true;
                case IOException io when io.GetType()==typeof(IOException):
                    if(io.InnerException==null)return Disconnects.Any(term=>io.Message.Contains(term,StringComparison.OrdinalIgnoreCase));
                    break;
                default:return false;
            }
        }
        return false;
    }
}
