using System.Net.Sockets;

namespace Xuji.Core;

// Only for a read-only account directory request. The caller must also check
// its own cancellation token. Never replay a transfer or a write on this basis.
internal static class CreatorReadRecovery {
    internal static TimeSpan Delay(int failures)=>
        TimeSpan.FromMinutes(WatchNetworkRecovery.DelayMinutes(Math.Max(1,failures)));

    internal static bool Temporary(Exception error){
        // ReadAsync marks both a changed page and wrapped HTTP failures as
        // refreshable. Only a marker without a cause is a page change itself.
        while(CreatorDirectory.Refreshable(error)){
            if(NativeCreator.RequiresPause(error)||NativeCreator.NeedsLogin(error))return false;
            if(error.InnerException is not {} cause)return true;
            error=cause;
        }
        if(NativeCreator.RequiresPause(error)||NativeCreator.NeedsLogin(error))return false;
        if(NativeCreator.TemporarySiteRead(error))return true;
        // HttpClient distinguishes its own timeout from an ordinary cancellation.
        if(error is TaskCanceledException {InnerException:TimeoutException timeout})
            return timeout.InnerException is null or OperationCanceledException;
        if(error is OperationCanceledException||WatchNetworkRecovery.ConnectionRefused(error))return false;
        if(error is HttpRequestException request){
            if(request.StatusCode!=null||Denied(request.Message))return false;
            // HttpClient can surface a proxy transport interruption as Unknown,
            // including an EOF wrapped inside IOException. This classifier
            // is used exclusively by the read-only account directory scanner.
            if(request.HttpRequestError==HttpRequestError.Unknown)
                return request.InnerException==null||Disconnected(request.InnerException);
            if(request.HttpRequestError==HttpRequestError.SecureConnectionError)
                return Disconnected(request.InnerException);
            if(!WatchNetworkRecovery.Temporary(request))return false;
            return request.InnerException==null||Disconnected(request.InnerException);
        }
        // Never interpret a bare file EOF, disk failure or a configuration
        // exception as a disconnected TLS stream.
        return error switch{
            TimeoutException {InnerException:null}=>true,
            SocketException or HttpIOException=>Disconnected(error),
            IOException io when io.GetType()==typeof(IOException)&&io.InnerException is SocketException socket=>
                Disconnected(socket),
            _=>false
        };
    }

    static bool Disconnected(Exception? cause){
        while(cause is IOException io&&io.GetType()==typeof(IOException)){
            if(Denied(io.Message))return false;
            if(io.InnerException==null){
                var text=io.Message;
                return text.Contains("EOF",StringComparison.OrdinalIgnoreCase)||
                    text.Contains("transport stream",StringComparison.OrdinalIgnoreCase)||
                    text.Contains("transport connection",StringComparison.OrdinalIgnoreCase)||
                    text.Contains("connection reset",StringComparison.OrdinalIgnoreCase)||
                    text.Contains("传输流")||text.Contains("传输连接")||text.Contains("强迫关闭");
            }
            cause=io.InnerException;
        }
        return cause switch{
            EndOfStreamException {InnerException:null} eof=>!Denied(eof.Message),
            SocketException socket=>!WatchNetworkRecovery.ConnectionRefused(socket)&&WatchNetworkRecovery.Temporary(socket),
            HttpIOException http=>WatchNetworkRecovery.Temporary(http)&&!Denied(http.Message)&&
                (http.InnerException==null||Disconnected(http.InnerException)),
            TimeoutException {InnerException:null}=>true,
            _=>false
        };
    }

    static readonly string[] Denials=["certificate","refused","access denied","forbidden","unauthorized",
        "authentication","invalid credentials","407","403","412","429","ssl policy","代理认证","身份认证",
        "captcha","challenge","证书","拒绝","验证码","登录","身份验证失败","访问受限"];
    static bool Denied(string message)=>Denials.Any(term=>message.Contains(term,StringComparison.OrdinalIgnoreCase));
}
